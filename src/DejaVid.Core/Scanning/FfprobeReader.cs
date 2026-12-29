using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DejaVid.Core.Models;

namespace DejaVid.Core.Scanning;

public sealed partial class FfprobeReader
{
    private readonly FfmpegResolver _resolver;

    public FfprobeReader(FfmpegResolver resolver)
    {
        _resolver = resolver;
    }

    public async Task<bool> PopulateMetadataAsync(
        VideoFile video,
        ResolvedMediaTools tools,
        CancellationToken cancellationToken = default)
    {
        // 1. Try ffprobe (lite -> full or full -> lite depending on extension)
        foreach (var (probePath, isFull) in _resolver.GetOrderedFfprobeCandidates(video.Path, tools))
        {
            if (await TryReadWithFfprobeAsync(probePath, video, cancellationToken).ConfigureAwait(false))
            {
                video.UsedFallbackFullFfmpeg |= isFull;
                return true;
            }
        }

        // 2. Fallback: parse `ffmpeg -i <file>` stderr so stripped ffmpeg-lite doesn't even require ffprobe.exe
        foreach (var (ffmpegPath, isFull) in _resolver.GetOrderedFfmpegCandidates(video.Path, tools))
        {
            if (await TryReadWithFfmpegInspectAsync(ffmpegPath, video, cancellationToken).ConfigureAwait(false))
            {
                video.UsedFallbackFullFfmpeg |= isFull;
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> TryReadWithFfprobeAsync(
        string ffprobePath,
        VideoFile video,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffprobePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("quiet");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add(video.Path);

        using var process = Process.Start(psi);
        if (process is null)
        {
            return false;
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        _ = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;

            if (root.TryGetProperty("format", out var format))
            {
                if (format.TryGetProperty("duration", out var durProp) &&
                    double.TryParse(durProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dur))
                {
                    video.DurationSec = dur;
                }

                if (format.TryGetProperty("bit_rate", out var brProp) &&
                    long.TryParse(brProp.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var br))
                {
                    video.BitrateBps = br;
                }
            }

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (!stream.TryGetProperty("codec_type", out var typeProp) ||
                        !string.Equals(typeProp.GetString(), "video", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (stream.TryGetProperty("width", out var wProp) && wProp.TryGetInt32(out var w))
                    {
                        video.Width = w;
                    }
                    if (stream.TryGetProperty("height", out var hProp) && hProp.TryGetInt32(out var h))
                    {
                        video.Height = h;
                    }
                    if (stream.TryGetProperty("codec_name", out var cProp))
                    {
                        video.Codec = (cProp.GetString() ?? string.Empty).ToUpperInvariant();
                    }
                    if (video.DurationSec <= 0 &&
                        stream.TryGetProperty("duration", out var sDurProp) &&
                        double.TryParse(sDurProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sDur))
                    {
                        video.DurationSec = sDur;
                    }
                    if (video.BitrateBps <= 0 &&
                        stream.TryGetProperty("bit_rate", out var sBrProp) &&
                        long.TryParse(sBrProp.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sBr))
                    {
                        video.BitrateBps = sBr;
                    }

                    var fpsString = stream.TryGetProperty("avg_frame_rate", out var avgFps)
                        ? avgFps.GetString()
                        : (stream.TryGetProperty("r_frame_rate", out var rFps) ? rFps.GetString() : null);

                    var parsedFps = ParseFraction(fpsString);
                    if (parsedFps > 0 && parsedFps < 1000)
                    {
                        video.Fps = Math.Round(parsedFps, 2);
                    }

                    break;
                }
            }

            return video.DurationSec > 0 && video.Width > 0 && video.Height > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<bool> TryReadWithFfmpegInspectAsync(
        string ffmpegPath,
        VideoFile video,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(video.Path);

        using var process = Process.Start(psi);
        if (process is null)
        {
            return false;
        }

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        _ = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(stderr))
        {
            return false;
        }

        var durMatch = DurationRegex().Match(stderr);
        if (durMatch.Success)
        {
            var hours = int.Parse(durMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var mins = int.Parse(durMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            var secs = double.Parse(durMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            video.DurationSec = hours * 3600 + mins * 60 + secs;
        }

        var brMatch = BitrateRegex().Match(stderr);
        if (brMatch.Success && long.TryParse(brMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps))
        {
            video.BitrateBps = kbps * 1000L;
        }

        var streamMatch = VideoStreamRegex().Match(stderr);
        if (streamMatch.Success)
        {
            video.Codec = streamMatch.Groups["codec"].Value.ToUpperInvariant();
            video.Width = int.Parse(streamMatch.Groups["w"].Value, CultureInfo.InvariantCulture);
            video.Height = int.Parse(streamMatch.Groups["h"].Value, CultureInfo.InvariantCulture);
        }

        var fpsMatch = FpsRegex().Match(stderr);
        if (fpsMatch.Success && double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps))
        {
            video.Fps = Math.Round(fps, 2);
        }

        return video.DurationSec > 0 && video.Width > 0 && video.Height > 0;
    }

    private static double ParseFraction(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var parts = value.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) &&
            den > 0)
        {
            return num / den;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"bitrate:\s*(\d+)\s*kb/s", RegexOptions.Compiled)]
    private static partial Regex BitrateRegex();

    [GeneratedRegex(@"Video:\s*(?<codec>[a-zA-Z0-9_]+).*?,\s*(?<w>\d{2,5})x(?<h>\d{2,5})", RegexOptions.Compiled)]
    private static partial Regex VideoStreamRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*fps", RegexOptions.Compiled)]
    private static partial Regex FpsRegex();
}
