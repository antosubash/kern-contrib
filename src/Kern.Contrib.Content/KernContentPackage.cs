using Kern.Core;
using Kern.Core.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spectre.Console;

namespace Kern.Contrib.Content;

public sealed class KernContentPackage(Action<KernContentOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernContentOptions options = new();
        configure?.Invoke(options);

        app.OnAfterRegister(registrar =>
        {
            foreach (string problem in KernContentValidator.Validate(options))
            {
                registrar.AddProblem(problem);
            }
        });

        app.UseKernUi();
        app.ConfigureServices(services => services.AddKernContent(options));
        app.Web(endpoints => endpoints.MapKernContent(options));
        app.Commands(new ContentListCommand());
    }
}

public static class KernContentServiceCollectionExtensions
{
    public static IServiceCollection AddKernContent(this IServiceCollection services, KernContentOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        services.AddAntiforgery();
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);

        if (!string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            services.TryAddSingleton<IContentStore, PostgresContentStore>();
        }
        else
        {
            services.TryAddSingleton<IContentStore, InMemoryContentStore>();
        }

        services.TryAddSingleton<IKernNewsletterService, KernNewsletterService>();
        return services;
    }
}

internal sealed class ContentListCommand : IKernCommand
{
    public string Name => "content:list";

    public string Description => "List content entries registered in Kern.Contrib.Content.";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken)
    {
        if (context.Arguments.Count > 0)
        {
            context.Console.MarkupLine("[red]content:list accepts no arguments.[/]");
            return 1;
        }

        IContentStore store = context.App.Services.GetRequiredService<IContentStore>();
        IReadOnlyList<ContentEntry> entries = await store.ListEntriesAsync(limit: 200, cancellationToken: cancellationToken);
        Table table = new Table()
            .AddColumn("Collection")
            .AddColumn("Slug")
            .AddColumn("Title")
            .AddColumn("Status");

        foreach (ContentEntry e in entries)
        {
            table.AddRow(
                Markup.Escape(e.Collection),
                Markup.Escape(e.Slug),
                Markup.Escape(e.Title),
                e.Status.ToString());
        }

        context.Console.Write(table);
        return 0;
    }
}
