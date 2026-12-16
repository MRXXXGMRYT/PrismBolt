using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using PrismBolt.App.Controls;
using PrismBolt.App.Icons;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Views;

public partial class SidePanelView : UserControl
{
    private MainViewModel? _vm;

    public SidePanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _vm = DataContext as MainViewModel;
    }

    private MainViewModel? Vm => _vm ??= DataContext as MainViewModel;

    private Window? OwnerWindow => Window.GetWindow(this);

    /// <summary>
    /// Defers the modal until the menu or automation callback that triggered it has
    /// returned, so its popup is not torn down mid-dispatch.
    /// </summary>
    private async Task<SmallDialogResult?> ShowSmallDialogAsync(SmallDialogOptions options)
    {
        var owner = OwnerWindow;
        await Dispatcher.Yield(DispatcherPriority.Input);
        return SmallDialogWindow.Show(owner, options);
    }

    private static void ShowMenu(FrameworkElement target, ContextMenu menu, ContextMenuEventArgs e)
    {
        e.Handled = true;
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // ----- Bookmark actions -----

    private async void OnAddBookmarkFolderClick(object sender, RoutedEventArgs e) =>
        await AddBookmarkFolderAsync(null);

    private async void OnAddBookmarkClick(object sender, RoutedEventArgs e) =>
        await AddBookmarkAsync(null);

    private async void OnBookmarkCurrentPageClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (!vm.CanBookmark)
        {
            await ShowSmallDialogAsync(new SmallDialogOptions
            {
                Title = "Bookmark",
                Message = "Open a normal web page to bookmark it.",
                ConfirmLabel = "Close",
                CancelLabel = "Close",
            });
            return;
        }

        await vm.AddCurrentPageBookmarkAsync();
    }

    private async Task AddBookmarkFolderAsync(long? parentId)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "New bookmark folder",
            Message = "Folders keep related bookmarks together.",
            PrimaryLabel = "Folder name",
            ConfirmLabel = "Create",
        });
        if (result is { Confirmed: true })
        {
            await vm.AddBookmarkFolderAsync(parentId, result.Primary);
        }
    }

    private async Task AddBookmarkAsync(long? parentId)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Add bookmark",
            Message = "Enter a title and address for the bookmark.",
            PrimaryLabel = "Title",
            SecondaryLabel = "URL",
            ConfirmLabel = "Add",
            Validate = (_, url) => string.IsNullOrWhiteSpace(url) ? "URL cannot be empty." : null,
        });
        if (result is { Confirmed: true })
        {
            await vm.AddBookmarkAsync(parentId, result.Primary, result.Secondary);
        }
    }

    private async Task RenameBookmarkAsync(BookmarkRowViewModel row)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Rename bookmark",
            PrimaryLabel = "Title",
            PrimaryInitial = row.Title,
            ConfirmLabel = "Rename",
        });
        if (result is { Confirmed: true })
        {
            await vm.RenameBookmarkAsync(row, result.Primary);
        }
    }

    private async Task DeleteBookmarkAsync(BookmarkRowViewModel row)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Delete bookmark",
            Message = $"Delete \"{row.Title}\"?",
            ConfirmLabel = "Delete",
            IsDanger = true,
        });
        if (result is { Confirmed: true })
        {
            await vm.DeleteBookmarkAsync(row);
        }
    }

    private void OnBookmarkRowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not BookmarkRowViewModel row)
        {
            return;
        }

        var menu = UiMenu.Create();
        menu.Items.Add(UiMenu.Item(
            row.IsFolder ? "Open folder" : "Open",
            row.IsFolder ? LucideIcons.FolderOpen : LucideIcons.ArrowUpRight,
            action: () => Vm?.OpenBookmarkCommand.Execute(row)));
        menu.Items.Add(UiMenu.Separator());

        var parentId = row.IsFolder ? row.Id : row.ParentId;
        menu.Items.Add(UiMenu.Item("New folder here", LucideIcons.FolderPlus, action: () => _ = AddBookmarkFolderAsync(parentId)));
        menu.Items.Add(UiMenu.Item("New bookmark here", LucideIcons.BookmarkPlus, action: () => _ = AddBookmarkAsync(parentId)));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("Rename", LucideIcons.Pencil, action: () => _ = RenameBookmarkAsync(row)));
        menu.Items.Add(UiMenu.Item("Delete", LucideIcons.Trash2, action: () => _ = DeleteBookmarkAsync(row)));
        ShowMenu(element, menu, e);
    }

    // ----- Pinned actions -----

    private async void OnAddPinLinkClick(object sender, RoutedEventArgs e) =>
        await AddPinLinkAsync(null);

    private async void OnAddPinFolderClick(object sender, RoutedEventArgs e) =>
        await AddPinFolderAsync(null);

    private async void OnAddPinLiveFeedClick(object sender, RoutedEventArgs e) =>
        await AddPinLiveFeedAsync(null);

    private async void OnPinCurrentPageClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (vm.ActiveTab is not { IsPrivate: false, IsHomeVisible: false } tab || string.IsNullOrWhiteSpace(tab.Url))
        {
            await ShowSmallDialogAsync(new SmallDialogOptions
            {
                Title = "Pin current page",
                Message = "Open a normal web page to pin it.",
                ConfirmLabel = "Close",
                CancelLabel = "Close",
            });
            return;
        }

        await vm.AddCurrentPageAsPinAsync();
    }

    private async void OnRefreshFeedsClick(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
        {
            await vm.RefreshFeedsAsync();
        }
    }

    private async Task AddPinLinkAsync(long? parentId)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Pin link",
            Message = "Pinned links stay attached to the active space.",
            PrimaryLabel = "Title",
            SecondaryLabel = "URL",
            ConfirmLabel = "Pin",
            Validate = (_, url) => string.IsNullOrWhiteSpace(url) ? "URL cannot be empty." : null,
        });
        if (result is { Confirmed: true })
        {
            await vm.AddPinLinkAsync(parentId, result.Primary, result.Secondary);
        }
    }

    private async Task AddPinFolderAsync(long? parentId)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Pin folder",
            Message = "Folders group pinned links and feeds.",
            PrimaryLabel = "Folder name",
            ConfirmLabel = "Create",
        });
        if (result is { Confirmed: true })
        {
            await vm.AddPinFolderAsync(parentId, result.Primary);
        }
    }

    private async Task AddPinLiveFeedAsync(long? parentId)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Pin live feed",
            Message = "Enter the feed title and RSS or Atom URL.",
            PrimaryLabel = "Title",
            SecondaryLabel = "Feed URL",
            ConfirmLabel = "Pin",
            Validate = (_, url) => string.IsNullOrWhiteSpace(url) ? "Feed URL cannot be empty." : null,
        });
        if (result is { Confirmed: true })
        {
            await vm.AddPinLiveFeedAsync(parentId, result.Primary, result.Secondary);
        }
    }

    private async Task RenamePinAsync(PinRowViewModel row)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Rename pinned item",
            PrimaryLabel = "Title",
            PrimaryInitial = row.Title,
            ConfirmLabel = "Rename",
        });
        if (result is { Confirmed: true })
        {
            await vm.RenamePinAsync(row, result.Primary);
        }
    }

    private async Task DeletePinAsync(PinRowViewModel row)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var message = row.IsContainer
            ? $"Delete \"{row.Title}\" and everything inside it?"
            : $"Delete \"{row.Title}\"?";
        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Delete pinned item",
            Message = message,
            ConfirmLabel = "Delete",
            IsDanger = true,
        });
        if (result is { Confirmed: true })
        {
            await vm.DeletePinAsync(row);
        }
    }

    private void OnPinRowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not PinRowViewModel row)
        {
            return;
        }

        var menu = UiMenu.Create();
        var toggleLabel = row.IsContainer ? (row.IsExpanded ? "Collapse" : "Expand") : "Open";
        menu.Items.Add(UiMenu.Item(
            toggleLabel,
            row.IsContainer ? LucideIcons.ChevronRight : LucideIcons.ArrowUpRight,
            action: () => Vm?.ActivatePinRowCommand.Execute(row)));

        if (row.IsLiveFeed)
        {
            menu.Items.Add(UiMenu.Item("Refresh feed", LucideIcons.RefreshCw, action: () => _ = Vm?.RefreshFeedAsync(row)));
        }

        menu.Items.Add(UiMenu.Separator());
        var parentId = row.IsContainer ? row.Id : row.Item.ParentId;
        menu.Items.Add(UiMenu.Item("New link here", LucideIcons.Link, action: () => _ = AddPinLinkAsync(parentId)));
        menu.Items.Add(UiMenu.Item("New folder here", LucideIcons.FolderPlus, action: () => _ = AddPinFolderAsync(parentId)));
        menu.Items.Add(UiMenu.Item("New live feed here", LucideIcons.Rss, action: () => _ = AddPinLiveFeedAsync(parentId)));
        menu.Items.Add(UiMenu.Separator());
        menu.Items.Add(UiMenu.Item("Rename", LucideIcons.Pencil, action: () => _ = RenamePinAsync(row)));
        menu.Items.Add(UiMenu.Item("Delete", LucideIcons.Trash2, action: () => _ = DeletePinAsync(row)));
        ShowMenu(element, menu, e);
    }

    // ----- History actions -----

    private async void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var result = await ShowSmallDialogAsync(new SmallDialogOptions
        {
            Title = "Clear history",
            Message = "This removes all browsing history for the active profile. Private tabs are never saved.",
            ConfirmLabel = "Clear",
            IsDanger = true,
        });
        if (result is { Confirmed: true })
        {
            await vm.ClearHistoryAsync();
        }
    }
}
