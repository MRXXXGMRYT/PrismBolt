using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using PrismBolt.Core.AdBlock;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

public sealed class LoginCapturedEventArgs : EventArgs
{
    public LoginCapturedEventArgs(string origin, string url, string username, string password)
    {
        Origin = origin;
        Url = url;
        Username = username;
        Password = password;
    }

    public string Origin { get; }
    public string Url { get; }
    public string Username { get; }
    public string Password { get; }
}

/// <summary>
/// M3 page tools layered on the tab's WebView2: ad filtering, per-site CSS/zoom/darkening,
/// element hiding, reading mode, Markdown rendering, screenshots, link preview requests,
/// password fill/save detection, and userscript injection.
/// </summary>
public sealed partial class TabSession
{
    public bool IsPrivateTab => _isPrivate;

    public CoreWebView2Profile? BrowserProfile => _core?.Profile;
    private static readonly HttpClient MarkdownClient = CreateMarkdownClient();
    private static readonly Lazy<string?> ReadabilitySource = new(LoadReadabilitySource);

    private readonly AdBlockService _adBlock;
    private readonly UserscriptService _userscripts;

    private SiteSettings? _siteSettings;
    private TaskCompletionSource<string?>? _elementPick;
    private string? _pageToolsScriptId;
    private string? _userscriptScriptId;
    private string _lastFilledUsername = string.Empty;
    private DateTimeOffset _lastFillAt;
    private readonly HashSet<string> _promptedLogins = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? SiteSettingsChanged;

    public event EventHandler<LoginCapturedEventArgs>? LoginCaptured;

    public event EventHandler<string>? LinkPeekRequested;

    public SiteSettings? CurrentSiteSettings => _siteSettings;

    public bool IsAdBlockActiveForSite =>
        _adBlock.IsEnabled && IsSiteAdBlockEnabled(GetCurrentSiteOrigin());

    public string CurrentSiteOrigin => GetCurrentSiteOrigin();

    private bool IsSiteAdBlockEnabled(string origin)
    {
        if (_siteSettings is not null
            && string.Equals(_siteSettings.Origin, origin, StringComparison.OrdinalIgnoreCase))
        {
            return _siteSettings.AdBlockEnabled;
        }

        // Private tabs must not read persisted per-site overrides from normal browsing.
        return _isPrivate || _adBlock.IsEnabledForOrigin(origin);
    }

