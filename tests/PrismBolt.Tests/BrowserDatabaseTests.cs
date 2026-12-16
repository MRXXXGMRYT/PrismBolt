using Microsoft.Data.Sqlite;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class BrowserDatabaseTests
{
    [Fact]
    public void Constructor_CreatesFileAndLatestSchemaVersion()
    {
        using var db = new TestDatabase();

        Assert.True(File.Exists(db.DatabasePath));
        Assert.Equal(3, db.Database.GetSchemaVersion());
    }

    [Fact]
    public void Constructor_CreatesExpectedTables()
    {
        using var db = new TestDatabase();
        var tables = ListTables(db.Database);

        Assert.Contains("history", tables);
        Assert.Contains("closed_tabs", tables);
        Assert.Contains("site_settings", tables);
        Assert.Contains("spaces", tables);
        Assert.Contains("tab_groups", tables);
        Assert.Contains("pinned_items", tables);
        Assert.Contains("live_feed_items", tables);
        Assert.Contains("bookmarks", tables);
        Assert.Contains("downloads", tables);
    }

    [Fact]
    public void Constructor_SeedsDefaultSpace()
    {
        using var db = new TestDatabase();
        using var connection = db.Database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, position FROM spaces;";
        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal("default", reader.GetString(0));
        Assert.Equal("Default", reader.GetString(1));
        Assert.Equal(0, reader.GetInt32(2));
        Assert.False(reader.Read());
    }

    [Fact]
    public void Reopen_ExistingDatabase_KeepsSchemaVersion()
    {
        using var db = new TestDatabase();

        var reopened = db.Reopen();

        Assert.Equal(3, reopened.GetSchemaVersion());
    }

    [Fact]
    public void Migrate_FromVersionOne_AddsLaterTablesAndPreservesData()
    {
        BrowserDatabase.EnsureProvider();
        var directory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "legacy.db");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE history (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        url TEXT NOT NULL,
                        title TEXT NOT NULL DEFAULT '',
                        visited_at INTEGER NOT NULL
                    );
                    CREATE TABLE closed_tabs (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        url TEXT NOT NULL,
                        title TEXT NOT NULL DEFAULT '',
                        position INTEGER NOT NULL DEFAULT 0,
                        closed_at INTEGER NOT NULL
                    );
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
                    INSERT INTO history (url, title, visited_at) VALUES ('https://kept.test/', 'Kept', 1700000000000);
                    PRAGMA user_version = 1;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new BrowserDatabase(path);

            Assert.Equal(3, database.GetSchemaVersion());
            var tables = ListTables(database);
            Assert.Contains("spaces", tables);
            Assert.Contains("bookmarks", tables);
            Assert.Contains("downloads", tables);
            using var check = database.OpenConnection();
            using var count = check.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM history WHERE url = 'https://kept.test/';";
            Assert.Equal(1L, Convert.ToInt64(count.ExecuteScalar()));

            using var adBlock = check.CreateCommand();
            adBlock.CommandText = "SELECT ad_block_enabled FROM site_settings WHERE origin = 'https://none.test';";
            adBlock.ExecuteScalar();
            using var pragma = check.CreateCommand();
            pragma.CommandText = "SELECT COUNT(*) FROM pragma_table_info('site_settings') WHERE name = 'ad_block_enabled';";
            Assert.Equal(1L, Convert.ToInt64(pragma.ExecuteScalar()));
        }
        finally
        {
            SqlitePools.ClearAll();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void OpenConnection_EnablesForeignKeys()
    {
        using var db = new TestDatabase();
        using var connection = db.Database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys;";

        Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsBlankPath(string? path)
    {
        Assert.ThrowsAny<ArgumentException>(() => new BrowserDatabase(path!));
    }

    private static List<string> ListTables(BrowserDatabase database)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        using var reader = command.ExecuteReader();

        var tables = new List<string>();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
