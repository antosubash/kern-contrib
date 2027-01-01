using System.Collections.ObjectModel;

namespace Kern.Contrib.Teams;

public sealed class KernTeamsOptions
{
    public const string DefaultRoutePrefix = "/teams";
    public const string AssetNamespace = "kern-teams";
    public const string StylesheetPath = "/vendor/kern-teams/kern-teams.css";
    public const string DefaultOwnerRoleName = "owner";
    public const string DefaultMemberRoleName = "member";
    public const string DefaultManageMembersPermission = "members:manage";

    public string RoutePrefix { get; set; } = DefaultRoutePrefix;

    public bool EnableUi { get; set; } = true;

    /// <summary>
    /// Required when <see cref="EnableUi"/> is true. Fails closed at startup if omitted.
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    public string Title { get; set; } = "Teams";

    public string? PostgresConnectionString { get; set; }

    public TimeSpan InvitationLifetime { get; set; } = TimeSpan.FromDays(7);

    public int MaxTeamsPerUser { get; set; } = 50;

    public string DefaultOwnerRole { get; set; } = DefaultOwnerRoleName;

    public string DefaultMemberRole { get; set; } = DefaultMemberRoleName;

    public string ManageMembersPermission { get; set; } = DefaultManageMembersPermission;

    public string ActiveTeamCookieName { get; set; } = "kern_team";

    public Collection<TeamRoleDefinition> Roles { get; } = [];

    public KernTeamsOptions AddRole(
        string name,
        params string[] permissions)
    {
        return AddRole(new TeamRoleDefinition(name, permissions));
    }

    public KernTeamsOptions AddRole(TeamRoleDefinition role)
    {
        ArgumentNullException.ThrowIfNull(role);
        Roles.Add(role);
        return this;
    }

    internal IReadOnlyList<TeamRoleDefinition> GetEffectiveRoles()
    {
        if (Roles.Count > 0)
        {
            return Roles;
        }

        return
        [
            new TeamRoleDefinition(DefaultOwnerRoleName, ["*", DefaultManageMembersPermission], "Owner", "Full control over the team and its members."),
            new TeamRoleDefinition(DefaultMemberRoleName, [], "Member", "Standard team member."),
        ];
    }
}
