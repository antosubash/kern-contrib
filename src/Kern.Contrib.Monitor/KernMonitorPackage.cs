using Kern.Contrib.Monitor.Commands;
using Kern.Core;
using Kern.Core.UI;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;

namespace Kern.Contrib.Monitor;

public sealed class KernMonitorPackage(Action<KernMonitorOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernMonitorOptions options = new();
        configure?.Invoke(options);

        app.Packages(new KernUiPackage());
        app.Assets(
            KernMonitorOptions.AssetNamespace,
            new EmbeddedFileProvider(typeof(KernMonitorPackage).Assembly, "Kern.Contrib.Monitor.Assets"));

        app.ConfigureServices(services =>
        {
            services.AddSingleton(options);
            if (!string.IsNullOrWhiteSpace(options.PostgresConnectionString))
            {
                services.TryAddSingleton<IMonitorStore>(_ => new PostgresMonitorStore(options.PostgresConnectionString));
            }
            else
            {
                services.TryAddSingleton<IMonitorStore>(sp => new InMemoryMonitorStore(
                    sp.GetService<TimeProvider>() ?? TimeProvider.System));
            }

            services.TryAddSingleton<KernMonitorIngestor>(sp => new KernMonitorIngestor(
                sp.GetRequiredService<IMonitorStore>(),
                options,
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
            services.TryAddSingleton<IKernMonitorIngestor>(static sp => sp.GetRequiredService<KernMonitorIngestor>());
            services.AddHostedService(static sp => sp.GetRequiredService<KernMonitorIngestor>());
        });

        app.ConfigureMiddleware(webApp => webApp.UseMiddleware<KernMonitorMiddleware>(options));

        if (options.EnableUi)
        {
            app.Bare(endpoints => KernMonitorEndpoints.Map(endpoints, options));
        }

        app.Commands(new MonitorPruneCommand());

        app.OnAfterRegister(reg =>
        {
            foreach (string problem in KernMonitorValidator.Validate(options))
            {
                reg.AddProblem(problem);
            }
        });
    }
}
