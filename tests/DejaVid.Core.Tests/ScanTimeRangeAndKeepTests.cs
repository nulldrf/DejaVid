using DejaVid.Core.Matching;
using DejaVid.Core.Models;
using DejaVid.Core.Scanning;

namespace DejaVid.Core.Tests;

public class ScanTimeRangeAndKeepTests
{
    [Fact]
    public void ScanTimeRange_ResolvesStartAfterAndCustomRangeCorrectly()
    {
        var after = ScanTimeRange.StartAfter(TimeSpan.FromSeconds(60), ShortVideoBehavior.Skip);
        Assert.Equal((60.0, 180.0), after.ResolveWindow(180.0));
        Assert.Null(after.ResolveWindow(45.0));

        var afterFallback = ScanTimeRange.StartAfter(TimeSpan.FromSeconds(60), ShortVideoBehavior.FallbackToFull);
        Assert.Equal((0.0, 45.0), afterFallback.ResolveWindow(45.0));

        var custom = ScanTimeRange.Custom(TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(180), ShortVideoBehavior.Skip);
        Assert.Equal((120.0, 180.0), custom.ResolveWindow(300.0));
        Assert.Null(custom.ResolveWindow(150.0));
    }

    [Fact]
    public void FingerprintOptionsKey_ChangesWhenTimeRangeOrWatermarkChanges()
    {
        var full = new ScanOptions();
        var after60 = full with { TimeRange = ScanTimeRange.StartAfter(TimeSpan.FromSeconds(60)) };
        var range2to3 = full with { TimeRange = ScanTimeRange.Custom(TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(180)) };
        var watermark = full with { EnableWatermarkTolerant = true };

        var keys = new HashSet<string>
        {
            full.BuildFingerprintOptionsKey(),
            after60.BuildFingerprintOptionsKey(),
            range2to3.BuildFingerprintOptionsKey(),
            watermark.BuildFingerprintOptionsKey()
        };

        Assert.Equal(4, keys.Count);
    }

    [Fact]
    public void KeepRecommender_Prefers4KOver540p()
    {
        var lowRes = new VideoFile
        {
            Path = "/videos/clip_540p.mp4",
            FileSize = 35_000_000,
            Width = 960,
            Height = 540,
            Codec = "H264",
            BitrateBps = 1_500_000,
            Fps = 30
        };
        var highRes = new VideoFile
        {
            Path = "/videos/clip_4k.mkv",
            FileSize = 420_000_000,
            Width = 3840,
            Height = 2160,
            Codec = "HEVC",
            BitrateBps = 18_000_000,
            Fps = 60
        };

        var group = new DuplicateGroup
        {
            GroupId = 1,
            MatchKind = MatchKind.Visual,
            Similarity = 0.97,
            Items = [new DuplicateItem { Video = lowRes }, new DuplicateItem { Video = highRes }]
        };

        KeepRecommender.ApplyRecommendations(group, KeepPriority.HighestQuality);

        Assert.Equal(highRes.Path, group.Items[0].Video.Path);
        Assert.True(group.Items[0].IsRecommendedKeep);
        Assert.False(group.Items[0].IsSelectedForRemoval);
        Assert.False(group.Items[1].IsRecommendedKeep);
        Assert.True(group.Items[1].IsSelectedForRemoval);
        Assert.Equal(lowRes.FileSize, group.RecoverableBytes);
    }

    [Fact]
    public void FfmpegResolver_OrdersLiteForMp4AndFullForRareExtensions()
    {
        var resolver = new FfmpegResolver();
        var tools = new ResolvedMediaTools(
            FfmpegLitePath: "/tools/ffmpeg-lite/ffmpeg",
            FfprobeLitePath: "/tools/ffmpeg-lite/ffprobe",
            FfmpegFullPath: "/tools/ffmpeg-full/ffmpeg",
            FfprobeFullPath: "/tools/ffmpeg-full/ffprobe",
            FpcalcPath: null);

        var mp4Order = resolver.GetOrderedFfmpegCandidates("movie.mp4", tools);
        Assert.Equal(2, mp4Order.Count);
        Assert.False(mp4Order[0].IsFull);
        Assert.True(mp4Order[1].IsFull);

        var rmvbOrder = resolver.GetOrderedFfmpegCandidates("legacy.rmvb", tools);
        Assert.Equal(2, rmvbOrder.Count);
        Assert.True(rmvbOrder[0].IsFull);
        Assert.False(rmvbOrder[1].IsFull);

        // Decode attempts always end with CPU fallback
        foreach (var mode in Enum.GetValues<DecodeMode>())
        {
            var attempts = FfmpegResolver.GetDecodeAttempts(mode);
            Assert.NotEmpty(attempts);
            Assert.Empty(attempts[^1]);
        }
    }

