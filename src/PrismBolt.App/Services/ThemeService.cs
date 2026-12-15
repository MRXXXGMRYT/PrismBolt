using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PrismBolt.Core.Models;
using ThemeMode = PrismBolt.Core.Models.ThemeMode;

namespace PrismBolt.App.Services;

/// <summary>
/// Applies dark/light/system palettes, accent color, and the UI font at runtime by
/// swapping a merged palette dictionary and refreshing dynamic-resource brushes.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string LightThemeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string FontResourcePrefix = "pack://application:,,,/PrismBolt;component/Assets/Fonts/";

    private static readonly Dictionary<string, string> BundledFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Geist"] = FontResourcePrefix + "geist/#Geist",
        ["Inter"] = FontResourcePrefix + "inter/#Inter",
        ["IBM Plex Serif"] = FontResourcePrefix + "ibm-plex-serif/#IBM Plex Serif",
        ["Minecraft"] = FontResourcePrefix + "minecraft/#Minecraft",
    };

    private readonly Application _application;
    private ResourceDictionary? _palette;
    private AppSettings? _lastSettings;
    private bool _disposed;

    public ThemeMode EffectiveTheme { get; private set; } = ThemeMode.Dark;

    public bool IsDark => EffectiveTheme == ThemeMode.Dark;

    public event EventHandler? ThemeChanged;

    public IReadOnlyList<string> AvailableFonts { get; } = ["Geist", "Inter", "IBM Plex Serif", "Minecraft"];

    public ThemeService(Application application)
    {
        _application = application;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void Apply(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _lastSettings = settings;

        var effective = ResolveTheme(settings.Appearance.Theme);
        EffectiveTheme = effective;

        var paletteUri = new Uri(
            $"pack://application:,,,/PrismBolt;component/Themes/{(effective == ThemeMode.Dark ? "Dark" : "Light")}.xaml",
            UriKind.Absolute);
        var palette = new ResourceDictionary { Source = paletteUri };
        var merged = _application.Resources.MergedDictionaries;
        if (_palette is null)
        {
            merged.Insert(0, palette);
        }
        else
        {
            var index = merged.IndexOf(_palette);
            if (index >= 0)
            {
                merged[index] = palette;
            }
            else
            {
                merged.Insert(0, palette);
            }
        }

        _palette = palette;

        ApplyAccent(settings.Appearance.AccentColor);
        ApplyFont(settings.Fonts.UiFont);

        if (_application.MainWindow is not null)
        {
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void NotifyMainWindowReady() => ThemeChanged?.Invoke(this, EventArgs.Empty);

    public ThemeMode ResolveTheme(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => ThemeMode.Light,
        ThemeMode.Dark => ThemeMode.Dark,
        _ => SystemPrefersLight() ? ThemeMode.Light : ThemeMode.Dark,
    };

    private void ApplyAccent(string? colorText)
    {
        var accent = ParseColor(colorText, Colors.White);
        var foreground = RelativeLuminance(accent) > 0.55 ? Color.FromRgb(0x0B, 0x0B, 0x0C) : Colors.White;

        SetBrush("AccentBrush", accent);
        SetBrush("AccentHoverBrush", AdjustBrightness(accent, RelativeLuminance(accent) > 0.55 ? -0.12 : 0.14));
        SetBrush("AccentForegroundBrush", foreground);
        SetBrush("AccentSubtleBrush", Color.FromArgb(0x33, accent.R, accent.G, accent.B));
        SetBrush("FocusRingBrush", Color.FromArgb(0x99, accent.R, accent.G, accent.B));
        SetBrush("AccentBorderBrush", Color.FromArgb(0x66, accent.R, accent.G, accent.B));
    }

    private void ApplyFont(string? fontName)
    {
        var key = string.IsNullOrWhiteSpace(fontName) ? "Geist" : fontName.Trim();
        if (!BundledFonts.TryGetValue(key, out var source))
        {
            source = BundledFonts["Geist"];
        }

        _application.Resources["UiFontFamily"] = new FontFamily(source);
    }

    private void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        _application.Resources[key] = brush;
    }

    public static Color ParseColor(string? text, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        try
        {
            if (ColorConverter.ConvertFromString(text.Trim()) is Color color)
            {
                return color;
            }
        }
        catch (FormatException)
        {
        }
        catch (NotSupportedException)
        {
        }

        return fallback;
    }

    private static Color AdjustBrightness(Color color, double delta)
    {
        static byte Shift(byte channel, double amount) =>
            (byte)Math.Clamp(Math.Round(channel + (amount * 255)), 0, 255);

        return Color.FromArgb(color.A, Shift(color.R, delta), Shift(color.G, delta), Shift(color.B, delta));
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linearize(byte value)
        {
            var s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(color.R)) + (0.7152 * Linearize(color.G)) + (0.0722 * Linearize(color.B));
    }

    private static bool SystemPrefersLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LightThemeKeyPath);
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        var settings = _lastSettings;
        if (settings is null || settings.Appearance.Theme != ThemeMode.System)
        {
            return;
        }

        _application.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _lastSettings?.Appearance.Theme == ThemeMode.System)
            {
                Apply(_lastSettings);
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
