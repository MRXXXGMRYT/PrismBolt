using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using PrismBolt.Core.AdBlock;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

public sealed record AdBlockUpdateResult(bool Success, string Message, int NetworkRules, int CosmeticRules);

/// <summary>
/// Loads the bundled EasyList/EasyPrivacy copies into memory, refreshes them on demand,
/// and owns the filter engine shared by every tab. A missing or corrupt list never blocks
/// browsing: the service falls back to whatever it could parse.
/// </summary>
public sealed class AdBlockService : IDisposable
{
    public const string EasyListUrl = "https://easylist.to/easylist/easylist.txt";
    public const string EasyPrivacyUrl = "https://easylist.to/easylist/easyprivacy.txt";

    private const string EasyListFileName = "easylist.txt";
    private const string EasyPrivacyFileName = "easyprivacy.txt";

    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly FileLogger _log;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, bool> _siteOverrides = new(StringComparer.OrdinalIgnoreCase);

    private AdBlockEngine _engine = AdBlockEngine.Empty;
    private Task? _loadTask;
    private bool _disposed;

    public event EventHandler? EngineChanged;

    public AdBlockService(AppPaths paths, SettingsService settings, FileLogger log)
    {
        _paths = paths;
        _settings = settings;
        _log = log;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PrismBolt/1.0 (+local filter list updater)");
    }

    public string ListsDirectory => Path.Combine(_paths.DataRoot, "adblock");

