using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using PrismBolt.Core.Models;

namespace PrismBolt.App.ViewModels;

public sealed partial class BookmarkRowViewModel : ObservableObject
{
    public BookmarkNode Node { get; }
    public long Id => Node.Id;
    public long? ParentId => Node.ParentId;
    public bool IsFolder => Node.IsFolder;
    public string Title => string.IsNullOrWhiteSpace(Node.Title) ? (IsFolder ? "Folder" : Node.Url) : Node.Title;
    public string Url => Node.Url;
    public int Depth { get; init; }
    public Thickness IndentMargin => new(Depth * 14, 0, 0, 0);

    [ObservableProperty]
    private bool _isExpanded;

    public BookmarkRowViewModel(BookmarkNode node)
    {
        Node = node;
    }
}

public sealed class HistoryItemViewModel
{
    public HistoryEntry Entry { get; }
    public string Title => string.IsNullOrWhiteSpace(Entry.Title) ? Host : Entry.Title;
    public string Url => Entry.Url;
    public string Host
    {
        get
        {
            if (Uri.TryCreate(Entry.Url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            {
                return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            }

            return Entry.Url;
        }
    }

    public string TimeLabel => Entry.VisitedAt.ToLocalTime().ToString("MMM d, HH:mm");

    public HistoryItemViewModel(HistoryEntry entry)
    {
        Entry = entry;
    }
}
