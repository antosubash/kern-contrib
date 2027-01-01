using System.Collections.ObjectModel;

namespace Kern.Contrib.Pages;

public sealed class KernPagesOptions
{
    public const string DefaultRoutePrefix = "/pages";
    public const string DefaultStudioRoutePrefix = "/_kern/pages";
    public const string AssetNamespace = "kern-pages";
    public const string StylesheetPath = "/vendor/kern-pages/kern-pages.css";
    public const string ScriptPath = "/vendor/kern-pages/kern-pages.js";

    public string RoutePrefix { get; set; } = DefaultRoutePrefix;

    public string StudioRoutePrefix { get; set; } = DefaultStudioRoutePrefix;

    /// <summary>
    /// Required ASP.NET Core authorization policy guarding the studio UI, JSON API, and mutation actions.
    /// Startup fails closed if left null or whitespace.
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    public string Title { get; set; } = "Kern Pages";

    public string? PostgresConnectionString { get; set; }

    public int MaxBlocksPerPage { get; set; } = 100;

    public int MaxPropValueLength { get; set; } = 16_384;

    public int MaxRevisionsPerPage { get; set; } = 20;

    public Collection<IPageBlockRenderer> CustomBlocks { get; } = [];
}

public static class KernPagesValidator
{
    public static IReadOnlyList<string> Validate(KernPagesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(options.AuthorizationPolicy))
        {
            problems.Add("Kern.Contrib.Pages requires AuthorizationPolicy to be configured (fail closed).");
        }

        ValidatePrefix(options.RoutePrefix, nameof(options.RoutePrefix), problems);
        ValidatePrefix(options.StudioRoutePrefix, nameof(options.StudioRoutePrefix), problems);

        if (string.Equals(options.RoutePrefix, options.StudioRoutePrefix, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("Kern.Contrib.Pages RoutePrefix and StudioRoutePrefix must be distinct.");
        }

        if (options.MaxBlocksPerPage is < 1 or > 500)
        {
            problems.Add("Kern.Contrib.Pages MaxBlocksPerPage must be between 1 and 500.");
        }

        if (options.MaxPropValueLength is < 64 or > 262_144)
        {
            problems.Add("Kern.Contrib.Pages MaxPropValueLength must be between 64 and 262144.");
        }

        if (options.MaxRevisionsPerPage is < 1 or > 200)
        {
            problems.Add("Kern.Contrib.Pages MaxRevisionsPerPage must be between 1 and 200.");
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (IPageBlockRenderer custom in options.CustomBlocks)
        {
            if (custom is null || string.IsNullOrWhiteSpace(custom.BlockType))
            {
                problems.Add("Kern.Contrib.Pages CustomBlocks entries must have a non-empty BlockType.");
                continue;
            }

            if (!seen.Add(custom.BlockType))
            {
                problems.Add($"Duplicate custom block type '{custom.BlockType}' in Kern.Contrib.Pages.");
            }
        }

        return problems;
    }

    private static void ValidatePrefix(string? value, string name, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !value.StartsWith('/', StringComparison.Ordinal)
            || value.EndsWith('/', StringComparison.Ordinal))
        {
            problems.Add($"Kern.Contrib.Pages {name} must start with '/' and not end with '/'.");
        }
    }
}
