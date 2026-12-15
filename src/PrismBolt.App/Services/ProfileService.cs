using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// Maintains the profile registry (profiles.json). Milestone 1 uses the default profile;
/// the registry shape is already multi-profile for Milestone 2.
/// </summary>
public sealed class ProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppPaths _paths;
    private readonly FileLogger _log;

    public ProfilesFile Registry { get; private set; } = new();

    public ProfileService(AppPaths paths, FileLogger log)
    {
        _paths = paths;
        _log = log;
        _paths.EnsureCreated();
        Load();
    }

    public ProfileInfo ActiveProfile
    {
        get
        {
            var id = Registry.ActiveProfileId;
            var profile = Registry.Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            if (profile is null)
            {
                profile = Registry.Profiles.FirstOrDefault() ?? CreateDefaultProfile();
                Registry.ActiveProfileId = profile.Id;
            }

            return profile;
        }
    }

    public string ActiveProfileId => ActiveProfile.Id;

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(_paths.DataRoot);
            var json = JsonSerializer.Serialize(Registry, JsonOptions);
            var temp = _paths.ProfilesFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _paths.ProfilesFile, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.Exception("Failed to save profiles registry", ex);
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_paths.ProfilesFile))
            {
                var json = File.ReadAllText(_paths.ProfilesFile);
                var registry = JsonSerializer.Deserialize<ProfilesFile>(json, JsonOptions);
                if (registry is not null)
                {
                    Registry = registry;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Exception("Failed to read profiles registry; using defaults", ex);
            Registry = new ProfilesFile();
        }

        Registry.Profiles ??= new List<ProfileInfo>();
        if (Registry.Profiles.Count == 0)
        {
            Registry.Profiles.Add(CreateDefaultProfile());
        }

        if (string.IsNullOrWhiteSpace(Registry.ActiveProfileId)
            || !Registry.Profiles.Any(p => string.Equals(p.Id, Registry.ActiveProfileId, StringComparison.OrdinalIgnoreCase)))
        {
            Registry.ActiveProfileId = Registry.Profiles[0].Id;
        }

        Directory.CreateDirectory(_paths.ProfileDirectory(ActiveProfileId));
        Save();
    }

    private static ProfileInfo CreateDefaultProfile() => new()
    {
        Id = "default",
        Name = "Default",
        CreatedAt = DateTimeOffset.UtcNow,
    };
}
