using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DejaVid.Core.Models;

namespace DejaVid.Core.Scanning;

public sealed class FrameExtractor
{
    private readonly FfmpegResolver _resolver;

    public FrameExtractor(FfmpegResolver resolver)
    {
        _resolver = resolver;
    }

    /// <summary>
    /// Computes the exact timestamps (in seconds) to sample inside the resolved <see cref="ScanTimeRange"/>.
    /// </summary>
    public static double[] ComputeSampleTimestamps(double durationSec, ScanOptions options)
    {
        var window = options.TimeRange.ResolveWindow(durationSec);
        if (window is null)
        {
            return Array.Empty<double>();
        }

        var (startSec, endSec) = window.Value;
        var span = endSec - startSec;
        if (span <= 0.05)
        {
            return new[] { Math.Max(0, startSec) };
        }

        if (options.EnableTrimmedClipMatch)
        {
            var interval = Math.Max(0.5, options.TrimmedSampleIntervalSeconds);
            var maxFrames = Math.Clamp(options.TrimmedMaxFrames, 4, 120);
            var naturalCount = (int)Math.Floor(span / interval);

            if (naturalCount >= 4 && naturalCount <= maxFrames)
            {
                // Fixed-interval grid so a trimmed clip aligns cleanly inside a longer video
                var timestamps = new double[naturalCount];
                for (var i = 0; i < naturalCount; i++)
                {
                    timestamps[i] = Math.Round(startSec + (i + 0.5) * interval, 3);
                }
                return timestamps;
            }

            var count = Math.Clamp(naturalCount, 4, maxFrames);
            var fallback = new double[count];
            for (var i = 0; i < count; i++)
            {
                var frac = (i + 0.5) / count;
                fallback[i] = Math.Round(startSec + span * frac, 3);
            }
            return fallback;
        }

        // Standard mode: evenly spaced inside [startSec, endSec] avoiding extreme 0% / 100% black frames
        var n = Math.Clamp(options.KeyframeCount, 3, 25);
        var points = new double[n];
        for (var i = 0; i < n; i++)
        {
            // Maps i=0..n-1 onto [0.10 .. 0.90]
            var frac = n == 1 ? 0.5 : 0.10 + (0.80 * i / (n - 1));
            points[i] = Math.Round(startSec + span * frac, 3);
        }
        return points;
    }

    /// <summary>
    /// Extracts perceptual dHashes (and mirrored hashes) for <paramref name="video"/> using hybrid ffmpeg + CPU/GPU fallback.
    /// </summary>
    public async Task<bool> ExtractVisualFingerprintAsync(
        VideoFile video,
        ScanOptions options,
        ResolvedMediaTools tools,
        CancellationToken cancellationToken = default)
    {
        var timestamps = ComputeSampleTimestamps(video.DurationSec, options);
        if (timestamps.Length == 0)
        {
            video.SkippedByTimeRange = true;
            return false;
        }

        var vf = options.EnableWatermarkTolerant
            ? $"crop=iw*0.8:ih*0.8:iw*0.1:ih*0.1,scale={PerceptualHasher.GridWidth}:{PerceptualHasher.GridHeight}:flags=area,format=gray"
            : $"scale={PerceptualHasher.GridWidth}:{PerceptualHasher.GridHeight}:flags=area,format=gray";

        var ffmpegCandidates = _resolver.GetOrderedFfmpegCandidates(video.Path, tools);
        var decodeAttempts = FfmpegResolver.GetDecodeAttempts(options.DecodeMode);

        foreach (var (ffmpegPath, isFull) in ffmpegCandidates)
        {
            foreach (var hwArgs in decodeAttempts)
            {
                var extracted = await TryExtractAllFramesAsync(
                    ffmpegPath,
                    hwArgs,
                    video.Path,
                    timestamps,
                    vf,
                    options.EnableMirroredCheck,
                    options.UseLowProcessPriority,
                    cancellationToken).ConfigureAwait(false);

                if (extracted is not null)
                {
                    video.FrameHashes = extracted.Value.Hashes;
                    video.FlipHashes = extracted.Value.FlipHashes;
                    video.UsedFallbackFullFfmpeg |= isFull;

                    if (options.GenerateThumbnails && !string.IsNullOrWhiteSpace(options.ThumbnailCacheDirectory))
                    {
                        video.ThumbnailStripPath = await TryGenerateThumbnailStripAsync(
                            ffmpegPath,
                            video.Path,
                            timestamps,
                            options.BuildFingerprintOptionsKey(),
                            options.ThumbnailCacheDirectory,
                            options.UseLowProcessPriority,
                            cancellationToken).ConfigureAwait(false);
                    }

                    return true;
                }
            }
        }

        return false;
    }

