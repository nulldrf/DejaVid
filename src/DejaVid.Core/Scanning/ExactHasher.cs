using System.Security.Cryptography;
using DejaVid.Core.Models;

namespace DejaVid.Core.Scanning;

public sealed class ExactHasher
{
    public const int PartialChunkBytes = 64 * 1024; // 64 KB head + 64 KB tail

    /// <summary>
    /// Computes a fast partial SHA-256 over the first 64 KB and last 64 KB of the file (plus file size).
    /// </summary>
    public async Task<byte[]> ComputePartialHashAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: PartialChunkBytes,
            useAsync: true);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var length = stream.Length;
        var lenBytes = BitConverter.GetBytes(length);
        hasher.AppendData(lenBytes);

        var buffer = new byte[PartialChunkBytes];
        var headRead = await ReadAtMostAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
        hasher.AppendData(buffer, 0, headRead);

        if (length > PartialChunkBytes)
        {
            var tailStart = Math.Max(headRead, length - PartialChunkBytes);
            stream.Seek(tailStart, SeekOrigin.Begin);
            var tailRead = await ReadAtMostAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
            hasher.AppendData(buffer, 0, tailRead);
        }

        return hasher.GetHashAndReset();
    }

    /// <summary>
    /// Computes the full SHA-256 hash of a file.
    /// </summary>
    public async Task<byte[]> ComputeFullHashAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 128 * 1024,
            useAsync: true);

        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Populates PartialHash and FullHash only for videos that collide on FileSize (and then PartialHash).
    /// </summary>
    public async Task PopulateExactHashesAsync(
        IReadOnlyList<VideoFile> videos,
        int maxConcurrency,
        Action<VideoFile>? onFileHashed = null,
        CancellationToken cancellationToken = default)
    {
        var sizeGroups = videos
            .GroupBy(v => v.FileSize)
            .Where(g => g.Count() > 1)
            .ToList();

        if (sizeGroups.Count == 0)
        {
            return;
        }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, maxConcurrency),
            CancellationToken = cancellationToken
        };

        var sizeCandidates = sizeGroups.SelectMany(g => g).ToList();
        await Parallel.ForEachAsync(sizeCandidates, parallelOptions, async (video, ct) =>
        {
            if (video.PartialHash is null)
            {
                video.PartialHash = await ComputePartialHashAsync(video.Path, ct).ConfigureAwait(false);
                onFileHashed?.Invoke(video);
            }
        }).ConfigureAwait(false);

        var partialGroups = sizeCandidates
            .Where(v => v.PartialHash is not null)
            .GroupBy(v => Convert.ToHexString(v.PartialHash!))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

        if (partialGroups.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(partialGroups, parallelOptions, async (video, ct) =>
        {
            if (video.FullHash is null)
            {
                video.FullHash = await ComputeFullHashAsync(video.Path, ct).ConfigureAwait(false);
                onFileHashed?.Invoke(video);
            }
        }).ConfigureAwait(false);
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            total += read;
        }
        return total;
    }
}
