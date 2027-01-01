using System.Text.RegularExpressions;

namespace Kern.Contrib.Teams;

public static partial class KernTeamsValidator
{
    private static readonly Regex _nameRegex = NamePattern();
    private static readonly Regex _slugRegex = SlugPattern();
    private static readonly Regex _cookieNameRegex = CookieNamePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9:._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex CookieNamePattern();

    public static IReadOnlyList<string> Validate(KernTeamsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(options.RoutePrefix))
        {
            problems.Add("KernTeamsOptions.RoutePrefix must not be blank.");
        }
        else if (!options.RoutePrefix.StartsWith('/', StringComparison.Ordinal) ||
                 options.RoutePrefix == "/" ||
                 options.RoutePrefix.EndsWith('/', StringComparison.Ordinal) ||
                 options.RoutePrefix.Contains("..", StringComparison.Ordinal) ||
                 options.RoutePrefix.Any(static c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '?' or '#'))
        {
            problems.Add("KernTeamsOptions.RoutePrefix must start with '/', not be '/', not end with '/', and contain no whitespace, control characters, '..', '?', or '#'.");
        }

        if (options.EnableUi)
        {
            if (string.IsNullOrWhiteSpace(options.AuthorizationPolicy) ||
                options.AuthorizationPolicy.Any(char.IsControl))
            {
                problems.Add("KernTeamsOptions.AuthorizationPolicy must be explicitly configured when EnableUi is true. Kern.Contrib.Teams fails closed and refuses to mount UI routes without an authorization policy.");
            }
        }

        if (string.IsNullOrWhiteSpace(options.Title) || options.Title.Length > 120 || options.Title.Any(char.IsControl))
        {
            problems.Add("KernTeamsOptions.Title must be non-whitespace, at most 120 characters, and contain no control characters.");
        }

        if (options.InvitationLifetime < TimeSpan.FromMinutes(5) || options.InvitationLifetime > TimeSpan.FromDays(90))
        {
            problems.Add("KernTeamsOptions.InvitationLifetime must be between 5 minutes and 90 days.");
        }

        if (options.MaxTeamsPerUser is < 1 or > 1000)
        {
            problems.Add("KernTeamsOptions.MaxTeamsPerUser must be between 1 and 1000.");
        }

        if (string.IsNullOrWhiteSpace(options.ActiveTeamCookieName) || !_cookieNameRegex.IsMatch(options.ActiveTeamCookieName))
        {
            problems.Add("KernTeamsOptions.ActiveTeamCookieName must be 1..64 ASCII letters, digits, '.', '_', or '-'.");
        }

        if (options.PostgresConnectionString is not null && string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            problems.Add("KernTeamsOptions.PostgresConnectionString must not be whitespace when specified.");
        }

        IReadOnlyList<TeamRoleDefinition> roles = options.GetEffectiveRoles();
        HashSet<string> seenRoles = new(StringComparer.Ordinal);
        foreach (TeamRoleDefinition role in roles)
        {
            if (string.IsNullOrWhiteSpace(role.Name) || !_nameRegex.IsMatch(role.Name))
            {
                problems.Add($"Team role name '{role.Name}' is invalid. Expected 1..64 lowercase letters, digits, ':', '.', '_', or '-'.");
            }
            else if (!seenRoles.Add(role.Name))
            {
                problems.Add($"Duplicate team role name '{role.Name}'.");
            }

            foreach (string perm in role.Permissions)
            {
                if (perm == "*")
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(perm) || !_nameRegex.IsMatch(perm))
                {
                    problems.Add($"Team permission '{perm}' on role '{role.Name}' is invalid. Expected '*' or 1..64 lowercase letters, digits, ':', '.', '_', or '-'.");
                }
            }
        }

        if (!seenRoles.Contains(options.DefaultOwnerRole))
        {
            problems.Add($"KernTeamsOptions.DefaultOwnerRole '{options.DefaultOwnerRole}' must match a configured role.");
        }

        if (!seenRoles.Contains(options.DefaultMemberRole))
        {
            problems.Add($"KernTeamsOptions.DefaultMemberRole '{options.DefaultMemberRole}' must match a configured role.");
        }

        if (string.IsNullOrWhiteSpace(options.ManageMembersPermission) ||
            (options.ManageMembersPermission != "*" && !_nameRegex.IsMatch(options.ManageMembersPermission)))
        {
            problems.Add("KernTeamsOptions.ManageMembersPermission must be '*' or a valid permission name.");
        }

        return problems;
    }

    public static bool IsValidSlug(string? slug)
    {
        return !string.IsNullOrWhiteSpace(slug) && _slugRegex.IsMatch(slug);
    }

    public static bool IsValidNameOrPermission(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && _nameRegex.IsMatch(value);
    }
}
