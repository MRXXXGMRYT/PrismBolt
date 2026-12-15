using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>Holds the active profile's settings and persists changes atomically.</summary>
public sealed class SettingsService
{
    private readonly AppPaths _paths;
    private readonly ProfileService _profiles;
    private readonly FileLogger _log;
    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettings>? Changed;

    public SettingsService(AppPaths paths, ProfileService profiles, FileLogger log)
    {
        _paths = paths;
        _profiles = profiles;
        _log = log;
        _settingsPath = _paths.SettingsFile(_profiles.ActiveProfileId);
        Current = SettingsStore.Load(_settingsPath);
    }

    public bool Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();

        try
        {
            SettingsStore.Save(_settingsPath, settings);
        }
        catch (Exception ex)
        {
            _log.Exception("Failed to save settings", ex);
            return false;
        }

        Current = settings;
        Changed?.Invoke(this, settings);
        return true;
    }

    public AppSettings CreateWorkingCopy() => SettingsStore.Clone(Current);
}
