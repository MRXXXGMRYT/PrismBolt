using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PrismBolt.App.Icons;

namespace PrismBolt.App.Controls;

/// <summary>
/// Builds themed context menus with Lucide icon glyphs and gesture hints. Dynamic menus
/// are created in code so item labels and enabled state reflect the current selection.
/// </summary>
public static class UiMenu
{
    public static ContextMenu Create()
    {
        var menu = new ContextMenu();
        if (Application.Current?.TryFindResource(typeof(ContextMenu)) is Style style)
        {
            menu.Style = style;
        }

        return menu;
    }

    public static MenuItem Item(
        string header,
        string? icon = null,
        Action? action = null,
        ICommand? command = null,
        object? parameter = null,
        string? gesture = null,
        bool enabled = true,
        bool? isChecked = null)
    {
        if (isChecked.HasValue)
        {
            icon = isChecked.Value ? LucideIcons.Check : icon;
        }

        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture ?? string.Empty,
            IsEnabled = enabled,
        };

        if (!string.IsNullOrEmpty(icon))
        {
            item.Icon = CreateIcon(icon, isChecked == true);
        }

        if (command is not null)
        {
            item.Command = command;
            item.CommandParameter = parameter;
        }
        else if (action is not null)
        {
            item.Click += (_, _) => action();
        }

        return item;
    }

    public static MenuItem Submenu(string header, string? icon, IEnumerable<object> children, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = enabled,
            ItemsSource = children.ToList(),
        };

        if (!string.IsNullOrEmpty(icon))
        {
            item.Icon = CreateIcon(icon, false);
        }

        return item;
    }

    public static Separator Separator() => new();

    private static TextBlock CreateIcon(string glyph, bool accented)
    {
        var block = new TextBlock
        {
            Text = glyph,
            FontFamily = Application.Current?.TryFindResource("LucideFontFamily") as FontFamily
                ?? new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            Width = 18,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Left,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, accented ? "AccentBrush" : "TextSecondaryBrush");
        return block;
    }
}
