using Kern.Contrib.Analytics.Components;
using Kern.Core.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Kern.Contrib.Analytics;

internal static class KernAnalyticsEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints, KernAnalyticsOptions options)
    {
        RouteGroupBuilder group = endpoints.MapGroup(options.RoutePrefix)
            .RequireAuthorization(options.AuthorizationPolicy!);

        group.MapGet("/", RenderDashboardAsync).WithName("kern.analytics.index");
        group.MapGet("/api/summary", GetSummaryAsync).WithName("kern.analytics.summary");
    }

    private static async Task<RazorComponentResult<AnalyticsPage>> RenderDashboardAsync(
        HttpContext http,
        KernAnalyticsOptions options,
        IAnalyticsStore store,
        IKernAnalytics analytics,
        IKernUiContextAccessor uiContext)
    {
        http.Response.Headers.CacheControl = "no-store";
        (string window, TimeSpan duration) = ResolveWindow(http.Request.Query["window"].FirstOrDefault());
        AnalyticsSummary summary = await store.GetSummaryAsync(window, duration, analytics.DroppedCount, http.RequestAborted);

        return new RazorComponentResult<AnalyticsPage>(new Dictionary<string, object?>
        {
            [nameof(AnalyticsPage.Title)] = options.Title,
            [nameof(AnalyticsPage.RoutePrefix)] = options.RoutePrefix,
            [nameof(AnalyticsPage.UiContext)] = uiContext.Current,
            [nameof(AnalyticsPage.Summary)] = summary,
        });
    }

    private static async Task<IResult> GetSummaryAsync(
        HttpContext http,
        IAnalyticsStore store,
        IKernAnalytics analytics)
    {
        http.Response.Headers.CacheControl = "no-store";
        (string window, TimeSpan duration) = ResolveWindow(http.Request.Query["window"].FirstOrDefault());
        AnalyticsSummary summary = await store.GetSummaryAsync(window, duration, analytics.DroppedCount, http.RequestAborted);
        return Results.Ok(summary);
    }

    private static (string Window, TimeSpan Duration) ResolveWindow(string? raw) => raw switch
    {
        "7d" => ("7d", TimeSpan.FromDays(7)),
        "30d" => ("30d", TimeSpan.FromDays(30)),
        _ => ("24h", TimeSpan.FromHours(24)),
    };
}
