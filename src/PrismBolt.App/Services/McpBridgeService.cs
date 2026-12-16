using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using PrismBolt.App.ViewModels;
using PrismBolt.Core.Mcp;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// In-process end of the MCP bridge. PrismBolt.Mcp.exe never touches the database or vault:
/// it connects to this current-user-only named pipe and presents a random per-run token
/// written to a user-only connection file. Write tools are rejected unless the user opts in.
/// </summary>
public sealed class McpBridgeService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly ProfileDataService _data;
    private readonly ProfileService _profiles;
    private readonly FileLogger _log;
    private readonly object _stateLock = new();

    private CancellationTokenSource? _cts;
    private NamedPipeServerStream? _listener;
    private Task? _acceptTask;
    private string? _token;
    private MainViewModel? _main;
    private bool _disposed;

    public event EventHandler? StatusChanged;

    public McpBridgeService(
        AppPaths paths,
        SettingsService settings,
        ProfileDataService data,
        ProfileService profiles,
        FileLogger log)
    {
        _paths = paths;
        _settings = settings;
        _data = data;
        _profiles = profiles;
        _log = log;
        _settings.Changed += OnSettingsChanged;
    }

    public bool IsRunning { get; private set; }

    public string? PipeName { get; private set; }

    public string ConnectionFilePath => _paths.McpConnectionFile;

    public string StatusText
    {
        get
        {
            if (!_settings.Current.Mcp.Enabled)
            {
                return "MCP bridge is off. Enable it so PrismBolt.Mcp.exe can connect.";
            }

            if (!IsRunning)
            {
                return "MCP bridge is starting…";
            }

            return _settings.Current.Mcp.AllowWriteTools
                ? "Listening for PrismBolt.Mcp.exe (read + write tools enabled)."
                : "Listening for PrismBolt.Mcp.exe (read-only; write tools disabled).";
        }
    }

    public string ToolPolicyText => _settings.Current.Mcp.AllowWriteTools
        ? "Write tools are enabled: an MCP client can open, navigate, activate, and close tabs and add bookmarks."
        : "Read-only by default. Write tools stay blocked until you enable them.";

    public void Attach(MainViewModel main) => _main = main;

    public void ApplySettings()
    {
        if (_disposed)
        {
            return;
        }

        if (_settings.Current.Mcp.Enabled)
        {
            Start();
        }
        else
        {
            Stop();
        }
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_disposed || IsRunning)
            {
                return;
            }

            var pipeName = McpPipe.BuildPipeName(_paths.DataRoot);
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var cts = new CancellationTokenSource();

            _token = token;
            PipeName = pipeName;
            _cts = cts;

            try
            {
                WriteConnectionFile(new McpConnectionInfo
                {
                    Version = 1,
                    PipeName = pipeName,
                    Token = token,
                    ProcessId = Environment.ProcessId,
                    AppVersion = McpProtocol.ServerVersion,
                    DataRoot = _paths.DataRoot,
                    StartedAtUtc = DateTimeOffset.UtcNow,
                });
            }
            catch (Exception ex)
            {
                _log.Warn("Could not write MCP connection file: " + ex.Message);
            }

            IsRunning = true;
            _acceptTask = Task.Run(() => AcceptLoopAsync(pipeName, cts.Token));
            _log.Info($"MCP bridge listening on pipe '{pipeName}' (write tools: {(_settings.Current.Mcp.AllowWriteTools ? "enabled" : "disabled")})");
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        var wasRunning = false;
        lock (_stateLock)
        {
            if (!IsRunning && _cts is null)
            {
                TryDeleteConnectionFile();
                return;
            }

            wasRunning = IsRunning;
            IsRunning = false;
            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                _listener?.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            _listener = null;
            _cts?.Dispose();
            _cts = null;
            _token = null;
            PipeName = null;
        }

        TryDeleteConnectionFile();
        if (wasRunning)
        {
            _log.Info("MCP bridge stopped");
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public string BuildClientConfigJson()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "PrismBolt.Mcp.exe");
        var config = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["prismbolt"] = new
                {
                    command = exe,
                    args = new[] { "--data-dir", _paths.DataRoot },
                },
            },
        };
        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
    }

    private async Task AcceptLoopAsync(string pipeName, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? listener = null;
            try
            {
                listener = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                lock (_stateLock)
                {
                    _listener = listener;
                }

                await listener.WaitForConnectionAsync(token).ConfigureAwait(false);
                lock (_stateLock)
                {
                    _listener = null;
                }

                var connected = listener;
                listener = null;
                _ = Task.Run(() => HandleClientAsync(connected, token), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                _log.Warn("MCP pipe accept failed: " + ex.Message);
                try
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                if (listener is not null)
                {
                    lock (_stateLock)
                    {
                        if (ReferenceEquals(_listener, listener))
                        {
                            _listener = null;
                        }
                    }

                    listener.Dispose();
                }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream stream, CancellationToken token)
    {
        await using (stream)
        {
            try
            {
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                while (!token.IsCancellationRequested)
                {
                    string? line;
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(20));
                        try
                        {
                            line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // Idle pipe timeout; close this connection.
                            break;
                        }
                    }

                    if (line is null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    McpBridgeResponse response;
                    McpBridgeRequest? request;
                    try
                    {
                        request = McpBridgeJson.Deserialize<McpBridgeRequest>(line);
                        if (request is null)
                        {
                            throw new JsonException("Empty request.");
                        }
                    }
                    catch (JsonException)
                    {
                        response = McpBridgeResponse.Failure("Invalid MCP bridge request.");
                        request = null;
                    }

                    if (request is not null)
                    {
                        response = await HandleRequestAsync(request, token).ConfigureAwait(false);
                    }
                    else
                    {
                        response = McpBridgeResponse.Failure("Invalid MCP bridge request.");
                    }

                    await writer.WriteLineAsync(McpBridgeJson.Serialize(response)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // Client disconnected.
            }
            catch (Exception ex)
            {
                _log.Exception("MCP bridge connection failed", ex);
            }
        }
    }

    private async Task<McpBridgeResponse> HandleRequestAsync(McpBridgeRequest request, CancellationToken cancellationToken)
    {
        if (!IsAuthorized(request.Token))
        {
            return McpBridgeResponse.Failure("Unauthorized: the MCP bridge token is missing or invalid.");
        }

        try
        {
            switch (request.Method)
            {
                case "status":
                    return McpBridgeResponse.Success(new
                    {
                        running = true,
                        writeToolsEnabled = _settings.Current.Mcp.AllowWriteTools,
                        appVersion = McpProtocol.ServerVersion,
                        profileId = _profiles.ActiveProfileId,
                    });

                case "call":
                    return await CallToolAsync(request.Name, request.Arguments, cancellationToken).ConfigureAwait(false);

                default:
                    return McpBridgeResponse.Failure($"Unknown MCP bridge method '{request.Method}'.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Exception($"MCP bridge request failed for '{request.Name}'", ex);
            return McpBridgeResponse.Failure("Tool execution failed: " + ex.Message);
        }
    }

    private async Task<McpBridgeResponse> CallToolAsync(
        string name,
        JsonElement? arguments,
        CancellationToken cancellationToken)
    {
        // Re-check on the browser side: the bridge is authoritative, not the client.
        if (!_settings.Current.Mcp.Enabled)
        {
            return McpBridgeResponse.Failure("MCP is disabled in PrismBolt Settings.");
        }

        var definition = McpToolCatalog.Find(name);
        if (definition is null)
        {
            return McpBridgeResponse.Failure($"Unknown tool '{name}'.");
        }

        if (definition.IsWrite && !_settings.Current.Mcp.AllowWriteTools)
        {
            return McpBridgeResponse.Failure("Write tools are disabled. Enable them in PrismBolt Settings > MCP.");
        }

        try
        {
            var result = await ExecuteToolAsync(name, arguments, cancellationToken).ConfigureAwait(false);
            return McpBridgeResponse.Success(result);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return McpBridgeResponse.Failure(ex.Message);
        }
    }

    private async Task<object?> ExecuteToolAsync(
        string name,
        JsonElement? arguments,
        CancellationToken cancellationToken)
    {
        switch (name)
        {
            case "browser_get_tabs":
            {
                EnsureMain();
                var tabs = await OnUiAsync(() => _main!.GetMcpTabs()).ConfigureAwait(false);
                return new { count = tabs.Count, tabs };
            }

            case "browser_get_active_tab":
            {
                EnsureMain();
                return await OnUiAsync(() => _main!.GetMcpActiveTab()).ConfigureAwait(false);
            }

            case "browser_get_spaces":
            {
                var spaces = await _data.Spaces.ListAsync(cancellationToken).ConfigureAwait(false);
                var activeId = _settings.Current.Layout.ActiveSpaceId;
                return new
                {
                    activeSpaceId = activeId,
                    spaces = spaces.Select(s => new
                    {
                        id = s.Id,
                        name = s.Name,
                        color = s.Color,
                        position = s.Position,
                        active = string.Equals(s.Id, activeId, StringComparison.OrdinalIgnoreCase),
                    }).ToList(),
                };
            }

            case "browser_get_bookmarks":
            {
                var limit = Math.Clamp(OptionalInt(arguments, "limit") ?? 500, 1, 2000);
                var tree = await _data.Bookmarks.GetTreeAsync(cancellationToken).ConfigureAwait(false);
                var remaining = limit;

                object? Project(BookmarkNode node)
                {
                    if (remaining <= 0)
                    {
                        return null;
                    }

                    remaining--;
                    var children = new List<object>();
                    foreach (var child in node.Children.OrderBy(c => c.Position).ThenBy(c => c.Id))
                    {
                        var projected = Project(child);
                        if (projected is not null)
                        {
                            children.Add(projected);
                        }
                    }

                    return new
                    {
                        id = node.Id,
                        parentId = node.ParentId,
                        kind = node.IsFolder ? "folder" : "bookmark",
                        title = node.Title,
                        url = node.Url,
                        position = node.Position,
                        children,
                    };
                }

                var bookmarks = new List<object>();
                foreach (var root in tree.OrderBy(n => n.Position).ThenBy(n => n.Id))
                {
                    var projected = Project(root);
                    if (projected is not null)
                    {
                        bookmarks.Add(projected);
                    }
                }

                return new { count = limit - remaining, bookmarks };
            }

            case "browser_get_pins":
            {
                var spaceId = OptionalString(arguments, "spaceId");
                var pins = new List<PinnedItem>();
                if (!string.IsNullOrWhiteSpace(spaceId))
                {
                    pins.AddRange(await _data.Pins.ListBySpaceAsync(spaceId, cancellationToken).ConfigureAwait(false));
                }
                else
                {
                    var spaces = await _data.Spaces.ListAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var space in spaces)
                    {
                        pins.AddRange(await _data.Pins.ListBySpaceAsync(space.Id, cancellationToken).ConfigureAwait(false));
                    }
                }

                return new
                {
                    count = pins.Count,
                    pins = pins.Select(p => new
                    {
                        id = p.Id,
                        spaceId = p.SpaceId,
                        parentId = p.ParentId,
                        kind = p.Kind switch
                        {
                            PinnedItemKind.Folder => "folder",
                            PinnedItemKind.LiveFeed => "liveFeed",
                            _ => "link",
                        },
                        title = p.Title,
                        url = p.Url,
                        position = p.Position,
                        unreadCount = p.UnreadCount,
                    }).ToList(),
                };
            }

            case "browser_search_history":
            {
                var query = OptionalString(arguments, "query");
                var limit = Math.Clamp(OptionalInt(arguments, "limit") ?? 50, 1, 100);
                var entries = await _data.History.SearchAsync(query, limit, cancellationToken).ConfigureAwait(false);
                return new
                {
                    count = entries.Count,
                    entries = entries.Select(e => new
                    {
                        id = e.Id,
                        url = e.Url,
                        title = e.Title,
                        visitedAt = e.VisitedAt,
                    }).ToList(),
                };
            }

            case "browser_get_downloads":
            {
                var limit = Math.Clamp(OptionalInt(arguments, "limit") ?? 25, 1, 100);
                var downloads = await _data.Downloads.ListAsync(limit, cancellationToken).ConfigureAwait(false);
                return new
                {
                    count = downloads.Count,
                    downloads = downloads.Select(d => new
                    {
                        id = d.Id,
                        url = d.Url,
                        fileName = d.FileName,
                        targetPath = d.TargetPath,
                        state = d.State.ToString(),
                        totalBytes = d.TotalBytes,
                        receivedBytes = d.ReceivedBytes,
                        progressPercent = d.ProgressPercent,
                        startedAt = d.StartedAt,
                        completedAt = d.CompletedAt,
                    }).ToList(),
                };
            }

            case "browser_get_page_text":
            {
                EnsureMain();
                var tabId = OptionalString(arguments, "tabId");
                var maxChars = Math.Clamp(OptionalInt(arguments, "maxChars") ?? 20_000, 100, 20_000);
                var text = await OnUiAsync(() => _main!.GetMcpPageTextAsync(tabId, maxChars)).ConfigureAwait(false);
                return text ?? throw new InvalidOperationException("Page text is not available for this tab.");
            }

            case "browser_open_tab":
            {
                EnsureMain();
                var url = RequireString(arguments, "url");
                var spaceId = OptionalString(arguments, "spaceId");
                return await OnUiAsync(() => _main!.McpOpenTab(url, spaceId)).ConfigureAwait(false);
            }

            case "browser_navigate":
            {
                EnsureMain();
                var url = RequireString(arguments, "url");
                var tabId = OptionalString(arguments, "tabId");
                return await OnUiAsync(() => _main!.McpNavigateTab(url, tabId)).ConfigureAwait(false);
            }

            case "browser_activate_tab":
            {
                EnsureMain();
                var tabId = RequireString(arguments, "tabId");
                return await OnUiAsync(() => _main!.McpActivateTabAsync(tabId)).ConfigureAwait(false);
            }

            case "browser_close_tab":
            {
                EnsureMain();
                var tabId = RequireString(arguments, "tabId");
                return await OnUiAsync(() =>
                {
                    _main!.McpCloseTab(tabId);
                    return new { closed = true, tabId };
                }).ConfigureAwait(false);
            }

            case "browser_add_bookmark":
            {
                EnsureMain();
                var url = RequireString(arguments, "url");
                if (!MainViewModel.IsWebUrl(url))
                {
                    throw new ArgumentException("url must be an absolute http:// or https:// URL.");
                }

                var title = OptionalString(arguments, "title");
                var created = await OnUiAsync(() => _main!.AddBookmarkAsync(null, title ?? url, url)).ConfigureAwait(false);
                if (created is null)
                {
                    throw new InvalidOperationException("The bookmark could not be added.");
                }

                return new { id = created.Id, title = created.Title, url = created.Url };
            }

            default:
                throw new InvalidOperationException($"Unknown tool '{name}'.");
        }
    }

    private void EnsureMain()
    {
        if (_main is null)
        {
            throw new InvalidOperationException("PrismBolt's browser window is not ready yet.");
        }
    }

    private bool IsAuthorized(string? presented)
    {
        var expected = _token;
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(presented))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var presentedBytes = Encoding.UTF8.GetBytes(presented);
        return expectedBytes.Length == presentedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
    }

    private static string? OptionalString(JsonElement? arguments, string name)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(name, out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"Argument '{name}' must be a string.");
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string RequireString(JsonElement? arguments, string name) =>
        OptionalString(arguments, name) ?? throw new ArgumentException($"Argument '{name}' is required.");

    private static int? OptionalInt(JsonElement? arguments, string name)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(name, out var value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            throw new ArgumentException($"Argument '{name}' must be an integer.");
        }

        return number;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        if (settings.Mcp.Enabled)
        {
            if (!IsRunning)
            {
                Start();
                return;
            }
        }
        else if (IsRunning)
        {
            Stop();
            return;
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void WriteConnectionFile(McpConnectionInfo info)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_paths.McpConnectionFile));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = _paths.McpConnectionFile + ".tmp";
        File.WriteAllText(temp, McpBridgeJson.Serialize(info), new UTF8Encoding(false));
        File.Move(temp, _paths.McpConnectionFile, overwrite: true);

        // Best effort: restrict the token file to the current user. The data folder already
        // lives under %LocalAppData%, and the pipe itself is created with CurrentUserOnly.
        try
        {
            var user = WindowsIdentity.GetCurrent().User;
            if (user is not null)
            {
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
                new FileInfo(_paths.McpConnectionFile).SetAccessControl(security);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException or PrivilegeNotHeldException)
        {
            _log.Warn("Could not tighten MCP connection file ACL: " + ex.Message);
        }
    }

    private void TryDeleteConnectionFile()
    {
        try
        {
            if (File.Exists(_paths.McpConnectionFile))
            {
                File.Delete(_paths.McpConnectionFile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stale file is harmless: the pipe name and token change on the next run.
        }
    }

    private static async Task<T> OnUiAsync<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return action();
        }

        return await dispatcher.InvokeAsync(action).Task.ConfigureAwait(true);
    }

    private static async Task<T> OnUiAsync<T>(Func<Task<T>> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return await action().ConfigureAwait(true);
        }

        return await (await dispatcher.InvokeAsync(action).Task.ConfigureAwait(true)).ConfigureAwait(true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        Stop();
        try
        {
            _acceptTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
        }
    }
}
