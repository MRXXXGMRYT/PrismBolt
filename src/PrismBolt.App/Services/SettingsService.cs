using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>Holds the active profile's settings and persists changes atomically.</summary>
public sealed class SettingsService
{
    private readonly AppPaths _paths;
    private readonly ProfileService _profiles;
    private readonly FileLogger _log;

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettings>? Changed;

    public SettingsService(AppPaths paths, ProfileService profiles, FileLogger log)
    {
        _paths = paths;
        _profiles = profiles;
        _log = log;
        Current = SettingsStore.Load(SettingsPath);
    }

    private string SettingsPath => _paths.SettingsFile(_profiles.ActiveProfileId);

    public void Reload()
    {
        Current = SettingsStore.Load(SettingsPath);
        Changed?.Invoke(this, Current);
    }

    public bool Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();

        try
        {
            SettingsStore.Save(SettingsPath, settings);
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
