using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Views;

public partial class SaveLoginWindow : Window
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;

    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;

    public SaveLoginWindow(
        LoginPromptRequest request,
        ThemeService theme,
        SettingsService settings)
    {
        InitializeComponent();

        _theme = theme;
        _settings = settings;

        SiteLabelText.Text = request.SiteLabel;
        UsernameBox.Text = request.Username;
        PasswordInput.Password = request.Password;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    /// <summary>True when the user chose to save; Username/Password hold edited values.</summary>
    public bool Confirmed { get; private set; }

    public string Username => UsernameBox.Text.Trim();

    public string Password => PasswordInput.Password;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowSizing.CenterOverOwner(this, Owner);

        if (UsernameBox.Text.Length == 0)
        {
            UsernameBox.Focus();
        }
        else
        {
            SaveButton.Focus();
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (PasswordInput.Password.Length == 0)
        {
            ErrorText.Text = "A password is required.";
            ErrorText.Visibility = Visibility.Visible;
            PasswordInput.Focus();
            return;
        }

        Confirmed = true;
        DialogResult = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _sourceInitialized = true;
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
}
