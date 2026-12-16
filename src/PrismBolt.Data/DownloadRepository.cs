using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Persists download history for normal (non-private) tabs.</summary>
public sealed class DownloadRepository
{
    private readonly BrowserDatabase _database;

    public DownloadRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<DownloadRecord> AddAsync(DownloadRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.Url))
        {
            throw new ArgumentException("Download URL cannot be empty.", nameof(record));
        }

        if (record.StartedAt == default)
        {
            record.StartedAt = DateTimeOffset.UtcNow;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO downloads (url, file_name, target_path, total_bytes, received_bytes, state, started_at, completed_at)
            VALUES ($url, $fileName, $targetPath, $total, $received, $state, $startedAt, $completedAt);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$url", record.Url);
        command.Parameters.AddWithValue("$fileName", record.FileName ?? string.Empty);
        command.Parameters.AddWithValue("$targetPath", record.TargetPath ?? string.Empty);
        command.Parameters.AddWithValue("$total", Math.Max(0, record.TotalBytes));
        command.Parameters.AddWithValue("$received", Math.Max(0, record.ReceivedBytes));
        command.Parameters.AddWithValue("$state", (int)record.State);
        command.Parameters.AddWithValue("$startedAt", record.StartedAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$completedAt", record.CompletedAt.HasValue
            ? record.CompletedAt.Value.ToUnixTimeMilliseconds()
            : DBNull.Value);
        record.Id = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        return record;
    }

    public async Task UpdateProgressAsync(
        long id,
        long receivedBytes,
        long totalBytes,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE downloads
            SET received_bytes = $received,
                total_bytes = CASE WHEN $total > 0 THEN $total ELSE total_bytes END
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$received", Math.Max(0, receivedBytes));
        command.Parameters.AddWithValue("$total", Math.Max(0, totalBytes));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteAsync(
        long id,
        bool success,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE downloads
            SET state = $state,
                received_bytes = CASE WHEN $success = 1 AND total_bytes > 0 THEN total_bytes ELSE received_bytes END,
                completed_at = $completedAt
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$state", (int)(success ? DownloadState.Completed : DownloadState.Failed));
        command.Parameters.AddWithValue("$success", success ? 1 : 0);
        command.Parameters.AddWithValue("$completedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task CancelAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE downloads
            SET state = $state, completed_at = $completedAt
            WHERE id = $id AND state = 0;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$state", (int)DownloadState.Cancelled);
        command.Parameters.AddWithValue("$completedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM downloads WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<int> ClearFinishedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM downloads WHERE state <> 0;";
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DownloadRecord>> ListAsync(
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 0, 1000);
        if (limit == 0)
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, url, file_name, target_path, total_bytes, received_bytes, state, started_at, completed_at
            FROM downloads
            ORDER BY started_at DESC, id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<DownloadRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadRecord(reader));
        }

        return results;
    }

    public async Task<DownloadRecord?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, url, file_name, target_path, total_bytes, received_bytes, state, started_at, completed_at
            FROM downloads
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    private static DownloadRecord ReadRecord(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Url = reader.GetString(1),
        FileName = reader.GetString(2),
        TargetPath = reader.GetString(3),
        TotalBytes = reader.GetInt64(4),
        ReceivedBytes = reader.GetInt64(5),
        State = (DownloadState)reader.GetInt32(6),
        StartedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        CompletedAt = reader.IsDBNull(8) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
    };
}
