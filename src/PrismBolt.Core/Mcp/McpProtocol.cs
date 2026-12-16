using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismBolt.Core.Mcp;

public sealed record McpToolDefinition(
    string Name,
    string Description,
    bool IsWrite,
    string InputSchemaJson);

/// <summary>
/// Tool surface shared by the browser-side bridge and the stdio MCP server.
/// Read tools work by default; write tools require the user to opt in.
/// </summary>
public static class McpToolCatalog
{
    public static IReadOnlyList<McpToolDefinition> All { get; } =
    [
        new(
            "browser_get_tabs",
            "List open non-private tabs with their id, title, URL, space, and active state.",
            false,
            """{"type":"object","properties":{},"additionalProperties":false}"""),
        new(
            "browser_get_active_tab",
            "Return the active non-private tab, or null when no page is open.",
            false,
            """{"type":"object","properties":{},"additionalProperties":false}"""),
        new(
            "browser_get_spaces",
            "List the browser's spaces (workspaces).",
            false,
            """{"type":"object","properties":{},"additionalProperties":false}"""),
        new(
            "browser_get_bookmarks",
            "Return the bookmark tree. Optional limit caps the number of nodes returned.",
            false,
            """{"type":"object","properties":{"limit":{"type":"integer","minimum":1,"maximum":2000}},"additionalProperties":false}"""),
        new(
            "browser_get_pins",
            "Return pins and pin folders, optionally limited to one space.",
            false,
            """{"type":"object","properties":{"spaceId":{"type":"string"}},"additionalProperties":false}"""),
        new(
            "browser_search_history",
            "Search local browsing history by URL or title. Private-tab visits are never recorded.",
            false,
            """{"type":"object","properties":{"query":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":100}},"additionalProperties":false}"""),
        new(
            "browser_get_downloads",
            "List recent downloads with their state and target path.",
            false,
            """{"type":"object","properties":{"limit":{"type":"integer","minimum":1,"maximum":100}},"additionalProperties":false}"""),
        new(
            "browser_get_page_text",
            "Return visible text from a non-private tab (active tab by default). Capped at maxChars.",
            false,
            """{"type":"object","properties":{"tabId":{"type":"string"},"maxChars":{"type":"integer","minimum":100,"maximum":20000}},"additionalProperties":false}"""),
        new(
            "browser_open_tab",
            "Open a URL in a new non-private tab, optionally in a specific space. Requires write tools.",
            true,
            """{"type":"object","properties":{"url":{"type":"string"},"spaceId":{"type":"string"}},"required":["url"],"additionalProperties":false}"""),
        new(
            "browser_navigate",
            "Navigate an existing non-private tab to a URL. Requires write tools.",
            true,
            """{"type":"object","properties":{"url":{"type":"string"},"tabId":{"type":"string"}},"required":["url"],"additionalProperties":false}"""),
        new(
            "browser_activate_tab",
            "Activate an existing non-private tab. Requires write tools.",
            true,
            """{"type":"object","properties":{"tabId":{"type":"string"}},"required":["tabId"],"additionalProperties":false}"""),
        new(
            "browser_close_tab",
            "Close an existing non-private tab. Requires write tools.",
            true,
            """{"type":"object","properties":{"tabId":{"type":"string"}},"required":["tabId"],"additionalProperties":false}"""),
        new(
            "browser_add_bookmark",
            "Add a bookmark to the top level. Requires write tools.",
            true,
            """{"type":"object","properties":{"url":{"type":"string"},"title":{"type":"string"}},"required":["url"],"additionalProperties":false}"""),
    ];

    public static IReadOnlyList<McpToolDefinition> GetTools(bool includeWriteTools) =>
        includeWriteTools ? All : All.Where(t => !t.IsWrite).ToList();

    public static McpToolDefinition? Find(string name) =>
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
}

public sealed record McpToolResult(bool IsError, string Text)
{
    public static McpToolResult Ok(string text) => new(false, text);

    public static McpToolResult Error(string text) => new(true, text);
}

public sealed class McpProtocol
{
    private static readonly string[] SupportedProtocolVersions =
    [
        "2024-11-05",
        "2025-03-26",
        "2025-06-18",
    ];

    public const string LatestProtocolVersion = "2025-06-18";

    private readonly Func<string, JsonElement?, CancellationToken, Task<McpToolResult>> _callTool;
    private readonly Func<bool>? _writeToolsEnabled;

    public McpProtocol(
        Func<string, JsonElement?, CancellationToken, Task<McpToolResult>> callTool,
        Func<bool>? writeToolsEnabled = null)
    {
        _callTool = callTool ?? throw new ArgumentNullException(nameof(callTool));
        _writeToolsEnabled = writeToolsEnabled;
    }

