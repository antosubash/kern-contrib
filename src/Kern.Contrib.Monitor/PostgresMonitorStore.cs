using Npgsql;

namespace Kern.Contrib.Monitor;

public sealed class PostgresMonitorStore : IMonitorStore, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private volatile bool _schemaEnsured;

    public PostgresMonitorStore(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public string DriverName => "postgres";

    public async ValueTask DisposeAsync()
    {
        await _dataSource.DisposeAsync();
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaEnsured)
        {
            return;
        }

        await PostgresMonitorSchema.EnsureCreatedAsync(_dataSource, cancellationToken);
        _schemaEnsured = true;
    }

    public async Task WriteBatchAsync(IReadOnlyList<MonitorEntry> entries, CancellationToken cancellationToken = default)
    {
        if (entries.Count == 0)
        {
            return;
        }

        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlBatch batch = new(conn);

        foreach (MonitorEntry e in entries)
        {
            NpgsqlBatchCommand cmd = new("""
                INSERT INTO kern_monitor_entries
                    (id, trace_id, kind, name, outcome, status_code, duration_ms, error_type, occurred_at)
                VALUES
                    (@id, @traceId, @kind, @name, @outcome, @statusCode, @durationMs, @errorType, @occurredAt)
                ON CONFLICT (id) DO NOTHING;
                """);
            cmd.Parameters.AddWithValue("id", e.Id);
            cmd.Parameters.AddWithValue("traceId", e.TraceId);
            cmd.Parameters.AddWithValue("kind", e.Kind);
            cmd.Parameters.AddWithValue("name", e.Name);
            cmd.Parameters.AddWithValue("outcome", e.Outcome);
            cmd.Parameters.AddWithValue("statusCode", e.StatusCode.HasValue ? (object)e.StatusCode.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("durationMs", e.DurationMs);
            cmd.Parameters.AddWithValue("errorType", e.ErrorType is not null ? (object)e.ErrorType : DBNull.Value);
            cmd.Parameters.AddWithValue("occurredAt", e.OccurredAt);
            batch.BatchCommands.Add(cmd);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MonitorEntry>> QueryAsync(MonitorQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await EnsureSchemaAsync(cancellationToken);
        int limit = Math.Clamp(query.Limit, 1, 500);

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, trace_id, kind, name, outcome, status_code, duration_ms, error_type, occurred_at
            FROM kern_monitor_entries
            WHERE (@kind IS NULL OR lower(kind) = lower(@kind))
              AND (@traceId IS NULL OR lower(trace_id) = lower(@traceId))
              AND (@outcome IS NULL OR lower(outcome) = lower(@outcome))
              AND (@since IS NULL OR occurred_at >= @since)
            ORDER BY occurred_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("kind", query.Kind is not null ? (object)query.Kind : DBNull.Value);
        cmd.Parameters.AddWithValue("traceId", query.TraceId is not null ? (object)query.TraceId : DBNull.Value);
        cmd.Parameters.AddWithValue("outcome", query.Outcome is not null ? (object)query.Outcome : DBNull.Value);
        cmd.Parameters.AddWithValue("since", query.Since.HasValue ? (object)query.Since.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);

        List<MonitorEntry> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(await ReadEntryAsync(reader, cancellationToken));
        }

        return results;
    }

    public async Task<MonitorHealthSummary> GetSummaryAsync(
        string window,
        TimeSpan duration,
        long droppedCount,
        int recentLimit = 50,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        int boundedRecent = Math.Clamp(recentLimit, 1, 200);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, trace_id, kind, name, outcome, status_code, duration_ms, error_type, occurred_at
            FROM kern_monitor_entries
            WHERE occurred_at >= now() - @duration
            ORDER BY occurred_at DESC
            LIMIT 5000;
            """;
        cmd.Parameters.AddWithValue("duration", duration);

        List<MonitorEntry> entries = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(await ReadEntryAsync(reader, cancellationToken));
        }

        return InMemoryMonitorStore.BuildSummary(window, DriverName, entries, droppedCount, boundedRecent);
    }

    public async Task<int> PruneOlderThanAsync(TimeSpan retention, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_monitor_entries WHERE occurred_at < now() - @retention;";
        cmd.Parameters.AddWithValue("retention", retention);
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<MonitorEntry> ReadEntryAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        int? statusCode = await reader.IsDBNullAsync(5, ct) ? null : reader.GetInt32(5);
        string? errorType = await reader.IsDBNullAsync(7, ct) ? null : reader.GetString(7);
        DateTimeOffset occurredAt = await reader.GetFieldValueAsync<DateTimeOffset>(8, ct);
        return new MonitorEntry(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            statusCode,
            reader.GetDouble(6),
            errorType,
            occurredAt);
    }
}
