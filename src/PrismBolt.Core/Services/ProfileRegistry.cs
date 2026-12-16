using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismBolt.Core.Models;

namespace PrismBolt.Core.Services;

/// <summary>
/// Loads, validates, and saves the profile registry (profiles.json). Pure file and
/// model logic; the app layer adds logging and directory cleanup.
/// </summary>
public sealed class ProfileRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;

    public ProfilesFile Registry { get; private set; } = new();

    public ProfileRegistry(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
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
                if (!Registry.Profiles.Contains(profile))
                {
                    Registry.Profiles.Add(profile);
                }

                Registry.ActiveProfileId = profile.Id;
            }

            return profile;
        }
    }

    public string ActiveProfileId => ActiveProfile.Id;

    public IReadOnlyList<ProfileInfo> Profiles => Registry.Profiles;

    public ProfileInfo Create(string name, string? color = null)
    {
        var cleanName = ValidateName(name, null);
        string id;
        do
        {
            id = "p-" + Guid.NewGuid().ToString("N")[..8];
        }
        while (Registry.Profiles.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)));

        var profile = new ProfileInfo
        {
            Id = id,
            Name = cleanName,
            Color = NormalizeColor(color),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        Registry.Profiles.Add(profile);
        return profile;
    }

    public bool Rename(string id, string name, string? color = null)
    {
        var profile = Find(id);
        if (profile is null)
        {
            return false;
        }

        profile.Name = ValidateName(name, profile.Id);
        if (!string.IsNullOrWhiteSpace(color))
        {
            profile.Color = NormalizeColor(color);
        }

        return true;
    }

    public bool Delete(string id)
    {
        var profile = Find(id);
        if (profile is null)
        {
            return false;
        }

        if (Registry.Profiles.Count <= 1)
        {
            throw new InvalidOperationException("At least one profile is required.");
        }

        Registry.Profiles.Remove(profile);
        if (string.Equals(Registry.ActiveProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
        {
            Registry.ActiveProfileId = Registry.Profiles[0].Id;
        }

        return true;
    }

    public bool SetActive(string id)
    {
        var profile = Find(id);
        if (profile is null)
        {
            return false;
        }

        Registry.ActiveProfileId = profile.Id;
        return true;
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(Registry, JsonOptions);
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _filePath, overwrite: true);
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var registry = JsonSerializer.Deserialize<ProfilesFile>(json, JsonOptions);
                if (registry is not null)
                {
                    Registry = registry;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Registry = new ProfilesFile();
        }

        Registry.Profiles ??= new List<ProfileInfo>();
        Registry.Profiles.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Id));
        if (Registry.Profiles.Count == 0)
        {
            Registry.Profiles.Add(CreateDefaultProfile());
        }

        foreach (var profile in Registry.Profiles)
        {
            profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name.Trim();
            profile.Color = NormalizeColor(profile.Color);
        }

        if (string.IsNullOrWhiteSpace(Registry.ActiveProfileId)
            || !Registry.Profiles.Any(p => string.Equals(p.Id, Registry.ActiveProfileId, StringComparison.OrdinalIgnoreCase)))
        {
            Registry.ActiveProfileId = Registry.Profiles[0].Id;
        }
        else
        {
            Registry.ActiveProfileId = Registry.Profiles
                .First(p => string.Equals(p.Id, Registry.ActiveProfileId, StringComparison.OrdinalIgnoreCase)).Id;
        }
    }

    private ProfileInfo? Find(string id) =>
        Registry.Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private string ValidateName(string name, string? excludeId)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Profile name cannot be empty.", nameof(name));
        }

        if (trimmed.Length > 60)
        {
            trimmed = trimmed[..60].TrimEnd();
        }

        var duplicate = Registry.Profiles.Any(p =>
            !string.Equals(p.Id, excludeId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (duplicate)
        {
            throw new InvalidOperationException($"A profile named \"{trimmed}\" already exists.");
        }

        return trimmed;
    }

    private static string NormalizeColor(string? color) =>
        string.IsNullOrWhiteSpace(color) ? "#FFFFFFFF" : color.Trim();

    private static ProfileInfo CreateDefaultProfile() => new()
    {
        Id = "default",
        Name = "Default",
        CreatedAt = DateTimeOffset.UtcNow,
    };
}
