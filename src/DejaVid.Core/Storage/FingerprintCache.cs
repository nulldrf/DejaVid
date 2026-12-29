using DejaVid.Core.Models;
using DejaVid.Core.Scanning;
using Microsoft.Data.Sqlite;

namespace DejaVid.Core.Storage;

public sealed record CacheStats(int VideoCount, int FingerprintCount, long DatabaseBytes);

public sealed class FingerprintCache : IAsyncDisposable, IDisposable
{
    private readonly string _databasePath;
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FingerprintCache(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connection = new SqliteConnection($"Data Source={_databasePath};Mode=ReadWriteCreate;Cache=Shared");
        _connection.Open();
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS videos (
                path            TEXT PRIMARY KEY,
                file_size       INTEGER NOT NULL,
                last_write_utc  INTEGER NOT NULL,
                partial_hash    BLOB,
                full_hash       BLOB,
                duration_sec    REAL,
                width           INTEGER,
                height          INTEGER,
                codec           TEXT,
                bitrate_bps     INTEGER,
                fps             REAL,
                updated_utc     INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS fingerprints (
                path            TEXT NOT NULL,
                options_key     TEXT NOT NULL,
                frame_hashes    BLOB,
                flip_hashes     BLOB,
                audio_fp        TEXT,
                thumb_dir       TEXT,
                updated_utc     INTEGER NOT NULL,
                PRIMARY KEY (path, options_key),
                FOREIGN KEY (path) REFERENCES videos(path) ON DELETE CASCADE
            );
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Attempts to hydrate <paramref name="video"/> from SQLite if (file_size, last_write_utc) match.
    /// Returns whether metadata matched AND whether the requested <paramref name="optionsKey"/> fingerprint existed.
    /// </summary>
    public async Task<(bool MetadataHit, bool FingerprintHit)> TryHydrateAsync(
        VideoFile video,
        string optionsKey,
        bool requireMirrored,
        bool requireAudio,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT file_size, last_write_utc, partial_hash, full_hash,
                       duration_sec, width, height, codec, bitrate_bps, fps
                FROM videos
                WHERE path = $path;
                """;
            cmd.Parameters.AddWithValue("$path", video.Path);

            using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return (false, false);
            }

            var cachedSize = reader.GetInt64(0);
            var cachedWrite = reader.GetInt64(1);
            if (cachedSize != video.FileSize || cachedWrite != video.LastWriteUtcTicks)
            {
                return (false, false);
            }

            if (!reader.IsDBNull(2)) video.PartialHash = (byte[])reader[2];
            if (!reader.IsDBNull(3)) video.FullHash = (byte[])reader[3];
            if (!reader.IsDBNull(4)) video.DurationSec = reader.GetDouble(4);
            if (!reader.IsDBNull(5)) video.Width = reader.GetInt32(5);
            if (!reader.IsDBNull(6)) video.Height = reader.GetInt32(6);
            if (!reader.IsDBNull(7)) video.Codec = reader.GetString(7);
            if (!reader.IsDBNull(8)) video.BitrateBps = reader.GetInt64(8);
            if (!reader.IsDBNull(9)) video.Fps = reader.GetDouble(9);

            var metadataHit = video.DurationSec > 0 && video.Width > 0 && video.Height > 0;
            reader.Close();

            using var fpCmd = _connection.CreateCommand();
            fpCmd.CommandText = """
                SELECT frame_hashes, flip_hashes, audio_fp, thumb_dir
                FROM fingerprints
                WHERE path = $path AND options_key = $key;
                """;
            fpCmd.Parameters.AddWithValue("$path", video.Path);
            fpCmd.Parameters.AddWithValue("$key", optionsKey);

            using var fpReader = await fpCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await fpReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return (metadataHit, false);
            }

            if (!fpReader.IsDBNull(0)) video.FrameHashes = PerceptualHasher.UnpackHashes((byte[])fpReader[0]);
            if (!fpReader.IsDBNull(1)) video.FlipHashes = PerceptualHasher.UnpackHashes((byte[])fpReader[1]);
            if (!fpReader.IsDBNull(2)) video.AudioFingerprint = AudioFingerprinter.Deserialize(fpReader.GetString(2));
            if (!fpReader.IsDBNull(3)) video.ThumbnailStripPath = fpReader.GetString(3);

            var hasVisual = video.FrameHashes.Length > 0;
            var hasMirror = !requireMirrored || video.FlipHashes.Length > 0;
            var hasAudio = !requireAudio || video.AudioFingerprint.Length > 0;

            return (metadataHit, hasVisual && hasMirror && hasAudio);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(VideoFile video, string optionsKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var nowTicks = DateTime.UtcNow.Ticks;
            using var tx = _connection.BeginTransaction();

            // If file changed on disk, delete stale child fingerprints first
            using (var checkCmd = _connection.CreateCommand())
            {
                checkCmd.Transaction = tx;
                checkCmd.CommandText = """
                    DELETE FROM fingerprints
                    WHERE path = $path
                      AND EXISTS (
                          SELECT 1 FROM videos
                          WHERE path = $path AND (file_size <> $size OR last_write_utc <> $write)
                      );
                    """;
                checkCmd.Parameters.AddWithValue("$path", video.Path);
                checkCmd.Parameters.AddWithValue("$size", video.FileSize);
                checkCmd.Parameters.AddWithValue("$write", video.LastWriteUtcTicks);
                await checkCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            using (var vCmd = _connection.CreateCommand())
            {
                vCmd.Transaction = tx;
                vCmd.CommandText = """
                    INSERT INTO videos (
                        path, file_size, last_write_utc, partial_hash, full_hash,
                        duration_sec, width, height, codec, bitrate_bps, fps, updated_utc
                    )
                    VALUES (
                        $path, $size, $write, $partial, $full,
                        $dur, $w, $h, $codec, $br, $fps, $now
                    )
                    ON CONFLICT(path) DO UPDATE SET
                        file_size = excluded.file_size,
                        last_write_utc = excluded.last_write_utc,
                        partial_hash = COALESCE(excluded.partial_hash, videos.partial_hash),
                        full_hash = COALESCE(excluded.full_hash, videos.full_hash),
                        duration_sec = CASE WHEN excluded.duration_sec > 0 THEN excluded.duration_sec ELSE videos.duration_sec END,
                        width = CASE WHEN excluded.width > 0 THEN excluded.width ELSE videos.width END,
                        height = CASE WHEN excluded.height > 0 THEN excluded.height ELSE videos.height END,
                        codec = CASE WHEN excluded.codec <> '' THEN excluded.codec ELSE videos.codec END,
                        bitrate_bps = CASE WHEN excluded.bitrate_bps > 0 THEN excluded.bitrate_bps ELSE videos.bitrate_bps END,
                        fps = CASE WHEN excluded.fps > 0 THEN excluded.fps ELSE videos.fps END,
                        updated_utc = excluded.updated_utc;
                    """;
                vCmd.Parameters.AddWithValue("$path", video.Path);
                vCmd.Parameters.AddWithValue("$size", video.FileSize);
                vCmd.Parameters.AddWithValue("$write", video.LastWriteUtcTicks);
                vCmd.Parameters.AddWithValue("$partial", (object?)video.PartialHash ?? DBNull.Value);
                vCmd.Parameters.AddWithValue("$full", (object?)video.FullHash ?? DBNull.Value);
                vCmd.Parameters.AddWithValue("$dur", video.DurationSec);
                vCmd.Parameters.AddWithValue("$w", video.Width);
                vCmd.Parameters.AddWithValue("$h", video.Height);
                vCmd.Parameters.AddWithValue("$codec", video.Codec ?? string.Empty);
                vCmd.Parameters.AddWithValue("$br", video.BitrateBps);
                vCmd.Parameters.AddWithValue("$fps", video.Fps);
                vCmd.Parameters.AddWithValue("$now", nowTicks);
                await vCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (video.FrameHashes.Length > 0 || video.AudioFingerprint.Length > 0)
            {
                using var fpCmd = _connection.CreateCommand();
                fpCmd.Transaction = tx;
                fpCmd.CommandText = """
                    INSERT INTO fingerprints (
                        path, options_key, frame_hashes, flip_hashes, audio_fp, thumb_dir, updated_utc
                    )
                    VALUES ($path, $key, $frames, $flips, $audio, $thumb, $now)
                    ON CONFLICT(path, options_key) DO UPDATE SET
                        frame_hashes = COALESCE(excluded.frame_hashes, fingerprints.frame_hashes),
                        flip_hashes = COALESCE(excluded.flip_hashes, fingerprints.flip_hashes),
                        audio_fp = COALESCE(excluded.audio_fp, fingerprints.audio_fp),
                        thumb_dir = COALESCE(excluded.thumb_dir, fingerprints.thumb_dir),
                        updated_utc = excluded.updated_utc;
                    """;
                fpCmd.Parameters.AddWithValue("$path", video.Path);
                fpCmd.Parameters.AddWithValue("$key", optionsKey);
                fpCmd.Parameters.AddWithValue("$frames", video.FrameHashes.Length > 0 ? PerceptualHasher.PackHashes(video.FrameHashes) : DBNull.Value);
                fpCmd.Parameters.AddWithValue("$flips", video.FlipHashes.Length > 0 ? PerceptualHasher.PackHashes(video.FlipHashes) : DBNull.Value);
                fpCmd.Parameters.AddWithValue("$audio", video.AudioFingerprint.Length > 0 ? AudioFingerprinter.Serialize(video.AudioFingerprint) : DBNull.Value);
                fpCmd.Parameters.AddWithValue("$thumb", (object?)video.ThumbnailStripPath ?? DBNull.Value);
                fpCmd.Parameters.AddWithValue("$now", nowTicks);
                await fpCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            tx.Commit();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CacheStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT (SELECT COUNT(*) FROM videos), (SELECT COUNT(*) FROM fingerprints);";
            using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var videos = 0;
            var fps = 0;
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                videos = reader.GetInt32(0);
                fps = reader.GetInt32(1);
            }

            var bytes = File.Exists(_databasePath) ? new FileInfo(_databasePath).Length : 0;
            return new CacheStats(videos, fps, bytes);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM fingerprints; DELETE FROM videos; VACUUM;";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _connection.Dispose();
        _gate.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
