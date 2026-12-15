using System.Text.Json;
using System.Text.Json.Serialization;
using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

/// <summary>Loads and saves per-profile settings as JSON. Missing or corrupt files fall back to defaults.</summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        try
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                if (settings is not null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Fall through to defaults; the caller logs diagnostics.
        }

        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    public static void Save(string filePath, AppSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(settings);

        settings.Normalize();

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        var tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static AppSettings Clone(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        var clone = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
        clone.Normalize();
        return clone;
    }

    public static string Serialize(AppSettings settings) =>
        JsonSerializer.Serialize(settings, SerializerOptions);

    public static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
        settings.Normalize();
        return settings;
    }
}
