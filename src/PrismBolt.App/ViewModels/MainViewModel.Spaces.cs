using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismBolt.Core.Models;
using PrismBolt.Data;

namespace PrismBolt.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, SpaceRuntime> _spaceRuntimes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, Guid> _collapsedActiveTabIds = new();
    private SpaceRuntime? _current;
    private long? _selectedPinId;

    public ObservableCollection<SpaceInfo> Spaces { get; } = new();
    public ObservableCollection<PinTreeRowViewModel> PinRows { get; } = new();

    [ObservableProperty]
    private SpaceInfo? _activeSpace;

    public string ActiveSpaceId => ActiveSpace?.Id ?? SpaceRepository.DefaultSpaceId;
    public string ActiveSpaceName => string.IsNullOrWhiteSpace(ActiveSpace?.Name) ? "Default" : ActiveSpace!.Name;
    public string ActiveSpaceColor => ActiveSpace?.Color ?? "#FFFFFFFF";

    partial void OnActiveSpaceChanged(SpaceInfo? value)
    {
        OnPropertyChanged(nameof(ActiveSpaceId));
        OnPropertyChanged(nameof(ActiveSpaceName));
        OnPropertyChanged(nameof(ActiveSpaceColor));
    }

    private async Task InitializeProfileDataAsync()
    {
        try
        {
            var spaceList = await _data.Spaces.ListAsync();
            _spaceRuntimes.Clear();
            _collapsedActiveTabIds.Clear();
            Spaces.Clear();
            foreach (var space in spaceList)
            {
                var runtime = new SpaceRuntime { SpaceId = space.Id };
                var groups = await _data.Groups.ListBySpaceAsync(space.Id);
                foreach (var group in groups)
                {
                    runtime.Groups.Add(new TabGroupViewModel(this, group));
                }

                _spaceRuntimes[space.Id] = runtime;
                Spaces.Add(space);
                BuildStrip(runtime);
            }

            var wantedId = _settings.Current.Layout.ActiveSpaceId;
            var active = spaceList.FirstOrDefault(s => string.Equals(s.Id, wantedId, StringComparison.OrdinalIgnoreCase))
                ?? spaceList.FirstOrDefault(s => string.Equals(s.Id, SpaceRepository.DefaultSpaceId, StringComparison.OrdinalIgnoreCase))
                ?? spaceList.FirstOrDefault();
            _current = active is not null && _spaceRuntimes.TryGetValue(active.Id, out var currentRuntime)
                ? currentRuntime
                : null;
            ActiveSpace = active;
            if (active is not null && !string.Equals(active.Id, wantedId, StringComparison.OrdinalIgnoreCase))
            {
                UpdateSettings(s => s.Layout.ActiveSpaceId = active.Id);
            }

            ResetPanelStateForProfile();
            SplitTab = _current?.SplitTab;
            ActiveTab = _current?.ActiveTab;
            OnPropertyChanged(nameof(Tabs));
            OnPropertyChanged(nameof(TabStripItems));
            if (_current is not null)
            {
                BuildStrip(_current);
                RenumberTabs(_current);
            }

            UpdatePaneVisibility();
            UpdateActiveDerived();
            PinRows.Clear();
            await LoadPinsAsyncForCurrentAsync();
            await LoadBookmarksAsync();
            await RefreshHistoryAsync();
            await LoadDownloadsAsync();
            RefreshPlayingItems();
            ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Exception("Profile data initialization failed", ex);
        }
    }

    private SpaceRuntime? ResolveRuntime(string? spaceId)
    {
        if (string.IsNullOrWhiteSpace(spaceId))
        {
            return _current;
        }

        return _spaceRuntimes.TryGetValue(spaceId, out var runtime) ? runtime : null;
    }

    private SpaceRuntime? FindRuntime(TabViewModel tab) =>
        _spaceRuntimes.TryGetValue(tab.SpaceId, out var runtime) && runtime.Tabs.Contains(tab)
            ? runtime
            : _spaceRuntimes.Values.FirstOrDefault(r => r.Tabs.Contains(tab));

    private void BuildStrip(SpaceRuntime runtime)
    {
        runtime.StripItems.Clear();
        var groupsById = runtime.Groups.ToDictionary(g => g.Id);
        var emitted = new HashSet<long>();
        foreach (var tab in runtime.Tabs)
        {
            if (tab.GroupId is long groupId && groupsById.TryGetValue(groupId, out var group))
            {
                if (!emitted.Add(groupId))
                {
                    continue;
                }

                group.MemberCount = runtime.Tabs.Count(t => t.GroupId == groupId);
                runtime.StripItems.Add(group);
                if (!group.Collapsed)
                {
                    foreach (var member in runtime.Tabs.Where(t => t.GroupId == groupId))
                    {
                        runtime.StripItems.Add(member);
                    }
                }
            }
            else
            {
                if (tab.GroupId is not null)
                {
                    tab.GroupId = null;
                }

                runtime.StripItems.Add(tab);
            }
        }

        foreach (var group in runtime.Groups)
        {
            if (emitted.Add(group.Id))
            {
                group.MemberCount = 0;
                runtime.StripItems.Add(group);
            }
        }
    }

    private void RenumberTabs(SpaceRuntime runtime)
    {
        foreach (var tab in runtime.Tabs)
        {
            tab.Number = 0;
        }

        var number = 1;
        foreach (var item in runtime.StripItems)
        {
            if (item is TabViewModel tab && runtime.Tabs.Contains(tab))
            {
                tab.Number = number++;
            }
        }
    }

    private List<TabViewModel> GetVisibleTabs() =>
        TabStripItems.OfType<TabViewModel>().ToList();

    /// <summary>Groups in the current space, for tab context menus.</summary>
    public IReadOnlyList<TabGroupViewModel> CurrentGroups =>
        _current is null ? Array.Empty<TabGroupViewModel>() : _current.Groups.ToList();

    /// <summary>Moves a tab (and its network session) to another space.</summary>
    public void MoveTabToSpace(TabViewModel? tab, string? spaceId)
    {
        if (tab is null || string.IsNullOrWhiteSpace(spaceId))
        {
            return;
        }

        var source = FindRuntime(tab);
        if (source is null || !_spaceRuntimes.TryGetValue(spaceId, out var target) || ReferenceEquals(source, target))
        {
            return;
        }

        var wasActive = ReferenceEquals(source.ActiveTab, tab);
        var wasSplit = ReferenceEquals(source.SplitTab, tab);
        var sourceIsCurrent = ReferenceEquals(source, _current);

        source.Tabs.Remove(tab);
        if (wasSplit)
        {
            source.SplitTab = null;
            if (sourceIsCurrent)
            {
                SplitTab = null;
            }
        }

        if (wasActive)
        {
            var replacement = source.Tabs.FirstOrDefault();
            source.ActiveTab = replacement;
            if (sourceIsCurrent)
            {
                ActiveTab = replacement;
            }
        }

        // Group ids are space-scoped, so a moved tab always leaves its group behind.
        tab.GroupId = null;
        tab.SpaceId = target.SpaceId;
        target.Tabs.Add(tab);
        if (target.ActiveTab is null)
        {
            target.ActiveTab = tab;
        }

        BuildStrip(source);
        RenumberTabs(source);
        BuildStrip(target);
        RenumberTabs(target);

        if (sourceIsCurrent)
        {
            UpdatePaneVisibility();
            UpdateActiveDerived();
            OnPropertyChanged(nameof(CanSplit));
        }

        if (ReferenceEquals(target, _current))
        {
            ActivateTab(tab);
        }

        CleanupPrivateDownloadsIfNeeded();
    }

    private void UpdatePaneVisibility()
    {
        foreach (var runtime in _spaceRuntimes.Values)
        {
            var isCurrentSpace = ReferenceEquals(runtime, _current);
            foreach (var tab in runtime.Tabs)
            {
                var active = isCurrentSpace && ReferenceEquals(runtime.ActiveTab, tab);
                var split = isCurrentSpace && runtime.SplitTab is not null && ReferenceEquals(runtime.SplitTab, tab);
                tab.IsActive = active;
                tab.IsSplit = split;
                tab.IsVisibleInPane = active || split;
            }
        }
    }

    // ----- Spaces -----

    [RelayCommand]
    private void SwitchSpace(SpaceInfo? space) => _ = SwitchSpaceAsync(space?.Id);

    public async Task SwitchSpaceAsync(string? spaceId)
    {
        if (string.IsNullOrWhiteSpace(spaceId) || !_spaceRuntimes.TryGetValue(spaceId, out var runtime))
        {
            return;
        }

        if (ReferenceEquals(runtime, _current))
        {
            return;
        }

        if (_current is not null)
        {
            _current.ActiveTab = ActiveTab;
        }

        if (!string.Equals(_settings.Current.Layout.ActiveSpaceId, runtime.SpaceId, StringComparison.OrdinalIgnoreCase))
        {
            UpdateSettings(s => s.Layout.ActiveSpaceId = runtime.SpaceId);
        }

        _current = runtime;
        ActiveSpace = Spaces.FirstOrDefault(s => string.Equals(s.Id, runtime.SpaceId, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(Tabs));
        OnPropertyChanged(nameof(TabStripItems));
        SplitTab = runtime.SplitTab;
        ActiveTab = runtime.ActiveTab;
        BuildStrip(runtime);
        RenumberTabs(runtime);
        UpdatePaneVisibility();
        UpdateActiveDerived();
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(ShowRecentSection));
        OnPropertyChanged(nameof(ShowFrequentSection));
        RefreshPlayingItems();
        RebuildPinRows(runtime);

        if (!runtime.PinsLoaded)
        {
            await LoadPinsAsync(runtime.SpaceId);
        }
    }

    public async Task<SpaceInfo?> CreateSpaceAsync(string name, string color = "#FFFFFFFF")
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Space name cannot be empty.");
        }

        var created = await _data.Spaces.CreateAsync(trimmed, color);
        Spaces.Add(created);
        var runtime = new SpaceRuntime { SpaceId = created.Id };
        _spaceRuntimes[created.Id] = runtime;
        await SwitchSpaceAsync(created.Id);
        return created;
    }

    public async Task RenameSpaceAsync(SpaceInfo? space, string name, string? color = null)
    {
        if (space is null)
        {
            return;
        }

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Space name cannot be empty.");
        }

        space.Name = trimmed;
        if (!string.IsNullOrWhiteSpace(color))
        {
            space.Color = color;
        }

        await _data.Spaces.UpdateAsync(space);
        if (ReferenceEquals(space, ActiveSpace))
        {
            OnPropertyChanged(nameof(ActiveSpaceName));
            OnPropertyChanged(nameof(ActiveSpaceColor));
        }
    }

    public async Task MoveSpaceAsync(SpaceInfo? space, int delta)
    {
        if (space is null)
        {
            return;
        }

        var index = Spaces.IndexOf(space);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= Spaces.Count)
        {
            return;
        }

        Spaces.Move(index, target);
        for (var i = 0; i < Spaces.Count; i++)
        {
            Spaces[i].Position = i;
        }

        await _data.Spaces.ReorderAsync(Spaces.Select(s => s.Id).ToList());
    }

    public async Task<bool> DeleteSpaceAsync(SpaceInfo? space)
    {
        if (space is null || string.Equals(space.Id, SpaceRepository.DefaultSpaceId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fallback = Spaces.FirstOrDefault(s => string.Equals(s.Id, SpaceRepository.DefaultSpaceId, StringComparison.OrdinalIgnoreCase))
            ?? Spaces.FirstOrDefault(s => !string.Equals(s.Id, space.Id, StringComparison.OrdinalIgnoreCase));
        if (fallback is null)
        {
            return false;
        }

        if (ReferenceEquals(space, ActiveSpace))
        {
            await SwitchSpaceAsync(fallback.Id);
        }

        if (_spaceRuntimes.Remove(space.Id, out var runtime))
        {
            if (runtime.SplitTab is not null)
            {
                runtime.SplitTab = null;
            }

            foreach (var tab in runtime.Tabs.ToList())
            {
                tab.Session?.Dispose();
                tab.Session = null;
                AllTabs.Remove(tab);
            }

            runtime.Tabs.Clear();
            runtime.StripItems.Clear();
        }

        await _data.Spaces.DeleteAsync(space.Id);
        Spaces.Remove(space);
        CleanupPrivateDownloadsIfNeeded();
        return true;
    }

    // ----- Tab groups -----

    public async Task<TabGroupViewModel?> CreateGroupAsync(TabViewModel? addTab, string name, string color = "#FFFFFFFF")
    {
        if (_current is null)
        {
            return null;
        }

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            trimmed = "Group";
        }

        var info = await _data.Groups.CreateAsync(_current.SpaceId, trimmed, color);
        var group = new TabGroupViewModel(this, info);
        _current.Groups.Add(group);
        if (addTab is not null && _current.Tabs.Contains(addTab))
        {
            await AddTabToGroupAsync(addTab, group);
        }
        else
        {
            BuildStrip(_current);
            RenumberTabs(_current);
        }

        return group;
    }

    public async Task AddTabToGroupAsync(TabViewModel? tab, TabGroupViewModel? group)
    {
        if (tab is null || group is null || _current is null || !_current.Tabs.Contains(tab))
        {
            return;
        }

        tab.GroupId = group.Id;
        if (group.Collapsed)
        {
            group.Collapsed = false;
            group.Info.Collapsed = false;
            await _data.Groups.UpdateAsync(group.Info);
        }

        var members = _current.Tabs.Where(t => t.GroupId == group.Id).ToList();
        var lastIndex = members.Max(t => _current.Tabs.IndexOf(t));
        var currentIndex = _current.Tabs.IndexOf(tab);
        if (currentIndex != lastIndex && currentIndex >= 0)
        {
            _current.Tabs.Move(currentIndex, lastIndex);
        }

        BuildStrip(_current);
        RenumberTabs(_current);
        UpdatePaneVisibility();
        ActivateTab(tab);
    }

    public void RemoveTabFromGroup(TabViewModel? tab)
    {
        if (tab is null || _current is null)
        {
            return;
        }

        tab.GroupId = null;
        BuildStrip(_current);
        RenumberTabs(_current);
        UpdatePaneVisibility();
        OnPropertyChanged(nameof(CanSplit));
    }

    [RelayCommand]
    private void ToggleGroup(TabGroupViewModel? group) => _ = ToggleGroupAsync(group);

    public async Task ToggleGroupAsync(TabGroupViewModel? group)
    {
        if (group is null || _current is null || group.SpaceId != _current.SpaceId)
        {
            return;
        }

        group.Collapsed = !group.Collapsed;
        group.Info.Collapsed = group.Collapsed;
        await _data.Groups.UpdateAsync(group.Info);

        if (group.Collapsed)
        {
            if (ActiveTab?.GroupId == group.Id)
            {
                _collapsedActiveTabIds[group.Id] = ActiveTab.Id;
                var collapsedGroupIds = _current.Groups.Where(g => g.Collapsed).Select(g => g.Id).ToHashSet();
                var replacement = _current.Tabs.FirstOrDefault(t =>
                    t.GroupId is not long tabGroupId || !collapsedGroupIds.Contains(tabGroupId));
                _current.ActiveTab = replacement;
                ActiveTab = replacement;
            }

            if (SplitTab?.GroupId == group.Id)
            {
                ExitSplitInternal();
            }
        }
        else if (_collapsedActiveTabIds.Remove(group.Id, out var previousId) && ActiveTab is null)
        {
            var previous = _current.Tabs.FirstOrDefault(t => t.Id == previousId);
            if (previous is not null)
            {
                ActivateTab(previous);
            }
        }

        BuildStrip(_current);
        RenumberTabs(_current);
        UpdatePaneVisibility();
        UpdateActiveDerived();
        OnPropertyChanged(nameof(CanSplit));
    }

    public async Task RenameGroupAsync(TabGroupViewModel? group, string name)
    {
        if (group is null)
        {
            return;
        }

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        group.Name = trimmed;
        group.Info.Name = trimmed;
        await _data.Groups.UpdateAsync(group.Info);
    }

    public async Task DeleteGroupAsync(TabGroupViewModel? group)
    {
        if (group is null || _current is null)
        {
            return;
        }

        foreach (var tab in _current.Tabs.Where(t => t.GroupId == group.Id))
        {
            tab.GroupId = null;
        }

        await _data.Groups.DeleteAsync(group.Id);
        _current.Groups.Remove(group);
        _collapsedActiveTabIds.Remove(group.Id);
        BuildStrip(_current);
        RenumberTabs(_current);
        UpdatePaneVisibility();
        OnPropertyChanged(nameof(CanSplit));
    }

    // ----- Split view -----

    public IReadOnlyList<TabViewModel> GetSplitCandidates()
    {
        if (_current is null)
        {
            return [];
        }

        return _current.Tabs
            .Where(t => !t.IsHomeVisible && !ReferenceEquals(t, ActiveTab))
            .ToList();
    }

    public bool SetSplitTab(TabViewModel? tab)
    {
        if (tab is null || _current is null || !_current.Tabs.Contains(tab))
        {
            return false;
        }

        if (ReferenceEquals(tab, ActiveTab) || tab.IsHomeVisible)
        {
            return false;
        }

        _current.SplitTab = tab;
        SplitTab = tab;
        UpdatePaneVisibility();
        OnPropertyChanged(nameof(CanSplit));
        return true;
    }

    private IRelayCommand<TabViewModel?>? _setSplitTabCommand;
    public IRelayCommand<TabViewModel?> SetSplitTabCommand =>
        _setSplitTabCommand ??= new RelayCommand<TabViewModel?>(tab => SetSplitTab(tab));

    public void ExitSplit()
    {
        ExitSplitInternal();
    }

    private IRelayCommand? _exitSplitCommand;
    public IRelayCommand ExitSplitCommand => _exitSplitCommand ??= new RelayCommand(ExitSplitInternal);

    private void ExitSplitInternal()
    {
        var hadSplit = _current?.SplitTab is not null || SplitTab is not null;
        if (_current is not null)
        {
            _current.SplitTab = null;
        }

        if (SplitTab is not null)
        {
            SplitTab = null;
        }

        if (hadSplit || SplitTab is null)
        {
            UpdatePaneVisibility();
            OnPropertyChanged(nameof(IsSplitActive));
            OnPropertyChanged(nameof(CanSplit));
        }
    }

    [RelayCommand]
    private void SwapSplitPanes() => SwapSplitPanesInternal();

    public void SwapSplitPanesInternal()
    {
        if (ActiveTab is not { } left || SplitTab is not { } right || _current is null)
        {
            return;
        }

        _swappingSplit = true;
        try
        {
            _current.SplitTab = left;
            _current.ActiveTab = right;
            ActiveTab = right;
            SplitTab = left;
            right.LastActiveAt = DateTimeOffset.UtcNow;
            if (right.IsSleeping)
            {
                right.Session?.Resume();
            }
        }
        finally
        {
            _swappingSplit = false;
        }

        UpdatePaneVisibility();
        UpdateActiveDerived();
        OnPropertyChanged(nameof(CanSplit));
        _ = SyncTabStateAsync(right);
        right.Session?.Focus();
    }

    partial void OnSplitTabChanged(TabViewModel? value)
    {
        if (_current is not null)
        {
            _current.SplitTab = value;
        }

        OnPropertyChanged(nameof(IsSplitActive));
        OnPropertyChanged(nameof(CanSplit));
        if (!_swappingSplit)
        {
            UpdatePaneVisibility();
        }
    }

    // ----- Pinned items / live feeds -----

    private async Task LoadPinsAsyncForCurrentAsync()
    {
        if (_current is not null)
        {
            await LoadPinsAsync(_current.SpaceId);
        }
    }

    public async Task LoadPinsAsync(string spaceId)
    {
        if (!_spaceRuntimes.TryGetValue(spaceId, out var runtime))
        {
            return;
        }

        try
        {
            var pins = await _data.Pins.ListBySpaceAsync(spaceId);
            if (!_spaceRuntimes.TryGetValue(spaceId, out var stillRuntime) || !ReferenceEquals(stillRuntime, runtime))
            {
                return;
            }

            runtime.Pins = pins.ToList();
            runtime.PinsLoaded = true;
            foreach (var id in runtime.ExpandedPinIds.ToList())
            {
                var item = runtime.Pins.FirstOrDefault(p => p.Id == id && p.Kind == PinnedItemKind.LiveFeed);
                if (item is null)
                {
                    runtime.ExpandedPinIds.Remove(id);
                    runtime.LiveEntries.Remove(id);
                    continue;
                }

                runtime.LiveEntries[id] = (await _data.Pins.GetLiveFeedEntriesAsync(id, 100)).ToList();
            }

            if (ReferenceEquals(runtime, _current))
            {
                RebuildPinRows(runtime);
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Loading pinned items failed", ex);
        }
    }

    private void RebuildPinRows(SpaceRuntime runtime)
    {
        if (!ReferenceEquals(runtime, _current))
        {
            return;
        }

        PinRows.Clear();
        var byParent = runtime.Pins
            .GroupBy(p => p.ParentId)
            .ToDictionary(g => g.Key ?? 0, g => g.OrderBy(p => p.Position).ThenBy(p => p.Id).ToList());

        void AddRows(long? parentId, int depth)
        {
            if (!byParent.TryGetValue(parentId ?? 0, out var items))
            {
                return;
            }

            foreach (var item in items)
            {
                var expanded = runtime.ExpandedPinIds.Contains(item.Id);
                var row = new PinRowViewModel(item)
                {
                    Depth = depth,
                    IsExpanded = expanded,
                    IsSelected = _selectedPinId == item.Id,
                };
                PinRows.Add(row);
                if (!expanded)
                {
                    continue;
                }

                if (item.Kind == PinnedItemKind.LiveFeed)
                {
                    if (runtime.LiveEntries.TryGetValue(item.Id, out var entries))
                    {
                        foreach (var entry in entries)
                        {
                            PinRows.Add(new LiveEntryRowViewModel(entry) { Depth = depth + 1 });
                        }
                    }
                }
                else if (item.Kind == PinnedItemKind.Folder)
                {
                    AddRows(item.Id, depth + 1);
                }
            }
        }

        AddRows(null, 0);
    }

    [RelayCommand]
    private void ActivatePinRow(PinRowViewModel? row) => _ = ActivatePinRowAsync(row);

    public async Task ActivatePinRowAsync(PinRowViewModel? row)
    {
        if (row is null || _current is null)
        {
            return;
        }

        _selectedPinId = row.Id;
        foreach (var pinRow in PinRows.OfType<PinRowViewModel>())
        {
            pinRow.IsSelected = pinRow.Id == row.Id;
        }

        if (row.IsContainer)
        {
            if (!_current.ExpandedPinIds.Remove(row.Id))
            {
                _current.ExpandedPinIds.Add(row.Id);
                if (row.IsLiveFeed)
                {
                    await LoadLiveEntriesAsync(_current, row.Id);
                }
            }

            RebuildPinRows(_current);
        }
        else if (row.IsLink && !string.IsNullOrWhiteSpace(row.Url))
        {
            OpenUrlInCurrentOrNewTab(row.Url);
        }
    }

    private async Task LoadLiveEntriesAsync(SpaceRuntime runtime, long folderId)
    {
        try
        {
            var entries = await _data.Pins.GetLiveFeedEntriesAsync(folderId, 100);
            runtime.LiveEntries[folderId] = entries.ToList();
        }
        catch (Exception ex)
        {
            _log.Warn($"Loading feed entries failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenLiveEntry(LiveEntryRowViewModel? entry) => _ = OpenLiveEntryAsync(entry);

    public async Task OpenLiveEntryAsync(LiveEntryRowViewModel? entry)
    {
        if (entry is null)
        {
            return;
        }

        var url = entry.Url;
        if (!entry.Entry.IsRead)
        {
            try
            {
                await _data.Pins.MarkFeedEntryReadAsync(entry.Entry.Id);
                if (_current is not null)
                {
                    await LoadPinsAsync(_current.SpaceId);
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"Marking feed entry read failed: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            OpenUrlInCurrentOrNewTab(url);
        }
    }

    private long? ResolvePinParentId(long? explicitParentId)
    {
        if (explicitParentId.HasValue)
        {
            return explicitParentId;
        }

        var selected = PinRows.OfType<PinRowViewModel>().FirstOrDefault(r => r.IsSelected);
        if (selected is not null && selected.IsFolder)
        {
            return selected.Id;
        }

        return selected?.Item.ParentId;
    }

    public long? SelectedPinContainerId
    {
        get
        {
            var selected = PinRows.OfType<PinRowViewModel>().FirstOrDefault(r => r.IsSelected);
            if (selected is null)
            {
                return null;
            }

            if (selected.IsFolder)
            {
                return selected.Id;
            }

            return selected.Item.ParentId;
        }
    }

    public async Task AddPinLinkAsync(long? parentId, string title, string url)
    {
        if (_current is null || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            var resolvedParent = ResolvePinParentId(parentId);
            var item = await _data.Pins.CreateLinkAsync(
                _current.SpaceId,
                resolvedParent,
                string.IsNullOrWhiteSpace(title) ? url : title.Trim(),
                url.Trim());
            if (resolvedParent.HasValue)
            {
                _current.ExpandedPinIds.Add(resolvedParent.Value);
            }

            _selectedPinId = item.Id;
            await LoadPinsAsync(_current.SpaceId);
        }
        catch (Exception ex)
        {
            _log.Exception("Adding pinned link failed", ex);
        }
    }

    public async Task AddPinFolderAsync(long? parentId, string title)
    {
        if (_current is null)
        {
            return;
        }

        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            trimmed = "Folder";
        }

        try
        {
            var resolvedParent = ResolvePinParentId(parentId);
            var item = await _data.Pins.CreateFolderAsync(
                _current.SpaceId,
                resolvedParent,
                trimmed,
                PinnedItemKind.Folder,
                string.Empty);
            if (resolvedParent.HasValue)
            {
                _current.ExpandedPinIds.Add(resolvedParent.Value);
            }

            _selectedPinId = item.Id;
            await LoadPinsAsync(_current.SpaceId);
        }
        catch (Exception ex)
        {
            _log.Exception("Adding pin folder failed", ex);
        }
    }

    public async Task AddPinLiveFeedAsync(long? parentId, string title, string feedUrl)
    {
        if (_current is null || string.IsNullOrWhiteSpace(feedUrl))
        {
            return;
        }

        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            trimmed = feedUrl.Trim();
        }

        try
        {
            var resolvedParent = ResolvePinParentId(parentId);
            var item = await _data.Pins.CreateFolderAsync(
                _current.SpaceId,
                resolvedParent,
                trimmed,
                PinnedItemKind.LiveFeed,
                feedUrl.Trim());
            if (resolvedParent.HasValue)
            {
                _current.ExpandedPinIds.Add(resolvedParent.Value);
            }

            _current.ExpandedPinIds.Add(item.Id);
            _selectedPinId = item.Id;
            await RefreshFeedInternalAsync(item, quiet: true);
            await LoadPinsAsync(_current.SpaceId);
        }
        catch (Exception ex)
        {
            _log.Exception("Adding live feed failed", ex);
        }
    }

    public async Task AddCurrentPageAsPinAsync()
    {
        if (ActiveTab is not { } tab || tab.IsPrivate || tab.IsHomeVisible || string.IsNullOrWhiteSpace(tab.Url))
        {
            return;
        }

        await AddPinLinkAsync(null, string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title, tab.Url);
    }

    public async Task RefreshFeedsAsync()
    {
        if (_current is null)
        {
            return;
        }

        try
        {
            var runtime = _current;
            await _liveFeeds.RefreshAllAsync(runtime.Pins.ToList(), _data.Pins);
            if (_current == runtime)
            {
                await LoadPinsAsync(runtime.SpaceId);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Feed refresh failed: {ex.Message}");
        }
    }

    public async Task RefreshFeedAsync(PinRowViewModel? row)
    {
        if (row is null || _current is null || !row.IsLiveFeed)
        {
            return;
        }

        _current.ExpandedPinIds.Add(row.Id);
        await RefreshFeedInternalAsync(row.Item, quiet: false);
        await LoadPinsAsync(_current.SpaceId);
    }

    private async Task RefreshFeedInternalAsync(PinnedItem item, bool quiet)
    {
        var (_, added) = await _liveFeeds.RefreshAsync(item.Id, item.Url, _data.Pins);
        if (!quiet)
        {
            _log.Info($"Feed '{item.Title}' refreshed ({added} new)");
        }
    }

    public async Task RenamePinAsync(PinRowViewModel? row, string title)
    {
        if (row is null)
        {
            return;
        }

        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        try
        {
            var item = await _data.Pins.GetAsync(row.Id) ?? row.Item;
            item.Title = trimmed;
            await _data.Pins.UpdateAsync(item);
            if (_current is not null)
            {
                await LoadPinsAsync(_current.SpaceId);
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Renaming pinned item failed", ex);
        }
    }

    public async Task DeletePinAsync(PinRowViewModel? row)
    {
        if (row is null || _current is null)
        {
            return;
        }

        try
        {
            await _data.Pins.DeleteAsync(row.Id);
            _current.ExpandedPinIds.Remove(row.Id);
            _current.LiveEntries.Remove(row.Id);
            if (_selectedPinId == row.Id)
            {
                _selectedPinId = null;
            }

            await LoadPinsAsync(_current.SpaceId);
        }
        catch (Exception ex)
        {
            _log.Exception("Deleting pinned item failed", ex);
        }
    }
}
