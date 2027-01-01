using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kern.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kern.Contrib.Pages.Tests;

public sealed partial class PagesAndBenchmarkTests(ITestOutputHelper output)
{
    private const string _editorScheme = "TestEditor";
    private const string _editorPolicy = "PagesEditor";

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
                new Claim(ClaimTypes.Name, "editor-1"),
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
        options.Packages.Add(new KernPagesPackage(pages =>
        {
            pages.AuthorizationPolicy = _editorPolicy;
        }));

        WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        return app;
    }

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernPagesOptions options = new()
        {
            AuthorizationPolicy = null,
            RoutePrefix = "pages/",
            StudioRoutePrefix = "/_kern/pages/",
            MaxBlocksPerPage = 0,
            MaxPropValueLength = 10,
            MaxRevisionsPerPage = 0,
        };

        IReadOnlyList<string> problems = KernPagesValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("AuthorizationPolicy", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("RoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("StudioRoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxBlocksPerPage", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxPropValueLength", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxRevisionsPerPage", StringComparison.Ordinal));
    }

    [Fact]
    public void BlockRegistry_RejectsUnsafeUrlsUnknownBlocksAndHtmlEncodesXss()
    {
        KernBlockRegistry registry = new(new KernPagesOptions { AuthorizationPolicy = _editorPolicy });

        Assert.Throws<ArgumentException>(() => registry.ValidateBlocks(
            [new PageBlock("b1", "unknown-type", new Dictionary<string, string>())]));

        Assert.Throws<ArgumentException>(() => registry.ValidateBlocks(
            [new PageBlock("b1", "cta", new Dictionary<string, string> { ["href"] = "javascript:alert(1)" })]));

        Assert.Throws<ArgumentException>(() => registry.ValidateBlocks(
            [new PageBlock("b1", "hero", new Dictionary<string, string> { ["bogus"] = "x" })]));

        PageBlock[] safeBlocks =
        [
            new PageBlock("b1", "hero", new Dictionary<string, string>
            {
                ["heading"] = "<script>alert(1)</script>",
                ["subheading"] = "Clean copy",
            }),
            new PageBlock("b2", "cta", new Dictionary<string, string>
            {
                ["label"] = "Get Started",
                ["href"] = "/docs",
            }),
        ];
        registry.ValidateBlocks(safeBlocks);
        string html = registry.RenderBlocksHtml(safeBlocks);

        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/docs\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StudioAndPublicEndpoints_EnforceFailClosedAuthCsrfUnknownFieldsAndVisibility()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await CreateTestAppAsync(ct);
        using HttpClient client = app.GetTestClient();

        // Anonymous request to studio fails closed.
        HttpResponseMessage anonStudio = await client.GetAsync(new Uri("/_kern/pages", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonStudio.StatusCode);

        // Wrong role gets 403.
        using (HttpRequestMessage req = new(HttpMethod.Get, "/_kern/pages"))
        {
            req.Headers.Add("X-Test-Role", "Member");
            HttpResponseMessage memberStudio = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Forbidden, memberStudio.StatusCode);
        }

        // Seed draft page via store -> public route must return 404 while Draft.
        IPageStore store = app.Services.GetRequiredService<IPageStore>();
        PageRecord draft = await store.SaveDraftAsync(new PageUpsertInput(
            "about",
            "About Kern",
            "Framework overview",
            [
                new PageBlock("b1", "hero", new Dictionary<string, string> { ["heading"] = "About Kern" }),
                new PageBlock("b2", "text", new Dictionary<string, string> { ["body"] = "Built for speed." }),
            ],
            "editor-1"), ct);

        HttpResponseMessage draftPublic = await client.GetAsync(new Uri("/pages/about", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.NotFound, draftPublic.StatusCode);

        // Authenticated editor fetches studio & extracts CSRF token + cookie.
        string csrfToken;
        string antiforgeryCookie;
        using (HttpRequestMessage req = new(HttpMethod.Get, "/_kern/pages"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            HttpResponseMessage studioRes = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, studioRes.StatusCode);
            string studioHtml = await studioRes.Content.ReadAsStringAsync(ct);
            Match match = CsrfTokenRegex().Match(studioHtml);
            Assert.True(match.Success, "Studio HTML must embed __RequestVerificationToken.");
            csrfToken = WebUtility.HtmlDecode(match.Groups[1].Value);
            antiforgeryCookie = studioRes.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        }

        // Missing CSRF token rejected with 400.
        using (HttpRequestMessage req = new(HttpMethod.Post, "/_kern/pages/actions/publish"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["pageId"] = draft.Id.ToString(),
                ["publish"] = "true",
            });
            HttpResponseMessage res = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Unknown form field rejected with 400.
        using (HttpRequestMessage req = new(HttpMethod.Post, "/_kern/pages/actions/publish"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            req.Headers.Add("Cookie", antiforgeryCookie);
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrfToken,
                ["pageId"] = draft.Id.ToString(),
                ["publish"] = "true",
                ["evilExtra"] = "1",
            });
            HttpResponseMessage res = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Reorder blocks via studio action.
        using (HttpRequestMessage req = new(HttpMethod.Post, "/_kern/pages/actions/reorder"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            req.Headers.Add("Cookie", antiforgeryCookie);
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrfToken,
                ["pageId"] = draft.Id.ToString(),
                ["blockIds"] = "b2,b1",
            });
            HttpResponseMessage res = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        }

        PageRecord? reordered = await store.GetByIdAsync(draft.Id, ct);
        Assert.NotNull(reordered);
        Assert.Equal(["b2", "b1"], reordered.Blocks.Select(static b => b.Id).ToArray());
        Assert.Equal(2, reordered.Revision);

        // Publish page -> public route now serves 200 HTML.
        using (HttpRequestMessage req = new(HttpMethod.Post, "/_kern/pages/actions/publish"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            req.Headers.Add("Cookie", antiforgeryCookie);
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrfToken,
                ["pageId"] = draft.Id.ToString(),
                ["publish"] = "true",
            });
            HttpResponseMessage res = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        }

        HttpResponseMessage publishedRes = await client.GetAsync(new Uri("/pages/about", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, publishedRes.StatusCode);
        string publishedHtml = await publishedRes.Content.ReadAsStringAsync(ct);
        Assert.Contains("About Kern", publishedHtml, StringComparison.Ordinal);
        Assert.Contains("/vendor/kern-pages/kern-pages.css", publishedHtml, StringComparison.Ordinal);

        // Embedded vendor assets are served.
        HttpResponseMessage jsRes = await client.GetAsync(new Uri("/vendor/kern-pages/kern-pages.js", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, jsRes.StatusCode);

        // Save new page via JSON blocks form action.
        string newBlocksJson = JsonSerializer.Serialize(new[]
        {
            new PageBlock("h1", "hero", new Dictionary<string, string> { ["heading"] = "Pricing" }),
        });
        using (HttpRequestMessage req = new(HttpMethod.Post, "/_kern/pages/actions/save"))
        {
            req.Headers.Add("X-Test-Role", "Editor");
            req.Headers.Add("Cookie", antiforgeryCookie);
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = csrfToken,
                ["slug"] = "pricing",
                ["title"] = "Pricing",
                ["description"] = "Simple plans",
                ["blocksJson"] = newBlocksJson,
            });
            HttpResponseMessage res = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        }

        Assert.NotNull(await store.GetBySlugAsync("pricing", ct));
    }

    [Fact]
    public async Task PagesHotPaths_BenchmarkAndConcurrentStress_StayFastUnder32WayLoad()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await CreateTestAppAsync(ct);
        IPageStore store = app.Services.GetRequiredService<IPageStore>();

        PageBlock[] blocks = Enumerable.Range(1, 10)
            .Select(i => new PageBlock($"b{i}", "text", new Dictionary<string, string>
            {
                ["body"] = $"Paragraph {i} with safe SSR content.",
            }))
            .ToArray();
        PageRecord saved = await store.SaveDraftAsync(
            new PageUpsertInput("landing", "Landing Page", "Fast SSR benchmark", blocks, "bench"), ct);
        _ = await store.PublishAsync(saved.Id, ct);

        using HttpClient client = app.GetTestClient();

        // Warmup
        for (int i = 0; i < 10; i++)
        {
            using HttpResponseMessage warm = await client.GetAsync(new Uri("/pages/landing", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        }

        // Sequential hot-path benchmark (200 requests)
        const int iterations = 200;
        double[] latenciesMs = new double[iterations];
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        Stopwatch totalSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            Stopwatch sw = Stopwatch.StartNew();
            using HttpResponseMessage res = await client.GetAsync(new Uri("/pages/landing", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            latenciesMs[i] = sw.Elapsed.TotalMilliseconds;
        }

        totalSw.Stop();
        long avgAlloc = (GC.GetTotalAllocatedBytes(precise: false) - allocBefore) / iterations;
        Array.Sort(latenciesMs);
        double p50 = latenciesMs[iterations / 2];
        double p95 = latenciesMs[(int)(iterations * 0.95)];

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"GET /pages/landing ({iterations} reqs): p50={p50:F3}ms p95={p95:F3}ms avgAlloc={avgAlloc:N0}B total={totalSw.Elapsed.TotalMilliseconds:F1}ms"));

        Assert.True(p95 < 25.0, $"Expected p95 < 25ms, actual {p95:F3}ms.");

        // 32-way concurrent read + revision write stress
        Stopwatch stressSw = Stopwatch.StartNew();
        Task[] workers = Enumerable.Range(0, 32).Select(async i =>
        {
            if (i % 8 == 0)
            {
                _ = await store.SaveDraftAsync(
                    new PageUpsertInput($"stress-{i}", $"Stress {i}", null, blocks, "stress"), ct);
            }
            else
            {
                using HttpResponseMessage res = await client.GetAsync(new Uri("/pages/landing", UriKind.Relative), ct);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            }
        }).ToArray();
        await Task.WhenAll(workers);
        stressSw.Stop();

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"32-way concurrent Pages stress: total={stressSw.Elapsed.TotalMilliseconds:F2}ms"));
        Assert.True(stressSw.Elapsed.TotalMilliseconds < 1500.0);
    }
}
