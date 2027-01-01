namespace Kern.Contrib.Admin;

/// <summary>
/// Configuration options for <see cref="KernAdminPackage"/>.
/// <see cref="AuthorizationPolicy"/> defaults to <c>null</c> and must be configured explicitly (fail closed).
/// </summary>
public sealed class KernAdminOptions
{
    public const string DefaultRoutePrefix = "/_kern/admin";
    public const string AssetNamespace = "kern-admin";
    public const string StylesheetPath = "/vendor/kern-admin/kern-admin.css";
    public const int MaxLimit = 500;
    public const int MaxTitleLength = 120;

    public string RoutePrefix { get; set; } = DefaultRoutePrefix;

    /// <summary>
    /// Required ASP.NET Core authorization policy name guarding every admin HTML, JSON, and action endpoint.
    /// Startup fails closed if left <c>null</c> or whitespace (Rules 10, 11 &amp; 14).
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    public string Title { get; set; } = "Kern Admin";

    /// <summary>
    /// Enables CSRF-protected safe mutation endpoints (retrying failed jobs and revoking active sessions).
    /// </summary>
    public bool EnableSafeActions { get; set; } = true;

    public int MaxFailedJobs { get; set; } = 50;

    public int MaxWorkflowRuns { get; set; } = 50;

    public int MaxSessions { get; set; } = 50;

    public int MaxRateLimitWindows { get; set; } = 50;

    public int MaxAuditEvents { get; set; } = 50;

    /// <summary>
    /// Additional queue names to inspect alongside the default queue from <c>KernJobsOptions</c>.
    /// </summary>
    public IList<string> QueueNames { get; } = [];
}
