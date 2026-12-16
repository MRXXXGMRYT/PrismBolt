using CommunityToolkit.Mvvm.ComponentModel;
using PrismBolt.App.Services;
using PrismBolt.Core.Services;
using System.Windows.Media;

namespace PrismBolt.App.ViewModels;

public sealed partial class TabViewModel : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();

    public MainViewModel Owner { get; }

    public bool IsPrivate { get; }

    public string SpaceId { get; set; } = "default";

    public TabSession? Session { get; set; }

    public NavigationTarget? InitialTarget { get; set; }

    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;

    public DateTimeOffset LastActiveAt { get; set; } = DateTimeOffset.UtcNow;

    [ObservableProperty]
    private int _number;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isSplit;

    [ObservableProperty]
    private bool _isVisibleInPane;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isHomeVisible = true;

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    [ObservableProperty]
    private ImageSource? _favicon;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _errorDetail;

    [ObservableProperty]
    private bool _isSleeping;

    [ObservableProperty]
    private bool _hasMedia;

    [ObservableProperty]
    private bool _isMediaPlaying;

    [ObservableProperty]
    private string _mediaTitle = string.Empty;

    [ObservableProperty]
    private string _mediaArtist = string.Empty;

    [ObservableProperty]
    private bool _isKeepAwake;

    [ObservableProperty]
    private bool _isBookmarked;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private long? _groupId;

    /// <summary>Requests blocked by the ad filter on the current page load.</summary>
    [ObservableProperty]
    private int _blockedCount;

    [ObservableProperty]
    private bool _isReaderMode;

    /// <summary>Set when this tab was sent through Google Translate; used by "Show original".</summary>
    [ObservableProperty]
    private string? _translatedFromUrl;

    /// <summary>Whether ad blocking currently applies to this page's origin.</summary>
    [ObservableProperty]
    private bool _isAdBlockActive = true;

    public string BlockedCountLabel => BlockedCount > 0
        ? BlockedCount > 999 ? "999+" : BlockedCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)
        : string.Empty;

    public bool HasBlockedRequests => BlockedCount > 0;

    public string SiteOrigin => PrismBolt.Core.Services.SiteOrigin.GetOrigin(Url);

    public string SiteHostLabel
    {
        get
        {
            var origin = SiteOrigin;
            return origin.Length > 0 && Uri.TryCreate(origin, UriKind.Absolute, out var uri) ? uri.Host : HostLabel;
        }
    }

    public bool IsTranslated => TranslatedFromUrl is not null && TranslateUrl.IsTranslated(Url);

    public bool CanUsePageTools => !IsHomeVisible && !HasError && !string.IsNullOrWhiteSpace(Url);

    public TabViewModel(MainViewModel owner, bool isPrivate = false)
    {
        Owner = owner;
        IsPrivate = isPrivate;
    }

    public void RequestNavigation(NavigationTarget target)
    {
        if (Session is { } session)
        {
            _ = session.NavigateAsync(target);
        }
        else
        {
            InitialTarget = target;
        }
    }

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Title))
            {
                return Title;
            }

            if (!string.IsNullOrWhiteSpace(HostLabel))
            {
                return HostLabel;
            }

            return IsPrivate ? "New private tab" : "New tab";
        }
    }

    public string MediaDisplayTitle =>
        !string.IsNullOrWhiteSpace(MediaTitle)
            ? MediaTitle
            : !string.IsNullOrWhiteSpace(Title) ? Title : HostLabel;

    public string MediaDisplayArtist =>
        !string.IsNullOrWhiteSpace(MediaArtist) ? MediaArtist : HostLabel;

    public bool IsPlayingMedia => HasMedia && IsMediaPlaying;

    public bool CanBookmark => !IsPrivate && !IsHomeVisible && !string.IsNullOrWhiteSpace(Url);

    public string HostLabel
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Url))
            {
                return string.Empty;
            }

            try
            {
                if (Uri.TryCreate(Url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
                {
                    return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
                }
            }
            catch
            {
            }

            return Url;
        }
    }

    partial void OnTitleChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(MediaDisplayTitle));
    }

    partial void OnUrlChanged(string value)
    {
        OnPropertyChanged(nameof(HostLabel));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(MediaDisplayTitle));
        OnPropertyChanged(nameof(MediaDisplayArtist));
        OnPropertyChanged(nameof(CanBookmark));
        OnPropertyChanged(nameof(SiteOrigin));
        OnPropertyChanged(nameof(SiteHostLabel));
        OnPropertyChanged(nameof(IsTranslated));
        OnPropertyChanged(nameof(CanUsePageTools));
    }

    partial void OnBlockedCountChanged(int value)
    {
        OnPropertyChanged(nameof(BlockedCountLabel));
        OnPropertyChanged(nameof(HasBlockedRequests));
    }

    partial void OnTranslatedFromUrlChanged(string? value) => OnPropertyChanged(nameof(IsTranslated));

    partial void OnIsHomeVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(CanBookmark));
        OnPropertyChanged(nameof(CanUsePageTools));
    }

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanUsePageTools));
    }

    partial void OnHasMediaChanged(bool value) => OnPropertyChanged(nameof(IsPlayingMedia));

    partial void OnIsMediaPlayingChanged(bool value) => OnPropertyChanged(nameof(IsPlayingMedia));

    partial void OnMediaTitleChanged(string value) => OnPropertyChanged(nameof(MediaDisplayTitle));

    partial void OnMediaArtistChanged(string value) => OnPropertyChanged(nameof(MediaDisplayArtist));

    partial void OnIsKeepAwakeChanged(bool value) => Owner?.OnTabKeepAwakeChanged();

    partial void OnIsSleepingChanged(bool value) => Owner?.OnTabSleepChanged(this);

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
}
