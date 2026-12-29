using System.Collections.Concurrent;
using System.Diagnostics;
using DejaVid.Core.Matching;
using DejaVid.Core.Models;
using DejaVid.Core.Scanning;
using DejaVid.Core.Storage;

namespace DejaVid.Core;

public sealed class PauseController
{
    private readonly object _lock = new();
    private TaskCompletionSource<bool>? _resumeSource;

    public bool IsPaused
    {
        get
        {
            lock (_lock) return _resumeSource is not null;
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            _resumeSource ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource<bool>? toRelease;
        lock (_lock)
        {
            toRelease = _resumeSource;
            _resumeSource = null;
        }
        toRelease?.TrySetResult(true);
    }

    public Task WaitIfPausedAsync(CancellationToken cancellationToken)
    {
        Task? waitTask;
        lock (_lock)
        {
            waitTask = _resumeSource?.Task;
        }
        return waitTask is null ? Task.CompletedTask : waitTask.WaitAsync(cancellationToken);
    }
}

public sealed class DejaVidScanner
{
    private readonly FolderScanner _folderScanner = new();
    private readonly ExactHasher _exactHasher = new();
    private readonly FfmpegResolver _resolver;
    private readonly FfprobeReader _ffprobeReader;
    private readonly FrameExtractor _frameExtractor;
    private readonly AudioFingerprinter _audioFingerprinter = new();
    private readonly DuplicateMatcher _matcher = new();

    public DejaVidScanner(string? baseToolsDirectory = null)
    {
        _resolver = new FfmpegResolver(baseToolsDirectory);
        _ffprobeReader = new FfprobeReader(_resolver);
        _frameExtractor = new FrameExtractor(_resolver);
    }

    public ResolvedMediaTools InspectTools(ScanOptions? options = null) => _resolver.Resolve(options);

