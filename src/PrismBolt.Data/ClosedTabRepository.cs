using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Persistent LIFO stack of recently closed tabs.</summary>
public sealed class ClosedTabRepository
{
    public const int DefaultMaxEntries = 50;

    private readonly BrowserDatabase _database;

    public ClosedTabRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task PushAsync(
        string url,
        string title,
        int position,
        DateTimeOffset? closedAt = null,
        int maxEntries = DefaultMaxEntries,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        maxEntries = Math.Max(1, maxEntries);
        var timestamp = (closedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();

        await using var connection = _database.OpenConnection();
        await using var transaction = (Microsoft.Data.Sqlite.SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO closed_tabs (url, title, position, closed_at)
                VALUES ($url, $title, $position, $closedAt);
                """;
            insert.Parameters.AddWithValue("$url", url);
            insert.Parameters.AddWithValue("$title", title ?? string.Empty);
            insert.Parameters.AddWithValue("$position", Math.Max(0, position));
            insert.Parameters.AddWithValue("$closedAt", timestamp);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var trim = connection.CreateCommand())
        {
            trim.Transaction = transaction;
            trim.CommandText = """
                DELETE FROM closed_tabs
                WHERE id NOT IN (
                    SELECT id FROM closed_tabs ORDER BY closed_at DESC, id DESC LIMIT $max
                );
                """;
            trim.Parameters.AddWithValue("$max", maxEntries);
            await trim.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ClosedTabEntry?> PopLatestAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var transaction = (Microsoft.Data.Sqlite.SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        ClosedTabEntry? entry = null;
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT id, url, title, position, closed_at
                FROM closed_tabs
                ORDER BY closed_at DESC, id DESC
                LIMIT 1;
                """;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                entry = new ClosedTabEntry(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)));
            }
        }

        if (entry is not null)
        {
            await using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM closed_tabs WHERE id = $id;";
            delete.Parameters.AddWithValue("$id", entry.Id);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return entry;
    }

    public async Task<IReadOnlyList<ClosedTabEntry>> GetRecentAsync(
        int limit = DefaultMaxEntries,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 0, 200);
        if (limit == 0)
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, url, title, position, closed_at
            FROM closed_tabs
            ORDER BY closed_at DESC, id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<ClosedTabEntry>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new ClosedTabEntry(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4))));
        }

        return results;
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM closed_tabs;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM closed_tabs;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
