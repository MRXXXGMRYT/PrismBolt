using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismBolt.Core.Services;

namespace PrismBolt.App.ViewModels;

public sealed partial class MainViewModel
{
    private CancellationTokenSource? _findCts;
    private int _findCount;
    private int _findIndex;
    private readonly Dictionary<Guid, int> _stateVersions = new();

    public bool CanKeepAwake => ActiveTab is { IsHomeVisible: false } tab
        && (tab.IsPrivate || !string.IsNullOrWhiteSpace(SiteOrigin.GetOrigin(tab.Url)));

    partial void OnFindQueryChanged(string value)
    {
        if (_initialized && IsFindVisible)
        {
            _ = DebounceFindAsync();
        }
    }

    partial void OnFindCaseSensitiveChanged(bool value)
    {
        if (_initialized && IsFindVisible)
        {
            _ = RunFindAsync();
        }
    }

    public void OpenFind()
    {
        if (ActiveTab is null || ActiveTab.IsHomeVisible)
        {
            return;
        }

        IsFindVisible = true;
        FindRequested?.Invoke(this, EventArgs.Empty);
        if (!string.IsNullOrEmpty(FindQuery))
        {
            _ = RunFindAsync();
        }
        else
        {
            FindMatchText = string.Empty;
        }
    }

    private IRelayCommand? _openFindCommand;
    public IRelayCommand OpenFindCommand => _openFindCommand ??= new RelayCommand(OpenFind);

    private IRelayCommand? _closeFindCommand;
    public IRelayCommand CloseFindCommand => _closeFindCommand ??= new RelayCommand(() => CloseFind());

    public void CloseFind()
    {
        if (!IsFindVisible)
        {
            return;
        }

        CloseFindCore(clearSelection: true);
    }

    private void CloseFindCore(bool clearSelection)
    {
        _findCts?.Cancel();
        _findCount = 0;
        _findIndex = 0;
        FindMatchText = string.Empty;
        if (!IsFindVisible)
        {
            if (clearSelection)
            {
                ActiveTab?.Session?.ClearFindAsync();
            }

            return;
        }

        IsFindVisible = false;
        if (clearSelection)
        {
            ActiveTab?.Session?.ClearFindAsync();
        }
    }

