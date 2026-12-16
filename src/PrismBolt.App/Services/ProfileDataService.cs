using System.IO;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Data;

namespace PrismBolt.App.Services;

/// <summary>
/// Owns the active profile's database and repositories. Switching profiles replaces every
/// repository instance so no view model can accidentally keep writing to the old profile.
/// </summary>
public sealed class ProfileDataService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly ProfileService _profiles;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private bool _disposed;

    public BrowserDatabase Database { get; private set; } = null!;
    public HistoryRepository History { get; private set; } = null!;
    public ClosedTabRepository ClosedTabs { get; private set; } = null!;
    public SpaceRepository Spaces { get; private set; } = null!;
    public TabGroupRepository Groups { get; private set; } = null!;
    public PinRepository Pins { get; private set; } = null!;
    public BookmarkRepository Bookmarks { get; private set; } = null!;
    public DownloadRepository Downloads { get; private set; } = null!;
    public SiteSettingsRepository SiteSettings { get; private set; } = null!;
    public SyncSnapshotRepository Sync { get; private set; } = null!;

    public event EventHandler? ProfileSwitched;
    public event EventHandler? DataImported;

    public ProfileDataService(
        AppPaths paths,
        ProfileService profiles,
        SettingsService settings,
        FileLogger log)
    {
        _paths = paths;
        _profiles = profiles;
        _settings = settings;
        _log = log;
        LoadActiveProfile();
    }

    public bool SwitchProfile(string profileId)
    {
        if (string.Equals(profileId, _profiles.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        SqlitePools.ClearAll();
        if (!_profiles.SetActive(profileId))
        {
            return false;
        }

        LoadActiveProfile();
        _settings.Reload();
        ProfileSwitched?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Deletes a profile (never the last remaining one) and reloads whichever profile is now active.</summary>
    public bool DeleteProfile(string profileId)
    {
        var wasActive = string.Equals(profileId, _profiles.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
        SqlitePools.ClearAll();
        var deleted = _profiles.Delete(profileId);
        if (!deleted)
        {
            return false;
        }

        if (wasActive)
        {
            LoadActiveProfile();
            _settings.Reload();
            ProfileSwitched?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    public void NotifyDataImported() => DataImported?.Invoke(this, EventArgs.Empty);

    private void LoadActiveProfile()
    {
        var profileId = _profiles.ActiveProfileId;
        Directory.CreateDirectory(_paths.ProfileDirectory(profileId));
        Database = new BrowserDatabase(_paths.BrowserDatabaseFile(profileId));
        History = new HistoryRepository(Database);
        ClosedTabs = new ClosedTabRepository(Database);
        Spaces = new SpaceRepository(Database);
        Groups = new TabGroupRepository(Database);
        Pins = new PinRepository(Database);
        Bookmarks = new BookmarkRepository(Database);
        Downloads = new DownloadRepository(Database);
        SiteSettings = new SiteSettingsRepository(Database);
        Sync = new SyncSnapshotRepository(Database);
        _log.Info($"Loaded profile data for '{profileId}'");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SqlitePools.ClearAll();
    }
}