    public async Task<ScanResult> ScanAsync(
        ScanOptions options,
        IProgress<ScanProgress>? progress = null,
        PauseController? pauseController = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<ScanWarning>();
        var concurrentWarnings = new ConcurrentBag<ScanWarning>();
        var tools = _resolver.Resolve(options);

        // 1. Discover files
        progress?.Report(new ScanProgress
        {
            Stage = ScanStage.DiscoveringFiles,
            StatusNote = "Scanning selected folders for videos..."
        });

        var videos = _folderScanner.DiscoverVideos(options, warnings, cancellationToken);
        if (videos.Count == 0)
        {
            sw.Stop();
            progress?.Report(new ScanProgress { Stage = ScanStage.Completed, StatusNote = "No video files found." });
            return new ScanResult
            {
                TotalVideosScanned = 0,
                Warnings = warnings,
                Elapsed = sw.Elapsed
            };
        }

        FingerprintCache? cache = !string.IsNullOrWhiteSpace(options.CacheDatabasePath)
            ? new FingerprintCache(options.CacheDatabasePath)
            : null;

        var optionsKey = options.BuildFingerprintOptionsKey();
        var needVisual = options.EnableVisualMatch || options.EnableMirroredCheck || options.EnableTrimmedClipMatch;
        var needAudio = options.EnableAudioFingerprint;
        var cacheHits = 0;

        try
        {
            // Hydrate from SQLite cache first so exact + visual stages skip unchanged files
            var cachedFingerprintFlags = new bool[videos.Count];
            var cachedMetadataFlags = new bool[videos.Count];

            if (cache is not null)
            {
                for (var i = 0; i < videos.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (metaHit, fpHit) = await cache.TryHydrateAsync(
                        videos[i],
                        optionsKey,
                        options.EnableMirroredCheck,
                        needAudio,
                        cancellationToken).ConfigureAwait(false);

                    cachedMetadataFlags[i] = metaHit;
                    cachedFingerprintFlags[i] = fpHit;
                    if (metaHit && (!needVisual || fpHit))
                    {
                        cacheHits++;
                    }
                }
            }

            // 2. Stage 1 — Exact hashing
            if (options.EnableExactMatch)
            {
                progress?.Report(new ScanProgress
                {
                    Stage = ScanStage.ExactHashing,
                    TotalCount = videos.Count,
                    CacheHits = cacheHits,
                    StatusNote = "Checking exact byte duplicates..."
                });

                var hashed = 0;
                await _exactHasher.PopulateExactHashesAsync(
                    videos,
                    options.MaxConcurrency,
                    v =>
                    {
                        var count = Interlocked.Increment(ref hashed);
                        progress?.Report(new ScanProgress
                        {
                            Stage = ScanStage.ExactHashing,
                            CurrentFile = v.Path,
                            ProcessedCount = count,
                            TotalCount = videos.Count,
                            CacheHits = cacheHits
                        });
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            // 3. Stage 2 — Metadata + Visual & Audio fingerprinting
            if (needVisual || needAudio || !tools.HasAnyFfmpeg)
            {
                if (!tools.HasAnyFfmpeg && needVisual)
                {
                    warnings.Add(new ScanWarning(
                        string.Empty,
                        "Neither ffmpeg-lite nor ffmpeg-full was found. Visual matching was skipped."));
                }
                else
                {
                    var processed = 0;
                    var stageStart = Stopwatch.StartNew();
                    var parallelOptions = new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Max(1, options.MaxConcurrency),
                        CancellationToken = cancellationToken
                    };

                    var indexedPairs = videos.Select((v, idx) => (Video: v, Index: idx)).ToList();

                    await Parallel.ForEachAsync(indexedPairs, parallelOptions, async (entry, ct) =>
                    {
                        if (pauseController is not null)
                        {
                            await pauseController.WaitIfPausedAsync(ct).ConfigureAwait(false);
                        }

                        var video = entry.Video;
                        var dirty = false;

                        var logEntry = (ScanLogEntry?)null;

                        if (!cachedMetadataFlags[entry.Index] && tools.HasAnyFfmpeg)
                        {
                            var okMeta = await _ffprobeReader.PopulateMetadataAsync(video, tools, ct).ConfigureAwait(false);
                            if (!okMeta)
                            {
                                var hint = tools.HasFullFfmpeg
                                    ? "Could not read video metadata."
                                    : "Unsupported by ffmpeg-lite — install optional ffmpeg-full in Settings.";
                                concurrentWarnings.Add(new ScanWarning(video.Path, hint));
                                logEntry = new ScanLogEntry("FALLBACK", $"{video.FileName}: {hint}");
                            }
                            else
                            {
                                dirty = true;
                            }
                        }

                        var belowMinDuration = options.MinDurationSeconds > 0
                            && video.DurationSec > 0
                            && video.DurationSec < options.MinDurationSeconds;

                        if (belowMinDuration)
                        {
                            logEntry = new ScanLogEntry("SKIP", $"Skipped {video.FileName} ({video.DurationSec:0.1}s < {options.MinDurationSeconds:0.#}s min)");
                        }
                        else if (needVisual && !cachedFingerprintFlags[entry.Index] && video.DurationSec > 0 && tools.HasAnyFfmpeg)
                        {
                            var okFrames = await _frameExtractor
                                .ExtractVisualFingerprintAsync(video, options, tools, ct)
                                .ConfigureAwait(false);

                            if (!okFrames && !video.SkippedByTimeRange)
                            {
                                var hint = tools.HasFullFfmpeg
                                    ? "Failed to decode keyframes."
                                    : "Decode failed on ffmpeg-lite — install optional ffmpeg-full in Settings.";
                                concurrentWarnings.Add(new ScanWarning(video.Path, hint));
                                logEntry = new ScanLogEntry("FALLBACK", $"{video.FileName}: {hint}");
                            }
                            else if (okFrames)
                            {
                                dirty = true;
                                logEntry = video.UsedFallbackFullFfmpeg
                                    ? new ScanLogEntry("FALLBACK", $"Decoded {video.FileName} with ffmpeg-full ({video.ResolutionLabel})")
                                    : new ScanLogEntry("DECODE", $"Indexed {video.FileName} ({video.ResolutionLabel}, {video.FrameHashes.Length} frames)");
                            }
                        }
                        else if (cachedMetadataFlags[entry.Index] && (!needVisual || cachedFingerprintFlags[entry.Index]))
                        {
                            logEntry = new ScanLogEntry("CACHE", $"Reused cached fingerprint for {video.FileName}");
                        }

                        if (!belowMinDuration && needAudio && video.AudioFingerprint.Length == 0)
                        {
                            if (tools.HasFpcalc)
                            {
                                video.AudioFingerprint = await _audioFingerprinter
                                    .ExtractFingerprintAsync(video, options, tools, ct)
                                    .ConfigureAwait(false);
                                if (video.AudioFingerprint.Length > 0) dirty = true;
                            }
                            else
                            {
                                concurrentWarnings.Add(new ScanWarning(video.Path, "fpcalc not found; audio fingerprinting skipped."));
                                logEntry ??= new ScanLogEntry("WARN", "fpcalc not found; audio fingerprinting skipped.");
                            }
                        }

                        if (cache is not null && (dirty || video.PartialHash is not null || video.FullHash is not null))
                        {
                            await cache.UpsertAsync(video, optionsKey, ct).ConfigureAwait(false);
                        }

                        var done = Interlocked.Increment(ref processed);
                        TimeSpan? eta = null;
                        if (done > 0 && done < videos.Count)
                        {
                            var perItemSec = stageStart.Elapsed.TotalSeconds / done;
                            eta = TimeSpan.FromSeconds(perItemSec * (videos.Count - done));
                        }

                        progress?.Report(new ScanProgress
                        {
                            Stage = ScanStage.ExtractingFingerprints,
                            CurrentFile = video.Path,
                            ProcessedCount = done,
                            TotalCount = videos.Count,
                            CacheHits = cacheHits,
                            EstimatedRemaining = eta,
                            StatusNote = $"Decode: {options.DecodeMode}",
                            LogEntry = logEntry
                        });
                    }).ConfigureAwait(false);
                }
            }

            // 4. Stage 3 — Matching & Keep Recommendations
            var eligibleVideos = options.MinDurationSeconds > 0
                ? videos.Where(v => v.DurationSec <= 0 || v.DurationSec >= options.MinDurationSeconds).ToList()
                : videos;

            progress?.Report(new ScanProgress
            {
                Stage = ScanStage.Matching,
                ProcessedCount = videos.Count,
                TotalCount = videos.Count,
                CacheHits = cacheHits,
                StatusNote = "Comparing fingerprints and grouping duplicates...",
                LogEntry = new ScanLogEntry("MATCH", $"Comparing {eligibleVideos.Count} eligible videos...")
            });

            var groups = _matcher.Match(eligibleVideos, options);
            warnings.AddRange(concurrentWarnings);

            sw.Stop();
            progress?.Report(new ScanProgress
            {
                Stage = ScanStage.Completed,
                ProcessedCount = videos.Count,
                TotalCount = videos.Count,
                CacheHits = cacheHits,
                GroupsFound = groups.Count,
                RecoverableBytes = groups.Sum(g => g.RecoverableBytes),
                StatusNote = $"Found {groups.Count} duplicate group(s).",
                LogEntry = new ScanLogEntry("MATCH", $"Completed in {sw.Elapsed.TotalSeconds:0.1}s — {groups.Count} group(s) found.")
            });

            return new ScanResult
            {
                Groups = groups,
                TotalVideosScanned = videos.Count,
                CacheHits = cacheHits,
                Warnings = warnings,
                Elapsed = sw.Elapsed
            };
        }
        finally
        {
            if (cache is not null)
            {
                await cache.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
