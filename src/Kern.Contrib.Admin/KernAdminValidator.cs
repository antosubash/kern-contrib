using System.Text.RegularExpressions;
using Kern.Core;

namespace Kern.Contrib.Admin;

/// <summary>
/// Validates <see cref="KernAdminOptions"/> and reports all configuration errors at once (Rules 10, 11 &amp; 14).
/// </summary>
public static partial class KernAdminValidator
{
    public static void Validate(KernAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        IReadOnlyList<string> errors = CollectErrors(options);
        if (errors.Count > 0)
        {
            throw new KernStartupException(errors);
        }
    }

    public static IReadOnlyList<string> CollectErrors(KernAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(options.AuthorizationPolicy))
        {
            errors.Add(
                "KernAdminOptions.AuthorizationPolicy must be explicitly configured. Kern.Contrib.Admin fails closed and refuses to mount without an authorization policy.");
        }
        else if (options.AuthorizationPolicy.Any(char.IsControl))
        {
            errors.Add("KernAdminOptions.AuthorizationPolicy must not contain control characters.");
        }

        ValidateRoutePrefix(options.RoutePrefix, errors);

        if (string.IsNullOrWhiteSpace(options.Title))
        {
            errors.Add("KernAdminOptions.Title must not be null, empty, or whitespace.");
        }
        else if (options.Title.Length > KernAdminOptions.MaxTitleLength)
        {
            errors.Add(
                $"KernAdminOptions.Title must be at most {KernAdminOptions.MaxTitleLength} characters.");
        }

        ValidateLimit(options.MaxFailedJobs, nameof(KernAdminOptions.MaxFailedJobs), errors);
        ValidateLimit(options.MaxWorkflowRuns, nameof(KernAdminOptions.MaxWorkflowRuns), errors);
        ValidateLimit(options.MaxSessions, nameof(KernAdminOptions.MaxSessions), errors);
        ValidateLimit(options.MaxRateLimitWindows, nameof(KernAdminOptions.MaxRateLimitWindows), errors);
        ValidateLimit(options.MaxAuditEvents, nameof(KernAdminOptions.MaxAuditEvents), errors);

        for (int index = 0; index < options.QueueNames.Count; index++)
        {
            string? queueName = options.QueueNames[index];
            if (string.IsNullOrWhiteSpace(queueName) || !QueueNameRegex().IsMatch(queueName))
            {
                errors.Add(
                    $"KernAdminOptions.QueueNames[{index}] ('{queueName}') must match '^[a-z][a-z0-9:._-]*$'.");
            }
        }

        return errors;
    }

    private static void ValidateRoutePrefix(string? routePrefix, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(routePrefix))
        {
            errors.Add("KernAdminOptions.RoutePrefix must not be null, empty, or whitespace.");
            return;
        }

        if (!routePrefix.StartsWith('/', StringComparison.Ordinal))
        {
            errors.Add($"KernAdminOptions.RoutePrefix ('{routePrefix}') must start with '/'.");
        }

        if (string.Equals(routePrefix, "/", StringComparison.Ordinal))
        {
            errors.Add("KernAdminOptions.RoutePrefix must not be '/'.");
        }
        else if (routePrefix[^1] == '/')
        {
            errors.Add($"KernAdminOptions.RoutePrefix ('{routePrefix}') must not end with '/'.");
        }

        if (routePrefix.Any(static ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
        {
            errors.Add($"KernAdminOptions.RoutePrefix ('{routePrefix}') must not contain whitespace or control characters.");
        }

        if (routePrefix.Contains('?', StringComparison.Ordinal)
            || routePrefix.Contains('#', StringComparison.Ordinal)
            || routePrefix.Contains('\\', StringComparison.Ordinal)
            || routePrefix.Contains("//", StringComparison.Ordinal))
        {
            errors.Add($"KernAdminOptions.RoutePrefix ('{routePrefix}') contains invalid path characters.");
        }

        foreach (string segment in routePrefix.Trim('/').Split('/'))
        {
            if (segment is "." or "..")
            {
                errors.Add($"KernAdminOptions.RoutePrefix ('{routePrefix}') must not contain relative path segments.");
                break;
            }
        }
    }

    private static void ValidateLimit(int value, string name, List<string> errors)
    {
        if (value is < 1 or > KernAdminOptions.MaxLimit)
        {
            errors.Add(
                $"KernAdminOptions.{name} must be between 1 and {KernAdminOptions.MaxLimit} (got {value}).");
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9:._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex QueueNameRegex();
}
