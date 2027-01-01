namespace Kern.Contrib.Teams;

public sealed record TeamRoleDefinition(
    string Name,
    IReadOnlyList<string> Permissions,
    string? Label = null,
    string? Description = null);

public sealed record TeamRecord(
    Guid Id,
    string Name,
    string Slug,
    string OwnerUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record TeamMemberRecord(
    Guid TeamId,
    string UserId,
    string Role,
    DateTimeOffset JoinedAt);

public sealed record TeamMembershipSummary(
    Guid TeamId,
    string TeamName,
    string TeamSlug,
    string Role);

public sealed record TeamInvitationRecord(
    Guid Id,
    Guid TeamId,
    string EmailHash,
    string RedactedEmail,
    string Role,
    string InvitedByUserId,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AcceptedAt);

public sealed record IssuedTeamInvitation(
    TeamInvitationRecord Invitation,
    string PlaintextToken)
{
    public override string ToString()
    {
        return $"IssuedTeamInvitation {{ Id = {Invitation.Id}, TeamId = {Invitation.TeamId}, Role = {Invitation.Role}, PlaintextToken = [REDACTED] }}";
    }
}

public sealed record TeamContext(
    TeamRecord? CurrentTeam,
    string? CurrentRole,
    IReadOnlyList<TeamMembershipSummary> Memberships)
{
    public static readonly TeamContext Empty = new(null, null, []);
}

public sealed record TeamSummary(
    Guid Id,
    string Name,
    string Slug,
    int MemberCount,
    DateTimeOffset CreatedAt);

public sealed record AcceptInvitationResult(
    bool Succeeded,
    string? FailureReason,
    TeamRecord? Team,
    TeamMemberRecord? Member);
