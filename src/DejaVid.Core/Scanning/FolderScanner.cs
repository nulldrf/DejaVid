using DejaVid.Core.Models;

namespace DejaVid.Core.Scanning;

public sealed class FolderScanner
{
    public static readonly HashSet<string> CommonLiteExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".webm", ".avi", ".mov", ".flv", ".wmv"
    };

    public static readonly HashSet<string> ExtendedFullExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".3gp", ".3g2", ".ogv", ".rm", ".rmvb", ".vob", ".asf", ".divx", ".f4v"
    };

    public static readonly HashSet<string> AllVideoExtensions =
        new(CommonLiteExtensions.Concat(ExtendedFullExtensions), StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<VideoFile> DiscoverVideos(
        IEnumerable<string> folders,
        bool includeSubfolders,
        List<ScanWarning>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var seen = new HashSet<string>(comparer);
        var results = new List<VideoFile>();

        foreach (var rawFolder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawFolder))
            {
                continue;
            }

            var folder = Path.GetFullPath(rawFolder);
            if (!Directory.Exists(folder))
            {
                warnings?.Add(new ScanWarning(folder, "Folder does not exist."));
                continue;
            }

            ScanDirectory(folder, includeSubfolders, seen, results, warnings, cancellationToken);
        }

        return results;
    }

    private static void ScanDirectory(
        string directory,
        bool recursive,
        HashSet<string> seen,
        List<VideoFile> results,
        List<ScanWarning>? warnings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            warnings?.Add(new ScanWarning(directory, $"Cannot read directory: {ex.Message}"));
            return;
        }

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ext = Path.GetExtension(filePath);
            if (!AllVideoExtensions.Contains(ext))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(filePath);
            if (!seen.Add(fullPath))
            {
                continue;
            }

            try
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists || info.Length == 0)
                {
                    continue;
                }

                results.Add(new VideoFile
                {
                    Path = fullPath,
                    FileSize = info.Length,
                    LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks
                });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                warnings?.Add(new ScanWarning(fullPath, $"Cannot inspect file: {ex.Message}"));
            }
        }

        if (!recursive)
        {
            return;
        }

        IEnumerable<string> subdirs;
        try
        {
            subdirs = Directory.EnumerateDirectories(directory);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            warnings?.Add(new ScanWarning(directory, $"Cannot enumerate subdirectories: {ex.Message}"));
            return;
        }

        foreach (var sub in subdirs)
        {
            ScanDirectory(sub, recursive: true, seen, results, warnings, cancellationToken);
        }
    }
}
