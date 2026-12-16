using System.Text.Json;
using PrismBolt.Core.Mcp;

namespace PrismBolt.Tests;

public sealed class McpProtocolTests
{
    private static JsonDocument Parse(string? json)
    {
        Assert.NotNull(json);
        return JsonDocument.Parse(json!);
    }

    [Fact]
    public async Task Initialize_NegotiatesSupportedVersion_AndFallsBackToLatest()
    {
        var protocol = new McpProtocol((_, _, _) => Task.FromResult(McpToolResult.Ok("ok")));

        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""")))
        {
            var root = response.RootElement;
            Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, root.GetProperty("id").GetInt32());
            var result = root.GetProperty("result");
            Assert.Equal("2024-11-05", result.GetProperty("protocolVersion").GetString());
            Assert.False(result.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
            Assert.Equal("prismbolt", result.GetProperty("serverInfo").GetProperty("name").GetString());
            Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("serverInfo").GetProperty("version").GetString()));
        }

        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":"a","method":"initialize","params":{"protocolVersion":"1999-01-01"}}""")))
        {
            Assert.Equal(McpProtocol.LatestProtocolVersion, response.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
        }

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":2,"method":"initialize"}""")))
        {
            Assert.Equal(McpProtocol.LatestProtocolVersion, response.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
        }

        Assert.Null(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","method":"initialize","params":{}}"""));
        Assert.Null(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
    }

    [Fact]
    public async Task PingAndEmptyLists_ReturnExpectedShapes()
    {
        var protocol = new McpProtocol((_, _, _) => Task.FromResult(McpToolResult.Ok("ok")));

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":7,"method":"ping"}""")))
        {
            Assert.Equal(7, response.RootElement.GetProperty("id").GetInt32());
            Assert.Equal(JsonValueKind.Object, response.RootElement.GetProperty("result").ValueKind);
            Assert.Empty(response.RootElement.GetProperty("result").EnumerateObject());
        }

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":8,"method":"resources/list"}""")))
        {
            Assert.Empty(response.RootElement.GetProperty("result").GetProperty("resources").EnumerateArray());
        }

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":9,"method":"prompts/list"}""")))
        {
            Assert.Empty(response.RootElement.GetProperty("result").GetProperty("prompts").EnumerateArray());
        }
    }

    [Fact]
    public void Catalog_HasExpectedReadAndWriteTools()
    {
        var all = McpToolCatalog.All;
        Assert.Equal(13, all.Count);
        Assert.Equal(8, all.Count(t => !t.IsWrite));
        Assert.Equal(5, all.Count(t => t.IsWrite));
        Assert.Equal(13, all.Select(t => t.Name).Distinct().Count());
        Assert.Equal(8, McpToolCatalog.GetTools(includeWriteTools: false).Count);
        Assert.Equal(13, McpToolCatalog.GetTools(includeWriteTools: true).Count);
        Assert.True(McpToolCatalog.Find("browser_get_tabs")?.IsWrite == false);
        Assert.True(McpToolCatalog.Find("browser_open_tab")?.IsWrite == true);
        Assert.Null(McpToolCatalog.Find("browser_missing"));
        Assert.All(all, tool =>
        {
            using var schema = JsonDocument.Parse(tool.InputSchemaJson);
            Assert.Equal("object", schema.RootElement.GetProperty("type").GetString());
        });
    }

    [Fact]
    public async Task ToolsList_DefaultsToReadOnly_AndIncludesWritesWhenOptedIn()
    {
        var writesEnabled = false;
        var protocol = new McpProtocol(
            (_, _, _) => Task.FromResult(McpToolResult.Ok("ok")),
            () => writesEnabled);

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")))
        {
            var tools = response.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
            Assert.Equal(8, tools.Count);
            Assert.All(tools, tool => Assert.True(tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()));
            Assert.DoesNotContain(tools, tool => tool.GetProperty("name").GetString() == "browser_open_tab");
            Assert.Contains(tools, tool => tool.GetProperty("name").GetString() == "browser_get_tabs");
        }

        writesEnabled = true;
        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""")))
        {
            var tools = response.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
            Assert.Equal(13, tools.Count);
            var openTab = tools.Single(t => t.GetProperty("name").GetString() == "browser_open_tab");
            Assert.False(openTab.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        }

        var withoutPredicate = new McpProtocol((_, _, _) => Task.FromResult(McpToolResult.Ok("ok")));
        using (var response = Parse(await withoutPredicate.HandleLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""")))
        {
            Assert.Equal(8, response.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());
        }
    }

    [Fact]
    public async Task ToolsCall_InvokesHandlerWithArguments_AndWrapsContent()
    {
        string? receivedName = null;
        JsonElement? receivedArgs = null;
        var protocol = new McpProtocol((name, args, _) =>
        {
            receivedName = name;
            receivedArgs = args;
            return Task.FromResult(McpToolResult.Ok("result text"));
        });

        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"browser_get_bookmarks","arguments":{"limit":5}}}""")))
        {
            Assert.Equal("browser_get_bookmarks", receivedName);
            Assert.NotNull(receivedArgs);
            Assert.Equal(5, receivedArgs!.Value.GetProperty("limit").GetInt32());
            var result = response.RootElement.GetProperty("result");
            Assert.False(result.GetProperty("isError").GetBoolean());
            var content = result.GetProperty("content").EnumerateArray().Single();
            Assert.Equal("text", content.GetProperty("type").GetString());
            Assert.Equal("result text", content.GetProperty("text").GetString());
        }

        JsonElement? missingArgs = JsonDocument.Parse("{}").RootElement;
        var protocol2 = new McpProtocol((name, args, _) =>
        {
            receivedName = name;
            missingArgs = args;
            return Task.FromResult(McpToolResult.Error("boom"));
        });

        using (var response = Parse(await protocol2.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"browser_get_tabs"}}""")))
        {
            Assert.Equal("browser_get_tabs", receivedName);
            Assert.Null(missingArgs);
            var result = response.RootElement.GetProperty("result");
            Assert.True(result.GetProperty("isError").GetBoolean());
            Assert.Equal("boom", result.GetProperty("content")[0].GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task ToolsCall_WriteToolsAreBlockedUntilEnabled()
    {
        var calls = new List<string>();
        var writeEnabled = false;
        var protocol = new McpProtocol(
            (name, _, _) =>
            {
                calls.Add(name);
                return Task.FromResult(McpToolResult.Ok("done"));
            },
            () => writeEnabled);

        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"browser_close_tab","arguments":{"tabId":"t1"}}}""")))
        {
            var result = response.RootElement.GetProperty("result");
            Assert.True(result.GetProperty("isError").GetBoolean());
            Assert.Contains("Write tools are disabled", result.GetProperty("content")[0].GetProperty("text").GetString());
            Assert.Empty(calls);
        }

        writeEnabled = true;
        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"browser_close_tab","arguments":{"tabId":"t1"}}}""")))
        {
            Assert.False(response.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Equal(["browser_close_tab"], calls);
        }
    }

    [Fact]
    public async Task ToolsCall_RejectsUnknownToolAndMissingName()
    {
        var protocol = new McpProtocol((_, _, _) => Task.FromResult(McpToolResult.Ok("ok")));

        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"nope"}}""")))
        {
            Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Contains("Unknown tool", response.RootElement.GetProperty("error").GetProperty("message").GetString());
        }

        using (var response = Parse(await protocol.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{}}""")))
        {
            Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        Assert.Null(await protocol.HandleLineAsync(
            """{"jsonrpc":"2.0","method":"tools/call","params":{"name":"nope"}}"""));
    }

    [Fact]
    public async Task ProtocolErrors_AreReportedWithJsonRpcCodes()
    {
        var protocol = new McpProtocol((_, _, _) => Task.FromResult(McpToolResult.Ok("ok")));

        using (var response = Parse(await protocol.HandleLineAsync("{bad json")))
        {
            Assert.Equal(JsonValueKind.Null, response.RootElement.GetProperty("id").ValueKind);
            Assert.Equal(-32700, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        using (var response = Parse(await protocol.HandleLineAsync("[1,2,3]")))
        {
            Assert.Equal(-32600, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":4}""")))
        {
            Assert.Equal(-32600, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(4, response.RootElement.GetProperty("id").GetInt32());
        }

        using (var response = Parse(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","id":5,"method":"nope"}""")))
        {
            Assert.Equal(-32601, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        Assert.Null(await protocol.HandleLineAsync(""));
        Assert.Null(await protocol.HandleLineAsync("   "));
        Assert.Null(await protocol.HandleLineAsync("""{"jsonrpc":"2.0","method":"nope"}"""));
    }

    [Fact]
    public async Task HandlerExceptions_MapToInternalError_AndCancellationPropagates()
    {
        var throwing = new McpProtocol((_, _, _) => throw new InvalidOperationException("exploded"));
        using (var response = Parse(await throwing.HandleLineAsync(
                   """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"browser_get_tabs"}}""")))
        {
            Assert.Equal(-32603, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Contains("exploded", response.RootElement.GetProperty("error").GetProperty("message").GetString());
        }

        var cancelling = new McpProtocol((_, _, _) => throw new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelling.HandleLineAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"browser_get_tabs"}}"""));
    }

    [Fact]
    public async Task HandlerReceivesCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        var observed = CancellationToken.None;
        var protocol = new McpProtocol((_, _, token) =>
        {
            observed = token;
            return Task.FromResult(McpToolResult.Ok("ok"));
        });

        await protocol.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"browser_get_tabs"}}""",
            cts.Token);

        Assert.Equal(cts.Token, observed);
    }

    [Fact]
    public void PipeName_IsDeterministicPerDataRoot()
    {
        var temp = Path.Combine(Path.GetTempPath(), "PrismBoltData");
        var name = McpPipe.BuildPipeName(temp);

        Assert.Matches("^PrismBolt\\.Mcp\\.[0-9A-F]{16}$", name);
        Assert.Equal(name, McpPipe.BuildPipeName(temp.ToUpperInvariant() + "\\"));
        Assert.NotEqual(name, McpPipe.BuildPipeName(Path.Combine(temp, "other")));
        Assert.Equal(
            Path.Combine(Path.GetFullPath(temp), "mcp.json"),
            McpPipe.ConnectionFilePath(temp));
        Assert.Throws<ArgumentException>(() => McpPipe.BuildPipeName(" "));
    }

    [Fact]
    public void BridgeProtocol_RoundTripsRequestsAndResponses()
    {
        var requestJson = McpBridgeJson.Serialize(new McpBridgeRequest
        {
            Token = "secret",
            Method = "call",
            Name = "browser_get_bookmarks",
            Arguments = JsonDocument.Parse("""{"limit":3}""").RootElement,
        });
        var request = McpBridgeJson.Deserialize<McpBridgeRequest>(requestJson)!;

        Assert.Equal("secret", request.Token);
        Assert.Equal("call", request.Method);
        Assert.Equal("browser_get_bookmarks", request.Name);
        Assert.Equal(3, request.Arguments!.Value.GetProperty("limit").GetInt32());

        var successJson = McpBridgeJson.Serialize(McpBridgeResponse.Success(new { ok = true }));
        var success = McpBridgeJson.Deserialize<McpBridgeResponse>(successJson)!;
        Assert.True(success.Ok);
        Assert.True(success.Result!.Value.GetProperty("ok").GetBoolean());
        Assert.Null(success.Error);

        var failureJson = McpBridgeJson.Serialize(McpBridgeResponse.Failure("nope"));
        var failure = McpBridgeJson.Deserialize<McpBridgeResponse>(failureJson)!;
        Assert.False(failure.Ok);
        Assert.Equal("nope", failure.Error);
        Assert.Null(failure.Result);
        Assert.Null(McpBridgeResponse.ToElement(null));
    }
}
