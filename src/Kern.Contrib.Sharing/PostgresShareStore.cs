using Npgsql;

namespace Kern.Contrib.Sharing;

public sealed class PostgresShareStore : IShareStore, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private volatile bool _schemaEnsured;

    public PostgresShareStore(string connectionString)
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

        await PostgresSharingSchema.EnsureCreatedAsync(_dataSource, cancellationToken);
        _schemaEnsured = true;
    }

    public async Task<ResourceShareRecord> UpsertShareAsync(
        ShareResource resource,
        ShareSubject subject,
        string role,
        string grantedByUserId,
        DateTimeOffset? expiresAt,
        int maxSharesPerResource,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        Guid id = Guid.CreateVersion7();

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        await using (NpgsqlCommand countCmd = conn.CreateCommand())
        {
            countCmd.Transaction = tx;
            countCmd.CommandText = """
                SELECT COUNT(*)::int FROM kern_resource_shares
                WHERE resource_type = @rt AND resource_id = @ri
                  AND NOT (subject_type = @st AND subject_id = @si)
                  AND (expires_at IS NULL OR expires_at > now());
                """;
            countCmd.Parameters.AddWithValue("rt", resource.Type);
            countCmd.Parameters.AddWithValue("ri", resource.Id);
            countCmd.Parameters.AddWithValue("st", subject.Type);
            countCmd.Parameters.AddWithValue("si", subject.Id);
            int others = Convert.ToInt32(await countCmd.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
            if (others >= maxSharesPerResource)
            {
                throw new InvalidOperationException($"Resource '{resource.Type}:{resource.Id}' has reached the maximum of {maxSharesPerResource} shares.");
            }
        }

        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO kern_resource_shares
                (id, resource_type, resource_id, subject_type, subject_id, role, granted_by_user_id, created_at, updated_at, expires_at)
            VALUES
                (@id, @rt, @ri, @st, @si, @role, @grantedBy, now(), now(), @expiresAt)
            ON CONFLICT (resource_type, resource_id, subject_type, subject_id)
            DO UPDATE SET role = EXCLUDED.role, granted_by_user_id = EXCLUDED.granted_by_user_id, updated_at = now(), expires_at = EXCLUDED.expires_at
            RETURNING id, resource_type, resource_id, subject_type, subject_id, role, granted_by_user_id, created_at, updated_at, expires_at;
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("rt", resource.Type);
        cmd.Parameters.AddWithValue("ri", resource.Id);
        cmd.Parameters.AddWithValue("st", subject.Type);
        cmd.Parameters.AddWithValue("si", subject.Id);
        cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.AddWithValue("grantedBy", grantedByUserId);
        cmd.Parameters.AddWithValue("expiresAt", expiresAt.HasValue ? (object)expiresAt.Value : DBNull.Value);

        ResourceShareRecord record;
        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            record = await ReadShareAsync(reader, cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return record;
    }

    public async Task<bool> RevokeShareAsync(
        ShareResource resource,
        ShareSubject subject,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM kern_resource_shares
            WHERE resource_type = @rt AND resource_id = @ri AND subject_type = @st AND subject_id = @si;
            """;
        cmd.Parameters.AddWithValue("rt", resource.Type);
        cmd.Parameters.AddWithValue("ri", resource.Id);
        cmd.Parameters.AddWithValue("st", subject.Type);
        cmd.Parameters.AddWithValue("si", subject.Id);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<int> RevokeAllForResourceAsync(
        ShareResource resource,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_resource_shares WHERE resource_type = @rt AND resource_id = @ri;";
        cmd.Parameters.AddWithValue("rt", resource.Type);
        cmd.Parameters.AddWithValue("ri", resource.Id);
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<ResourceShareRecord?> GetShareAsync(
        ShareResource resource,
        ShareSubject subject,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, resource_type, resource_id, subject_type, subject_id, role, granted_by_user_id, created_at, updated_at, expires_at
            FROM kern_resource_shares
            WHERE resource_type = @rt AND resource_id = @ri AND subject_type = @st AND subject_id = @si
              AND (expires_at IS NULL OR expires_at > now());
            """;
        cmd.Parameters.AddWithValue("rt", resource.Type);
        cmd.Parameters.AddWithValue("ri", resource.Id);
        cmd.Parameters.AddWithValue("st", subject.Type);
        cmd.Parameters.AddWithValue("si", subject.Id);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadShareAsync(reader, cancellationToken) : null;
    }

    public async Task<IReadOnlyList<ResourceShareRecord>> ListSharesForResourceAsync(
        ShareResource resource,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        int bounded = Math.Clamp(limit, 1, 1000);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, resource_type, resource_id, subject_type, subject_id, role, granted_by_user_id, created_at, updated_at, expires_at
            FROM kern_resource_shares
            WHERE resource_type = @rt AND resource_id = @ri
              AND (expires_at IS NULL OR expires_at > now())
            ORDER BY updated_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("rt", resource.Type);
        cmd.Parameters.AddWithValue("ri", resource.Id);
        cmd.Parameters.AddWithValue("limit", bounded);

        List<ResourceShareRecord> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(await ReadShareAsync(reader, cancellationToken));
        }

        return results;
    }

    public async Task<IReadOnlyList<ResourceShareRecord>> ListSharesForSubjectsAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        CancellationToken cancellationToken = default)
    {
        if (subjects.Count == 0)
        {
            return [];
        }

        await EnsureSchemaAsync(cancellationToken);
        string[] subjectTypes = subjects.Select(static s => s.Type).ToArray();
        string[] subjectIds = subjects.Select(static s => s.Id).ToArray();

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.id, s.resource_type, s.resource_id, s.subject_type, s.subject_id, s.role, s.granted_by_user_id, s.created_at, s.updated_at, s.expires_at
            FROM kern_resource_shares s
            INNER JOIN unnest(@subjectTypes, @subjectIds) AS sub(st, si)
                ON s.subject_type = sub.st AND s.subject_id = sub.si
            WHERE s.resource_type = @rt AND s.resource_id = @ri
              AND (s.expires_at IS NULL OR s.expires_at > now());
            """;
        cmd.Parameters.AddWithValue("rt", resource.Type);
        cmd.Parameters.AddWithValue("ri", resource.Id);
        cmd.Parameters.AddWithValue("subjectTypes", subjectTypes);
        cmd.Parameters.AddWithValue("subjectIds", subjectIds);

        List<ResourceShareRecord> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(await ReadShareAsync(reader, cancellationToken));
        }

        return results;
    }

    public async Task<IReadOnlyList<string>> ListAccessibleResourceIdsAsync(
        string resourceType,
        IReadOnlyList<ShareSubject> subjects,
        IReadOnlyCollection<string>? allowedRoles,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        if (subjects.Count == 0)
        {
            return [];
        }

        await EnsureSchemaAsync(cancellationToken);
        int bounded = Math.Clamp(limit, 1, 5000);
        string[] subjectTypes = subjects.Select(static s => s.Type).ToArray();
        string[] subjectIds = subjects.Select(static s => s.Id).ToArray();
        string[]? rolesArray = allowedRoles?.ToArray();

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        if (rolesArray is null)
        {
            cmd.CommandText = """
                SELECT DISTINCT s.resource_id
                FROM kern_resource_shares s
                INNER JOIN unnest(@subjectTypes, @subjectIds) AS sub(st, si)
                    ON s.subject_type = sub.st AND s.subject_id = sub.si
                WHERE s.resource_type = @rt
                  AND (s.expires_at IS NULL OR s.expires_at > now())
                LIMIT @limit;
                """;
        }
        else
        {
            cmd.CommandText = """
                SELECT DISTINCT s.resource_id
                FROM kern_resource_shares s
                INNER JOIN unnest(@subjectTypes, @subjectIds) AS sub(st, si)
                    ON s.subject_type = sub.st AND s.subject_id = sub.si
                WHERE s.resource_type = @rt
                  AND s.role = ANY(@roles)
                  AND (s.expires_at IS NULL OR s.expires_at > now())
                LIMIT @limit;
                """;
        }
        cmd.Parameters.AddWithValue("rt", resourceType);
        cmd.Parameters.AddWithValue("subjectTypes", subjectTypes);
        cmd.Parameters.AddWithValue("subjectIds", subjectIds);
        cmd.Parameters.AddWithValue("limit", bounded);
        if (rolesArray is not null)
        {
            cmd.Parameters.AddWithValue("roles", rolesArray);
        }

        List<string> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(reader.GetString(0));
        }

        return results;
    }

    public async Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_resource_shares WHERE expires_at IS NOT NULL AND expires_at <= now();";
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<ResourceShareRecord> ReadShareAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        DateTimeOffset createdAt = await reader.GetFieldValueAsync<DateTimeOffset>(7, ct);
        DateTimeOffset updatedAt = await reader.GetFieldValueAsync<DateTimeOffset>(8, ct);
        DateTimeOffset? expiresAt = await reader.IsDBNullAsync(9, ct)
            ? null
            : await reader.GetFieldValueAsync<DateTimeOffset>(9, ct);
        return new ResourceShareRecord(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            createdAt,
            updatedAt,
            expiresAt);
    }
}
