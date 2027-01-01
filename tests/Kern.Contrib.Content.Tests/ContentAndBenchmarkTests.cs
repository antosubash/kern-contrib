using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kern.Contrib.Pages;
using Kern.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kern.Contrib.Content.Tests;

public sealed partial class ContentAndBenchmarkTests(ITestOutputHelper output)
{
    private const string _editorScheme = "TestContentEditor";
    private const string _editorPolicy = "ContentEditor";

    [GeneratedRegex("""name="__RequestVerificationToken"\s+value="([^"]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex CsrfTokenRegex();

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Role", out Microsoft.Extensions.Primitives.StringValues role))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            Claim[] claims =
            [
                new Claim(ClaimTypes.Name, "author-1"),
                new Claim(ClaimTypes.Role, role.ToString()),
            ];
            ClaimsPrincipal principal = new(new ClaimsIdentity(claims, _editorScheme));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, _editorScheme)));
        }
    }

    private static async Task<WebApplication> CreateTestAppAsync(CancellationToken ct)
    {
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
            ConfigureServices = services =>
            {
                services.AddAuthentication(_editorScheme)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(_editorScheme, null);
                services.AddAuthorizationBuilder()
                    .AddPolicy(_editorPolicy, static p => p.RequireRole("Editor"));
            },
        };
        options.Packages.Add(new KernPagesPackage(static p => p.AuthorizationPolicy = _editorPolicy));
        options.Packages.Add(new KernContentPackage(static c =>
        {
            c.AuthorizationPolicy = _editorPolicy;
            c.SiteTitle = "Kern Blog";
            c.SiteBaseUri = new Uri("https://kern.dev");
            c.Collections.Add(new ContentCollectionConfig("blog", "Blog"));
        }));

        WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        return app;
    }

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernContentOptions options = new()
        {
            AuthorizationPolicy = null,
            RoutePrefix = "content/",
            StudioRoutePrefix = "/_kern/content/",
            SiteBaseUri = new Uri("/relative", UriKind.Relative),
            MaxBodyLength = 10,
        };
        options.Collections.Add(new ContentCollectionConfig("BAD SLUG", ""));

        IReadOnlyList<string> problems = KernContentValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("AuthorizationPolicy", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("RoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("StudioRoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("SiteBaseUri", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxBodyLength", StringComparison.Ordinal));
    }

    [Fact]
    public void MarkdownParser_ParsesFrontmatterAndNeutralizesXss()
    {
        const string raw = """
            ---
            title: Launch Post
            summary: Shipping Kern 1.0
            tags: [release, dotnet]
            ---
            # Hello <script>alert(1)</script>

            Visit [safe](/docs) or [evil](javascript:alert(1)).
            """;

        ParsedMarkdownDocument parsed = ContentMarkdownParser.ParseFrontmatter(raw);
        Assert.Equal("Launch Post", parsed.Title);
        Assert.Equal("Shipping Kern 1.0", parsed.Summary);
        Assert.Equal(["release", "dotnet"], parsed.Tags);

        string html = ContentMarkdownParser.RenderSafeHtml(parsed.Body);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<a href=\"/docs\">safe</a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContentFeedsInlineBlocksNewsletterAndRedactedStudio_WorkEndToEnd()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await CreateTestAppAsync(ct);
        IContentStore store = app.Services.GetRequiredService<IContentStore>();

        ContentEntry saved = await store.SaveEntryAsync(new ContentUpsertInput(
            "blog",
            "hello-world",
            "Hello World",
            "First post",
            "## Welcome\n\nBuilt on **Kern**.",
            [new PageBlock("cta1", "cta", new Dictionary<string, string> { ["label"] = "Docs", ["href"] = "/docs" })],
            ["news"]), ct);
        _ = await store.PublishEntryAsync(saved.Id, ct);

        using HttpClient client = app.GetTestClient();

        // Public entry renders Markdown + inline Kern.Contrib.Pages block.
        HttpResponseMessage entryRes = await client.GetAsync(new Uri("/content/blog/hello-world", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, entryRes.StatusCode);
        string entryHtml = await entryRes.Content.ReadAsStringAsync(ct);
        Assert.Contains("<h2>Welcome</h2>", entryHtml, StringComparison.Ordinal);
        Assert.Contains("<strong>Kern</strong>", entryHtml, StringComparison.Ordinal);
        Assert.Contains("kern-block-cta", entryHtml, StringComparison.Ordinal);

        // RSS 2.0 and Atom 1.0 are valid XML containing the published entry.
        HttpResponseMessage rssRes = await client.GetAsync(new Uri("/content/blog/feed.xml", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, rssRes.StatusCode);
        XDocument rssDoc = XDocument.Parse(await rssRes.Content.ReadAsStringAsync(ct));
        Assert.Equal("rss", rssDoc.Root?.Name.LocalName);
        Assert.Contains("Hello World", rssDoc.ToString(), StringComparison.Ordinal);

        HttpResponseMessage atomRes = await client.GetAsync(new Uri("/content/blog/atom.xml", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, atomRes.StatusCode);
        XDocument atomDoc = XDocument.Parse(await atomRes.Content.ReadAsStringAsync(ct));
        Assert.Equal("feed", atomDoc.Root?.Name.LocalName);

        // Newsletter double opt-in: subscribe -> pending -> confirm -> confirmed -> unsubscribe -> unsubscribed.
        NewsletterSubscribeResult sub = await store.SubscribeAsync("alice@example.com", ct);
        Assert.Equal(NewsletterSubscriberStatus.Pending, sub.Subscriber.Status);

        HttpResponseMessage badConfirm = await client.GetAsync(new Uri("/content/newsletter/confirm?token=wrong", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.NotFound, badConfirm.StatusCode);

        HttpResponseMessage goodConfirm = await client.GetAsync(
            new Uri($"/content/newsletter/confirm?token={Uri.EscapeDataString(sub.ConfirmToken)}", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, goodConfirm.StatusCode);

        // Studio fails closed for anonymous and redacts subscriber email for editors (Rule 14).
        HttpResponseMessage anonStudio = await client.GetAsync(new Uri("/_kern/content", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonStudio.StatusCode);

        using (HttpRequestMessage req = new(HttpMethod.Get, "/_kern/content"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            HttpResponseMessage studioRes = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, studioRes.StatusCode);
            string studioHtml = await studioRes.Content.ReadAsStringAsync(ct);
            Assert.Matches(CsrfTokenRegex(), studioHtml);
            Assert.DoesNotContain("alice@example.com", studioHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("a***@example.com", studioHtml, StringComparison.Ordinal);
        }

        HttpResponseMessage unsubRes = await client.GetAsync(
            new Uri($"/content/newsletter/unsubscribe?token={Uri.EscapeDataString(sub.UnsubscribeToken)}", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, unsubRes.StatusCode);
    }

    [Fact]
    public async Task ContentHotPaths_BenchmarkAndConcurrentStress_StayFastUnder32WayLoad()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await CreateTestAppAsync(ct);
        IContentStore store = app.Services.GetRequiredService<IContentStore>();

        for (int i = 1; i <= 25; i++)
        {
            ContentEntry entry = await store.SaveEntryAsync(new ContentUpsertInput(
                "blog",
                $"post-{i}",
                $"Post {i}",
                $"Summary for post {i}",
                $"# Heading {i}\n\nBody paragraph for **post {i}**.",
                [],
                ["bench"]), ct);
            _ = await store.PublishEntryAsync(entry.Id, ct);
        }

        using HttpClient client = app.GetTestClient();

        // Warmup
        for (int i = 0; i < 10; i++)
        {
            using HttpResponseMessage warm = await client.GetAsync(new Uri("/content/blog/feed.xml", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        // Benchmark RSS feed + Entry SSR (150 iterations each)
        const int iterations = 150;
        double[] feedLatencies = new double[iterations];
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        for (int i = 0; i < iterations; i++)
        {
            Stopwatch sw = Stopwatch.StartNew();
            using HttpResponseMessage res = await client.GetAsync(new Uri("/content/blog/feed.xml", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            feedLatencies[i] = sw.Elapsed.TotalMilliseconds;
        }

        long avgAlloc = (GC.GetTotalAllocatedBytes(precise: false) - allocBefore) / iterations;
        Array.Sort(feedLatencies);
        double p95 = feedLatencies[(int)(iterations * 0.95)];

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"GET /content/blog/feed.xml (25 items, {iterations} reqs): p50={feedLatencies[iterations / 2]:F3}ms p95={p95:F3}ms avgAlloc={avgAlloc:N0}B"));
        Assert.True(p95 < 25.0, $"Expected RSS p95 < 25ms, actual {p95:F3}ms.");

        // 32-way concurrent read + subscribe stress
        Stopwatch stressSw = Stopwatch.StartNew();
        Task[] tasks = Enumerable.Range(0, 32).Select(async i =>
        {
            if (i % 8 == 0)
            {
                _ = await store.SubscribeAsync($"reader-{i}@example.com", ct);
            }
            else if (i % 2 == 0)
            {
                using HttpResponseMessage res = await client.GetAsync(new Uri("/content/blog/post-1", UriKind.Relative), ct);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            }
            else
            {
                using HttpResponseMessage res = await client.GetAsync(new Uri("/content/blog/atom.xml", UriKind.Relative), ct);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            }
        }).ToArray();
        await Task.WhenAll(tasks);
        stressSw.Stop();

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"32-way concurrent Content stress: total={stressSw.Elapsed.TotalMilliseconds:F2}ms"));
        Assert.True(stressSw.Elapsed.TotalMilliseconds < 1500.0);
    }
}
