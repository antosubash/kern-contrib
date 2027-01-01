using System.Text.RegularExpressions;

namespace Kern.Contrib.Sharing;

public static partial class KernSharingValidator
{
    private static readonly Regex _tokenRegex = TokenPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9:._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    public static IReadOnlyList<string> Validate(KernSharingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];

        if (options.MaxSharesPerResource is < 1 or > 10_000)
        {
            problems.Add("KernSharingOptions.MaxSharesPerResource must be between 1 and 10000.");
        }

        if (options.DefaultExpiration is { } exp && (exp < TimeSpan.FromMinutes(1) || exp > TimeSpan.FromDays(3650)))
        {
            problems.Add("KernSharingOptions.DefaultExpiration must be between 1 minute and 3650 days when specified.");
        }

        if (options.PostgresConnectionString is not null && string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            problems.Add("KernSharingOptions.PostgresConnectionString must not be whitespace when specified.");
        }

        IReadOnlyList<string> roles = options.GetEffectiveRoleHierarchy();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string role in roles)
        {
            if (string.IsNullOrWhiteSpace(role) || !_tokenRegex.IsMatch(role))
            {
                problems.Add($"Sharing role '{role}' is invalid. Expected 1..64 lowercase letters, digits, ':', '.', '_', or '-'.");
            }
            else if (!seen.Add(role))
            {
                problems.Add($"Duplicate sharing role '{role}' in RoleHierarchy.");
            }
        }

        return problems;
    }

    public static bool IsValidToken(string? value) => !string.IsNullOrWhiteSpace(value) && _tokenRegex.IsMatch(value);
}
