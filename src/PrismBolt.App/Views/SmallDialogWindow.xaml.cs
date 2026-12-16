using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using PrismBolt.App.Services;

namespace PrismBolt.App.Views;

public sealed class SmallDialogOptions
{
    public string Title { get; set; } = "PrismBolt";
    public string Message { get; set; } = string.Empty;
    public string? PrimaryLabel { get; set; }
    public string PrimaryInitial { get; set; } = string.Empty;
    public string? SecondaryLabel { get; set; }
    public string SecondaryInitial { get; set; } = string.Empty;
    public string ConfirmLabel { get; set; } = "Save";
    public string CancelLabel { get; set; } = "Cancel";
    public bool IsDanger { get; set; }
    public bool ShowColorSwatches { get; set; }
    public string Color { get; set; } = "#FFFFFFFF";
    public Func<string, string, string?>? Validate { get; set; }
}

public sealed class SmallDialogResult
{
    public bool Confirmed { get; init; }
    public string Primary { get; init; } = string.Empty;
    public string Secondary { get; init; } = string.Empty;
    public string Color { get; init; } = "#FFFFFFFF";
}

public partial class SmallDialogWindow : Window
{
    private static readonly (string Name, string Hex)[] Palette =
    [
        ("White", "#FFFFFFFF"),
        ("Silver", "#FFC7C7CC"),
        ("Ice", "#FF9BD7FF"),
        ("Mint", "#FF8EE3C0"),
        ("Amber", "#FFF5C26B"),
        ("Rose", "#FFFF8FA3"),
        ("Violet", "#FFB49CFF"),
        ("Ember", "#FFFF8A5B"),
    ];

    private readonly SmallDialogOptions _options;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly List<(string Hex, Button Button)> _swatches = new();
    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private string _selectedColor;

    public SmallDialogResult Result { get; private set; } = new();

    public SmallDialogWindow(SmallDialogOptions options, ThemeService theme, SettingsService settings)
    {
        InitializeComponent();

        _options = options;
        _theme = theme;
        _settings = settings;
        _selectedColor = string.IsNullOrWhiteSpace(options.Color) ? "#FFFFFFFF" : options.Color;

        Title = options.Title;
        TitleText.Text = options.Title;
        MessageText.Text = options.Message;
        MessageText.Visibility = string.IsNullOrWhiteSpace(options.Message) ? Visibility.Collapsed : Visibility.Visible;

        if (options.PrimaryLabel is not null)
        {
            PrimaryLabelText.Text = options.PrimaryLabel;
            PrimaryBox.Text = options.PrimaryInitial;
        }
        else
        {
            PrimaryPanel.Visibility = Visibility.Collapsed;
        }

        if (options.SecondaryLabel is not null)
        {
            SecondaryLabelText.Text = options.SecondaryLabel;
            SecondaryBox.Text = options.SecondaryInitial;
        }
        else
        {
            SecondaryPanel.Visibility = Visibility.Collapsed;
        }

        if (options.ShowColorSwatches)
        {
            BuildSwatches();
        }
        else
        {
            SwatchPanel.Visibility = Visibility.Collapsed;
        }

        CancelButton.Content = options.CancelLabel;
        ConfirmButton.Content = options.ConfirmLabel;

        // Destructive dialogs must always offer an explicit safe action, and Enter
        // must never confirm them by surprise. The safe action becomes the default.
        if (options.IsDanger)
        {
            CancelButton.IsDefault = true;
            ConfirmButton.Style = (Style)FindResource("DangerButtonStyle");
            ConfirmButton.IsDefault = false;
        }
        else if (options.PrimaryLabel is null && options.SecondaryLabel is null && !options.ShowColorSwatches)
        {
            // Pure acknowledgement dialogs have nothing to cancel.
            CancelButton.Visibility = Visibility.Collapsed;
        }

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
        Loaded += (_, _) =>
        {
            if (PrimaryPanel.Visibility == Visibility.Visible)
            {
                PrimaryBox.Focus();
                PrimaryBox.SelectAll();
            }
            else if (SecondaryPanel.Visibility == Visibility.Visible)
            {
                SecondaryBox.Focus();
                SecondaryBox.SelectAll();
            }
            else if (options.IsDanger)
            {
                CancelButton.Focus();
            }
        };
    }

    public static SmallDialogResult Show(Window? owner, SmallDialogOptions options)
    {
        var theme = App.Services.GetRequiredService<ThemeService>();
        var settings = App.Services.GetRequiredService<SettingsService>();
        var dialog = new SmallDialogWindow(options, theme, settings)
        {
            Owner = owner is { IsVisible: true } ? owner : null,
        };

        var ok = dialog.ShowDialog() == true;
        if (ok)
        {
            return dialog.Result;
        }

        return new SmallDialogResult
        {
            Confirmed = false,
            Primary = options.PrimaryInitial,
            Secondary = options.SecondaryInitial,
            Color = options.Color,
        };
    }

    private void BuildSwatches()
    {
        SwatchHost.Children.Clear();
        _swatches.Clear();
        foreach (var (name, hex) in Palette)
        {
            var button = new Button
            {
                Style = (Style)FindResource("SwatchButtonStyle"),
                Background = CreateBrush(hex),
                ToolTip = name,
                Tag = false,
            };
            button.Click += (_, _) => SelectColor(hex);
            SwatchHost.Children.Add(button);
            _swatches.Add((hex, button));
        }

        UpdateSwatchSelection();
    }

    private void SelectColor(string hex)
    {
        _selectedColor = hex;
        UpdateSwatchSelection();
    }

    private void UpdateSwatchSelection()
    {
        foreach (var (hex, button) in _swatches)
        {
            button.Tag = string.Equals(hex, _selectedColor, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static Brush CreateBrush(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }
        catch (FormatException)
        {
        }
        catch (NotSupportedException)
        {
        }

        return Brushes.White;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var primary = PrimaryBox.Text?.Trim() ?? string.Empty;
        var secondary = SecondaryBox.Text?.Trim() ?? string.Empty;

        if (PrimaryPanel.Visibility == Visibility.Visible && primary.Length == 0)
        {
            ShowError($"{_options.PrimaryLabel} cannot be empty.");
            PrimaryBox.Focus();
            return;
        }

        var customError = _options.Validate?.Invoke(primary, secondary);
        if (!string.IsNullOrWhiteSpace(customError))
        {
            ShowError(customError);
            return;
        }

        Result = new SmallDialogResult
        {
            Confirmed = true,
            Primary = primary,
            Secondary = secondary,
            Color = _selectedColor,
        };
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _sourceInitialized = true;
        WindowSizing.ClampToWorkArea(this, margin: 24, owner: Owner);
        ApplyBackdrop();
    }

    private void ApplyBackdrop()
    {
        if (!_sourceInitialized)
        {
            return;
        }

        _backdrop = WindowEffects.Apply(this, _settings.Current.Appearance.Backdrop, _theme.IsDark);
        if (TryFindResource("WindowBackgroundBrush") is Brush solid)
        {
            Background = WindowEffects.WindowBackgroundFor(_backdrop, solid);
        }
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        SourceInitialized -= OnSourceInitialized;
        Closed -= OnClosed;
    }
}
