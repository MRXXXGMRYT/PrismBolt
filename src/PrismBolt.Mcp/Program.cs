using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using PrismBolt.Core.Mcp;

namespace PrismBolt.Mcp;

/// <summary>
/// stdio MCP server. It never opens the browser database or the vault; every tool call is
/// forwarded to the running browser over a current-user-only named pipe with a per-run token.
/// stdout is reserved for newline-delimited JSON-RPC, so diagnostics go to stderr only.
/// </summary>
internal static class Program
{
    private static string _dataRoot = DefaultDataRoot();
    private static McpConnectionInfo? _connection;

    private static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                _dataRoot = Path.GetFullPath(args[i + 1]);
                i++;
            }
            else if (args[i].StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                _dataRoot = Path.GetFullPath(args[i]["--data-dir=".Length..]);
            }
            else if (string.Equals(args[i], "--version", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("PrismBolt.Mcp " + McpProtocol.ServerVersion);
                return 0;
            }
        }

        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("PrismBolt MCP server (stdio). Configure your MCP client to launch PrismBolt.Mcp.exe.");
            Console.Error.WriteLine("Optional: --data-dir <path> (default PRISMBOLT_DATA_DIR or %LocalAppData%\\PrismBolt).");
            return 0;
        }

        var protocol = new McpProtocol(
            CallToolAsync,
            () => GetStatusAsync().GetAwaiter().GetResult().WriteToolsEnabled);

        while (true)
        {
            string? line;
            try
            {
                line = await Console.In.ReadLineAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("MCP stdin read failed: " + ex.Message);
                return 1;
            }

            if (line is null)
            {
                return 0;
            }

            string? response;
            try
            {
                response = await protocol.HandleLineAsync(line).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("MCP message handling failed: " + ex.Message);
                continue;
            }

            if (response is not null)
            {
                await Console.Out.WriteLineAsync(response).ConfigureAwait(false);
                await Console.Out.FlushAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<McpToolResult> CallToolAsync(
        string name,
        JsonElement? arguments,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(new McpBridgeRequest
        {
            Method = "call",
            Name = name,
            Arguments = arguments,
        }, cancellationToken).ConfigureAwait(false);

        if (response is null)
        {
            return McpToolResult.Error(
                "PrismBolt is not running, or its MCP bridge is disabled. Start PrismBolt and enable MCP in Settings.");
        }

        if (!response.Ok)
        {
            return McpToolResult.Error(response.Error ?? "The browser rejected the tool call.");
        }

        var text = response.Result?.ValueKind switch
        {
            null => "null",
            JsonValueKind.Undefined => "null",
            JsonValueKind.String => response.Result.Value.GetString() ?? string.Empty,
            _ => JsonSerializer.Serialize(response.Result, new JsonSerializerOptions { WriteIndented = true }),
        };

        return McpToolResult.Ok(text);
    }

    private static async Task<McpBridgeStatus> GetStatusAsync()
    {
        var response = await SendAsync(new McpBridgeRequest { Method = "status" }, CancellationToken.None)
            .ConfigureAwait(false);
        if (response is null || !response.Ok || response.Result is not { } result)
        {
            return new McpBridgeStatus(false, false, null);
        }

        try
        {
            return new McpBridgeStatus(
                true,
                result.TryGetProperty("writeToolsEnabled", out var write) && write.GetBoolean(),
                result.TryGetProperty("appVersion", out var version) ? version.GetString() : null);
        }
        catch (InvalidOperationException)
        {
            return new McpBridgeStatus(true, false, null);
        }
    }

    private static async Task<McpBridgeResponse?> SendAsync(
        McpBridgeRequest request,
        CancellationToken cancellationToken)
    {
        var connection = LoadConnection();
        if (connection is null)
        {
            return null;
        }

        request.Token = connection.Token;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await using var client = new NamedPipeClientStream(
                ".",
                connection.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
            await writer.WriteLineAsync(McpBridgeJson.Serialize(request)).ConfigureAwait(false);
            var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(line) ? null : McpBridgeJson.Deserialize<McpBridgeResponse>(line);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("PrismBolt MCP bridge unavailable: " + ex.Message);
            return null;
        }
    }

    private static McpConnectionInfo? LoadConnection()
    {
        var path = McpPipe.ConnectionFilePath(_dataRoot);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            // Re-read on every request so a browser restart with a new token is picked up.
            _connection = McpBridgeJson.Deserialize<McpConnectionInfo>(File.ReadAllText(path));
            return _connection;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string DefaultDataRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("PRISMBOLT_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PrismBolt");
    }

    private sealed record McpBridgeStatus(bool BridgeAvailable, bool WriteToolsEnabled, string? AppVersion);
}
