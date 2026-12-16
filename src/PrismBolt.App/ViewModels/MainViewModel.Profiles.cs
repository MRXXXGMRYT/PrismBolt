using System.IO;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Data;

namespace PrismBolt.App.ViewModels;

public sealed record ImportSummary(int Folders, int Bookmarks, int HistoryEntries, string Description);

public sealed partial class MainViewModel
{
    private Task _profileReloadTask = Task.CompletedTask;

    public IReadOnlyList<ProfileInfo> Profiles => _profiles.Profiles;

    public string ActiveProfileId => _profiles.ActiveProfileId;

    public string ActiveProfileName => _profiles.ActiveProfile.Name;

    public string ActiveProfileColor => _profiles.ActiveProfile.Color;

    public string ActiveProfileInitial
    {
        get
        {
            var name = _profiles.ActiveProfile.Name;
            return string.IsNullOrWhiteSpace(name) ? "D" : name.Trim()[..1].ToUpperInvariant();
        }
    }

    public bool CanDeleteProfile => _profiles.Profiles.Count > 1;

    private void OnProfileSwitched(object? sender, EventArgs e)
    {
        _lastTrackingEnabled = _settings.Current.Privacy.PreventCrossSiteTracking;
        _profileReloadTask = ReloadProfileAsync();
    }

    private void OnDataImported(object? sender, EventArgs e)
    {
        _ = HandleDataImportedAsync();
    }

    private async Task ReloadProfileAsync()
    {
        await InitializeProfileDataAsync();
        if (_disposed)
        {
            return;
        }

        RaiseProfileProperties();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task HandleDataImportedAsync()
    {
        try
        {
            await LoadBookmarksAsync();
            await RefreshHistoryAsync();
            await LoadDownloadsAsync();
            if (_current is not null)
            {
                await LoadPinsAsync(_current.SpaceId);
            }

            if (ActiveTab is not null)
            {
                await SyncTabStateAsync(ActiveTab);
            }

            ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Exception("Refreshing data after import failed", ex);
        }
    }

    private void RaiseProfileProperties()
    {
        OnPropertyChanged(nameof(Profiles));
        OnPropertyChanged(nameof(ActiveProfileId));
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(ActiveProfileColor));
        OnPropertyChanged(nameof(ActiveProfileInitial));
        OnPropertyChanged(nameof(CanDeleteProfile));
    }

