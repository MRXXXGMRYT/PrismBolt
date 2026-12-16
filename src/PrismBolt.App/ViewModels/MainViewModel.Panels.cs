using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Web.WebView2.Core;
using PrismBolt.Core.Models;

namespace PrismBolt.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly HashSet<long> _expandedBookmarkFolders = new();
    private readonly List<BookmarkNode> _bookmarkTree = new();
    private CancellationTokenSource? _historySearchCts;

    public ObservableCollection<BookmarkRowViewModel> BookmarkRows { get; } = new();
    public ObservableCollection<HistoryItemViewModel> HistoryItems { get; } = new();
    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = new();
    public ObservableCollection<TabViewModel> PlayingItems { get; } = new();

    [ObservableProperty]
    private string _historySearchQuery = string.Empty;

    public bool HasPlayingItems => PlayingItems.Count > 0;

    partial void OnHistorySearchQueryChanged(string value)
    {
        if (_initialized)
        {
            _ = RefreshHistoryAsync();
        }
    }

    // ----- Side panel -----

    public void OpenSidePanel(SidePanelKind kind)
    {
        ActiveSidePanel = kind;
        _ = OnSidePanelOpenedAsync(kind);
    }

    public void ToggleSidePanel(SidePanelKind kind)
    {
        if (ActiveSidePanel == kind)
        {
            ActiveSidePanel = SidePanelKind.None;
        }
        else
        {
            OpenSidePanel(kind);
        }
    }

    [RelayCommand]
    private void SelectSidePanel(SidePanelKind kind) => OpenSidePanel(kind);

    [RelayCommand]
    private void ToggleBookmarksPanel() => ToggleSidePanel(SidePanelKind.Bookmarks);

    [RelayCommand]
    private void TogglePinnedPanel() => ToggleSidePanel(SidePanelKind.Pinned);

    [RelayCommand]
    private void ToggleHistoryPanel() => ToggleSidePanel(SidePanelKind.History);

    [RelayCommand]
    private void ToggleDownloadsPanel() => ToggleSidePanel(SidePanelKind.Downloads);

    [RelayCommand]
    private void TogglePlayingPanel() => ToggleSidePanel(SidePanelKind.Playing);

    [RelayCommand]
    internal void OpenDownloadsPanel() => OpenSidePanel(SidePanelKind.Downloads);

    [RelayCommand]
    internal void OpenHistoryPanel() => OpenSidePanel(SidePanelKind.History);

    [RelayCommand]
    private void CloseSidePanel() => ActiveSidePanel = SidePanelKind.None;

    private async Task OnSidePanelOpenedAsync(SidePanelKind kind)
    {
        try
        {
            switch (kind)
            {
                case SidePanelKind.Bookmarks:
                    await LoadBookmarksAsync();
                    break;
                case SidePanelKind.History:
                    await RefreshHistoryAsync();
                    break;
                case SidePanelKind.Pinned:
                    if (_current is not null && !_current.PinsLoaded)
                    {
                        await LoadPinsAsync(_current.SpaceId);
                    }
                    break;
                case SidePanelKind.Playing:
                    RefreshPlayingItems();
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Opening side panel failed: {ex.Message}");
        }
    }

    // ----- Bookmarks -----

    public async Task LoadBookmarksAsync()
    {
        try
        {
            var tree = await _data.Bookmarks.GetTreeAsync();
            _bookmarkTree.Clear();
            _bookmarkTree.AddRange(tree);
            BuildBookmarkRows();
        }
        catch (Exception ex)
        {
            _log.Exception("Loading bookmarks failed", ex);
        }
    }

    private void BuildBookmarkRows()
    {
        BookmarkRows.Clear();

        void AddNodes(IEnumerable<BookmarkNode> nodes, int depth)
        {
            foreach (var node in nodes.OrderBy(n => n.Position).ThenBy(n => n.Id))
            {
                var expanded = _expandedBookmarkFolders.Contains(node.Id);
                BookmarkRows.Add(new BookmarkRowViewModel(node)
                {
                    Depth = depth,
                    IsExpanded = expanded,
                });
                if (node.IsFolder && expanded)
                {
                    AddNodes(node.Children, depth + 1);
                }
            }
        }

        AddNodes(_bookmarkTree, 0);
    }

    [RelayCommand]
    private void OpenBookmark(BookmarkRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.IsFolder)
        {
            ToggleBookmarkFolder(row);
        }
        else if (!string.IsNullOrWhiteSpace(row.Url))
        {
            OpenUrlInCurrentOrNewTab(row.Url);
        }
    }

    public void ToggleBookmarkFolder(BookmarkRowViewModel? row)
    {
        if (row is null || !row.IsFolder)
        {
            return;
        }

        if (!_expandedBookmarkFolders.Remove(row.Id))
        {
            _expandedBookmarkFolders.Add(row.Id);
        }

        BuildBookmarkRows();
    }

    public async Task AddBookmarkFolderAsync(long? parentId, string title)
    {
        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            trimmed = "Folder";
        }

        try
        {
            var created = await _data.Bookmarks.AddFolderAsync(parentId, trimmed);
            if (parentId.HasValue)
            {
                _expandedBookmarkFolders.Add(parentId.Value);
            }

            _expandedBookmarkFolders.Add(created.Id);
            await LoadBookmarksAsync();
        }
        catch (Exception ex)
        {
            _log.Exception("Adding bookmark folder failed", ex);
        }
    }

    public async Task<BookmarkNode?> AddBookmarkAsync(long? parentId, string title, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        try
        {
            var label = string.IsNullOrWhiteSpace(title) ? url : title.Trim();
            var created = await _data.Bookmarks.AddBookmarkAsync(parentId, label, url.Trim());
            if (parentId.HasValue)
            {
                _expandedBookmarkFolders.Add(parentId.Value);
            }

            await LoadBookmarksAsync();
            UpdateTabsBookmarkFlag(created.Url, true);
            return created;
        }
        catch (Exception ex)
        {
            _log.Exception("Adding bookmark failed", ex);
            return null;
        }
    }

    public async Task AddCurrentPageBookmarkAsync(long? parentId = null)
    {
        if (ActiveTab is not { } tab || !tab.CanBookmark)
        {
            return;
        }

        try
        {
            var existing = await _data.Bookmarks.FindFirstByUrlAsync(tab.Url);
            if (existing is not null)
            {
                tab.IsBookmarked = true;
                return;
            }

            await AddBookmarkAsync(parentId, string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title, tab.Url);
        }
        catch (Exception ex)
        {
            _log.Warn($"Adding current page bookmark failed: {ex.Message}");
        }
    }

    public async Task RenameBookmarkAsync(BookmarkRowViewModel? row, string title)
    {
        if (row is null)
        {
            return;
        }

        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0 || row.IsFolder && trimmed == row.Title)
        {
            return;
        }

        try
        {
            row.Node.Title = trimmed;
            await _data.Bookmarks.UpdateAsync(row.Node);
            await LoadBookmarksAsync();
        }
        catch (Exception ex)
        {
            _log.Exception("Renaming bookmark failed", ex);
        }
    }

    public async Task DeleteBookmarkAsync(BookmarkRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        try
        {
            var removedUrl = row.Url;
            await _data.Bookmarks.DeleteAsync(row.Id);
            RemoveExpandedFolderTree(row.Node);
            await LoadBookmarksAsync();
            if (!string.IsNullOrWhiteSpace(removedUrl))
            {
                UpdateTabsBookmarkFlag(removedUrl, false);
            }

            if (ActiveTab is not null)
            {
                await SyncTabStateAsync(ActiveTab);
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Deleting bookmark failed", ex);
        }
    }

    private void RemoveExpandedFolderTree(BookmarkNode node)
    {
        _expandedBookmarkFolders.Remove(node.Id);
        foreach (var child in node.Children)
        {
            RemoveExpandedFolderTree(child);
        }
    }

    private void UpdateTabsBookmarkFlag(string url, bool value)
    {
        foreach (var tab in AllTabs)
        {
            if (!tab.IsPrivate && string.Equals(tab.Url, url, StringComparison.Ordinal))
            {
                tab.IsBookmarked = value;
            }
        }
    }

    public void ToggleBookmark() => _ = ToggleBookmarkAsync();

    private IRelayCommand? _toggleBookmarkCommand;
    public IRelayCommand ToggleBookmarkCommand => _toggleBookmarkCommand ??= new RelayCommand(() => _ = ToggleBookmarkAsync());

    public async Task ToggleBookmarkAsync()
    {
        var tab = ActiveTab;
        if (tab is null || !tab.CanBookmark)
        {
            return;
        }

        var url = tab.Url;
        try
        {
            var existing = await _data.Bookmarks.FindFirstByUrlAsync(url);
            if (existing is not null)
            {
                await _data.Bookmarks.RemoveByUrlAsync(url);
                UpdateTabsBookmarkFlag(url, false);
            }
            else
            {
                var title = string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayTitle : tab.Title;
                var created = await _data.Bookmarks.AddBookmarkAsync(null, title, url);
                UpdateTabsBookmarkFlag(created.Url, true);
            }

            await LoadBookmarksAsync();
            if (ActiveTab is not null && string.Equals(ActiveTab.Url, url, StringComparison.Ordinal))
            {
                ActiveTab.IsBookmarked = (await _data.Bookmarks.FindFirstByUrlAsync(url)) is not null;
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Toggling bookmark failed", ex);
        }
    }

    // ----- History -----

    public async Task RefreshHistoryAsync()
    {
        if (_disposed)
        {
            return;
        }

        _historySearchCts?.Cancel();
        _historySearchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _historySearchCts = cts;
        var query = HistorySearchQuery;

        try
        {
            if (!string.IsNullOrWhiteSpace(query))
            {
                await Task.Delay(150, cts.Token);
            }

            var items = await _data.History.SearchAsync(query, 150, cts.Token);
            if (cts.Token.IsCancellationRequested || _disposed)
            {
                return;
            }

            HistoryItems.Clear();
            foreach (var item in items)
            {
                HistoryItems.Add(new HistoryItemViewModel(item));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Exception("Loading history failed", ex);
        }
    }

    public void NotifyHistoryChanged() => _ = RefreshHistoryAsync();

    [RelayCommand]
    private void OpenHistoryItem(HistoryItemViewModel? item)
    {
        if (item is not null)
        {
            OpenUrlInCurrentOrNewTab(item.Url);
        }
    }

    public async Task ClearHistoryAsync()
    {
        try
        {
            await _data.History.ClearAsync();
            HistoryItems.Clear();
            ScheduleHomeRefresh();
        }
        catch (Exception ex)
        {
            _log.Exception("Clearing history failed", ex);
        }
    }

    // ----- Downloads -----

    public async Task LoadDownloadsAsync()
    {
        try
        {
            var records = await _data.Downloads.ListAsync(200);
            foreach (var record in records.Where(r => r.State == DownloadState.InProgress))
            {
                await _data.Downloads.CancelAsync(record.Id);
                record.State = DownloadState.Cancelled;
            }

            if (_disposed)
            {
                return;
            }

            var privateItems = Downloads.Where(d => d.IsPrivate).ToList();
            Downloads.Clear();
            foreach (var record in records)
            {
                Downloads.Add(new DownloadItemViewModel(this, record));
            }

            for (var i = privateItems.Count - 1; i >= 0; i--)
            {
                Downloads.Insert(0, privateItems[i]);
            }
        }
        catch (Exception ex)
        {
            _log.Exception("Loading downloads failed", ex);
        }
    }

    public void RegisterDownload(CoreWebView2DownloadOperation operation, bool isPrivate)
    {
        var item = new DownloadItemViewModel(this, operation, isPrivate);
        Downloads.Insert(0, item);
    }

    public async Task PersistNewDownloadAsync(DownloadItemViewModel item, DownloadRecord record)
    {
        if (item.IsPrivate)
        {
            return;
        }

        try
        {
            var saved = await _data.Downloads.AddAsync(record);
            item.DatabaseId = saved.Id;
        }
        catch (Exception ex)
        {
            _log.Exception("Persisting new download failed", ex);
        }
    }

    public async Task PersistDownloadProgressAsync(DownloadItemViewModel item)
    {
        if (item.IsPrivate || item.DatabaseId <= 0)
        {
            return;
        }

        try
        {
            await _data.Downloads.UpdateProgressAsync(item.DatabaseId, item.ReceivedBytes, item.TotalBytes);
        }
        catch (Exception ex)
        {
            _log.Warn($"Persisting download progress failed: {ex.Message}");
        }
    }

    public async Task PersistDownloadCompletedAsync(DownloadItemViewModel item, bool success)
    {
        if (item.IsPrivate || item.DatabaseId <= 0)
        {
            return;
        }

        try
        {
            await _data.Downloads.UpdateProgressAsync(item.DatabaseId, item.ReceivedBytes, item.TotalBytes);
            if (item.State == DownloadState.Cancelled)
            {
                await _data.Downloads.CancelAsync(item.DatabaseId);
            }
            else
            {
                await _data.Downloads.CompleteAsync(item.DatabaseId, item.State == DownloadState.Completed && success);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Persisting download completion failed: {ex.Message}");
        }
    }

    public void LogDownloadOpenFailure(Exception exception) =>
        _log.Warn($"Could not open downloaded file: {exception.Message}");

    [RelayCommand]
    private void CancelDownload(DownloadItemViewModel? item) => item?.Cancel();

    [RelayCommand]
    private void OpenDownload(DownloadItemViewModel? item) => item?.Open();

    [RelayCommand]
    private void RemoveDownload(DownloadItemViewModel? item) => _ = RemoveDownloadAsync(item);

    public async Task RemoveDownloadAsync(DownloadItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsActive)
        {
            item.Cancel();
        }

        Downloads.Remove(item);
        if (item.IsPrivate)
        {
            return;
        }

        if (item.DatabaseId > 0)
        {
            try
            {
                await _data.Downloads.RemoveAsync(item.DatabaseId);
            }
            catch (Exception ex)
            {
                _log.Warn($"Removing download failed: {ex.Message}");
            }
        }
    }

    [RelayCommand]
    private void ClearFinishedDownloads() => _ = ClearFinishedDownloadsAsync();

    public async Task ClearFinishedDownloadsAsync()
    {
        var finished = Downloads.Where(d => !d.IsActive).ToList();
        if (finished.Count == 0)
        {
            return;
        }

        foreach (var item in finished)
        {
            Downloads.Remove(item);
        }

        if (finished.Any(i => !i.IsPrivate))
        {
            try
            {
                await _data.Downloads.ClearFinishedAsync();
            }
            catch (Exception ex)
            {
                _log.Warn($"Clearing finished downloads failed: {ex.Message}");
            }
        }
    }

    private void CleanupPrivateDownloadsIfNeeded()
    {
        if (AllTabs.Any(t => t.IsPrivate))
        {
            return;
        }

        foreach (var item in Downloads.Where(d => d.IsPrivate).ToList())
        {
            if (item.IsActive)
            {
                item.Cancel();
            }

            Downloads.Remove(item);
        }
    }

    // ----- What's playing -----

    public void RefreshPlayingItems()
    {
        PlayingItems.Clear();
        if (_current is not null)
        {
            foreach (var tab in _current.Tabs.Where(t => t.HasMedia))
            {
                PlayingItems.Add(tab);
            }
        }

        OnPropertyChanged(nameof(HasPlayingItems));
    }

    [RelayCommand]
    private void ToggleMediaPlayback(TabViewModel? tab)
    {
        if (tab?.Session is not null)
        {
            _ = tab.Session.ToggleMediaPlaybackAsync();
        }
    }

    [RelayCommand]
    private void FocusPlayingTab(TabViewModel? tab)
    {
        if (tab is null || _current is null || !_current.Tabs.Contains(tab))
        {
            return;
        }

        ActivateTab(tab);
        tab.Session?.Focus();
    }

    private void ResetPanelStateForProfile()
    {
        CancelPanelDebounces();
        _bookmarkTree.Clear();
        _expandedBookmarkFolders.Clear();
        BookmarkRows.Clear();
        HistoryItems.Clear();
        HistorySearchQuery = string.Empty;
        Downloads.Clear();
        PlayingItems.Clear();
        PinRows.Clear();
        _selectedPinId = null;
        OnPropertyChanged(nameof(HasPlayingItems));
        CloseFindCore(clearSelection: false);
    }

    private void CancelPanelDebounces()
    {
        _historySearchCts?.Cancel();
        _historySearchCts?.Dispose();
        _historySearchCts = null;
        _findCts?.Cancel();
        _findCts?.Dispose();
        _findCts = null;
    }
}
