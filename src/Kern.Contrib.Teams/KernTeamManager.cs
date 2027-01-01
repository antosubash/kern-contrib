using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kern.Core.Audit;

namespace Kern.Contrib.Teams;

public interface IKernTeamManager
{
    Task<TeamRecord> CreateTeamAsync(
        string name,
        string ownerUserId,
        string? slug = null,
        CancellationToken cancellationToken = default);

    Task<TeamRecord?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<TeamRecord?> GetTeamBySlugAsync(string slug, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamSummary>> ListTeamsAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<TeamRecord?> RenameTeamAsync(Guid teamId, string newName, string actorUserId, CancellationToken cancellationToken = default);

    Task<bool> DeleteTeamAsync(Guid teamId, string actorUserId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamMembershipSummary>> ListUserMembershipsAsync(string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamMemberRecord>> ListMembersAsync(Guid teamId, CancellationToken cancellationToken = default);

    Task<TeamMemberRecord> SetMemberRoleAsync(
        Guid teamId,
        string targetUserId,
        string role,
        string actorUserId,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveMemberAsync(
        Guid teamId,
        string targetUserId,
        string actorUserId,
        CancellationToken cancellationToken = default);

    Task<IssuedTeamInvitation> CreateInvitationAsync(
        Guid teamId,
        string email,
        string role,
        string invitedByUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TeamInvitationRecord>> ListPendingInvitationsAsync(
        Guid teamId,
        CancellationToken cancellationToken = default);

    Task<bool> RevokeInvitationAsync(
        Guid teamId,
        Guid invitationId,
        string actorUserId,
        CancellationToken cancellationToken = default);

    Task<AcceptInvitationResult> AcceptInvitationAsync(
        string plaintextToken,
        string acceptingUserId,
        CancellationToken cancellationToken = default);
}

public sealed partial class KernTeamManager(
    ITeamStore store,
    KernTeamsOptions options,
    IKernAuditLog? auditLog = null) : IKernTeamManager
{
    private const string _tokenPrefix = "kern_tinv_";

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugCharsPattern();

    public async Task<TeamRecord> CreateTeamAsync(
        string name,
        string ownerUserId,
        string? slug = null,
        CancellationToken cancellationToken = default)
    {
        string normalizedName = ValidateTeamName(name);
        string normalizedOwner = ValidateUserId(ownerUserId, nameof(ownerUserId));

        IReadOnlyList<TeamMembershipSummary> memberships = await store.ListUserMembershipsAsync(normalizedOwner, cancellationToken);
        if (memberships.Count >= options.MaxTeamsPerUser)
        {
            throw new InvalidOperationException($"User has reached the maximum limit of {options.MaxTeamsPerUser} teams.");
        }

        string effectiveSlug = string.IsNullOrWhiteSpace(slug)
            ? GenerateSlug(normalizedName)
            : slug.Trim();
        if (!KernTeamsValidator.IsValidSlug(effectiveSlug))
        {
            throw new ArgumentException("Team slug must be 1..63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit.", nameof(slug));
        }

        TeamRecord team = await store.CreateTeamAsync(
            normalizedName,
            effectiveSlug,
            normalizedOwner,
            options.DefaultOwnerRole,
            cancellationToken);

        await RecordAuditAsync("teams.create", normalizedOwner, team.Id.ToString("N"), cancellationToken);
        return team;
    }

    public Task<TeamRecord?> GetTeamByIdAsync(Guid teamId, CancellationToken cancellationToken = default)
        => store.GetTeamByIdAsync(teamId, cancellationToken);

    public Task<TeamRecord?> GetTeamBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return store.GetTeamBySlugAsync(slug.Trim(), cancellationToken);
    }

    public Task<IReadOnlyList<TeamSummary>> ListTeamsAsync(int limit = 100, CancellationToken cancellationToken = default)
        => store.ListTeamsAsync(limit, cancellationToken);

    public async Task<TeamRecord?> RenameTeamAsync(
        Guid teamId,
        string newName,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        string normalizedName = ValidateTeamName(newName);
        string normalizedActor = ValidateUserId(actorUserId, nameof(actorUserId));
        TeamRecord? updated = await store.RenameTeamAsync(teamId, normalizedName, cancellationToken);
        if (updated is not null)
        {
            await RecordAuditAsync("teams.rename", normalizedActor, teamId.ToString("N"), cancellationToken);
        }

        return updated;
    }

    public async Task<bool> DeleteTeamAsync(Guid teamId, string actorUserId, CancellationToken cancellationToken = default)
    {
        string normalizedActor = ValidateUserId(actorUserId, nameof(actorUserId));
        bool deleted = await store.DeleteTeamAsync(teamId, cancellationToken);
        if (deleted)
        {
            await RecordAuditAsync("teams.delete", normalizedActor, teamId.ToString("N"), cancellationToken);
        }

        return deleted;
    }

    public Task<IReadOnlyList<TeamMembershipSummary>> ListUserMembershipsAsync(
        string userId,
        CancellationToken cancellationToken = default)
        => store.ListUserMembershipsAsync(ValidateUserId(userId, nameof(userId)), cancellationToken);

    public Task<IReadOnlyList<TeamMemberRecord>> ListMembersAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
        => store.ListMembersAsync(teamId, cancellationToken);

    public async Task<TeamMemberRecord> SetMemberRoleAsync(
        Guid teamId,
        string targetUserId,
        string role,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        string normalizedTarget = ValidateUserId(targetUserId, nameof(targetUserId));
        string normalizedActor = ValidateUserId(actorUserId, nameof(actorUserId));
        string normalizedRole = ValidateConfiguredRole(role);

        // Protect against demoting the last owner of a team.
        if (!string.Equals(normalizedRole, options.DefaultOwnerRole, StringComparison.Ordinal))
        {
            TeamMemberRecord? existing = await store.GetMembershipAsync(teamId, normalizedTarget, cancellationToken);
            if (existing is not null && string.Equals(existing.Role, options.DefaultOwnerRole, StringComparison.Ordinal))
            {
                IReadOnlyList<TeamMemberRecord> members = await store.ListMembersAsync(teamId, cancellationToken);
                int ownerCount = members.Count(m => string.Equals(m.Role, options.DefaultOwnerRole, StringComparison.Ordinal));
                if (ownerCount <= 1)
                {
                    throw new InvalidOperationException("Cannot demote the last owner of a team.");
                }
            }
        }

        TeamMemberRecord member = await store.UpsertMemberAsync(teamId, normalizedTarget, normalizedRole, cancellationToken);
        await RecordAuditAsync(
            "teams.member.role_set",
            normalizedActor,
            teamId.ToString("N"),
            cancellationToken,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["role"] = normalizedRole });
        return member;
    }

    public async Task<bool> RemoveMemberAsync(
        Guid teamId,
        string targetUserId,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        string normalizedTarget = ValidateUserId(targetUserId, nameof(targetUserId));
        string normalizedActor = ValidateUserId(actorUserId, nameof(actorUserId));
        bool removed = await store.RemoveMemberAsync(teamId, normalizedTarget, options.DefaultOwnerRole, cancellationToken);
        if (removed)
        {
            await RecordAuditAsync("teams.member.remove", normalizedActor, teamId.ToString("N"), cancellationToken);
        }

        return removed;
    }

    public async Task<IssuedTeamInvitation> CreateInvitationAsync(
        Guid teamId,
        string email,
        string role,
        string invitedByUserId,
        CancellationToken cancellationToken = default)
    {
        string normalizedEmail = ValidateAndNormalizeEmail(email);
        string normalizedRole = ValidateConfiguredRole(role);
        string normalizedActor = ValidateUserId(invitedByUserId, nameof(invitedByUserId));

        string plaintextToken = GenerateInvitationToken();
        string tokenHash = HashSha256Hex(plaintextToken);
        string emailHash = HashSha256Hex(normalizedEmail);
        string redactedEmail = RedactEmail(normalizedEmail);

        TeamInvitationRecord record = await store.CreateInvitationAsync(
            teamId,
            emailHash,
            redactedEmail,
            tokenHash,
            normalizedRole,
            normalizedActor,
            options.InvitationLifetime,
            cancellationToken);

        await RecordAuditAsync(
            "teams.invitation.create",
            normalizedActor,
            record.Id.ToString("N"),
            cancellationToken,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["role"] = normalizedRole });

        return new IssuedTeamInvitation(record, plaintextToken);
    }

    public Task<IReadOnlyList<TeamInvitationRecord>> ListPendingInvitationsAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
        => store.ListPendingInvitationsAsync(teamId, cancellationToken);

    public async Task<bool> RevokeInvitationAsync(
        Guid teamId,
        Guid invitationId,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        string normalizedActor = ValidateUserId(actorUserId, nameof(actorUserId));
        bool revoked = await store.RevokeInvitationAsync(teamId, invitationId, cancellationToken);
        if (revoked)
        {
            await RecordAuditAsync("teams.invitation.revoke", normalizedActor, invitationId.ToString("N"), cancellationToken);
        }

        return revoked;
    }

    public async Task<AcceptInvitationResult> AcceptInvitationAsync(
        string plaintextToken,
        string acceptingUserId,
        CancellationToken cancellationToken = default)
    {
        string normalizedActor = ValidateUserId(acceptingUserId, nameof(acceptingUserId));
        if (string.IsNullOrWhiteSpace(plaintextToken) || !plaintextToken.StartsWith(_tokenPrefix, StringComparison.Ordinal))
        {
            return new AcceptInvitationResult(false, "Invalid invitation token.", null, null);
        }

        string tokenHash = HashSha256Hex(plaintextToken.Trim());
        AcceptInvitationResult result = await store.AcceptInvitationAsync(tokenHash, normalizedActor, cancellationToken);
        if (result.Succeeded && result.Team is not null)
        {
            await RecordAuditAsync("teams.invitation.accept", normalizedActor, result.Team.Id.ToString("N"), cancellationToken);
        }

        return result;
    }

    public static string HashSha256Hex(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(hash);
    }

    public static string RedactEmail(string email)
    {
        int at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at >= email.Length - 1)
        {
            return "[redacted]";
        }

        string local = email[..at];
        string domain = email[(at + 1)..];
        return $"{local[0]}***@{domain}";
    }

    public static string RedactUserId(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return "unknown";
        }

        return $"usr_{HashSha256Hex(userId)[..12]}";
    }

