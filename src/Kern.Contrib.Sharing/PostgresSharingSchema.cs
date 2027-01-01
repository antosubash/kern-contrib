using Npgsql;

namespace Kern.Contrib.Sharing;

internal static class PostgresSharingSchema
{
    private const long _schemaAdvisoryLockKey = 739182702;

    private const string _createSchemaSql = """
        CREATE TABLE IF NOT EXISTS kern_resource_shares (
            id uuid PRIMARY KEY,
            resource_type text NOT NULL,
            resource_id text NOT NULL,
            subject_type text NOT NULL,
            subject_id text NOT NULL,
            role text NOT NULL,
            granted_by_user_id text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            updated_at timestamptz NOT NULL DEFAULT now(),
            expires_at timestamptz NULL,
            CONSTRAINT ux_kern_resource_shares_target UNIQUE (resource_type, resource_id, subject_type, subject_id)
        );

        CREATE INDEX IF NOT EXISTS ix_kern_resource_shares_subject_lookup
            ON kern_resource_shares (resource_type, subject_type, subject_id);

        CREATE INDEX IF NOT EXISTS ix_kern_resource_shares_expires_at
            ON kern_resource_shares (expires_at)
            WHERE expires_at IS NOT NULL;
        """;

    public static async Task EnsureCreatedAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(cancellationToken);

        await using (NpgsqlCommand check = conn.CreateCommand())
        {
            check.CommandText = "SELECT to_regclass('kern_resource_shares') IS NOT NULL;";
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