    public static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "Assets", "AdBlock");

    public bool IsReady { get; private set; }

    public bool IsEnabled => _settings.Current.AdBlock.Enabled;

    public int NetworkRuleCount => _engine.NetworkRuleCount;

    public int CosmeticRuleCount => _engine.CosmeticRuleCount;

    public string LastError { get; private set; } = string.Empty;

    public string LastUpdatedLabel
    {
        get
        {
            var raw = _settings.Current.AdBlock.LastUpdateUtc;
            return DateTimeOffset.TryParse(raw, out var value)
                ? value.ToLocalTime().ToString("g")
                : "Bundled lists (not refreshed yet)";
        }
    }

    public Task EnsureLoadedAsync() => _loadTask ??= LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            Directory.CreateDirectory(ListsDirectory);
            var easyListPath = EnsureListFile(EasyListFileName);
            var easyPrivacyPath = EnsureListFile(EasyPrivacyFileName);
            if (easyListPath is null || easyPrivacyPath is null)
            {
                return;
            }

            var engine = await Task.Run(() =>
            {
                var easyList = File.ReadLines(easyListPath);
                var easyPrivacy = File.ReadLines(easyPrivacyPath);
                return AdBlockEngine.Build(easyList, easyPrivacy, message => _log.Info(message));
            }).ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            _engine = engine;
            IsReady = true;
            LastError = string.Empty;
            EngineChanged?.Invoke(this, EventArgs.Empty);
            _log.Info($"Ad-block lists loaded ({engine.NetworkRuleCount} network, {engine.CosmeticRuleCount} cosmetic rules)");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _log.Warn($"Ad-block list load failed: {ex.Message}");
        }
    }

    private string? EnsureListFile(string fileName)
    {
        var target = Path.Combine(ListsDirectory, fileName);
        try
        {
            var info = new FileInfo(target);
            if (info.Exists && info.Length > 64 * 1024)
            {
                return target;
            }

            var bundled = Path.Combine(BundledDirectory, fileName);
            if (!File.Exists(bundled))
            {
                LastError = $"Bundled {fileName} is missing.";
                _log.Warn($"Ad-block bundled list missing: {bundled}");
                return null;
            }

            File.Copy(bundled, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall back to reading the bundled copy directly.
            var bundled = Path.Combine(BundledDirectory, fileName);
            if (File.Exists(bundled))
            {
                _log.Warn($"Ad-block list could not be staged in the data folder ({ex.Message}); using the bundled copy.");
                return bundled;
            }

            LastError = ex.Message;
            return null;
        }
    }

    public bool ShouldBlock(Uri requestUri, Uri? documentUri, AdBlockResourceType type) =>
        IsEnabled && _engine.ShouldBlock(requestUri, documentUri, type);

    /// <summary>
    /// Synchronous per-origin answer used while requests are already streaming, so a site
    /// that was disabled in the past stays disabled from the first request after launch.
    /// </summary>
    public bool IsEnabledForOrigin(string? origin) =>
        IsEnabled
        && (string.IsNullOrEmpty(origin)
            || !_siteOverrides.TryGetValue(origin, out var enabled)
            || enabled);

    public void SetSiteOverride(string? origin, bool enabled)
    {
        if (string.IsNullOrEmpty(origin))
        {
            return;
        }

        if (enabled)
        {
            _siteOverrides.TryRemove(origin, out _);
        }
        else
        {
            _siteOverrides[origin] = false;
        }
    }

    public void ClearSiteOverride(string? origin)
    {
        if (!string.IsNullOrEmpty(origin))
        {
            _siteOverrides.TryRemove(origin, out _);
        }
    }

    public void ReplaceSiteOverrides(IEnumerable<SiteSettings> settings)
    {
        _siteOverrides.Clear();
        foreach (var site in settings)
        {
            if (!site.AdBlockEnabled && !string.IsNullOrEmpty(site.Origin))
            {
                _siteOverrides[site.Origin] = false;
            }
        }
    }

    public string BuildCosmeticCss(string? host) =>
        IsEnabled ? _engine.BuildCosmeticCss(host) : string.Empty;

    public async Task<AdBlockUpdateResult> UpdateListsAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(true))
        {
            return new AdBlockUpdateResult(false, "A filter-list update is already running.", NetworkRuleCount, CosmeticRuleCount);
        }

        try
        {
            Directory.CreateDirectory(ListsDirectory);
            var easyListPath = await DownloadAsync(EasyListUrl, EasyListFileName, cancellationToken).ConfigureAwait(true);
            if (easyListPath is null)
            {
                return new AdBlockUpdateResult(false, "EasyList could not be downloaded.", NetworkRuleCount, CosmeticRuleCount);
            }

            var easyPrivacyPath = await DownloadAsync(EasyPrivacyUrl, EasyPrivacyFileName, cancellationToken).ConfigureAwait(true);
            if (easyPrivacyPath is null)
            {
                return new AdBlockUpdateResult(false, "EasyPrivacy could not be downloaded.", NetworkRuleCount, CosmeticRuleCount);
            }

            var engine = await Task.Run(() =>
            {
                return AdBlockEngine.Build(
                    File.ReadLines(easyListPath),
                    File.ReadLines(easyPrivacyPath),
                    message => _log.Info(message));
            }, cancellationToken).ConfigureAwait(true);

            if (_disposed)
            {
                return new AdBlockUpdateResult(false, "The application is closing.", NetworkRuleCount, CosmeticRuleCount);
            }

            _engine = engine;
            IsReady = true;
            LastError = string.Empty;
            _settings.Current.AdBlock.LastUpdateUtc = DateTimeOffset.UtcNow.ToString("O");
            _settings.Save(_settings.Current);
            EngineChanged?.Invoke(this, EventArgs.Empty);
            _log.Info($"Ad-block lists updated ({engine.NetworkRuleCount} network, {engine.CosmeticRuleCount} cosmetic rules)");
            return new AdBlockUpdateResult(
                true,
                $"Filter lists updated ({engine.NetworkRuleCount:N0} network rules).",
                engine.NetworkRuleCount,
                engine.CosmeticRuleCount);
        }
        catch (OperationCanceledException)
        {
            return new AdBlockUpdateResult(false, "The filter-list update was cancelled.", NetworkRuleCount, CosmeticRuleCount);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _log.Warn($"Ad-block list update failed: {ex.Message}");
            return new AdBlockUpdateResult(false, $"Filter lists could not be updated: {ex.Message}", NetworkRuleCount, CosmeticRuleCount);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> DownloadAsync(string url, string fileName, CancellationToken cancellationToken)
    {
        var target = Path.Combine(ListsDirectory, fileName);
        var temporary = target + ".download";

        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(true);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(true))
            await using (var output = File.Create(temporary))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(true);
            }

            var info = new FileInfo(temporary);
            if (info.Length < 64 * 1024 || !LooksLikeFilterList(temporary))
            {
                File.Delete(temporary);
                _log.Warn($"Downloaded {fileName} did not look like a filter list; keeping the previous copy.");
                return null;
            }

            File.Move(temporary, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Downloading {fileName} failed: {ex.Message}");
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (IOException)
            {
            }

            return null;
        }
    }

    private static bool LooksLikeFilterList(string path)
    {
        try
        {
            foreach (var line in File.ReadLines(path).Take(20))
            {
                if (line.Contains("Adblock Plus", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith('[')
                    || line.StartsWith('!'))
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _http.Dispose();
        _gate.Dispose();
    }
}
