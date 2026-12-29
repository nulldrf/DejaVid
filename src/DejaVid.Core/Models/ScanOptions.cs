using System.Globalization;

namespace DejaVid.Core.Models;

public enum TimeRangeMode
{
    Full = 0,
    StartAfter = 1,
    CustomRange = 2
}

public enum ShortVideoBehavior
{
    FallbackToFull = 0,
    Skip = 1
}

public enum DecodeMode
{
    Auto = 0,
    CpuOnly = 1,
    GpuPreferred = 2
}

public enum KeepPriority
{
    HighestQuality = 0,
    LargestFile = 1,
    NewestModified = 2,
    OldestModified = 3
}

public sealed record ScanTimeRange
{
    public TimeRangeMode Mode { get; init; } = TimeRangeMode.Full;
    public TimeSpan StartOffset { get; init; } = TimeSpan.Zero;
    public TimeSpan? EndOffset { get; init; }
    public ShortVideoBehavior ShortVideoBehavior { get; init; } = ShortVideoBehavior.FallbackToFull;

    public static ScanTimeRange Full => new();

    public static ScanTimeRange StartAfter(TimeSpan start, ShortVideoBehavior shortBehavior = ShortVideoBehavior.FallbackToFull) =>
        new()
        {
            Mode = TimeRangeMode.StartAfter,
            StartOffset = start < TimeSpan.Zero ? TimeSpan.Zero : start,
            ShortVideoBehavior = shortBehavior
        };

    public static ScanTimeRange Custom(TimeSpan start, TimeSpan end, ShortVideoBehavior shortBehavior = ShortVideoBehavior.FallbackToFull)
    {
        if (end <= start)
        {
            throw new ArgumentException("EndOffset must be greater than StartOffset.", nameof(end));
        }

        return new ScanTimeRange
        {
            Mode = TimeRangeMode.CustomRange,
            StartOffset = start < TimeSpan.Zero ? TimeSpan.Zero : start,
            EndOffset = end,
            ShortVideoBehavior = shortBehavior
        };
    }

    /// <summary>
    /// Resolves the effective [startSec, endSec] scan window for a video of <paramref name="durationSec"/>.
    /// Returns null if the video should be skipped under the configured <see cref="ShortVideoBehavior"/>.
    /// </summary>
    public (double StartSec, double EndSec)? ResolveWindow(double durationSec)
    {
        if (durationSec <= 0)
        {
            return null;
        }

        if (Mode == TimeRangeMode.Full)
        {
            return (0, durationSec);
        }

        var startSec = Math.Max(0, StartOffset.TotalSeconds);

        if (Mode == TimeRangeMode.StartAfter)
        {
            if (startSec >= durationSec - 0.25)
            {
                return ShortVideoBehavior == ShortVideoBehavior.Skip ? null : (0, durationSec);
            }

            return (startSec, durationSec);
        }

        // CustomRange
        var endSec = EndOffset?.TotalSeconds ?? durationSec;
        if (endSec <= startSec)
        {
            return null;
        }

        if (durationSec < endSec)
        {
            if (ShortVideoBehavior == ShortVideoBehavior.Skip)
            {
                return null;
            }

            // Fall back to full video when shorter than requested custom window
            return (0, durationSec);
        }

        return (startSec, Math.Min(endSec, durationSec));
    }

    public string ToCacheKey() => Mode switch
    {
        TimeRangeMode.Full => "full",
        TimeRangeMode.StartAfter => string.Create(
            CultureInfo.InvariantCulture,
            $"after:{(int)StartOffset.TotalSeconds}:{(int)ShortVideoBehavior}"),
        TimeRangeMode.CustomRange => string.Create(
            CultureInfo.InvariantCulture,
            $"range:{(int)StartOffset.TotalSeconds}-{(int)(EndOffset?.TotalSeconds ?? 0)}:{(int)ShortVideoBehavior}"),
        _ => "full"
    };
}

public sealed record ScanOptions
{
    public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();
    public bool IncludeSubfolders { get; init; } = true;

    // Pre-scan optional toggles
    public bool EnableExactMatch { get; init; } = true;
    public bool EnableVisualMatch { get; init; } = true;
    public bool EnableMirroredCheck { get; init; } = false;
    public bool EnableWatermarkTolerant { get; init; } = false;
    public bool EnableTrimmedClipMatch { get; init; } = false;
    public bool EnableAudioFingerprint { get; init; } = false;

    // Matching & sampling controls
    public double SimilarityThreshold { get; init; } = 0.92;
    public double DurationToleranceSeconds { get; init; } = 2.5;
    public int KeyframeCount { get; init; } = 5;
    public double TrimmedSampleIntervalSeconds { get; init; } = 2.5;
    public int TrimmedMaxFrames { get; init; } = 32;

    // Region, hardware & performance
    public ScanTimeRange TimeRange { get; init; } = ScanTimeRange.Full;
    public DecodeMode DecodeMode { get; init; } = DecodeMode.Auto;
    public KeepPriority KeepPriority { get; init; } = KeepPriority.HighestQuality;
    public int MaxConcurrency { get; init; } = Math.Max(1, Environment.ProcessorCount / 2);
    public bool UseLowProcessPriority { get; init; } = true;

    // Filters & exclusions
    public double MinDurationSeconds { get; init; } = 0;
    public long MinFileSizeBytes { get; init; } = 0;
    public IReadOnlyList<string> ExcludedFolderNames { get; init; } = DefaultExcludedFolderNames;
    public IReadOnlyList<string> IncludedExtensions { get; init; } = Array.Empty<string>();

    // Paths & output
    public bool GenerateThumbnails { get; init; } = true;
    public string? CacheDatabasePath { get; init; }
    public string? ThumbnailCacheDirectory { get; init; }
    public string? CustomFfmpegLitePath { get; init; }
    public string? CustomFfmpegFullPath { get; init; }
    public string? CustomFpcalcPath { get; init; }

    public static readonly IReadOnlyList<string> DefaultExcludedFolderNames =
        ["_quarantine", "$RECYCLE.BIN", "System Volume Information"];

    public string BuildFingerprintOptionsKey()
    {
        var cropTag = EnableWatermarkTolerant ? "wm10" : "nocrop";
        var modeTag = EnableTrimmedClipMatch
            ? string.Create(CultureInfo.InvariantCulture, $"trim:{TrimmedSampleIntervalSeconds:0.##}:{TrimmedMaxFrames}")
            : string.Create(CultureInfo.InvariantCulture, $"std:{KeyframeCount}");
        return $"v1|{TimeRange.ToCacheKey()}|{cropTag}|{modeTag}";
    }
}
