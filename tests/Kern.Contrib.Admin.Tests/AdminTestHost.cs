using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using Kern.Auth;
using Kern.Cache;
using Kern.Core;
using Kern.Core.UI;
using Kern.Data.Audit;
using Kern.Data.Locks;
using Kern.Data.Outbox;
using Kern.Jobs;
using Kern.Jobs.Webhooks;
using Kern.RateLimiting;
using Kern.Verify;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kern.Contrib.Admin.Tests;

internal sealed class AdminTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private AdminTestHost(WebApplication app)
    {
        _app = app;
    }

    public IServiceProvider Services => _app.Services;

    public static async Task<AdminTestHost> CreateAsync(CancellationToken cancellationToken)
    {
        KernOptions options = new()
        {
            AppName = "Kern Contrib Admin Test Host",
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
            ConfigureServices = static services =>
            {
                services.AddAuthorizationBuilder()
                    .AddPolicy("KernAdmin", static policy => policy.RequireRole("Admin"));
            },
        };
        options.Packages.Add(new KernUiPackage());
        options.Packages.Add(new KernAuthPackage());
        options.Packages.Add(new KernAuditPackage());
        options.Packages.Add(new KernJobsPackage());
        options.Packages.Add(new KernOutboxPackage());
        options.Packages.Add(new KernLocksPackage());
        options.Packages.Add(new KernWebhookPackage());
        options.Packages.Add(new KernCachePackage());
        options.Packages.Add(new KernRateLimitingPackage());
        options.Packages.Add(new KernVerifyPackage());
        options.Packages.Add(new KernAdminPackage(static admin =>
        {
            admin.AuthorizationPolicy = "KernAdmin";
            admin.Title = "Kern Contrib Admin";
        }));
        options.Routes.Web += static web =>
        {
            web.MapGet("/__test/mint-admin", async (HttpContext ctx, IKernSessionManager sessions) =>
            {
                string userId = ctx.Request.Query["id"].FirstOrDefault() ?? "admin-1";
                string email = ctx.Request.Query["email"].FirstOrDefault() ?? "admin@kern.local";
                ClaimsPrincipal principal = new(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId),
                        new Claim(ClaimTypes.Email, email),
                        new Claim(ClaimTypes.Name, email),
                        new Claim(ClaimTypes.Role, "Admin"),
                    ],
                    KernAuthDefaults.AuthenticationScheme));
                await sessions.SignInAsync(ctx, principal, cancellationToken: ctx.RequestAborted);
                return Results.Ok();
            });
        };

        WebApplication app = KernApp.Build([], options);
        await app.StartAsync(cancellationToken);
        return new AdminTestHost(app);
    }

    public async Task<HttpClient> CreateAdminClientAsync(
        string userId,
        string email,
        CancellationToken cancellationToken)
    {
        HttpClient client = _app.GetTestClient();
        string query = $"/__test/mint-admin?id={Uri.EscapeDataString(userId)}&email={Uri.EscapeDataString(email)}";
        using HttpResponseMessage mint = await client.GetAsync(new Uri(query, UriKind.Relative), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, mint.StatusCode);

        string cookie = mint.Headers.GetValues("Set-Cookie")
            .First()
            .Split(';', 2)[0];
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
    }
}

internal static class AdminBenchmarkMetrics
{
    public sealed record BenchmarkResult(string Name, int Iterations, double MeanMs, double P50Ms, double P95Ms)
    {
        public string Format()
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{Name} ({Iterations} iters): mean={MeanMs:F2}ms p50={P50Ms:F2}ms p95={P95Ms:F2}ms");
        }
    }

    public static async Task<BenchmarkResult> MeasureAsync(
        string name,
        int warmup,
        int iterations,
        Func<int, Task> action)
    {
        for (int i = 0; i < warmup; i++)
        {
            await action(i);
        }

        double[] samples = new double[iterations];
        Stopwatch sw = new();
        for (int i = 0; i < iterations; i++)
        {
            sw.Restart();
            await action(i);
            sw.Stop();
            samples[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        double mean = samples.Average();
        double p50 = samples[samples.Length / 2];
        double p95 = samples[Math.Min(samples.Length - 1, (int)Math.Ceiling(samples.Length * 0.95) - 1)];
        return new BenchmarkResult(name, iterations, mean, p50, p95);
    }
}
