using System.Text.Json;
using DejaVid.Core.Models;

namespace DejaVid.Core.Storage;

public sealed class AppSettings
{
    // Scan configuration
    public List<string> Folders { get; set; } = new();
    public bool IncludeSubfolders { get; set; } = true;

    public bool EnableExactMatch { get; set; } = true;
    public bool EnableVisualMatch { get; set; } = true;
    public bool EnableMirroredCheck { get; set; } = false;
    public bool EnableWatermarkTolerant { get; set; } = false;
    public bool EnableTrimmedClipMatch { get; set; } = false;
    public bool EnableAudioFingerprint { get; set; } = false;

    public double SimilarityThresholdPercent { get; set; } = 92;
    public TimeRangeMode TimeRangeMode { get; set; } = TimeRangeMode.Full;
    public string StartTimeText { get; set; } = "01:00";
    public string EndTimeText { get; set; } = "03:00";
    public ShortVideoBehavior ShortVideoBehavior { get; set; } = ShortVideoBehavior.FallbackToFull;
    public DecodeMode DecodeMode { get; set; } = DecodeMode.Auto;
    public KeepPriority KeepPriority { get; set; } = KeepPriority.HighestQuality;

    // Tools & cleanup paths
    public string CustomFfmpegFullPath { get; set; } = string.Empty;
    public string CustomFpcalcPath { get; set; } = string.Empty;
    public string LastQuarantineFolder { get; set; } = string.Empty;
    public string LastBrowseFolder { get; set; } = string.Empty;

    // Advanced performance, sampling & filtering settings
    public int MaxConcurrency { get; set; } = 0; // 0 = Auto (ProcessorCount / 2)
    public bool UseLowProcessPriority { get; set; } = true;
    public double DurationToleranceSeconds { get; set; } = 2.5;
    public int KeyframeCount { get; set; } = 5;
    public double TrimmedSampleIntervalSeconds { get; set; } = 2.5;
    public int TrimmedMaxFrames { get; set; } = 32;
    public double MinDurationSeconds { get; set; } = 0;
    public double MinFileSizeMb { get; set; } = 0;
    public string ExcludedFolderNamesText { get; set; } = "_quarantine, $RECYCLE.BIN, System Volume Information";
    public string IncludedExtensionsText { get; set; } = string.Empty;
    public bool GenerateThumbnails { get; set; } = true;

    // Remembered Window & UI layout state
    public int WindowWidth { get; set; } = 1180;
    public int WindowHeight { get; set; } = 780;
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool IsWindowMaximized { get; set; } = false;
    public bool IsNavPaneOpen { get; set; } = true;
    public string LastActiveFilterTag { get; set; } = "all";
}

public static class SettingsStore
{
    public const int MinWindowWidth = 820;
    public const int MinWindowHeight = 560;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static async Task<AppSettings> LoadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return new AppSettings();
        }

        try
        {
            var json = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            ClampWindowBounds(loaded);
            return loaded;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static AppSettings LoadSync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new AppSettings();
        }

        try
        {
            var json = File.ReadAllText(filePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            ClampWindowBounds(loaded);
            return loaded;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static async Task SaveAsync(AppSettings settings, string filePath, CancellationToken cancellationToken = default)
    {
        ClampWindowBounds(settings);
        var fullPath = Path.GetFullPath(filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        await File.WriteAllTextAsync(tmpPath, json, cancellationToken).ConfigureAwait(false);
        File.Move(tmpPath, fullPath, overwrite: true);
    }

    public static void SaveSync(AppSettings settings, string filePath)
    {
        ClampWindowBounds(settings);
        var fullPath = Path.GetFullPath(filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, fullPath, overwrite: true);
    }

    public static void ClampWindowBounds(AppSettings settings)
    {
        settings.WindowWidth = Math.Max(MinWindowWidth, settings.WindowWidth);
        settings.WindowHeight = Math.Max(MinWindowHeight, settings.WindowHeight);
        settings.SimilarityThresholdPercent = Math.Clamp(settings.SimilarityThresholdPercent, 85, 99);
        settings.MaxConcurrency = Math.Clamp(settings.MaxConcurrency, 0, 16);
        settings.DurationToleranceSeconds = Math.Clamp(settings.DurationToleranceSeconds, 0.5, 15.0);
        settings.KeyframeCount = Math.Clamp(settings.KeyframeCount, 3, 15);
        settings.TrimmedSampleIntervalSeconds = Math.Clamp(settings.TrimmedSampleIntervalSeconds, 0.5, 10.0);
        settings.TrimmedMaxFrames = Math.Clamp(settings.TrimmedMaxFrames, 8, 120);
        settings.MinDurationSeconds = Math.Clamp(settings.MinDurationSeconds, 0, 600);
        settings.MinFileSizeMb = Math.Clamp(settings.MinFileSizeMb, 0, 500);
    }
}
