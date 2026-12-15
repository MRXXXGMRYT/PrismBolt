using Microsoft.Data.Sqlite;
using PrismBolt.Data;

namespace PrismBolt.Tests;

/// <summary>Creates an isolated on-disk database per test and removes it afterwards.</summary>
internal sealed class TestDatabase : IDisposable
{
    public string TempDirectory { get; }

    public string DatabasePath { get; }

    public BrowserDatabase Database { get; }

    public TestDatabase()
    {
        TempDirectory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempDirectory);
        DatabasePath = Path.Combine(TempDirectory, "browser.db");
        Database = new BrowserDatabase(DatabasePath);
    }

    public BrowserDatabase Reopen() => new(DatabasePath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(TempDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
