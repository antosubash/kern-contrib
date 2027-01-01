namespace Kern.Contrib.Teams;

public interface IKernTeamEvaluator
{
    Task<string?> GetRoleAsync(string userId, Guid teamId, CancellationToken cancellationToken = default);

    Task<bool> HasPermissionAsync(
        string userId,
        Guid teamId,
        string permission,
        CancellationToken cancellationToken = default);
}

public sealed class KernTeamEvaluator : IKernTeamEvaluator
{
    private readonly ITeamStore _store;
    private readonly Dictionary<string, HashSet<string>> _rolePermissions;
    private readonly HashSet<string> _declaredPermissions;

    public KernTeamEvaluator(ITeamStore store, KernTeamsOptions options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _rolePermissions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        _declaredPermissions = new HashSet<string>(StringComparer.Ordinal);

        foreach (TeamRoleDefinition role in options.GetEffectiveRoles())
        {
            HashSet<string> perms = new(role.Permissions, StringComparer.Ordinal);
            _rolePermissions[role.Name] = perms;
            foreach (string perm in perms)
            {
                if (perm != "*")
                {
                    _declaredPermissions.Add(perm);
                }
            }
        }
    }

    public async Task<string?> GetRoleAsync(
        string userId,
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        TeamMemberRecord? member = await _store.GetMembershipAsync(teamId, userId, cancellationToken);
        return member?.Role;
    }

    public async Task<bool> HasPermissionAsync(
        string userId,
        Guid teamId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        if (string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        if (permission != "*" && !_declaredPermissions.Contains(permission))
        {
            throw new InvalidOperationException(
                $"Team permission '{permission}' is not declared by any configured team role. Register it on a role in KernTeamsOptions to prevent silent denials from typos.");
        }

        TeamMemberRecord? member = await _store.GetMembershipAsync(teamId, userId, cancellationToken);
        if (member is null || !_rolePermissions.TryGetValue(member.Role, out HashSet<string>? perms))
        {
            return false;
        }

        return perms.Contains("*") || perms.Contains(permission);
    }
}
