using System.Net;
using System.Text.Json;
using GlennSite.Status;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GlennSite.Tests;

/// <summary>
/// Tests for /api/status. A fake data source stands in for Log Analytics, so these tests need no
/// Azure access and run the same on a laptop and in CI.
/// </summary>
public class StatusApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public StatusApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    private HttpClient CreateClient(IStatusSource source) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(source);
            services.AddSingleton<StatusCache>();
        })).CreateClient();

    [Fact]
    public async Task Returns_503_when_no_workspace_is_configured()
    {
        var response = await _factory.CreateClient().GetAsync("/api/status");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Returns_regions_and_uptime_as_json()
    {
        var client = CreateClient(new FakeSource());

        var response = await client.GetAsync("/api/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=300", response.Headers.CacheControl?.ToString());

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal(99.95, root.GetProperty("uptime30DaysPercent").GetDouble());
        var region = root.GetProperty("regions")[0];
        Assert.Equal("West US", region.GetProperty("name").GetString());
        Assert.Equal(412, region.GetProperty("points")[0].GetProperty("avgMs").GetDouble());
    }

    [Fact]
    public async Task Repeated_requests_query_the_source_only_once()
    {
        var source = new FakeSource();
        var client = CreateClient(source);

        await client.GetAsync("/api/status");
        await client.GetAsync("/api/status");
        await client.GetAsync("/api/status");

        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task Returns_503_when_the_source_fails()
    {
        var client = CreateClient(new FakeSource { Fail = true });

        var response = await client.GetAsync("/api/status");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("Exception", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cache_refreshes_after_ten_minutes()
    {
        var source = new FakeSource();
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var cache = new StatusCache(source, NullLogger<StatusCache>.Instance, () => now);

        await cache.GetAsync(CancellationToken.None);
        now = now.AddMinutes(9);
        await cache.GetAsync(CancellationToken.None);
        Assert.Equal(1, source.Calls);

        now = now.AddMinutes(2);
        await cache.GetAsync(CancellationToken.None);
        Assert.Equal(2, source.Calls);
    }

    private class FakeSource : IStatusSource
    {
        public int Calls;
        public bool Fail { get; init; }

        public Task<StatusReport> GetReportAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            if (Fail)
            {
                throw new InvalidOperationException("Log Analytics is down.");
            }

            var time = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
            return Task.FromResult(new StatusReport(
                time, 24, 30,
                [new RegionSeries("West US", [new LatencyPoint(time, 412)])],
                99.95));
        }
    }
}
