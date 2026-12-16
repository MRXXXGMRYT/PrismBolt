using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismBolt.Core.AdBlock;

/// <summary>
/// A compact EasyList/EasyPrivacy-compatible filter engine. Network rules are indexed by
/// host anchor and by a distinctive URL token, so a request only evaluates a small
/// candidate set. Element-hiding rules are compiled into a stylesheet per host.
/// </summary>
public sealed class AdBlockEngine
{
    public static AdBlockEngine Empty { get; } = new([], [], []);

    private readonly Dictionary<string, List<NetworkRule>> _blockHosts;
    private readonly Dictionary<string, List<NetworkRule>> _blockTokens;
    private readonly List<NetworkRule> _blockFallback;
    private readonly Dictionary<string, List<NetworkRule>> _exceptionHosts;
    private readonly Dictionary<string, List<NetworkRule>> _exceptionTokens;
    private readonly List<NetworkRule> _exceptionFallback;
    private readonly List<CosmeticRule> _cosmetic;
    private readonly ConcurrentDictionary<string, string> _cosmeticCache = new(StringComparer.OrdinalIgnoreCase);

    public int NetworkRuleCount { get; }

    public int CosmeticRuleCount => _cosmetic.Count;

    private AdBlockEngine(
        List<NetworkRule> blockRules,
        List<NetworkRule> exceptionRules,
        List<CosmeticRule> cosmetic)
    {
        _cosmetic = cosmetic;
        _blockHosts = [];
        _blockTokens = [];
        _blockFallback = [];
        _exceptionHosts = [];
        _exceptionTokens = [];
        _exceptionFallback = [];

        Index(blockRules, _blockHosts, _blockTokens, _blockFallback);
        Index(exceptionRules, _exceptionHosts, _exceptionTokens, _exceptionFallback);
        NetworkRuleCount = blockRules.Count + exceptionRules.Count;
    }

    public static AdBlockEngine Build(IEnumerable<string> lines, Action<string>? warn = null)
    {
        var blocks = new List<NetworkRule>();
        var exceptions = new List<NetworkRule>();
        var cosmetic = new List<CosmeticRule>();
        var badFilters = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '!' || (line[0] == '[' && line[^1] == ']'))
            {
                continue;
            }

            if (TryParseCosmetic(line, out var cosmeticRule))
            {
                if (cosmeticRule is not null)
                {
                    cosmetic.Add(cosmeticRule);
                }

                continue;
            }

            var parsed = NetworkRule.Parse(line, out var badFilterKey);
            if (badFilterKey is not null)
            {
                badFilters.Add(badFilterKey);
                continue;
            }

            if (parsed is null)
            {
                continue;
            }

