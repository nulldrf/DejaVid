using System.IO.Compression;

namespace DejaVid.Core.Scanning;

public sealed class FfmpegDownloader
{
    public const string DefaultWindowsFullZipUrl =
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    private readonly HttpClient _http;

    public FfmpegDownloader(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient();
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("DejaVid/1.0");
        }
    }

    /// <summary>
    /// Downloads a Windows ffmpeg zip release and extracts ffmpeg.exe (and ffprobe.exe if present) into <paramref name="destinationDir"/>.
    /// Returns the full path to the extracted ffmpeg executable.
    /// </summary>
    public async Task<string> DownloadAndExtractAsync(
        string destinationDir,
        string? downloadUrl = null,
        IProgress<double>? progressPercent = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDir);
        var url = string.IsNullOrWhiteSpace(downloadUrl) ? DefaultWindowsFullZipUrl : downloadUrl;
        var tempZip = Path.Combine(destinationDir, $"ffmpeg_dl_{Guid.NewGuid():N}.zip");

        try
        {
            using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength;

                await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    readTotal += bytesRead;
                    if (totalBytes is > 0)
                    {
                        progressPercent?.Report(Math.Clamp((double)readTotal / totalBytes.Value * 95.0, 0, 95));
                    }
                }
            }

            var ffmpegPath = ExtractToolsFromZip(tempZip, destinationDir);
            progressPercent?.Report(100.0);
            return ffmpegPath;
        }
        finally
        {
            try
            {
                if (File.Exists(tempZip)) File.Delete(tempZip);
            }
            catch
            {
                // Ignore temp cleanup failure
            }
        }
    }

    /// <summary>
    /// Extracts ffmpeg(.exe) and ffprobe(.exe) from a downloaded archive into <paramref name="destinationDir"/>.
    /// </summary>
    public static string ExtractToolsFromZip(string zipPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        string? extractedFfmpeg = null;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var fileName = Path.GetFileName(entry.FullName);
            if (string.IsNullOrWhiteSpace(fileName)) continue;

            var isFfmpeg = fileName.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase)
                        || fileName.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase);
            var isFfprobe = fileName.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase)
                         || fileName.Equals("ffprobe", StringComparison.OrdinalIgnoreCase);

            if (!isFfmpeg && !isFfprobe) continue;

            var targetPath = Path.Combine(destinationDir, fileName);
            entry.ExtractToFile(targetPath, overwrite: true);
            if (isFfmpeg)
            {
                extractedFfmpeg = targetPath;
            }
        }

        if (string.IsNullOrWhiteSpace(extractedFfmpeg))
        {
            throw new InvalidDataException("Archive did not contain an ffmpeg executable.");
        }

        return extractedFfmpeg;
    }
}
