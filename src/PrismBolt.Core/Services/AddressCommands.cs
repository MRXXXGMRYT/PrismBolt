namespace PrismBolt.Core.Services;

/// <summary>
/// One address-bar command. Commands are typed with a leading colon, e.g. <c>:history</c>.
/// </summary>
public sealed record AddressCommand(
    string Id,
    string Label,
    string Description,
    IReadOnlyList<string> Aliases);

/// <summary>
/// Catalog and parser for the <c>:</c> address-bar command namespace. Parsing lives in
/// Core so the behavior is unit tested; execution is wired by the app.
/// </summary>
public static class AddressCommands
{
    public const char Prefix = ':';

    public static IReadOnlyList<AddressCommand> All { get; } =
    [
        new("settings", "Open settings", "Appearance, search, privacy, and behavior.", ["settings", "prefs", "options"]),
        new("commands", "Show all commands", "List every address-bar command.", ["commands", "help", "?"]),
        new("history", "Open history", "Browse and search visited pages.", ["history"]),
        new("downloads", "Open downloads", "Show current and finished downloads.", ["downloads"]),
        new("bookmarks", "Open bookmarks", "Browse saved bookmarks.", ["bookmarks"]),
        new("pins", "Open pins", "Browse the pinned items panel.", ["pins"]),
        new("playing", "What's playing", "Show tabs that are playing audio or video.", ["playing", "media"]),
        new("extensions", "Manage extensions", "Chrome extensions and userscripts.", ["extensions", "userscripts"]),
        new("passwords", "Open passwords", "Unlock the vault and manage logins.", ["passwords", "vault", "logins"]),
        new("reader", "Reading mode", "Extract the main article from this page.", ["reader", "read"]),
        new("capture", "Capture page", "Save a screenshot (add \"full\" for the whole page).", ["capture", "screenshot"]),
        new("translate", "Translate page", "Translate with Google (opt-in). Add a language code, e.g. :translate es.", ["translate", "googletranslate"]),
        new("private", "New private tab", "Open an isolated private tab.", ["private", "incognito"]),
        new("home", "Go home", "Open the home surface in this tab.", ["home", "newtab"]),
    ];

    public static bool TryParse(string? input, out AddressCommand command, out string argument)
    {
        command = null!;
        argument = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim();
        if (text.Length < 2 || text[0] != Prefix)
        {
            return false;
        }

        var rest = text[1..].Trim();
        if (rest.Length == 0)
        {
            return false;
        }

        var split = rest.IndexOfAny([' ', '\t']);
        var token = split < 0 ? rest : rest[..split];
        argument = split < 0 ? string.Empty : rest[(split + 1)..].Trim();

        foreach (var candidate in All)
        {
            foreach (var alias in candidate.Aliases)
            {
                if (string.Equals(alias, token, StringComparison.OrdinalIgnoreCase))
                {
                    command = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Commands whose name/alias starts with the colon-prefixed fragment.</summary>
    public static IReadOnlyList<AddressCommand> Match(string? fragment)
    {
        if (string.IsNullOrWhiteSpace(fragment) || fragment[0] != Prefix)
        {
            return [];
        }

        var token = fragment[1..].Trim();
        if (token.Length == 0)
        {
            return All;
        }

        return All
            .Where(c => c.Aliases.Any(a => a.StartsWith(token, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }
}
