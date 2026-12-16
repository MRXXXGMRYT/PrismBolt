using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PrismBolt.Core.Updater;

namespace PrismBolt.Tests;

public sealed class GitHubReleaseClientTests : IDisposable
{
    private const string FeedUrl = "https://updates.example.test/releases/latest";
    private const string ReleaseJson = """
        {
          "tag_name": "v2.0.0",
          "name": "PrismBolt 2.0.0",
          "body": "Release notes",
          "assets": [
            { "name": "PrismBolt-Setup-2.0.0.exe", "browser_download_url": "https://updates.example.test/PrismBolt-Setup-2.0.0.exe", "size": 4 }
          ]
        }
        """;

    private readonly string _tempDirectory;

    public GitHubReleaseClientTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "PrismBoltTests", "client-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record CapturedRequest(
        string Method,
        Uri? Uri,
        string? Authorization,
        string? UserAgent,
        string? Accept);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public List<CapturedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new CapturedRequest(
                request.Method.Method,
                request.RequestUri,
                request.Headers.Authorization?.ToString(),
                request.Headers.UserAgent.ToString(),
                request.Headers.Accept.ToString()));
            return _handler(request, cancellationToken);
        }
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static (GitHubReleaseClient Client, StubHandler Handler) CreateClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        var stub = new StubHandler(handler);
        var http = new HttpClient(stub) { Timeout = TimeSpan.FromSeconds(30) };
        return (new GitHubReleaseClient(http), stub);
    }

    private sealed class CollectingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = new();

        public void Report(T value) => Values.Add(value);
    }

    [Fact]
    public async Task GetLatestRelease_ParsesResponse_AndSendsHeaders()
    {
        var (client, handler) = CreateClient((_, _) => Task.FromResult(JsonResponse(ReleaseJson)));

        var release = await client.GetLatestReleaseAsync(FeedUrl, "token-123", "PrismBoltUpdater/1.2.3");

        Assert.Equal("v2.0.0", release.TagName);
        Assert.Equal("Release notes", release.Body);
        var asset = Assert.Single(release.Assets);
        Assert.Equal("PrismBolt-Setup-2.0.0.exe", asset.Name);
        Assert.Equal(4, asset.Size);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal(FeedUrl, request.Uri!.ToString());
        Assert.Equal("Bearer token-123", request.Authorization);
        Assert.Equal("PrismBoltUpdater/1.2.3", request.UserAgent);
        Assert.Contains("application/vnd.github+json", request.Accept);
    }

    [Fact]
    public async Task GetLatestRelease_OmitsAuthorizationWhenNoToken()
    {
        var (client, handler) = CreateClient((_, _) => Task.FromResult(JsonResponse(ReleaseJson)));

        await client.GetLatestReleaseAsync(FeedUrl, null, "PrismBoltUpdater/1.0.0");

        Assert.Null(Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task GetLatestRelease_NonSuccessStatus_ThrowsWithGuidance()
    {
        foreach (var (status, expected) in new[]
                 {
                     (HttpStatusCode.NotFound, "HTTP 404"),
                     (HttpStatusCode.Forbidden, "HTTP 403"),
                     (HttpStatusCode.Unauthorized, "HTTP 401"),
                     (HttpStatusCode.InternalServerError, "HTTP 500"),
                 })
        {
            var (client, _) = CreateClient((_, _) => Task.FromResult(JsonResponse("{}", status)));

            var ex = await Assert.ThrowsAsync<UpdateException>(() =>
                client.GetLatestReleaseAsync(FeedUrl, null, "PrismBoltUpdater/1.0.0"));

            Assert.Contains(expected, ex.Message);
            if (status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                Assert.Contains("PRISMBOLT_UPDATE_TOKEN", ex.Message);
            }
        }
    }

    [Fact]
    public async Task GetLatestRelease_RejectsInvalidUrls()
    {
        var (client, _) = CreateClient((_, _) => Task.FromResult(JsonResponse(ReleaseJson)));

        await Assert.ThrowsAsync<UpdateException>(() => client.GetLatestReleaseAsync("ftp://example.test/feed", null, "ua"));
        await Assert.ThrowsAsync<UpdateException>(() => client.GetLatestReleaseAsync("not a url", null, "ua"));
        await Assert.ThrowsAsync<UpdateException>(() => client.GetLatestReleaseAsync("", null, "ua"));
    }

    [Fact]
    public async Task GetLatestRelease_WrapsNetworkAndTimeoutErrors()
    {
        var (networkClient, _) = CreateClient((_, _) => throw new HttpRequestException("offline"));
        var networkEx = await Assert.ThrowsAsync<UpdateException>(() =>
            networkClient.GetLatestReleaseAsync(FeedUrl, null, "ua"));
        Assert.Contains("Could not reach", networkEx.Message);

        var (timeoutClient, _) = CreateClient((_, _) =>
            throw new TaskCanceledException("timed out", null, new CancellationToken(false)));
        var timeoutEx = await Assert.ThrowsAsync<UpdateException>(() =>
            timeoutClient.GetLatestReleaseAsync(FeedUrl, null, "ua"));
        Assert.Contains("timed out", timeoutEx.Message);
    }

    [Fact]
    public async Task GetLatestRelease_CallerCancellationPropagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (client, _) = CreateClient((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(JsonResponse(ReleaseJson));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetLatestReleaseAsync(FeedUrl, null, "ua", cts.Token));
    }

    [Fact]
    public async Task GetLatestRelease_InvalidJson_ThrowsUpdateException()
    {
        var (client, _) = CreateClient((_, _) => Task.FromResult(JsonResponse("{not valid")));

        await Assert.ThrowsAsync<UpdateException>(() => client.GetLatestReleaseAsync(FeedUrl, null, "ua"));
    }

    [Fact]
    public async Task DownloadInstaller_WritesFile_ReportsProgress_AndSendsHeaders()
    {
        var data = new byte[150_000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i % 251);
        }

        var (client, handler) = CreateClient((request, _) =>
        {
            Assert.Contains("application/octet-stream", request.Headers.Accept.ToString());
            var content = new ByteArrayContent(data);
            content.Headers.ContentLength = data.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        var destination = Path.Combine(_tempDirectory, "downloads", "setup.exe");
        var progress = new CollectingProgress<UpdateDownloadProgress>();

        await client.DownloadInstallerAsync(
            "https://updates.example.test/setup.exe",
            destination,
            "token-xyz",
            progress);

        Assert.Equal(data, await File.ReadAllBytesAsync(destination));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer token-xyz", request.Authorization);
        Assert.Equal("PrismBoltUpdater", request.UserAgent);

        Assert.NotEmpty(progress.Values);
        Assert.Equal(0, progress.Values[0].BytesReceived);
        Assert.Equal(data.Length, progress.Values[0].TotalBytes);
        Assert.Equal(data.Length, progress.Values[^1].BytesReceived);
        Assert.Equal(100, progress.Values[^1].Percent);
        Assert.True(progress.Values.Count > 2);
        Assert.All(progress.Values, p => Assert.Equal(data.Length, p.TotalBytes));
    }

    [Fact]
    public async Task DownloadInstaller_NonSuccess_ThrowsAndLeavesNoFile()
    {
        var (client, _) = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

        var destination = Path.Combine(_tempDirectory, "downloads", "missing.exe");

        var ex = await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync("https://updates.example.test/missing.exe", destination));

        Assert.Contains("HTTP 404", ex.Message);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task DownloadInstaller_ValidatesUrl_AndWrapsErrors()
    {
        var (client, _) = CreateClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        await Assert.ThrowsAsync<UpdateException>(() =>
            client.DownloadInstallerAsync("file:///c:/setup.exe", Path.Combine(_tempDirectory, "a.exe")));

        var (networkClient, _) = CreateClient((_, _) => throw new HttpRequestException("offline"));
        var networkEx = await Assert.ThrowsAsync<UpdateException>(() =>
            networkClient.DownloadInstallerAsync("https://updates.example.test/a.exe", Path.Combine(_tempDirectory, "a.exe")));
        Assert.Contains("Could not download", networkEx.Message);

        var (timeoutClient, _) = CreateClient((_, _) =>
            throw new TaskCanceledException("timed out", null, new CancellationToken(false)));
        var timeoutEx = await Assert.ThrowsAsync<UpdateException>(() =>
            timeoutClient.DownloadInstallerAsync("https://updates.example.test/a.exe", Path.Combine(_tempDirectory, "a.exe")));
        Assert.Contains("timed out", timeoutEx.Message);
    }

    [Fact]
    public async Task DownloadInstaller_CancellationPropagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (client, _) = CreateClient((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.DownloadInstallerAsync(
                "https://updates.example.test/a.exe",
                Path.Combine(_tempDirectory, "a.exe"),
                cancellationToken: cts.Token));
    }

    [Fact]
    public async Task DownloadString_SendsToken_AndReturnsContent()
    {
        var (client, handler) = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("abc123  PrismBolt-Setup.exe\n"),
            }));

        var text = await client.DownloadStringAsync("https://updates.example.test/SHA256SUMS.txt", "manifest-token");

        Assert.Contains("PrismBolt-Setup.exe", text);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer manifest-token", request.Authorization);
    }

    [Fact]
    public async Task DownloadString_HandlesErrors()
    {
        var (notFound, _) = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        var notFoundEx = await Assert.ThrowsAsync<UpdateException>(() =>
            notFound.DownloadStringAsync("https://updates.example.test/SHA256SUMS.txt", null));
        Assert.Contains("HTTP 404", notFoundEx.Message);

        var (network, _) = CreateClient((_, _) => throw new HttpRequestException("offline"));
        await Assert.ThrowsAsync<UpdateException>(() =>
            network.DownloadStringAsync("https://updates.example.test/SHA256SUMS.txt", null));

        var (timeout, _) = CreateClient((_, _) =>
            throw new TaskCanceledException("timed out", null, new CancellationToken(false)));
        var timeoutEx = await Assert.ThrowsAsync<UpdateException>(() =>
            timeout.DownloadStringAsync("https://updates.example.test/SHA256SUMS.txt", null));
        Assert.Contains("timed out", timeoutEx.Message);

        await Assert.ThrowsAsync<UpdateException>(() =>
            notFound.DownloadStringAsync("ftp://updates.example.test/SHA256SUMS.txt", null));
    }

    [Fact]
    public async Task Client_DisposesOwnedHttpClientOnly()
    {
        using var owned = new GitHubReleaseClient();
        owned.Dispose();

        var stub = new StubHandler((_, _) => Task.FromResult(JsonResponse(ReleaseJson)));
        using var http = new HttpClient(stub);
        var borrowed = new GitHubReleaseClient(http);
        borrowed.Dispose();

        // The externally supplied HttpClient must remain usable after the wrapper is disposed.
        var response = await http.GetAsync(FeedUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
