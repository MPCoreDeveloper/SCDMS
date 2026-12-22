using System.Net;
using System.Text;
using Scdms.Models;
using Scdms.Services;

namespace Scdms.Tests;

public sealed class UpdateCheckServiceTests : IDisposable
{
    private readonly string _cacheDirectory =
        Path.Combine(Path.GetTempPath(), "scdms-updatecheck-" + Guid.NewGuid().ToString("N"));

    private readonly StubHandler _handler = new();

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_cacheDirectory))
            {
                Directory.Delete(_cacheDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp cleanup only.
        }
    }

    [Fact]
    public async Task CheckAsync_ReportsNewerReleaseAndReusesTheCacheForTheSameBuild()
    {
        _handler.Tag = "v99.99.99";

        UpdateCheckResult first = await CreateService().CheckAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(first.UpdateAvailable);
        Assert.Equal(ScdmsVersion.Current, first.CurrentVersion);
        Assert.Equal("99.99.99", first.LatestVersion);
        Assert.Equal("https://example.test/releases/99.99.99", first.ReleaseUrl);
        Assert.Equal(1, _handler.Requests);

        UpdateCheckResult cached = await CreateService().CheckAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(cached.UpdateAvailable);
        Assert.Equal(1, _handler.Requests);
    }

    [Fact]
    public async Task CheckAsync_IgnoresACacheWrittenByAnotherBuild()
    {
        // The banner used to survive an upgrade for up to 24 hours because the cache was served
        // without comparing the build that wrote it with the running version.
        Directory.CreateDirectory(_cacheDirectory);
        File.WriteAllText(
            Path.Combine(_cacheDirectory, "update-check.json"),
            $$"""
              {"updateAvailable":true,"currentVersion":"0.0.0-old","latestVersion":"99.99.99","releaseUrl":"https://example.test/old","checkedAtUtc":"{{DateTimeOffset.UtcNow:O}}"}
              """);
        _handler.Tag = "v" + ScdmsVersion.Current;

        UpdateCheckResult result = await CreateService().CheckAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, _handler.Requests);
        Assert.False(result.UpdateAvailable);
        Assert.Equal(ScdmsVersion.Current, result.CurrentVersion);
    }

    [Fact]
    public async Task CheckAsync_DoesNotOfferAnOlderOrEqualRelease()
    {
        _handler.Tag = "v" + ScdmsVersion.Current;

        UpdateCheckResult result = await CreateService().CheckAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.UpdateAvailable);
        Assert.Equal(ScdmsVersion.Current, result.LatestVersion);
    }

    private GitHubUpdateCheckService CreateService() =>
        new(new HttpClient(_handler), new ScdmsOptions(), _cacheDirectory);

    private sealed class StubHandler : HttpMessageHandler
    {
        public string Tag { get; set; } = "v0.0.1";

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            string json = $$"""
                            {"tag_name":"{{Tag}}","html_url":"https://example.test/releases/{{Tag.TrimStart('v')}}"}
                            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
