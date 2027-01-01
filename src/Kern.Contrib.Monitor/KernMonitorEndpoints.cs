using Kern.Contrib.Monitor.Components;
using Kern.Core.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Kern.Contrib.Monitor;

internal static class KernMonitorEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints, KernMonitorOptions options)
    {
        RouteGroupBuilder group = endpoints.MapGroup(options.RoutePrefix)
            .RequireAuthorization(options.AuthorizationPolicy!);

        group.MapGet("/", RenderDashboardAsync).WithName("kern.monitor.index");
        group.MapGet("/api/summary", GetSummaryAsync).WithName("kern.monitor.summary");
    }

    private static async Task<RazorComponentResult<MonitorPage>> RenderDashboardAsync(
        HttpContext http,
        KernMonitorOptions options,
        IMonitorStore store,
        IKernMonitorIngestor ingestor,
        IKernUiContextAccessor uiContext)
    {
        http.Response.Headers.CacheControl = "no-store";
        (string window, TimeSpan duration) = ResolveWindow(http.Request.Query["window"].FirstOrDefault());
        MonitorHealthSummary summary = await store.GetSummaryAsync(window, duration, ingestor.DroppedCount, 50, http.RequestAborted);

        return new RazorComponentResult<MonitorPage>(new Dictionary<string, object?>
        {
            [nameof(MonitorPage.Title)] = options.Title,
            [nameof(MonitorPage.RoutePrefix)] = options.RoutePrefix,
            [nameof(MonitorPage.UiContext)] = uiContext.Current,
            [nameof(MonitorPage.Summary)] = summary,
        });
    }

    private static async Task<IResult> GetSummaryAsync(
        HttpContext http,
        IMonitorStore store,
        IKernMonitorIngestor ingestor)
    {
        http.Response.Headers.CacheControl = "no-store";
        (string window, TimeSpan duration) = ResolveWindow(http.Request.Query["window"].FirstOrDefault());
        MonitorHealthSummary summary = await store.GetSummaryAsync(window, duration, ingestor.DroppedCount, 50, http.RequestAborted);
        return Results.Ok(summary);
    }

    private static (string Window, TimeSpan Duration) ResolveWindow(string? raw) => raw switch
    {
        "1h" => ("1h", TimeSpan.FromHours(1)),
        "6h" => ("6h", TimeSpan.FromHours(6)),
        "7d" => ("7d", TimeSpan.FromDays(7)),
        _ => ("24h", TimeSpan.FromHours(24)),
    };
}
