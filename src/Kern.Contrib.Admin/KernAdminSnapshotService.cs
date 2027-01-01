using System.Globalization;
using Kern.Auth;
using Kern.Cache;
using Kern.Core;
using Kern.Core.Audit;
using Kern.Core.Locks;
using Kern.Core.Maintenance;
using Kern.Core.Webhooks;
using Kern.Data.Outbox;
using Kern.Jobs;
using Kern.Jobs.Batches;
using Kern.Jobs.Workflows;
using Kern.RateLimiting;
using Kern.Verify;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kern.Contrib.Admin;

/// <summary>
/// Collects a redacted, point-in-time operational snapshot from whichever Kern subsystems are
/// registered in the current scope's DI container (Rules 9 &amp; 14).
/// </summary>
public sealed class KernAdminSnapshotService
{
    private readonly KernAdminOptions _options;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _timeProvider;

    public KernAdminSnapshotService(
        KernAdminOptions options,
        IServiceProvider services,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _options = options;
        _services = services;
        _timeProvider = timeProvider;
    }

    public async Task<AdminDashboardSnapshot> CaptureAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AdminRouteSummary> routes = ReadRoutes();
        AdminHealthSnapshot health = await ReadHealthAsync(cancellationToken);
        AdminQueueSnapshot queues = await ReadQueuesAsync(cancellationToken);
        AdminWorkflowSnapshot workflows = await ReadWorkflowsAsync(cancellationToken);
        AdminSessionSnapshot sessions = await ReadSessionsAsync(cancellationToken);
        AdminCacheSnapshot cache = await ReadCacheAsync(cancellationToken);
        AdminRateLimitSnapshot rateLimits = await ReadRateLimitsAsync(cancellationToken);
        AdminVerifySnapshot verify = ReadVerifySummary();
        AdminPermissionsSnapshot permissions = await ReadPermissionsAsync(cancellationToken);
        AdminSettingsSnapshot settings = await ReadSettingsAsync(cancellationToken);
        AdminAuditSnapshot audit = await ReadAuditAsync(cancellationToken);
        AdminMaintenanceSnapshot maintenance = await ReadMaintenanceAsync(cancellationToken);
        AdminBatchesSnapshot batches = await ReadBatchesAsync(cancellationToken);
        AdminOutboxSnapshot outbox = await ReadOutboxAsync(cancellationToken);
        AdminLocksSnapshot locks = await ReadLocksAsync(cancellationToken);
        AdminWebhooksSnapshot webhooks = await ReadWebhooksAsync(cancellationToken);

