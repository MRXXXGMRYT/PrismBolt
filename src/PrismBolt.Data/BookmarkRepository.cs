using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Stores bookmarks and folders as a parent/child tree.</summary>
public sealed class BookmarkRepository
{
    private readonly BrowserDatabase _database;

    public BookmarkRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<IReadOnlyList<BookmarkNode>> GetTreeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, parent_id, kind, title, url, position, created_at, updated_at
            FROM bookmarks
            ORDER BY position, id;
            """;

        var all = new List<BookmarkNode>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                all.Add(ReadNode(reader));
            }
        }

        var byId = all.ToDictionary(n => n.Id);
        var roots = new List<BookmarkNode>();
        foreach (var node in all)
        {
            if (node.ParentId.HasValue && byId.TryGetValue(node.ParentId.Value, out var parent) && !ReferenceEquals(parent, node))
            {
                parent.Children.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }

        return roots;
    }

    public async Task<BookmarkNode?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, parent_id, kind, title, url, position, created_at, updated_at
            FROM bookmarks
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadNode(reader) : null;
    }

    public async Task<BookmarkNode?> FindFirstByUrlAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, parent_id, kind, title, url, position, created_at, updated_at
            FROM bookmarks
            WHERE kind = 0 AND url = $url
            ORDER BY id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$url", url.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadNode(reader) : null;
    }

    public async Task<int> RemoveByUrlAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return 0;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM bookmarks WHERE kind = 0 AND url = $url;";
        command.Parameters.AddWithValue("$url", url.Trim());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<BookmarkNode> AddBookmarkAsync(
        long? parentId,
        string title,
        string url,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Bookmark URL cannot be empty.", nameof(url));
        }

        return AddAsync(parentId, BookmarkKind.Bookmark, title, url.Trim(), cancellationToken);
    }

    public Task<BookmarkNode> AddFolderAsync(
        long? parentId,
        string title,
        CancellationToken cancellationToken = default)
    {
        return AddAsync(parentId, BookmarkKind.Folder, title, string.Empty, cancellationToken);
    }

    private async Task<BookmarkNode> AddAsync(
        long? parentId,
        BookmarkKind kind,
        string title,
        string url,
        CancellationToken cancellationToken)
    {
        var cleanTitle = string.IsNullOrWhiteSpace(title)
            ? (kind == BookmarkKind.Folder ? "Folder" : url)
            : title.Trim();

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        if (parentId.HasValue)
        {
            await EnsureFolderAsync(connection, transaction, parentId.Value, cancellationToken).ConfigureAwait(false);
        }

        var position = await NextPositionAsync(connection, transaction, parentId, cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var node = new BookmarkNode
        {
            ParentId = parentId,
            Kind = kind,
            Title = cleanTitle,
            Url = url,
            Position = position,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO bookmarks (parent_id, kind, title, url, position, created_at, updated_at, sync_id)
                VALUES ($parent, $kind, $title, $url, $position, $createdAt, $updatedAt, $syncId);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$kind", (int)kind);
            insert.Parameters.AddWithValue("$title", node.Title);
            insert.Parameters.AddWithValue("$url", node.Url);
            insert.Parameters.AddWithValue("$position", position);
            insert.Parameters.AddWithValue("$createdAt", now.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$updatedAt", now.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$syncId", Guid.NewGuid().ToString("N"));
            node.Id = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return node;
    }

    public async Task<bool> UpdateAsync(BookmarkNode node, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE bookmarks
            SET title = $title, url = $url, position = $position, updated_at = $updatedAt
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", node.Id);
        command.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(node.Title) ? (node.IsFolder ? "Folder" : node.Url) : node.Title.Trim());
        command.Parameters.AddWithValue("$url", node.IsFolder ? string.Empty : node.Url.Trim());
        command.Parameters.AddWithValue("$position", Math.Max(0, node.Position));
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM bookmarks WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<ImportCounts> ImportAsync(
        IReadOnlyList<ImportedBookmarkNode> nodes,
        long? parentId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        if (parentId.HasValue)
        {
            await EnsureFolderAsync(connection, transaction, parentId.Value, cancellationToken).ConfigureAwait(false);
        }

        var counts = new ImportCounters();
        var position = await NextPositionAsync(connection, transaction, parentId, cancellationToken).ConfigureAwait(false);
        await InsertImportedAsync(connection, transaction, nodes, parentId, position, cancellationToken, counts)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ImportCounts(counts.Folders, counts.Bookmarks);
    }

    private sealed class ImportCounters
    {
        public int Folders;
        public int Bookmarks;
    }

    private static async Task InsertImportedAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ImportedBookmarkNode> nodes,
        long? parentId,
        int startPosition,
        CancellationToken cancellationToken,
        ImportCounters counts)
    {
        var position = startPosition;
        foreach (var node in nodes)
        {
            if (node.IsFolder)
            {
                var folderId = await InsertRowAsync(
                    connection,
                    transaction,
                    parentId,
                    BookmarkKind.Folder,
                    string.IsNullOrWhiteSpace(node.Title) ? "Folder" : node.Title.Trim(),
                    string.Empty,
                    position++,
                    cancellationToken).ConfigureAwait(false);
                counts.Folders++;

                if (node.Children.Count > 0)
                {
                    await InsertImportedAsync(
                        connection,
                        transaction,
                        node.Children,
                        folderId,
                        0,
                        cancellationToken,
                        counts).ConfigureAwait(false);
                }
            }
            else if (!string.IsNullOrWhiteSpace(node.Url))
            {
                await InsertRowAsync(
                    connection,
                    transaction,
                    parentId,
                    BookmarkKind.Bookmark,
                    string.IsNullOrWhiteSpace(node.Title) ? node.Url.Trim() : node.Title.Trim(),
                    node.Url.Trim(),
                    position++,
                    cancellationToken).ConfigureAwait(false);
                counts.Bookmarks++;
            }
        }
    }

    private static async Task<long> InsertRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long? parentId,
        BookmarkKind kind,
        string title,
        string url,
        int position,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO bookmarks (parent_id, kind, title, url, position, created_at, updated_at, sync_id)
            VALUES ($parent, $kind, $title, $url, $position, $createdAt, $updatedAt, $syncId);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$kind", (int)kind);
        insert.Parameters.AddWithValue("$title", title);
        insert.Parameters.AddWithValue("$url", url);
        insert.Parameters.AddWithValue("$position", position);
        insert.Parameters.AddWithValue("$createdAt", now);
        insert.Parameters.AddWithValue("$updatedAt", now);
        insert.Parameters.AddWithValue("$syncId", Guid.NewGuid().ToString("N"));
        return Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async Task<int> NextPositionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long? parentId,
        CancellationToken cancellationToken)
    {
        await using var max = connection.CreateCommand();
        max.Transaction = transaction;
        max.CommandText = "SELECT COALESCE(MAX(position) + 1, 0) FROM bookmarks WHERE parent_id IS $parent;";
        max.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        return Convert.ToInt32(await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async Task EnsureFolderAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long folderId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT kind FROM bookmarks WHERE id = $id;";
        command.Parameters.AddWithValue("$id", folderId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null || value is DBNull)
        {
            throw new InvalidOperationException("Parent bookmark folder was not found.");
        }

        if ((BookmarkKind)Convert.ToInt32(value) != BookmarkKind.Folder)
        {
            throw new InvalidOperationException("Bookmarks can only be nested inside a folder.");
        }
    }

    private static BookmarkNode ReadNode(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        ParentId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
        Kind = (BookmarkKind)reader.GetInt32(2),
        Title = reader.GetString(3),
        Url = reader.GetString(4),
        Position = reader.GetInt32(5),
        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
        UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
    };
}