            if (parsed.IsException)
            {
                exceptions.Add(parsed);
            }
            else
            {
                blocks.Add(parsed);
            }
        }

        if (badFilters.Count > 0)
        {
            blocks.RemoveAll(rule => badFilters.Contains(rule.Key));
            exceptions.RemoveAll(rule => badFilters.Contains(rule.Key));
        }

        warn?.Invoke($"Ad-block engine built: {blocks.Count} block, {exceptions.Count} exception, {cosmetic.Count} cosmetic rules.");
        return new AdBlockEngine(blocks, exceptions, cosmetic);
    }

    public static AdBlockEngine Build(IEnumerable<string> easylist, IEnumerable<string> easyprivacy, Action<string>? warn = null)
    {
        var combined = new List<string>();
        combined.AddRange(easylist);
        combined.AddRange(easyprivacy);
        return Build(combined, warn);
    }

    /// <summary>
    /// Returns true when a network request must be blocked. Exceptions win over normal
    /// rules; an <c>important</c> block rule wins over exceptions.
    /// </summary>
    public bool ShouldBlock(Uri requestUri, Uri? documentUri, AdBlockResourceType type)
    {
        if (requestUri is null || !requestUri.IsAbsoluteUri)
        {
            return false;
        }

        var url = NormalizeUrl(requestUri);
        var host = requestUri.Host.ToLowerInvariant();
        var documentHost = documentUri?.Host.ToLowerInvariant();
        var thirdParty = IsThirdParty(host, documentHost);
        var block = FindMatch(_blockHosts, _blockTokens, _blockFallback, url, host, documentUri, type, thirdParty);
        if (block is null)
        {
            return false;
        }

        if (block.Important)
        {
            return true;
        }

        return FindMatch(_exceptionHosts, _exceptionTokens, _exceptionFallback, url, host, documentUri, type, thirdParty) is null;
    }

    /// <summary>CSS that hides cosmetic-filter matches for a host. Cached per host.</summary>
    public string BuildCosmeticCss(string? host)
    {
        var normalized = host?.Trim().ToLowerInvariant() ?? string.Empty;
        if (_cosmetic.Count == 0)
        {
            return string.Empty;
        }

        if (_cosmeticCache.Count > 500)
        {
            _cosmeticCache.Clear();
        }

        return _cosmeticCache.GetOrAdd(normalized, BuildCosmeticCssCore);
    }

    /// <summary>True when any element-hiding rule applies to the host.</summary>
    public bool HasCosmeticRules(string? host) =>
        _cosmetic.Count > 0 && BuildCosmeticCss(host).Length > 0;

    private string BuildCosmeticCssCore(string host)
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        var exceptions = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rule in _cosmetic)
        {
            if (!rule.AppliesTo(host))
            {
                continue;
            }

            if (rule.IsException)
            {
                exceptions.Add(rule.Selector);
            }
            else
            {
                allowed.Add(rule.Selector);
            }
        }

        allowed.ExceptWith(exceptions);
        if (allowed.Count == 0)
        {
            return string.Empty;
        }

        var css = new StringBuilder(allowed.Count * 32);
        foreach (var selector in allowed)
        {
            css.Append(selector).Append("{display:none !important}\n");
        }

        return css.ToString();
    }

    private static NetworkRule? FindMatch(
        Dictionary<string, List<NetworkRule>> hostBuckets,
        Dictionary<string, List<NetworkRule>> tokenBuckets,
        List<NetworkRule> fallback,
        string url,
        string host,
        Uri? documentUri,
        AdBlockResourceType type,
        bool thirdParty)
    {
        var hostCandidates = HostCandidates(host);
        foreach (var candidate in hostCandidates)
        {
            if (hostBuckets.TryGetValue(candidate, out var rules))
            {
                foreach (var rule in rules)
                {
                    if (rule.Matches(url, host, documentUri, type, thirdParty))
                    {
                        return rule;
                    }
                }
            }
        }

        var seen = new HashSet<NetworkRule>();
        foreach (var token in Tokenize(url))
        {
            if (!tokenBuckets.TryGetValue(token, out var rules))
            {
                continue;
            }

            foreach (var rule in rules)
            {
                if (seen.Add(rule) && rule.Matches(url, host, documentUri, type, thirdParty))
                {
                    return rule;
                }
            }
        }

        foreach (var rule in fallback)
        {
            if (rule.Matches(url, host, documentUri, type, thirdParty))
            {
                return rule;
            }
        }

        return null;
    }

    private static IEnumerable<string> HostCandidates(string host)
    {
        yield return host;
        var index = host.IndexOf('.');
        while (index >= 0 && index + 1 < host.Length)
        {
            host = host[(index + 1)..];
            yield return host;
            index = host.IndexOf('.');
        }
    }

    private static IEnumerable<string> Tokenize(string url)
    {
        var start = -1;
        for (var i = 0; i < url.Length; i++)
        {
            var c = url[i];
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                if (start < 0)
                {
                    start = i;
                }
            }
            else if (start >= 0)
            {
                if (i - start >= 3)
                {
                    yield return url[start..i];
                }

                start = -1;
            }
        }

        if (start >= 0 && url.Length - start >= 3)
        {
            yield return url[start..];
        }
    }

    private static string NormalizeUrl(Uri uri)
    {
        var port = uri.IsDefaultPort ? string.Empty : $":{uri.Port}";
        return $"{uri.Scheme}://{uri.Host}{port}{uri.PathAndQuery}".ToLowerInvariant();
    }

    private static void Index(
        List<NetworkRule> rules,
        Dictionary<string, List<NetworkRule>> hostBuckets,
        Dictionary<string, List<NetworkRule>> tokenBuckets,
        List<NetworkRule> fallback)
    {
        foreach (var rule in rules)
        {
            if (rule.Host is not null)
            {
                Add(hostBuckets, rule.Host, rule);
            }
            else if (rule.Token is not null)
            {
                Add(tokenBuckets, rule.Token, rule);
            }
            else
            {
                fallback.Add(rule);
            }
        }
    }

    private static void Add(Dictionary<string, List<NetworkRule>> buckets, string key, NetworkRule rule)
    {
        if (!buckets.TryGetValue(key, out var list))
        {
            list = [];
            buckets[key] = list;
        }

        list.Add(rule);
    }

    internal static bool IsThirdParty(string requestHost, string? documentHost)
    {
        if (string.IsNullOrWhiteSpace(documentHost))
        {
            return false;
        }

        return !string.Equals(
            RegistrableDomain(requestHost),
            RegistrableDomain(documentHost),
            StringComparison.OrdinalIgnoreCase);
    }

    internal static string RegistrableDomain(string host)
    {
        var labels = host.Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length <= 2)
        {
            return host.Trim('.');
        }

        var lastTwo = $"{labels[^2]}.{labels[^1]}";
        if (TwoLevelSuffixes.Contains(lastTwo) && labels.Length >= 3)
        {
            return $"{labels[^3]}.{lastTwo}";
        }

        return lastTwo;
    }

    private static readonly HashSet<string> TwoLevelSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "me.uk", "ltd.uk", "plc.uk",
        "com.au", "net.au", "org.au", "edu.au", "gov.au",
        "co.nz", "net.nz", "org.nz",
        "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp",
        "com.br", "net.br", "org.br",
        "com.cn", "net.cn", "org.cn", "gov.cn",
        "com.mx", "com.ar", "com.tr", "com.sg", "com.hk", "com.tw", "com.my",
        "co.in", "net.in", "org.in",
        "co.za", "org.za",
        "co.kr", "or.kr",
        "co.il", "org.il",
        "com.pl", "net.pl", "org.pl",
        "co.id", "or.id",
        "com.ua", "net.ua", "org.ua",
    };

    private static bool TryParseCosmetic(string line, out CosmeticRule? rule)
    {
        rule = null;

        var exceptionIndex = line.IndexOf("#@#", StringComparison.Ordinal);
        var includeIndex = line.IndexOf("##", StringComparison.Ordinal);
        var markerIndex = exceptionIndex >= 0 ? exceptionIndex : includeIndex;
        if (markerIndex < 0)
        {
            return false;
        }

        // Extended syntax (scriptlets, style injection, xpath, snippets) is not executed.
        if (line.Contains("#?#", StringComparison.Ordinal)
            || line.Contains("#$#", StringComparison.Ordinal)
            || line.Contains("#%#", StringComparison.Ordinal))
        {
            return true;
        }

        var isException = exceptionIndex >= 0;
        var selector = line[(markerIndex + (isException ? 3 : 2))..].Trim();
        if (selector.Length == 0
            || selector.StartsWith("+js(", StringComparison.Ordinal)
            || selector.StartsWith('{')
            || selector.Contains(":contains(", StringComparison.Ordinal)
            || selector.Contains(":style(", StringComparison.Ordinal)
            || selector.Contains(":xpath(", StringComparison.Ordinal)
            || selector.Contains('{') || selector.Contains('}'))
        {
            return true;
        }

        var domainsPart = line[..markerIndex];
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in domainsPart.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var domain = part.Trim();
            if (domain.Length == 0 || domain == "*")
            {
                continue;
            }

            if (domain[0] == '~')
            {
                domain = domain[1..];
                if (domain.Length > 0 && !domain.Contains('*'))
                {
                    excluded.Add(domain);
                }
            }
            else if (!domain.Contains('*'))
            {
                domains.Add(domain);
            }
        }

        rule = new CosmeticRule(selector, domains, excluded, isException);
        return true;
    }

    private sealed class CosmeticRule(
        string selector,
        HashSet<string> domains,
        HashSet<string> excluded,
        bool isException)
    {
        public string Selector { get; } = selector;
        public bool IsException { get; } = isException;

        public bool AppliesTo(string host)
        {
            if (excluded.Count > 0 && excluded.Any(domain => DomainMatches(host, domain)))
            {
                return false;
            }

            return domains.Count == 0 || domains.Any(domain => DomainMatches(host, domain));
        }

        private static bool DomainMatches(string host, string domain) =>
            host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class NetworkRule
    {
        private Lazy<Regex>? _regex;

        public string Key { get; private init; } = string.Empty;
        public string? Host { get; private init; }
        public string? Token { get; private init; }
        public string? SimpleContains { get; private init; }
        public string Rest { get; private init; } = string.Empty;
        public bool IsException { get; private init; }
        public bool Important { get; private init; }
        public bool? ThirdParty { get; private init; }
        public HashSet<string> IncludeDomains { get; private init; } = [];
        public HashSet<string> ExcludeDomains { get; private init; } = [];
        public HashSet<AdBlockResourceType> IncludeTypes { get; private init; } = [];
        public HashSet<AdBlockResourceType> ExcludeTypes { get; private init; } = [];
        public string Pattern { get; private init; } = string.Empty;

        private NetworkRule()
        {
        }

        public static NetworkRule? Parse(string line, out string? badFilterKey)
        {
            badFilterKey = null;

            var isException = line.StartsWith("@@", StringComparison.Ordinal);
            var rawPattern = isException ? line[2..] : line;
            var split = SplitOptions(rawPattern, out var pattern, out var options);
            if (!split || pattern.Length == 0)
            {
                return null;
            }

            if (!TryParseOptions(options, out var parsedOptions))
            {
                return null;
            }

            var key = (isException ? "@@" : string.Empty) + pattern + "$" + parsedOptions.StableKey;
            if (parsedOptions.BadFilter)
            {
                badFilterKey = key;
                return null;
            }

            string? hostAnchor = null;
            var rest = pattern;
            if (pattern.StartsWith("||", StringComparison.Ordinal))
            {
                var body = pattern[2..];
                var end = body.IndexOfAny(['^', '/', '*', '?', '#', ':']);
                var hostPart = end < 0 ? body : body[..end];
                if (hostPart.Length > 0 && !hostPart.Contains('*') && hostPart.Contains('.'))
                {
                    hostAnchor = hostPart.ToLowerInvariant();
                    rest = end < 0 ? string.Empty : body[end..];
                }
            }

            var token = TokenOf(pattern);
            var simpleContains = hostAnchor is not null
                ? (rest.Length == 0 || rest == "^" ? null : IsSimple(rest) ? rest.ToLowerInvariant() : null)
                : IsSimple(pattern) ? pattern.ToLowerInvariant() : null;

            var important = parsedOptions.Important;
            var regex = hostAnchor is not null || simpleContains is null
                ? new Lazy<Regex>(
                    () => BuildRegex(pattern, parsedOptions.MatchCase),
                    LazyThreadSafetyMode.ExecutionAndPublication)
                : null;

            return new NetworkRule
            {
                Key = key,
                Host = hostAnchor,
                Rest = rest,
                Token = hostAnchor is null ? token : null,
                SimpleContains = simpleContains,
                IsException = isException,
                Important = important,
                ThirdParty = parsedOptions.ThirdParty,
                IncludeDomains = parsedOptions.IncludeDomains,
                ExcludeDomains = parsedOptions.ExcludeDomains,
                IncludeTypes = parsedOptions.IncludeTypes,
                ExcludeTypes = parsedOptions.ExcludeTypes,
                Pattern = pattern,
                _regex = regex,
            };
        }

        public bool Matches(
            string url,
            string host,
            Uri? documentUri,
            AdBlockResourceType type,
            bool thirdParty)
        {
            if (IncludeDomains.Count > 0)
            {
                var documentHost = documentUri?.Host;
                if (string.IsNullOrWhiteSpace(documentHost)
                    || !IncludeDomains.Any(domain => DomainMatches(documentHost, domain)))
                {
                    return false;
                }
            }

            if (ExcludeDomains.Count > 0)
            {
                var documentHost = documentUri?.Host;
                if (!string.IsNullOrWhiteSpace(documentHost)
                    && ExcludeDomains.Any(domain => DomainMatches(documentHost, domain)))
                {
                    return false;
                }
            }

            if (IncludeTypes.Count > 0 && !IncludeTypes.Contains(type))
            {
                return false;
            }

            if (ExcludeTypes.Contains(type))
            {
                return false;
            }

            if (ThirdParty.HasValue && ThirdParty.Value != thirdParty)
            {
                return false;
            }

            if (Host is not null && !HostMatches(host))
            {
                return false;
            }

            if (SimpleContains is not null)
            {
                return url.Contains(SimpleContains, StringComparison.Ordinal);
            }

            if (Host is not null && (Rest.Length == 0 || Rest == "^"))
            {
                return true;
            }

            try
            {
                return _regex?.Value.IsMatch(url) == true;
            }
            catch (RegexMatchTimeoutException)
            {
                Debug.WriteLine($"Ad-block rule timed out: {Pattern}");
                return false;
            }
        }

        private bool HostMatches(string host) =>
            host.Equals(Host, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + Host, StringComparison.OrdinalIgnoreCase);

        private static bool DomainMatches(string host, string domain) =>
            host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

        private static bool IsSimple(string pattern) =>
            pattern.IndexOfAny(['*', '^', '|']) < 0;

        private static string? TokenOf(string pattern)
        {
            var best = string.Empty;
            var start = -1;
            for (var i = 0; i <= pattern.Length; i++)
            {
                var c = i < pattern.Length ? char.ToLowerInvariant(pattern[i]) : ' ';
                var isTokenChar = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (isTokenChar)
                {
                    if (start < 0)
                    {
                        start = i;
                    }
                }
                else if (start >= 0)
                {
                    if (i - start > best.Length)
                    {
                        best = pattern.Substring(start, i - start).ToLowerInvariant();
                    }

                    start = -1;
                }
            }

            return best.Length >= 4 ? best : null;
        }

        private static bool TryParseOptions(string[] options, out ParsedOptions parsed)
        {
            parsed = new ParsedOptions();

            if (options.Length == 0)
            {
                return true;
            }

            var includeTypes = new HashSet<AdBlockResourceType>();
            var excludeTypes = new HashSet<AdBlockResourceType>();
            var includeDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var excludeDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stable = new List<string>();

            foreach (var raw in options)
            {
                var option = raw.Trim();
                if (option.Length == 0)
                {
                    continue;
                }

                if (option.Equals("badfilter", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.BadFilter = true;
                    continue;
                }

                stable.Add(option.ToLowerInvariant());

                if (option.Equals("important", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.Important = true;
                    continue;
                }

                if (option.Equals("match-case", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.MatchCase = true;
                    continue;
                }

                if (option.Equals("third-party", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.ThirdParty = true;
                    continue;
                }

                if (option.Equals("~third-party", StringComparison.OrdinalIgnoreCase))
                {
                    parsed.ThirdParty = false;
                    continue;
                }

                if (option.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (option.StartsWith("domain=", StringComparison.OrdinalIgnoreCase)
                    || option.StartsWith("~domain=", StringComparison.OrdinalIgnoreCase))
                {
                    var negated = option[0] == '~';
                    var value = option[(option.IndexOf('=') + 1)..];
                    foreach (var domain in value.Split('|', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var trimmed = domain.Trim().TrimStart('~');
                        if (trimmed.Length == 0)
                        {
                            continue;
                        }

                        if (negated || domain.TrimStart().StartsWith('~'))
                        {
                            excludeDomains.Add(trimmed);
                        }
                        else
                        {
                            includeDomains.Add(trimmed);
                        }
                    }

                    continue;
                }

                var negatedType = option[0] == '~';
                var typeName = negatedType ? option[1..] : option;
                if (TryMapType(typeName, out var type))
                {
                    if (negatedType)
                    {
                        excludeTypes.Add(type);
                    }
                    else
                    {
                        includeTypes.Add(type);
                    }

                    continue;
                }

                // Unsupported modifiers (csp, redirect, popup, elemhide, removeparam, ...)
                // are dropped rather than risking over-blocking.
                return false;
            }

            parsed.IncludeDomains = includeDomains;
            parsed.ExcludeDomains = excludeDomains;
            parsed.IncludeTypes = includeTypes;
            parsed.ExcludeTypes = excludeTypes;
            parsed.StableKey = string.Join(',', stable.OrderBy(s => s, StringComparer.Ordinal));
            return true;
        }

        private static bool TryMapType(string name, out AdBlockResourceType type)
        {
            switch (name.ToLowerInvariant())
            {
                case "document":
                    type = AdBlockResourceType.Document;
                    return true;
                case "subdocument":
                    type = AdBlockResourceType.Subdocument;
                    return true;
                case "stylesheet":
                    type = AdBlockResourceType.Stylesheet;
                    return true;
                case "script":
                    type = AdBlockResourceType.Script;
                    return true;
                case "image":
                    type = AdBlockResourceType.Image;
                    return true;
                case "font":
                    type = AdBlockResourceType.Font;
                    return true;
                case "media":
                    type = AdBlockResourceType.Media;
                    return true;
                case "object":
                case "object-subrequest":
                    type = AdBlockResourceType.Other;
                    return true;
                case "xmlhttprequest":
                case "xhr":
                    type = AdBlockResourceType.Xhr;
                    return true;
                case "websocket":
                    type = AdBlockResourceType.Websocket;
                    return true;
                case "ping":
                    type = AdBlockResourceType.Ping;
                    return true;
                case "other":
                    type = AdBlockResourceType.Other;
                    return true;
                default:
                    type = AdBlockResourceType.Other;
                    return false;
            }
        }

        private static bool SplitOptions(string raw, out string pattern, out string[] options)
        {
            pattern = raw;
            options = [];

            var index = raw.LastIndexOf('$');
            if (index <= 0 || index == raw.Length - 1)
            {
                return true;
            }

            var candidate = raw[(index + 1)..];
            var parts = candidate.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return true;
            }

            foreach (var part in parts)
            {
                var name = part.Trim().TrimStart('~');
                var equals = name.IndexOf('=');
                if (equals >= 0)
                {
                    name = name[..equals];
                }

                if (!IsKnownOption(name))
                {
                    return true;
                }
            }

            pattern = raw[..index];
            options = parts;
            return true;
        }

        private static bool IsKnownOption(string name) =>
            name.ToLowerInvariant() is
                "document" or "subdocument" or "stylesheet" or "script" or "image" or "font"
                or "media" or "object" or "object-subrequest" or "xmlhttprequest" or "xhr"
                or "websocket" or "ping" or "other" or "third-party" or "domain"
                or "important" or "match-case" or "badfilter" or "all"
                or "popup" or "csp" or "redirect" or "redirect-rule" or "removeparam"
                or "rewrite" or "generichide" or "elemhide" or "specifichide" or "ehide"
                or "shide" or "empty" or "mp4" or "webrtc" or "header" or "permissions"
                or "replace" or "urltransform";

        private static Regex BuildRegex(string pattern, bool matchCase)
        {
            var body = pattern;
            var prefix = string.Empty;
            var suffix = string.Empty;

            if (body.StartsWith("||", StringComparison.Ordinal))
            {
                body = body[2..];
                prefix = "^(?:[a-z][a-z0-9+.\\-]*:)?//(?:[^/?#]*\\.)?";
                if (body.Contains('*') || body.Contains('/') || body.Contains('^'))
                {
                    // Keep the host prefix; wildcards in the host are matched by the body.
                }
            }
            else if (body.StartsWith('|'))
            {
                body = body[1..];
                prefix = "^";
            }

            if (body.EndsWith('|'))
            {
                body = body[..^1];
                suffix = "$";
            }

            var builder = new StringBuilder(prefix.Length + (body.Length * 2) + suffix.Length);
            builder.Append(prefix);
            foreach (var c in body)
            {
                switch (c)
                {
                    case '*':
                        builder.Append(".*");
                        break;
                    case '^':
                        builder.Append("(?:[^a-z0-9_\\-.%]|$)");
                        break;
                    default:
                        builder.Append(Regex.Escape(c.ToString()));
                        break;
                }
            }

            builder.Append(suffix);
            var regexOptions = RegexOptions.CultureInvariant;
            if (!matchCase)
            {
                regexOptions |= RegexOptions.IgnoreCase;
            }

            return new Regex(builder.ToString(), regexOptions, TimeSpan.FromMilliseconds(50));
        }

        private sealed class ParsedOptions
        {
            public bool Important { get; set; }
            public bool MatchCase { get; set; }
            public bool BadFilter { get; set; }
            public bool? ThirdParty { get; set; }
            public HashSet<string> IncludeDomains { get; set; } = [];
            public HashSet<string> ExcludeDomains { get; set; } = [];
            public HashSet<AdBlockResourceType> IncludeTypes { get; set; } = [];
            public HashSet<AdBlockResourceType> ExcludeTypes { get; set; } = [];
            public string StableKey { get; set; } = string.Empty;
        }
    }
}
