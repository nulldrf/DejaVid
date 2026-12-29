using System.Numerics;

namespace DejaVid.Core.Scanning;

/// <summary>
/// Resolution-independent 64-bit difference hash (dHash) computed directly on 9x8 raw grayscale frames.
/// Zero external imaging dependencies: ffmpeg downscales directly to 9x8 gray bytes.
/// </summary>
public static class PerceptualHasher
{
    public const int GridWidth = 9;
    public const int GridHeight = 8;
    public const int RawFrameBytes = GridWidth * GridHeight; // 72 bytes

    /// <summary>
    /// Computes a 64-bit horizontal gradient dHash from a 9x8 grayscale byte span.
    /// </summary>
    public static ulong ComputeDHash(ReadOnlySpan<byte> gray9x8)
    {
        if (gray9x8.Length < RawFrameBytes)
        {
            throw new ArgumentException($"Expected at least {RawFrameBytes} grayscale bytes.", nameof(gray9x8));
        }

        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < GridHeight; y++)
        {
            var rowOffset = y * GridWidth;
            for (var x = 0; x < GridWidth - 1; x++)
            {
                if (gray9x8[rowOffset + x] > gray9x8[rowOffset + x + 1])
                {
                    hash |= 1UL << bit;
                }
                bit++;
            }
        }

        return hash;
    }

    /// <summary>
    /// Computes the horizontally mirrored 64-bit dHash directly from the same 9x8 grayscale frame
    /// without running a second ffmpeg pass.
    /// </summary>
    public static ulong ComputeMirroredDHash(ReadOnlySpan<byte> gray9x8)
    {
        if (gray9x8.Length < RawFrameBytes)
        {
            throw new ArgumentException($"Expected at least {RawFrameBytes} grayscale bytes.", nameof(gray9x8));
        }

        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < GridHeight; y++)
        {
            var rowOffset = y * GridWidth;
            for (var x = 0; x < GridWidth - 1; x++)
            {
                var mirroredLeft = gray9x8[rowOffset + (GridWidth - 1 - x)];
                var mirroredRight = gray9x8[rowOffset + (GridWidth - 2 - x)];
                if (mirroredLeft > mirroredRight)
                {
                    hash |= 1UL << bit;
                }
                bit++;
            }
        }

        return hash;
    }

    /// <summary>
    /// Returns true if the 9x8 frame is nearly uniform (e.g., solid black fade frame),
    /// which would otherwise produce weak/noisy hashes.
    /// </summary>
    public static bool IsLowVarianceFrame(ReadOnlySpan<byte> gray9x8, byte minRange = 8)
    {
        if (gray9x8.Length < RawFrameBytes)
        {
            return true;
        }

        byte min = 255;
        byte max = 0;
        for (var i = 0; i < RawFrameBytes; i++)
        {
            var v = gray9x8[i];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        return (max - min) < minRange;
    }

    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    public static double Similarity(ulong a, ulong b) => 1.0 - (BitOperations.PopCount(a ^ b) / 64.0);

    /// <summary>
    /// Compares two aligned frame-hash sequences of equal or similar length.
    /// Uses mean similarity across paired positions, tolerating ±1-frame minor keyframe jitter.
    /// </summary>
    public static double CompareSequences(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0.0;
        }

        var count = Math.Min(a.Length, b.Length);
        double directSum = 0;
        for (var i = 0; i < count; i++)
        {
            directSum += Similarity(a[i], b[i]);
        }

        return directSum / count;
    }

    /// <summary>
    /// Slides the shorter frame sequence across the longer sequence to detect trimmed / partial clips.
    /// Requires at least <paramref name="minOverlapFrames"/> overlapping frames.
    /// </summary>
    public static double CompareSubsequence(
        ReadOnlySpan<ulong> a,
        ReadOnlySpan<ulong> b,
        int minOverlapFrames = 3)
    {
        if (a.Length < minOverlapFrames || b.Length < minOverlapFrames)
        {
            return 0.0;
        }

        var shorter = a.Length <= b.Length ? a : b;
        var longer = a.Length <= b.Length ? b : a;

        var maxOffset = longer.Length - shorter.Length;
        double best = 0.0;

        for (var offset = 0; offset <= maxOffset; offset++)
        {
            double sum = 0;
            for (var i = 0; i < shorter.Length; i++)
            {
                sum += Similarity(shorter[i], longer[offset + i]);
            }

            var avg = sum / shorter.Length;
            if (avg > best)
            {
                best = avg;
            }
        }

        return best;
    }

    public static byte[] PackHashes(ReadOnlySpan<ulong> hashes)
    {
        if (hashes.Length == 0)
        {
            return Array.Empty<byte>();
        }

        var bytes = new byte[hashes.Length * sizeof(ulong)];
        Buffer.BlockCopy(hashes.ToArray(), 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static ulong[] UnpackHashes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length % sizeof(ulong) != 0)
        {
            return Array.Empty<ulong>();
        }

        var hashes = new ulong[bytes.Length / sizeof(ulong)];
        Buffer.BlockCopy(bytes, 0, hashes, 0, bytes.Length);
        return hashes;
    }
}