        return new AdminDashboardSnapshot(
            _options.Title,
            _timeProvider.GetUtcNow(),
            routes,
            health,
            queues,
            workflows,
            sessions,
            cache,
            rateLimits,
            verify,
            permissions,
            settings,
            audit,
            maintenance,
            batches,
            outbox,
            locks,
            webhooks);
    }

    private IReadOnlyList<AdminRouteSummary> ReadRoutes()
    {
        IEnumerable<EndpointDataSource> sources = _services.GetServices<EndpointDataSource>();
        IReadOnlyList<KernRouteDescriptor> discovered = KernRouteInspector.GetRoutes(sources);
        return [.. discovered.Select(static route => new AdminRouteSummary(route.Methods, route.Pattern, route.Name))];
    }

    private async Task<AdminHealthSnapshot> ReadHealthAsync(CancellationToken cancellationToken)
    {
        HealthCheckService? healthService = _services.GetService<HealthCheckService>();
        if (healthService is null)
        {
            return new AdminHealthSnapshot(false, "Unavailable", 0, []);
        }

        HealthReport report = await healthService.CheckHealthAsync(cancellationToken);
        List<AdminHealthCheckItem> checks = [.. report.Entries
            .OrderBy(static entry => entry.Key, StringComparer.Ordinal)
            .Select(static entry => new AdminHealthCheckItem(
                entry.Key,
                entry.Value.Status.ToString(),
                Math.Round(entry.Value.Duration.TotalMilliseconds, 2),
                string.IsNullOrWhiteSpace(entry.Value.Description)
                    ? null
                    : KernAdminRedactor.RedactDiagnostic(entry.Value.Description)))];

        return new AdminHealthSnapshot(
            true,
            report.Status.ToString(),
            Math.Round(report.TotalDuration.TotalMilliseconds, 2),
            checks);
    }

    private async Task<AdminQueueSnapshot> ReadQueuesAsync(CancellationToken cancellationToken)
    {
        IQueueDriver? queueDriver = _services.GetService<IQueueDriver>();
        if (queueDriver is null)
        {
            return new AdminQueueSnapshot(false, [], []);
        }

        HashSet<string> queueNames = new(StringComparer.Ordinal);
        KernJobsOptions? jobsOptions = _services.GetService<KernJobsOptions>();
        if (jobsOptions is not null && !string.IsNullOrWhiteSpace(jobsOptions.DefaultQueue))
        {
            queueNames.Add(jobsOptions.DefaultQueue);
        }

        foreach (string queueName in _options.QueueNames)
        {
            queueNames.Add(queueName);
        }

        if (queueNames.Count == 0)
        {
            queueNames.Add("default");
        }

        List<AdminQueueSizeItem> sizes = new(queueNames.Count);
        foreach (string queueName in queueNames.Order(StringComparer.Ordinal))
        {
            QueueSizes q = await queueDriver.GetSizesAsync(queueName, cancellationToken);
            sizes.Add(new AdminQueueSizeItem(q.Queue, q.Pending, q.Delayed, q.Reserved, q.Failed));
        }

        IReadOnlyList<FailedJobRecord> failedRecords =
            await queueDriver.GetFailedAsync(_options.MaxFailedJobs, cancellationToken);
        List<AdminFailedJobSummary> failed = [.. failedRecords.Select(static record => new AdminFailedJobSummary(
            record.Id,
            record.Queue,
            record.JobType,
            record.ExceptionType,
            KernAdminRedactor.RedactDiagnostic(record.ExceptionMessage),
            record.Attempts,
            record.FailedAt))];

        return new AdminQueueSnapshot(true, sizes, failed);
    }

    private async Task<AdminWorkflowSnapshot> ReadWorkflowsAsync(CancellationToken cancellationToken)
    {
        IWorkflowStore? workflowStore = _services.GetService<IWorkflowStore>();
        if (workflowStore is null)
        {
            return new AdminWorkflowSnapshot(false, []);
        }

        IReadOnlyList<WorkflowRunSummary> runs =
            await workflowStore.ListRunsAsync(status: null, _options.MaxWorkflowRuns, cancellationToken);

        List<AdminWorkflowRunItem> items = [.. runs.Select(static run => new AdminWorkflowRunItem(
            run.RunId,
            run.WorkflowName,
            run.Queue,
            run.Status.ToString(),
            run.Version,
            run.UpdatedAt,
            run.WakeAt,
            run.CompletedAt,
            string.IsNullOrWhiteSpace(run.FailureType) ? null : run.FailureType,
            string.IsNullOrWhiteSpace(run.FailureMessage) ? null : KernAdminRedactor.RedactDiagnostic(run.FailureMessage)))];

        return new AdminWorkflowSnapshot(true, items);
    }

    private async Task<AdminSessionSnapshot> ReadSessionsAsync(CancellationToken cancellationToken)
    {
        IKernSessionManager? sessionManager = _services.GetService<IKernSessionManager>();
        if (sessionManager is null)
        {
            return new AdminSessionSnapshot(false, []);
        }

        IReadOnlyList<AuthSessionSummary> summaries =
            await sessionManager.ListActiveSessionsAsync(userId: null, _options.MaxSessions, cancellationToken);

        List<AdminSessionItem> sessions = [.. summaries
            .Where(static s => s.RevokedAt is null)
            .Select(static s => new AdminSessionItem(
                s.SessionId,
                KernAdminRedactor.RedactDiagnostic(s.UserId),
                s.CreatedAt,
                s.LastSeenAt,
                s.ExpiresAt))];

        return new AdminSessionSnapshot(true, sessions);
    }

    private async Task<AdminCacheSnapshot> ReadCacheAsync(CancellationToken cancellationToken)
    {
        IKernCacheStore? cacheStore = _services.GetService<IKernCacheStore>();
        if (cacheStore is null)
        {
            return new AdminCacheSnapshot(false, null, null);
        }

        long activeCount = await cacheStore.CountActiveAsync(cancellationToken);
        return new AdminCacheSnapshot(true, cacheStore.DriverName, activeCount);
    }

    private async Task<AdminRateLimitSnapshot> ReadRateLimitsAsync(CancellationToken cancellationToken)
    {
        IRateLimitStore? rateLimitStore = _services.GetService<IRateLimitStore>();
        if (rateLimitStore is null)
        {
            return new AdminRateLimitSnapshot(false, null, []);
        }

        IReadOnlyList<RateLimitBucketSummary> buckets =
            await rateLimitStore.ListActiveAsync(_options.MaxRateLimitWindows, cancellationToken);

        List<AdminRateLimitWindowSummary> windows = new(buckets.Count);
        for (int index = 0; index < buckets.Count; index++)
        {
            RateLimitBucketSummary bucket = buckets[index];
            // Never expose raw PartitionKey (may contain client IP addresses or user identifiers — Rule 14).
            string label = string.Create(CultureInfo.InvariantCulture, $"window #{index + 1}");
            windows.Add(new AdminRateLimitWindowSummary(label, bucket.HitCount, bucket.WindowStart, bucket.WindowEnd));
        }

        return new AdminRateLimitSnapshot(true, rateLimitStore.DriverName, windows);
    }

    private AdminVerifySnapshot ReadVerifySummary()
    {
        IKernVerifyReportStore? reportStore = _services.GetService<IKernVerifyReportStore>();
        VerifyReport? report = reportStore?.GetLatest();
        if (report is null)
        {
            return new AdminVerifySnapshot(false, null, null, null, 0, 0, 0, 0, 0, []);
        }

        List<AdminVerifyCheckSummary> checks = [.. report.Checks.Select(static check => new AdminVerifyCheckSummary(
            check.Feature,
            check.Name,
            check.Category.ToString(),
            check.Status.ToString(),
            check.DurationMs,
            KernAdminRedactor.RedactDiagnostic(check.Message)))];

        return new AdminVerifySnapshot(
            true,
            report.Passed,
            report.TimestampUtc,
            KernAdminRedactor.RedactDiagnostic(report.Target),
            report.Summary.Total,
            report.Summary.Passed,
            report.Summary.Failed,
            report.Summary.Skipped,
            report.Summary.DurationMs,
            checks);
    }

    private async Task<AdminPermissionsSnapshot> ReadPermissionsAsync(CancellationToken cancellationToken)
    {
        Kern.Core.Permissions.IPermissionStore? store = _services.GetService<Kern.Core.Permissions.IPermissionStore>();
        Kern.Core.Permissions.KernPermissionsOptions? options = _services.GetService<Kern.Core.Permissions.KernPermissionsOptions>();
        if (store is null || options is null)
        {
            return new AdminPermissionsSnapshot(false, null, 0, []);
        }

        IReadOnlyList<Kern.Core.Permissions.KernRoleDefinition> roles = await store.ListRolesAsync(cancellationToken);
        List<AdminRoleSummary> summaries = [.. roles.Select(static r => new AdminRoleSummary(
            r.Role.Name,
            r.IsSystem,
            r.Permissions.Count,
            r.UpdatedAt))];

        return new AdminPermissionsSnapshot(
            true,
            store.DriverName,
            options.DeclaredPermissions.Count,
            summaries);
    }

    private async Task<AdminSettingsSnapshot> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        Kern.Core.Settings.ISettingStore? store = _services.GetService<Kern.Core.Settings.ISettingStore>();
        Kern.Core.Settings.KernSettingsOptions? options = _services.GetService<Kern.Core.Settings.KernSettingsOptions>();
        if (store is null || options is null)
        {
            return new AdminSettingsSnapshot(false, null, 0, 0, 0);
        }

        IReadOnlyList<Kern.Core.Settings.SettingRecord> globals = await store.ListAsync(
            Kern.Core.Settings.SettingScope.Global,
            string.Empty,
            cancellationToken);
        int secretCount = options.DeclaredSettings.Values.Count(static d => d.IsSecret);

        return new AdminSettingsSnapshot(
            true,
            store.DriverName,
            options.DeclaredSettings.Count,
            secretCount,
            globals.Count);
    }

    private async Task<AdminAuditSnapshot> ReadAuditAsync(CancellationToken cancellationToken)
    {
        IKernAuditLog? auditLog = _services.GetService<IKernAuditLog>();
        if (auditLog is null)
        {
            return new AdminAuditSnapshot(false, null, 0, 0, 0, 0, []);
        }

        AuditStats stats = await auditLog.GetStatsAsync(cancellationToken);
        IReadOnlyList<AuditEvent> recent = await auditLog.QueryAsync(
            new AuditQuery { Limit = _options.MaxAuditEvents },
            cancellationToken);

        List<AdminAuditEventItem> items = [.. recent.Select(static entry => new AdminAuditEventItem(
            entry.Id,
            entry.OccurredAt,
            entry.Action,
            KernAuditRedactor.ToLowerString(entry.Outcome),
            FormatAuditActor(entry),
            FormatAuditResource(entry),
            entry.TraceId))];

        return new AdminAuditSnapshot(
            true,
            stats.DriverName,
            stats.TotalCount,
            stats.Last24HoursCount,
            stats.DeniedLast24HoursCount,
            stats.FailureLast24HoursCount,
            items);
    }

    private static string FormatAuditActor(AuditEvent entry)
    {
        string actorType = KernAuditRedactor.ToSnakeCase(entry.ActorType);
        return entry.ActorIdHash is null
            ? actorType
            : $"{actorType}:{KernAuditRedactor.ShortenHash(entry.ActorIdHash)}";
    }

    private static string FormatAuditResource(AuditEvent entry)
    {
        if (entry.ResourceType is null)
        {
            return "—";
        }

        if (entry.ResourceKey is not null)
        {
            return $"{entry.ResourceType}:{KernAdminRedactor.RedactDiagnostic(entry.ResourceKey)}";
        }

        if (entry.ResourceIdHash is not null)
        {
            return $"{entry.ResourceType}:{KernAuditRedactor.ShortenHash(entry.ResourceIdHash)}";
        }

        return entry.ResourceType;
    }

    private async Task<AdminMaintenanceSnapshot> ReadMaintenanceAsync(CancellationToken cancellationToken)
    {
        IKernMaintenanceService? maintenance = _services.GetService<IKernMaintenanceService>();
        if (maintenance is null)
        {
            return new AdminMaintenanceSnapshot(false, null, false, null, false, null);
        }

        MaintenanceState state = await maintenance.GetStateAsync(cancellationToken);
        // Never expose BypassSecretHash or raw bypass secrets in Admin snapshots (Rule 14).
        return new AdminMaintenanceSnapshot(
            Available: true,
            DriverName: maintenance.DriverName,
            IsEnabled: state.IsEnabled,
            RetryAfterSeconds: state.IsEnabled ? state.RetryAfterSeconds : null,
            PauseQueueWorkers: state.IsEnabled && state.PauseQueueWorkers,
            UpdatedAt: state.UpdatedAt);
    }

    private async Task<AdminBatchesSnapshot> ReadBatchesAsync(CancellationToken cancellationToken)
    {
        IJobBatchStore? batchStore = _services.GetService<IJobBatchStore>();
        if (batchStore is null)
        {
            return new AdminBatchesSnapshot(false, []);
        }

        IReadOnlyList<JobBatchSummary> batches = await batchStore.ListBatchesAsync(_options.MaxFailedJobs, null, cancellationToken);
        List<AdminBatchItem> items = [.. batches.Select(static batch => new AdminBatchItem(
            batch.BatchId,
            KernAdminRedactor.RedactDiagnostic(batch.Name),
            batch.Mode.ToString(),
            batch.Status.ToString(),
            batch.TotalJobs,
            batch.PendingJobs,
            batch.CompletedJobs,
            batch.FailedJobs,
            batch.CreatedAt,
            batch.FinishedAt))];

        return new AdminBatchesSnapshot(true, items);
    }

    private async Task<AdminOutboxSnapshot> ReadOutboxAsync(CancellationToken cancellationToken)
    {
        IOutboxStore? outboxStore = _services.GetService<IOutboxStore>();
        if (outboxStore is null)
        {
            return new AdminOutboxSnapshot(false, 0, 0, 0, 0, 0);
        }

        OutboxStats stats = await outboxStore.GetStatsAsync(cancellationToken);
        return new AdminOutboxSnapshot(
            true,
            stats.Pending,
            stats.Delayed,
            stats.Reserved,
            stats.Dispatched,
            stats.DeadLettered);
    }

    private async Task<AdminLocksSnapshot> ReadLocksAsync(CancellationToken cancellationToken)
    {
        ILockStore? lockStore = _services.GetService<ILockStore>();
        if (lockStore is null)
        {
            return new AdminLocksSnapshot(false, null, []);
        }

        IReadOnlyList<LockSummary> active = await lockStore.ListActiveAsync(_options.MaxFailedJobs, cancellationToken);
        // Never expose raw lock names or owner tokens in Admin snapshots (Rule 14).
        List<AdminLockItem> items = [.. active.Select(static item => new AdminLockItem(
            item.NameHash,
            item.FencingToken,
            item.AcquiredAt,
            item.ExpiresAt))];

        return new AdminLocksSnapshot(true, lockStore.GetType().Name, items);
    }

    private async Task<AdminWebhooksSnapshot> ReadWebhooksAsync(CancellationToken cancellationToken)
    {
        IWebhookStore? webhookStore = _services.GetService<IWebhookStore>();
        if (webhookStore is null)
        {
            return new AdminWebhooksSnapshot(false, null, []);
        }

        IReadOnlyList<WebhookEndpointRecord> endpoints = await webhookStore.ListEndpointsAsync(
            includeDisabled: true,
            limit: _options.MaxFailedJobs,
            cancellationToken: cancellationToken);

        // Redact URLs to scheme + host only and omit signing secrets/payloads (Rule 14).
        List<AdminWebhookEndpointItem> items = [.. endpoints.Select(static endpoint => new AdminWebhookEndpointItem(
            endpoint.Id,
            WebhookValidation.RedactUrl(endpoint.Url),
            endpoint.Enabled,
            endpoint.EventTypes.Count,
            endpoint.ConsecutiveFailures,
            string.IsNullOrWhiteSpace(endpoint.DisabledReason)
                ? null
                : KernAdminRedactor.RedactDiagnostic(endpoint.DisabledReason),
            endpoint.UpdatedAt))];

        return new AdminWebhooksSnapshot(true, webhookStore.DriverName, items);
    }
}
