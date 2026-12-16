using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.App.Views;
using PrismBolt.Core.Services;

namespace PrismBolt.App;

public partial class App : Application
{
    private readonly List<IReadOnlyList<string>> _pendingArguments = new();

    private FileLogger? _log;
    private SingleInstanceService? _singleInstance;
    private MainWindow? _main;
    private bool _mainReady;
    private EventHandler? _processExitHandler;
    private int _uiErrorCount;
    private int _uiErrorDialogCount;
    private bool _uiErrorDialogScheduled;

    public static IServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // OnExit does not run when the message loop is torn down by other paths, so this
        // signal distinguishes a clean process exit from a hard termination in the log.
        _processExitHandler = (_, _) => _log?.Info("Process exit signal received");
        AppDomain.CurrentDomain.ProcessExit += _processExitHandler;

        AppPaths paths;
        try
        {
            paths = new AppPaths();
            paths.EnsureCreated();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"PrismBolt could not prepare its data folder.\n\n{ex.Message}",
                "PrismBolt",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // The single-instance gate runs before any database or WebView2 environment is created.
        // A second launch forwards its arguments to the primary process and exits immediately.
        _singleInstance = new SingleInstanceService(paths.DataRoot);
        if (!_singleInstance.TryAcquirePrimary())
        {
            try
            {
                if (e.Args.Length > 0)
                {
                    // The send must finish before this process exits; the pipe write is async,
                    // and Shutdown() would otherwise tear the client down mid-connect.
                    SingleInstanceService.SendArgumentsAsync(paths.DataRoot, e.Args)
                        .GetAwaiter()
                        .GetResult();
                }
            }
            finally
            {
                _singleInstance.Dispose();
                _singleInstance = null;
            }

            Shutdown(0);
            return;
        }

        _singleInstance.ArgumentsReceived += OnArgumentsReceived;

        try
        {
            var services = new ServiceCollection();
            services.AddSingleton(paths);
            services.AddSingleton<FileLogger>();
            services.AddSingleton<ProfileService>();
            services.AddSingleton<SettingsService>();
            services.AddSingleton<ProfileDataService>();
            services.AddSingleton(sp => new ThemeService(this, sp.GetRequiredService<AppPaths>()));
            services.AddSingleton<WebViewEnvironmentService>();
            services.AddSingleton<FaviconCacheService>();
            services.AddSingleton<LiveFeedService>();
            services.AddSingleton<PowerKeepAwakeService>();
            services.AddSingleton<AdBlockService>();
            services.AddSingleton<VaultService>();
            services.AddSingleton<UserscriptService>();
            services.AddSingleton<SyncService>();
            services.AddSingleton<McpBridgeService>();
            services.AddSingleton<MainViewModel>();
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<SettingsWindow>();
            services.AddTransient<CompactWindow>();
            services.AddSingleton<MainWindow>();

            Services = services.BuildServiceProvider();
            _log = Services.GetRequiredService<FileLogger>();
            _log.Info($"PrismBolt starting (OS {Environment.OSVersion.VersionString}, build {Environment.OSVersion.Version.Build})");

            // Per-site ad-block overrides must be queryable synchronously from the first
            // request, so they are primed before any tab can navigate.
            var profileData = Services.GetRequiredService<ProfileDataService>();
            var adBlock = Services.GetRequiredService<AdBlockService>();
            try
            {
                adBlock.ReplaceSiteOverrides(profileData.SiteSettings.ListAsync().GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                _log.Warn($"Per-site ad-block overrides could not be loaded: {ex.Message}");
            }

            profileData.ProfileSwitched += (_, _) => _ = ReloadSiteOverridesAsync(profileData, adBlock);

            // Theme palette is installed before any window is created so DynamicResource lookups
            // resolve to the active theme from the very first frame.
            var theme = Services.GetRequiredService<ThemeService>();
            var settings = Services.GetRequiredService<SettingsService>();
            theme.Apply(settings.Current);

            // Remove private-session leftovers from a previous run before tabs can open.
            var environments = Services.GetRequiredService<WebViewEnvironmentService>();
            environments.CleanupStalePrivateData();

            var window = Services.GetRequiredService<MainWindow>();
            _main = window;
            MainWindow = window;
            window.Show();
            _mainReady = true;

            // The sync engine and MCP bridge operate on live UI state; wire them to the
            // view model after the main window (and its profile data) exist.
            var mainViewModel = Services.GetRequiredService<MainViewModel>();
            Services.GetRequiredService<SyncService>().Attach(mainViewModel);
            var mcpBridge = Services.GetRequiredService<McpBridgeService>();
            mcpBridge.Attach(mainViewModel);
            mcpBridge.ApplySettings();

            if (e.Args.Length > 0)
            {
                _ = window.HandleForwardedArguments(e.Args);
            }

            FlushPendingArguments();

            var available = environments.IsRuntimeAvailable;
            _log.Info($"Main window shown; WebView2 runtime available: {available} ({environments.RuntimeVersion ?? "not found"})");

            // Page-tool assets load in the background; browsing does not wait for them.
            _ = Services.GetRequiredService<AdBlockService>().EnsureLoadedAsync();
            _ = Services.GetRequiredService<UserscriptService>().ReloadAsync();
        }
        catch (Exception ex)
        {
            _log?.Exception("Fatal startup error", ex);
            MessageBox.Show(
                $"PrismBolt could not start.\n\n{ex.Message}\n\nDetails were written to the local log.",
                "PrismBolt",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task ReloadSiteOverridesAsync(ProfileDataService data, AdBlockService adBlock)
    {
        try
        {
            var settings = await data.SiteSettings.ListAsync().ConfigureAwait(true);
            adBlock.ReplaceSiteOverrides(settings);
        }
        catch (Exception ex)
        {
            _log?.Warn($"Per-site ad-block overrides could not be reloaded: {ex.Message}");
        }
    }

    private void OnArgumentsReceived(object? sender, IReadOnlyList<string> args) =>
        Dispatcher.BeginInvoke(new Action(() => DispatchArguments(args)));

    private void DispatchArguments(IReadOnlyList<string> args)
    {
        if (_mainReady && _main is not null)
        {
            _ = _main.HandleForwardedArguments(args);
            return;
        }

        _pendingArguments.Add(args);
    }

    private void FlushPendingArguments()
    {
        if (!_mainReady || _main is null || _pendingArguments.Count == 0)
        {
            return;
        }

        foreach (var args in _pendingArguments)
        {
            _ = _main.HandleForwardedArguments(args);
        }

        _pendingArguments.Clear();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        if (_processExitHandler is not null)
        {
            AppDomain.CurrentDomain.ProcessExit -= _processExitHandler;
            _processExitHandler = null;
        }

        _log?.Info($"PrismBolt exiting (code {e.ApplicationExitCode})");

        if (_singleInstance is not null)
        {
            _singleInstance.ArgumentsReceived -= OnArgumentsReceived;
            _singleInstance.Dispose();
            _singleInstance = null;
        }

        if (Services is IDisposable disposable)
        {
            try
            {
                disposable.Dispose();
            }
            catch (Exception ex)
            {
                _log?.Exception("Error during shutdown", ex);
            }
        }

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // A synchronous modal here re-enters the dispatcher while layout is still failing,
        // which can nest dialogs and end in a stack overflow. Defer and cap the reporting.
        e.Handled = true;
        _uiErrorCount++;
        if (_uiErrorCount <= 10 || _uiErrorCount % 100 == 0)
        {
            _log?.Exception($"Unhandled UI exception #{_uiErrorCount}", e.Exception);
        }

        if (_uiErrorDialogScheduled || _uiErrorDialogCount >= 3)
        {
            return;
        }

        _uiErrorDialogScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            _uiErrorDialogScheduled = false;
            _uiErrorDialogCount++;
            try
            {
                MessageBox.Show(
                    $"Something went wrong in the interface, but PrismBolt is still running.\n\n{e.Exception.Message}\n\nDetails were written to the local log.",
                    "PrismBolt",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch
            {
                // Never let error reporting crash the app.
            }
        }));
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            _log?.Exception("Unhandled domain exception", exception);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _log?.Exception("Unobserved task exception", e.Exception);
        e.SetObserved();
    }
}
