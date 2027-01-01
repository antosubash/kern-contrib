using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Kern.Contrib.Admin;
using Kern.Core.Locks;
using Kern.Core.Webhooks;
using Kern.Data.Outbox;
using Kern.Jobs;
using Kern.Jobs.Batches;
using Microsoft.Extensions.DependencyInjection;

namespace Kern.Contrib.Admin.Tests;

public sealed partial class AdminSnapshotBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryTokenPattern();

    public AdminSnapshotBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task AdminSnapshotAndSsrDashboard_PopulatedStores_StayFastAndConcurrentSafe()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const int benchIterations = 20;
        const int benchWarmup = 3;

        await using AdminTestHost app = await AdminTestHost.CreateAsync(ct);
        using HttpClient client = await app.CreateAdminClientAsync("admin-bench", "admin-bench@kern.local", ct);

        // Seed all 4 new platform stores with realistic operational rows.
        IJobBatchStore batchStore = app.Services.GetRequiredService<IJobBatchStore>();
        for (int i = 0; i < 10; i++)
        {
            _ = await batchStore.CreateBatchAsync(
                new CreateBatchRequest(
                    Guid.CreateVersion7(),
                    $"batch-{i}",
                    JobBatchMode.Batch,
                    AllowFailures: false,
                    [new JobBatchItemSpec("default", "bench.item", "{}", MaxAttempts: 1)],
                    ThenCallback: null,
                    CatchCallback: null,
                    FinallyCallback: null),
                ct);
        }

        IOutboxStore outboxStore = app.Services.GetRequiredService<IOutboxStore>();
        for (int i = 0; i < 15; i++)
        {
            _ = await outboxStore.InsertAsync(
                new OutboxEnqueueRequest("job", "{}", DedupKey: $"bench-outbox-{i}"),
                transaction: null,
                cancellationToken: ct);
        }

        IKernLock kernLock = app.Services.GetRequiredService<IKernLock>();
        List<IKernLockLease> leases = [];
        try
        {
            for (int i = 0; i < 5; i++)
            {
                IKernLockLease? lease = await kernLock.TryAcquireAsync($"bench-lock-{i}", TimeSpan.FromMinutes(5), cancellationToken: ct);
                Assert.NotNull(lease);
                leases.Add(lease);
            }

            IWebhookStore webhookStore = app.Services.GetRequiredService<IWebhookStore>();
            for (int i = 0; i < 5; i++)
            {
                _ = await webhookStore.CreateEndpointAsync(
                    new WebhookEndpointRegistration($"https://hooks-{i}.example.test/receive?token=secret", "whsec_bench_secret", ["task.created"]),
                    ct);
            }

            // Profile individual readers to isolate any hot-path bottleneck.
            await using (AsyncServiceScope diagScope = app.Services.CreateAsyncScope())
            {
                IServiceProvider sp = diagScope.ServiceProvider;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                _ = await sp.GetRequiredService<IJobBatchStore>().ListBatchesAsync(20, null, ct);
                double batchMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                _ = await sp.GetRequiredService<IOutboxStore>().GetStatsAsync(ct);
                double outboxMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                _ = await sp.GetRequiredService<ILockStore>().ListActiveAsync(20, ct);
                double locksMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                _ = await sp.GetRequiredService<IWebhookStore>().ListEndpointsAsync(true, 20, ct);
                double webhooksMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                AdminDashboardSnapshot sample = await sp.GetRequiredService<KernAdminSnapshotService>().CaptureAsync(ct);
                double captureMs = sw.Elapsed.TotalMilliseconds;
                string checksSummary = string.Join(", ", sample.Health.Checks.Select(static c => $"{c.Name}={c.DurationMs:F2}ms({c.Status})"));
                _output.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Breakdown: batches={batchMs:F2}ms outbox={outboxMs:F2}ms locks={locksMs:F2}ms webhooks={webhooksMs:F2}ms fullCapture={captureMs:F2}ms healthTotal={sample.Health.TotalDurationMs:F2}ms ({checksSummary})"));
            }

            int httpIterations = Math.Min(benchIterations, 20);
            int httpWarmup = Math.Min(benchWarmup, 3);

            AdminBenchmarkMetrics.BenchmarkResult captureDirect = await AdminBenchmarkMetrics.MeasureAsync(
                "KernAdminSnapshotService.CaptureAsync (populated)",
                httpWarmup,
                httpIterations,
                async _ =>
                {
                    await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
                    KernAdminSnapshotService svc = scope.ServiceProvider.GetRequiredService<KernAdminSnapshotService>();
                    AdminDashboardSnapshot snap = await svc.CaptureAsync(ct);
                    Assert.True(snap.Batches?.Available);
                    Assert.True(snap.Outbox?.Available);
                    Assert.True(snap.Locks?.Available);
                    Assert.True(snap.Webhooks?.Available);
                });

            AdminBenchmarkMetrics.BenchmarkResult snapshotApi = await AdminBenchmarkMetrics.MeasureAsync(
                "GET /_kern/admin/api/snapshot (populated)",
                httpWarmup,
                httpIterations,
                async _ =>
                {
                    using HttpResponseMessage resp = await client.GetAsync(new Uri("/_kern/admin/api/snapshot", UriKind.Relative), ct);
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                });

            AdminBenchmarkMetrics.BenchmarkResult ssrDashboard = await AdminBenchmarkMetrics.MeasureAsync(
                "GET /_kern/admin (Blazor SSR, populated)",
                httpWarmup,
                httpIterations,
                async _ =>
                {
                    using HttpResponseMessage resp = await client.GetAsync(new Uri("/_kern/admin", UriKind.Relative), ct);
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                });

            _output.WriteLine(captureDirect.Format());
            _output.WriteLine(snapshotApi.Format());
            _output.WriteLine(ssrDashboard.Format());

            // Concurrent snapshot stress across 16 parallel requests.
            Task<HttpStatusCode>[] concurrent = Enumerable.Range(0, 16)
                .Select(async _ =>
                {
                    using HttpResponseMessage resp = await client.GetAsync(new Uri("/_kern/admin/api/snapshot", UriKind.Relative), ct);
                    return resp.StatusCode;
                })
                .ToArray();
            HttpStatusCode[] statuses = await Task.WhenAll(concurrent);
            Assert.All(statuses, static s => Assert.Equal(HttpStatusCode.OK, s));

            // SSR render overhead over snapshot JSON should remain modest (< 100 ms mean delta).
            double ssrOverheadMs = ssrDashboard.MeanMs - snapshotApi.MeanMs;
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Blazor SSR overhead over JSON snapshot: {ssrOverheadMs:F2} ms"));
            Assert.True(ssrOverheadMs < 100.0, $"Expected SSR render overhead < 100 ms, actual {ssrOverheadMs:F2} ms.");
        }
        finally
        {
            foreach (IKernLockLease lease in leases)
            {
                await lease.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task ForgetFailedJobs_WithoutJobId_ClearsAllAndHandlesEmptyQueue()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using AdminTestHost app = await AdminTestHost.CreateAsync(ct);
        using HttpClient client = await app.CreateAdminClientAsync("admin-forget-all", "admin-all@kern.local", ct);

        IQueueDriver queueDriver = app.Services.GetRequiredService<IQueueDriver>();
        for (int i = 0; i < 3; i++)
        {
            QueueEnqueueResult pushed = await queueDriver.PushAsync(
                new QueueEnqueueItem("default", $"forget.all.{i}", "{}", MaxAttempts: 1, TimeSpan.Zero, null),
                ct);
            Assert.True(pushed.Enqueued);
        }

        IReadOnlyList<ReservedJob> reserved = await queueDriver.ReserveBatchAsync("default", 3, TimeSpan.FromMinutes(1), "worker-1", ct);
        Assert.Equal(3, reserved.Count);
        foreach (ReservedJob job in reserved)
        {
            Assert.True(await queueDriver.FailAsync(job.Id, job.LeaseToken, "InvalidOperationException", "boom", ct));
        }

        Assert.Equal(3, (await queueDriver.GetFailedAsync(10, ct)).Count);

        using HttpResponseMessage dashResp = await client.GetAsync(new Uri("/_kern/admin", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
        string html = await dashResp.Content.ReadAsStringAsync(ct);
        Match tokenMatch = AntiforgeryTokenPattern().Match(html);
        Assert.True(tokenMatch.Success);
        string csrfToken = tokenMatch.Groups[1].Value;

        string? antiforgeryCookie = dashResp.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies)
            ? cookies.FirstOrDefault(static c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal))?.Split(';', 2)[0]
            : null;
        if (!string.IsNullOrEmpty(antiforgeryCookie))
        {
            string existingCookie = client.DefaultRequestHeaders.TryGetValues("Cookie", out IEnumerable<string>? existing)
                ? string.Join("; ", existing)
                : string.Empty;
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", string.IsNullOrEmpty(existingCookie) ? antiforgeryCookie : $"{existingCookie}; {antiforgeryCookie}");
        }

        // Forget all failed jobs (no jobId form field).
        using (HttpRequestMessage forgetAll = new(HttpMethod.Post, new Uri("/_kern/admin/actions/jobs/forget", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken)]),
        })
        using (HttpResponseMessage resp = await client.SendAsync(forgetAll, ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
            Assert.Contains("notice=job-forgotten&count=3", resp.Headers.Location?.OriginalString, StringComparison.Ordinal);
        }

        Assert.Empty(await queueDriver.GetFailedAsync(10, ct));

        // Calling forget-all again when empty must still succeed idempotently.
        using (HttpRequestMessage forgetEmpty = new(HttpMethod.Post, new Uri("/_kern/admin/actions/jobs/forget", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken)]),
        })
        using (HttpResponseMessage resp = await client.SendAsync(forgetEmpty, ct))
        {
            Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
            Assert.Contains("notice=job-forget-missing", resp.Headers.Location?.OriginalString, StringComparison.Ordinal);
        }
    }
}
