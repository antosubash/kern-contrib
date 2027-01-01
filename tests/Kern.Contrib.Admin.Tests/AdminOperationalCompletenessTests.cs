using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Kern.Core.Audit;
using Kern.Core.Locks;
using Kern.Core.Webhooks;
using Kern.Data.Outbox;
using Kern.Jobs;
using Kern.Jobs.Batches;
using Microsoft.Extensions.DependencyInjection;

namespace Kern.Contrib.Admin.Tests;

public sealed partial class AdminOperationalCompletenessTests
{
    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryTokenPattern();

    [Fact]
    public async Task AdminSnapshotAndHtml_ExposeRedactedBatchesOutboxLocksAndWebhooks_AndForgetFailedJobs()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using AdminTestHost app = await AdminTestHost.CreateAsync(ct);
        using HttpClient client = await app.CreateAdminClientAsync("admin-1", "admin@kern.local", ct);

        const string rawSecretLockName = "tenant:acme:billing-secret-lock";
        const string webhookSecret = "whsec_super_secret_signing_key_12345";
        const string webhookPathAndQuery = "/hooks/private?token=secret_query_token";

        // Seed batch, outbox, active lock, webhook endpoint, and a failed job.
        IJobBatchStore batchStore = app.Services.GetRequiredService<IJobBatchStore>();
        Guid batchId = Guid.CreateVersion7();
        _ = await batchStore.CreateBatchAsync(
            new CreateBatchRequest(
                batchId,
                "nightly-export",
                JobBatchMode.Batch,
                AllowFailures: false,
                [new JobBatchItemSpec("default", "export.item", "{\"secret\":\"omit\"}", MaxAttempts: 1)],
                ThenCallback: null,
                CatchCallback: null,
                FinallyCallback: null),
            ct);

        IOutboxStore outboxStore = app.Services.GetRequiredService<IOutboxStore>();
        _ = await outboxStore.InsertAsync(
            new OutboxEnqueueRequest("job", "{\"secret\":\"outbox-payload\"}", DedupKey: "admin-outbox-dedup"),
            transaction: null,
            cancellationToken: ct);

        IKernLock kernLock = app.Services.GetRequiredService<IKernLock>();
        await using IKernLockLease? lease = await kernLock.TryAcquireAsync(
            rawSecretLockName,
            TimeSpan.FromMinutes(5),
            cancellationToken: ct);
        Assert.NotNull(lease);

        IWebhookStore webhookStore = app.Services.GetRequiredService<IWebhookStore>();
        _ = await webhookStore.CreateEndpointAsync(
            new WebhookEndpointRegistration(
                $"https://hooks.example.test{webhookPathAndQuery}",
                webhookSecret,
                ["task.created"]),
            ct);

        IQueueDriver queueDriver = app.Services.GetRequiredService<IQueueDriver>();
        QueueEnqueueResult enqueued = await queueDriver.PushAsync(
            new QueueEnqueueItem("default", "admin.forget.probe", "{\"secret\":\"job-payload\"}", MaxAttempts: 1, TimeSpan.Zero, null),
            ct);
        Assert.True(enqueued.Enqueued);
        IReadOnlyList<ReservedJob> reserved = await queueDriver.ReserveBatchAsync("default", 1, TimeSpan.FromMinutes(1), "test-worker", ct);
        ReservedJob job = Assert.Single(reserved);
        Assert.True(await queueDriver.FailAsync(job.Id, job.LeaseToken, "InvalidOperationException", "boom", ct));
        IReadOnlyList<FailedJobRecord> failedBefore = await queueDriver.GetFailedAsync(10, ct);
        FailedJobRecord failedJob = Assert.Single(failedBefore);

        // 1. Snapshot JSON contains all four sections and redacts sensitive fields (Rule 14).
        using HttpResponseMessage snapshotResp = await client.GetAsync(new Uri("/_kern/admin/api/snapshot", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, snapshotResp.StatusCode);
        string snapshotJson = await snapshotResp.Content.ReadAsStringAsync(ct);

        Assert.Contains("nightly-export", snapshotJson, StringComparison.Ordinal);
        Assert.Contains("https://hooks.example.test", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain(rawSecretLockName, snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain(webhookSecret, snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_query_token", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("outbox-payload", snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain("job-payload", snapshotJson, StringComparison.Ordinal);

        // 2. HTML dashboard renders the new zero-JS sections and Forget button.
        using HttpResponseMessage dashResp = await client.GetAsync(new Uri("/_kern/admin", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
        string html = await dashResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Batches &amp; chains", html, StringComparison.Ordinal);
        Assert.Contains("Transactional outbox", html, StringComparison.Ordinal);
        Assert.Contains("Active distributed locks", html, StringComparison.Ordinal);
        Assert.Contains("Webhook endpoints", html, StringComparison.Ordinal);
        Assert.Contains("/_kern/admin/actions/jobs/forget", html, StringComparison.Ordinal);
        Assert.DoesNotContain(rawSecretLockName, html, StringComparison.Ordinal);
        Assert.DoesNotContain(webhookSecret, html, StringComparison.Ordinal);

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

        // 3. Reject missing CSRF, unknown fields, and invalid jobId (Rules 11 & 20).
        using (HttpRequestMessage noCsrf = new(HttpMethod.Post, new Uri("/_kern/admin/actions/jobs/forget", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("jobId", failedJob.Id.ToString(CultureInfo.InvariantCulture))]),
        })
        using (HttpResponseMessage noCsrfResp = await client.SendAsync(noCsrf, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);
        }

        using (HttpRequestMessage badField = new(HttpMethod.Post, new Uri("/_kern/admin/actions/jobs/forget", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("unexpected", "1"),
            ]),
        })
        using (HttpResponseMessage badFieldResp = await client.SendAsync(badField, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badFieldResp.StatusCode);
        }

        using (HttpRequestMessage badId = new(HttpMethod.Post, new Uri("/_kern/admin/actions/jobs/forget", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("jobId", "-5"),
            ]),
        })
        using (HttpResponseMessage badIdResp = await client.SendAsync(badId, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badIdResp.StatusCode);
        }

        // 4. Valid forget deletes the failed job and records an admin.jobs.forget audit event.
        using HttpRequestMessage forgetReq = new(HttpMethod.Post, new Uri("/_kern/admin/actions/jobs/forget", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("jobId", failedJob.Id.ToString(CultureInfo.InvariantCulture)),
            ]),
        };
        using HttpResponseMessage forgetResp = await client.SendAsync(forgetReq, ct);
        Assert.Equal(HttpStatusCode.Redirect, forgetResp.StatusCode);
        Assert.Contains("notice=job-forgotten&count=1", forgetResp.Headers.Location?.OriginalString, StringComparison.Ordinal);

        IReadOnlyList<FailedJobRecord> failedAfter = await queueDriver.GetFailedAsync(10, ct);
        Assert.Empty(failedAfter);

        IAuditStore auditStore = app.Services.GetRequiredService<IAuditStore>();
        IReadOnlyList<AuditEvent> events = await auditStore.QueryAsync(new AuditQuery { Action = "admin.jobs.forget", Limit = 10 }, ct);
        Assert.NotEmpty(events);
    }
}