    private static HttpClient CreateMarkdownClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PrismBolt/1.0 MarkdownViewer");
        return client;
    }

    private static string? LoadReadabilitySource()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Readability", "Readability.js");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private string GetCurrentSiteOrigin()
    {
        var source = _core is not null && IsWebUrl(_core.Source) ? _core.Source : _tab.Url;
        return SiteOrigin.GetOrigin(source);
    }

    // ----- Ad blocking -----

    private void HandleWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_disposed || _core is null)
        {
            return;
        }

        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        if (e.ResourceContext == CoreWebView2WebResourceContext.Document
            && MarkdownRenderer.LooksLikeMarkdownUrl(uri.AbsoluteUri))
        {
            _ = InterceptMarkdownDocumentAsync(e, uri);
            return;
        }

        if (!_adBlock.IsReady || !_adBlock.IsEnabled)
        {
            return;
        }

        var documentOrigin = SiteOrigin.GetOrigin(_currentNavigationUri ?? _core.Source);
        if (!IsSiteAdBlockEnabled(documentOrigin))
        {
            return;
        }

        Uri? documentUri = Uri.TryCreate(_currentNavigationUri ?? _core.Source, UriKind.Absolute, out var doc)
            ? doc
            : null;

        if (!_adBlock.ShouldBlock(uri, documentUri, MapResourceType(e.ResourceContext)))
        {
            return;
        }

        e.Response = _core.Environment.CreateWebResourceResponse(
            null,
            403,
            "Blocked by PrismBolt",
            "Content-Type: text/plain");
        _tab.BlockedCount++;
    }

    private static AdBlockResourceType MapResourceType(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Document => AdBlockResourceType.Document,
        CoreWebView2WebResourceContext.Stylesheet => AdBlockResourceType.Stylesheet,
        CoreWebView2WebResourceContext.Image => AdBlockResourceType.Image,
        CoreWebView2WebResourceContext.Media => AdBlockResourceType.Media,
        CoreWebView2WebResourceContext.Font => AdBlockResourceType.Font,
        CoreWebView2WebResourceContext.Script => AdBlockResourceType.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest => AdBlockResourceType.Xhr,
        CoreWebView2WebResourceContext.Fetch => AdBlockResourceType.Xhr,
        CoreWebView2WebResourceContext.Websocket => AdBlockResourceType.Websocket,
        CoreWebView2WebResourceContext.Ping => AdBlockResourceType.Ping,
        _ => AdBlockResourceType.Other,
    };

    private void OnAdBlockEngineChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _tab.IsAdBlockActive = IsAdBlockActiveForSite;
        _ = ApplySiteCustomizationsAsync();
    }

    // ----- Per-site settings -----

    public SiteSettings GetOrCreateSiteSettings()
    {
        var origin = GetCurrentSiteOrigin();
        if (_siteSettings is not null
            && string.Equals(_siteSettings.Origin, origin, StringComparison.OrdinalIgnoreCase))
        {
            return _siteSettings;
        }

        _siteSettings = new SiteSettings { Origin = origin };
        return _siteSettings;
    }

    public async Task<SiteSettings?> LoadSiteSettingsAsync(bool force = false)
    {
        var origin = GetCurrentSiteOrigin();
        if (string.IsNullOrEmpty(origin))
        {
            return null;
        }

        if (!force
            && _siteSettings is not null
            && string.Equals(_siteSettings.Origin, origin, StringComparison.OrdinalIgnoreCase))
        {
            return _siteSettings;
        }

        SiteSettings settings;
        if (_isPrivate)
        {
            // Per-site rules for a private tab live only in memory so nothing survives the tab.
            settings = new SiteSettings { Origin = origin };
        }
        else
        {
            try
            {
                settings = await _data.SiteSettings.GetAsync(origin).ConfigureAwait(true)
                    ?? new SiteSettings { Origin = origin };
            }
            catch (Exception ex)
            {
                _log.Warn($"Site settings load failed for '{origin}': {ex.Message}");
                settings = new SiteSettings { Origin = origin };
            }
        }

        if (_disposed
            || !string.Equals(GetCurrentSiteOrigin(), origin, StringComparison.OrdinalIgnoreCase))
        {
            return settings;
        }

        _siteSettings = settings;
        if (!_isPrivate)
        {
            _adBlock.SetSiteOverride(origin, settings.AdBlockEnabled);
        }

        _tab.IsAdBlockActive = _adBlock.IsEnabled && settings.AdBlockEnabled;
        return settings;
    }

    public async Task SaveSiteSettingsAsync(SiteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var origin = GetCurrentSiteOrigin();
        if (string.IsNullOrEmpty(origin))
        {
            return;
        }

        settings.Origin = origin;
        if (!_isPrivate)
        {
            try
            {
                await _data.SiteSettings.SaveAsync(settings).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _log.Warn($"Site settings save failed for '{origin}': {ex.Message}");
                return;
            }
        }

        _siteSettings = settings;
        if (!_isPrivate)
        {
            _adBlock.SetSiteOverride(origin, settings.AdBlockEnabled);
        }

        _tab.IsAdBlockActive = _adBlock.IsEnabled && settings.AdBlockEnabled;
        await ApplySiteCustomizationsAsync(settings).ConfigureAwait(true);
        SiteSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ClearSiteSettingsAsync()
    {
        var origin = GetCurrentSiteOrigin();
        if (!_isPrivate && !string.IsNullOrEmpty(origin))
        {
            try
            {
                await _data.SiteSettings.DeleteAsync(origin).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _log.Warn($"Site settings delete failed for '{origin}': {ex.Message}");
            }
        }

        _siteSettings = new SiteSettings { Origin = origin };
        if (!_isPrivate)
        {
            _adBlock.ClearSiteOverride(origin);
        }

        _tab.IsAdBlockActive = _adBlock.IsEnabled;
        await ApplySiteCustomizationsAsync(_siteSettings).ConfigureAwait(true);
        SiteSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ApplySiteCustomizationsAsync()
    {
        var settings = await LoadSiteSettingsAsync().ConfigureAwait(true);
        await ApplySiteCustomizationsAsync(settings).ConfigureAwait(true);
    }

    private async Task ApplySiteCustomizationsAsync(SiteSettings? settings)
    {
        if (_disposed || _core is null || settings is null || _tab.IsHomeVisible)
        {
            return;
        }

        try
        {
            var zoom = Math.Clamp(settings.ZoomFactor, 0.25, 5.0);
            if (Math.Abs(View.ZoomFactor - zoom) > 0.001)
            {
                View.ZoomFactor = zoom;
            }

            var css = BuildSiteCss(settings);
            await _core.ExecuteScriptAsync(PageScripts.BuildSiteStyle(css)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Warn($"Applying site customizations failed: {ex.Message}");
        }
    }

    private string BuildSiteCss(SiteSettings settings)
    {
        var builder = new StringBuilder();

        if (settings.DarkMode)
        {
            builder.Append("""
                html{filter:invert(1) hue-rotate(180deg) !important;background:#111114 !important;}
                img,video,picture,canvas,svg,iframe{filter:invert(1) hue-rotate(180deg) !important;}
                """ + "\n");
        }

        if (_adBlock.IsEnabled && settings.AdBlockEnabled)
        {
            var host = GetCurrentSiteOrigin();
            if (Uri.TryCreate(host, UriKind.Absolute, out var uri))
            {
                var cosmetic = _adBlock.BuildCosmeticCss(uri.Host);
                if (cosmetic.Length > 0)
                {
                    builder.Append(cosmetic).Append('\n');
                }
            }
        }

        foreach (var selector in SplitSelectors(settings.HiddenSelectors))
        {
            builder.Append(selector).Append("{display:none !important;}\n");
        }

        if (!string.IsNullOrWhiteSpace(settings.CustomCss))
        {
            builder.Append(settings.CustomCss).Append('\n');
        }

        return builder.ToString();
    }

    private static IEnumerable<string> SplitSelectors(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield break;
        }

        foreach (var part in raw.Split(','))
        {
            var selector = part.Trim();
            if (selector.Length == 0 || selector.Length > 400)
            {
                continue;
            }

            // A selector is placed directly in a style sheet. Braces, angle brackets, or
            // at-rules would let it escape into arbitrary CSS, so they are rejected.
            if (selector.Contains('{') || selector.Contains('}') || selector.Contains('<')
                || selector.Contains('@') || selector.Contains(';'))
            {
                continue;
            }

            yield return selector;
        }
    }

    public async Task<string?> PickElementAsync()
    {
        if (_core is null || _tab.IsHomeVisible || _elementPick is not null)
        {
            return null;
        }

        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _elementPick = completion;
        try
        {
            await _core.ExecuteScriptAsync(PageScripts.Picker).ConfigureAwait(true);
            var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromMinutes(2))).ConfigureAwait(true);
            return finished == completion.Task ? await completion.Task.ConfigureAwait(true) : null;
        }
        catch (Exception ex)
        {
            _log.Warn($"Element picker failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (ReferenceEquals(_elementPick, completion))
            {
                _elementPick = null;
            }
        }
    }

    // ----- Reading mode / Markdown -----

    public async Task<bool> ToggleReaderModeAsync()
    {
        if (_core is null || _tab.IsHomeVisible || _tab.HasError || _disposed)
        {
            return false;
        }

        if (_tab.IsReaderMode)
        {
            _tab.IsReaderMode = false;
            _core.Reload();
            return false;
        }

        var readability = ReadabilitySource.Value;
        if (string.IsNullOrEmpty(readability))
        {
            _log.Warn("Reading mode is unavailable because Readability.js was not found.");
            return false;
        }

        try
        {
            await _core.ExecuteScriptAsync(readability).ConfigureAwait(true);
            var dark = _settings.Current.Appearance.Theme != ThemeMode.Light;
            var raw = await _core.ExecuteScriptAsync(PageScripts.BuildReaderExtraction(dark)).ConfigureAwait(true);
            if (!ReadOk(raw))
            {
                return false;
            }

            _tab.IsReaderMode = true;
            ResetMediaState();
            await ReinstallDocumentScriptsAsync().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Reading mode failed: {ex.Message}");
            return false;
        }
    }

    private static bool ReadOk(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                using var inner = JsonDocument.Parse(root.GetString() ?? "{}");
                return inner.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
            }

            return root.TryGetProperty("ok", out var direct) && direct.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task ReinstallDocumentScriptsAsync()
    {
        await InstallAcceleratorScriptAsync(executeInCurrentDocument: true).ConfigureAwait(true);
        await InstallMediaScriptAsync(executeInCurrentDocument: true).ConfigureAwait(true);
        await InstallPageToolsScriptAsync(executeInCurrentDocument: true).ConfigureAwait(true);
        await ApplyUserscriptsAsync(executeInCurrentDocument: true).ConfigureAwait(true);
    }

    private async Task InterceptMarkdownDocumentAsync(CoreWebView2WebResourceRequestedEventArgs e, Uri uri)
    {
        var deferral = e.GetDeferral();
        try
        {
            // This continuation must stay on the UI thread: CoreWebView2 members, including
            // Environment used to build the synthetic response, are apartment-bound.
            using var response = await MarkdownClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (MarkdownRenderer.LooksLikeMarkdownContentType(mediaType)
                || string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                // Markdown content serves as text/markdown or text/plain; anything declared
                // as HTML is a real page and must render normally.
                if (!MarkdownRenderer.LooksLikeMarkdownContentType(mediaType))
                {
                    return;
                }
            }

            if (response.Content.Headers.ContentLength is > 6_000_000)
            {
                return;
            }

            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            if (text.Length > 6_000_000)
            {
                return;
            }

            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var name = Path.GetFileName(uri.AbsolutePath);
            var title = string.IsNullOrWhiteSpace(name) ? uri.Host : name;
            var dark = _settings.Current.Appearance.Theme != ThemeMode.Light;
            var html = MarkdownRenderer.RenderDocument(text, title, dark, uri.AbsoluteUri);
            var bytes = Encoding.UTF8.GetBytes(html);
            e.Response = _core!.Environment.CreateWebResourceResponse(
                new MemoryStream(bytes),
                200,
                "OK",
                "Content-Type: text/html; charset=utf-8");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            _log.Warn($"Markdown rendering fell back to the network for '{uri}': {ex.Message}");
        }
        catch (Exception ex)
        {
            _log.Exception($"Markdown rendering failed for '{uri}'", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ----- Captures -----

    public async Task<string?> CaptureScreenshotAsync(bool fullPage)
    {
        if (_core is null || _tab.IsHomeVisible || _tab.HasError || _disposed)
        {
            return null;
        }

        try
        {
            string json;
            if (fullPage)
            {
                var metricsRaw = await _core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}").ConfigureAwait(true);
                var (width, height) = ReadLayoutSize(metricsRaw);
                if (width <= 0 || height <= 0)
                {
                    return null;
                }

                width = Math.Clamp(width, 1, 10000);
                height = Math.Clamp(height, 1, 16000);
                var payload = JsonSerializer.Serialize(new
                {
                    format = "png",
                    fromSurface = true,
                    captureBeyondViewport = true,
                    clip = new { x = 0, y = 0, width, height, scale = 1 },
                });
                json = await _core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", payload).ConfigureAwait(true);
            }
            else
            {
                json = await _core.CallDevToolsProtocolMethodAsync(
                    "Page.captureScreenshot",
                    "{\"format\":\"png\",\"fromSurface\":true}").ConfigureAwait(true);
            }

            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var bytes = Convert.FromBase64String(data.GetString() ?? string.Empty);
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "PrismBolt",
                "Captures");
            Directory.CreateDirectory(folder);
            var host = GetCurrentSiteOrigin();
            var label = Uri.TryCreate(host, UriKind.Absolute, out var hostUri) ? hostUri.Host : "page";
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                label = label.Replace(invalid, '-');
            }

            var fileName = $"{label}-{DateTime.Now:yyyyMMdd-HHmmss}-{(fullPage ? "full" : "viewport")}.png";
            var path = Path.Combine(folder, fileName);
            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(true);
            _log.Info($"Captured {(fullPage ? "full page" : "viewport")} to '{path}'");
            return path;
        }
        catch (Exception ex)
        {
            _log.Warn($"Page capture failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Returns visible page text for the local MCP bridge. Never called for private tabs.</summary>
    public async Task<string?> GetPageTextAsync(int maxChars = 20_000)
    {
        if (_core is null || _tab.IsHomeVisible || _tab.HasError || _disposed)
        {
            return null;
        }

        maxChars = Math.Clamp(maxChars, 100, 20_000);
        Resume();
        try
        {
            var script = $$"""
                (function () {
                    var text = document.body ? document.body.innerText : '';
                    text = (text || '').replace(/\s+/g, ' ').trim();
                    return text.slice(0, {{maxChars}});
                })()
                """;
            var json = await _core.ExecuteScriptAsync(script).ConfigureAwait(true);
            return JsonSerializer.Deserialize<string>(json);
        }
        catch (Exception ex)
        {
            _log.Warn($"Page text extraction failed: {ex.Message}");
            return null;
        }
    }

    private static (double Width, double Height) ReadLayoutSize(string json)    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            foreach (var name in new[] { "cssContentSize", "contentSize" })
            {
                if (!root.TryGetProperty(name, out var size))
                {
                    continue;
                }

                var width = size.TryGetProperty("width", out var w) && w.TryGetDouble(out var wv) ? wv : 0;
                var height = size.TryGetProperty("height", out var h) && h.TryGetDouble(out var hv) ? hv : 0;
                if (width > 0 && height > 0)
                {
                    return (Math.Ceiling(width), Math.Ceiling(height));
                }
            }
        }
        catch (JsonException)
        {
        }

        return (0, 0);
    }

    // ----- Passwords -----

    public async Task<bool> FillPasswordAsync(string username, string password)
    {
        if (_core is null || _tab.IsHomeVisible || _tab.HasError || _disposed)
        {
            return false;
        }

        try
        {
            var raw = await _core.ExecuteScriptAsync(PageScripts.BuildFill(username, password)).ConfigureAwait(true);
            if (!ReadOk(raw))
            {
                return false;
            }

            _lastFilledUsername = username ?? string.Empty;
            _lastFillAt = DateTimeOffset.UtcNow;
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Password fill failed: {ex.Message}");
            return false;
        }
        finally
        {
            // Never keep the password in managed memory longer than needed.
            password = string.Empty;
        }
    }

    public bool WasJustFilled(string origin, string username)
    {
        if (string.IsNullOrEmpty(_lastFilledUsername) || DateTimeOffset.UtcNow - _lastFillAt > TimeSpan.FromSeconds(20))
        {
            return false;
        }

        return string.Equals(_lastFilledUsername, username, StringComparison.OrdinalIgnoreCase)
            && SiteOrigin.IsSameOrigin(origin, _core?.Source ?? _tab.Url);
    }

    private void HandleLoginMessage(JsonElement root)
    {
        if (_isPrivate || _tab.IsHomeVisible || _core is null)
        {
            return;
        }

        if (!_settings.Current.Vault.SaveLoginPrompts)
        {
            return;
        }

        var origin = root.TryGetProperty("origin", out var o) ? o.GetString() ?? string.Empty : string.Empty;
        var username = root.TryGetProperty("username", out var u) ? u.GetString() ?? string.Empty : string.Empty;
        var password = root.TryGetProperty("password", out var p) ? p.GetString() ?? string.Empty : string.Empty;
        var url = _core.Source ?? string.Empty;

        if (string.IsNullOrEmpty(password) || password.Length > 512
            || !SiteOrigin.IsSameOrigin(origin, url)
            || TranslateUrl.IsTranslated(url)
            || WasJustFilled(origin, username))
        {
            return;
        }

        var key = origin + "\n" + username;
        if (!_promptedLogins.Add(key))
        {
            return;
        }

        LoginCaptured?.Invoke(this, new LoginCapturedEventArgs(origin, url, username, password));
    }

    // ----- Link preview / userscripts -----

    private void HandlePickedMessage(string? selector)
    {
        var completion = _elementPick;
        if (completion is null)
        {
            return;
        }

        completion.TrySetResult(string.IsNullOrWhiteSpace(selector) ? null : selector.Trim());
    }

    private void HandlePeekMessage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        LinkPeekRequested?.Invoke(this, uri.AbsoluteUri);
    }

    private async Task InstallPageToolsScriptAsync(bool executeInCurrentDocument)
    {
        if (_core is null)
        {
            return;
        }

        try
        {
            if (_pageToolsScriptId is null)
            {
                _pageToolsScriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.PeekAndLogin).ConfigureAwait(true);
            }

            if (executeInCurrentDocument)
            {
                await _core.ExecuteScriptAsync(PageScripts.PeekAndLogin).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Page tools script installation failed: {ex.Message}");
        }
    }

    private void OnUserscriptsChanged(object? sender, EventArgs e) => _ = ApplyUserscriptsAsync(executeInCurrentDocument: true);

    private async Task ApplyUserscriptsAsync(bool executeInCurrentDocument)
    {
        if (_core is null || _isPrivate || _disposed)
        {
            return;
        }

        try
        {
            if (_userscriptScriptId is not null)
            {
                _core.RemoveScriptToExecuteOnDocumentCreated(_userscriptScriptId);
                _userscriptScriptId = null;
            }

            var bootstrap = _userscripts.GetBootstrapScript();
            if (string.IsNullOrEmpty(bootstrap))
            {
                return;
            }

            _userscriptScriptId = await _core.AddScriptToExecuteOnDocumentCreatedAsync(bootstrap).ConfigureAwait(true);
            if (executeInCurrentDocument)
            {
                await _core.ExecuteScriptAsync(bootstrap).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Userscript injection failed: {ex.Message}");
        }
    }

    private async Task PrepareSitePageAsync()
    {
        if (_disposed || _core is null || _tab.IsHomeVisible)
        {
            return;
        }

        await LoadSiteSettingsAsync().ConfigureAwait(true);
        await ApplySiteCustomizationsAsync().ConfigureAwait(true);
        await InstallPageToolsScriptAsync(executeInCurrentDocument: true).ConfigureAwait(true);
        await ApplyUserscriptsAsync(executeInCurrentDocument: true).ConfigureAwait(true);
        if (!_disposed)
        {
            _tab.IsAdBlockActive = IsAdBlockActiveForSite;
        }
    }

    private async Task ApplyPageToolSettingsAsync()
    {
        _tab.IsAdBlockActive = IsAdBlockActiveForSite;
        await ApplySiteCustomizationsAsync().ConfigureAwait(true);
        await InstallPageToolsScriptAsync(executeInCurrentDocument: false).ConfigureAwait(true);
        await ApplyUserscriptsAsync(executeInCurrentDocument: false).ConfigureAwait(true);
    }

    private void DisposePageTools()
    {
        _promptedLogins.Clear();
        _elementPick?.TrySetResult(null);
        _elementPick = null;
        _adBlock.EngineChanged -= OnAdBlockEngineChanged;
        _userscripts.Changed -= OnUserscriptsChanged;
    }
}
