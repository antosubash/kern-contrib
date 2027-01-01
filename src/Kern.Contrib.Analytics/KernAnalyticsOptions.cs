using System.Collections.ObjectModel;

namespace Kern.Contrib.Analytics;

public sealed class KernAnalyticsOptions
{
    public const string DefaultRoutePrefix = "/_kern/analytics";
    public const string AssetNamespace = "kern-analytics";
    public const string StylesheetPath = "/vendor/kern-analytics/kern-analytics.css";

    public string RoutePrefix { get; set; } = DefaultRoutePrefix;

    public bool EnableUi { get; set; } = true;

    public string? AuthorizationPolicy { get; set; }

    public string Title { get; set; } = "Kern Analytics";

    public string? PostgresConnectionString { get; set; }

    public bool TrackPageVisits { get; set; } = true;

    public bool RespectDnt { get; set; } = true;

    public int BufferCapacity { get; set; } = 4096;

    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(90);

    public Collection<string> ExcludedPathPrefixes { get; } =
    [
        "/_kern/",
        "/api/",
        "/vendor/",
        "/up",
        "/ready",
    ];
}