    private void CloseAllTabsForProfileChange()
    {
        CancelPanelDebounces();
        CloseFindCore(clearSelection: false);

        foreach (var tab in AllTabs.ToList())
        {
            tab.Session?.Dispose();
            tab.Session = null;
        }

        _current = null;
        _spaceRuntimes.Clear();
        _stateVersions.Clear();
        _profileId = _profiles.ActiveProfileId;

        SplitTab = null;
        ActiveTab = null;
        AllTabs.Clear();
        Spaces.Clear();
        ActiveSpace = null;
        PinRows.Clear();
        _selectedPinId = null;
        ResetPanelStateForProfile();
        UpdatePaneVisibility();
        UpdateActiveDerived();
        OnPropertyChanged(nameof(Tabs));
        OnPropertyChanged(nameof(TabStripItems));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(IsSplitActive));
        OnPropertyChanged(nameof(ShowRecentSection));
        OnPropertyChanged(nameof(ShowFrequentSection));
        _power.SetKeepAwake(false);
    }

    private Task StartProfileReloadAfterEvent()
    {
        return _profileReloadTask;
    }

    public async Task<bool> SwitchProfileAsync(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)
            || string.Equals(profileId, _profiles.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await EnsureReadyAsync();
        CloseAllTabsForProfileChange();
        if (!_data.SwitchProfile(profileId))
        {
            _log.Warn($"Profile switch to '{profileId}' failed");
            return false;
        }

        await StartProfileReloadAfterEvent();
        return true;
    }

    public async Task<ProfileInfo?> CreateProfileAsync(string name, string? color = null)
    {
        await EnsureReadyAsync();
        var profile = _profiles.Create(name, color);
        CloseAllTabsForProfileChange();
        if (_data.SwitchProfile(profile.Id))
        {
            await StartProfileReloadAfterEvent();
        }
        else
        {
            RaiseProfileProperties();
            ProfileChanged?.Invoke(this, EventArgs.Empty);
        }

        return profile;
    }

    public async Task<bool> RenameCurrentProfileAsync(string name, string? color = null)
    {
        var activeId = _profiles.ActiveProfileId;
        if (!_profiles.Rename(activeId, name, color))
        {
            return false;
        }

        RaiseProfileProperties();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
        await Task.CompletedTask;
        return true;
    }

    public async Task<bool> DeleteCurrentProfileAsync()
    {
        if (_profiles.Profiles.Count <= 1)
        {
            return false;
        }

        await EnsureReadyAsync();
        var profileId = _profiles.ActiveProfileId;
        CloseAllTabsForProfileChange();
        _environments.ForgetProfile(profileId);
        if (!_data.DeleteProfile(profileId))
        {
            return false;
        }

        await StartProfileReloadAfterEvent();
        return true;
    }

    public async Task<ImportCounts> ImportBookmarksFromFileAsync(string path)
    {
        var nodes = await BookmarksImporter.ParseFileAsync(path);
        var counts = await _data.Bookmarks.ImportAsync(nodes, null);
        _log.Info($"Bookmarks imported from '{path}': {counts.Folders} folders, {counts.Bookmarks} bookmarks");
        _data.NotifyDataImported();
        return counts;
    }

    public async Task<HistoryImportResult> ImportHistoryFromFileAsync(string path)
    {
        var result = await HistoryImporter.ImportAsync(path, _data.History);
        _log.Info($"History imported from '{path}': {result.Imported} entries ({result.SourceFormat})");
        _data.NotifyDataImported();
        return result;
    }

    /// <summary>Auto-detects whether the selected file is a bookmark export or a history database.</summary>
    public async Task<ImportSummary> ImportFromFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("The selected file does not exist.", path);
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".db" or ".sqlite" or ".sqlite3")
        {
            var history = await HistoryImporter.ImportAsync(path, _data.History, cancellationToken);
            _data.NotifyDataImported();
            var source = string.IsNullOrWhiteSpace(history.SourceFormat) ? "browser history" : history.SourceFormat;
            return new ImportSummary(
                0,
                0,
                history.Imported,
                $"Imported {history.Imported} history entries from {source}.");
        }

        if (extension is ".html" or ".htm" or ".json")
        {
            var nodes = await BookmarksImporter.ParseFileAsync(path, cancellationToken);
            var counts = await _data.Bookmarks.ImportAsync(nodes, null, cancellationToken);
            _data.NotifyDataImported();
            return new ImportSummary(
                counts.Folders,
                counts.Bookmarks,
                0,
                $"Imported {counts.Bookmarks} bookmarks in {counts.Folders} folders.");
        }

        // Unknown extension: try bookmarks first, then fall back to history database import.
        try
        {
            var nodes = await BookmarksImporter.ParseFileAsync(path, cancellationToken);
            if (nodes.Count > 0)
            {
                var counts = await _data.Bookmarks.ImportAsync(nodes, null, cancellationToken);
                _data.NotifyDataImported();
                return new ImportSummary(
                    counts.Folders,
                    counts.Bookmarks,
                    0,
                    $"Imported {counts.Bookmarks} bookmarks in {counts.Folders} folders.");
            }
        }
        catch
        {
            // Not a bookmark export; try as history database.
        }

        var fallback = await HistoryImporter.ImportAsync(path, _data.History, cancellationToken);
        _data.NotifyDataImported();
        var fallbackSource = string.IsNullOrWhiteSpace(fallback.SourceFormat) ? "browser history" : fallback.SourceFormat;
        return new ImportSummary(
            0,
            0,
            fallback.Imported,
            $"Imported {fallback.Imported} history entries from {fallbackSource}.");
    }
}
