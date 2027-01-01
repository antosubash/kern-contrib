using Microsoft.AspNetCore.Http;

namespace Kern.Contrib.Analytics;

internal sealed class KernAnalyticsMiddleware(
    RequestDelegate next,
    KernAnalyticsOptions options,
    IKernAnalytics analytics)
{
    public async Task InvokeAsync(HttpContext http)
    {
        await next(http);

        if (!options.TrackPageVisits || !HttpMethods.IsGet(http.Request.Method))
        {
            return;
        }

        if (http.Response.StatusCode is < 200 or >= 400)
        {
            return;
        }

        if (options.RespectDnt && string.Equals(http.Request.Headers["DNT"].FirstOrDefault(), "1", StringComparison.Ordinal))
        {
            return;
        }

        string path = http.Request.Path.Value ?? "/";
        foreach (string prefix in options.ExcludedPathPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        string? referrerHost = ExtractReferrerHost(http.Request.Headers.Referer.FirstOrDefault(), http.Request.Host.Host);
        string ip = http.Connection.RemoteIpAddress?.ToString() ?? "local";
        string ua = http.Request.Headers.UserAgent.FirstOrDefault() ?? "ua";
        analytics.TrackEvent("page_view", path, $"{ip}|{ua}", referrerHost, http.Response.StatusCode);
    }

    private static string? ExtractReferrerHost(string? referer, string currentHost)
    {
        if (string.IsNullOrWhiteSpace(referer) || !Uri.TryCreate(referer, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        return string.Equals(uri.Host, currentHost, StringComparison.OrdinalIgnoreCase)
            ? null
            : uri.Host;
    }
}
