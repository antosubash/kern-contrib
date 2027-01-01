using Kern.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kern.Contrib.ML;

public sealed class KernMlPackage(Action<KernMlOptions>? configure = null) : IKernPackage
{
    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernMlOptions options = new();
        configure?.Invoke(options);

        app.ConfigureServices(services =>
        {
            services.AddSingleton(options);
            services.TryAddSingleton<IInferencePool>(_ => new InferencePool(
                options.MaxWorkers,
                options.MaxQueued,
                options.DefaultCallTimeout));
            services.TryAddSingleton<KernModelRegistry>(sp => new KernModelRegistry(sp, options));
            services.TryAddSingleton<IKernModelRegistry>(static sp => sp.GetRequiredService<KernModelRegistry>());
            services.AddHostedService(static sp => sp.GetRequiredService<KernModelRegistry>());
            services.TryAddSingleton<IKernArtifactStager, KernArtifactStager>();
            services.AddHealthChecks().AddCheck<KernMlHealthCheck>("kern_ml");
        });

        app.OnAfterRegister(reg =>
        {
            foreach (string problem in KernMlValidator.Validate(options))
            {
                reg.AddProblem(problem);
            }
        });
    }
}
