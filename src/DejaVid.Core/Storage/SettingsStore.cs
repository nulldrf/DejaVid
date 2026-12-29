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
    public string LastQuarantineFolder { get; set; } = string.Empty;
    public string LastBrowseFolder { get; set; } = string.Empty;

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
    }
}
