using System.Collections.ObjectModel;

namespace Kern.Contrib.Sharing;

public sealed class KernSharingOptions
{
    public string? PostgresConnectionString { get; set; }

    public int MaxSharesPerResource { get; set; } = 500;

    public TimeSpan? DefaultExpiration { get; set; }

    /// <summary>
    /// Ordered from lowest privilege to highest privilege (for example: ["viewer", "editor", "admin"]).
    /// </summary>
    public Collection<string> RoleHierarchy { get; } = [];

    public KernSharingOptions SetRoleHierarchy(params string[] rolesLowestToHighest)
    {
        ArgumentNullException.ThrowIfNull(rolesLowestToHighest);
        RoleHierarchy.Clear();
        foreach (string role in rolesLowestToHighest)
        {
            RoleHierarchy.Add(role);
        }

        return this;
    }

    internal IReadOnlyList<string> GetEffectiveRoleHierarchy()
    {
        return RoleHierarchy.Count > 0 ? RoleHierarchy : ["viewer", "editor", "admin"];
    }

    internal Dictionary<string, int> BuildRoleRanks()
    {
        IReadOnlyList<string> hierarchy = GetEffectiveRoleHierarchy();
        Dictionary<string, int> ranks = new(hierarchy.Count, StringComparer.Ordinal);
        for (int i = 0; i < hierarchy.Count; i++)
        {
            ranks[hierarchy[i]] = i;
        }

        return ranks;
    }
}
