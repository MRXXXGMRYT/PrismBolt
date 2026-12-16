using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;

namespace PrismBolt.App.Controls;

/// <summary>
/// Hosts the WebView2 instance for one tab. A tab's session survives while its host is
/// attached; closing the tab disposes the session centrally in MainViewModel.
/// </summary>
public partial class TabHost : UserControl
{
    private TabViewModel? _tab;
    private TabSession? _session;

    public TabHost()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Detach();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
        {
            Attach();
        }
    }

    private void Attach()
    {
        if (DataContext is not TabViewModel tab)
        {
            Detach();
            return;
        }

        if (ReferenceEquals(_tab, tab) && _session is not null)
        {
            EnsureViewAttached();
            UpdateWebViewVisibility();
            return;
        }

        Detach();
        _tab = tab;
        _tab.PropertyChanged += OnTabPropertyChanged;

        if (_tab.Session is null)
        {
            var session = new TabSession(_tab);
            _tab.Session = session;

            // A blank tab does not need a WebView until it navigates somewhere.
            if (_tab.InitialTarget is not null)
            {
                _ = session.EnsureInitializedAsync();
            }
        }

        _session = _tab.Session;
        EnsureViewAttached();
        UpdateWebViewVisibility();
    }

    private void Detach()
    {
        if (_tab is not null)
        {
            _tab.PropertyChanged -= OnTabPropertyChanged;
        }

        _tab = null;
        _session = null;
    }

    private void EnsureViewAttached()
    {
        if (_session is null)
        {
            return;
        }

        if (!ReferenceEquals(_session.View.Parent, WebViewHost))
        {
            if (_session.View.Parent is Panel parent)
            {
                parent.Children.Remove(_session.View);
            }

            WebViewHost.Children.Add(_session.View);
        }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.IsVisibleInPane):
            case nameof(TabViewModel.IsHomeVisible):
            case nameof(TabViewModel.HasError):
                UpdateWebViewVisibility();
                break;
        }
    }

    private void UpdateWebViewVisibility()
    {
        if (_tab is null || _session is null)
        {
            return;
        }

        // WebView2 is an HWND host, so WPF overlays cannot sit above it. Hide the
        // browser surface whenever the home surface or an error surface must show.
        var shouldShow = _tab.IsVisibleInPane && !_tab.IsHomeVisible && !_tab.HasError;
        _session.View.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
    }

    // Target this host's own tab rather than the active tab: in split view a failed
    // background pane must still retry or go home independently (see LOG8).
    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (_tab?.Session is { } session)
        {
            _ = session.RetryAsync();
        }
        else
        {
            _tab?.Owner.ReloadCommand.Execute(null);
        }
    }

    private void OnHomeClick(object sender, RoutedEventArgs e)
    {
        if (_tab?.Session is { } session)
        {
            session.GoHome();
        }
        else
        {
            _tab?.Owner.NavigateHomeCommand.Execute(null);
        }
    }
}
