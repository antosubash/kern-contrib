namespace Kern.Contrib.Admin;

/// <summary>
/// Redacted point-in-time operational snapshot returned by <c>KernAdminSnapshotService</c>.
/// Contains no connection strings, session keys, hashes, API tokens, cache keys/values,
/// rate-limit partition keys/IPs, or raw job/workflow payloads (Rule 14).
/// </summary>
public sealed record AdminDashboardSnapshot(
    string Title,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<AdminRouteSummary> Routes,
    AdminHealthSnapshot Health,
    AdminQueueSnapshot Queues,
    AdminWorkflowSnapshot Workflows,
    AdminSessionSnapshot Sessions,
    AdminCacheSnapshot Cache,
    AdminRateLimitSnapshot RateLimits,
    AdminVerifySnapshot Verify,
    AdminPermissionsSnapshot? Permissions = null,
    AdminSettingsSnapshot? Settings = null,
    AdminAuditSnapshot? Audit = null,
    AdminMaintenanceSnapshot? Maintenance = null,
    AdminBatchesSnapshot? Batches = null,
    AdminOutboxSnapshot? Outbox = null,
    AdminLocksSnapshot? Locks = null,
    AdminWebhooksSnapshot? Webhooks = null);

public sealed record AdminRouteSummary(
    IReadOnlyList<string> Methods,
    string Pattern,
    string? Name);

public sealed record AdminHealthSnapshot(
    bool Available,
    string Status,
    double TotalDurationMs,
    IReadOnlyList<AdminHealthCheckItem> Checks);

public sealed record AdminHealthCheckItem(
    string Name,
    string Status,
    double DurationMs,
    string? Description);

public sealed record AdminQueueSnapshot(
    bool Available,
    IReadOnlyList<AdminQueueSizeItem> Queues,
    IReadOnlyList<AdminFailedJobSummary> FailedJobs);

public sealed record AdminQueueSizeItem(
    string Queue,
    long Pending,
    long Delayed,
    long Reserved,
    long Failed);

public sealed record AdminFailedJobSummary(
    long Id,
    string Queue,
    string JobType,
    string ExceptionType,
    string ExceptionMessage,
    int Attempts,
    DateTimeOffset FailedAt);

public sealed record AdminWorkflowSnapshot(
    bool Available,
    IReadOnlyList<AdminWorkflowRunItem> Runs);

public sealed record AdminWorkflowRunItem(
    Guid RunId,
    string WorkflowName,
    string Queue,
    string Status,
    int Version,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? WakeAt,
    DateTimeOffset? CompletedAt,
    string? FailureType,
    string? FailureMessage);

public sealed record AdminSessionSnapshot(
    bool Available,
    IReadOnlyList<AdminSessionItem> ActiveSessions);

public sealed record AdminSessionItem(
    Guid SessionId,
    string UserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset ExpiresAt);

public sealed record AdminCacheSnapshot(
    bool Available,
    string? DriverName,
    long? ActiveEntryCount);

public sealed record AdminRateLimitSnapshot(
    bool Available,
    string? DriverName,
    IReadOnlyList<AdminRateLimitWindowSummary> ActiveWindows);

public sealed record AdminRateLimitWindowSummary(
    string Label,
    int HitCount,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd);

public sealed record AdminVerifySnapshot(
    bool Available,
    bool? Passed,
    DateTimeOffset? TimestampUtc,
    string? Target,
    int Total,
    int PassedCount,
    int FailedCount,
    int SkippedCount,
    double DurationMs,
    IReadOnlyList<AdminVerifyCheckSummary> Checks);

public sealed record AdminVerifyCheckSummary(
    string Feature,
    string Name,
    string Category,
    string Status,
    double DurationMs,
    string Message);

public sealed record AdminPermissionsSnapshot(
    bool Available,
    string? DriverName,
    int DeclaredPermissionCount,
    IReadOnlyList<AdminRoleSummary> Roles);

public sealed record AdminRoleSummary(
    string Name,
    bool IsSystem,
    int PermissionCount,
    DateTimeOffset UpdatedAt);

public sealed record AdminSettingsSnapshot(
    bool Available,
    string? DriverName,
    int DeclaredCount,
    int SecretCount,
    int GlobalOverrideCount);

public sealed record AdminAuditSnapshot(
    bool Available,
    string? DriverName,
    long TotalCount,
    long Last24HoursCount,
    long DeniedLast24HoursCount,
    long FailureLast24HoursCount,
    IReadOnlyList<AdminAuditEventItem> RecentEvents);

public sealed record AdminAuditEventItem(
    long Id,
    DateTimeOffset OccurredAt,
    string Action,
    string Outcome,
    string Actor,
    string Resource,
    string? TraceId);

public sealed record AdminMaintenanceSnapshot(
    bool Available,
    string? DriverName,
    bool IsEnabled,
    int? RetryAfterSeconds,
    bool PauseQueueWorkers,
    DateTimeOffset? UpdatedAt);

public sealed record AdminBatchesSnapshot(
    bool Available,
    IReadOnlyList<AdminBatchItem> Batches);

public sealed record AdminBatchItem(
    Guid BatchId,
    string Name,
    string Mode,
    string Status,
    int TotalJobs,
    int PendingJobs,
    int CompletedJobs,
    int FailedJobs,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt);

public sealed record AdminOutboxSnapshot(
    bool Available,
    long Pending,
    long Delayed,
    long Reserved,
    long Dispatched,
    long DeadLettered);

public sealed record AdminLocksSnapshot(
    bool Available,
    string? DriverName,
    IReadOnlyList<AdminLockItem> ActiveLocks);

public sealed record AdminLockItem(
    string NameHash,
    long FencingToken,
    DateTimeOffset AcquiredAt,
    DateTimeOffset ExpiresAt);

public sealed record AdminWebhooksSnapshot(
    bool Available,
    string? DriverName,
    IReadOnlyList<AdminWebhookEndpointItem> Endpoints);

public sealed record AdminWebhookEndpointItem(
    Guid Id,
    string TargetHost,
    bool Enabled,
    int EventTypeCount,
    int ConsecutiveFailures,
    string? DisabledReason,
    DateTimeOffset UpdatedAt);
