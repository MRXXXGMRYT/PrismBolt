using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PrismBolt.Core.Mcp;

/// <summary>Location and token written by the browser for PrismBolt.Mcp.exe.</summary>
public sealed class McpConnectionInfo
{
    public int Version { get; set; } = 1;
    public string PipeName { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public int ProcessId { get; set; }
    public string AppVersion { get; set; } = string.Empty;
    public string DataRoot { get; set; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class McpBridgeRequest
{
    public string Token { get; set; } = string.Empty;

    /// <summary>"call" or "status".</summary>
    public string Method { get; set; } = "call";

    public string Name { get; set; } = string.Empty;
    public JsonElement? Arguments { get; set; }
}

public sealed class McpBridgeResponse
{
    public bool Ok { get; set; }
    public JsonElement? Result { get; set; }
    public string? Error { get; set; }

    public static McpBridgeResponse Success(object? result) => new()
    {
        Ok = true,
        Result = ToElement(result),
    };

    public static McpBridgeResponse Failure(string error) => new()
    {
        Ok = false,
        Error = error,
    };

    public static JsonElement? ToElement(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is JsonElement element)
        {
            return element;
        }

        return JsonSerializer.SerializeToElement(value, McpBridgeJson.Options);
    }
}

public static class McpBridgeJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public static class McpPipe
{
    public static string BuildPipeName(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot)).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return $"PrismBolt.Mcp.{hash}";
    }

    public static string ConnectionFilePath(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), "mcp.json");
}