    private async Task DebounceFindAsync()
    {
        _findCts?.Cancel();
        _findCts?.Dispose();
        var cts = new CancellationTokenSource();
        _findCts = cts;
        try
        {
            await Task.Delay(120, cts.Token);
            if (!cts.Token.IsCancellationRequested)
            {
                await RunFindAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunFindAsync()
    {
        var tab = ActiveTab;
        if (tab is null || tab.IsHomeVisible || !IsFindVisible)
        {
            return;
        }

        var query = FindQuery;
        var caseSensitive = FindCaseSensitive;
        if (string.IsNullOrEmpty(query))
        {
            _findCount = 0;
            _findIndex = 0;
            FindMatchText = string.Empty;
            await (tab.Session?.ClearFindAsync() ?? Task.CompletedTask);
            return;
        }

        if (tab.Session is null)
        {
            _findCount = 0;
            _findIndex = 0;
            FindMatchText = "No matches";
            return;
        }

        var (count, index) = await tab.Session.FindAsync(query, caseSensitive);
        if (_disposed || !IsFindVisible || !ReferenceEquals(ActiveTab, tab)
            || !string.Equals(FindQuery, query, StringComparison.Ordinal)
            || FindCaseSensitive != caseSensitive)
        {
            return;
        }

        _findCount = count;
        _findIndex = index;
        FindMatchText = count > 0 ? $"{index} of {count}" : "No matches";
    }

    public void FindNext() => _ = MoveFindAsync(1);

    public void FindPrev() => _ = MoveFindAsync(-1);

    private IRelayCommand? _findNextCommand;
    public IRelayCommand FindNextCommand => _findNextCommand ??= new RelayCommand(FindNext);

    private IRelayCommand? _findPrevCommand;
    public IRelayCommand FindPrevCommand => _findPrevCommand ??= new RelayCommand(FindPrev);

    private IRelayCommand? _toggleFindCaseCommand;
    public IRelayCommand ToggleFindCaseCommand => _toggleFindCaseCommand ??= new RelayCommand(() => FindCaseSensitive = !FindCaseSensitive);

    private async Task MoveFindAsync(int delta)
    {
        if (!IsFindVisible)
        {
            if (ActiveTab is null || ActiveTab.IsHomeVisible)
            {
                return;
            }

            OpenFind();
            return;
        }

        var tab = ActiveTab;
        if (tab is null || tab.IsHomeVisible || tab.Session is null || string.IsNullOrEmpty(FindQuery))
        {
            return;
        }

        var (count, index) = await tab.Session.FindMoveAsync(delta);
        if (_disposed || !IsFindVisible || !ReferenceEquals(ActiveTab, tab))
        {
            return;
        }

        _findCount = count;
        _findIndex = index;
        FindMatchText = count > 0 ? $"{index} of {count}" : "No matches";
    }

    // ----- TabSession callbacks -----

    public void OnTabWentHome(TabViewModel tab)
    {
        if (ReferenceEquals(tab, ActiveTab))
        {
            CloseFindCore(clearSelection: false);
        }

        if (ReferenceEquals(tab, ActiveTab) || ReferenceEquals(tab, SplitTab))
        {
            ExitSplitInternal();
        }

        if (ReferenceEquals(tab, ActiveTab))
        {
            UpdateActiveDerived();
            OnPropertyChanged(nameof(ShowRecentSection));
            OnPropertyChanged(nameof(ShowFrequentSection));
        }

        _ = SyncTabStateAsync(tab);
    }

    public void OnTabNavigationStarted(TabViewModel tab)
    {
        tab.LastActiveAt = DateTimeOffset.UtcNow;
        if (tab.IsPrivate)
        {
            tab.IsKeepAwake = false;
            UpdatePowerKeepAwake();
            OnPropertyChanged(nameof(IsActiveKeepAwake));
        }

        if (ReferenceEquals(tab, ActiveTab))
        {
            CloseFindCore(clearSelection: false);
            RaiseActiveFlags();
        }
    }

    public void OnTabLocationChanged(TabViewModel tab)
    {
        _ = SyncTabStateAsync(tab);
        if (ReferenceEquals(tab, ActiveTab))
        {
            UpdateActiveDerived();
        }
    }

    public void OnTabNavigationCompleted(TabViewModel tab)
    {
        _ = SyncTabStateAsync(tab);
        if (ReferenceEquals(tab, ActiveTab))
        {
            UpdateActiveDerived();
        }
    }

    private int BumpStateVersion(TabViewModel tab)
    {
        var next = _stateVersions.TryGetValue(tab.Id, out var current) ? current + 1 : 1;
        _stateVersions[tab.Id] = next;
        return next;
    }

    private bool IsStateVersionCurrent(TabViewModel tab, int version) =>
        !_disposed && _stateVersions.TryGetValue(tab.Id, out var current) && current == version;

    public async Task SyncTabStateAsync(TabViewModel tab)
    {
        if (_disposed)
        {
            return;
        }

        var version = BumpStateVersion(tab);
        if (tab.IsPrivate)
        {
            tab.IsBookmarked = false;
            return;
        }

        var url = tab.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            tab.IsBookmarked = false;
            tab.IsKeepAwake = false;
            return;
        }

        try
        {
            var bookmark = await _data.Bookmarks.FindFirstByUrlAsync(url);
            if (!IsStateVersionCurrent(tab, version) || !string.Equals(tab.Url, url, StringComparison.Ordinal))
            {
                return;
            }

            tab.IsBookmarked = bookmark is not null;

            var origin = SiteOrigin.GetOrigin(url);
            if (origin.Length == 0)
            {
                tab.IsKeepAwake = false;
                return;
            }

            var keepAwake = await _data.SiteSettings.GetKeepAwakeAsync(origin);
            if (!IsStateVersionCurrent(tab, version) || !SiteOrigin.IsSameOrigin(tab.Url, origin))
            {
                return;
            }

            tab.IsKeepAwake = keepAwake;
        }
        catch (Exception ex)
        {
            _log.Warn($"Syncing tab site state failed: {ex.Message}");
        }
    }

    private IRelayCommand? _toggleKeepAwakeCommand;
    public IRelayCommand ToggleKeepAwakeCommand => _toggleKeepAwakeCommand ??= new RelayCommand(() => _ = ToggleKeepAwakeAsync());

    public Task ToggleKeepAwakeAsync() => ToggleKeepAwakeForTabAsync(ActiveTab);

    public async Task ToggleKeepAwakeForTabAsync(TabViewModel? tab)
    {
        if (tab is null || tab.IsHomeVisible)
        {
            return;
        }

        var newValue = !tab.IsKeepAwake;
        if (tab.IsPrivate)
        {
            BumpStateVersion(tab);
            tab.IsKeepAwake = newValue;
            UpdatePowerKeepAwake();
            OnPropertyChanged(nameof(IsActiveKeepAwake));
            return;
        }

        var origin = SiteOrigin.GetOrigin(tab.Url);
        if (origin.Length == 0)
        {
            return;
        }

        BumpStateVersion(tab);
        tab.IsKeepAwake = newValue;
        try
        {
            await _data.SiteSettings.SetKeepAwakeAsync(origin, newValue);
        }
        catch (Exception ex)
        {
            _log.Exception("Saving keep-awake failed", ex);
        }

        UpdatePowerKeepAwake();
        OnPropertyChanged(nameof(IsActiveKeepAwake));
    }

    [RelayCommand]
    private void ToggleActiveTabSleep() => ToggleSleep(ActiveTab);

    public void ToggleSleep(TabViewModel? tab)
    {
        if (tab is null || tab.IsHomeVisible)
        {
            return;
        }

        if (tab.IsSleeping)
        {
            tab.Session?.Resume();
        }
        else if (tab.Session is not null)
        {
            _ = tab.Session.TrySuspendAsync();
        }

        OnPropertyChanged(nameof(IsActiveSleeping));
    }

    public void TogglePinTab(TabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        tab.IsPinned = !tab.IsPinned;
    }
}
