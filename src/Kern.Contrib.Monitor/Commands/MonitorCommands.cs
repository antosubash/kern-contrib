using System.Globalization;
using Kern.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace Kern.Contrib.Monitor.Commands;

public sealed class MonitorPruneCommand : IKernCommand
{
    public string Name => "monitor:prune";

    public string Description => "Prune monitor entries older than the configured retention window.";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Arguments.Count > 0)
        {
            context.Console.MarkupLine("[red]ERROR:[/] monitor:prune does not accept arguments.");
            return 2;
        }

        await using AsyncServiceScope scope = context.App.Services.CreateAsyncScope();
        IMonitorStore store = scope.ServiceProvider.GetRequiredService<IMonitorStore>();
        KernMonitorOptions options = scope.ServiceProvider.GetRequiredService<KernMonitorOptions>();
        int pruned = await store.PruneOlderThanAsync(options.Retention, cancellationToken);
        context.Console.MarkupLine($"[green]OK:[/] Pruned {pruned.ToString(CultureInfo.InvariantCulture)} monitor entry(ies).");
        return 0;
    }
}
