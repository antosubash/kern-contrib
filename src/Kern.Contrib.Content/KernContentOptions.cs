using System.Collections.ObjectModel;
using Kern.Contrib.Pages;

namespace Kern.Contrib.Content;

public sealed class KernContentOptions
{
    public const string DefaultRoutePrefix = "/content";
    public const string DefaultStudioRoutePrefix = "/_kern/content";

    public string RoutePrefix { get; set; } = DefaultRoutePrefix;

    public string StudioRoutePrefix { get; set; } = DefaultStudioRoutePrefix;

    /// <summary>
    /// Required ASP.NET Core authorization policy guarding the content studio and newsletter campaign dispatch.
    /// Startup fails closed if left null or whitespace.
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    public string SiteTitle { get; set; } = "Kern Content";

    public Uri SiteBaseUri { get; set; } = new("https://example.com");

    public string? PostgresConnectionString { get; set; }

    public int MaxBodyLength { get; set; } = 262_144;

    public Collection<ContentCollectionConfig> Collections { get; } = [];
}

public static class KernContentValidator
{
    public static IReadOnlyList<string> Validate(KernContentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(options.AuthorizationPolicy))
        {
            problems.Add("Kern.Contrib.Content requires AuthorizationPolicy to be configured (fail closed).");
        }

        ValidatePrefix(options.RoutePrefix, nameof(options.RoutePrefix), problems);
        ValidatePrefix(options.StudioRoutePrefix, nameof(options.StudioRoutePrefix), problems);

        if (string.Equals(options.RoutePrefix, options.StudioRoutePrefix, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("Kern.Contrib.Content RoutePrefix and StudioRoutePrefix must be distinct.");
        }

        if (options.SiteBaseUri is null
            || !options.SiteBaseUri.IsAbsoluteUri
            || (!string.Equals(options.SiteBaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(options.SiteBaseUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add("Kern.Contrib.Content SiteBaseUri must be an absolute http or https URI.");
        }

        if (options.MaxBodyLength is < 256 or > 2_097_152)
        {
            problems.Add("Kern.Contrib.Content MaxBodyLength must be between 256 and 2097152.");
        }

        HashSet<string> slugs = new(StringComparer.Ordinal);
        foreach (ContentCollectionConfig col in options.Collections)
        {
            if (col is null || !PageSlugValidator.IsValidSlug(col.Slug))
            {
                problems.Add("Kern.Contrib.Content collection slugs must be lowercase ASCII [a-z0-9-].");
                continue;
            }

            if (string.IsNullOrWhiteSpace(col.Name))
            {
                problems.Add($"Kern.Contrib.Content collection '{col.Slug}' must have a non-empty Name.");
            }

            if (!slugs.Add(col.Slug))
            {
                problems.Add($"Duplicate collection slug '{col.Slug}' in Kern.Contrib.Content.");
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
            problems.Add($"Kern.Contrib.Content {name} must start with '/' and not end with '/'.");
        }
    }
}
