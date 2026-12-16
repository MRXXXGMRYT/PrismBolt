using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Views;

public partial class VaultWindow : Window
{
    private readonly MainViewModel _main;
    private readonly VaultService _vault;
    private readonly ThemeService _theme;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly ObservableCollection<PasswordEntry> _entries = new();
    private readonly DispatcherTimer _searchTimer;

    private AppliedBackdrop _backdrop = AppliedBackdrop.None;
    private bool _sourceInitialized;
    private bool _loading;
    private bool _busy;
    private long _editingId;

    public VaultWindow(
        MainViewModel main,
        VaultService vault,
        ThemeService theme,
        SettingsService settings,
        FileLogger log)
    {
        InitializeComponent();

        _main = main;
        _vault = vault;
        _theme = theme;
        _settings = settings;
        _log = log;

        _searchTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(220),
        };
        _searchTimer.Tick += OnSearchTimerTick;

        PasswordList.ItemsSource = _entries;

        _vault.LockStateChanged += OnVaultLockStateChanged;
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateLockUi();

        if (_vault.IsUnlocked)
        {
            await RefreshListAsync().ConfigureAwait(true);
        }
        else
        {
            UnlockButton.Focus();
        }
    }

    private void UpdateLockUi()
    {
        var unlocked = _vault.IsUnlocked;
        LockedPanel.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
        UnlockedPanel.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        LockButton.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        if (!unlocked)
        {
            UnlockButton.IsDefault = true;
            UnlockButton.Focus();
        }
        else
        {
            SaveButton.IsDefault = false;
        }
    }

    private void OnVaultLockStateChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateLockUi();
            if (!_vault.IsUnlocked)
            {
                _entries.Clear();
                ClearEditor();
            }
        }));

    // ----- Unlock -----

    private async void OnUnlockClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        UnlockButton.IsEnabled = false;
        UnlockMessageText.Visibility = Visibility.Collapsed;
        try
        {
            var result = await _vault.UnlockAsync().ConfigureAwait(true);
            if (!result.Success)
            {
                UnlockMessageText.Text = result.Message;
                UnlockMessageText.Visibility = Visibility.Visible;
                return;
            }

            UpdateLockUi();
            await RefreshListAsync().ConfigureAwait(true);
            SearchBox.Focus();
        }
        catch (Exception ex)
        {
            _log.Warn($"Unlocking the vault failed: {ex.Message}");
            UnlockMessageText.Text = "The password vault could not be unlocked.";
            UnlockMessageText.Visibility = Visibility.Visible;
        }
        finally
        {
            _busy = false;
            UnlockButton.IsEnabled = true;
        }
    }

    // ----- List -----

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void OnSearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        await RefreshListAsync().ConfigureAwait(true);
    }

    private async Task RefreshListAsync()
    {
        if (!_vault.IsUnlocked || _vault.Passwords is null)
        {
            return;
        }

        var keepId = _editingId;
        _loading = true;
        try
        {
            var items = await _vault.Passwords.ListAsync(SearchBox.Text).ConfigureAwait(true);
            _entries.Clear();
            foreach (var entry in items)
            {
                _entries.Add(entry);
            }

            if (keepId != 0)
            {
                var match = _entries.FirstOrDefault(entry => entry.Id == keepId);
                if (match is not null)
                {
                    PasswordList.SelectedItem = match;
                }
            }

            _vault.Touch();
            StatusText.Text = _entries.Count switch
            {
                0 => SearchBox.Text.Length > 0 ? "No matching passwords." : "No saved passwords yet.",
                1 => "1 saved login",
                _ => $"{_entries.Count} saved logins",
            };
        }
        catch (Exception ex)
        {
            _log.Warn($"Listing passwords failed: {ex.Message}");
            ShowStatus("Saved passwords could not be loaded.", isError: true);
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnPasswordSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PasswordList.SelectedItem is not PasswordEntry entry)
        {
            return;
        }

        _editingId = entry.Id;
        _vault.Touch();
        LoadEditor(entry);
    }

    // ----- Editor -----

    private void LoadEditor(PasswordEntry entry)
    {
        EditorHint.Text = string.IsNullOrWhiteSpace(entry.Origin)
            ? "Saved login"
            : entry.Origin;
        TitleBox.Text = entry.Title;
        UsernameBox.Text = entry.Username;
        PasswordInput.Password = entry.Password;
        UrlBox.Text = entry.Url;
        OriginBox.Text = entry.Origin;
        NotesBox.Text = entry.Notes;
        HideEditorError();
        SaveButton.Content = "Save";
    }

    private void ClearEditor()
    {
        _editingId = 0;
        EditorHint.Text = "Choose a password on the left or add a new one.";
        TitleBox.Text = string.Empty;
        UsernameBox.Text = string.Empty;
        PasswordInput.Password = string.Empty;
        UrlBox.Text = string.Empty;
        OriginBox.Text = string.Empty;
        NotesBox.Text = string.Empty;
        HideEditorError();
        SaveButton.Content = "Save";
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        PasswordList.SelectedItem = null;
        ClearEditor();

        var tab = _main.ActiveTab;
        if (tab is not null && !tab.IsHomeVisible && Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            UrlBox.Text = tab.Url;
            OriginBox.Text = uri.GetLeftPart(UriPartial.Authority);
        }

        EditorHint.Text = "New password";
        UsernameBox.Focus();
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e) => HideEditorError();

    private void OnEditorPasswordChanged(object sender, RoutedEventArgs e) => HideEditorError();

    private void OnUrlLostFocus(object sender, RoutedEventArgs e)
    {
        if (OriginBox.Text.Length > 0 || UrlBox.Text.Length == 0)
        {
            return;
        }

        if (TryParseUrl(UrlBox.Text, out var uri))
        {
            OriginBox.Text = uri.GetLeftPart(UriPartial.Authority);
        }
    }

    private static bool TryParseUrl(string input, out Uri uri)
    {
        var candidate = input.Trim();
        if (candidate.Length > 0
            && !candidate.Contains("://", StringComparison.Ordinal)
            && !candidate.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "https://" + candidate;
        }

        return Uri.TryCreate(candidate, UriKind.Absolute, out uri!)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_vault.IsUnlocked || _vault.Passwords is null)
        {
            return;
        }

        var title = TitleBox.Text.Trim();
        var username = UsernameBox.Text.Trim();
        var password = PasswordInput.Password;
        var urlInput = UrlBox.Text.Trim();
        var originInput = OriginBox.Text.Trim();
        var notes = NotesBox.Text.Trim();

        if (password.Length == 0)
        {
            ShowEditorError("A password is required.");
            PasswordInput.Focus();
            return;
        }

        if (!TryParseUrl(urlInput, out var url))
        {
            ShowEditorError("The website URL must be an http:// or https:// address.");
            UrlBox.Focus();
            return;
        }

        var origin = originInput.Length > 0
            ? originInput
            : url.GetLeftPart(UriPartial.Authority);
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            || (originUri.Scheme != Uri.UriSchemeHttp && originUri.Scheme != Uri.UriSchemeHttps))
        {
            ShowEditorError("The origin must look like https://example.com.");
            OriginBox.Focus();
            return;
        }

        _busy = true;
        SaveButton.IsEnabled = false;
        try
        {
            var existing = _editingId == 0
                ? null
                : await _vault.Passwords.GetAsync(_editingId).ConfigureAwait(true);
            var entry = new PasswordEntry
            {
                Id = existing?.Id ?? 0,
                Origin = originUri.GetLeftPart(UriPartial.Authority),
                Url = url.ToString(),
                Title = title.Length > 0 ? title : originUri.Host,
                Username = username,
                Password = password,
                Notes = notes,
                CreatedAt = existing?.CreatedAt ?? DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            };

            if (existing is null)
            {
                _editingId = await _vault.Passwords.AddAsync(entry).ConfigureAwait(true);
                ShowStatus("Password added.");
            }
            else
            {
                await _vault.Passwords.UpdateAsync(entry).ConfigureAwait(true);
                ShowStatus("Password updated.");
            }

            _vault.Touch();
            await RefreshListAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Warn($"Saving a password failed: {ex.Message}");
            ShowEditorError("The password could not be saved. A login for this site and username may already exist.");
        }
        finally
        {
            _busy = false;
            SaveButton.IsEnabled = true;
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_vault.IsUnlocked || _vault.Passwords is null || _editingId == 0)
        {
            return;
        }

        var label = TitleBox.Text.Trim();
        if (label.Length == 0)
        {
            label = OriginBox.Text.Trim();
        }

        var result = SmallDialogWindow.Show(this, new SmallDialogOptions
        {
            Title = "Delete password",
            Message = $"Delete the saved login for {label}? This cannot be undone.",
            ConfirmLabel = "Delete",
            IsDanger = true,
        });

        if (!result.Confirmed)
        {
            return;
        }

        _busy = true;
        DeleteButton.IsEnabled = false;
        try
        {
            await _vault.Passwords.DeleteAsync(_editingId).ConfigureAwait(true);
            ClearEditor();
            PasswordList.SelectedItem = null;
            await RefreshListAsync().ConfigureAwait(true);
            ShowStatus("Password deleted.");
        }
        catch (Exception ex)
        {
            _log.Warn($"Deleting a password failed: {ex.Message}");
            ShowStatus("The password could not be deleted.", isError: true);
        }
        finally
        {
            _busy = false;
            DeleteButton.IsEnabled = true;
        }
    }

    private async void OnFillClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (!TryBuildEditorEntry(out var entry))
        {
            return;
        }

        _busy = true;
        FillButton.IsEnabled = false;
        try
        {
            var filled = await _main.FillPasswordAsync(entry).ConfigureAwait(true);
            ShowStatus(
                filled ? $"Filled the saved login for {entry.DisplayTitle}." : "The login was not filled. See the page notice.",
                isError: !filled);
        }
        catch (Exception ex)
        {
            _log.Warn($"Filling a password failed: {ex.Message}");
            ShowStatus("The saved login could not be filled.", isError: true);
        }
        finally
        {
            _busy = false;
            FillButton.IsEnabled = true;
        }
    }

    private bool TryBuildEditorEntry(out PasswordEntry entry)
    {
        entry = new PasswordEntry();
        var password = PasswordInput.Password;
        if (password.Length == 0)
        {
            ShowEditorError("Choose a password or add a new one first.");
            return false;
        }

        var origin = OriginBox.Text.Trim();
        if (origin.Length == 0 && TryParseUrl(UrlBox.Text, out var url))
        {
            origin = url.GetLeftPart(UriPartial.Authority);
        }

        if (origin.Length == 0)
        {
            ShowEditorError("The login needs a website origin.");
            return false;
        }

        entry = new PasswordEntry
        {
            Id = _editingId,
            Origin = origin,
            Url = UrlBox.Text.Trim(),
            Title = TitleBox.Text.Trim(),
            Username = UsernameBox.Text.Trim(),
            Password = password,
            Notes = NotesBox.Text.Trim(),
        };
        return true;
    }

    // ----- Copy / import / lock -----

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Password;
        if (password.Length == 0)
        {
            ShowEditorError("Choose a password or add a new one first.");
            return;
        }

        _main.CopyPassword(password, sensitive: true);
        ShowStatus(_settings.Current.Vault.ClearClipboardAfterCopy
            ? "Password copied. The clipboard clears in 30 seconds."
            : "Password copied.");
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_vault.IsUnlocked || _vault.Passwords is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Import passwords from Google",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _busy = true;
        try
        {
            var csv = await File.ReadAllTextAsync(dialog.FileName).ConfigureAwait(true);
            var parsed = PasswordCsvParser.Parse(csv);
            if (parsed.Error is { Length: > 0 } error)
            {
                ShowStatus(error, isError: true);
                return;
            }

            var imported = await _vault.Passwords.ImportAsync(parsed.Entries).ConfigureAwait(true);
            _vault.Touch();
            await RefreshListAsync().ConfigureAwait(true);

            var summary = $"Imported {imported} login{(imported == 1 ? string.Empty : "s")}.";
            if (parsed.Skipped > 0)
            {
                summary += $" Skipped {parsed.Skipped} row{(parsed.Skipped == 1 ? string.Empty : "s")}.";
            }

            if (parsed.Duplicates > 0)
            {
                summary += $" {parsed.Duplicates} duplicate{(parsed.Duplicates == 1 ? string.Empty : "s")} updated.";
            }

            ShowStatus(summary);
        }
        catch (Exception ex)
        {
            _log.Warn($"Importing passwords failed: {ex.Message}");
            ShowStatus("The CSV file could not be imported.", isError: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        _vault.Lock();
        ClearEditor();
        PasswordList.SelectedItem = null;
        _entries.Clear();
        StatusText.Text = string.Empty;
        UpdateLockUi();
    }

    // ----- Helpers -----

    private void ShowEditorError(string message)
    {
        EditorErrorText.Text = message;
        EditorErrorText.Visibility = Visibility.Visible;
    }

    private void HideEditorError()
    {
        EditorErrorText.Text = string.Empty;
        EditorErrorText.Visibility = Visibility.Collapsed;
    }

    private void ShowStatus(string message, bool isError = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = isError
            ? (Brush)FindResource("DangerBrush")
            : (Brush)FindResource("TextSecondaryBrush");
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
        _searchTimer.Stop();
        _searchTimer.Tick -= OnSearchTimerTick;
        _vault.LockStateChanged -= OnVaultLockStateChanged;
        SourceInitialized -= OnSourceInitialized;
        Closed -= OnClosed;

        if (_main.ActiveTab is { IsHomeVisible: false } tab)
        {
            tab.Session?.Focus();
        }
    }
}
