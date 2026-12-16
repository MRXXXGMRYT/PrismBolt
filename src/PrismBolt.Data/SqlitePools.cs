using Microsoft.Data.Sqlite;

namespace PrismBolt.Data;

/// <summary>
/// Serializes pooled SQLite connection opens with <see cref="SqliteConnection.ClearAllPools"/>.
/// Clearing pools while another thread is renting a connection can dispose the pooled
/// native handle underneath it (observed as an ObjectDisposedException from
/// SQLitePCL.sqlite3). Pool state is process-wide, so one gate covers BrowserDatabase,
/// VaultDatabase, and profile/import cleanup.
/// </summary>
public static class SqlitePools
{
    private static readonly object Gate = new();

    /// <summary>
    /// Opens a pooled connection and runs its initial configuration while holding the
    /// pool gate, so a concurrent clear cannot invalidate the connection mid-setup.
    /// </summary>
    public static SqliteConnection Open(string connectionString, Action<SqliteConnection>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        lock (Gate)
        {
            var connection = new SqliteConnection(connectionString);
            try
            {
                connection.Open();
                configure?.Invoke(connection);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
    }

    /// <summary>Clears every idle pooled connection without racing an open in progress.</summary>
    public static void ClearAll()
    {
        lock (Gate)
        {
            SqliteConnection.ClearAllPools();
        }
    }
}
