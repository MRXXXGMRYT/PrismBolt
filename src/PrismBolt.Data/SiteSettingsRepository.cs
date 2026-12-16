using Microsoft.Data.Sqlite;
using PrismBolt.Core.Models;

namespace PrismBolt.Data;

/// <summary>Per-origin overrides: zoom, custom CSS, darkening, hidden elements,
/// keep-awake, ad blocking, translate rules, and translation language.</summary>
public sealed class SiteSettingsRepository
{
    private const string SelectColumns =
        "origin, zoom_factor, custom_css, dark_mode, keep_awake, translate_language, hidden_selectors, updated_at, ad_block_enabled";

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
        command.CommandText = $"SELECT {SelectColumns} FROM site_settings WHERE origin = $origin;";
        command.Parameters.AddWithValue("$origin", NormalizeOrigin(origin));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return Read(reader);
    }

    public async Task<IReadOnlyList<SiteSettings>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM site_settings ORDER BY origin;";

        var results = new List<SiteSettings>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Read(reader));
        }

        return results;
    }

    public async Task SaveAsync(SiteSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.Origin))
        {
            throw new ArgumentException("Origin cannot be empty.", nameof(settings));
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO site_settings
                (origin, zoom_factor, custom_css, dark_mode, keep_awake, translate_language,
                 hidden_selectors, updated_at, ad_block_enabled)
            VALUES
                ($origin, $zoom, $css, $dark, $keepAwake, $translate, $hidden, $updatedAt, $adBlock)
            ON CONFLICT(origin) DO UPDATE SET
                zoom_factor = excluded.zoom_factor,
                custom_css = excluded.custom_css,
                dark_mode = excluded.dark_mode,
                keep_awake = excluded.keep_awake,
                translate_language = excluded.translate_language,
                hidden_selectors = excluded.hidden_selectors,
                updated_at = excluded.updated_at,
                ad_block_enabled = excluded.ad_block_enabled;
            """;
        command.Parameters.AddWithValue("$origin", NormalizeOrigin(settings.Origin));
        command.Parameters.AddWithValue("$zoom", Math.Clamp(settings.ZoomFactor, 0.25, 5.0));
        command.Parameters.AddWithValue("$css", settings.CustomCss ?? string.Empty);
        command.Parameters.AddWithValue("$dark", settings.DarkMode ? 1 : 0);
        command.Parameters.AddWithValue("$keepAwake", settings.KeepAwake ? 1 : 0);
        command.Parameters.AddWithValue("$translate", settings.TranslateLanguage ?? string.Empty);
        command.Parameters.AddWithValue("$hidden", settings.HiddenSelectors ?? string.Empty);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$adBlock", settings.AdBlockEnabled ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string origin, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return;
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM site_settings WHERE origin = $origin;";
        command.Parameters.AddWithValue("$origin", NormalizeOrigin(origin));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetKeepAwakeAsync(string origin, bool keepAwake, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            throw new ArgumentException("Origin cannot be empty.", nameof(origin));
        }

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO site_settings (origin, keep_awake, updated_at)
            VALUES ($origin, $keepAwake, $updatedAt)
            ON CONFLICT(origin) DO UPDATE SET
                keep_awake = excluded.keep_awake,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$origin", NormalizeOrigin(origin));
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
        command.Parameters.AddWithValue("$origin", NormalizeOrigin(origin));
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is not null and not DBNull && Convert.ToInt64(value) != 0;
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

    private static SiteSettings Read(SqliteDataReader reader) => new()
    {
        Origin = reader.GetString(0),
        ZoomFactor = reader.GetDouble(1),
        CustomCss = reader.GetString(2),
        DarkMode = reader.GetInt64(3) != 0,
        KeepAwake = reader.GetInt64(4) != 0,
        TranslateLanguage = reader.GetString(5),
        HiddenSelectors = reader.GetString(6),
        UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        AdBlockEnabled = reader.GetInt64(8) != 0,
    };

    private static string NormalizeOrigin(string origin) => origin.Trim().ToLowerInvariant();
}
