using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using DejaVid.Core.Models;

namespace DejaVid.Core.Scanning;

public sealed class AudioFingerprinter
{
    public async Task<int[]> ExtractFingerprintAsync(
        VideoFile video,
        ScanOptions options,
        ResolvedMediaTools tools,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tools.FpcalcPath))
        {
            return Array.Empty<int>();
        }

        var window = options.TimeRange.ResolveWindow(video.DurationSec > 0 ? video.DurationSec : 120);
        var lengthSec = window is null
            ? 120
            : Math.Clamp((int)Math.Ceiling(window.Value.EndSec - window.Value.StartSec), 10, 120);

        var psi = new ProcessStartInfo
        {
            FileName = tools.FpcalcPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-raw");
        psi.ArgumentList.Add("-json");
        psi.ArgumentList.Add("-length");
        psi.ArgumentList.Add(lengthSec.ToString());
        psi.ArgumentList.Add(video.Path);

        using var process = Process.Start(psi);
        if (process is null)
        {
            return Array.Empty<int>();
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        _ = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            return Array.Empty<int>();
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            if (!doc.RootElement.TryGetProperty("fingerprint", out var fpProp) ||
                fpProp.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<int>();
            }

            var values = new List<int>();
            foreach (var elem in fpProp.EnumerateArray())
            {
                if (elem.TryGetInt32(out var val))
                {
                    values.Add(val);
                }
                else if (elem.TryGetUInt32(out var uval))
                {
                    values.Add(unchecked((int)uval));
                }
            }

            return values.ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<int>();
        }
    }

    /// <summary>
    /// Computes best bit-level similarity across small time offsets between two Chromaprint raw integer fingerprints.
    /// </summary>
    public static double CompareFingerprints(ReadOnlySpan<int> a, ReadOnlySpan<int> b, int maxShift = 16)
    {
        const int minOverlap = 16;
        if (a.Length < minOverlap || b.Length < minOverlap)
        {
            return 0.0;
        }

        double best = 0.0;
        for (var shift = -maxShift; shift <= maxShift; shift++)
        {
            var startA = Math.Max(0, shift);
            var startB = Math.Max(0, -shift);
            var overlap = Math.Min(a.Length - startA, b.Length - startB);
            if (overlap < minOverlap)
            {
                continue;
            }

            long diffBits = 0;
            for (var i = 0; i < overlap; i++)
            {
                var xor = (uint)(a[startA + i] ^ b[startB + i]);
                diffBits += BitOperations.PopCount(xor);
            }

            var similarity = 1.0 - (diffBits / (overlap * 32.0));
            if (similarity > best)
            {
                best = similarity;
            }
        }

        return best;
    }

    public static string Serialize(ReadOnlySpan<int> fp) =>
        fp.Length == 0 ? string.Empty : string.Join(',', fp.ToArray());

    public static int[] Deserialize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<int>();
        }

        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var result = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            int.TryParse(parts[i], out result[i]);
        }
        return result;
    }
}
