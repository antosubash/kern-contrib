using Npgsql;

namespace Kern.Contrib.Analytics;

public sealed class PostgresAnalyticsStore : IAnalyticsStore, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private volatile bool _schemaEnsured;

    public PostgresAnalyticsStore(string connectionString)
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

        await PostgresAnalyticsSchema.EnsureCreatedAsync(_dataSource, cancellationToken);
        _schemaEnsured = true;
    }

    public async Task WriteBatchAsync(IReadOnlyList<AnalyticsEvent> events, CancellationToken cancellationToken = default)
    {
        if (events.Count == 0)
        {
            return;
        }

        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlBatch batch = new(conn);

        foreach (AnalyticsEvent ev in events)
        {
            NpgsqlBatchCommand cmd = new("""
                INSERT INTO kern_analytics_events
                    (id, event_name, path, referrer_host, visitor_hash, status_code, occurred_at)
                VALUES
                    (@id, @eventName, @path, @referrerHost, @visitorHash, @statusCode, @occurredAt)
                ON CONFLICT (id) DO NOTHING;
                """);
            cmd.Parameters.AddWithValue("id", ev.Id);
            cmd.Parameters.AddWithValue("eventName", ev.EventName);
            cmd.Parameters.AddWithValue("path", ev.Path);
            cmd.Parameters.AddWithValue("referrerHost", ev.ReferrerHost is not null ? (object)ev.ReferrerHost : DBNull.Value);
            cmd.Parameters.AddWithValue("visitorHash", ev.VisitorHash);
            cmd.Parameters.AddWithValue("statusCode", ev.StatusCode);
            cmd.Parameters.AddWithValue("occurredAt", ev.OccurredAt);
            batch.BatchCommands.Add(cmd);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<AnalyticsSummary> GetSummaryAsync(
        string window,
        TimeSpan duration,
        long droppedCount,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, event_name, path, referrer_host, visitor_hash, status_code, occurred_at
            FROM kern_analytics_events
            WHERE occurred_at >= now() - @duration
            ORDER BY occurred_at DESC
            LIMIT 10000;
            """;
        cmd.Parameters.AddWithValue("duration", duration);

        List<AnalyticsEvent> events = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string? refHost = await reader.IsDBNullAsync(3, cancellationToken) ? null : reader.GetString(3);
            DateTimeOffset occurredAt = await reader.GetFieldValueAsync<DateTimeOffset>(6, cancellationToken);
            events.Add(new AnalyticsEvent(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                refHost,
                reader.GetString(4),
                reader.GetInt32(5),
                occurredAt));
        }

        return InMemoryAnalyticsStore.BuildSummary(window, DriverName, events, droppedCount);
    }

    public async Task<int> PruneOlderThanAsync(TimeSpan retention, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_analytics_events WHERE occurred_at < now() - @retention;";
        cmd.Parameters.AddWithValue("retention", retention);
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
