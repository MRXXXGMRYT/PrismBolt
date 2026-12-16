using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>
/// Persists pinned links, pin folders, and live feed folders, plus the entries
/// fetched for live feeds. Unread counts are derived from live_feed_items.
/// </summary>
public sealed class PinRepository
{
    private readonly BrowserDatabase _database;

    public PinRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<IReadOnlyList<PinnedItem>> ListBySpaceAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spaceId);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.id, p.space_id, p.parent_id, p.kind, p.title, p.url, p.position,
                   p.last_checked_at, p.created_at,
                   (SELECT COUNT(*) FROM live_feed_items l
                    WHERE l.folder_id = p.id AND l.is_read = 0) AS unread_count
            FROM pinned_items p
            WHERE p.space_id = $space
            ORDER BY p.position, p.id;
            """;
        command.Parameters.AddWithValue("$space", spaceId);

        var results = new List<PinnedItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadItem(reader));
        }

        return results;
    }

    public async Task<PinnedItem?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.id, p.space_id, p.parent_id, p.kind, p.title, p.url, p.position,
                   p.last_checked_at, p.created_at,
                   (SELECT COUNT(*) FROM live_feed_items l
                    WHERE l.folder_id = p.id AND l.is_read = 0) AS unread_count
            FROM pinned_items p
            WHERE p.id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    public Task<PinnedItem> CreateLinkAsync(
        string spaceId,
        long? parentId,
        string title,
        string url,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Pinned link URL cannot be empty.", nameof(url));
        }

        return CreateAsync(spaceId, parentId, PinnedItemKind.Link, title, url.Trim(), cancellationToken);
    }

    public Task<PinnedItem> CreateFolderAsync(
        string spaceId,
        long? parentId,
        string title,
        PinnedItemKind kind = PinnedItemKind.Folder,
        string? feedUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (kind == PinnedItemKind.Link)
        {
            throw new ArgumentException("Use CreateLinkAsync for pinned links.", nameof(kind));
        }

        if (kind == PinnedItemKind.LiveFeed && string.IsNullOrWhiteSpace(feedUrl))
        {
            throw new ArgumentException("Live feed folders require a feed URL.", nameof(feedUrl));
        }

        return CreateAsync(spaceId, parentId, kind, title, feedUrl?.Trim() ?? string.Empty, cancellationToken);
    }

    private async Task<PinnedItem> CreateAsync(
        string spaceId,
        long? parentId,
        PinnedItemKind kind,
        string title,
        string url,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spaceId);
        var cleanTitle = string.IsNullOrWhiteSpace(title)
            ? (kind == PinnedItemKind.Folder ? "Folder" : kind == PinnedItemKind.LiveFeed ? "Live feed" : url)
            : title.Trim();

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        if (parentId.HasValue)
        {
            await EnsureParentAsync(connection, transaction, parentId.Value, cancellationToken).ConfigureAwait(false);
        }

        int position;
        await using (var max = connection.CreateCommand())
        {
            max.Transaction = transaction;
            max.CommandText = """
                SELECT COALESCE(MAX(position) + 1, 0)
                FROM pinned_items
                WHERE space_id = $space AND parent_id IS $parent;
                """;
            max.Parameters.AddWithValue("$space", spaceId);
            max.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
            position = Convert.ToInt32(await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        var item = new PinnedItem
        {
            SpaceId = spaceId,
            ParentId = parentId,
            Kind = kind,
            Title = cleanTitle,
            Url = url,
            Position = position,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO pinned_items (space_id, parent_id, kind, title, url, position, created_at, sync_id)
                VALUES ($space, $parent, $kind, $title, $url, $position, $createdAt, $syncId);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$space", item.SpaceId);
            insert.Parameters.AddWithValue("$parent", (object?)item.ParentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$kind", (int)item.Kind);
            insert.Parameters.AddWithValue("$title", item.Title);
            insert.Parameters.AddWithValue("$url", item.Url);
            insert.Parameters.AddWithValue("$position", item.Position);
            insert.Parameters.AddWithValue("$createdAt", item.CreatedAt.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$syncId", Guid.NewGuid().ToString("N"));
            item.Id = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return item;
    }

    public async Task<bool> UpdateAsync(PinnedItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE pinned_items
            SET title = $title, url = $url, position = $position, last_checked_at = $checked
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", item.Id);
        command.Parameters.AddWithValue("$title", item.Title.Trim());
        command.Parameters.AddWithValue("$url", item.Url.Trim());
        command.Parameters.AddWithValue("$position", Math.Max(0, item.Position));
        command.Parameters.AddWithValue("$checked", item.LastCheckedAt.HasValue
            ? item.LastCheckedAt.Value.ToUnixTimeMilliseconds()
            : DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM pinned_items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task ReorderAsync(
        string spaceId,
        IReadOnlyList<long> orderedIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spaceId);
        ArgumentNullException.ThrowIfNull(orderedIds);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < orderedIds.Count; i++)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE pinned_items SET position = $position WHERE id = $id AND space_id = $space;";
            command.Parameters.AddWithValue("$position", i);
            command.Parameters.AddWithValue("$id", orderedIds[i]);
            command.Parameters.AddWithValue("$space", spaceId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    // ----- Live feeds -----

    public async Task<IReadOnlyList<LiveFeedEntry>> GetLiveFeedEntriesAsync(
        long folderId,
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
        command.CommandText = """
            SELECT id, folder_id, title, url, published_at, is_read
            FROM live_feed_items
            WHERE folder_id = $folder
            ORDER BY (published_at IS NULL), published_at DESC, id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$folder", folderId);
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<LiveFeedEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadFeedEntry(reader));
        }

        return results;
    }

    /// <summary>
    /// Merges freshly fetched feed entries into a live folder. Existing URLs keep their
    /// read state; new URLs arrive unread. Entries no longer present are removed.
    /// Returns the number of newly added entries.
    /// </summary>
    public async Task<int> RefreshLiveFeedAsync(
        long folderId,
        IReadOnlyList<FeedEntry> entries,
        DateTimeOffset checkedAt,
        int maxEntries = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        maxEntries = Math.Clamp(maxEntries, 1, 500);

        var incoming = new List<FeedEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (incoming.Count >= maxEntries)
            {
                break;
            }

            if (!string.IsNullOrWhiteSpace(entry.Url) && seen.Add(entry.Url))
            {
                incoming.Add(entry);
            }
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var folderKind = await GetKindAsync(connection, transaction, folderId, cancellationToken).ConfigureAwait(false);
        if (folderKind != PinnedItemKind.LiveFeed)
        {
            throw new InvalidOperationException("Pinned item is not a live feed folder.");
        }

        var existing = new Dictionary<string, (long Id, bool IsRead)>(StringComparer.OrdinalIgnoreCase);
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT id, url, is_read FROM live_feed_items WHERE folder_id = $folder;";
            select.Parameters.AddWithValue("$folder", folderId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existing[reader.GetString(1)] = (reader.GetInt64(0), reader.GetInt64(2) != 0);
            }
        }

        var added = 0;
        var nowMs = checkedAt.ToUnixTimeMilliseconds();

        if (existing.Count > 0)
        {
            await using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM live_feed_items WHERE folder_id = $folder AND url = $url;";
            delete.Parameters.AddWithValue("$folder", folderId);
            var urlParam = delete.Parameters.Add("$url", SqliteType.Text);
            var kept = new HashSet<string>(incoming.Select(e => e.Url), StringComparer.OrdinalIgnoreCase);
            foreach (var url in existing.Keys)
            {
                if (kept.Contains(url))
                {
                    continue;
                }

                urlParam.Value = url;
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var entry in incoming)
        {
            if (existing.ContainsKey(entry.Url))
            {
                await using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE live_feed_items
                    SET title = $title, published_at = $published
                    WHERE folder_id = $folder AND url = $url;
                    """;
                update.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title);
                update.Parameters.AddWithValue("$published", entry.PublishedAt.HasValue
                    ? entry.PublishedAt.Value.ToUnixTimeMilliseconds()
                    : DBNull.Value);
                update.Parameters.AddWithValue("$folder", folderId);
                update.Parameters.AddWithValue("$url", entry.Url);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO live_feed_items (folder_id, title, url, published_at, is_read)
                    VALUES ($folder, $title, $url, $published, 0);
                    """;
                insert.Parameters.AddWithValue("$folder", folderId);
                insert.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title);
                insert.Parameters.AddWithValue("$url", entry.Url);
                insert.Parameters.AddWithValue("$published", entry.PublishedAt.HasValue
                    ? entry.PublishedAt.Value.ToUnixTimeMilliseconds()
                    : DBNull.Value);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                added++;
            }
        }

        await using (var mark = connection.CreateCommand())
        {
            mark.Transaction = transaction;
            mark.CommandText = "UPDATE pinned_items SET last_checked_at = $checked WHERE id = $id;";
            mark.Parameters.AddWithValue("$checked", nowMs);
            mark.Parameters.AddWithValue("$id", folderId);
            await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return added;
    }

    public async Task<bool> MarkFeedEntryReadAsync(long entryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE live_feed_items SET is_read = 1 WHERE id = $id;";
        command.Parameters.AddWithValue("$id", entryId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<int> MarkAllFeedEntriesReadAsync(long folderId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE live_feed_items SET is_read = 1 WHERE folder_id = $folder AND is_read = 0;";
        command.Parameters.AddWithValue("$folder", folderId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<PinnedItemKind> GetKindAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT kind FROM pinned_items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null || value is DBNull)
        {
            throw new InvalidOperationException("Pinned item was not found.");
        }

        return (PinnedItemKind)Convert.ToInt32(value);
    }

    private static async Task EnsureParentAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long parentId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT kind FROM pinned_items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", parentId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null || value is DBNull)
        {
            throw new InvalidOperationException("Parent pin folder was not found.");
        }

        var kind = (PinnedItemKind)Convert.ToInt32(value);
        if (kind != PinnedItemKind.Folder)
        {
            throw new InvalidOperationException("Pins can only be nested inside a pin folder.");
        }
    }

    private static PinnedItem ReadItem(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        SpaceId = reader.GetString(1),
        ParentId = reader.IsDBNull(2) ? null : reader.GetInt64(2),
        Kind = (PinnedItemKind)reader.GetInt32(3),
        Title = reader.GetString(4),
        Url = reader.GetString(5),
        Position = reader.GetInt32(6),
        LastCheckedAt = reader.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
        UnreadCount = reader.GetInt32(9),
    };

    private static LiveFeedEntry ReadFeedEntry(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        FolderId = reader.GetInt64(1),
        Title = reader.GetString(2),
        Url = reader.GetString(3),
        PublishedAt = reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
        IsRead = reader.GetInt64(5) != 0,
    };
}
