using System.Net.Http;
using PrismBolt.Core.Models;
using PrismBolt.Core.Services;
using PrismBolt.Data;

namespace PrismBolt.App.Services;

/// <summary>Fetches and parses RSS/Atom feeds and stores their entries in the profile database.</summary>
public sealed class LiveFeedService
{
    private static readonly HttpClient Http = CreateClient();
    private readonly FileLogger _log;

    public LiveFeedService(FileLogger log)
    {
        _log = log;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = true,
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PrismBolt/1.0");
        return client;
    }

    public async Task<(int Updated, int NewEntries)> RefreshAsync(
        long folderId,
        string feedUrl,
        PinRepository pins,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(feedUrl))
        {
            return (0, 0);
        }

        try
        {
            using var response = await Http.GetAsync(feedUrl, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var parsed = FeedParser.Parse(xml, 100);
            if (parsed.Count == 0)
            {
                return (0, 0);
            }

            var added = await pins.RefreshLiveFeedAsync(folderId, parsed, DateTimeOffset.UtcNow, 100).ConfigureAwait(false);
            return (parsed.Count, added);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _log.Warn($"Feed refresh failed for {feedUrl}: {ex.Message}");
            return (0, 0);
        }
    }

    public async Task<int> RefreshAllAsync(
        IReadOnlyList<PinnedItem> items,
        PinRepository pins,
        CancellationToken cancellationToken = default)
    {
        var totalAdded = 0;
        foreach (var item in items.Where(i => i.Kind == PinnedItemKind.LiveFeed))
        {
            var result = await RefreshAsync(item.Id, item.Url, pins, cancellationToken).ConfigureAwait(false);
            totalAdded += result.NewEntries;
        }

        return totalAdded;
    }
}
