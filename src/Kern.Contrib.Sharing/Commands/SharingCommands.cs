using System.Globalization;
using Kern.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace Kern.Contrib.Sharing.Commands;

public sealed class SharingPruneCommand : IKernCommand
{
    public string Name => "sharing:prune";

    public string Description => "Prune expired resource shares from the backing store.";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Arguments.Count > 0)
        {
            context.Console.MarkupLine("[red]ERROR:[/] sharing:prune does not accept arguments.");
            return 2;
        }

        await using AsyncServiceScope scope = context.App.Services.CreateAsyncScope();
        IKernSharingService sharing = scope.ServiceProvider.GetRequiredService<IKernSharingService>();
        int pruned = await sharing.PruneExpiredAsync(cancellationToken);
        context.Console.MarkupLine($"[green]OK:[/] Pruned {pruned.ToString(CultureInfo.InvariantCulture)} expired share(s).");
        return 0;
    }
}
