using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>CRUD for the encrypted password vault.</summary>
public sealed class PasswordRepository
{
    private const string SelectColumns =
        "id, origin, url, title, username, password, notes, created_at, updated_at";

    private readonly VaultDatabase _database;

    public PasswordRepository(VaultDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<IReadOnlyList<PasswordEntry>> ListAsync(
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();

        if (string.IsNullOrWhiteSpace(search))
        {
            command.CommandText = $"SELECT {SelectColumns} FROM passwords ORDER BY title COLLATE NOCASE, username COLLATE NOCASE;";
        }
        else
        {
            command.CommandText = $"""
                SELECT {SelectColumns} FROM passwords
                WHERE title LIKE $query ESCAPE '\'
                   OR origin LIKE $query ESCAPE '\'
                   OR url LIKE $query ESCAPE '\'
                   OR username LIKE $query ESCAPE '\'
                ORDER BY title COLLATE NOCASE, username COLLATE NOCASE;
                """;
            command.Parameters.AddWithValue("$query", $"%{EscapeLike(search.Trim())}%");
        }

        var results = new List<PasswordEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Read(reader));
        }

        return results;
    }

    public async Task<PasswordEntry?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM passwords WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<PasswordEntry>> FindByOriginAsync(
        string origin,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {SelectColumns} FROM passwords
            WHERE origin = $origin
            ORDER BY username COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$origin", origin.Trim().ToLowerInvariant());

        var results = new List<PasswordEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Read(reader));
        }

        return results;
    }

    public async Task<long> AddAsync(PasswordEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Validate(entry);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO passwords (origin, url, title, username, password, notes, created_at, updated_at)
            VALUES ($origin, $url, $title, $username, $password, $notes, $createdAt, $updatedAt);
            SELECT last_insert_rowid();
            """;
        Bind(command, entry, includeId: false);
        var id = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        entry.Id = id;
        return id;
    }

    public async Task<bool> UpdateAsync(PasswordEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Validate(entry);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE passwords SET
                origin = $origin,
                url = $url,
                title = $title,
                username = $username,
                password = $password,
                notes = $notes,
                updated_at = $updatedAt
            WHERE id = $id;
            """;
        Bind(command, entry, includeId: true);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM passwords WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>Insert or update by (origin, username); returns true when a row was updated.</summary>
    public async Task<bool> UpsertAsync(PasswordEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Validate(entry);

        await using var connection = _database.OpenConnection();
        var exists = false;
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT 1 FROM passwords WHERE origin = $origin AND username = $username LIMIT 1;";
            check.Parameters.AddWithValue("$origin", entry.Origin.Trim().ToLowerInvariant());
            check.Parameters.AddWithValue("$username", entry.Username ?? string.Empty);
            exists = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO passwords (origin, url, title, username, password, notes, created_at, updated_at)
            VALUES ($origin, $url, $title, $username, $password, $notes, $createdAt, $updatedAt)
            ON CONFLICT(origin, username) DO UPDATE SET
                url = excluded.url,
                title = excluded.title,
                password = excluded.password,
                notes = excluded.notes,
                updated_at = excluded.updated_at;
            """;
        Bind(command, entry, includeId: false);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return exists;
    }

    public async Task<int> ImportAsync(
        IEnumerable<PasswordEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        await using var connection = _database.OpenConnection();
        await using var transaction = connection.BeginTransaction();
        var count = 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Validate(entry);

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO passwords (origin, url, title, username, password, notes, created_at, updated_at)
                VALUES ($origin, $url, $title, $username, $password, $notes, $createdAt, $updatedAt)
                ON CONFLICT(origin, username) DO UPDATE SET
                    url = excluded.url,
                    title = excluded.title,
                    password = excluded.password,
                    notes = excluded.notes,
                    updated_at = excluded.updated_at;
                """;
            Bind(command, entry, includeId: false);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            count++;
        }

        transaction.Commit();
        return count;
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM passwords;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM passwords;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Bind(SqliteCommand command, PasswordEntry entry, bool includeId)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        command.Parameters.AddWithValue("$origin", entry.Origin.Trim().ToLowerInvariant());
        command.Parameters.AddWithValue("$url", entry.Url ?? string.Empty);
        command.Parameters.AddWithValue("$title", entry.Title ?? string.Empty);
        command.Parameters.AddWithValue("$username", entry.Username ?? string.Empty);
        command.Parameters.AddWithValue("$password", entry.Password ?? string.Empty);
        command.Parameters.AddWithValue("$notes", entry.Notes ?? string.Empty);
        command.Parameters.AddWithValue("$createdAt", entry.CreatedAt == default
            ? now
            : entry.CreatedAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$updatedAt", now);
        if (includeId)
        {
            command.Parameters.AddWithValue("$id", entry.Id);
        }
    }

    private static PasswordEntry Read(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Origin = reader.GetString(1),
        Url = reader.GetString(2),
        Title = reader.GetString(3),
        Username = reader.GetString(4),
        Password = reader.GetString(5),
        Notes = reader.GetString(6),
        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
    };

    private static void Validate(PasswordEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Origin))
        {
            throw new ArgumentException("A password entry needs an origin.", nameof(entry));
        }

        if (string.IsNullOrEmpty(entry.Password))
        {
            throw new ArgumentException("A password entry needs a password.", nameof(entry));
        }
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
