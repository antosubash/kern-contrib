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

namespace Kern.Contrib.Teams.Tests;

public sealed class TeamsStressAndBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public async Task TeamsHotPaths_BenchmarkProfileAndConcurrentStress_StayFastAndRaceFree()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
        };
        options.Packages.Add(new BenchAuthPackage());
        options.Packages.Add(new KernTeamsPackage(static teams =>
        {
            teams.AuthorizationPolicy = "Authenticated";
            teams.AddRole("owner", "*", "members:manage", "projects:edit");
            teams.AddRole("member", "projects:edit");
            teams.AddRole("viewer");
        }));
        options.Routes.Api += static api =>
        {
            api.MapGet("/projects", (IKernTeamContextAccessor ctx) =>
                Results.Ok(new { team = ctx.Current.CurrentTeam?.Slug, role = ctx.Current.CurrentRole }))
                .RequireTeamPermission("projects:edit");
        };

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // Seed 20 teams and 50 members in the primary team.
        Guid primaryTeamId;
        await using (AsyncServiceScope seedScope = app.Services.CreateAsyncScope())
        {
            IKernTeamManager manager = seedScope.ServiceProvider.GetRequiredService<IKernTeamManager>();
            TeamRecord primary = await manager.CreateTeamAsync("Primary Engineering", "owner-0", "primary-eng", ct);
            primaryTeamId = primary.Id;

            for (int i = 1; i <= 50; i++)
            {
                await manager.SetMemberRoleAsync(primary.Id, $"member-{i}", i % 2 == 0 ? "member" : "viewer", "owner-0", ct);
            }

            for (int i = 1; i < 20; i++)
            {
                await manager.CreateTeamAsync($"Team {i}", "owner-0", $"team-{i}", ct);
            }

            for (int i = 0; i < 10; i++)
            {
                _ = await manager.CreateInvitationAsync(primary.Id, $"invite{i}@example.test", "member", "owner-0", ct);
            }
        }

        // Profile individual store & evaluator stages.
        await using (AsyncServiceScope profScope = app.Services.CreateAsyncScope())
        {
            ITeamStore store = profScope.ServiceProvider.GetRequiredService<ITeamStore>();
            IKernTeamEvaluator evaluator = profScope.ServiceProvider.GetRequiredService<IKernTeamEvaluator>();

            Stopwatch sw = Stopwatch.StartNew();
            _ = await store.ListUserMembershipsAsync("owner-0", ct);
            double listMembershipsMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            _ = await store.ListMembersAsync(primaryTeamId, ct);
            double listMembersMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            _ = await evaluator.HasPermissionAsync("owner-0", primaryTeamId, "projects:edit", ct);
            double evalPermMs = sw.Elapsed.TotalMilliseconds;

            output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Profile: listMemberships={listMembershipsMs:F3}ms listMembers(51)={listMembersMs:F3}ms evalPermission={evalPermMs:F3}ms"));
        }

        // Benchmark hot endpoints (mean / p50 / p95 + alloc bytes).
        (double apiMean, double apiP95, long apiAlloc) = await MeasureAsync(
            "GET /api/projects (RequireTeamPermission)",
            warmup: 5,
            iterations: 50,
            async () =>
            {
                using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/api/projects", UriKind.Relative));
                req.Headers.Add("X-Bench-User", "owner-0");
                using HttpResponseMessage resp = await client.SendAsync(req, ct);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            });

        (double indexMean, double indexP95, long indexAlloc) = await MeasureAsync(
            "GET /teams (Blazor SSR, 20 teams)",
            warmup: 5,
            iterations: 30,
            async () =>
            {
                using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/teams", UriKind.Relative));
                req.Headers.Add("X-Bench-User", "owner-0");
                using HttpResponseMessage resp = await client.SendAsync(req, ct);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            });

        (double detailMean, double detailP95, long detailAlloc) = await MeasureAsync(
            "GET /teams/primary-eng (Blazor SSR, 51 members + 10 invites)",
            warmup: 5,
            iterations: 30,
            async () =>
            {
                using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/teams/primary-eng", UriKind.Relative));
                req.Headers.Add("X-Bench-User", "owner-0");
                using HttpResponseMessage resp = await client.SendAsync(req, ct);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            });

        Assert.True(apiMean < 50.0, $"Expected /api/projects mean < 50ms, actual {apiMean:F2}ms (p95={apiP95:F2}ms, alloc={apiAlloc}B)");
        Assert.True(indexMean < 100.0, $"Expected /teams SSR mean < 100ms, actual {indexMean:F2}ms (p95={indexP95:F2}ms, alloc={indexAlloc}B)");
        Assert.True(detailMean < 100.0, $"Expected /teams/{{slug}} SSR mean < 100ms, actual {detailMean:F2}ms (p95={detailP95:F2}ms, alloc={detailAlloc}B)");

        // Stress test 1: 32 concurrent multi-user requests (ensuring zero cross-user context bleed).
        Task[] concurrentHttp = Enumerable.Range(0, 32).Select(async i =>
        {
            string user = i % 2 == 0 ? "member-2" : "member-1";
            HttpStatusCode expected = i % 2 == 0 ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            using HttpRequestMessage req = new(HttpMethod.Get, new Uri("/api/projects", UriKind.Relative));
            req.Headers.Add("X-Bench-User", user);
            using HttpResponseMessage resp = await client.SendAsync(req, ct);
            Assert.Equal(expected, resp.StatusCode);
        }).ToArray();
        await Task.WhenAll(concurrentHttp);

        // Stress test 2: 16 concurrent callers racing to accept the same single-use invitation token.
        string raceToken;
        await using (AsyncServiceScope invScope = app.Services.CreateAsyncScope())
        {
            IKernTeamManager manager = invScope.ServiceProvider.GetRequiredService<IKernTeamManager>();
            IssuedTeamInvitation issued = await manager.CreateInvitationAsync(primaryTeamId, "race@example.test", "member", "owner-0", ct);
            raceToken = issued.PlaintextToken;
        }

        Task<AcceptInvitationResult>[] acceptRace = Enumerable.Range(0, 16).Select(async i =>
        {
            await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
            IKernTeamManager manager = scope.ServiceProvider.GetRequiredService<IKernTeamManager>();
            return await manager.AcceptInvitationAsync(raceToken, $"racer-{i}", ct);
        }).ToArray();
        AcceptInvitationResult[] raceResults = await Task.WhenAll(acceptRace);
        Assert.Equal(1, raceResults.Count(static r => r.Succeeded));
        Assert.Equal(15, raceResults.Count(static r => !r.Succeeded));
    }

    private async Task<(double MeanMs, double P95Ms, long AvgAllocBytes)> MeasureAsync(
        string name,
        int warmup,
        int iterations,
        Func<Task> action)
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
        double p50 = samples[samples.Length / 2];
        double p95 = samples[Math.Min(samples.Length - 1, (int)Math.Ceiling(samples.Length * 0.95) - 1)];
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{name}: mean={mean:F2}ms p50={p50:F2}ms p95={p95:F2}ms avgAlloc={avgAlloc:N0}B"));
        return (mean, p95, avgAlloc);
    }

    private sealed class BenchAuthPackage : IKernPackage
    {
        public void Register(KernPackageRegistrar app)
        {
            app.ConfigureServices(static services =>
            {
                services.AddAuthentication("Bench")
                    .AddScheme<AuthenticationSchemeOptions, BenchAuthHandler>("Bench", static _ => { });
                services.AddAuthorizationBuilder()
                    .AddPolicy("Authenticated", static p => p.RequireAuthenticatedUser());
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
            if (!Request.Headers.TryGetValue("X-Bench-User", out var user) || string.IsNullOrWhiteSpace(user.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new([new(ClaimTypes.NameIdentifier, user.ToString())], "Bench");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Bench")));
        }
    }
}
