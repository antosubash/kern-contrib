namespace Kern.Contrib.Analytics;

public sealed class InMemoryAnalyticsStore(TimeProvider timeProvider, int maxEvents = 50_000) : IAnalyticsStore
{
    private readonly Lock _gate = new();
    private readonly LinkedList<AnalyticsEvent> _events = [];

    public string DriverName => "in-memory";

    public Task WriteBatchAsync(IReadOnlyList<AnalyticsEvent> events, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (events.Count == 0)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            foreach (AnalyticsEvent ev in events)
            {
                _events.AddFirst(ev);
                while (_events.Count > maxEvents)
                {
                    _events.RemoveLast();
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<AnalyticsSummary> GetSummaryAsync(
        string window,
        TimeSpan duration,
        long droppedCount,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset cutoff = timeProvider.GetUtcNow().Subtract(duration);

        List<AnalyticsEvent> inWindow;
        lock (_gate)
        {
            inWindow = _events.Where(e => e.OccurredAt >= cutoff).ToList();
        }

        return Task.FromResult(BuildSummary(window, DriverName, inWindow, droppedCount));
    }

    public Task<int> PruneOlderThanAsync(TimeSpan retention, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset cutoff = timeProvider.GetUtcNow().Subtract(retention);
        int removed = 0;

        lock (_gate)
        {
            LinkedListNode<AnalyticsEvent>? node = _events.First;
            while (node is not null)
            {
                LinkedListNode<AnalyticsEvent>? next = node.Next;
                if (node.Value.OccurredAt < cutoff)
                {
                    _events.Remove(node);
                    removed++;
                }

                node = next;
            }
        }

        return Task.FromResult(removed);
    }

    internal static AnalyticsSummary BuildSummary(
        string window,
        string driverName,
        IReadOnlyList<AnalyticsEvent> events,
        long droppedCount)
    {
        long total = events.Count;
        List<AnalyticsEvent> views = events.Where(static e => string.Equals(e.EventName, "page_view", StringComparison.Ordinal)).ToList();
        long uniqueVisitors = events.Select(static e => e.VisitorHash).Distinct(StringComparer.Ordinal).Count();

        List<AnalyticsPathStat> topPaths = views
            .GroupBy(static e => e.Path, StringComparer.Ordinal)
            .Select(static g => new AnalyticsPathStat(
                g.Key,
                g.Count(),
                g.Select(static x => x.VisitorHash).Distinct(StringComparer.Ordinal).Count()))
            .OrderByDescending(static s => s.Views)
            .Take(15)
            .ToList();

        List<AnalyticsReferrerStat> topReferrers = views
            .Where(static e => !string.IsNullOrWhiteSpace(e.ReferrerHost))
            .GroupBy(static e => e.ReferrerHost!, StringComparer.OrdinalIgnoreCase)
            .Select(static g => new AnalyticsReferrerStat(g.Key, g.Count()))
            .OrderByDescending(static s => s.Visits)
            .Take(15)
            .ToList();

        return new AnalyticsSummary(window, driverName, total, views.Count, uniqueVisitors, droppedCount, topPaths, topReferrers);
    }
}
