namespace DejaVid.Core.Models;

public sealed class VideoFile
{
    public required string Path { get; init; }
    public long FileSize { get; init; }
    public long LastWriteUtcTicks { get; init; }

    // Container / stream metadata
    public double DurationSec { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Codec { get; set; } = string.Empty;
    public long BitrateBps { get; set; }
    public double Fps { get; set; }

    // Exact hashes
    public byte[]? PartialHash { get; set; }
    public byte[]? FullHash { get; set; }

    // Visual & audio fingerprints (scoped to active ScanOptions)
    public ulong[] FrameHashes { get; set; } = Array.Empty<ulong>();
    public ulong[] FlipHashes { get; set; } = Array.Empty<ulong>();
    public int[] AudioFingerprint { get; set; } = Array.Empty<int>();
    public string? ThumbnailStripPath { get; set; }

    public bool UsedFallbackFullFfmpeg { get; set; }
    public bool SkippedByTimeRange { get; set; }

    public long PixelCount => (long)Width * Height;
    public string FileName => System.IO.Path.GetFileName(Path);
    public string DirectoryPath => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
    public string ResolutionLabel => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "Unknown";
    public string FpsLabel => Fps > 0 ? $"{Fps:0.##} fps" : "—";
    public string BitrateLabel => BitrateBps > 0 ? $"{BitrateBps / 1_000_000.0:0.0} Mbps" : "—";
    public string FileSizeLabel => FileSize >= 1024L * 1024 * 1024
        ? $"{FileSize / (1024.0 * 1024 * 1024):0.00} GB"
        : $"{FileSize / (1024.0 * 1024):0.0} MB";
    public string DurationLabel
    {
        get
        {
            if (DurationSec <= 0) return "00:00";
            var ts = TimeSpan.FromSeconds(DurationSec);
            return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
        }
    }
    public bool HasThumbnailStrip => !string.IsNullOrWhiteSpace(ThumbnailStripPath) && File.Exists(ThumbnailStripPath);
}
