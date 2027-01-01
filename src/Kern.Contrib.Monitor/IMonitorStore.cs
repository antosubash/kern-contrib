namespace Kern.Contrib.Monitor;

public interface IMonitorStore
{
    string DriverName { get; }

    Task WriteBatchAsync(IReadOnlyList<MonitorEntry> entries, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MonitorEntry>> QueryAsync(MonitorQuery query, CancellationToken cancellationToken = default);

    Task<MonitorHealthSummary> GetSummaryAsync(
        string window,
        TimeSpan duration,
        long droppedCount,
        int recentLimit = 50,
        CancellationToken cancellationToken = default);

    Task<int> PruneOlderThanAsync(TimeSpan retention, CancellationToken cancellationToken = default);
}
