using System.Collections.ObjectModel;

namespace Kern.Contrib.Monitor;

public sealed class KernMonitorOptions
{
    public const string DefaultRoutePrefix = "/_kern/monitor";
    public const string AssetNamespace = "kern-monitor";
    public const string StylesheetPath = "/vendor/kern-monitor/kern-monitor.css";

    public string RoutePrefix { get; set; } = DefaultRoutePrefix;

    public bool EnableUi { get; set; } = true;

    public string? AuthorizationPolicy { get; set; }

    public string Title { get; set; } = "Kern Monitor";

    public string? PostgresConnectionString { get; set; }

    public int BufferCapacity { get; set; } = 4096;

    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    public bool CaptureActivities { get; set; } = true;

    public Collection<string> ExcludedPathPrefixes { get; } =
    [
        DefaultRoutePrefix,
        "/vendor/",
        "/up",
        "/ready",
    ];
}
