using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Persists named spaces (workspaces). The default space is seeded by the schema.</summary>
public sealed class SpaceRepository
{
    public const string DefaultSpaceId = "default";

    private readonly BrowserDatabase _database;

    public SpaceRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<IReadOnlyList<SpaceInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, color, position, created_at
            FROM spaces
            ORDER BY position, created_at, id;
            """;

        var results = new List<SpaceInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadSpace(reader));
        }

        return results;
    }

    public async Task<SpaceInfo?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, color, position, created_at FROM spaces WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSpace(reader) : null;
    }

    public async Task<SpaceInfo> CreateAsync(
        string name,
        string? color = null,
        CancellationToken cancellationToken = default)
    {
        var cleanName = RequireName(name);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        int position;
        await using (var max = connection.CreateCommand())
        {
            max.Transaction = transaction;
            max.CommandText = "SELECT COALESCE(MAX(position) + 1, 0) FROM spaces;";
            position = Convert.ToInt32(await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        var id = "s-" + Guid.NewGuid().ToString("N")[..8];
        var space = new SpaceInfo
        {
            Id = id,
            Name = cleanName,
            Color = NormalizeColor(color),
            Position = position,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO spaces (id, name, color, position, created_at)
                VALUES ($id, $name, $color, $position, $createdAt);
                """;
            insert.Parameters.AddWithValue("$id", space.Id);
            insert.Parameters.AddWithValue("$name", space.Name);
            insert.Parameters.AddWithValue("$color", space.Color);
            insert.Parameters.AddWithValue("$position", space.Position);
            insert.Parameters.AddWithValue("$createdAt", space.CreatedAt.ToUnixTimeMilliseconds());
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return space;
    }

    public async Task<bool> UpdateAsync(SpaceInfo space, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (string.IsNullOrWhiteSpace(space.Id))
        {
            return false;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE spaces
            SET name = $name, color = $color, position = $position
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", space.Id);
        command.Parameters.AddWithValue("$name", RequireName(space.Name));
        command.Parameters.AddWithValue("$color", NormalizeColor(space.Color));
        command.Parameters.AddWithValue("$position", Math.Max(0, space.Position));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (string.Equals(id, DefaultSpaceId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The default space cannot be deleted.");
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM spaces WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task ReorderAsync(IReadOnlyList<string> orderedIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderedIds);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < orderedIds.Count; i++)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE spaces SET position = $position WHERE id = $id;";
            command.Parameters.AddWithValue("$position", i);
            command.Parameters.AddWithValue("$id", orderedIds[i]);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static SpaceInfo ReadSpace(SqliteDataReader reader) => new()
    {
        Id = reader.GetString(0),
        Name = reader.GetString(1),
        Color = reader.GetString(2),
        Position = reader.GetInt32(3),
        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
    };

    private static string RequireName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Space name cannot be empty.", nameof(name));
        }

        return trimmed.Length > 50 ? trimmed[..50].TrimEnd() : trimmed;
    }

    private static string NormalizeColor(string? color) =>
        string.IsNullOrWhiteSpace(color) ? "#FFFFFFFF" : color.Trim();
}
