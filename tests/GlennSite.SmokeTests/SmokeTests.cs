using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace GlennSite.SmokeTests;

// Settings come from environment variables, so the same tests run against dev, prod or your PC.
//   SITE_URL          required: the site to test
//   BROWSER_CHANNEL   optional: "msedge" uses the Edge already on your PC instead of Playwright's Chromium
//   ALLOW_NO_STATUS   optional: "true" when the site has no monitoring workspace (a local run)
public sealed class SiteFixture : IAsyncLifetime
{
    public string BaseUrl { get; } =
        Environment.GetEnvironmentVariable("SITE_URL")?.TrimEnd('/')
        ?? throw new InvalidOperationException("Set SITE_URL to the site you want to test.");

    public bool AllowNoStatus { get; } =
        Environment.GetEnvironmentVariable("ALLOW_NO_STATUS") == "true";

    public IPlaywright Playwright { get; private set; } = null!;
    public IBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        Browser = await Playwright.Chromium.LaunchAsync(new()
        {
            Channel = Environment.GetEnvironmentVariable("BROWSER_CHANNEL"),
        });
        await WaitForSiteAsync();
    }

    // A new revision, or an app that has scaled to zero, can take a while to answer.
    private async Task WaitForSiteAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                (await http.GetAsync(BaseUrl)).EnsureSuccessStatusCode();
                return;
            }
            catch (Exception) when (attempt < 10)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
    }

    public async Task DisposeAsync()
    {
        await Browser.DisposeAsync();
        Playwright.Dispose();
    }
}

public class SmokeTests(SiteFixture site) : IClassFixture<SiteFixture>
{
    [Theory]
    [InlineData("/", "Glenn Hostetler")]
    [InlineData("/how-this-site-works.html", "How this site is built")]
    public async Task Page_loads_without_errors(string path, string heading)
    {
        var page = await site.Browser.NewPageAsync();
        var problems = new List<string>();
        page.PageError += (_, error) => problems.Add($"script error: {error}");
        page.Response += (_, response) =>
        {
            var expected = site.AllowNoStatus && response.Url.EndsWith("/api/status");
            if (response.Status >= 400 && !expected)
                problems.Add($"HTTP {response.Status}: {response.Url}");
        };

        await page.GotoAsync(site.BaseUrl + path);   // returns once scripts and images have loaded

        await Expect(page.Locator("h1")).ToHaveTextAsync(heading);
        // Let the monitoring panel finish, so a failing /api/status is seen. (The home page has none.)
        await Expect(page.Locator(".status-loading")).ToHaveCountAsync(0, new() { Timeout = 60_000 });
        Assert.Empty(problems);
        await page.CloseAsync();
    }

    // Follows the links on the home page, so a renamed file or a broken link both fail.
    [Theory]
    [InlineData(".pdf", "%PDF")]
    [InlineData(".docx", "PK")]
    public async Task Resume_downloads(string extension, string fileSignature)
    {
        var page = await site.Browser.NewPageAsync();
        var path = "files/Glenn_Hostetler_Resume_" + (extension == ".pdf" ? "Designed" : "ATS") + extension;

        var response = await page.APIRequest.GetAsync($"{site.BaseUrl}/{path}");

        Assert.Equal(200, response.Status);
        var body = await response.BodyAsync();
        Assert.StartsWith(fileSignature, System.Text.Encoding.ASCII.GetString(body, 0, fileSignature.Length));
        await page.CloseAsync();
    }

    [Fact]
    public async Task Home_page_links_to_the_resume()
    {
        var page = await site.Browser.NewPageAsync();

        await page.GotoAsync(site.BaseUrl);

        await Expect(page.Locator("a[href='files/Glenn_Hostetler_Resume_Designed.pdf']").First).ToBeVisibleAsync();
        await page.CloseAsync();
    }

    [Fact]
    public async Task Status_api_answers()
    {
        if (site.AllowNoStatus) return;
        var page = await site.Browser.NewPageAsync();

        var response = await page.APIRequest.GetAsync($"{site.BaseUrl}/api/status", new() { Timeout = 60_000 });

        Assert.Equal(200, response.Status);
        Assert.True((await response.JsonAsync())!.Value.TryGetProperty("regions", out _));
        await page.CloseAsync();
    }

    // Passes with or without chart data: dev has no availability test, so its chart is always empty.
    [Fact]
    public async Task Monitoring_panel_finishes_loading()
    {
        var page = await site.Browser.NewPageAsync();

        await page.GotoAsync($"{site.BaseUrl}/how-this-site-works.html");

        await Expect(page.Locator(".status-loading")).ToHaveCountAsync(0, new() { Timeout = 60_000 });
        await Expect(page.Locator(".status-skeleton-chart")).ToBeHiddenAsync();
        if (!site.AllowNoStatus)
            await Expect(page.Locator(".status-message"))
                .Not.ToHaveTextAsync(new Regex("unavailable", RegexOptions.IgnoreCase));
        await page.CloseAsync();
    }
}
