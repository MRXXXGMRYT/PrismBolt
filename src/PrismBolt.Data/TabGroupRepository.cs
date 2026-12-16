using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Persists named, collapsible tab groups scoped to a space.</summary>
public sealed class TabGroupRepository
{
    private readonly BrowserDatabase _database;

    public TabGroupRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<IReadOnlyList<TabGroupInfo>> ListBySpaceAsync(
        string spaceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spaceId);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, space_id, name, color, collapsed, position, created_at
            FROM tab_groups
            WHERE space_id = $space
            ORDER BY position, id;
            """;
        command.Parameters.AddWithValue("$space", spaceId);

        var results = new List<TabGroupInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadGroup(reader));
        }

        return results;
    }

    public async Task<TabGroupInfo> CreateAsync(
        string spaceId,
        string name,
        string? color = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spaceId);
        var cleanName = RequireName(name);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        int position;
        await using (var max = connection.CreateCommand())
        {
            max.Transaction = transaction;
            max.CommandText = "SELECT COALESCE(MAX(position) + 1, 0) FROM tab_groups WHERE space_id = $space;";
            max.Parameters.AddWithValue("$space", spaceId);
            position = Convert.ToInt32(await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        var group = new TabGroupInfo
        {
            SpaceId = spaceId,
            Name = cleanName,
            Color = string.IsNullOrWhiteSpace(color) ? "#FFFFFFFF" : color.Trim(),
            Position = position,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO tab_groups (space_id, name, color, collapsed, position, created_at)
                VALUES ($space, $name, $color, 0, $position, $createdAt);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$space", group.SpaceId);
            insert.Parameters.AddWithValue("$name", group.Name);
            insert.Parameters.AddWithValue("$color", group.Color);
            insert.Parameters.AddWithValue("$position", group.Position);
            insert.Parameters.AddWithValue("$createdAt", group.CreatedAt.ToUnixTimeMilliseconds());
            group.Id = Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return group;
    }

    public async Task<bool> UpdateAsync(TabGroupInfo group, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE tab_groups
            SET name = $name, color = $color, collapsed = $collapsed, position = $position
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", group.Id);
        command.Parameters.AddWithValue("$name", RequireName(group.Name));
        command.Parameters.AddWithValue("$color", string.IsNullOrWhiteSpace(group.Color) ? "#FFFFFFFF" : group.Color.Trim());
        command.Parameters.AddWithValue("$collapsed", group.Collapsed ? 1 : 0);
        command.Parameters.AddWithValue("$position", Math.Max(0, group.Position));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM tab_groups WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static TabGroupInfo ReadGroup(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        SpaceId = reader.GetString(1),
        Name = reader.GetString(2),
        Color = reader.GetString(3),
        Collapsed = reader.GetInt64(4) != 0,
        Position = reader.GetInt32(5),
        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
    };

    private static string RequireName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Group name cannot be empty.", nameof(name));
        }

        return trimmed.Length > 40 ? trimmed[..40].TrimEnd() : trimmed;
    }
}
