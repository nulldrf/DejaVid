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
        return DiscoverVideos(new ScanOptions
        {
            Folders = folders.ToArray(),
            IncludeSubfolders = includeSubfolders
        }, warnings, cancellationToken);
    }

    public IReadOnlyList<VideoFile> DiscoverVideos(
        ScanOptions options,
        List<ScanWarning>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var allowedExtensions = BuildExtensionSet(options.IncludedExtensions);
        var excludedFolders = new HashSet<string>(
            options.ExcludedFolderNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);
        var minFileSize = Math.Max(0, options.MinFileSizeBytes);

        var seen = new HashSet<string>(comparer);
        var results = new List<VideoFile>();

        foreach (var rawFolder in options.Folders)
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

            ScanDirectory(folder, options.IncludeSubfolders, allowedExtensions, excludedFolders, minFileSize, seen, results, warnings, cancellationToken);
        }

        return results;
    }

    public static HashSet<string> BuildExtensionSet(IReadOnlyList<string>? customExtensions)
    {
        if (customExtensions is null || customExtensions.Count == 0)
        {
            return AllVideoExtensions;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in customExtensions)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            if (!trimmed.StartsWith('.')) trimmed = "." + trimmed;
            set.Add(trimmed);
        }

        return set.Count > 0 ? set : AllVideoExtensions;
    }

    private static void ScanDirectory(
        string directory,
        bool recursive,
        HashSet<string> allowedExtensions,
        HashSet<string> excludedFolders,
        long minFileSizeBytes,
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
            if (!allowedExtensions.Contains(ext))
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
                if (!info.Exists || info.Length == 0 || info.Length < minFileSizeBytes)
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
            var dirName = Path.GetFileName(sub.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(dirName) && excludedFolders.Contains(dirName))
            {
                continue;
            }

            ScanDirectory(sub, recursive: true, allowedExtensions, excludedFolders, minFileSizeBytes, seen, results, warnings, cancellationToken);
        }
    }
}
