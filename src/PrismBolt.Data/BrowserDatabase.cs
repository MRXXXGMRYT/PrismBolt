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
        return SqlitePools.Open(_connectionString, static connection =>
        {
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        });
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
        new(2, """
            CREATE TABLE spaces (
                id TEXT PRIMARY KEY NOT NULL,
                name TEXT NOT NULL,
                color TEXT NOT NULL DEFAULT '#FFFFFFFF',
                position INTEGER NOT NULL DEFAULT 0,
                created_at INTEGER NOT NULL
            );
            INSERT INTO spaces (id, name, color, position, created_at)
            VALUES ('default', 'Default', '#FFFFFFFF', 0, CAST(strftime('%s', 'now') AS INTEGER) * 1000);

            CREATE TABLE tab_groups (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                space_id TEXT NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
                name TEXT NOT NULL,
                color TEXT NOT NULL DEFAULT '#FFFFFFFF',
                collapsed INTEGER NOT NULL DEFAULT 0,
                position INTEGER NOT NULL DEFAULT 0,
                created_at INTEGER NOT NULL
            );
            CREATE INDEX ix_tab_groups_space ON tab_groups (space_id, position, id);

            CREATE TABLE pinned_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                space_id TEXT NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
                parent_id INTEGER REFERENCES pinned_items(id) ON DELETE CASCADE,
                kind INTEGER NOT NULL DEFAULT 0,
                title TEXT NOT NULL,
                url TEXT NOT NULL DEFAULT '',
                position INTEGER NOT NULL DEFAULT 0,
                last_checked_at INTEGER,
                created_at INTEGER NOT NULL
            );
            CREATE INDEX ix_pinned_space ON pinned_items (space_id, parent_id, position, id);

            CREATE TABLE live_feed_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                folder_id INTEGER NOT NULL REFERENCES pinned_items(id) ON DELETE CASCADE,
                title TEXT NOT NULL,
                url TEXT NOT NULL,
                published_at INTEGER,
                is_read INTEGER NOT NULL DEFAULT 0,
                UNIQUE (folder_id, url)
            );
            CREATE INDEX ix_live_feed_folder ON live_feed_items (folder_id, published_at DESC, id DESC);

            CREATE TABLE bookmarks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                parent_id INTEGER REFERENCES bookmarks(id) ON DELETE CASCADE,
                kind INTEGER NOT NULL DEFAULT 0,
                title TEXT NOT NULL,
                url TEXT NOT NULL DEFAULT '',
                position INTEGER NOT NULL DEFAULT 0,
                created_at INTEGER NOT NULL,
                updated_at INTEGER NOT NULL
            );
            CREATE INDEX ix_bookmarks_parent ON bookmarks (parent_id, position, id);
            CREATE INDEX ix_bookmarks_url ON bookmarks (url);

            CREATE TABLE downloads (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                url TEXT NOT NULL,
                file_name TEXT NOT NULL,
                target_path TEXT NOT NULL,
                total_bytes INTEGER NOT NULL DEFAULT 0,
                received_bytes INTEGER NOT NULL DEFAULT 0,
                state INTEGER NOT NULL DEFAULT 0,
                started_at INTEGER NOT NULL,
                completed_at INTEGER
            );
            CREATE INDEX ix_downloads_started ON downloads (started_at DESC, id DESC);
            """),
        new(3, """
            ALTER TABLE site_settings ADD COLUMN ad_block_enabled INTEGER NOT NULL DEFAULT 1;
            """),
        new(4, """
            ALTER TABLE pinned_items ADD COLUMN sync_id TEXT;
            UPDATE pinned_items SET sync_id = lower(hex(randomblob(8))) WHERE sync_id IS NULL;
            CREATE UNIQUE INDEX ux_pinned_items_sync ON pinned_items (sync_id);

            ALTER TABLE bookmarks ADD COLUMN sync_id TEXT;
            UPDATE bookmarks SET sync_id = lower(hex(randomblob(8))) WHERE sync_id IS NULL;
            CREATE UNIQUE INDEX ux_bookmarks_sync ON bookmarks (sync_id);
            """),
    ];

    private sealed record Migration(int Version, string Sql);
}
