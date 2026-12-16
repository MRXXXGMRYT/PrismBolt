using System.IO;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// App-layer profile operations on top of the pure Core registry: persistence, logging,
/// and cleanup of per-profile directories when a profile is deleted.
/// </summary>
public sealed class ProfileService
{
    private readonly AppPaths _paths;
    private readonly FileLogger _log;
    private readonly ProfileRegistry _registry;

    public ProfileRegistry Registry => _registry;

    public ProfileService(AppPaths paths, FileLogger log)
    {
        _paths = paths;
        _log = log;
        _paths.EnsureCreated();
        _registry = new ProfileRegistry(_paths.ProfilesFile);
        Save();
        Directory.CreateDirectory(_paths.ProfileDirectory(ActiveProfileId));
    }

    public ProfileInfo ActiveProfile => _registry.ActiveProfile;

    public string ActiveProfileId => _registry.ActiveProfileId;

    public IReadOnlyList<ProfileInfo> Profiles => _registry.Profiles;

    public void Save()
    {
        try
        {
            _registry.Save();
        }
        catch (Exception ex)
        {
            _log.Exception("Failed to save profiles registry", ex);
        }
    }

    public ProfileInfo Create(string name, string? color = null)
    {
        var profile = _registry.Create(name, color);
        Save();
        EnsureDirectories(profile.Id);
        _log.Info($"Profile created: {profile.Id} ({profile.Name})");
        return profile;
    }

    public bool Rename(string id, string name, string? color = null)
    {
        try
        {
            if (!_registry.Rename(id, name, color))
            {
                return false;
            }

            Save();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _log.Warn($"Profile rename failed: {ex.Message}");
            throw;
        }
    }

    public bool SetActive(string id)
    {
        if (!_registry.SetActive(id))
        {
            return false;
        }

        Save();
        Directory.CreateDirectory(_paths.ProfileDirectory(_registry.ActiveProfileId));
        _log.Info($"Active profile set to {_registry.ActiveProfileId}");
        return true;
    }

    public bool Delete(string id)
    {
        if (!_registry.Delete(id))
        {
            return false;
        }

        Save();
        TryDeleteDirectory(_paths.ProfileDirectory(id));
        TryDeleteDirectory(_paths.WebViewDataFolder(id));
        TryDeleteDirectory(_paths.PrivateWebViewProfileFolder(id));
        _log.Info($"Profile deleted: {id}");
        return true;
    }

    private void EnsureDirectories(string profileId)
    {
        Directory.CreateDirectory(_paths.ProfileDirectory(profileId));
        Directory.CreateDirectory(_paths.WebViewDataFolder(profileId));
    }

    private void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 3)
                {
                    _log.Warn($"Could not fully remove profile directory '{path}': {ex.Message}");
                    return;
                }

                Thread.Sleep(120);
            }
        }
    }
}
