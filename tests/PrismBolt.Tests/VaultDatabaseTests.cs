using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class VaultDatabaseTests : IDisposable
{
    private readonly string _directory;
    private readonly string _path;

    public VaultDatabaseTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "vault.db");
    }

    [Fact]
    public void Constructor_CreatesEncryptedDatabase()
    {
        var key = NewKey();
        using (var vault = new VaultDatabase(_path, key))
        {
            using var connection = vault.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'passwords';";
            Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
        }

        var bytes = File.ReadAllBytes(_path);
        var header = System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(16, bytes.Length));
        Assert.DoesNotContain("SQLite format 3", header);
    }

    [Fact]
    public void WrongKey_FailsToOpen()
    {
        var key = NewKey();
        using (var vault = new VaultDatabase(_path, key))
        {
            vault.OpenConnection().Dispose();
        }

        SqlitePools.ClearAll();
        var wrong = NewKey();
        Assert.ThrowsAny<SqliteException>(() => new VaultDatabase(_path, wrong));
    }

    [Fact]
    public void InvalidKeyLength_Throws()
    {
        Assert.Throws<ArgumentException>(() => new VaultDatabase(_path, new byte[8]));
        Assert.ThrowsAny<ArgumentException>(() => new VaultDatabase(" ", NewKey()));
    }

    [Fact]
    public void KeyCanBeReopened()
    {
        var key = NewKey();
        using (var vault = new VaultDatabase(_path, key))
        {
            using var connection = vault.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
        }

        using var reopened = new VaultDatabase(_path, key);
        using var check = reopened.OpenConnection();
        using var version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version;";
        Assert.Equal(1L, Convert.ToInt64(version.ExecuteScalar()));
    }

    private static byte[] NewKey()
    {
        var key = new byte[32];
        Random.Shared.NextBytes(key);
        return key;
    }

    public void Dispose()
    {
        SqlitePools.ClearAll();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
