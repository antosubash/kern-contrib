using Kern.Core;
using Kern.Core.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Spectre.Console;

namespace Kern.Contrib.Pages;

public sealed class KernPagesPackage(Action<KernPagesOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernPagesOptions options = new();
        configure?.Invoke(options);

        app.OnAfterRegister(registrar =>
        {
            foreach (string problem in KernPagesValidator.Validate(options))
            {
                registrar.AddProblem(problem);
            }
        });

        app.UseKernUi();
        app.Assets(
            KernPagesOptions.AssetNamespace,
            new EmbeddedFileProvider(typeof(KernPagesPackage).Assembly, "Kern.Contrib.Pages.Assets"));

        app.ConfigureServices(services => services.AddKernPages(options));
        app.Web(endpoints => endpoints.MapKernPages(options));
        app.Commands(new PagesListCommand());
    }
}

public static class KernPagesServiceCollectionExtensions
{
    public static IServiceCollection AddKernPages(this IServiceCollection services, KernPagesOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        services.AddAntiforgery();
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<KernBlockRegistry>();

        if (!string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            services.TryAddSingleton<IPageStore, PostgresPageStore>();
        }
        else
        {
            services.TryAddSingleton<IPageStore, InMemoryPageStore>();
        }

        return services;
    }
}

internal sealed class PagesListCommand : IKernCommand
{
    public string Name => "pages:list";

    public string Description => "List pages registered in Kern.Contrib.Pages with status and revision.";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken)
    {
        if (context.Arguments.Count > 0)
        {
            context.Console.MarkupLine("[red]pages:list accepts no arguments.[/]");
            return 1;
        }

        IPageStore store = context.App.Services.GetRequiredService<IPageStore>();
        IReadOnlyList<PageRecord> pages = await store.ListAsync(limit: 200, cancellationToken: cancellationToken);
        Table table = new Table()
            .AddColumn("Slug")
            .AddColumn("Title")
            .AddColumn("Status")
            .AddColumn("Rev")
            .AddColumn("Blocks");

        foreach (PageRecord page in pages)
        {
            table.AddRow(
                Markup.Escape(page.Slug),
                Markup.Escape(page.Title),
                page.Status.ToString(),
                page.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                page.Blocks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        context.Console.Write(table);
        return 0;
    }
}
