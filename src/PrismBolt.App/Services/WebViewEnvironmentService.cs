using System.Collections.Concurrent;
using System.IO;
using Microsoft.Web.WebView2.Core;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// Owns CoreWebView2Environment instances. Each normal profile has its own user data
/// folder; private environments live under webview2/private and are never shared with
/// normal browsing data.
/// </summary>
public sealed class WebViewEnvironmentService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly ConcurrentDictionary<string, Lazy<Task<CoreWebView2Environment>>> _environments =
        new(StringComparer.OrdinalIgnoreCase);

    public string? RuntimeVersion { get; private set; }

    public bool IsRuntimeAvailable
    {
        get
        {
            try
            {
                RuntimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
                return !string.IsNullOrWhiteSpace(RuntimeVersion);
            }
            catch (Exception ex)
            {
                _log.Exception("WebView2 runtime probe failed", ex);
                return false;
            }
        }
    }

    public WebViewEnvironmentService(AppPaths paths, SettingsService settings, FileLogger log)
    {
        _paths = paths;
        _settings = settings;
        _log = log;
    }

    public async Task<CoreWebView2Environment> GetEnvironmentAsync(string profileId, bool isPrivate = false)
    {
        var key = isPrivate ? $"private:{profileId}" : $"normal:{profileId}";
        var lazy = _environments.GetOrAdd(key, _ => new Lazy<Task<CoreWebView2Environment>>(
            () => CreateEnvironmentAsync(profileId, isPrivate),
            LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazy.Value.ConfigureAwait(true);
        }
        catch
        {
            _environments.TryRemove(key, out _);
            throw;
        }
    }

    /// <summary>Drops cached environments so the next new tab picks up changed environment options.</summary>
    public void InvalidateEnvironments()
    {
        _environments.Clear();
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync(string profileId, bool isPrivate)
    {
        var folder = isPrivate
            ? _paths.PrivateWebViewDataFolder(profileId)
            : _paths.WebViewDataFolder(profileId);
        Directory.CreateDirectory(folder);

        var privacy = _settings.Current.Privacy;
        var options = new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = true,
            EnableTrackingPrevention = privacy.PreventCrossSiteTracking,
            Language = "en-US",
            ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay,
        };

        var environment = await CoreWebView2Environment.CreateAsync(null, folder, options).ConfigureAwait(true);
        _log.Info($"WebView2 environment created for profile '{profileId}' (private={isPrivate}, trackingPrevention={privacy.PreventCrossSiteTracking})");
        return environment;
    }

    public void Dispose()
    {
        _environments.Clear();
    }
}
