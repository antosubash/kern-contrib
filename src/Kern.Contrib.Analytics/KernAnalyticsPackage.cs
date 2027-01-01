using Kern.Contrib.Analytics.Commands;
using Kern.Core;
using Kern.Core.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;

namespace Kern.Contrib.Analytics;

public sealed class KernAnalyticsPackage(Action<KernAnalyticsOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernAnalyticsOptions options = new();
        configure?.Invoke(options);

        app.Packages(new KernUiPackage());
        app.Assets(
            KernAnalyticsOptions.AssetNamespace,
            new EmbeddedFileProvider(typeof(KernAnalyticsPackage).Assembly, "Kern.Contrib.Analytics.Assets"));

        app.ConfigureServices(services =>
        {
            services.AddSingleton(options);
            if (!string.IsNullOrWhiteSpace(options.PostgresConnectionString))
            {
                services.TryAddSingleton<IAnalyticsStore>(_ => new PostgresAnalyticsStore(options.PostgresConnectionString));
            }
            else
            {
                services.TryAddSingleton<IAnalyticsStore>(sp => new InMemoryAnalyticsStore(
                    sp.GetService<TimeProvider>() ?? TimeProvider.System));
            }

            services.TryAddSingleton<KernAnalyticsIngestor>(sp => new KernAnalyticsIngestor(
                sp.GetRequiredService<IAnalyticsStore>(),
                options,
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
            services.TryAddSingleton<IKernAnalytics>(static sp => sp.GetRequiredService<KernAnalyticsIngestor>());
            services.AddHostedService(static sp => sp.GetRequiredService<KernAnalyticsIngestor>());
        });

        app.ConfigureMiddleware(webApp => webApp.UseMiddleware<KernAnalyticsMiddleware>(options));

        if (options.EnableUi)
        {
            app.Bare(endpoints => KernAnalyticsEndpoints.Map(endpoints, options));
        }

        app.Commands(new AnalyticsPruneCommand());

        app.OnAfterRegister(reg =>
        {
            foreach (string problem in KernAnalyticsValidator.Validate(options))
            {
                reg.AddProblem(problem);
            }
        });
    }
}
