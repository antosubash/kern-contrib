using Kern.Contrib.Teams.Commands;
using Kern.Core;
using Kern.Core.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;

namespace Kern.Contrib.Teams;

/// <summary>
/// Registers multi-node teams, memberships, team-scoped roles/permissions, hashed invitations,
/// active team context middleware, CLI commands, and fail-closed zero-JS Blazor SSR UI.
/// </summary>
public sealed class KernTeamsPackage(Action<KernTeamsOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernTeamsOptions options = new();
        configure?.Invoke(options);

        app.Packages(new KernUiPackage());
        app.Assets(
            KernTeamsOptions.AssetNamespace,
            new EmbeddedFileProvider(typeof(KernTeamsPackage).Assembly, "Kern.Contrib.Teams.Assets"));

        app.ConfigureServices(services =>
        {
            services.AddSingleton(options);
            if (!string.IsNullOrWhiteSpace(options.PostgresConnectionString))
            {
                services.TryAddSingleton<ITeamStore>(_ => new PostgresTeamStore(options.PostgresConnectionString));
            }
            else
            {
                services.TryAddSingleton<ITeamStore>(sp => new InMemoryTeamStore(
                    sp.GetService<TimeProvider>() ?? TimeProvider.System));
            }

            services.TryAddScoped<IKernTeamManager, KernTeamManager>();
            services.TryAddScoped<IKernTeamEvaluator, KernTeamEvaluator>();
            services.TryAddScoped<IKernTeamContextAccessor, KernTeamContextAccessor>();
        });

        app.ConfigureMiddleware(webApp => webApp.UseMiddleware<KernTeamContextMiddleware>(options));

        if (options.EnableUi)
        {
            app.Bare(endpoints => KernTeamsEndpoints.Map(endpoints, options));
        }

        app.Commands(
            new TeamsListCommand(),
            new TeamsCreateCommand(),
            new TeamsMembersCommand());

        app.OnAfterRegister(reg =>
        {
            foreach (string problem in KernTeamsValidator.Validate(options))
            {
                reg.AddProblem(problem);
            }
        });
    }
}
