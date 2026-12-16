using Microsoft.Data.Sqlite;

namespace PrismBolt.Data;

/// <summary>
/// The encrypted password vault. The database is a SQLCipher file opened with a raw
/// 256-bit key; the key itself is protected with DPAPI by the app layer so it never
/// touches disk in plaintext. Every connection sets the key before any other statement.
/// </summary>
public sealed class VaultDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly string _keyHex;
    private bool _disposed;

    public string DatabasePath { get; }

    public VaultDatabase(string databasePath, byte[] key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("Vault keys must be 16, 24, or 32 bytes.", nameof(key));
        }

        BrowserDatabase.EnsureProvider();

        DatabasePath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _keyHex = Convert.ToHexString(key);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString();

        Migrate();
    }

    public SqliteConnection OpenConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return SqlitePools.Open(_connectionString, connection =>
        {
            using (var key = connection.CreateCommand())
            {
                // Only hex digits from Convert.ToHexString are embedded, so this is injection-safe.
                key.CommandText = $"PRAGMA key = \"x'{_keyHex}'\";";
                key.ExecuteNonQuery();
            }

            using (var busy = connection.CreateCommand())
            {
                busy.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON;";
                busy.ExecuteNonQuery();
            }

            // Opening a SQLCipher file with the wrong key fails on the first read. Verify now
            // so callers get a clear failure instead of a corrupt-looking table later.
            using var verify = connection.CreateCommand();
            verify.CommandText = "SELECT count(*) FROM sqlite_master;";
            verify.ExecuteScalar();
        });
    }

    private void Migrate()
    {
        using var connection = OpenConnection();

        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }

        var current = GetUserVersion(connection);
        foreach (var migration in Migrations)
        {
            if (migration.Version <= current)
            {
                continue;
            }

            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = migration.Sql;
                command.ExecuteNonQuery();
            }

            using (var version = connection.CreateCommand())
            {
                version.Transaction = transaction;
                version.CommandText = $"PRAGMA user_version = {migration.Version};";
                version.ExecuteNonQuery();
            }

            transaction.Commit();
            current = migration.Version;
        }
    }

    private static int GetUserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SqlitePools.ClearAll();
    }

    private static readonly Migration[] Migrations =
    [
        new(1, """
            CREATE TABLE passwords (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                origin TEXT NOT NULL,
                url TEXT NOT NULL DEFAULT '',
                title TEXT NOT NULL DEFAULT '',
                username TEXT NOT NULL DEFAULT '',
                password TEXT NOT NULL,
                notes TEXT NOT NULL DEFAULT '',
                created_at INTEGER NOT NULL,
                updated_at INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX ux_passwords_origin_username ON passwords (origin, username);
            CREATE INDEX ix_passwords_origin ON passwords (origin, id);
            CREATE INDEX ix_passwords_updated ON passwords (updated_at DESC, id DESC);
            """),
    ];

    private sealed record Migration(int Version, string Sql);
}
