using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PrismBolt.App.Icons;

namespace PrismBolt.App.Controls;

public partial class WindowControls : UserControl
{
    public WindowControls()
    {
        InitializeComponent();
    }

    public event EventHandler? MinimizeRequested;

    public event EventHandler? MaximizeRequested;

    public event EventHandler? CloseRequested;

    public void SetMaximized(bool isMaximized)
    {
        MaximizeGlyph.Text = isMaximized ? LucideIcons.Restore : LucideIcons.Square;
        MaximizeButton.ToolTip = isMaximized ? "Restore" : "Maximize";
        AutomationProperties.SetName(MaximizeButton, isMaximized ? "Restore" : "Maximize");
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        MinimizeRequested?.Invoke(this, EventArgs.Empty);

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        MaximizeRequested?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);
}
