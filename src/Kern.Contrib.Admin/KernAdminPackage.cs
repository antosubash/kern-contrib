using Kern.Core;
using Kern.Core.UI;
using Microsoft.Extensions.FileProviders;

namespace Kern.Contrib.Admin;

/// <summary>
/// Registers the fail-closed <c>Kern.Contrib.Admin</c> operational dashboard, Rule 16 shared UI primitives,
/// and <c>/vendor/kern-admin/</c> embedded assets as a single <see cref="IKernPackage"/>.
/// </summary>
public sealed class KernAdminPackage : IKernPackage
{
    private readonly Action<KernAdminOptions>? _configure;

    public KernAdminPackage(Action<KernAdminOptions>? configure = null)
    {
        _configure = configure;
    }

    public void Register(KernPackageRegistrar app)
    {
        ArgumentNullException.ThrowIfNull(app);

        KernAdminOptions options = new();
        _configure?.Invoke(options);

        app.OnAfterRegister(registrar =>
        {
            foreach (string error in KernAdminValidator.CollectErrors(options))
            {
                registrar.AddProblem(error);
            }
        });

        app.UseKernUi();
        app.Assets(
            KernAdminOptions.AssetNamespace,
            new EmbeddedFileProvider(typeof(KernAdminPackage).Assembly, "Kern.Contrib.Admin.Assets"));

        app.ConfigureServices(services => services.AddKernAdmin(options));
        app.Web(endpoints => endpoints.MapKernAdmin(options));
    }
}
