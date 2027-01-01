using Npgsql;

namespace Kern.Contrib.Teams;

public sealed class PostgresTeamStore : ITeamStore, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private volatile bool _schemaEnsured;

    public PostgresTeamStore(string connectionString)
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

        await PostgresTeamsSchema.EnsureCreatedAsync(_dataSource, cancellationToken);
        _schemaEnsured = true;
    }

    public async Task<TeamRecord> CreateTeamAsync(
        string name,
        string slug,
        string ownerUserId,
        string ownerRole,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        Guid teamId = Guid.CreateVersion7();

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        TeamRecord team;
        try
        {
            await using NpgsqlCommand insertTeam = conn.CreateCommand();
            insertTeam.Transaction = tx;
            insertTeam.CommandText = """
                INSERT INTO kern_teams (id, name, slug, owner_user_id, created_at, updated_at)
                VALUES (@id, @name, @slug, @owner, now(), now())
                RETURNING id, name, slug, owner_user_id, created_at, updated_at;
                """;
            insertTeam.Parameters.AddWithValue("id", teamId);
            insertTeam.Parameters.AddWithValue("name", name);
            insertTeam.Parameters.AddWithValue("slug", slug);
            insertTeam.Parameters.AddWithValue("owner", ownerUserId);

            await using NpgsqlDataReader reader = await insertTeam.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            team = ReadTeam(reader);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException($"A team with slug '{slug}' already exists.", ex);
        }

        await using (NpgsqlCommand insertMember = conn.CreateCommand())
        {
            insertMember.Transaction = tx;
            insertMember.CommandText = """
                INSERT INTO kern_team_members (team_id, user_id, role, joined_at)
                VALUES (@teamId, @userId, @role, now());
                """;
            insertMember.Parameters.AddWithValue("teamId", teamId);
            insertMember.Parameters.AddWithValue("userId", ownerUserId);
            insertMember.Parameters.AddWithValue("role", ownerRole);
            await insertMember.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return team;
    }

    public async Task<TeamRecord?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, slug, owner_user_id, created_at, updated_at FROM kern_teams WHERE id = @id;";
        cmd.Parameters.AddWithValue("id", teamId);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadTeam(reader) : null;
    }

    public async Task<TeamRecord?> GetTeamBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, slug, owner_user_id, created_at, updated_at FROM kern_teams WHERE slug = @slug;";
        cmd.Parameters.AddWithValue("slug", slug);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadTeam(reader) : null;
    }

    public async Task<IReadOnlyList<TeamSummary>> ListTeamsAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        int bounded = Math.Clamp(limit, 1, 500);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT t.id, t.name, t.slug, COUNT(m.user_id)::int, t.created_at
            FROM kern_teams t
            LEFT JOIN kern_team_members m ON m.team_id = t.id
            GROUP BY t.id
            ORDER BY t.created_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("limit", bounded);

        List<TeamSummary> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            DateTimeOffset createdAt = await reader.GetFieldValueAsync<DateTimeOffset>(4, cancellationToken);
            results.Add(new TeamSummary(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                createdAt));
        }

        return results;
    }

    public async Task<TeamRecord?> RenameTeamAsync(Guid teamId, string newName, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE kern_teams
            SET name = @name, updated_at = now()
            WHERE id = @id
            RETURNING id, name, slug, owner_user_id, created_at, updated_at;
            """;
        cmd.Parameters.AddWithValue("id", teamId);
        cmd.Parameters.AddWithValue("name", newName);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadTeam(reader) : null;
    }

    public async Task<bool> DeleteTeamAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_teams WHERE id = @id;";
        cmd.Parameters.AddWithValue("id", teamId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<TeamMembershipSummary>> ListUserMembershipsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT t.id, t.name, t.slug, m.role
            FROM kern_team_members m
            INNER JOIN kern_teams t ON t.id = m.team_id
            WHERE m.user_id = @userId
            ORDER BY lower(t.name) ASC;
            """;
        cmd.Parameters.AddWithValue("userId", userId);

        List<TeamMembershipSummary> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new TeamMembershipSummary(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3)));
        }

        return results;
    }

    public async Task<IReadOnlyList<TeamMemberRecord>> ListMembersAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT team_id, user_id, role, joined_at
            FROM kern_team_members
            WHERE team_id = @teamId
            ORDER BY joined_at ASC;
            """;
        cmd.Parameters.AddWithValue("teamId", teamId);

        List<TeamMemberRecord> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(ReadMember(reader));
        }

        return results;
    }

    public async Task<TeamMemberRecord?> GetMembershipAsync(
        Guid teamId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT team_id, user_id, role, joined_at
            FROM kern_team_members
            WHERE team_id = @teamId AND user_id = @userId;
            """;
        cmd.Parameters.AddWithValue("teamId", teamId);
        cmd.Parameters.AddWithValue("userId", userId);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadMember(reader) : null;
    }

    public async Task<TeamMemberRecord> UpsertMemberAsync(
        Guid teamId,
        string userId,
        string role,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO kern_team_members (team_id, user_id, role, joined_at)
            VALUES (@teamId, @userId, @role, now())
            ON CONFLICT (team_id, user_id) DO UPDATE SET role = EXCLUDED.role
            RETURNING team_id, user_id, role, joined_at;
            """;
        cmd.Parameters.AddWithValue("teamId", teamId);
        cmd.Parameters.AddWithValue("userId", userId);
        cmd.Parameters.AddWithValue("role", role);

        try
        {
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return ReadMember(reader);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            throw new InvalidOperationException($"Team '{teamId}' does not exist.", ex);
        }
    }

    public async Task<bool> RemoveMemberAsync(
        Guid teamId,
        string userId,
        string ownerRole,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        string? currentRole;
        await using (NpgsqlCommand lockCmd = conn.CreateCommand())
        {
            lockCmd.Transaction = tx;
            lockCmd.CommandText = """
                SELECT role FROM kern_team_members
                WHERE team_id = @teamId AND user_id = @userId
                FOR UPDATE;
                """;
            lockCmd.Parameters.AddWithValue("teamId", teamId);
            lockCmd.Parameters.AddWithValue("userId", userId);
            currentRole = await lockCmd.ExecuteScalarAsync(cancellationToken) as string;
        }

        if (currentRole is null)
        {
            await tx.CommitAsync(cancellationToken);
            return false;
        }

        if (string.Equals(currentRole, ownerRole, StringComparison.Ordinal))
        {
            await using NpgsqlCommand countCmd = conn.CreateCommand();
            countCmd.Transaction = tx;
            countCmd.CommandText = """
                SELECT COUNT(*)::int FROM kern_team_members
                WHERE team_id = @teamId AND role = @ownerRole;
                """;
            countCmd.Parameters.AddWithValue("teamId", teamId);
            countCmd.Parameters.AddWithValue("ownerRole", ownerRole);
            int owners = Convert.ToInt32(await countCmd.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
            if (owners <= 1)
            {
                throw new InvalidOperationException("Cannot remove the last owner from a team.");
            }
        }

        await using (NpgsqlCommand delCmd = conn.CreateCommand())
        {
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM kern_team_members WHERE team_id = @teamId AND user_id = @userId;";
            delCmd.Parameters.AddWithValue("teamId", teamId);
            delCmd.Parameters.AddWithValue("userId", userId);
            await delCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<TeamInvitationRecord> CreateInvitationAsync(
        Guid teamId,
        string emailHash,
        string redactedEmail,
        string tokenHash,
        string role,
        string invitedByUserId,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        Guid id = Guid.CreateVersion7();
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO kern_team_invitations
                (id, team_id, email_hash, redacted_email, token_hash, role, invited_by_user_id, expires_at, created_at)
            VALUES
                (@id, @teamId, @emailHash, @redactedEmail, @tokenHash, @role, @invitedBy, now() + @lifetime, now())
            RETURNING id, team_id, email_hash, redacted_email, role, invited_by_user_id, expires_at, created_at, accepted_at;
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("teamId", teamId);
        cmd.Parameters.AddWithValue("emailHash", emailHash);
        cmd.Parameters.AddWithValue("redactedEmail", redactedEmail);
        cmd.Parameters.AddWithValue("tokenHash", tokenHash);
        cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.AddWithValue("invitedBy", invitedByUserId);
        cmd.Parameters.AddWithValue("lifetime", lifetime);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return ReadInvitation(reader);
    }

    public async Task<IReadOnlyList<TeamInvitationRecord>> ListPendingInvitationsAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, team_id, email_hash, redacted_email, role, invited_by_user_id, expires_at, created_at, accepted_at
            FROM kern_team_invitations
            WHERE team_id = @teamId AND accepted_at IS NULL AND expires_at > now()
            ORDER BY created_at DESC;
            """;
        cmd.Parameters.AddWithValue("teamId", teamId);

        List<TeamInvitationRecord> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(ReadInvitation(reader));
        }

        return results;
    }

    public async Task<bool> RevokeInvitationAsync(
        Guid teamId,
        Guid invitationId,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_team_invitations WHERE team_id = @teamId AND id = @id;";
        cmd.Parameters.AddWithValue("teamId", teamId);
        cmd.Parameters.AddWithValue("id", invitationId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<AcceptInvitationResult> AcceptInvitationAsync(
        string tokenHash,
        string acceptingUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        Guid inviteId;
        Guid teamId;
        string role;
        DateTimeOffset? acceptedAt;
        bool isExpired;

        await using (NpgsqlCommand selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT id, team_id, role, accepted_at, (expires_at <= now()) AS is_expired
                FROM kern_team_invitations
                WHERE token_hash = @tokenHash
                FOR UPDATE;
                """;
            selectCmd.Parameters.AddWithValue("tokenHash", tokenHash);

            await using NpgsqlDataReader reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new AcceptInvitationResult(false, "Invitation not found.", null, null);
            }

            inviteId = reader.GetGuid(0);
            teamId = reader.GetGuid(1);
            role = reader.GetString(2);
            acceptedAt = await reader.IsDBNullAsync(3, cancellationToken)
                ? null
                : await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken);
            isExpired = reader.GetBoolean(4);
        }

        if (acceptedAt is not null)
        {
            return new AcceptInvitationResult(false, "Invitation has already been accepted.", null, null);
        }

        if (isExpired)
        {
            return new AcceptInvitationResult(false, "Invitation has expired.", null, null);
        }

        await using (NpgsqlCommand markCmd = conn.CreateCommand())
        {
            markCmd.Transaction = tx;
            markCmd.CommandText = "UPDATE kern_team_invitations SET accepted_at = now() WHERE id = @id;";
            markCmd.Parameters.AddWithValue("id", inviteId);
            await markCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        TeamMemberRecord member;
        await using (NpgsqlCommand upsertCmd = conn.CreateCommand())
        {
            upsertCmd.Transaction = tx;
            upsertCmd.CommandText = """
                INSERT INTO kern_team_members (team_id, user_id, role, joined_at)
                VALUES (@teamId, @userId, @role, now())
                ON CONFLICT (team_id, user_id) DO UPDATE SET role = EXCLUDED.role
                RETURNING team_id, user_id, role, joined_at;
                """;
            upsertCmd.Parameters.AddWithValue("teamId", teamId);
            upsertCmd.Parameters.AddWithValue("userId", acceptingUserId);
            upsertCmd.Parameters.AddWithValue("role", role);
            await using NpgsqlDataReader reader = await upsertCmd.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            member = ReadMember(reader);
        }

        TeamRecord? team;
        await using (NpgsqlCommand teamCmd = conn.CreateCommand())
        {
            teamCmd.Transaction = tx;
            teamCmd.CommandText = "SELECT id, name, slug, owner_user_id, created_at, updated_at FROM kern_teams WHERE id = @id;";
            teamCmd.Parameters.AddWithValue("id", teamId);
            await using NpgsqlDataReader reader = await teamCmd.ExecuteReaderAsync(cancellationToken);
            team = await reader.ReadAsync(cancellationToken) ? ReadTeam(reader) : null;
        }

        await tx.CommitAsync(cancellationToken);
        return new AcceptInvitationResult(true, null, team, member);
    }

    private static TeamRecord ReadTeam(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetFieldValue<DateTimeOffset>(4),
        reader.GetFieldValue<DateTimeOffset>(5));

    private static TeamMemberRecord ReadMember(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetFieldValue<DateTimeOffset>(3));

    private static TeamInvitationRecord ReadInvitation(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetFieldValue<DateTimeOffset>(6),
        reader.GetFieldValue<DateTimeOffset>(7),
        reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8));
}
