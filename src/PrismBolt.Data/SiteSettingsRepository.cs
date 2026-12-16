using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Per-origin settings introduced in M1; M2 uses keep-awake.</summary>
public sealed class SiteSettingsRepository
{
    private readonly BrowserDatabase _database;

    public SiteSettingsRepository(BrowserDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public async Task<SiteSettings?> GetAsync(string origin, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return null;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT origin, zoom_factor, custom_css, dark_mode, keep_awake, translate_language, hidden_selectors, updated_at
            FROM site_settings
            WHERE origin = $origin;
            """;
        command.Parameters.AddWithValue("$origin", origin.Trim().ToLowerInvariant());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new SiteSettings
        {
            Origin = reader.GetString(0),
            ZoomFactor = reader.GetDouble(1),
            CustomCss = reader.GetString(2),
            DarkMode = reader.GetInt64(3) != 0,
            KeepAwake = reader.GetInt64(4) != 0,
            TranslateLanguage = reader.GetString(5),
            HiddenSelectors = reader.GetString(6),
            UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        };
    }

    public async Task SetKeepAwakeAsync(string origin, bool keepAwake, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            throw new ArgumentException("Origin cannot be empty.", nameof(origin));
        }

        var key = origin.Trim().ToLowerInvariant();
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO site_settings (origin, keep_awake, updated_at)
            VALUES ($origin, $keepAwake, $updatedAt)
            ON CONFLICT(origin) DO UPDATE SET
                keep_awake = excluded.keep_awake,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$origin", key);
        command.Parameters.AddWithValue("$keepAwake", keepAwake ? 1 : 0);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> GetKeepAwakeAsync(string origin, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT keep_awake FROM site_settings WHERE origin = $origin;";
        command.Parameters.AddWithValue("$origin", origin.Trim().ToLowerInvariant());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is not null && value is not DBNull && Convert.ToInt64(value) != 0;
    }

    public async Task<IReadOnlyList<string>> ListKeepAwakeOriginsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT origin FROM site_settings WHERE keep_awake = 1 ORDER BY origin;";

        var results = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.GetString(0));
        }

        return results;
    }
}
