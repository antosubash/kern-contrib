namespace Kern.Contrib.Monitor;

public sealed class InMemoryMonitorStore(TimeProvider timeProvider, int maxEntries = 20_000) : IMonitorStore
{
    private readonly Lock _gate = new();
    private readonly LinkedList<MonitorEntry> _entries = [];

    public string DriverName => "in-memory";

    public Task WriteBatchAsync(IReadOnlyList<MonitorEntry> entries, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entries.Count == 0)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            foreach (MonitorEntry entry in entries)
            {
                _entries.AddFirst(entry);
                while (_entries.Count > maxEntries)
                {
                    _entries.RemoveLast();
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MonitorEntry>> QueryAsync(MonitorQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        int limit = Math.Clamp(query.Limit, 1, 500);

        lock (_gate)
        {
            IEnumerable<MonitorEntry> seq = _entries;
            if (!string.IsNullOrWhiteSpace(query.Kind))
            {
                seq = seq.Where(e => string.Equals(e.Kind, query.Kind, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(query.TraceId))
            {
                seq = seq.Where(e => string.Equals(e.TraceId, query.TraceId, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(query.Outcome))
            {
                seq = seq.Where(e => string.Equals(e.Outcome, query.Outcome, StringComparison.OrdinalIgnoreCase));
            }

            if (query.Since is { } since)
            {
                seq = seq.Where(e => e.OccurredAt >= since);
            }

            return Task.FromResult<IReadOnlyList<MonitorEntry>>(seq.Take(limit).ToList());
        }
    }

    public Task<MonitorHealthSummary> GetSummaryAsync(
        string window,
        TimeSpan duration,
        long droppedCount,
        int recentLimit = 50,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset cutoff = timeProvider.GetUtcNow().Subtract(duration);
        int boundedRecent = Math.Clamp(recentLimit, 1, 200);

        List<MonitorEntry> inWindow;
        lock (_gate)
        {
            inWindow = _entries.Where(e => e.OccurredAt >= cutoff).ToList();
        }

        return Task.FromResult(BuildSummary(window, DriverName, inWindow, droppedCount, boundedRecent));
    }

    public Task<int> PruneOlderThanAsync(TimeSpan retention, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset cutoff = timeProvider.GetUtcNow().Subtract(retention);
        int removed = 0;

        lock (_gate)
        {
            LinkedListNode<MonitorEntry>? node = _entries.First;
            while (node is not null)
            {
                LinkedListNode<MonitorEntry>? next = node.Next;
                if (node.Value.OccurredAt < cutoff)
                {
                    _entries.Remove(node);
                    removed++;
                }

                node = next;
            }
        }

        return Task.FromResult(removed);
    }

    internal static MonitorHealthSummary BuildSummary(
        string window,
        string driverName,
        IReadOnlyList<MonitorEntry> entries,
        long droppedCount,
        int recentLimit)
    {
        long total = entries.Count;
        long errors = entries.Count(static e => string.Equals(e.Outcome, "error", StringComparison.OrdinalIgnoreCase));
        double errorRate = total == 0 ? 0.0 : (errors * 100.0) / total;

        double[] durations = entries.Select(static e => e.DurationMs).Order().ToArray();
        double mean = durations.Length == 0 ? 0.0 : durations.Average();
        double p95 = durations.Length == 0 ? 0.0 : durations[Math.Min(durations.Length - 1, (int)Math.Ceiling(durations.Length * 0.95) - 1)];

        List<MonitorRouteStat> slowest = entries
            .GroupBy(static e => e.Name, StringComparer.Ordinal)
            .Select(static g =>
            {
                double[] d = g.Select(static x => x.DurationMs).Order().ToArray();
                double gMean = d.Average();
                double gP95 = d[Math.Min(d.Length - 1, (int)Math.Ceiling(d.Length * 0.95) - 1)];
                long gErr = g.Count(static x => string.Equals(x.Outcome, "error", StringComparison.OrdinalIgnoreCase));
                return new MonitorRouteStat(g.Key, d.Length, gErr, gMean, gP95);
            })
            .OrderByDescending(static s => s.P95Ms)
            .Take(10)
            .ToList();

        List<MonitorEntry> recent = entries.Take(recentLimit).ToList();
        return new MonitorHealthSummary(window, driverName, total, errors, errorRate, mean, p95, droppedCount, slowest, recent);
    }
}
