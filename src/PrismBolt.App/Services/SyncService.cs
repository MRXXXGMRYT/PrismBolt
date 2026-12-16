using System.IO;
using System.Windows;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Core.Sync;
using PrismBolt.Data;

namespace PrismBolt.App.Services;

public sealed record SyncOutcome(
    bool Success,
    string Message,
    int TabsAdded = 0,
    int Deleted = 0,
    int Changed = 0,
    DateTimeOffset? CompletedAtUtc = null);

/// <summary>
/// Passphrase-encrypted folder sync for the active profile. The passphrase lives only in
/// memory; the bundle on disk is always an AES-256-GCM envelope. Sync covers spaces, pins,
/// bookmarks, open tabs (snapshot), and settings excluding device-specific Sync/MCP sections.
/// </summary>
public sealed class SyncService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly ProfileDataService _data;
    private readonly ProfileService _profiles;
    private readonly FileLogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _passphrase;
    private CancellationTokenSource? _timerCts;
    private MainViewModel? _main;
    private bool _disposed;

    public event EventHandler? StatusChanged;

    public SyncService(
        AppPaths paths,
        SettingsService settings,
        ProfileDataService data,
        ProfileService profiles,
        FileLogger log)
    {
        _paths = paths;
        _settings = settings;
        _data = data;
        _profiles = profiles;
        _log = log;
        _settings.Changed += OnSettingsChanged;
        _data.ProfileSwitched += OnProfileSwitched;
    }

    public bool IsUnlocked => !string.IsNullOrEmpty(_passphrase);

    public bool IsSyncing { get; private set; }

    public bool? LastSucceeded { get; private set; }

    public string LastMessage { get; private set; } = string.Empty;

    public string FolderPath => _settings.Current.Sync.FolderPath ?? string.Empty;

    public string StatusText
    {
        get
        {
            if (IsSyncing)
            {
                return "Syncing…";
            }

            if (!string.IsNullOrWhiteSpace(LastMessage))
            {
                return LastMessage;
            }

            if (string.IsNullOrWhiteSpace(FolderPath))
            {
                return "Folder sync is off. Choose a folder shared by your devices.";
            }

            if (!IsUnlocked)
            {
                return "Locked. Enter the passphrase and unlock to sync.";
            }

            var last = _settings.Current.Sync.LastSyncUtc;
            if (!string.IsNullOrWhiteSpace(last)
                && DateTimeOffset.TryParse(last, out var parsed))
            {
                return $"Ready. Last synced {parsed.ToLocalTime():yyyy-MM-dd HH:mm}.";
            }

            return "Ready to sync.";
        }
    }

    public void Attach(MainViewModel main) => _main = main;

    public void Unlock(string passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new ArgumentException("The sync passphrase cannot be empty.", nameof(passphrase));
        }

        _passphrase = passphrase;
        LastSucceeded = null;
        LastMessage = string.Empty;
        UpdateTimer();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Lock()
    {
        _passphrase = null;
        LastSucceeded = null;
        LastMessage = string.Empty;
        UpdateTimer();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshStatus() => StatusChanged?.Invoke(this, EventArgs.Empty);

    public async Task<SyncOutcome> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return new SyncOutcome(false, "Sync is unavailable.");
        }

        if (!IsUnlocked)
        {
            return Complete(new SyncOutcome(false, "Enter the sync passphrase to unlock folder sync."), log: false);
        }

        var folder = _settings.Current.Sync.FolderPath?.Trim() ?? string.Empty;
        if (folder.Length == 0)
        {
            return Complete(new SyncOutcome(false, "Choose a sync folder first."), log: false);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return new SyncOutcome(false, "Sync is unavailable.");
            }

            var passphrase = _passphrase;
            if (string.IsNullOrEmpty(passphrase))
            {
                return Complete(new SyncOutcome(false, "Enter the sync passphrase to unlock folder sync."));
            }

            IsSyncing = true;
            StatusChanged?.Invoke(this, EventArgs.Empty);

            var syncSettings = _settings.Current.Sync;
            folder = syncSettings.FolderPath?.Trim() ?? string.Empty;
            if (folder.Length == 0)
            {
                return Complete(new SyncOutcome(false, "Choose a sync folder first."));
            }

            var profileId = _profiles.ActiveProfileId;
            var statePath = _paths.SyncStateFile(profileId);
            var repo = _data.Sync;
            var device = SyncDeviceStore.LoadOrCreate(_paths.SyncDeviceFile);
            var now = DateTimeOffset.UtcNow;

            var state = SyncStateStore.Load(statePath);
            if (!string.Equals(state.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase))
            {
                state = new SyncLocalState
                {
                    DeviceId = device.Id,
                    Deleted = SyncTombstones.Union(state.Deleted, null),
                };
            }

            var workingSettings = _settings.CreateWorkingCopy();
            workingSettings.Sync = new SyncSettings();
            workingSettings.Mcp = new McpSettings();
            var settingsJson = SettingsStore.Serialize(workingSettings);

            var captured = await repo.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var localTabs = new List<SyncTab>();
            if (syncSettings.SyncOpenTabs && _main is not null)
            {
                localTabs = (await InvokeUiAsync(() => _main.BuildSyncTabSnapshot()).ConfigureAwait(false)).ToList();
            }

            var spaceIds = captured.Spaces.Select(s => s.Id).ToList();
            var pinIds = captured.Pins.Select(p => p.SyncId).ToList();
            var bookmarkIds = captured.Bookmarks.Select(b => b.SyncId).ToList();
            var tabKeys = localTabs.Select(t => SyncTombstones.TabKey(t.SpaceId, t.Url)).ToList();

            var localTombstones = SyncTombstones.Union(state.Deleted, null);
            localTombstones.Spaces.AddRange(state.SpaceIds.Where(id => !Contains(spaceIds, id)));
            localTombstones.Pins.AddRange(state.PinIds.Where(id => !Contains(pinIds, id)));
            localTombstones.Bookmarks.AddRange(state.BookmarkIds.Where(id => !Contains(bookmarkIds, id)));
            localTombstones.Tabs.AddRange(state.TabKeys.Where(key => !Contains(tabKeys, key)));
            localTombstones = SyncTombstones.Union(localTombstones, null);

            var localBundle = new SyncBundle
            {
                DeviceId = device.Id,
                DeviceName = device.Name,
                CreatedAtUtc = now,
                Revision = state.Revision,
                Spaces = captured.Spaces,
                Pins = captured.Pins,
                Bookmarks = captured.Bookmarks,
                Tabs = localTabs,
                Deleted = localTombstones,
                SettingsJson = settingsJson,
            };

            var remoteJson = FolderSyncStore.TryRead(folder);
            SyncBundle? remoteBundle = null;
            if (!string.IsNullOrWhiteSpace(remoteJson))
            {
                try
                {
                    remoteBundle = SyncCrypto.DecryptFromJson(remoteJson, passphrase);
                }
                catch (SyncCryptoException ex)
                {
                    // The cached passphrase could not decrypt the existing bundle. Discard it so
                    // the service does not stay "unlocked" with a rejected passphrase; the next
                    // typed passphrase can then unlock and retry normally.
                    _passphrase = null;
                    UpdateTimer();
                    return Complete(new SyncOutcome(false, ex.Message));
                }
            }

            var merged = SyncMerge.Merge(localBundle, remoteBundle, now);

            SyncApplyResult applyResult;
            try
            {
                applyResult = await repo.ApplyAsync(merged, merged.Deleted, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Exception("Applying merged sync data failed", ex);
                return Complete(new SyncOutcome(false, "Sync data could not be applied: " + ex.Message));
            }

            var tabsAdded = 0;
            if (_main is not null
                && syncSettings.SyncOpenTabs
                && string.Equals(_profiles.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase))
            {
                var tabList = merged.Tabs.ToList();
                var deletedTabKeys = merged.Deleted.Tabs.ToList();
                try
                {
                    tabsAdded = await InvokeUiAsync(() => _main.ApplySyncedTabsAsync(tabList, deletedTabKeys))
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.Exception("Applying synced tabs failed", ex);
                }
            }

            var settingsApplied = false;
            var sameProfile = string.Equals(_profiles.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase);
            if (sameProfile && !string.IsNullOrWhiteSpace(merged.SettingsJson))
            {
                settingsApplied = await TryApplySyncedSettingsAsync(merged.SettingsJson, profileId).ConfigureAwait(false);
            }

            var contentChanged = remoteBundle is null || HasContentChanged(merged, remoteBundle);
            if (contentChanged)
            {
                try
                {
                    var envelopeJson = SyncCrypto.EncryptToJson(merged, passphrase, device.Id, device.Name);
                    FolderSyncStore.Write(folder, envelopeJson);
                }
                catch (SyncCryptoException ex)
                {
                    return Complete(new SyncOutcome(false, ex.Message));
                }
            }

            var newState = new SyncLocalState
            {
                DeviceId = device.Id,
                SpaceIds = spaceIds,
                PinIds = pinIds,
                BookmarkIds = bookmarkIds,
                TabKeys = tabKeys,
                Deleted = merged.Deleted,
                Revision = merged.Revision,
                LastSyncUtc = now,
            };
            SyncStateStore.Save(statePath, newState);

            if (sameProfile)
            {
                await SaveLastSyncAsync(now).ConfigureAwait(false);
                if (_main is not null && (applyResult.SpacesAdded + applyResult.SpacesUpdated + applyResult.PinsAdded + applyResult.PinsUpdated
                    + applyResult.BookmarksAdded + applyResult.BookmarksUpdated + applyResult.Deleted + tabsAdded > 0 || settingsApplied))
                {
                    try
                    {
                        await InvokeUiAsync(() => _main.RefreshAfterSyncAsync()).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _log.Exception("Refreshing UI after sync failed", ex);
                    }
                }
            }

            var changeCount = applyResult.SpacesAdded + applyResult.SpacesUpdated + applyResult.PinsAdded + applyResult.PinsUpdated
                + applyResult.BookmarksAdded + applyResult.BookmarksUpdated + tabsAdded;
            var parts = new List<string>();
            if (applyResult.SpacesAdded > 0)
            {
                parts.Add($"{applyResult.SpacesAdded} space{(applyResult.SpacesAdded == 1 ? string.Empty : "s")} added");
            }

            if (applyResult.PinsAdded + applyResult.PinsUpdated > 0)
            {
                parts.Add($"{applyResult.PinsAdded + applyResult.PinsUpdated} pin(s)");
            }

            if (applyResult.BookmarksAdded + applyResult.BookmarksUpdated > 0)
            {
                parts.Add($"{applyResult.BookmarksAdded + applyResult.BookmarksUpdated} bookmark(s)");
            }

            if (applyResult.Deleted > 0)
            {
                parts.Add($"{applyResult.Deleted} deleted");
            }

            if (tabsAdded > 0)
            {
                parts.Add($"{tabsAdded} tab{(tabsAdded == 1 ? string.Empty : "s")} opened");
            }

            var message = parts.Count == 0
                ? "Sync complete. Everything is up to date."
                : "Sync complete: " + string.Join(", ", parts) + ".";
            _log.Info($"Sync completed for profile '{profileId}': {message}");
            return Complete(new SyncOutcome(true, message, tabsAdded, applyResult.Deleted, changeCount, now));
        }
        catch (OperationCanceledException)
        {
            return Complete(new SyncOutcome(false, "Sync was cancelled."));
        }
        catch (SyncCryptoException ex)
        {
            _log.Warn($"Sync failed: {ex.Message}");
            return Complete(new SyncOutcome(false, ex.Message));
        }
        catch (Exception ex)
        {
            _log.Exception("Sync failed", ex);
            return Complete(new SyncOutcome(false, "Sync failed: " + ex.Message));
        }
        finally
        {
            IsSyncing = false;
            StatusChanged?.Invoke(this, EventArgs.Empty);
            _gate.Release();
        }
    }

    private async Task<bool> TryApplySyncedSettingsAsync(string settingsJson, string profileId)
    {
        try
        {
            var incoming = SettingsStore.Deserialize(settingsJson);
            return await InvokeUiAsync(() =>
            {
                if (!string.Equals(_profiles.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var current = _settings.Current;
                // Device-specific sections never move between machines.
                incoming.Sync = new SyncSettings
                {
                    FolderPath = current.Sync.FolderPath,
                    AutoSync = current.Sync.AutoSync,
                    IntervalMinutes = current.Sync.IntervalMinutes,
                    LastSyncUtc = current.Sync.LastSyncUtc,
                    SyncOpenTabs = current.Sync.SyncOpenTabs,
                };
                incoming.Mcp = new McpSettings
                {
                    Enabled = current.Mcp.Enabled,
                    AllowWriteTools = current.Mcp.AllowWriteTools,
                };
                incoming.Normalize();

                if (!SettingsContentDiffers(current, incoming))
                {
                    return false;
                }

                return _settings.Save(incoming);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            _log.Warn("Synced settings could not be read: " + ex.Message);
            return false;
        }
    }

    private async Task SaveLastSyncAsync(DateTimeOffset now)
    {
        var stamp = now.ToString("O");
        try
        {
            await InvokeUiAsync(() =>
            {
                var updated = _settings.CreateWorkingCopy();
                updated.Sync.LastSyncUtc = stamp;
                _settings.Save(updated);
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn("Could not persist last sync time: " + ex.Message);
        }
    }

    private static bool SettingsContentDiffers(AppSettings current, AppSettings incoming)
    {
        var left = SettingsStore.Clone(current);
        left.Sync = new SyncSettings();
        left.Mcp = new McpSettings();
        var right = SettingsStore.Clone(incoming);
        right.Sync = new SyncSettings();
        right.Mcp = new McpSettings();
        return !string.Equals(SettingsStore.Serialize(left), SettingsStore.Serialize(right), StringComparison.Ordinal);
    }

    private static bool HasContentChanged(SyncBundle merged, SyncBundle remote)
    {
        var left = Canonical(merged);
        var right = Canonical(remote);
        return !string.Equals(SyncJson.Serialize(left), SyncJson.Serialize(right), StringComparison.Ordinal);
    }

    private static SyncBundle Canonical(SyncBundle source)
    {
        var copy = source.Clone();
        copy.DeviceId = string.Empty;
        copy.DeviceName = string.Empty;
        copy.CreatedAtUtc = default;
        copy.Revision = 0;
        copy.Spaces = copy.Spaces.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Pins = copy.Pins.OrderBy(p => p.SyncId, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Bookmarks = copy.Bookmarks.OrderBy(b => b.SyncId, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Tabs = copy.Tabs.OrderBy(t => SyncTombstones.TabKey(t.SpaceId, t.Url), StringComparer.OrdinalIgnoreCase).ToList();
        copy.Deleted.Spaces = copy.Deleted.Spaces.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Deleted.Pins = copy.Deleted.Pins.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Deleted.Bookmarks = copy.Deleted.Bookmarks.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        copy.Deleted.Tabs = copy.Deleted.Tabs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        return copy;
    }

    private static bool Contains(IReadOnlyList<string> values, string candidate)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private SyncOutcome Complete(SyncOutcome outcome, bool log = true)
    {
        LastSucceeded = outcome.Success;
        LastMessage = outcome.Message;
        if (log && !outcome.Success)
        {
            _log.Warn("Sync: " + outcome.Message);
        }

        return outcome;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => UpdateTimer();

    private void OnProfileSwitched(object? sender, EventArgs e)
    {
        _passphrase = null;
        LastSucceeded = null;
        LastMessage = string.Empty;
        UpdateTimer();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateTimer()
    {
        StopTimer();
        if (_disposed)
        {
            return;
        }

        var sync = _settings.Current.Sync;
        if (!sync.AutoSync || string.IsNullOrWhiteSpace(sync.FolderPath) || !IsUnlocked)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Clamp(sync.IntervalMinutes, 1, 1440));
        _timerCts = new CancellationTokenSource();
        var token = _timerCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(interval);
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    if (token.IsCancellationRequested || _disposed)
                    {
                        break;
                    }

                    // Never pass the timer token into the sync itself: saving LastSyncUtc
                    // restarts this timer and would cancel an in-flight sync.
                    await SyncNowAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.Exception("Sync timer loop failed", ex);
            }
        });
    }

    private void StopTimer()
    {
        try
        {
            _timerCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _timerCts?.Dispose();
        _timerCts = null;
    }

    private static async Task InvokeUiAsync(Func<Task> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            await action().ConfigureAwait(true);
            return;
        }

        await (await dispatcher.InvokeAsync(action).Task.ConfigureAwait(true)).ConfigureAwait(true);
    }

    private static async Task<T> InvokeUiAsync<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return action();
        }

        return await dispatcher.InvokeAsync(action).Task.ConfigureAwait(true);
    }

    private static async Task<T> InvokeUiAsync<T>(Func<Task<T>> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return await action().ConfigureAwait(true);
        }

        return await (await dispatcher.InvokeAsync(action).Task.ConfigureAwait(true)).ConfigureAwait(true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        _data.ProfileSwitched -= OnProfileSwitched;
        StopTimer();
        _gate.Dispose();
    }
}
