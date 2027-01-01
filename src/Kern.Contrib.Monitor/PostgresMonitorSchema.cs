using Npgsql;

namespace Kern.Contrib.Monitor;

internal static class PostgresMonitorSchema
{
    private const long _schemaAdvisoryLockKey = 739182703;

    private const string _createSchemaSql = """
        CREATE TABLE IF NOT EXISTS kern_monitor_entries (
            id uuid PRIMARY KEY,
            trace_id text NOT NULL,
            kind text NOT NULL,
            name text NOT NULL,
            outcome text NOT NULL,
            status_code integer NULL,
            duration_ms double precision NOT NULL,
            error_type text NULL,
            occurred_at timestamptz NOT NULL DEFAULT now()
        );

        CREATE INDEX IF NOT EXISTS ix_kern_monitor_entries_occurred_at
            ON kern_monitor_entries (occurred_at DESC);

        CREATE INDEX IF NOT EXISTS ix_kern_monitor_entries_trace_id
            ON kern_monitor_entries (trace_id);
        """;

    public static async Task EnsureCreatedAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(cancellationToken);

        await using (NpgsqlCommand check = conn.CreateCommand())
        {
            check.CommandText = "SELECT to_regclass('kern_monitor_entries') IS NOT NULL;";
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
