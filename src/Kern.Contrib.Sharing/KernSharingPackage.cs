using Kern.Contrib.Sharing.Commands;
using Kern.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kern.Contrib.Sharing;

public sealed class KernSharingPackage(Action<KernSharingOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernSharingOptions options = new();
        configure?.Invoke(options);

        app.ConfigureServices(services =>
        {
            services.AddSingleton(options);
            if (!string.IsNullOrWhiteSpace(options.PostgresConnectionString))
            {
                services.TryAddSingleton<IShareStore>(_ => new PostgresShareStore(options.PostgresConnectionString));
            }
            else
            {
                services.TryAddSingleton<IShareStore>(sp => new InMemoryShareStore(
                    sp.GetService<TimeProvider>() ?? TimeProvider.System));
            }

            services.TryAddScoped<IKernSharingService, KernSharingService>();
        });

        app.Commands(new SharingPruneCommand());

        app.OnAfterRegister(reg =>
        {
            foreach (string problem in KernSharingValidator.Validate(options))
            {
                reg.AddProblem(problem);
            }
        });
    }
}