    [Fact]
    public async Task SettingsStore_SaveAndLoad_RoundTripsAllPreferences()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dejavid_settings_{Guid.NewGuid():N}.json");
        try
        {
            var original = new DejaVid.Core.Storage.AppSettings
            {
                Folders = [@"C:\Videos", @"D:\Downloads"],
                IncludeSubfolders = false,
                EnableMirroredCheck = true,
                EnableWatermarkTolerant = true,
                EnableTrimmedClipMatch = true,
                SimilarityThresholdPercent = 94,
                TimeRangeMode = TimeRangeMode.CustomRange,
                StartTimeText = "02:00",
                EndTimeText = "03:00",
                ShortVideoBehavior = ShortVideoBehavior.Skip,
                DecodeMode = DecodeMode.CpuOnly,
                KeepPriority = KeepPriority.LargestFile,
                CustomFfmpegFullPath = @"C:\Tools\ffmpeg.exe",
                LastQuarantineFolder = @"D:\_quarantine",
                LastBrowseFolder = @"D:\Videos\Downloads",
                WindowWidth = 1440,
                WindowHeight = 900,
                WindowX = 120,
                WindowY = 80,
                IsWindowMaximized = true,
                IsNavPaneOpen = false,
                LastActiveFilterTag = "visual"
            };

            await DejaVid.Core.Storage.SettingsStore.SaveAsync(original, path);
            var loaded = await DejaVid.Core.Storage.SettingsStore.LoadAsync(path);

            Assert.Equal(original.Folders, loaded.Folders);
            Assert.False(loaded.IncludeSubfolders);
            Assert.True(loaded.EnableMirroredCheck);
            Assert.True(loaded.EnableWatermarkTolerant);
            Assert.True(loaded.EnableTrimmedClipMatch);
            Assert.Equal(94, loaded.SimilarityThresholdPercent);
            Assert.Equal(TimeRangeMode.CustomRange, loaded.TimeRangeMode);
            Assert.Equal("02:00", loaded.StartTimeText);
            Assert.Equal("03:00", loaded.EndTimeText);
            Assert.Equal(ShortVideoBehavior.Skip, loaded.ShortVideoBehavior);
            Assert.Equal(DecodeMode.CpuOnly, loaded.DecodeMode);
            Assert.Equal(KeepPriority.LargestFile, loaded.KeepPriority);
            Assert.Equal(@"C:\Tools\ffmpeg.exe", loaded.CustomFfmpegFullPath);
            Assert.Equal(@"D:\_quarantine", loaded.LastQuarantineFolder);
            Assert.Equal(@"D:\Videos\Downloads", loaded.LastBrowseFolder);
            Assert.Equal(1440, loaded.WindowWidth);
            Assert.Equal(900, loaded.WindowHeight);
            Assert.Equal(120, loaded.WindowX);
            Assert.Equal(80, loaded.WindowY);
            Assert.True(loaded.IsWindowMaximized);
            Assert.False(loaded.IsNavPaneOpen);
            Assert.Equal("visual", loaded.LastActiveFilterTag);

            // Verify undersized dimensions are clamped to safe minimums on sync save/load
            loaded.WindowWidth = 200;
            loaded.WindowHeight = 150;
            DejaVid.Core.Storage.SettingsStore.SaveSync(loaded, path);
            var clamped = DejaVid.Core.Storage.SettingsStore.LoadSync(path);
            Assert.Equal(DejaVid.Core.Storage.SettingsStore.MinWindowWidth, clamped.WindowWidth);
            Assert.Equal(DejaVid.Core.Storage.SettingsStore.MinWindowHeight, clamped.WindowHeight);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void FfmpegDownloader_ExtractToolsFromZip_ExtractsFfmpegAndFfprobe()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"dejavid_zip_{Guid.NewGuid():N}");
        var zipPath = Path.Combine(tempRoot, "release.zip");
        var outDir = Path.Combine(tempRoot, "extracted");
        Directory.CreateDirectory(tempRoot);