    private string ValidateConfiguredRole(string role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            throw new ArgumentException("Role must not be blank.", nameof(role));
        }

        string trimmed = role.Trim();
        bool exists = options.GetEffectiveRoles().Any(r => string.Equals(r.Name, trimmed, StringComparison.Ordinal));
        if (!exists)
        {
            throw new ArgumentException($"Unknown team role '{trimmed}'.", nameof(role));
        }

        return trimmed;
    }

    private static string ValidateTeamName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Team name must not be blank.", nameof(name));
        }

        string trimmed = name.Trim();
        if (trimmed.Length > 100 || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("Team name must be at most 100 characters and contain no control characters.", nameof(name));
        }

        return trimmed;
    }

    private static string ValidateUserId(string userId, string paramName)
    {
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > 256 || userId.Any(char.IsControl))
        {
            throw new ArgumentException("User ID must be non-whitespace, at most 256 characters, and contain no control characters.", paramName);
        }

        return userId.Trim();
    }

    private static string ValidateAndNormalizeEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || email.Any(char.IsControl))
        {
            throw new ArgumentException("Email address is invalid.", nameof(email));
        }

        string trimmed = email.Trim();
        if (!MailAddress.TryCreate(trimmed, out MailAddress? parsed) ||
            !string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Email address is invalid.", nameof(email));
        }

        return ToLowerAscii(parsed.Address);
    }

    private static string GenerateSlug(string name)
    {
        string lowered = ToLowerAscii(name);
        string slug = NonSlugCharsPattern().Replace(lowered, "-").Trim('-');
        if (slug.Length > 54)
        {
            slug = slug[..54].TrimEnd('-');
        }

        return string.IsNullOrEmpty(slug)
            ? $"team-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}"
            : slug;
    }

    private static string ToLowerAscii(string value)
    {
        return string.Create(value.Length, value, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                span[i] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
            }
        });
    }

    private static string GenerateInvitationToken()
    {
        return _tokenPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    }

    private async Task RecordAuditAsync(
        string action,
        string actorUserId,
        string resourceId,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        if (auditLog is null)
        {
            return;
        }

        await auditLog.RecordAsync(
            new AuditEventInput
            {
                Action = action,
                ActorType = AuditActorType.User,
                ActorId = actorUserId,
                ResourceType = "team",
                ResourceId = resourceId,
                Outcome = AuditOutcome.Success,
                Metadata = metadata,
            },
            cancellationToken);
    }
}
