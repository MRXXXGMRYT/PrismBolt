using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PrismBolt.App.Services;
using PrismBolt.App.ViewModels;
using PrismBolt.App.Views;
using PrismBolt.Core.Services;
using PrismBolt.Data;

namespace PrismBolt.App;

public partial class App : Application
{
    private FileLogger? _log;

    public static IServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            var paths = new AppPaths();
            paths.EnsureCreated();

            var services = new ServiceCollection();
            services.AddSingleton(paths);
            services.AddSingleton<FileLogger>();
            services.AddSingleton<ProfileService>();
            services.AddSingleton<SettingsService>();
            services.AddSingleton(_ => new ThemeService(this));
            services.AddSingleton(sp =>
            {
                var p = sp.GetRequiredService<AppPaths>();
                var profiles = sp.GetRequiredService<ProfileService>();
                return new BrowserDatabase(p.BrowserDatabaseFile(profiles.ActiveProfileId));
            });
            services.AddSingleton<HistoryRepository>();
            services.AddSingleton<ClosedTabRepository>();
            services.AddSingleton<WebViewEnvironmentService>();
            services.AddSingleton<FaviconCacheService>();
            services.AddSingleton<MainViewModel>();
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<SettingsWindow>();
            services.AddSingleton<MainWindow>();

            Services = services.BuildServiceProvider();
            _log = Services.GetRequiredService<FileLogger>();
            _log.Info($"PrismBolt starting (OS {Environment.OSVersion.VersionString}, build {WindowEffects.WindowsBuild})");

            // Theme palette is installed before any window is created so DynamicResource lookups
            // resolve to the active theme from the very first frame.
            var theme = Services.GetRequiredService<ThemeService>();
            var settings = Services.GetRequiredService<SettingsService>();
            theme.Apply(settings.Current);

            var window = Services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
            theme.NotifyMainWindowReady();

            var environments = Services.GetRequiredService<WebViewEnvironmentService>();
            var available = environments.IsRuntimeAvailable;
            _log.Info($"Main window shown; WebView2 runtime available: {available} ({environments.RuntimeVersion ?? "not found"})");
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

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        _log?.Info($"PrismBolt exiting (code {e.ApplicationExitCode})");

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
        _log?.Exception("Unhandled UI exception", e.Exception);
        e.Handled = true;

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
