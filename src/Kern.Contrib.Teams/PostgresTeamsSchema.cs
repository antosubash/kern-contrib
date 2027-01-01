using Npgsql;

namespace Kern.Contrib.Teams;

internal static class PostgresTeamsSchema
{
    private const long _schemaAdvisoryLockKey = 739182701;

    private const string _createSchemaSql = """
        CREATE TABLE IF NOT EXISTS kern_teams (
            id uuid PRIMARY KEY,
            name text NOT NULL,
            slug text NOT NULL UNIQUE,
            owner_user_id text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            updated_at timestamptz NOT NULL DEFAULT now()
        );

        CREATE TABLE IF NOT EXISTS kern_team_members (
            team_id uuid NOT NULL REFERENCES kern_teams(id) ON DELETE CASCADE,
            user_id text NOT NULL,
            role text NOT NULL,
            joined_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (team_id, user_id)
        );

        CREATE INDEX IF NOT EXISTS ix_kern_team_members_user_id
            ON kern_team_members (user_id);

        CREATE TABLE IF NOT EXISTS kern_team_invitations (
            id uuid PRIMARY KEY,
            team_id uuid NOT NULL REFERENCES kern_teams(id) ON DELETE CASCADE,
            email_hash text NOT NULL,
            redacted_email text NOT NULL,
            token_hash text NOT NULL UNIQUE,
            role text NOT NULL,
            invited_by_user_id text NOT NULL,
            expires_at timestamptz NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now(),
            accepted_at timestamptz NULL
        );

        CREATE INDEX IF NOT EXISTS ix_kern_team_invitations_team_pending
            ON kern_team_invitations (team_id, expires_at)
            WHERE accepted_at IS NULL;
        """;

    public static async Task EnsureCreatedAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(cancellationToken);

        await using (NpgsqlCommand check = conn.CreateCommand())
        {
            check.CommandText = "SELECT to_regclass('kern_team_invitations') IS NOT NULL;";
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
