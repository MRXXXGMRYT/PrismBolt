using System.Collections.Concurrent;
using System.IO;
using Microsoft.Web.WebView2.Core;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// Owns CoreWebView2Environment instances. Normal profiles keep a persistent user data
/// folder. Private sessions are leased per session key and their folder is wiped before
/// first use and after the last private tab releases it.
/// </summary>
public sealed class WebViewEnvironmentService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly ConcurrentDictionary<string, Lazy<Task<CoreWebView2Environment>>> _normalEnvironments =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CoreWebView2Environment> _privateEnvironments =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _privateLeases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> _pendingPrivateWipes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionGates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _leaseSync = new();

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
        if (isPrivate)
        {
            return await AcquirePrivateEnvironmentAsync(profileId, "shared").ConfigureAwait(true);
        }

        var key = $"normal:{profileId}";
        var lazy = _normalEnvironments.GetOrAdd(key, _ => new Lazy<Task<CoreWebView2Environment>>(
            () => CreateEnvironmentAsync(profileId, _paths.WebViewDataFolder(profileId), isPrivate: false),
            LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazy.Value.ConfigureAwait(true);
        }
        catch
        {
            _normalEnvironments.TryRemove(key, out _);
            throw;
        }
    }

    public async Task<CoreWebView2Environment> AcquirePrivateEnvironmentAsync(string profileId, string sessionKey)
    {
        var folder = _paths.PrivateWebViewDataFolder(profileId, sessionKey);
        var key = $"{profileId}\u001f{sessionKey}";
        lock (_leaseSync)
        {
            _privateLeases[key] = _privateLeases.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        Task? pendingWipe;
        lock (_leaseSync)
        {
            _pendingPrivateWipes.TryGetValue(key, out pendingWipe);
        }

        if (pendingWipe is not null)
        {
            await pendingWipe.ConfigureAwait(true);
        }

        var gate = _sessionGates.GetOrAdd(folder, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(true);
        try
        {
            lock (_leaseSync)
            {
                if (_privateEnvironments.TryGetValue(key, out var existing))
                {
                    return existing;
                }
            }

            await Task.Run(() => DeleteDirectoryWithRetry(folder)).ConfigureAwait(true);
            Directory.CreateDirectory(folder);
            var environment = await CreateEnvironmentAsync(profileId, folder, isPrivate: true).ConfigureAwait(true);
            lock (_leaseSync)
            {
                _privateEnvironments[key] = environment;
            }

            return environment;
        }
        catch
        {
            lock (_leaseSync)
            {
                if (_privateLeases.TryGetValue(key, out var remaining))
                {
                    if (remaining <= 1)
                    {
                        _privateLeases.Remove(key);
                    }
                    else
                    {
                        _privateLeases[key] = remaining - 1;
                    }
                }
            }

            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public void ReleasePrivateEnvironment(string profileId, string sessionKey)
    {
        var folder = _paths.PrivateWebViewDataFolder(profileId, sessionKey);
        var key = $"{profileId}\u001f{sessionKey}";
        var gate = _sessionGates.GetOrAdd(folder, _ => new SemaphoreSlim(1, 1));
        Task? wipeTask = null;
        lock (_leaseSync)
        {
            if (_privateLeases.TryGetValue(key, out var count))
            {
                if (count > 1)
                {
                    _privateLeases[key] = count - 1;
                }
                else
                {
                    _privateLeases.Remove(key);
                    _privateEnvironments.Remove(key);
                    wipeTask = Task.Run(async () =>
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            await DeleteDirectoryWithRetryAsync(folder).ConfigureAwait(false);
                            _log.Info($"Private session data wiped ({sessionKey})");
                        }
                        finally
                        {
                            gate.Release();
                            lock (_leaseSync)
                            {
                                if (_pendingPrivateWipes.TryGetValue(key, out var current) && current.IsCompleted)
                                {
                                    _pendingPrivateWipes.Remove(key);
                                }
                            }
                        }
                    });
                    _pendingPrivateWipes[key] = wipeTask;
                }
            }
        }
    }

    /// <summary>Removes any private data left behind by an unclean previous exit. Call once at startup.</summary>
    public void CleanupStalePrivateData()
    {
        try
        {
            if (Directory.Exists(_paths.PrivateWebViewRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(_paths.PrivateWebViewRoot))
                {
                    DeleteDirectoryWithRetry(dir);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Private data startup cleanup incomplete: {ex.Message}");
        }
    }

    public void ForgetProfile(string profileId)
    {
        _normalEnvironments.TryRemove($"normal:{profileId}", out _);
        lock (_leaseSync)
        {
            foreach (var key in _privateEnvironments.Keys.Where(k => k.StartsWith(profileId + "\u001f", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _privateEnvironments.Remove(key);
            }
        }
    }

    /// <summary>Drops cached environments so the next environment picks up changed options.</summary>
    public void InvalidateEnvironments()
    {
        _normalEnvironments.Clear();
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync(string profileId, string folder, bool isPrivate)
    {
        Directory.CreateDirectory(folder);
        var privacy = _settings.Current.Privacy;
        var options = new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = !isPrivate,
            EnableTrackingPrevention = privacy.PreventCrossSiteTracking,
            Language = "en-US",
            ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay,
        };

        var environment = await CoreWebView2Environment.CreateAsync(null, folder, options).ConfigureAwait(true);
        _log.Info($"WebView2 environment created for profile '{profileId}' (private={isPrivate}, trackingPrevention={privacy.PreventCrossSiteTracking})");
        return environment;
    }

    private static async Task DeleteDirectoryWithRetryAsync(string folder)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 19)
                {
                    return;
                }

                await Task.Delay(150).ConfigureAwait(false);
            }
        }
    }

    private static void DeleteDirectoryWithRetry(string folder)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 9)
                {
                    return;
                }

                Thread.Sleep(120);
            }
        }
    }

    public void Dispose()
    {
        _normalEnvironments.Clear();
        lock (_leaseSync)
        {
            _privateEnvironments.Clear();
            _privateLeases.Clear();
        }

        try
        {
            if (Directory.Exists(_paths.PrivateWebViewRoot))
            {
                DeleteDirectoryWithRetry(_paths.PrivateWebViewRoot);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Private data shutdown cleanup incomplete: {ex.Message}");
        }
    }
}
