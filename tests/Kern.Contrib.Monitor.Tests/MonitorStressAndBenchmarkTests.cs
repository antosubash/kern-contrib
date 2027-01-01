using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Kern.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kern.Contrib.Monitor.Tests;

public sealed class MonitorStressAndBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public async Task MonitorHotPaths_IngestionOverheadSummaryAndConcurrentStress_StayFastAndNonBlocking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
        };
        options.Packages.Add(new BenchAuthPackage());
        options.Packages.Add(new KernMonitorPackage(static m =>
        {
            m.AuthorizationPolicy = "Ops";
            m.BufferCapacity = 256;
            m.CaptureActivities = false;
        }));
        options.Routes.Api += static api =>
        {
            api.MapGet("/ping", static () => Results.Ok(new { ok = true }));
        };

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // 1. Stress bounded buffer under 1,000 concurrent enqueues (must never block; DropOldest tracks DroppedCount).
        IKernMonitorIngestor ingestor = app.Services.GetRequiredService<IKernMonitorIngestor>();
        TimeProvider clock = app.Services.GetRequiredService<TimeProvider>();
        Stopwatch sw = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            ingestor.Enqueue(new MonitorEntry(
                Guid.CreateVersion7(),
                $"trace-{i}",
                "http",
                $"GET /api/route-{i % 10}",
                i % 20 == 0 ? "error" : "ok",
                i % 20 == 0 ? 500 : 200,
                1.5 + (i % 25),
                i % 20 == 0 ? "InvalidOperationException" : null,
                clock.GetUtcNow()));
        }

        double enqueue1000Ms = sw.Elapsed.TotalMilliseconds;
        await ingestor.FlushAsync(ct);
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Enqueue 1000 entries: {enqueue1000Ms:F2}ms, dropped={ingestor.DroppedCount}"));
        Assert.True(enqueue1000Ms < 50.0, $"Expected 1000 non-blocking enqueues < 50ms, actual {enqueue1000Ms:F2}ms.");

        // 2. Benchmark monitored /api/ping hot path, JSON summary, and SSR dashboard.
        (double pingMean, double pingP95) = await MeasureAsync("GET /api/ping (monitored)", 5, 100, async () =>
        {
            using HttpResponseMessage resp = await client.GetAsync(new Uri("/api/ping", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        });
        await ingestor.FlushAsync(ct);

        (double summaryMean, double summaryP95) = await MeasureAsync("GET /_kern/monitor/api/summary", 5, 40, async () =>
        {
            using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/_kern/monitor/api/summary?window=24h", UriKind.Relative));
            req.Headers.Add("X-Monitor-Role", "Ops");
            using HttpResponseMessage resp = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        });

        (double ssrMean, double ssrP95) = await MeasureAsync("GET /_kern/monitor (Blazor SSR)", 5, 30, async () =>
        {
            using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/_kern/monitor?window=24h", UriKind.Relative));
            req.Headers.Add("X-Monitor-Role", "Ops");
            using HttpResponseMessage resp = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        });

        Assert.True(pingMean < 25.0, $"Monitored /api/ping mean too slow: {pingMean:F2}ms (p95={pingP95:F2}ms)");
        Assert.True(summaryMean < 50.0, $"Monitor summary mean too slow: {summaryMean:F2}ms (p95={summaryP95:F2}ms)");
        Assert.True(ssrMean < 100.0, $"Monitor SSR mean too slow: {ssrMean:F2}ms (p95={ssrP95:F2}ms)");

        // 3. 32-way concurrent stress mixing monitored traffic and summary reads.
        Task[] stress = Enumerable.Range(0, 32).Select(async i =>
        {
            if (i % 2 == 0)
            {
                using HttpResponseMessage resp = await client.GetAsync(new Uri("/api/ping", UriKind.Relative), ct);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            }
            else
            {
                using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/_kern/monitor/api/summary?window=1h", UriKind.Relative));
                req.Headers.Add("X-Monitor-Role", "Ops");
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
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{name}: mean={mean:F2}ms p95={p95:F2}ms avgAlloc={avgAlloc:N0}B"));
        return (mean, p95);
    }

    private sealed class BenchAuthPackage : IKernPackage
    {
        public void Register(KernPackageRegistrar app)
        {
            app.ConfigureServices(static services =>
            {
                services.AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, BenchAuthHandler>("Test", static _ => { });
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

    private sealed class BenchAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Monitor-Role", out var role) || string.IsNullOrWhiteSpace(role.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new([new(ClaimTypes.NameIdentifier, "ops-1"), new(ClaimTypes.Role, role.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }
}
