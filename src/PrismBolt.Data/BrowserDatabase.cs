using Microsoft.Data.Sqlite;

namespace PrismBolt.Data;

/// <summary>
/// Owns the per-profile SQLite database file, provider bootstrap, and schema migrations.
/// The same SQLCipher-enabled provider is used for the plaintext browser database and,
/// later, the encrypted vault (which sets a key before any other statement).
/// </summary>
public sealed class BrowserDatabase
{
    private static int _providerInitialized;

    private readonly string _connectionString;

    public string DatabasePath { get; }

    public BrowserDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        EnsureProvider();

        DatabasePath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString();

        Migrate();
    }

    /// <summary>Initializes the bundled native SQLite provider exactly once per process.</summary>
    public static void EnsureProvider()
    {
        if (Interlocked.Exchange(ref _providerInitialized, 1) == 0)
        {
            SQLitePCL.Batteries_V2.Init();
        }
    }

    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();

        return connection;
    }

    public int GetSchemaVersion()
    {
        using var connection = OpenConnection();
        return GetUserVersion(connection);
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

    private static readonly Migration[] Migrations =
    [
        new(1, """
            CREATE TABLE history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                url TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                visited_at INTEGER NOT NULL
            );
            CREATE INDEX ix_history_url_visited ON history (url, visited_at DESC, id DESC);
            CREATE INDEX ix_history_visited ON history (visited_at DESC, id DESC);

            CREATE TABLE closed_tabs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                url TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                position INTEGER NOT NULL DEFAULT 0,
                closed_at INTEGER NOT NULL
            );
            CREATE INDEX ix_closed_tabs_closed ON closed_tabs (closed_at DESC, id DESC);

            CREATE TABLE site_settings (
                origin TEXT PRIMARY KEY NOT NULL,
                zoom_factor REAL NOT NULL DEFAULT 1.0,
                custom_css TEXT NOT NULL DEFAULT '',
                dark_mode INTEGER NOT NULL DEFAULT 0,
                keep_awake INTEGER NOT NULL DEFAULT 0,
                translate_language TEXT NOT NULL DEFAULT '',
                hidden_selectors TEXT NOT NULL DEFAULT '',
                updated_at INTEGER NOT NULL
            );
            """),
    ];

    private sealed record Migration(int Version, string Sql);
}