        try
        {
            using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                var ffEntry = zip.CreateEntry("ffmpeg-7.1-essentials/bin/ffmpeg.exe");
                using (var w = new StreamWriter(ffEntry.Open())) w.Write("mock-ffmpeg");

                var fpEntry = zip.CreateEntry("ffmpeg-7.1-essentials/bin/ffprobe.exe");
                using (var w = new StreamWriter(fpEntry.Open())) w.Write("mock-ffprobe");

                var docEntry = zip.CreateEntry("ffmpeg-7.1-essentials/README.txt");
                using (var w = new StreamWriter(docEntry.Open())) w.Write("ignore-me");
            }

            var ffmpegPath = FfmpegDownloader.ExtractToolsFromZip(zipPath, outDir);

            Assert.Equal(Path.Combine(outDir, "ffmpeg.exe"), ffmpegPath);
            Assert.True(File.Exists(Path.Combine(outDir, "ffmpeg.exe")));
            Assert.True(File.Exists(Path.Combine(outDir, "ffprobe.exe")));
            Assert.False(File.Exists(Path.Combine(outDir, "README.txt")));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void FolderScanner_RespectsExcludedFoldersExtensionsAndMinFileSize()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dejavid_filter_{Guid.NewGuid():N}");
        var keepDir = Path.Combine(root, "keep");
        var quarantineDir = Path.Combine(root, "_quarantine");
        Directory.CreateDirectory(keepDir);
        Directory.CreateDirectory(quarantineDir);

        try
        {
            var bigMp4 = Path.Combine(keepDir, "big.mp4");
            var tinyMp4 = Path.Combine(keepDir, "tiny.mp4");
            var bigMkv = Path.Combine(keepDir, "big.mkv");
            var quarantinedMp4 = Path.Combine(quarantineDir, "skip_me.mp4");

            File.WriteAllBytes(bigMp4, new byte[4096]);
            File.WriteAllBytes(tinyMp4, new byte[128]);
            File.WriteAllBytes(bigMkv, new byte[4096]);
            File.WriteAllBytes(quarantinedMp4, new byte[4096]);

            var scanner = new FolderScanner();
            var found = scanner.DiscoverVideos(new ScanOptions
            {
                Folders = [root],
                IncludeSubfolders = true,
                ExcludedFolderNames = ["_quarantine"],
                IncludedExtensions = ["mp4"],
                MinFileSizeBytes = 1024
            });

            Assert.Single(found);
            Assert.Equal(Path.GetFullPath(bigMp4), found[0].Path);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SettingsStore_ClampsOutOfRangeAdvancedSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dejavid_adv_{Guid.NewGuid():N}.json");
        try
        {
            var raw = new DejaVid.Core.Storage.AppSettings
            {
                MaxConcurrency = 99,
                DurationToleranceSeconds = 999,
                KeyframeCount = 1,
                TrimmedSampleIntervalSeconds = 0.01,
                TrimmedMaxFrames = 500,
                MinDurationSeconds = -5,
                MinFileSizeMb = 9999,
                UseLowProcessPriority = false,
                GenerateThumbnails = false,
                CustomFpcalcPath = @"C:\Tools\fpcalc.exe",
                ExcludedFolderNamesText = "_quarantine, temp",
                IncludedExtensionsText = ".mp4, .mkv"
            };

            DejaVid.Core.Storage.SettingsStore.SaveSync(raw, path);
            var loaded = DejaVid.Core.Storage.SettingsStore.LoadSync(path);

            Assert.Equal(16, loaded.MaxConcurrency);
            Assert.Equal(15.0, loaded.DurationToleranceSeconds);
            Assert.Equal(3, loaded.KeyframeCount);
            Assert.Equal(0.5, loaded.TrimmedSampleIntervalSeconds);
            Assert.Equal(120, loaded.TrimmedMaxFrames);
            Assert.Equal(0, loaded.MinDurationSeconds);
            Assert.Equal(500, loaded.MinFileSizeMb);
            Assert.False(loaded.UseLowProcessPriority);
            Assert.False(loaded.GenerateThumbnails);
            Assert.Equal(@"C:\Tools\fpcalc.exe", loaded.CustomFpcalcPath);
            Assert.Equal("_quarantine, temp", loaded.ExcludedFolderNamesText);
            Assert.Equal(".mp4, .mkv", loaded.IncludedExtensionsText);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
