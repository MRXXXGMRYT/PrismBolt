using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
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
    private readonly AppPaths _paths;
    private readonly Dictionary<string, FontFamily> _customFonts = new(StringComparer.OrdinalIgnoreCase);
    private ResourceDictionary? _palette;
    private AppSettings? _lastSettings;
    private bool _disposed;

    public ThemeMode EffectiveTheme { get; private set; } = ThemeMode.Dark;

    public bool IsDark => EffectiveTheme == ThemeMode.Dark;

    public event EventHandler? ThemeChanged;

    public event EventHandler? FontsChanged;

    public IReadOnlyList<string> AvailableFonts =>
        BundledFonts.Keys.Concat(_customFonts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)).ToList();

    public ThemeService(Application application, AppPaths paths)
    {
        _application = application;
        _paths = paths;
        PruneFontCache();
        RescanCustomFonts(notify: false);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>
    /// Loads user-supplied font files from the data folder. Failures are ignored per file
    /// so one corrupt download cannot break the font list.
    /// </summary>
    public void RescanCustomFonts() => RescanCustomFonts(notify: true);

    private void RescanCustomFonts(bool notify)
    {
        _customFonts.Clear();
        try
        {
            if (!System.IO.Directory.Exists(_paths.FontsDirectory))
            {
                System.IO.Directory.CreateDirectory(_paths.FontsDirectory);
            }

            foreach (var path in System.IO.Directory.EnumerateFiles(_paths.FontsDirectory))
            {
                var extension = System.IO.Path.GetExtension(path);
                if (extension is not (".ttf" or ".otf" or ".ttc" or ".TTF" or ".OTF" or ".TTC"))
                {
                    continue;
                }

                try
                {
                    // WPF caches a font directory the first time it is read, so files
                    // added later are invisible to that directory and can make
                    // GlyphTypeface throw. Load each font from its own immutable
                    // content-addressed copy instead.
                    var cachedFontPath = CacheFontFile(path);
                    var glyph = new GlyphTypeface(new Uri(cachedFontPath, UriKind.Absolute));
                    var familyName = glyph.FamilyNames.Values.FirstOrDefault();
                    if (string.IsNullOrWhiteSpace(familyName))
                    {
                        familyName = System.IO.Path.GetFileNameWithoutExtension(path);
                    }

                    familyName = familyName.Trim();
                    if (familyName.Length == 0 || BundledFonts.ContainsKey(familyName))
                    {
                        continue;
                    }

                    var cacheDirectory = System.IO.Path.GetDirectoryName(cachedFontPath)!;
                    var baseUri = new Uri(cacheDirectory + System.IO.Path.DirectorySeparatorChar, UriKind.Absolute);
                    _customFonts[familyName] = new FontFamily(baseUri, $"./#{familyName}");
                }
                catch (Exception)
                {
                    // A font that cannot be read is simply not offered. WPF's font
                    // cache can throw internal exceptions (including
                    // NullReferenceException) for fonts it cannot parse, so one
                    // file must never abort the whole scan.
                }
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Font discovery is best-effort.
        }

        if (notify)
        {
            // Re-apply the current font so a deleted file falls back cleanly.
            if (_lastSettings is not null)
            {
                ApplyFont(_lastSettings.Fonts.UiFont);
            }

            FontsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Copies one font into a directory keyed by its content hash. WPF only reads a
    /// font directory once per process, so a stable per-font directory is the only
    /// way for fonts installed while PrismBolt is running to load immediately.
    /// </summary>
    private string CacheFontFile(string path)
    {
        System.IO.Directory.CreateDirectory(_paths.FontCacheDirectory);

        using var stream = System.IO.File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        var directory = System.IO.Path.Combine(_paths.FontCacheDirectory, hash);
        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        var target = System.IO.Path.Combine(directory, "font" + extension);

        if (System.IO.File.Exists(target)
            && new System.IO.FileInfo(target).Length == new System.IO.FileInfo(path).Length)
        {
            return target;
        }

        System.IO.Directory.CreateDirectory(directory);
        var temporary = target + ".tmp";
        System.IO.File.Copy(path, temporary, overwrite: true);
        System.IO.File.Move(temporary, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Removes font cache copies from earlier runs. Called at startup before any font
    /// is applied; fonts that still exist are copied again by the scan that follows.
    /// </summary>
    private void PruneFontCache()
    {
        try
        {
            if (!System.IO.Directory.Exists(_paths.FontCacheDirectory))
            {
                return;
            }

            foreach (var directory in System.IO.Directory.EnumerateDirectories(_paths.FontCacheDirectory))
            {
                try
                {
                    System.IO.Directory.Delete(directory, recursive: true);
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    // A locked cache entry is harmless; the scan reuses or bypasses it.
                }
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Font cache cleanup is best-effort.
        }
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
        FontFamily family;
        if (BundledFonts.TryGetValue(key, out var source))
        {
            family = new FontFamily(source);
        }
        else if (_customFonts.TryGetValue(key, out var custom))
        {
            family = custom;
        }
        else
        {
            family = new FontFamily(BundledFonts["Geist"]);
        }

        _application.Resources["UiFontFamily"] = family;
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
