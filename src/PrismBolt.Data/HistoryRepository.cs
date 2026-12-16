using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

public sealed class HistoryRepository
{
    private readonly BrowserDatabase _database;

    public HistoryRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task RecordVisitAsync(
        string url,
        string title,
        DateTimeOffset? visitedAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        title ??= string.Empty;

        var timestamp = (visitedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO history (url, title, visited_at) VALUES ($url, $title, $visitedAt);";
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$visitedAt", timestamp);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Inserts a batch of visits in one transaction (used by history import).</summary>
    public async Task<int> RecordVisitsAsync(
        IEnumerable<HistoryImportEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO history (url, title, visited_at) VALUES ($url, $title, $visitedAt);";
        var urlParameter = command.Parameters.Add("$url", SqliteType.Text);
        var titleParameter = command.Parameters.Add("$title", SqliteType.Text);
        var visitedParameter = command.Parameters.Add("$visitedAt", SqliteType.Integer);

        var count = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.Url))
            {
                continue;
            }

            urlParameter.Value = entry.Url;
            titleParameter.Value = entry.Title ?? string.Empty;
            visitedParameter.Value = entry.VisitedAt.ToUnixTimeMilliseconds();
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            count++;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return count;
    }

    /// <summary>Updates the title on the most recent visit row for the URL.</summary>
    public async Task UpdateTitleAsync(string url, string title, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        title ??= string.Empty;

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE history
            SET title = $title
            WHERE id = (
                SELECT id FROM history WHERE url = $url ORDER BY visited_at DESC, id DESC LIMIT 1
            );
            """;
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$title", title);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RecentSite>> GetRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 0, 200);
        if (limit == 0)
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH latest AS (
                SELECT url, title, visited_at,
                       ROW_NUMBER() OVER (PARTITION BY url ORDER BY visited_at DESC, id DESC) AS rn
                FROM history
            ),
            titles AS (
                SELECT url, title,
                       ROW_NUMBER() OVER (PARTITION BY url ORDER BY visited_at DESC, id DESC) AS rn
                FROM history
                WHERE title <> ''
            )
            SELECT l.url, COALESCE(t.title, l.title, ''), l.visited_at
            FROM latest l
            LEFT JOIN titles t ON t.url = l.url AND t.rn = 1
            WHERE l.rn = 1
            ORDER BY l.visited_at DESC, l.url
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<RecentSite>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new RecentSite(
                reader.GetString(0),
                reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        }

        return results;
    }

    public async Task<IReadOnlyList<FrequentSite>> GetFrequentAsync(int limit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 0, 200);
        if (limit == 0)
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH titles AS (
                SELECT url, title,
                       ROW_NUMBER() OVER (PARTITION BY url ORDER BY visited_at DESC, id DESC) AS rn
                FROM history
                WHERE title <> ''
            ),
            counts AS (
                SELECT url, COUNT(*) AS visit_count, MAX(visited_at) AS last_visited, MAX(id) AS last_id
                FROM history
                GROUP BY url
            )
            SELECT c.url, COALESCE(t.title, ''), c.visit_count, c.last_visited
            FROM counts c
            LEFT JOIN titles t ON t.url = c.url AND t.rn = 1
            ORDER BY c.visit_count DESC, c.last_visited DESC, c.last_id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<FrequentSite>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new FrequentSite(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3))));
        }

        return results;
    }

    public async Task<IReadOnlyList<HistoryEntry>> SearchAsync(
        string? query,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 0, 500);
        if (limit == 0)
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        if (string.IsNullOrWhiteSpace(query))
        {
            command.CommandText = """
                SELECT id, url, title, visited_at
                FROM history
                ORDER BY visited_at DESC, id DESC
                LIMIT $limit;
                """;
        }
        else
        {
            command.CommandText = """
                SELECT id, url, title, visited_at
                FROM history
                WHERE url LIKE $pattern ESCAPE '\' OR title LIKE $pattern ESCAPE '\'
                ORDER BY visited_at DESC, id DESC
                LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$pattern", $"%{EscapeLike(query.Trim())}%");
        }

        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<HistoryEntry>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new HistoryEntry(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3))));
        }

        return results;
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM history;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM history;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    private static string EscapeLike(string text) =>
        text.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
