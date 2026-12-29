using System.Diagnostics;
using DejaVid.Core.Export;
using DejaVid.Core.Models;

namespace DejaVid.Core.Tests;

public sealed class EndToEndVideoScanTests : IDisposable
{
    private readonly string _tempDir;

    public EndToEndVideoScanTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dejavid_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private static async Task RunFfmpegAsync(params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg exited with {proc.ExitCode}: {stderr}");
        }
    }

    [Fact]
    public async Task Scanner_Detects1080pVs540pAndExactCopy_RecommendsHighestRes_AndHitsSqliteCache()
    {
        var vidDir = Path.Combine(_tempDir, "library");
        Directory.CreateDirectory(vidDir);

        var hdPath = Path.Combine(vidDir, "sunset_1080p.mkv");
        var exactCopyPath = Path.Combine(vidDir, "sunset_1080p_copy.mkv");
        var lowResPath = Path.Combine(vidDir, "VID_renamed_540p.mp4");
        var differentPath = Path.Combine(vidDir, "totally_different.mp4");
        var cacheDb = Path.Combine(_tempDir, "cache.db");

        // Create visually rich 1080p source (5s), downscale to 540p MP4, copy exact file, and create distinct video
        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24:duration=5", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "24", hdPath);
        File.Copy(hdPath, exactCopyPath);
        await RunFfmpegAsync("-i", hdPath, "-vf", "scale=960:540", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "30", lowResPath);
        await RunFfmpegAsync("-f", "lavfi", "-i", "mandelbrot=size=640x360:rate=24", "-t", "5", "-c:v", "libx264", "-preset", "ultrafast", differentPath);

        var scanner = new DejaVidScanner();
        var options = new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = true,
            EnableVisualMatch = true,
            SimilarityThreshold = 0.90,
            DecodeMode = DecodeMode.CpuOnly,
            CacheDatabasePath = cacheDb
        };

        // First scan (cold cache) — also verify live ScanLogEntry emissions
        var coldLogs = new System.Collections.Concurrent.ConcurrentBag<ScanLogEntry>();
        var coldProgress = new Progress<ScanProgress>(p =>
        {
            if (p.LogEntry is not null) coldLogs.Add(p.LogEntry);
        });
        var first = await scanner.ScanAsync(options, coldProgress);

        Assert.Equal(4, first.TotalVideosScanned);
        Assert.Equal(0, first.CacheHits);
        Assert.Single(first.Groups);

        var group = first.Groups[0];
        Assert.Equal(3, group.Items.Count);
        Assert.DoesNotContain(group.Items, i => i.Video.Path == differentPath);
        Assert.True(group.Items[0].IsRecommendedKeep);
        Assert.Equal(1920, group.Items[0].Video.Width);
        Assert.Contains(group.Items, i => i.Video.Path == lowResPath && i.IsSelectedForRemoval);

        // Second scan (warm SQLite cache)
        var warmLogs = new System.Collections.Concurrent.ConcurrentBag<ScanLogEntry>();
        var warmProgress = new Progress<ScanProgress>(p =>
        {
            if (p.LogEntry is not null) warmLogs.Add(p.LogEntry);
        });
        var second = await scanner.ScanAsync(options, warmProgress);
        Assert.Equal(4, second.CacheHits);
        Assert.Single(second.Groups);

        // Progress<T> posts asynchronously on thread pool; allow brief flush
        await Task.Delay(50);
        Assert.Contains(coldLogs, l => l.Category == "DECODE");
        Assert.Contains(coldLogs, l => l.Category == "MATCH");
        Assert.Contains(warmLogs, l => l.Category == "CACHE");

        // Report export check
        var csvPath = Path.Combine(_tempDir, "report.csv");
        var jsonPath = Path.Combine(_tempDir, "report.json");
        await ReportExporter.ExportCsvAsync(second, csvPath);
        await ReportExporter.ExportJsonAsync(second, jsonPath);
        Assert.Contains("VID_renamed_540p.mp4", await File.ReadAllTextAsync(csvPath));
        Assert.Contains("sunset_1080p.mkv", await File.ReadAllTextAsync(jsonPath));
    }

    [Fact]
    public async Task Scanner_MirroredToggle_OnlyMatchesFlippedVideoWhenEnabled()
    {
        var vidDir = Path.Combine(_tempDir, "mirror");
        Directory.CreateDirectory(vidDir);

        var origPath = Path.Combine(vidDir, "orig.mp4");
        var flipPath = Path.Combine(vidDir, "flipped.mp4");

        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=4", "-c:v", "libx264", "-preset", "ultrafast", origPath);
        await RunFfmpegAsync("-i", origPath, "-vf", "hflip", "-c:v", "libx264", "-preset", "ultrafast", flipPath);

        var scanner = new DejaVidScanner();

        var withoutMirror = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = true,
            EnableMirroredCheck = false,
            SimilarityThreshold = 0.90,
            DecodeMode = DecodeMode.CpuOnly
        });
        Assert.Empty(withoutMirror.Groups);

        var withMirror = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = true,
            EnableMirroredCheck = true,
            SimilarityThreshold = 0.90,
            DecodeMode = DecodeMode.CpuOnly
        });
        Assert.Single(withMirror.Groups);
        Assert.Equal(MatchKind.VisualMirrored, withMirror.Groups[0].MatchKind);
    }

    [Fact]
    public async Task Scanner_CustomTimeRange_MatchesVideosWithDifferentIntrosButIdenticalMiddleWindow()
    {
        var vidDir = Path.Combine(_tempDir, "range");
        Directory.CreateDirectory(vidDir);

        var introA = Path.Combine(_tempDir, "introA.mp4");
        var introB = Path.Combine(_tempDir, "introB.mp4");
        var sharedBody = Path.Combine(_tempDir, "body.mp4");
        var videoA = Path.Combine(vidDir, "video_with_intro_A.mp4");
        var videoB = Path.Combine(vidDir, "video_with_intro_B.mp4");

        // 2s distinct intros + 4s identical shared body (2s..6s)
        await RunFfmpegAsync("-f", "lavfi", "-i", "smptebars=size=640x360:rate=24:duration=2", "-c:v", "libx264", "-preset", "ultrafast", introA);
        await RunFfmpegAsync("-f", "lavfi", "-i", "mandelbrot=size=640x360:rate=24", "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", introB);
        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=4", "-c:v", "libx264", "-preset", "ultrafast", sharedBody);

        await RunFfmpegAsync("-i", introA, "-i", sharedBody, "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]", "-c:v", "libx264", "-preset", "ultrafast", videoA);
        await RunFfmpegAsync("-i", introB, "-i", sharedBody, "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]", "-c:v", "libx264", "-preset", "ultrafast", videoB);

        var scanner = new DejaVidScanner();

        // Scanning only 00:02 -> 00:06 skips the differing intros and finds the duplicate!
        var rangeResult = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = true,
            SimilarityThreshold = 0.92,
            TimeRange = ScanTimeRange.Custom(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6)),
            DecodeMode = DecodeMode.CpuOnly
        });

        Assert.Single(rangeResult.Groups);
        Assert.Equal(2, rangeResult.Groups[0].Items.Count);
    }

    [Fact]
    public async Task Scanner_GeneratesThreeFrame480x90ThumbnailStrip_WhenThumbnailCacheConfigured()
    {
        var vidDir = Path.Combine(_tempDir, "thumbs_vids");
        var thumbDir = Path.Combine(_tempDir, "thumbs_out");
        Directory.CreateDirectory(vidDir);

        var v1 = Path.Combine(vidDir, "clip_a.mp4");
        var v2 = Path.Combine(vidDir, "clip_b.mp4");
        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=4", "-c:v", "libx264", "-preset", "ultrafast", v1);
        await RunFfmpegAsync("-i", v1, "-vf", "scale=480:270", "-c:v", "libx264", "-preset", "ultrafast", v2);

        var scanner = new DejaVidScanner();
        var result = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = true,
            DecodeMode = DecodeMode.CpuOnly,
            ThumbnailCacheDirectory = thumbDir
        });

        Assert.Single(result.Groups);
        var stripPath = result.Groups[0].Items[0].Video.ThumbnailStripPath;
        Assert.False(string.IsNullOrWhiteSpace(stripPath));
        Assert.True(File.Exists(stripPath));

        // Verify the generated JPEG strip dimensions via FfprobeReader (3 x 160x90 = 480x90)
        var resolver = new DejaVid.Core.Scanning.FfmpegResolver();
        var probe = new DejaVid.Core.Scanning.FfprobeReader(resolver);
        var imgProbe = new VideoFile { Path = stripPath! };
        await probe.PopulateMetadataAsync(imgProbe, resolver.Resolve());
        Assert.Equal(480, imgProbe.Width);
        Assert.Equal(90, imgProbe.Height);
    }

    [Fact]
    public async Task Scanner_WatermarkTolerantMode_DetectsCornerWatermarkedVideo()
    {
        var vidDir = Path.Combine(_tempDir, "watermark");
        Directory.CreateDirectory(vidDir);

        var cleanPath = Path.Combine(vidDir, "clean.mp4");
        var wmPath = Path.Combine(vidDir, "watermarked.mp4");

        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=4", "-c:v", "libx264", "-preset", "ultrafast", cleanPath);
        // Stamp bright boxes along the outer 9% borders (cropped away by Watermark-Tolerant 10% edge crop)
        await RunFfmpegAsync(
            "-i", cleanPath,
            "-vf", "drawbox=x=0:y=0:w=iw:h=ih*0.08:color=white@1:t=fill,drawbox=x=0:y=ih*0.92:w=iw:h=ih*0.08:color=black@1:t=fill",
            "-c:v", "libx264", "-preset", "ultrafast",
            wmPath);

        var scanner = new DejaVidScanner();
        var result = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = true,
            EnableWatermarkTolerant = true,
            SimilarityThreshold = 0.92,
            DecodeMode = DecodeMode.CpuOnly
        });

        Assert.Single(result.Groups);
        Assert.Equal(2, result.Groups[0].Items.Count);
    }

    [Fact]
    public async Task Scanner_TrimmedClipMode_FindsShorterClipExtractedFromLongerVideo()
    {
        var vidDir = Path.Combine(_tempDir, "trimmed");
        Directory.CreateDirectory(vidDir);

        var fullPath = Path.Combine(vidDir, "full_10s.mp4");
        var clipPath = Path.Combine(vidDir, "middle_4s_clip.mp4");

        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=10", "-c:v", "libx264", "-preset", "ultrafast", fullPath);
        await RunFfmpegAsync("-ss", "3", "-i", fullPath, "-t", "4", "-c:v", "libx264", "-preset", "ultrafast", clipPath);

        var scanner = new DejaVidScanner();
        var result = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = false,
            EnableTrimmedClipMatch = true,
            TrimmedSampleIntervalSeconds = 1.0,
            SimilarityThreshold = 0.90,
            DecodeMode = DecodeMode.CpuOnly
        });

        Assert.Single(result.Groups);
        Assert.Equal(MatchKind.Trimmed, result.Groups[0].MatchKind);
        Assert.Equal(2, result.Groups[0].Items.Count);
    }

    [Fact]
    public async Task Scanner_MinDurationAndDisableThumbnails_AreRespected()
    {
        var vidDir = Path.Combine(_tempDir, "adv_filter");
        var thumbDir = Path.Combine(_tempDir, "adv_thumbs");
        Directory.CreateDirectory(vidDir);

        var shortA = Path.Combine(vidDir, "short_a.mp4");
        var shortB = Path.Combine(vidDir, "short_b.mp4");
        await RunFfmpegAsync("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=2", "-c:v", "libx264", "-preset", "ultrafast", shortA);
        await RunFfmpegAsync("-i", shortA, "-vf", "scale=480:270", "-c:v", "libx264", "-preset", "ultrafast", shortB);

        var scanner = new DejaVidScanner();

        // MinDurationSeconds = 5 skips both 2s clips -> 0 groups and no thumbnails
        var skipped = await scanner.ScanAsync(new ScanOptions
        {
            Folders = [vidDir],
            EnableExactMatch = false,
            EnableVisualMatch = true,
            MinDurationSeconds = 5,
            GenerateThumbnails = false,
            ThumbnailCacheDirectory = thumbDir,
            DecodeMode = DecodeMode.CpuOnly
        });

        Assert.Empty(skipped.Groups);
        Assert.False(Directory.Exists(thumbDir));
    }
}
