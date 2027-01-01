namespace Kern.Contrib.Analytics;

public static class KernAnalyticsValidator
{
    public static IReadOnlyList<string> Validate(KernAnalyticsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(options.RoutePrefix) ||
            !options.RoutePrefix.StartsWith('/', StringComparison.Ordinal) ||
            options.RoutePrefix == "/" ||
            options.RoutePrefix.EndsWith('/', StringComparison.Ordinal) ||
            options.RoutePrefix.Contains("..", StringComparison.Ordinal) ||
            options.RoutePrefix.Any(static c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '?' or '#'))
        {
            problems.Add("KernAnalyticsOptions.RoutePrefix must start with '/', not be '/', not end with '/', and contain no whitespace, control characters, '..', '?', or '#'.");
        }

        if (options.EnableUi && (string.IsNullOrWhiteSpace(options.AuthorizationPolicy) || options.AuthorizationPolicy.Any(char.IsControl)))
        {
            problems.Add("KernAnalyticsOptions.AuthorizationPolicy must be explicitly configured when EnableUi is true. Kern.Contrib.Analytics fails closed.");
        }

        if (string.IsNullOrWhiteSpace(options.Title) || options.Title.Length > 120 || options.Title.Any(char.IsControl))
        {
            problems.Add("KernAnalyticsOptions.Title must be non-whitespace, at most 120 characters, and contain no control characters.");
        }

        if (options.BufferCapacity is < 64 or > 100_000)
        {
            problems.Add("KernAnalyticsOptions.BufferCapacity must be between 64 and 100000.");
        }

        if (options.FlushInterval < TimeSpan.FromMilliseconds(50) || options.FlushInterval > TimeSpan.FromMinutes(5))
        {
            problems.Add("KernAnalyticsOptions.FlushInterval must be between 50ms and 5 minutes.");
        }

        if (options.Retention < TimeSpan.FromDays(1) || options.Retention > TimeSpan.FromDays(730))
        {
            problems.Add("KernAnalyticsOptions.Retention must be between 1 day and 730 days.");
        }

        if (options.PostgresConnectionString is not null && string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            problems.Add("KernAnalyticsOptions.PostgresConnectionString must not be whitespace when specified.");
        }

        return problems;
    }
}
