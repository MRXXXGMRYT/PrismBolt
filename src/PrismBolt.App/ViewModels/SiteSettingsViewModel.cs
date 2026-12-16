using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.ViewModels;

/// <summary>Editable copy of one origin's overrides for the site-settings window.</summary>
public sealed partial class SiteSettingsViewModel : ObservableObject
{
    private readonly SiteSettings _source;

    public SiteSettingsViewModel(SiteSettings source, bool globalAdBlockEnabled, bool isPrivate)
    {
        _source = source;
        IsPrivate = isPrivate;
        Origin = source.Origin;
        HostLabel = BuildHostLabel(source.Origin);
        ZoomPercent = Math.Clamp(source.ZoomFactor * 100, 50, 200);
        DarkMode = source.DarkMode;
        AdBlockEnabled = source.AdBlockEnabled;
        CustomCss = source.CustomCss;
        HiddenSelectors = source.HiddenSelectors;
        TranslateLanguage = source.TranslateLanguage;
        GlobalAdBlockEnabled = globalAdBlockEnabled;
    }

    public string Origin { get; }

    public string HostLabel { get; }

    public bool IsPrivate { get; }

    public bool GlobalAdBlockEnabled { get; }

    public bool HasSavedSettings =>
        ZoomPercent != 100
        || DarkMode
        || !AdBlockEnabled
        || !string.IsNullOrWhiteSpace(CustomCss)
        || !string.IsNullOrWhiteSpace(HiddenSelectors)
        || !string.IsNullOrWhiteSpace(TranslateLanguage);

    public ObservableCollection<SettingOption<string>> TranslateOptions { get; } =
    [
        new(string.Empty, "Don't translate"),
        .. TranslateUrl.Languages.Select(l => new SettingOption<string>(l.Code, l.Label)),
    ];

    [ObservableProperty]
    private double _zoomPercent = 100;

    [ObservableProperty]
    private bool _darkMode;

    [ObservableProperty]
    private bool _adBlockEnabled = true;

    [ObservableProperty]
    private string _customCss = string.Empty;

    [ObservableProperty]
    private string _hiddenSelectors = string.Empty;

    [ObservableProperty]
    private string _translateLanguage = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isStatusVisible;

    public string ZoomLabel => $"{ZoomPercent:0}%";

    partial void OnZoomPercentChanged(double value) => OnPropertyChanged(nameof(ZoomLabel));

    public SiteSettings ToModel() => new()
    {
        Origin = _source.Origin,
        ZoomFactor = Math.Clamp(ZoomPercent / 100, 0.5, 2.0),
        DarkMode = DarkMode,
        KeepAwake = _source.KeepAwake,
        AdBlockEnabled = AdBlockEnabled,
        CustomCss = CustomCss?.Trim() ?? string.Empty,
        HiddenSelectors = HiddenSelectors?.Trim() ?? string.Empty,
        TranslateLanguage = TranslateUrl.TryNormalizeLanguage(TranslateLanguage, out var language)
            ? language
            : string.Empty,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    public static string BuildHostLabel(string? origin)
    {
        if (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        }

        return string.IsNullOrWhiteSpace(origin) ? "This site" : origin;
    }
}
