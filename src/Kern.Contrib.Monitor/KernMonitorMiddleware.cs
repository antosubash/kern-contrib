using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kern.Contrib.Monitor;

internal sealed class KernMonitorMiddleware(
    RequestDelegate next,
    KernMonitorOptions options,
    IKernMonitorIngestor ingestor,
    TimeProvider timeProvider)
{
    public async Task InvokeAsync(HttpContext http)
    {
        string path = http.Request.Path.Value ?? "/";
        if (IsExcluded(path))
        {
            await next(http);
            return;
        }

        long startTimestamp = Stopwatch.GetTimestamp();
        string? errorType = null;
        try
        {
            await next(http);
        }
        catch (Exception ex)
        {
            errorType = ex.GetType().Name;
            throw;
        }
        finally
        {
            double elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            int statusCode = errorType is not null ? StatusCodes.Status500InternalServerError : http.Response.StatusCode;
            string outcome = (errorType is not null || statusCode >= 500) ? "error" : "ok";
            string traceId = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;

            // Prefer static route template (never query strings or raw user input — Rule 14).
            RouteEndpoint? routeEndpoint = http.GetEndpoint() as RouteEndpoint;
            string routeLabel = routeEndpoint?.RoutePattern.RawText ?? path;
            string name = $"{http.Request.Method} {routeLabel}";

            ingestor.Enqueue(new MonitorEntry(
                Guid.CreateVersion7(),
                traceId,
                "http",
                name,
                outcome,
                statusCode,
                elapsedMs,
                errorType,
                timeProvider.GetUtcNow()));
        }
    }

    private bool IsExcluded(string path)
    {
        foreach (string prefix in options.ExcludedPathPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
