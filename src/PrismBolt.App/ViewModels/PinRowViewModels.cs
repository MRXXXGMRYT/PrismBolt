using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using PrismBolt.Core.Models;

namespace PrismBolt.App.ViewModels;

public abstract class PinTreeRowViewModel : ObservableObject
{
    public int Depth { get; init; }
    public Thickness IndentMargin => new(Depth * 14, 0, 0, 0);
}

public sealed partial class PinRowViewModel : PinTreeRowViewModel
{
    public PinnedItem Item { get; }
    public long Id => Item.Id;
    public PinnedItemKind Kind => Item.Kind;
    public string Title => Item.Title;
    public string Url => Item.Url;
    public bool IsContainer => Item.IsContainer;
    public bool IsLiveFeed => Kind == PinnedItemKind.LiveFeed;
    public bool IsFolder => Kind == PinnedItemKind.Folder;
    public bool IsLink => Kind == PinnedItemKind.Link;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private int _unreadCount;

    [ObservableProperty]
    private bool _isSelected;

    public bool HasUnread => UnreadCount > 0;

    public PinRowViewModel(PinnedItem item)
    {
        Item = item;
        _unreadCount = item.UnreadCount;
    }

    partial void OnUnreadCountChanged(int value) => OnPropertyChanged(nameof(HasUnread));
}

public sealed class LiveEntryRowViewModel : PinTreeRowViewModel
{
    public LiveFeedEntry Entry { get; }
    public string Title => string.IsNullOrWhiteSpace(Entry.Title) ? Entry.Url : Entry.Title;
    public string Url => Entry.Url;
    public bool IsUnread => !Entry.IsRead;
    public string PublishedLabel => Entry.PublishedAt?.ToLocalTime().ToString("MMM d, HH:mm") ?? string.Empty;

    public LiveEntryRowViewModel(LiveFeedEntry entry)
    {
        Entry = entry;
    }
}
