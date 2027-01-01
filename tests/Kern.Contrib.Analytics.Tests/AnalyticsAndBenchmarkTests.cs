using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kern.Contrib.Analytics.Commands;
using Kern.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Spectre.Console.Testing;

namespace Kern.Contrib.Analytics.Tests;

public sealed class AnalyticsAndBenchmarkTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset _fixedNow = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernAnalyticsOptions options = new()
        {
            RoutePrefix = "analytics/",
            EnableUi = true,
            AuthorizationPolicy = null,
            Title = "",
            BufferCapacity = 5,
            FlushInterval = TimeSpan.FromMilliseconds(1),
            Retention = TimeSpan.FromHours(1),
            PostgresConnectionString = "  ",
        };

        IReadOnlyList<string> problems = KernAnalyticsValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("RoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("AuthorizationPolicy", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Title", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("BufferCapacity", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("FlushInterval", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Retention", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("PostgresConnectionString", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analytics_TracksCookieFreeVisitsRespectsDntStripsQueryAndPrunes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new(_fixedNow);

        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
            ConfigureServices = services => services.AddSingleton<TimeProvider>(clock),
        };
        options.Packages.Add(new AnalyticsAuthPackage());
        options.Packages.Add(new KernAnalyticsPackage(static a =>
        {
            a.AuthorizationPolicy = "Ops";
            a.Retention = TimeSpan.FromDays(7);
        }));
        options.Routes.Web += static web =>
        {
            web.MapGet("/docs/start", static () => Results.Text("Hello", "text/html"));
        };

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // Fail closed on unauthenticated access.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/_kern/analytics", UriKind.Relative), ct)).StatusCode);

        // Page visit with sensitive query string and external referrer (no tracking cookies set!).
        using HttpRequestMessage visit = new(HttpMethod.Get, new Uri("/docs/start?token=secret_query_val", UriKind.Relative));
        visit.Headers.Add("Referer", "https://news.ycombinator.com/item?id=12345");
        HttpResponseMessage visitResp = await client.SendAsync(visit, ct);
        Assert.Equal(HttpStatusCode.OK, visitResp.StatusCode);
        Assert.False(visitResp.Headers.Contains("Set-Cookie"));

        // DNT: 1 visit is ignored.
        using HttpRequestMessage dntVisit = new(HttpMethod.Get, new Uri("/docs/start", UriKind.Relative));
        dntVisit.Headers.Add("DNT", "1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(dntVisit, ct)).StatusCode);

        IKernAnalytics analytics = app.Services.GetRequiredService<IKernAnalytics>();
        await analytics.FlushAsync(ct);

        using HttpRequestMessage summaryReq = new(HttpMethod.Get, new Uri("/_kern/analytics/api/summary?window=24h", UriKind.Relative));
        summaryReq.Headers.Add("X-Analytics-Role", "Ops");
        HttpResponseMessage summaryResp = await client.SendAsync(summaryReq, ct);
        Assert.Equal(HttpStatusCode.OK, summaryResp.StatusCode);
        string json = await summaryResp.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("secret_query_val", json, StringComparison.Ordinal);
        Assert.DoesNotContain("item?id=12345", json, StringComparison.Ordinal);
        Assert.Contains("news.ycombinator.com", json, StringComparison.Ordinal);

        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("pageViews").GetInt64());

        // HTML dashboard renders cleanly.
        using HttpRequestMessage htmlReq = new(HttpMethod.Get, new Uri("/_kern/analytics?window=24h", UriKind.Relative));
        htmlReq.Headers.Add("X-Analytics-Role", "Ops");
        HttpResponseMessage htmlResp = await client.SendAsync(htmlReq, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        Assert.Contains("Kern Analytics", await htmlResp.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);

        // Prune after retention window via CLI.
        clock.Advance(TimeSpan.FromDays(10));
        TestConsole console = new();
        int exit = await new AnalyticsPruneCommand().ExecuteAsync(
            new KernCommandContext(app, [], console, [], clock, options), ct);
        Assert.Equal(0, exit);
        Assert.Contains("Pruned 1", console.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnalyticsHotPaths_BenchmarkProfileAndConcurrentStress_StayFastAndNonBlocking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
        };
        options.Packages.Add(new AnalyticsAuthPackage());
        options.Packages.Add(new KernAnalyticsPackage(static a =>
        {
            a.AuthorizationPolicy = "Ops";
            a.BufferCapacity = 256;
        }));
        options.Routes.Web += static web =>
        {
            web.MapGet("/landing", static () => Results.Text("Landing", "text/html"));
        };

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        IKernAnalytics analytics = app.Services.GetRequiredService<IKernAnalytics>();
        Stopwatch sw = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            analytics.TrackEvent("page_view", $"/page-{i % 15}", $"visitor-{i % 50}", "github.com", 200);
        }

        double track1000Ms = sw.Elapsed.TotalMilliseconds;
        await analytics.FlushAsync(ct);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Track 1000 events: {track1000Ms:F2}ms, dropped={analytics.DroppedCount}"));
        Assert.True(track1000Ms < 100.0, $"Expected 1000 non-blocking TrackEvent calls < 100ms, actual {track1000Ms:F2}ms.");

        (double pageMean, double pageP95) = await MeasureAsync("GET /landing (tracked)", 5, 80, async () =>
        {
            using HttpResponseMessage resp = await client.GetAsync(new Uri("/landing", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        });
        await analytics.FlushAsync(ct);

        (double ssrMean, double ssrP95) = await MeasureAsync("GET /_kern/analytics (Blazor SSR)", 5, 30, async () =>
        {
            using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/_kern/analytics?window=24h", UriKind.Relative));
            req.Headers.Add("X-Analytics-Role", "Ops");
            using HttpResponseMessage resp = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        });

        Assert.True(pageMean < 25.0, $"Tracked /landing mean too slow: {pageMean:F2}ms (p95={pageP95:F2}ms)");
        Assert.True(ssrMean < 100.0, $"Analytics SSR mean too slow: {ssrMean:F2}ms (p95={ssrP95:F2}ms)");

        // 32-way concurrent stress.
        Task[] stress = Enumerable.Range(0, 32).Select(async i =>
        {
            if (i % 2 == 0)
            {
                using HttpResponseMessage resp = await client.GetAsync(new Uri("/landing", UriKind.Relative), ct);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            }
            else
            {
                using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/_kern/analytics/api/summary?window=24h", UriKind.Relative));
                req.Headers.Add("X-Analytics-Role", "Ops");
                using HttpResponseMessage resp = await client.SendAsync(req, ct);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            }
        }).ToArray();
        await Task.WhenAll(stress);
    }

    private async Task<(double MeanMs, double P95Ms)> MeasureAsync(string name, int warmup, int iterations, Func<Task> action)
    {
        for (int i = 0; i < warmup; i++)
        {
            await action();
        }

        double[] samples = new double[iterations];
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        Stopwatch sw = new();
        for (int i = 0; i < iterations; i++)
        {
            sw.Restart();
            await action();
            sw.Stop();
            samples[i] = sw.Elapsed.TotalMilliseconds;
        }

        long avgAlloc = (GC.GetTotalAllocatedBytes(precise: false) - allocBefore) / iterations;
        Array.Sort(samples);
        double mean = samples.Average();
        double p95 = samples[Math.Min(samples.Length - 1, (int)Math.Ceiling(samples.Length * 0.95) - 1)];
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: mean={mean:F2}ms p95={p95:F2}ms avgAlloc={avgAlloc:N0}B"));
        return (mean, p95);
    }

    private sealed class AnalyticsAuthPackage : IKernPackage
    {
        public void Register(KernPackageRegistrar app)
        {
            app.ConfigureServices(static services =>
            {
                services.AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, AnalyticsAuthHandler>("Test", static _ => { });
                services.AddAuthorizationBuilder()
                    .AddPolicy("Ops", static p => p.RequireRole("Ops"));
            });
            app.ConfigureMiddleware(static webApp =>
            {
                webApp.UseAuthentication();
                webApp.UseAuthorization();
            });
        }
    }

    private sealed class AnalyticsAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Analytics-Role", out var role) || string.IsNullOrWhiteSpace(role.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new([new(ClaimTypes.NameIdentifier, "ops-1"), new(ClaimTypes.Role, role.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }
}
