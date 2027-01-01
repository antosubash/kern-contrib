namespace Kern.Contrib.Monitor;

public sealed record MonitorEntry(
    Guid Id,
    string TraceId,
    string Kind,
    string Name,
    string Outcome,
    int? StatusCode,
    double DurationMs,
    string? ErrorType,
    DateTimeOffset OccurredAt);

public sealed record MonitorQuery(
    string? Kind = null,
    string? TraceId = null,
    string? Outcome = null,
    DateTimeOffset? Since = null,
    int Limit = 100);

public sealed record MonitorRouteStat(
    string Name,
    long Count,
    long ErrorCount,
    double MeanMs,
    double P95Ms);

public sealed record MonitorHealthSummary(
    string Window,
    string DriverName,
    long TotalCount,
    long ErrorCount,
    double ErrorRatePercent,
    double MeanMs,
    double P95Ms,
    long DroppedCount,
    IReadOnlyList<MonitorRouteStat> SlowestEntries,
    IReadOnlyList<MonitorEntry> RecentEntries);
