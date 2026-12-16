using System.Windows;
using PrismBolt.Core.Mcp;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Core.Sync;
using PrismBolt.Data;

namespace PrismBolt.App.ViewModels;

public sealed record McpTabInfo(
    string Id,
    string Title,
    string Url,
    string SpaceId,
    string SpaceName,
    bool IsActive,
    bool IsLoading,
    bool IsSleeping);

/// <summary>
/// Bridges the sync engine and MCP bridge to live browser state. Sync application and MCP
/// mutations run on the UI dispatcher; the callers in Services marshal before calling.
/// </summary>
public sealed partial class MainViewModel
{
    public const int MaxSyncedTabs = 25;

    public static bool IsSyncableTabUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>Snapshot of non-private, non-home HTTP(S) tabs for the sync bundle.</summary>
    public IReadOnlyList<SyncTab> BuildSyncTabSnapshot()
    {
        var result = new List<SyncTab>();
        foreach (var space in Spaces)
        {
            if (!_spaceRuntimes.TryGetValue(space.Id, out var runtime))
            {
                continue;
            }

            var position = 0;
            foreach (var tab in runtime.Tabs)
            {
                if (tab.IsPrivate || tab.IsHomeVisible || !IsSyncableTabUrl(tab.Url))
                {
                    continue;
                }

                result.Add(new SyncTab
                {
                    SpaceId = space.Id,
                    Url = tab.Url.Trim(),
                    Title = string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title,
                    Position = position++,
                });

                if (result.Count >= MaxSyncedTabs)
                {
                    return result;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Adds remote tabs that are not already open, mapped to their spaces (unknown spaces
    /// fall back to Default). Must be called on the UI thread.
    /// </summary>
    public Task<int> ApplySyncedTabsAsync(IReadOnlyList<SyncTab> remoteTabs, IReadOnlyList<string>? deletedTabKeys = null)
    {
        if (deletedTabKeys is { Count: > 0 })
        {
            var deletedSet = new HashSet<string>(deletedTabKeys, StringComparer.OrdinalIgnoreCase);
            foreach (var runtime in _spaceRuntimes.Values)
            {
                foreach (var tab in runtime.Tabs.ToList())
                {
                    if (tab.IsPrivate || tab.IsHomeVisible || !IsSyncableTabUrl(tab.Url))
                    {
                        continue;
                    }

                    if (deletedSet.Contains(SyncTombstones.TabKey(tab.SpaceId, tab.Url)))
                    {
                        CloseTab(tab);
                    }
                }
            }
        }

        if (remoteTabs is null || remoteTabs.Count == 0)
        {
            return Task.FromResult(0);
        }

        var existingUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var runtime in _spaceRuntimes.Values)
        {
            foreach (var tab in runtime.Tabs)
            {
                if (!tab.IsPrivate && !string.IsNullOrWhiteSpace(tab.Url))
                {
                    existingUrls.Add(tab.Url.Trim());
                }
            }
        }

        var engine = ResolveEngine();
        var added = 0;
        foreach (var remote in remoteTabs.OrderBy(t => t.SpaceId, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Position))
        {
            if (added >= MaxSyncedTabs)
            {
                break;
            }

            if (!IsSyncableTabUrl(remote.Url))
            {
                continue;
            }

            var url = remote.Url.Trim();
            if (!existingUrls.Add(url))
            {
                continue;
            }

            var spaceId = !string.IsNullOrWhiteSpace(remote.SpaceId) && _spaceRuntimes.ContainsKey(remote.SpaceId)
                ? remote.SpaceId
                : SpaceRepository.DefaultSpaceId;
            if (!_spaceRuntimes.ContainsKey(spaceId))
            {
                continue;
            }

            var target = AddressParser.Parse(url, engine);
            if (target is null)
            {
                continue;
            }

            CreateTab(target, null, activate: false, isPrivate: false, spaceId: spaceId);
            added++;
        }

        if (added > 0)
        {
            UpdatePaneVisibility();
            OnPropertyChanged(nameof(CanSplit));
        }

        return Task.FromResult(added);
    }

    /// <summary>Reloads spaces, pins, bookmarks, history, and downloads after a sync apply.</summary>
    public async Task RefreshAfterSyncAsync()
    {
        try
        {
            var spaceList = await _data.Spaces.ListAsync().ConfigureAwait(true);
            var byId = spaceList.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

            // Drop runtimes whose space was deleted by sync.
            foreach (var id in _spaceRuntimes.Keys.Where(k => !byId.ContainsKey(k)).ToList())
            {
                if (!_spaceRuntimes.Remove(id, out var runtime))
                {
                    continue;
                }

                foreach (var tab in runtime.Tabs.ToList())
                {
                    tab.Session?.Dispose();
                    tab.Session = null;
                    AllTabs.Remove(tab);
                }

                runtime.Tabs.Clear();
                runtime.StripItems.Clear();
                if (ReferenceEquals(runtime, _current))
                {
                    _current = null;
                }
            }

            // Reconcile the Spaces collection in place so bound lists keep their selection.
            var existing = new Dictionary<string, SpaceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var space in Spaces)
            {
                existing[space.Id] = space;
            }

            var ordered = new List<SpaceInfo>(spaceList.Count);
            foreach (var incoming in spaceList)
            {
                if (existing.TryGetValue(incoming.Id, out var current))
                {
                    current.Name = incoming.Name;
                    current.Color = incoming.Color;
                    current.Position = incoming.Position;
                    ordered.Add(current);
                }
                else
                {
                    ordered.Add(incoming);
                }

                if (!_spaceRuntimes.ContainsKey(incoming.Id))
                {
                    _spaceRuntimes[incoming.Id] = new SpaceRuntime { SpaceId = incoming.Id };
                }
            }

            foreach (var stale in Spaces.Where(s => !byId.ContainsKey(s.Id)).ToList())
            {
                Spaces.Remove(stale);
            }

            for (var i = 0; i < ordered.Count; i++)
            {
                var space = ordered[i];
                var index = Spaces.IndexOf(space);
                if (index < 0)
                {
                    Spaces.Add(space);
                }
                else if (index != i)
                {
                    Spaces.Move(index, i);
                }
            }

            var wantedId = ActiveSpace?.Id ?? _settings.Current.Layout.ActiveSpaceId;
            var active = ordered.FirstOrDefault(s => string.Equals(s.Id, wantedId, StringComparison.OrdinalIgnoreCase))
                ?? ordered.FirstOrDefault(s => string.Equals(s.Id, defaultSpaceId, StringComparison.OrdinalIgnoreCase))
                ?? ordered.FirstOrDefault();
            if (active is null)
            {
                return;
            }

            var targetRuntime = _spaceRuntimes[active.Id];
            var changedSpace = !ReferenceEquals(_current, targetRuntime);
            _current = targetRuntime;
            ActiveSpace = active;
            if (changedSpace)
            {
                OnPropertyChanged(nameof(Tabs));
                OnPropertyChanged(nameof(TabStripItems));
                SplitTab = targetRuntime.SplitTab;
                ActiveTab = targetRuntime.ActiveTab;
            }

            BuildStrip(targetRuntime);
            RenumberTabs(targetRuntime);
            UpdatePaneVisibility();
            UpdateActiveDerived();
            OnPropertyChanged(nameof(ActiveSpaceName));
            OnPropertyChanged(nameof(ActiveSpaceColor));
            OnPropertyChanged(nameof(CanSplit));
            OnPropertyChanged(nameof(IsSplitActive));
            RefreshPlayingItems();

            foreach (var runtime in _spaceRuntimes.Values.ToList())
            {
                if (runtime.PinsLoaded || ReferenceEquals(runtime, _current))
                {
                    await LoadPinsAsync(runtime.SpaceId).ConfigureAwait(true);
                }
            }

            await LoadBookmarksAsync().ConfigureAwait(true);
            await RefreshHistoryAsync().ConfigureAwait(true);
            await LoadDownloadsAsync().ConfigureAwait(true);
            ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Exception("Refreshing UI after sync failed", ex);
        }
    }

    private static readonly string defaultSpaceId = SpaceRepository.DefaultSpaceId;

    // ----- MCP helpers (callers marshal onto the UI dispatcher) -----

    /// <summary>
    /// Returns the tab's URL, falling back to a pending navigation target. A tab created by
    /// browser_open_tab has a known target before WebView2 finishes initializing and fills Url.
    /// </summary>
    private static string GetMcpTabUrl(TabViewModel tab)
    {
        if (!string.IsNullOrWhiteSpace(tab.Url))
        {
            return tab.Url;
        }

        if (tab.InitialTarget is { Url: { } pending } && !string.IsNullOrWhiteSpace(pending))
        {
            return pending;
        }

        return string.Empty;
    }

    private static bool IsMcpTabExposed(TabViewModel tab) =>
        !tab.IsPrivate
        && !string.IsNullOrWhiteSpace(GetMcpTabUrl(tab))
        && (!tab.IsHomeVisible || tab.InitialTarget is not null);

    public IReadOnlyList<McpTabInfo> GetMcpTabs()
    {
        var result = new List<McpTabInfo>();
        var currentActive = _current?.ActiveTab;
        foreach (var space in Spaces)
        {
            if (!_spaceRuntimes.TryGetValue(space.Id, out var runtime))
            {
                continue;
            }

            foreach (var tab in runtime.Tabs)
            {
                if (!IsMcpTabExposed(tab))
                {
                    continue;
                }

                result.Add(ToMcpTab(tab, space, ReferenceEquals(runtime, _current) && ReferenceEquals(tab, currentActive)));
            }
        }

        return result;
    }

    public McpTabInfo? GetMcpActiveTab()
    {
        var tab = ActiveTab;
        if (tab is null || !IsMcpTabExposed(tab))
        {
            return null;
        }

        var space = Spaces.FirstOrDefault(s => string.Equals(s.Id, tab.SpaceId, StringComparison.OrdinalIgnoreCase));
        return ToMcpTab(tab, space, isActive: true);
    }

    public TabViewModel? FindMcpTab(string? tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
        {
            var active = ActiveTab;
            return active is not null && IsMcpTabExposed(active) ? active : null;
        }

        if (!Guid.TryParse(tabId.Trim(), out var id))
        {
            return null;
        }

        var match = AllTabs.FirstOrDefault(t => t.Id == id);
        if (match is null || !IsMcpTabExposed(match))
        {
            return null;
        }

        return match;
    }

    public static bool IsWebUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public McpTabInfo McpOpenTab(string url, string? spaceId)
    {
        if (!IsWebUrl(url))
        {
            throw new ArgumentException("url must be an absolute http:// or https:// URL.");
        }

        string? targetSpace = null;
        if (!string.IsNullOrWhiteSpace(spaceId))
        {
            if (!_spaceRuntimes.ContainsKey(spaceId))
            {
                throw new ArgumentException($"Unknown space '{spaceId}'.");
            }

            targetSpace = spaceId;
        }

        var target = AddressParser.Parse(url.Trim(), ResolveEngine())
            ?? throw new ArgumentException("The URL could not be parsed.");
        var tab = CreateTab(target, null, activate: true, isPrivate: false, spaceId: targetSpace);
        var space = Spaces.FirstOrDefault(s => string.Equals(s.Id, tab.SpaceId, StringComparison.OrdinalIgnoreCase));
        return ToMcpTab(tab, space, isActive: true);
    }

    public McpTabInfo McpNavigateTab(string url, string? tabId)
    {
        if (!IsWebUrl(url))
        {
            throw new ArgumentException("url must be an absolute http:// or https:// URL.");
        }

        var tab = FindMcpTab(tabId)
            ?? throw new InvalidOperationException("No matching non-private tab.");
        var target = AddressParser.Parse(url.Trim(), ResolveEngine())
            ?? throw new ArgumentException("The URL could not be parsed.");
        tab.RequestNavigation(target);
        var space = Spaces.FirstOrDefault(s => string.Equals(s.Id, tab.SpaceId, StringComparison.OrdinalIgnoreCase));
        return ToMcpTab(tab, space, ReferenceEquals(ActiveTab, tab));
    }

    public async Task<McpTabInfo> McpActivateTabAsync(string tabId)
    {
        var tab = FindMcpTab(tabId)
            ?? throw new InvalidOperationException("No matching non-private tab.");
        if (!string.Equals(tab.SpaceId, ActiveSpaceId, StringComparison.OrdinalIgnoreCase))
        {
            await SwitchSpaceAsync(tab.SpaceId).ConfigureAwait(true);
        }

        ActivateTab(tab);
        var space = Spaces.FirstOrDefault(s => string.Equals(s.Id, tab.SpaceId, StringComparison.OrdinalIgnoreCase));
        return ToMcpTab(tab, space, isActive: true);
    }

    public void McpCloseTab(string tabId)
    {
        var tab = FindMcpTab(tabId)
            ?? throw new InvalidOperationException("No matching non-private tab.");
        CloseTab(tab);
    }

    public async Task<string?> GetMcpPageTextAsync(string? tabId, int maxChars)
    {
        var tab = FindMcpTab(tabId)
            ?? throw new InvalidOperationException("No matching non-private tab.");
        if (tab.Session is null)
        {
            throw new InvalidOperationException("The tab has no loaded page yet.");
        }

        return await tab.Session.GetPageTextAsync(maxChars).ConfigureAwait(true);
    }

    private static McpTabInfo ToMcpTab(TabViewModel tab, SpaceInfo? space, bool isActive) => new(
        tab.Id.ToString(),
        string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title,
        GetMcpTabUrl(tab),
        tab.SpaceId,
        string.IsNullOrWhiteSpace(space?.Name) ? (tab.SpaceId.Length == 0 ? "Default" : tab.SpaceId) : space!.Name,
        isActive,
        tab.IsLoading,
        tab.IsSleeping);
}
