using DejaVid.Core.Models;

namespace DejaVid.Core.Scanning;

public sealed record ResolvedMediaTools(
    string? FfmpegLitePath,
    string? FfprobeLitePath,
    string? FfmpegFullPath,
    string? FfprobeFullPath,
    string? FpcalcPath)
{
    public bool HasAnyFfmpeg => !string.IsNullOrWhiteSpace(FfmpegLitePath) || !string.IsNullOrWhiteSpace(FfmpegFullPath);
    public bool HasFullFfmpeg => !string.IsNullOrWhiteSpace(FfmpegFullPath);
    public bool HasFpcalc => !string.IsNullOrWhiteSpace(FpcalcPath);
}

public sealed class FfmpegResolver
{
    private readonly string _baseDirectory;

    public FfmpegResolver(string? baseDirectory = null)
    {
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    public ResolvedMediaTools Resolve(ScanOptions? options = null)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : string.Empty;

        var liteFfmpeg = FirstExisting(
            options?.CustomFfmpegLitePath,
            Path.Combine(_baseDirectory, "Tools", "ffmpeg-lite", $"ffmpeg{exe}"),
            FindOnPath($"ffmpeg{exe}"));

        var liteFfprobe = FirstExisting(
            SiblingTool(liteFfmpeg, $"ffprobe{exe}"),
            Path.Combine(_baseDirectory, "Tools", "ffmpeg-lite", $"ffprobe{exe}"),
            FindOnPath($"ffprobe{exe}"));

        var localAppFullDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DejaVid",
            "Tools",
            "ffmpeg-full");

        var fullFfmpeg = FirstExisting(
            options?.CustomFfmpegFullPath,
            Path.Combine(_baseDirectory, "Tools", "ffmpeg-full", $"ffmpeg{exe}"),
            Path.Combine(localAppFullDir, $"ffmpeg{exe}"));

        // Avoid treating the exact same binary as a separate fallback
        if (string.Equals(liteFfmpeg, fullFfmpeg, StringComparison.OrdinalIgnoreCase))
        {
            fullFfmpeg = null;
        }

        var fullFfprobe = FirstExisting(
            SiblingTool(fullFfmpeg, $"ffprobe{exe}"),
            Path.Combine(_baseDirectory, "Tools", "ffmpeg-full", $"ffprobe{exe}"),
            Path.Combine(localAppFullDir, $"ffprobe{exe}"));

        var fpcalc = FirstExisting(
            options?.CustomFpcalcPath,
            Path.Combine(_baseDirectory, "Tools", "fpcalc", $"fpcalc{exe}"),
            FindOnPath($"fpcalc{exe}"));

        return new ResolvedMediaTools(liteFfmpeg, liteFfprobe, fullFfmpeg, fullFfprobe, fpcalc);
    }

    /// <summary>
    /// Returns ordered candidate ffmpeg executable paths for a given video file.
    /// Common formats try built-in ffmpeg-lite first and fall back to ffmpeg-full.
    /// Rare extensions prefer ffmpeg-full if installed, falling back to ffmpeg-lite.
    /// </summary>
    public IReadOnlyList<(string Path, bool IsFull)> GetOrderedFfmpegCandidates(string videoPath, ResolvedMediaTools tools)
    {
        var ext = Path.GetExtension(videoPath);
        var preferFull = FolderScanner.ExtendedFullExtensions.Contains(ext);
        var list = new List<(string Path, bool IsFull)>(2);

        if (preferFull)
        {
            if (!string.IsNullOrWhiteSpace(tools.FfmpegFullPath))
            {
                list.Add((tools.FfmpegFullPath, true));
            }
            if (!string.IsNullOrWhiteSpace(tools.FfmpegLitePath))
            {
                list.Add((tools.FfmpegLitePath, false));
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(tools.FfmpegLitePath))
            {
                list.Add((tools.FfmpegLitePath, false));
            }
            if (!string.IsNullOrWhiteSpace(tools.FfmpegFullPath))
            {
                list.Add((tools.FfmpegFullPath, true));
            }
        }

        return list;
    }

    public IReadOnlyList<(string Path, bool IsFull)> GetOrderedFfprobeCandidates(string videoPath, ResolvedMediaTools tools)
    {
        var ext = Path.GetExtension(videoPath);
        var preferFull = FolderScanner.ExtendedFullExtensions.Contains(ext);
        var list = new List<(string Path, bool IsFull)>(2);

        if (preferFull)
        {
            if (!string.IsNullOrWhiteSpace(tools.FfprobeFullPath))
            {
                list.Add((tools.FfprobeFullPath, true));
            }
            if (!string.IsNullOrWhiteSpace(tools.FfprobeLitePath))
            {
                list.Add((tools.FfprobeLitePath, false));
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(tools.FfprobeLitePath))
            {
                list.Add((tools.FfprobeLitePath, false));
            }
            if (!string.IsNullOrWhiteSpace(tools.FfprobeFullPath))
            {
                list.Add((tools.FfprobeFullPath, true));
            }
        }

        return list;
    }

    /// <summary>
    /// Returns ordered hardware-acceleration argument sets to attempt for a given <see cref="DecodeMode"/>.
    /// Always ends with pure CPU (empty array) so unsupported drivers/codecs fall back gracefully.
    /// </summary>
    public static IReadOnlyList<string[]> GetDecodeAttempts(DecodeMode mode)
    {
        if (mode == DecodeMode.CpuOnly)
        {
            return new[] { Array.Empty<string>() };
        }

        if (OperatingSystem.IsWindows())
        {
            return mode == DecodeMode.GpuPreferred
                ? new[]
                {
                    new[] { "-hwaccel", "d3d11va" },
                    new[] { "-hwaccel", "auto" },
                    Array.Empty<string>()
                }
                : new[]
                {
                    new[] { "-hwaccel", "d3d11va" },
                    Array.Empty<string>()
                };
        }

        // Non-Windows test/dev environments
        return mode == DecodeMode.GpuPreferred
            ? new[] { new[] { "-hwaccel", "auto" }, Array.Empty<string>() }
            : new[] { Array.Empty<string>() };
    }

    private static string? SiblingTool(string? toolPath, string siblingFileName)
    {
        if (string.IsNullOrWhiteSpace(toolPath))
        {
            return null;
        }

        var dir = Path.GetDirectoryName(toolPath);
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, siblingFileName);
    }

    private static string? FirstExisting(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
            {
                return Path.GetFullPath(c);
            }
        }
        return null;
    }

    private static string? FindOnPath(string fileName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), fileName);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            catch
            {
                // Ignore malformed PATH segments
            }
        }

        return null;
    }
}