    private static async Task<(ulong[] Hashes, ulong[] FlipHashes)?> TryExtractAllFramesAsync(
        string ffmpegPath,
        string[] hwArgs,
        string videoPath,
        double[] timestamps,
        string vf,
        bool computeMirrored,
        bool useLowPriority,
        CancellationToken cancellationToken)
    {
        var hashes = new List<ulong>(timestamps.Length);
        var flips = computeMirrored ? new List<ulong>(timestamps.Length) : null;

        foreach (var ts in timestamps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var raw = await ExtractSingleRawGrayFrameAsync(ffmpegPath, hwArgs, videoPath, ts, vf, useLowPriority, cancellationToken)
                .ConfigureAwait(false);

            if (raw is null)
            {
                // If the very first frame failed under this binary/hwaccel combo, fail fast to try fallback
                if (hashes.Count == 0)
                {
                    return null;
                }
                continue;
            }

            hashes.Add(PerceptualHasher.ComputeDHash(raw));
            flips?.Add(PerceptualHasher.ComputeMirroredDHash(raw));
        }

        if (hashes.Count == 0)
        {
            return null;
        }

        return (hashes.ToArray(), flips?.ToArray() ?? Array.Empty<ulong>());
    }

    private static async Task<byte[]?> ExtractSingleRawGrayFrameAsync(
        string ffmpegPath,
        string[] hwArgs,
        string videoPath,
        double timestampSec,
        string vf,
        bool useLowPriority,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-nostdin");

        foreach (var arg in hwArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.ArgumentList.Add("-ss");
        psi.ArgumentList.Add(timestampSec.ToString("0.###", CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(videoPath);
        psi.ArgumentList.Add("-frames:v");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add(vf);
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("rawvideo");
        psi.ArgumentList.Add("pipe:1");

        using var process = Process.Start(psi);
        if (process is null)
        {
            return null;
        }

        TryApplyPriority(process, useLowPriority);

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var ms = new MemoryStream(PerceptualHasher.RawFrameBytes);
        await process.StandardOutput.BaseStream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || ms.Length < PerceptualHasher.RawFrameBytes)
        {
            return null;
        }

        return ms.ToArray();
    }

    private static async Task<string?> TryGenerateThumbnailStripAsync(
        string ffmpegPath,
        string videoPath,
        double[] timestamps,
        string optionsKey,
        string thumbCacheDir,
        bool useLowPriority,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(thumbCacheDir);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{videoPath}|{optionsKey}")))[..16];
            var outPath = Path.Combine(thumbCacheDir, $"{key}_strip.jpg");

            var t0 = timestamps[0];
            var t1 = timestamps[timestamps.Length / 2];
            var t2 = timestamps[^1];

            // Build a crisp 3-frame horizontal composite strip (3 x 160x90 = 480x90) in a single ffmpeg pass
            const string cellFilter = "scale=160:90:force_original_aspect_ratio=decrease,pad=160:90:(ow-iw)/2:(oh-ih)/2:color=black";
            var filterComplex = $"[0:v]{cellFilter}[a];[1:v]{cellFilter}[b];[2:v]{cellFilter}[c];[a][b][c]hstack=inputs=3[out]";

            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-nostdin");
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(t0.ToString("0.###", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(videoPath);
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(t1.ToString("0.###", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(videoPath);
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(t2.ToString("0.###", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(videoPath);
            psi.ArgumentList.Add("-filter_complex");
            psi.ArgumentList.Add(filterComplex);
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add("[out]");
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-q:v");
            psi.ArgumentList.Add("5");
            psi.ArgumentList.Add(outPath);

            using var process = Process.Start(psi);
            if (process is not null)
            {
                TryApplyPriority(process, useLowPriority);
                _ = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (process.ExitCode == 0 && File.Exists(outPath) && new FileInfo(outPath).Length > 0)
                {
                    return outPath;
                }
            }

            // Fallback: single mid-frame thumbnail if hstack is unavailable
            var fallbackPsi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            fallbackPsi.ArgumentList.Add("-hide_banner");
            fallbackPsi.ArgumentList.Add("-loglevel");
            fallbackPsi.ArgumentList.Add("error");
            fallbackPsi.ArgumentList.Add("-nostdin");
            fallbackPsi.ArgumentList.Add("-y");
            fallbackPsi.ArgumentList.Add("-ss");
            fallbackPsi.ArgumentList.Add(t1.ToString("0.###", CultureInfo.InvariantCulture));
            fallbackPsi.ArgumentList.Add("-i");
            fallbackPsi.ArgumentList.Add(videoPath);
            fallbackPsi.ArgumentList.Add("-frames:v");
            fallbackPsi.ArgumentList.Add("1");
            fallbackPsi.ArgumentList.Add("-vf");
            fallbackPsi.ArgumentList.Add("scale=240:-2");
            fallbackPsi.ArgumentList.Add("-q:v");
            fallbackPsi.ArgumentList.Add("5");
            fallbackPsi.ArgumentList.Add(outPath);

            using var fbProc = Process.Start(fallbackPsi);
            if (fbProc is null) return null;
            TryApplyPriority(fbProc, useLowPriority);
            _ = fbProc.StandardError.ReadToEndAsync(cancellationToken);
            await fbProc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return fbProc.ExitCode == 0 && File.Exists(outPath) ? outPath : null;
        }
        catch
        {
            return null;
        }
    }

    private static void TryApplyPriority(Process process, bool useLowPriority)
    {
        if (!useLowPriority) return;
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            // Ignore if process already exited or OS disallows priority change
        }
    }
}