    /// <summary>Handles one newline-delimited JSON-RPC message. Returns null for notifications.</summary>
    public async Task<string?> HandleLineAsync(string line, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            return ErrorResponse(null, -32700, "Parse error: " + ex.Message);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ErrorResponse(null, -32600, "Invalid request.");
            }

            JsonElement? id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : null;
            var isNotification = id is null;
            if (!root.TryGetProperty("method", out var methodElement) || methodElement.ValueKind != JsonValueKind.String)
            {
                return isNotification ? null : ErrorResponse(id, -32600, "Invalid request: method is required.");
            }

            var method = methodElement.GetString() ?? string.Empty;
            root.TryGetProperty("params", out var paramsElement);

            try
            {
                switch (method)
                {
                    case "initialize":
                        return isNotification ? null : JsonSerializer.Serialize(new
                        {
                            jsonrpc = "2.0",
                            id = idElement,
                            result = new
                            {
                                protocolVersion = NegotiateVersion(paramsElement),
                                capabilities = new
                                {
                                    tools = new { listChanged = false },
                                },
                                serverInfo = new
                                {
                                    name = "prismbolt",
                                    title = "PrismBolt Browser",
                                    version = ServerVersion,
                                },
                                instructions =
                                    "PrismBolt is a local Windows browser. Tools read the running browser over a user-only named pipe. "
                                    + "Write tools are disabled until the user enables them in Settings > MCP. Private tabs are never exposed.",
                            },
                        });

                    case "ping":
                        return isNotification ? null : SuccessResponse(idElement, new { });

                    case "tools/list":
                    {
                        var includeWrites = _writeToolsEnabled?.Invoke() == true;
                        var tools = McpToolCatalog.GetTools(includeWrites).Select(ToToolJson).ToList();
                        return isNotification ? null : SuccessResponse(idElement, new { tools });
                    }

                    case "tools/call":
                    {
                        if (paramsElement.ValueKind != JsonValueKind.Object
                            || !paramsElement.TryGetProperty("name", out var nameElement)
                            || nameElement.ValueKind != JsonValueKind.String)
                        {
                            return isNotification ? null : ErrorResponse(id, -32602, "tools/call requires a tool name.");
                        }

                        var name = nameElement.GetString() ?? string.Empty;
                        JsonElement? arguments = paramsElement.TryGetProperty("arguments", out var args)
                            && args.ValueKind == JsonValueKind.Object
                            ? args.Clone()
                            : null;

                        var definition = McpToolCatalog.Find(name);
                        if (definition is null)
                        {
                            return isNotification ? null : ErrorResponse(id, -32602, $"Unknown tool '{name}'.");
                        }

                        if (definition.IsWrite && _writeToolsEnabled?.Invoke() != true)
                        {
                            return isNotification
                                ? null
                                : SuccessResponse(idElement, ToolContent(
                                    McpToolResult.Error("Write tools are disabled. Enable them in PrismBolt Settings > MCP."),
                                    isError: true));
                        }

                        var result = await _callTool(name, arguments, cancellationToken).ConfigureAwait(false);
                        return isNotification
                            ? null
                            : SuccessResponse(idElement, ToolContent(result, result.IsError));
                    }

                    case "resources/list":
                        return isNotification ? null : SuccessResponse(idElement, new { resources = Array.Empty<object>() });

                    case "prompts/list":
                        return isNotification ? null : SuccessResponse(idElement, new { prompts = Array.Empty<object>() });

                    default:
                        // Notifications such as notifications/initialized need no response.
                        return isNotification ? null : ErrorResponse(id, -32601, $"Method not found: {method}");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return isNotification ? null : ErrorResponse(id, -32603, "Internal error: " + ex.Message);
            }
        }
    }

    public static string ServerVersion =>
        typeof(McpProtocol).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    private static object ToToolJson(McpToolDefinition tool)
    {
        JsonElement schema;
        try
        {
            schema = JsonDocument.Parse(tool.InputSchemaJson).RootElement.Clone();
        }
        catch (JsonException)
        {
            schema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();
        }

        return new
        {
            name = tool.Name,
            description = tool.Description,
            inputSchema = schema,
            annotations = new { readOnlyHint = !tool.IsWrite },
        };
    }

    private static object ToolContent(McpToolResult result, bool isError) => new
    {
        content = new[]
        {
            new { type = "text", text = result.Text },
        },
        isError,
    };

    private static string NegotiateVersion(JsonElement parameters)
    {
        if (parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("protocolVersion", out var version)
            && version.ValueKind == JsonValueKind.String)
        {
            var requested = version.GetString();
            if (requested is not null && SupportedProtocolVersions.Contains(requested, StringComparer.Ordinal))
            {
                return requested;
            }
        }

        return LatestProtocolVersion;
    }

    private static string SuccessResponse(JsonElement? id, object result) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result });

    private static string ErrorResponse(JsonElement? id, int code, string message) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } });
}
