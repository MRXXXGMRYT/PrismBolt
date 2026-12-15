using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class BrowserDatabaseTests
{
    [Fact]
    public void Constructor_CreatesFileAndSchemaVersionOne()
    {
        using var db = new TestDatabase();

        Assert.True(File.Exists(db.DatabasePath));
        Assert.Equal(1, db.Database.GetSchemaVersion());
    }

    [Fact]
    public void Constructor_CreatesExpectedTables()
    {
        using var db = new TestDatabase();
        using var connection = db.Database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        using var reader = command.ExecuteReader();

        var tables = new List<string>();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        Assert.Contains("history", tables);
        Assert.Contains("closed_tabs", tables);
        Assert.Contains("site_settings", tables);
    }

    [Fact]
    public void Reopen_ExistingDatabase_KeepsSchemaVersion()
    {
        using var db = new TestDatabase();

        var reopened = db.Reopen();

        Assert.Equal(1, reopened.GetSchemaVersion());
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
}
