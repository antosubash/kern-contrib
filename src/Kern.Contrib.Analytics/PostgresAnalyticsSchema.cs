using Npgsql;

namespace Kern.Contrib.Analytics;

internal static class PostgresAnalyticsSchema
{
    private const long _schemaAdvisoryLockKey = 739182704;

    private const string _createSchemaSql = """
        CREATE TABLE IF NOT EXISTS kern_analytics_events (
            id uuid PRIMARY KEY,
            event_name text NOT NULL,
            path text NOT NULL,
            referrer_host text NULL,
            visitor_hash text NOT NULL,
            status_code integer NOT NULL,
            occurred_at timestamptz NOT NULL DEFAULT now()
        );

        CREATE INDEX IF NOT EXISTS ix_kern_analytics_events_occurred_at
            ON kern_analytics_events (occurred_at DESC);

        CREATE INDEX IF NOT EXISTS ix_kern_analytics_events_path_occurred
            ON kern_analytics_events (path, occurred_at DESC);
        """;

    public static async Task EnsureCreatedAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(cancellationToken);

        await using (NpgsqlCommand check = conn.CreateCommand())
        {
            check.CommandText = "SELECT to_regclass('kern_analytics_events') IS NOT NULL;";
            if (await check.ExecuteScalarAsync(cancellationToken) is true)
            {
                return;
            }
        }

        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
        await using (NpgsqlCommand lockCmd = conn.CreateCommand())
        {
            lockCmd.Transaction = tx;
            lockCmd.CommandText = "SELECT pg_advisory_xact_lock(@key);";
            lockCmd.Parameters.AddWithValue("key", _schemaAdvisoryLockKey);
            await lockCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (NpgsqlCommand ddl = conn.CreateCommand())
        {
            ddl.Transaction = tx;
            ddl.CommandText = _createSchemaSql;
            await ddl.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }
}
