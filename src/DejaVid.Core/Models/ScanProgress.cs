namespace DejaVid.Core.Models;

public enum ScanStage
{
    DiscoveringFiles = 0,
    ExactHashing = 1,
    ExtractingFingerprints = 2,
    Matching = 3,
    Completed = 4
}

public sealed record ScanWarning(string FilePath, string Message);

public sealed record ScanLogEntry(string Category, string Message)
{
    public string Formatted => $"[{Category}] {Message}";
}

public sealed record ScanProgress
{
    public ScanStage Stage { get; init; }
    public string CurrentFile { get; init; } = string.Empty;
    public int ProcessedCount { get; init; }
    public int TotalCount { get; init; }
    public int CacheHits { get; init; }
    public int GroupsFound { get; init; }
    public long RecoverableBytes { get; init; }
    public TimeSpan? EstimatedRemaining { get; init; }
    public string? StatusNote { get; init; }
    public ScanLogEntry? LogEntry { get; init; }

    public double Percent => TotalCount > 0 ? Math.Clamp((double)ProcessedCount / TotalCount * 100.0, 0, 100) : 0;
}

public sealed class ScanResult
{
    public IReadOnlyList<DuplicateGroup> Groups { get; init; } = Array.Empty<DuplicateGroup>();
    public int TotalVideosScanned { get; init; }
    public int CacheHits { get; init; }
    public IReadOnlyList<ScanWarning> Warnings { get; init; } = Array.Empty<ScanWarning>();
    public TimeSpan Elapsed { get; init; }
    public long TotalRecoverableBytes => Groups.Sum(g => g.RecoverableBytes);
}
