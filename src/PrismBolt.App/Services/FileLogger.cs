using System.IO;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>Local-only diagnostics log. Nothing leaves the machine.</summary>
public sealed class FileLogger
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public FileLogger(AppPaths paths)
    {
        _paths = paths;
    }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    public void Exception(string context, Exception exception) =>
        Write("ERROR", $"{context}: {exception}");

    private void Write(string level, string message)
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            var file = Path.Combine(_paths.LogsDirectory, $"app-{DateTime.Now:yyyy-MM-dd}.log");
            var line = $"{DateTimeOffset.Now:O} [{level}] [pid:{Environment.ProcessId}] {message}{Environment.NewLine}";
            lock (_gate)
            {
                File.AppendAllText(file, line);
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
