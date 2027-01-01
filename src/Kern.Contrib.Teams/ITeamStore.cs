namespace Kern.Contrib.Teams;

public interface ITeamStore
{
    string DriverName { get; }

    Task<TeamRecord> CreateTeamAsync(
        string name,
        string slug,
        string ownerUserId,
        string ownerRole,
        CancellationToken cancellationToken = default);

    Task<TeamRecord?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<TeamRecord?> GetTeamBySlugAsync(string slug, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamSummary>> ListTeamsAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<TeamRecord?> RenameTeamAsync(Guid teamId, string newName, CancellationToken cancellationToken = default);

    Task<bool> DeleteTeamAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamMembershipSummary>> ListUserMembershipsAsync(
        string userId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamMemberRecord>> ListMembersAsync(
        Guid teamId,
        CancellationToken cancellationToken = default);

    Task<TeamMemberRecord?> GetMembershipAsync(
        Guid teamId,
        string userId,
        CancellationToken cancellationToken = default);

    Task<TeamMemberRecord> UpsertMemberAsync(
        Guid teamId,
        string userId,
        string role,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveMemberAsync(
        Guid teamId,
        string userId,
        string ownerRole,
        CancellationToken cancellationToken = default);

    Task<TeamInvitationRecord> CreateInvitationAsync(
        Guid teamId,
        string emailHash,
        string redactedEmail,
        string tokenHash,
        string role,
        string invitedByUserId,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamInvitationRecord>> ListPendingInvitationsAsync(
        Guid teamId,
        CancellationToken cancellationToken = default);

    Task<bool> RevokeInvitationAsync(
        Guid teamId,
        Guid invitationId,
        CancellationToken cancellationToken = default);

    Task<AcceptInvitationResult> AcceptInvitationAsync(
        string tokenHash,
        string acceptingUserId,
        CancellationToken cancellationToken = default);
}
