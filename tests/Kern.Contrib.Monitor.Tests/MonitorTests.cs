using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kern.Contrib.Monitor.Commands;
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

namespace Kern.Contrib.Monitor.Tests;

public sealed class MonitorTests
{
    private static readonly DateTimeOffset _fixedNow = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernMonitorOptions options = new()
        {
            RoutePrefix = "/bad/",
            EnableUi = true,
            AuthorizationPolicy = null,
            Title = " ",
            BufferCapacity = 10,
            FlushInterval = TimeSpan.FromMilliseconds(5),
            Retention = TimeSpan.FromMinutes(10),
            PostgresConnectionString = "  ",
        };

        IReadOnlyList<string> problems = KernMonitorValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("RoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("AuthorizationPolicy", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Title", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("BufferCapacity", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("FlushInterval", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Retention", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("PostgresConnectionString", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Monitor_CapturesRedactedRequestsAndActivities_EnforcesAuthAndPrunes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new(_fixedNow);

        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
            ConfigureServices = services => services.AddSingleton<TimeProvider>(clock),
        };
        options.Packages.Add(new MonitorAuthTestPackage());
        options.Packages.Add(new KernMonitorPackage(static m =>
        {
            m.AuthorizationPolicy = "Ops";
            m.Retention = TimeSpan.FromDays(1);
        }));
        options.Routes.Api += static api =>
        {
            api.MapGet("/items/{id}", (string id) => Results.Ok(new { id }));
        };

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // 1. Unauthenticated /_kern/monitor is rejected (fail closed).
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/_kern/monitor", UriKind.Relative), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/_kern/monitor/api/summary", UriKind.Relative), ct)).StatusCode);

        // 2. Hit an API route with sensitive query params (must be redacted to static route template).
        HttpResponseMessage apiResp = await client.GetAsync(new Uri("/api/items/42?secret=super_secret_token", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, apiResp.StatusCode);

        // Also emit a Kern.* activity span.
        using (ActivitySource src = new("Kern.TestMonitor"))
        {
            using Activity? act = src.StartActivity("test.op");
            act?.Stop();
        }

        IKernMonitorIngestor ingestor = app.Services.GetRequiredService<IKernMonitorIngestor>();
        await ingestor.FlushAsync(ct);

        // 3. Authorized operator fetches JSON summary + HTML dashboard.
        using HttpRequestMessage summaryReq = new(HttpMethod.Get, new Uri("/_kern/monitor/api/summary?window=1h", UriKind.Relative));
        summaryReq.Headers.Add("X-Monitor-Role", "Ops");
        HttpResponseMessage summaryResp = await client.SendAsync(summaryReq, ct);
        Assert.Equal(HttpStatusCode.OK, summaryResp.StatusCode);
        Assert.Equal("no-store", summaryResp.Headers.CacheControl?.ToString());
        string json = await summaryResp.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("super_secret_token", json, StringComparison.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("totalCount").GetInt64() >= 2);

        using HttpRequestMessage htmlReq = new(HttpMethod.Get, new Uri("/_kern/monitor?window=1h", UriKind.Relative));
        htmlReq.Headers.Add("X-Monitor-Role", "Ops");
        HttpResponseMessage htmlResp = await client.SendAsync(htmlReq, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        string html = await htmlResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Kern Monitor", html, StringComparison.Ordinal);
        Assert.DoesNotContain("super_secret_token", html, StringComparison.Ordinal);

        // 4. Advance past retention and prune via CLI command.
        clock.Advance(TimeSpan.FromDays(2));
        TestConsole console = new();
        int exit = await new MonitorPruneCommand().ExecuteAsync(
            new KernCommandContext(app, [], console, [], clock, options), ct);
        Assert.Equal(0, exit);
        Assert.Contains("Pruned", console.Output, StringComparison.Ordinal);
    }

    private sealed class MonitorAuthTestPackage : IKernPackage
    {
        public void Register(KernPackageRegistrar app)
        {
            app.ConfigureServices(static services =>
            {
                services.AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, MonitorAuthHandler>("Test", static _ => { });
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

    private sealed class MonitorAuthHandler(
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
