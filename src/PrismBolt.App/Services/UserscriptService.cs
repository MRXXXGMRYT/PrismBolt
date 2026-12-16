using System.IO;
using System.Text;
using System.Text.Json;
using PrismBolt.Core.Services;

namespace PrismBolt.App.Services;

/// <summary>
/// Manages the local userscript folder. Files are parsed for Greasemonkey metadata and
/// injected into matching documents by every tab. Scripts execute in the page's main world;
/// a failure in one script never stops the others.
/// </summary>
public sealed class UserscriptService
{
    private readonly AppPaths _paths;
    private readonly FileLogger _log;
    private readonly object _sync = new();

    private IReadOnlyList<Userscript> _scripts = [];
    private string _bootstrapScript = string.Empty;
    private int _version;

    public UserscriptService(AppPaths paths, FileLogger log)
    {
        _paths = paths;
        _log = log;
    }

    public string UserscriptsDirectory => Path.Combine(_paths.DataRoot, "userscripts");

    public IReadOnlyList<Userscript> Scripts => _scripts;

    public int Version => _version;

    public event EventHandler? Changed;

    public Task ReloadAsync() => Task.Run(Reload);

    public void Reload()
    {
        try
        {
            Directory.CreateDirectory(UserscriptsDirectory);
            var scripts = new List<Userscript>();
            foreach (var path in Directory.EnumerateFiles(UserscriptsDirectory, "*.js", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var source = File.ReadAllText(path);
                    var parsed = UserscriptParser.Parse(source, Path.GetFileName(path));
                    if (parsed is not null)
                    {
                        scripts.Add(parsed);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.Warn($"Could not read userscript '{Path.GetFileName(path)}': {ex.Message}");
                }
            }

            lock (_sync)
            {
                _scripts = scripts
                    .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _bootstrapScript = BuildBootstrap(_scripts);
                _version++;
            }

            _log.Info($"Userscripts loaded: {scripts.Count}");
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Userscript folder could not be read: {ex.Message}");
        }
    }

    public string GetBootstrapScript()
    {
        lock (_sync)
        {
            return _bootstrapScript;
        }
    }

    public Userscript? Import(string sourcePath)
    {
        try
        {
            Directory.CreateDirectory(UserscriptsDirectory);
            var source = File.ReadAllText(sourcePath);
            var parsed = UserscriptParser.Parse(source, Path.GetFileName(sourcePath));
            if (parsed is null)
            {
                return null;
            }

            var target = UniqueTargetPath(Path.GetFileName(sourcePath));
            File.Copy(sourcePath, target, overwrite: false);
            Reload();
            return UserscriptParser.Parse(source, Path.GetFileName(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Userscript import failed: {ex.Message}");
            return null;
        }
    }

    public bool Delete(Userscript script)
    {
        try
        {
            var path = Path.Combine(UserscriptsDirectory, Path.GetFileName(script.FileName));
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            Reload();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Userscript delete failed: {ex.Message}");
            return false;
        }
    }

    private string UniqueTargetPath(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "script.user.js";
        }

        if (!safeName.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
        {
            safeName += ".user.js";
        }

        var target = Path.Combine(UserscriptsDirectory, safeName);
        var index = 2;
        while (File.Exists(target))
        {
            var stem = Path.GetFileNameWithoutExtension(safeName);
            if (stem.EndsWith(".user", StringComparison.OrdinalIgnoreCase))
            {
                stem = stem[..^".user".Length];
            }

            target = Path.Combine(UserscriptsDirectory, $"{stem} ({index}).user.js");
            index++;
        }

        return target;
    }

    /// <summary>
    /// Builds one document-created bootstrap for every script. Match patterns are evaluated
    /// in page JavaScript so a single registered script can serve all hosts.
    /// </summary>
    internal static string BuildBootstrap(IReadOnlyList<Userscript> scripts)
    {
        if (scripts.Count == 0)
        {
            return string.Empty;
        }

        var payload = JsonSerializer.Serialize(scripts.Select(s => new
        {
            name = s.Name,
            runAt = s.RunAt,
            noFrames = s.NoFrames,
            includes = s.Includes,
            excludes = s.Excludes,
            source = s.Source,
        }));

        var builder = new StringBuilder(payload.Length + 4096);
        builder.Append("""
            (() => {
              if (window.__pbUserscriptsInstalled) { return; }
              window.__pbUserscriptsInstalled = true;
              const scripts = __SCRIPTS__;
              const glob = (pattern, text) => {
                const escaped = pattern.replace(/[.+?^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*');
                try { return new RegExp('^' + escaped + '$' , 'i').test(text); } catch { return false; }
              };
              const hostMatches = (pattern, host) => {
                if (pattern === '*' || !pattern) { return true; }
                if (pattern.startsWith('*.')) {
                  const base = pattern.slice(2);
                  return host === base || host.endsWith('.' + base);
                }
                if (!pattern.includes('*')) { return host.toLowerCase() === pattern.toLowerCase(); }
                return glob(pattern, host);
              };
              const matches = (pattern, url) => {
                if (!pattern) { return false; }
                const text = pattern.trim();
                if (text === '<all_urls>') { return /^(https?|file|ftp):/i.test(url); }
                if (text.length > 2 && text[0] === '/') {
                  const end = text.lastIndexOf('/');
                  if (end > 0) {
                    const flags = text.slice(end + 1);
                    if (/^[ims]*$/.test(flags)) {
                      try { return new RegExp(text.slice(1, end), flags).test(url); } catch { return false; }
                    }
                  }
                }
                let parsed;
                try { parsed = new URL(url); } catch { return glob(text, url); }
                const schemeEnd = text.indexOf('://');
                if (schemeEnd < 0) { return glob(text, url); }
                const scheme = text.slice(0, schemeEnd);
                const rest = text.slice(schemeEnd + 3);
                const slash = rest.indexOf('/');
                const hostPart = slash < 0 ? rest : rest.slice(0, slash);
                const pathPart = slash < 0 ? '/*' : rest.slice(slash);
                if (scheme !== '*' && scheme.toLowerCase() !== parsed.protocol.slice(0, -1).toLowerCase()) { return false; }
                if (scheme === '*' && !/^(https?)$/.test(parsed.protocol.slice(0, -1).toLowerCase())) { return false; }
                if (!hostMatches(hostPart, parsed.hostname)) { return false; }
                return glob(pathPart, parsed.pathname);
              };
              const run = (script) => {
                try {
                  (new Function(script.source))();
                } catch (error) {
                  console.warn('PrismBolt userscript failed: ' + script.name, error);
                }
              };
              for (const script of scripts) {
                if (script.noFrames && window.top !== window) { continue; }
                const url = location.href;
                if (!script.includes.some((pattern) => matches(pattern, url))) { continue; }
                if (script.excludes.some((pattern) => matches(pattern, url))) { continue; }
                if (script.runAt === 'document-start') { run(script); continue; }
                if (script.runAt === 'document-idle') {
                  if (document.readyState === 'complete') { run(script); }
                  else { window.addEventListener('load', () => run(script), { once: true }); }
                  continue;
                }
                if (document.readyState === 'loading') {
                  document.addEventListener('DOMContentLoaded', () => run(script), { once: true });
                } else {
                  run(script);
                }
              }
            })();
            """.Replace("__SCRIPTS__", payload, StringComparison.Ordinal));

        return builder.ToString();
    }
}
