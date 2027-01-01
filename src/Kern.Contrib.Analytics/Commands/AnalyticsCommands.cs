using System.Globalization;
using Kern.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace Kern.Contrib.Analytics.Commands;

public sealed class AnalyticsPruneCommand : IKernCommand
{
    public string Name => "analytics:prune";

    public string Description => "Prune analytics events older than the configured retention window.";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Arguments.Count > 0)
        {
            context.Console.MarkupLine("[red]ERROR:[/] analytics:prune does not accept arguments.");
            return 2;
        }

        await using AsyncServiceScope scope = context.App.Services.CreateAsyncScope();
        IAnalyticsStore store = scope.ServiceProvider.GetRequiredService<IAnalyticsStore>();
        KernAnalyticsOptions options = scope.ServiceProvider.GetRequiredService<KernAnalyticsOptions>();
        int pruned = await store.PruneOlderThanAsync(options.Retention, cancellationToken);
        context.Console.MarkupLine($"[green]OK:[/] Pruned {pruned.ToString(CultureInfo.InvariantCulture)} analytics event(s).");
        return 0;
    }
}
