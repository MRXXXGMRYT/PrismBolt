using System.Globalization;
using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>
/// Reads history from copies of Chrome/Edge (History) and Firefox (places.sqlite)
/// databases. The source file is never opened directly; workspace copies include
/// any WAL/SHM companions so recent visits are visible.
/// </summary>
public static class HistoryImporter
{
    private const long ChromeEpochOffsetMs = 11644473600000L;
    private const int MaxRows = 50_000;

    public static async Task<HistoryImportResult> ImportAsync(
        string sourcePath,
        HistoryRepository history,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(history);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("History database was not found.", sourcePath);
        }

        var workspace = Path.Combine(Path.GetTempPath(), "PrismBoltImport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);

        try
        {
            var copyPath = Path.Combine(workspace, "history-copy.sqlite");
            CopyWithCompanions(sourcePath, copyPath);

            var entries = new List<HistoryImportEntry>();
            string format;

            await using (var connection = OpenCopy(copyPath))
            {
                var tables = await ListTablesAsync(connection, cancellationToken).ConfigureAwait(false);
                if (tables.Contains("moz_places"))
                {
                    format = "Firefox";
                    await ReadFirefoxAsync(connection, entries, cancellationToken).ConfigureAwait(false);
                }
                else if (tables.Contains("urls"))
                {
                    format = "Chrome/Edge";
                    await ReadChromiumAsync(connection, entries, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    throw new InvalidDataException("No supported browser history was found in the file.");
                }
            }

            SqliteConnection.ClearAllPools();
            var imported = entries.Count == 0
                ? 0
                : await history.RecordVisitsAsync(entries, cancellationToken).ConfigureAwait(false);

            return new HistoryImportResult(imported, format);
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                Directory.Delete(workspace, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static SqliteConnection OpenCopy(string copyPath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = copyPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    private static void CopyWithCompanions(string sourcePath, string copyPath)
    {
        CopyShared(sourcePath, copyPath);
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var sourceCompanion = sourcePath + suffix;
            if (File.Exists(sourceCompanion))
            {
                try
                {
                    CopyShared(sourceCompanion, copyPath + suffix);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static void CopyShared(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static async Task<HashSet<string>> ListTablesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static async Task ReadChromiumAsync(
        SqliteConnection connection,
        List<HistoryImportEntry> entries,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT url, title, last_visit_time
            FROM urls
            WHERE url IS NOT NULL AND url <> '' AND last_visit_time > 0
            ORDER BY last_visit_time DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", MaxRows);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var url = reader.GetString(0);
            if (!IsImportableUrl(url))
            {
                continue;
            }

            var webkitMicros = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
            if (webkitMicros <= 0)
            {
                continue;
            }

            var unixMs = (webkitMicros / 1000) - ChromeEpochOffsetMs;
            if (!IsPlausibleTimestamp(unixMs))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            entries.Add(new HistoryImportEntry(url, title, DateTimeOffset.FromUnixTimeMilliseconds(unixMs)));
        }
    }

    private static async Task ReadFirefoxAsync(
        SqliteConnection connection,
        List<HistoryImportEntry> entries,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT url, title, last_visit_date
            FROM moz_places
            WHERE url IS NOT NULL AND url <> '' AND last_visit_date IS NOT NULL AND last_visit_date > 0
            ORDER BY last_visit_date DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", MaxRows);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var url = reader.GetString(0);
            if (!IsImportableUrl(url))
            {
                continue;
            }

            var unixMicros = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
            if (unixMicros <= 0)
            {
                continue;
            }

            var unixMs = unixMicros / 1000;
            if (!IsPlausibleTimestamp(unixMs))
            {
                continue;
            }

            var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            entries.Add(new HistoryImportEntry(url, title, DateTimeOffset.FromUnixTimeMilliseconds(unixMs)));
        }
    }

    private static bool IsImportableUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static bool IsPlausibleTimestamp(long unixMs)
    {
        // 2000-01-01 through roughly one year past now.
        const long min = 946_684_800_000L;
        var max = DateTimeOffset.UtcNow.AddYears(1).ToUnixTimeMilliseconds();
        return unixMs >= min && unixMs <= max;
    }

    public static string DescribeTimestamp(DateTimeOffset value) =>
        value.ToString("u", CultureInfo.InvariantCulture);
}
