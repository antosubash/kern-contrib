namespace Kern.Contrib.Analytics;

public interface IAnalyticsStore
{
    string DriverName { get; }

    Task WriteBatchAsync(IReadOnlyList<AnalyticsEvent> events, CancellationToken cancellationToken = default);

    Task<AnalyticsSummary> GetSummaryAsync(
        string window,
        TimeSpan duration,
        long droppedCount,
        CancellationToken cancellationToken = default);

    Task<int> PruneOlderThanAsync(TimeSpan retention, CancellationToken cancellationToken = default);
}
