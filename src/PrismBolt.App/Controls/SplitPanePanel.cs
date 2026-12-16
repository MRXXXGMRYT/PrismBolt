using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Controls;

/// <summary>
/// Lays out the two tabs visible in the content pane: the active tab on the left and the
/// split tab on the right. Child order in the items source is ignored; pane placement is
/// derived from the tab flags so swapping panes cannot misplace either surface.
/// </summary>
public sealed class SplitPanePanel : Panel
{
    private const double PaneGap = 4;

    // Pane placement is read from IsActive/IsSplit during arrange, so a swap must
    // re-arrange even though both children stay visible. Nothing else invalidates the
    // panel in that case, which previously left the surfaces in their old slots.
    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);

        if (visualRemoved is FrameworkElement removed)
        {
            removed.DataContextChanged -= OnChildDataContextChanged;
            if (removed.DataContext is TabViewModel removedTab)
            {
                removedTab.PropertyChanged -= OnTabPropertyChanged;
            }
        }

        if (visualAdded is FrameworkElement added)
        {
            added.DataContextChanged += OnChildDataContextChanged;
            if (added.DataContext is TabViewModel addedTab)
            {
                addedTab.PropertyChanged += OnTabPropertyChanged;
            }
        }
    }

    private void OnChildDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is TabViewModel oldTab)
        {
            oldTab.PropertyChanged -= OnTabPropertyChanged;
        }

        if (e.NewValue is TabViewModel newTab)
        {
            newTab.PropertyChanged += OnTabPropertyChanged;
        }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.IsActive)
            or nameof(TabViewModel.IsSplit)
            or nameof(TabViewModel.IsVisibleInPane))
        {
            InvalidateArrange();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = GetVisibleChildren();
        if (visible.Count == 0)
        {
            return new Size(0, 0);
        }

        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        var paneWidth = visible.Count > 1 ? Math.Max(0, (width - PaneGap) / 2) : width;
        var measureSize = new Size(double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : paneWidth,
            availableSize.Height);

        double maxHeight = 0;
        foreach (var child in visible)
        {
            child.Measure(measureSize);
            maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
        }

        return new Size(
            double.IsInfinity(availableSize.Width) ? visible.Sum(c => c.DesiredSize.Width) : width,
            double.IsInfinity(availableSize.Height) ? maxHeight : height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = GetVisibleChildren();
        if (visible.Count == 0)
        {
            return finalSize;
        }

        if (visible.Count == 1)
        {
            visible[0].Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
            return finalSize;
        }

        var active = visible.FirstOrDefault(c => c is FrameworkElement { DataContext: TabViewModel { IsActive: true } }) ?? visible[0];
        var other = visible.FirstOrDefault(c => !ReferenceEquals(c, active)) ?? visible[1];

        var paneWidth = Math.Max(0, (finalSize.Width - PaneGap) / 2);
        active.Arrange(new Rect(0, 0, paneWidth, finalSize.Height));
        other.Arrange(new Rect(paneWidth + PaneGap, 0, Math.Max(0, finalSize.Width - paneWidth - PaneGap), finalSize.Height));

        // Collapse any extra visible child defensively (there should only ever be two panes).
        for (var i = 0; i < visible.Count; i++)
        {
            var child = visible[i];
            if (!ReferenceEquals(child, active) && !ReferenceEquals(child, other))
            {
                child.Arrange(new Rect(0, 0, 0, 0));
            }
        }

        return finalSize;
    }

    private List<UIElement> GetVisibleChildren()
    {
        var result = new List<UIElement>(2);
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Visible)
            {
                result.Add(child);
            }
        }

        // Prefer deterministic active/split ordering for measurement stability.
        result.Sort((a, b) =>
        {
            var aOrder = Order(a);
            var bOrder = Order(b);
            return aOrder.CompareTo(bOrder);
        });
        return result;
    }

    private static int Order(UIElement child)
    {
        if (child is FrameworkElement { DataContext: TabViewModel tab })
        {
            if (tab.IsActive)
            {
                return 0;
            }

            if (tab.IsSplit)
            {
                return 1;
            }
        }

        return 2;
    }
}
