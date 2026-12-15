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

    public TabSession? Session { get; set; }

    public NavigationTarget? InitialTarget { get; set; }

    [ObservableProperty]
    private int _number;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private bool _isActive;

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

            return string.IsNullOrWhiteSpace(HostLabel) ? "New tab" : HostLabel;
        }
    }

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

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(DisplayTitle));

    partial void OnUrlChanged(string value)
    {
        OnPropertyChanged(nameof(HostLabel));
        OnPropertyChanged(nameof(DisplayTitle));
    }

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
}
