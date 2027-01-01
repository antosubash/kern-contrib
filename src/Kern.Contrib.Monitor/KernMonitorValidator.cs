namespace Kern.Contrib.Monitor;

public static class KernMonitorValidator
{
    public static IReadOnlyList<string> Validate(KernMonitorOptions options)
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
            problems.Add("KernMonitorOptions.RoutePrefix must start with '/', not be '/', not end with '/', and contain no whitespace, control characters, '..', '?', or '#'.");
        }

        if (options.EnableUi && (string.IsNullOrWhiteSpace(options.AuthorizationPolicy) || options.AuthorizationPolicy.Any(char.IsControl)))
        {
            problems.Add("KernMonitorOptions.AuthorizationPolicy must be explicitly configured when EnableUi is true. Kern.Contrib.Monitor fails closed.");
        }

        if (string.IsNullOrWhiteSpace(options.Title) || options.Title.Length > 120 || options.Title.Any(char.IsControl))
        {
            problems.Add("KernMonitorOptions.Title must be non-whitespace, at most 120 characters, and contain no control characters.");
        }

        if (options.BufferCapacity is < 64 or > 100_000)
        {
            problems.Add("KernMonitorOptions.BufferCapacity must be between 64 and 100000.");
        }

        if (options.FlushInterval < TimeSpan.FromMilliseconds(50) || options.FlushInterval > TimeSpan.FromMinutes(5))
        {
            problems.Add("KernMonitorOptions.FlushInterval must be between 50ms and 5 minutes.");
        }

        if (options.Retention < TimeSpan.FromHours(1) || options.Retention > TimeSpan.FromDays(90))
        {
            problems.Add("KernMonitorOptions.Retention must be between 1 hour and 90 days.");
        }

        if (options.PostgresConnectionString is not null && string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            problems.Add("KernMonitorOptions.PostgresConnectionString must not be whitespace when specified.");
        }

        return problems;
    }
}
