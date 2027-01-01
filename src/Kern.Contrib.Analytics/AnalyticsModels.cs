namespace Kern.Contrib.Analytics;

public sealed record AnalyticsEvent(
    Guid Id,
    string EventName,
    string Path,
    string? ReferrerHost,
    string VisitorHash,
    int StatusCode,
    DateTimeOffset OccurredAt);

public sealed record AnalyticsPathStat(string Path, long Views, long UniqueVisitors);

public sealed record AnalyticsReferrerStat(string ReferrerHost, long Visits);

public sealed record AnalyticsSummary(
    string Window,
    string DriverName,
    long TotalEvents,
    long PageViews,
    long UniqueVisitors,
    long DroppedCount,
    IReadOnlyList<AnalyticsPathStat> TopPaths,
    IReadOnlyList<AnalyticsReferrerStat> TopReferrers);
