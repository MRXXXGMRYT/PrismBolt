using Microsoft.Data.Sqlite;
using PrismBolt.Core.Sync;

namespace PrismBolt.Data;

public sealed record SyncApplyResult(int SpacesAdded, int SpacesUpdated, int PinsAdded, int PinsUpdated, int BookmarksAdded, int BookmarksUpdated, int Deleted);

/// <summary>
/// Captures spaces, pins, and bookmarks as a device-independent sync snapshot and applies
/// a merged snapshot back. Entities keep stable sync ids; local integer ids never leave
/// the machine.
/// </summary>
public sealed class SyncSnapshotRepository
{
    private readonly BrowserDatabase _database;

    public SyncSnapshotRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<SyncBundle> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var bundle = new SyncBundle();

        await using var connection = _database.OpenConnection();

        // Older rows created before migration 4 already have ids; this is a safety net
        // for databases touched by an interrupted migration.
        await EnsureSyncIdsAsync(connection, cancellationToken).ConfigureAwait(false);

        await using (var spaces = connection.CreateCommand())
        {
            spaces.CommandText = "SELECT id, name, color, position, created_at FROM spaces ORDER BY position, created_at, id;";
            await using var reader = await spaces.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                bundle.Spaces.Add(new SyncSpace
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Color = reader.GetString(2),
                    Position = reader.GetInt32(3),
                    CreatedAtUnixMs = reader.GetInt64(4),
                });
            }
        }

        await using (var pins = connection.CreateCommand())
        {
            pins.CommandText = """
                SELECT p.sync_id, p.space_id, parent.sync_id, p.kind, p.title, p.url, p.position,
                       p.created_at, p.last_checked_at
                FROM pinned_items p
                LEFT JOIN pinned_items parent ON parent.id = p.parent_id
                WHERE p.sync_id IS NOT NULL AND p.sync_id <> ''
                ORDER BY p.space_id, p.position, p.id;
                """;
            await using var reader = await pins.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                bundle.Pins.Add(new SyncPin
                {
                    SyncId = reader.GetString(0),
                    SpaceId = reader.GetString(1),
                    ParentSyncId = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Kind = reader.GetInt32(3),
                    Title = reader.GetString(4),
                    Url = reader.GetString(5),
                    Position = reader.GetInt32(6),
                    CreatedAtUnixMs = reader.GetInt64(7),
                    LastCheckedAtUnixMs = reader.IsDBNull(8) ? null : reader.GetInt64(8),
                });
            }
        }

        await using (var bookmarks = connection.CreateCommand())
        {
            bookmarks.CommandText = """
                SELECT b.sync_id, parent.sync_id, b.kind, b.title, b.url, b.position,
                       b.created_at, b.updated_at
                FROM bookmarks b
                LEFT JOIN bookmarks parent ON parent.id = b.parent_id
                WHERE b.sync_id IS NOT NULL AND b.sync_id <> ''
                ORDER BY b.position, b.id;
                """;
            await using var reader = await bookmarks.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                bundle.Bookmarks.Add(new SyncBookmark
                {
                    SyncId = reader.GetString(0),
                    ParentSyncId = reader.IsDBNull(1) ? null : reader.GetString(1),
                    Kind = reader.GetInt32(2),
                    Title = reader.GetString(3),
                    Url = reader.GetString(4),
                    Position = reader.GetInt32(5),
                    CreatedAtUnixMs = reader.GetInt64(6),
                    UpdatedAtUnixMs = reader.GetInt64(7),
                });
            }
        }

        return bundle;
    }

    public async Task<SyncApplyResult> ApplyAsync(
        SyncBundle bundle,
        SyncTombstones tombstones,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(tombstones);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var deleted = 0;
        deleted += await DeleteByIdsAsync(connection, transaction, "pinned_items", "sync_id", tombstones.Pins, cancellationToken).ConfigureAwait(false);
        deleted += await DeleteByIdsAsync(connection, transaction, "bookmarks", "sync_id", tombstones.Bookmarks, cancellationToken).ConfigureAwait(false);
        deleted += await DeleteSpacesAsync(connection, transaction, tombstones.Spaces, cancellationToken).ConfigureAwait(false);

        var (spacesAdded, spacesUpdated) = await UpsertSpacesAsync(connection, transaction, bundle.Spaces, cancellationToken).ConfigureAwait(false);
        var (pinsAdded, pinsUpdated) = await UpsertPinsAsync(connection, transaction, bundle.Pins, cancellationToken).ConfigureAwait(false);
        var (bookmarksAdded, bookmarksUpdated) = await UpsertBookmarksAsync(connection, transaction, bundle.Bookmarks, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SyncApplyResult(
            spacesAdded,
            spacesUpdated,
            pinsAdded,
            pinsUpdated,
            bookmarksAdded,
            bookmarksUpdated,
            deleted);
    }

    private static async Task EnsureSyncIdsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE pinned_items SET sync_id = lower(hex(randomblob(8))) WHERE sync_id IS NULL OR sync_id = '';
            UPDATE bookmarks SET sync_id = lower(hex(randomblob(8))) WHERE sync_id IS NULL OR sync_id = '';
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> DeleteByIdsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string column,
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken)
    {
        var clean = ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (clean.Count == 0)
        {
            return 0;
        }

        var deleted = 0;
        // Keep the parameter count well below SQLite's default limit.
        foreach (var chunk in Chunk(clean, 400))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var parameters = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var name = "$id" + i;
                parameters.Add(name);
                command.Parameters.AddWithValue(name, chunk[i]);
            }

            command.CommandText = $"DELETE FROM {table} WHERE {column} IN ({string.Join(", ", parameters)});";
            deleted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return deleted;
    }

    private static async Task<int> DeleteSpacesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken)
    {
        var clean = ids
            .Where(id => !string.IsNullOrWhiteSpace(id) && !string.Equals(id, "default", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (clean.Count == 0)
        {
            return 0;
        }

        var deleted = 0;
        foreach (var chunk in Chunk(clean, 400))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var parameters = new List<string>(chunk.Count);
            for (var i = 0; i < chunk.Count; i++)
            {
                var name = "$id" + i;
                parameters.Add(name);
                command.Parameters.AddWithValue(name, chunk[i]);
            }

            command.CommandText = $"DELETE FROM spaces WHERE id IN ({string.Join(", ", parameters)});";
            deleted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return deleted;
    }

    private static async Task<(int Added, int Updated)> UpsertSpacesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<SyncSpace> spaces,
        CancellationToken cancellationToken)
    {
        var added = 0;
        var updated = 0;
        foreach (var space in spaces)
        {
            if (string.IsNullOrWhiteSpace(space.Id))
            {
                continue;
            }

            await using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText = "SELECT 1 FROM spaces WHERE id = $id;";
                exists.Parameters.AddWithValue("$id", space.Id);
                var found = await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;

                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = found
                    ? """
                      UPDATE spaces SET name = $name, color = $color, position = $position WHERE id = $id;
                      """
                    : """
                      INSERT INTO spaces (id, name, color, position, created_at)
                      VALUES ($id, $name, $color, $position, $createdAt);
                      """;
                if (!found)
                {
                    command.Parameters.AddWithValue("$createdAt", space.CreatedAtUnixMs > 0
                        ? space.CreatedAtUnixMs
                        : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                }

                command.Parameters.AddWithValue("$id", space.Id);
                command.Parameters.AddWithValue("$name", string.IsNullOrWhiteSpace(space.Name) ? "Space" : space.Name.Trim());
                command.Parameters.AddWithValue("$color", string.IsNullOrWhiteSpace(space.Color) ? "#FFFFFFFF" : space.Color.Trim());
                command.Parameters.AddWithValue("$position", Math.Max(0, space.Position));
                var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                if (affected > 0)
                {
                    if (found)
                    {
                        updated++;
                    }
                    else
                    {
                        added++;
                    }
                }
            }
        }

        return (added, updated);
    }

    private static async Task<(int Added, int Updated)> UpsertPinsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<SyncPin> pins,
        CancellationToken cancellationToken)
    {
        var spaceIds = await ReadIdsAsync(connection, transaction, "spaces", "id", cancellationToken).ConfigureAwait(false);
        var existing = await ReadSyncIdMapAsync(connection, transaction, "pinned_items", cancellationToken).ConfigureAwait(false);

        var added = 0;
        var updated = 0;
        foreach (var pin in OrderByDepth(pins, p => p.SyncId, p => p.ParentSyncId))
        {
            if (string.IsNullOrWhiteSpace(pin.SyncId))
            {
                continue;
            }

            var spaceId = spaceIds.Contains(pin.SpaceId) ? pin.SpaceId : "default";
            var parentId = pin.ParentSyncId is not null && existing.TryGetValue(pin.ParentSyncId, out var parentLocal)
                ? parentLocal
                : (long?)null;

            if (existing.TryGetValue(pin.SyncId, out var id))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE pinned_items
                    SET space_id = $space, parent_id = $parent, kind = $kind, title = $title, url = $url,
                        position = $position, last_checked_at = $checked
                    WHERE id = $id;
                    """;
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$space", spaceId);
                command.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
                command.Parameters.AddWithValue("$kind", pin.Kind);
                command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(pin.Title) ? pin.Url : pin.Title.Trim());
                command.Parameters.AddWithValue("$url", pin.Url?.Trim() ?? string.Empty);
                command.Parameters.AddWithValue("$position", Math.Max(0, pin.Position));
                command.Parameters.AddWithValue("$checked", (object?)pin.LastCheckedAtUnixMs ?? DBNull.Value);
                updated += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0 ? 1 : 0;
            }
            else
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO pinned_items (space_id, parent_id, kind, title, url, position, created_at, sync_id)
                    VALUES ($space, $parent, $kind, $title, $url, $position, $createdAt, $syncId);
                    SELECT last_insert_rowid();
                    """;
                command.Parameters.AddWithValue("$space", spaceId);
                command.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
                command.Parameters.AddWithValue("$kind", pin.Kind);
                command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(pin.Title) ? pin.Url : pin.Title.Trim());
                command.Parameters.AddWithValue("$url", pin.Url?.Trim() ?? string.Empty);
                command.Parameters.AddWithValue("$position", Math.Max(0, pin.Position));
                command.Parameters.AddWithValue("$createdAt", pin.CreatedAtUnixMs > 0
                    ? pin.CreatedAtUnixMs
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$syncId", pin.SyncId);
                var newId = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                existing[pin.SyncId] = newId;
                added++;
            }
        }

        return (added, updated);
    }

    private static async Task<(int Added, int Updated)> UpsertBookmarksAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<SyncBookmark> bookmarks,
        CancellationToken cancellationToken)
    {
        var existing = await ReadSyncIdMapAsync(connection, transaction, "bookmarks", cancellationToken).ConfigureAwait(false);
        var added = 0;
        var updated = 0;

        foreach (var bookmark in OrderByDepth(bookmarks, b => b.SyncId, b => b.ParentSyncId))
        {
            if (string.IsNullOrWhiteSpace(bookmark.SyncId))
            {
                continue;
            }

            var parentId = bookmark.ParentSyncId is not null && existing.TryGetValue(bookmark.ParentSyncId, out var parentLocal)
                ? parentLocal
                : (long?)null;

            if (existing.TryGetValue(bookmark.SyncId, out var id))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE bookmarks
                    SET parent_id = $parent, kind = $kind, title = $title, url = $url,
                        position = $position, updated_at = $updatedAt
                    WHERE id = $id;
                    """;
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
                command.Parameters.AddWithValue("$kind", bookmark.Kind);
                command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(bookmark.Title) ? bookmark.Url : bookmark.Title.Trim());
                command.Parameters.AddWithValue("$url", bookmark.Kind == 1 ? string.Empty : (bookmark.Url?.Trim() ?? string.Empty));
                command.Parameters.AddWithValue("$position", Math.Max(0, bookmark.Position));
                command.Parameters.AddWithValue("$updatedAt", bookmark.UpdatedAtUnixMs > 0
                    ? bookmark.UpdatedAtUnixMs
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                updated += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0 ? 1 : 0;
            }
            else
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO bookmarks (parent_id, kind, title, url, position, created_at, updated_at, sync_id)
                    VALUES ($parent, $kind, $title, $url, $position, $createdAt, $updatedAt, $syncId);
                    SELECT last_insert_rowid();
                    """;
                command.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
                command.Parameters.AddWithValue("$kind", bookmark.Kind);
                command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(bookmark.Title) ? bookmark.Url : bookmark.Title.Trim());
                command.Parameters.AddWithValue("$url", bookmark.Kind == 1 ? string.Empty : (bookmark.Url?.Trim() ?? string.Empty));
                command.Parameters.AddWithValue("$position", Math.Max(0, bookmark.Position));
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                command.Parameters.AddWithValue("$createdAt", bookmark.CreatedAtUnixMs > 0 ? bookmark.CreatedAtUnixMs : now);
                command.Parameters.AddWithValue("$updatedAt", bookmark.UpdatedAtUnixMs > 0 ? bookmark.UpdatedAtUnixMs : now);
                command.Parameters.AddWithValue("$syncId", bookmark.SyncId);
                var newId = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                existing[bookmark.SyncId] = newId;
                added++;
            }
        }

        return (added, updated);
    }

    private static async Task<HashSet<string>> ReadIdsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string column,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {column} FROM {table};";
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static async Task<Dictionary<string, long>> ReadSyncIdMapAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT sync_id, id FROM {table} WHERE sync_id IS NOT NULL AND sync_id <> '';";
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            map[reader.GetString(0)] = reader.GetInt64(1);
        }

        return map;
    }

    private static IEnumerable<T> OrderByDepth<T>(
        IEnumerable<T> items,
        Func<T, string> id,
        Func<T, string?> parentId)
    {
        var list = items.Where(item => !string.IsNullOrWhiteSpace(id(item))).ToList();
        var byId = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list)
        {
            byId[id(item)] = item;
        }

        return list
            .OrderBy(item => Depth(item, byId, id, parentId))
            .ThenBy(item => id(item), StringComparer.OrdinalIgnoreCase);
    }

    private static int Depth<T>(
        T item,
        Dictionary<string, T> byId,
        Func<T, string> id,
        Func<T, string?> parentId)
    {
        var depth = 0;
        var current = item;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (depth < 64)
        {
            var parent = parentId(current);
            if (string.IsNullOrWhiteSpace(parent) || !byId.TryGetValue(parent, out var parentItem))
            {
                break;
            }

            if (!seen.Add(id(current)))
            {
                break;
            }

            current = parentItem;
            depth++;
        }

        return depth;
    }

    private static IEnumerable<List<string>> Chunk(IReadOnlyList<string> values, int size)
    {
        for (var i = 0; i < values.Count; i += size)
        {
            yield return values.Skip(i).Take(size).ToList();
        }
    }
}
