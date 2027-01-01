namespace Kern.Contrib.Teams;

public sealed class InMemoryTeamStore(TimeProvider timeProvider) : ITeamStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, TeamRecord> _teams = [];
    private readonly Dictionary<string, Guid> _slugIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid TeamId, string UserId), TeamMemberRecord> _members = [];
    private readonly Dictionary<Guid, StoredInvitation> _invitations = [];
    private readonly Dictionary<string, Guid> _tokenHashIndex = new(StringComparer.Ordinal);

    public string DriverName => "in-memory";

    public Task<TeamRecord> CreateTeamAsync(
        string name,
        string slug,
        string ownerUserId,
        string ownerRole,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (_slugIndex.ContainsKey(slug))
            {
                throw new InvalidOperationException($"A team with slug '{slug}' already exists.");
            }

            Guid id = Guid.CreateVersion7();
            TeamRecord team = new(id, name, slug, ownerUserId, now, now);
            _teams[id] = team;
            _slugIndex[slug] = id;
            _members[(id, ownerUserId)] = new TeamMemberRecord(id, ownerUserId, ownerRole, now);
            return Task.FromResult(team);
        }
    }

    public Task<TeamRecord?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_teams.TryGetValue(teamId, out TeamRecord? team) ? team : null);
        }
    }

    public Task<TeamRecord?> GetTeamBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(
                _slugIndex.TryGetValue(slug, out Guid id) && _teams.TryGetValue(id, out TeamRecord? team)
                    ? team
                    : null);
        }
    }

    public Task<IReadOnlyList<TeamSummary>> ListTeamsAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            List<TeamSummary> results = _teams.Values
                .OrderByDescending(static t => t.CreatedAt)
                .Take(bounded)
                .Select(t => new TeamSummary(
                    t.Id,
                    t.Name,
                    t.Slug,
                    _members.Keys.Count(k => k.TeamId == t.Id),
                    t.CreatedAt))
                .ToList();
            return Task.FromResult<IReadOnlyList<TeamSummary>>(results);
        }
    }

    public Task<TeamRecord?> RenameTeamAsync(Guid teamId, string newName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_teams.TryGetValue(teamId, out TeamRecord? existing))
            {
                return Task.FromResult<TeamRecord?>(null);
            }

            TeamRecord updated = existing with { Name = newName, UpdatedAt = now };
            _teams[teamId] = updated;
            return Task.FromResult<TeamRecord?>(updated);
        }
    }

    public Task<bool> DeleteTeamAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_teams.Remove(teamId, out TeamRecord? existing))
            {
                return Task.FromResult(false);
            }

            _slugIndex.Remove(existing.Slug);
            List<(Guid TeamId, string UserId)> memberKeys = _members.Keys.Where(k => k.TeamId == teamId).ToList();
            foreach ((Guid TeamId, string UserId) key in memberKeys)
            {
                _members.Remove(key);
            }

            List<StoredInvitation> teamInvites = _invitations.Values.Where(i => i.Record.TeamId == teamId).ToList();
            foreach (StoredInvitation invite in teamInvites)
            {
                _invitations.Remove(invite.Record.Id);
                _tokenHashIndex.Remove(invite.TokenHash);
            }

            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<TeamMembershipSummary>> ListUserMembershipsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            List<TeamMembershipSummary> results = [];
            foreach (TeamMemberRecord member in _members.Values.Where(m => string.Equals(m.UserId, userId, StringComparison.Ordinal)))
            {
                if (_teams.TryGetValue(member.TeamId, out TeamRecord? team))
                {
                    results.Add(new TeamMembershipSummary(team.Id, team.Name, team.Slug, member.Role));
                }
            }

            results.Sort(static (a, b) => string.Compare(a.TeamName, b.TeamName, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult<IReadOnlyList<TeamMembershipSummary>>(results);
        }
    }

    public Task<IReadOnlyList<TeamMemberRecord>> ListMembersAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            List<TeamMemberRecord> results = _members.Values
                .Where(m => m.TeamId == teamId)
                .OrderBy(static m => m.JoinedAt)
                .ToList();
            return Task.FromResult<IReadOnlyList<TeamMemberRecord>>(results);
        }
    }

    public Task<TeamMemberRecord?> GetMembershipAsync(
        Guid teamId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_members.TryGetValue((teamId, userId), out TeamMemberRecord? member) ? member : null);
        }
    }

    public Task<TeamMemberRecord> UpsertMemberAsync(
        Guid teamId,
        string userId,
        string role,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_teams.ContainsKey(teamId))
            {
                throw new InvalidOperationException($"Team '{teamId}' does not exist.");
            }

            if (_members.TryGetValue((teamId, userId), out TeamMemberRecord? existing))
            {
                TeamMemberRecord updated = existing with { Role = role };
                _members[(teamId, userId)] = updated;
                return Task.FromResult(updated);
            }

            TeamMemberRecord created = new(teamId, userId, role, now);
            _members[(teamId, userId)] = created;
            return Task.FromResult(created);
        }
    }

    public Task<bool> RemoveMemberAsync(
        Guid teamId,
        string userId,
        string ownerRole,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_members.TryGetValue((teamId, userId), out TeamMemberRecord? existing))
            {
                return Task.FromResult(false);
            }

            if (string.Equals(existing.Role, ownerRole, StringComparison.Ordinal))
            {
                int ownerCount = _members.Values.Count(
                    m => m.TeamId == teamId && string.Equals(m.Role, ownerRole, StringComparison.Ordinal));
                if (ownerCount <= 1)
                {
                    throw new InvalidOperationException("Cannot remove the last owner from a team.");
                }
            }

            return Task.FromResult(_members.Remove((teamId, userId)));
        }
    }

    public Task<TeamInvitationRecord> CreateInvitationAsync(
        Guid teamId,
        string emailHash,
        string redactedEmail,
        string tokenHash,
        string role,
        string invitedByUserId,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_teams.ContainsKey(teamId))
            {
                throw new InvalidOperationException($"Team '{teamId}' does not exist.");
            }

            Guid id = Guid.CreateVersion7();
            TeamInvitationRecord record = new(
                id,
                teamId,
                emailHash,
                redactedEmail,
                role,
                invitedByUserId,
                now.Add(lifetime),
                now,
                null);
            _invitations[id] = new StoredInvitation(record, tokenHash);
            _tokenHashIndex[tokenHash] = id;
            return Task.FromResult(record);
        }
    }

    public Task<IReadOnlyList<TeamInvitationRecord>> ListPendingInvitationsAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            List<TeamInvitationRecord> results = _invitations.Values
                .Select(static i => i.Record)
                .Where(r => r.TeamId == teamId && r.AcceptedAt is null && r.ExpiresAt > now)
                .OrderByDescending(static r => r.CreatedAt)
                .ToList();
            return Task.FromResult<IReadOnlyList<TeamInvitationRecord>>(results);
        }
    }

    public Task<bool> RevokeInvitationAsync(
        Guid teamId,
        Guid invitationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_invitations.TryGetValue(invitationId, out StoredInvitation? stored) ||
                stored.Record.TeamId != teamId)
            {
                return Task.FromResult(false);
            }

            _invitations.Remove(invitationId);
            _tokenHashIndex.Remove(stored.TokenHash);
            return Task.FromResult(true);
        }
    }

    public Task<AcceptInvitationResult> AcceptInvitationAsync(
        string tokenHash,
        string acceptingUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_tokenHashIndex.TryGetValue(tokenHash, out Guid inviteId) ||
                !_invitations.TryGetValue(inviteId, out StoredInvitation? stored))
            {
                return Task.FromResult(new AcceptInvitationResult(false, "Invitation not found.", null, null));
            }

            if (stored.Record.AcceptedAt is not null)
            {
                return Task.FromResult(new AcceptInvitationResult(false, "Invitation has already been accepted.", null, null));
            }

            if (stored.Record.ExpiresAt <= now)
            {
                return Task.FromResult(new AcceptInvitationResult(false, "Invitation has expired.", null, null));
            }

            if (!_teams.TryGetValue(stored.Record.TeamId, out TeamRecord? team))
            {
                return Task.FromResult(new AcceptInvitationResult(false, "Team no longer exists.", null, null));
            }

            TeamInvitationRecord accepted = stored.Record with { AcceptedAt = now };
            _invitations[inviteId] = stored with { Record = accepted };

            TeamMemberRecord member = _members.TryGetValue((team.Id, acceptingUserId), out TeamMemberRecord? existing)
                ? existing with { Role = stored.Record.Role }
                : new TeamMemberRecord(team.Id, acceptingUserId, stored.Record.Role, now);
            _members[(team.Id, acceptingUserId)] = member;

            return Task.FromResult(new AcceptInvitationResult(true, null, team, member));
        }
    }

    private sealed record StoredInvitation(TeamInvitationRecord Record, string TokenHash);
}
