using System.Diagnostics;
using System.Globalization;
using Kern.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Kern.Contrib.Sharing.Tests;

public sealed class SharingStressAndBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public async Task SharingHotPaths_BenchmarkProfileAndConcurrentStress_StayFastAndRaceFree()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new() { EnableStaticAssets = false };
        options.Packages.Add(new KernSharingPackage(static s =>
        {
            s.MaxSharesPerResource = 2000;
            s.SetRoleHierarchy("viewer", "commenter", "editor", "admin");
        }));

        await using WebApplication app = KernApp.Build([], options);
        await using AsyncServiceScope seedScope = app.Services.CreateAsyncScope();
        IKernSharingService sharing = seedScope.ServiceProvider.GetRequiredService<IKernSharingService>();

        // Seed 1,000 shares across 200 documents and 10 teams/users.
        for (int i = 0; i < 200; i++)
        {
            ShareResource doc = new("document", $"doc-{i}");
            _ = await sharing.ShareAsync(doc, ShareSubject.User($"user-{i % 10}"), "viewer", "owner-0", cancellationToken: ct);
            _ = await sharing.ShareAsync(doc, ShareSubject.Team($"team-{i % 5}"), i % 2 == 0 ? "editor" : "commenter", "owner-0", cancellationToken: ct);
        }

        ShareResource hotDoc = new("document", "doc-42");
        ShareSubject[] hotSubjects = [ShareSubject.User("user-2"), ShareSubject.Team("team-2"), ShareSubject.Team("team-0")];

        (double canMean, double canP95, long canAlloc) = await MeasureAsync(
            "CanAccessAsync (multi-subject, 400 seeded shares)",
            warmup: 10,
            iterations: 200,
            async () =>
            {
                bool ok = await sharing.CanAccessAsync(hotDoc, hotSubjects, "editor", ct);
                Assert.True(ok);
            });

        (double listMean, double listP95, long listAlloc) = await MeasureAsync(
            "ListAccessibleResourceIdsAsync (400 seeded shares)",
            warmup: 5,
            iterations: 100,
            async () =>
            {
                IReadOnlyList<string> ids = await sharing.ListAccessibleResourceIdsAsync("document", hotSubjects, "viewer", 500, ct);
                Assert.NotEmpty(ids);
            });

        Assert.True(canMean < 5.0, $"Expected CanAccessAsync mean < 5ms, actual {canMean:F3}ms (p95={canP95:F3}ms, alloc={canAlloc}B)");
        Assert.True(listMean < 10.0, $"Expected ListAccessibleResourceIdsAsync mean < 10ms, actual {listMean:F3}ms (p95={listP95:F3}ms, alloc={listAlloc}B)");

        // Stress test: 32 concurrent grant/check/revoke workers on overlapping resources.
        Task[] workers = Enumerable.Range(0, 32).Select(async i =>
        {
            await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
            IKernSharingService svc = scope.ServiceProvider.GetRequiredService<IKernSharingService>();
            ShareResource res = new("document", $"stress-{i % 4}");
            ShareSubject sub = ShareSubject.User($"stress-user-{i}");

            _ = await svc.ShareAsync(res, sub, "editor", "owner-0", cancellationToken: ct);
            Assert.True(await svc.CanAccessAsync(res, [sub], "viewer", ct));
            Assert.True(await svc.CanAccessAsync(res, [sub], "editor", ct));
            Assert.False(await svc.CanAccessAsync(res, [sub], "admin", ct));
            Assert.True(await svc.RevokeAsync(res, sub, "owner-0", ct));
            Assert.False(await svc.CanAccessAsync(res, [sub], "viewer", ct));
        }).ToArray();
        await Task.WhenAll(workers);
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
            $"{name}: mean={mean:F3}ms p50={p50:F3}ms p95={p95:F3}ms avgAlloc={avgAlloc:N0}B"));
        return (mean, p95, avgAlloc);
    }
}
