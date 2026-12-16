using System.IO;
using Microsoft.Data.Sqlite;
using PrismBolt.Data;

namespace PrismBolt.Tests;

public sealed class HistoryImporterTests : IDisposable
{
    private const long ChromeEpochOffsetMs = 11644473600000L;
    private readonly string _directory;

    public HistoryImporterTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        BrowserDatabase.EnsureProvider();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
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

    [Fact]
    public async Task Import_ChromiumHistory_ConvertsTimestampsAndFiltersUnsupported()
    {
        using var db = new TestDatabase();
        var history = new HistoryRepository(db.Database);
        var source = Path.Combine(_directory, "History");
        var visited = new DateTimeOffset(2024, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var unixMs = visited.ToUnixTimeMilliseconds();
        var webkitMicros = (unixMs + ChromeEpochOffsetMs) * 1000;

        using (var connection = OpenRaw(source))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT, last_visit_time INTEGER);
                INSERT INTO urls (url, title, last_visit_time) VALUES
                    ('https://chrome.test/a', 'Chrome A', $time),
                    ('chrome://settings', 'Settings', $time),
                    ('https://zero.test/', 'Zero', 0),
                    ('https://future.test/', 'Future', 99999999999999999);
                """;
            command.Parameters.AddWithValue("$time", webkitMicros);
            command.ExecuteNonQuery();
        }

        var result = await HistoryImporter.ImportAsync(source, history);

        Assert.Equal("Chrome/Edge", result.SourceFormat);
        Assert.Equal(1, result.Imported);
        Assert.Equal(1, await history.CountAsync());
        var recent = await history.GetRecentAsync(10);
        Assert.Equal("https://chrome.test/a", recent[0].Url);
        Assert.Equal("Chrome A", recent[0].Title);
        Assert.Equal(visited, recent[0].LastVisitedAt);
    }

    [Fact]
    public async Task Import_FirefoxHistory_ConvertsTimestamps()
    {
        using var db = new TestDatabase();
        var history = new HistoryRepository(db.Database);
        var source = Path.Combine(_directory, "places.sqlite");
        var visited = new DateTimeOffset(2024, 6, 7, 8, 9, 10, TimeSpan.Zero);
        var firefoxMicros = visited.ToUnixTimeMilliseconds() * 1000;

        using (var connection = OpenRaw(source))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url TEXT, title TEXT, last_visit_date INTEGER);
                INSERT INTO moz_places (url, title, last_visit_date) VALUES
                    ('https://firefox.test/page', 'Firefox Page', $time),
                    ('place:sort=8', 'Place', $time),
                    ('https://null.test/', 'Null', NULL);
                """;
            command.Parameters.AddWithValue("$time", firefoxMicros);
            command.ExecuteNonQuery();
        }

        var result = await HistoryImporter.ImportAsync(source, history);

        Assert.Equal("Firefox", result.SourceFormat);
        Assert.Equal(1, result.Imported);
        var frequent = await history.GetFrequentAsync(10);
        Assert.Equal("https://firefox.test/page", frequent[0].Url);
        Assert.Equal(visited, frequent[0].LastVisitedAt);
    }

    [Fact]
    public async Task Import_UnsupportedSingleFileHistory_Throws()
    {
        using var db = new TestDatabase();
        var history = new HistoryRepository(db.Database);
        var source = Path.Combine(_directory, "other.db");
        using (var connection = OpenRaw(source))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated (id INTEGER PRIMARY KEY);";
            command.ExecuteNonQuery();
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryImporter.ImportAsync(source, history));
    }

    [Fact]
    public async Task Import_MissingFile_ThrowsFileNotFound()
    {
        using var db = new TestDatabase();
        var history = new HistoryRepository(db.Database);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            HistoryImporter.ImportAsync(Path.Combine(_directory, "missing"), history));
    }

    private static SqliteConnection OpenRaw(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }
}
