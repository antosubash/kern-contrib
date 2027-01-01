using System.Xml.Linq;
using Kern.Contrib.Admin;
using Kern.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Kern.Contrib.Boundaries.Tests;

public sealed class ModuleBoundaryTests
{
    private static readonly Dictionary<string, HashSet<string>> _allowedCrossModuleReferences = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Kern.Contrib.Content"] = new(StringComparer.OrdinalIgnoreCase) { "Kern.Contrib.Pages" },
    };

    [Fact]
    public void ContribPackages_HaveNoDisallowedCrossModuleReferences()
    {
        string repoRoot = FindRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");
        string[] projects = Directory.GetFiles(srcRoot, "Kern.Contrib.*.csproj", SearchOption.AllDirectories);

        Assert.NotEmpty(projects);

        foreach (string projectPath in projects)
        {
            string moduleName = Path.GetFileNameWithoutExtension(projectPath);
            XDocument doc = XDocument.Load(projectPath);

            HashSet<string> allowed = _allowedCrossModuleReferences.TryGetValue(moduleName, out HashSet<string>? set)
                ? set
                : [];

            IEnumerable<string> contribRefs = doc.Descendants("ProjectReference")
                .Select(static e => (string?)e.Attribute("Include"))
                .Where(static inc => !string.IsNullOrWhiteSpace(inc))
                .Select(static inc => Path.GetFileNameWithoutExtension(inc!))
                .Where(static name => name.StartsWith("Kern.Contrib.", StringComparison.OrdinalIgnoreCase));

            foreach (string referencedModule in contribRefs)
            {
                Assert.True(
                    allowed.Contains(referencedModule),
                    $"Module '{moduleName}' references '{referencedModule}', which is not listed in _allowedCrossModuleReferences.");
            }
        }
    }

    [Fact]
    public void ContribPackages_MaintainLocalAndNuGetKernReferenceParity()
    {
        string repoRoot = FindRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");
        string[] projects = Directory.GetFiles(srcRoot, "Kern.Contrib.*.csproj", SearchOption.AllDirectories);

        Assert.NotEmpty(projects);

        foreach (string projectPath in projects)
        {
            string moduleName = Path.GetFileNameWithoutExtension(projectPath);
            XDocument doc = XDocument.Load(projectPath);

            HashSet<string> localKernRefs = doc.Descendants("ProjectReference")
                .Select(static e => (string?)e.Attribute("Include"))
                .Where(static inc => !string.IsNullOrWhiteSpace(inc) && inc.Contains("$(KernLocalPath)", StringComparison.Ordinal))
                .Select(static inc => Path.GetFileNameWithoutExtension(inc!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            HashSet<string> nugetKernRefs = doc.Descendants("PackageReference")
                .Select(static e => (string?)e.Attribute("Include"))
                .Where(static inc => !string.IsNullOrWhiteSpace(inc) && inc.StartsWith("Kern.", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)!;

            Assert.True(
                localKernRefs.SetEquals(nugetKernRefs),
                $"Module '{moduleName}' has mismatched local vs NuGet Kern references. Local=[{string.Join(", ", localKernRefs.Order())}], NuGet=[{string.Join(", ", nugetKernRefs.Order())}].");
        }
    }

    [Fact]
    public void ContribPackages_ShipReadmeAndDocGuide()
    {
        string repoRoot = FindRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");
        string docsRoot = Path.Combine(repoRoot, "docs");
        string[] projects = Directory.GetFiles(srcRoot, "Kern.Contrib.*.csproj", SearchOption.AllDirectories);

        Assert.NotEmpty(projects);

        foreach (string projectPath in projects)
        {
            string projectDir = Path.GetDirectoryName(projectPath)!;
            string moduleName = Path.GetFileNameWithoutExtension(projectPath);
            string shortName = moduleName["Kern.Contrib.".Length..];
            bool hasDocGuide = Directory.EnumerateFiles(docsRoot, "*.md")
                .Any(file => string.Equals(Path.GetFileNameWithoutExtension(file), shortName, StringComparison.OrdinalIgnoreCase));

            Assert.True(File.Exists(Path.Combine(projectDir, "README.md")), $"Missing README.md for {moduleName}.");
            Assert.True(hasDocGuide, $"Missing docs/{shortName}.md for {moduleName}.");
        }
    }

    [Fact]
    public async Task KernAdminPackage_SatisfiesPackageContract_FailClosedAndIdempotent()
    {
        // Fail closed without AuthorizationPolicy.
        KernOptions invalid = new() { EnableStaticAssets = false };
        invalid.Packages.Add(new KernAdminPackage());
        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernApp.Build([], invalid));
        Assert.Contains("AuthorizationPolicy", ex.Message, StringComparison.Ordinal);

        // Idempotent registration across multiple hosts with the same package instance.
        KernAdminPackage sharedPackage = new(static admin => admin.AuthorizationPolicy = "Ops");

        for (int i = 0; i < 2; i++)
        {
            KernOptions valid = new()
            {
                EnableStaticAssets = false,
                ConfigureServices = static services => services.AddAuthorizationBuilder()
                    .AddPolicy("Ops", static policy => policy.RequireAuthenticatedUser()),
            };
            valid.Packages.Add(sharedPackage);

            await using WebApplication app = KernApp.Build([], valid);
            Assert.NotNull(app.Services.GetRequiredService<KernAdminOptions>());
        }
    }

    [Fact]
    public async Task KernTeamsPackage_SatisfiesPackageContract_FailClosedAndIdempotent()
    {
        // Fail closed without AuthorizationPolicy when EnableUi is true.
        KernOptions invalid = new() { EnableStaticAssets = false };
        invalid.Packages.Add(new Kern.Contrib.Teams.KernTeamsPackage());
        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernApp.Build([], invalid));
        Assert.Contains("AuthorizationPolicy", ex.Message, StringComparison.Ordinal);

        // Idempotent registration across multiple hosts with the same package instance.
        Kern.Contrib.Teams.KernTeamsPackage sharedPackage = new(static teams => teams.AuthorizationPolicy = "Authenticated");

        for (int i = 0; i < 2; i++)
        {
            KernOptions valid = new()
            {
                EnableStaticAssets = false,
                ConfigureServices = static services => services.AddAuthorizationBuilder()
                    .AddPolicy("Authenticated", static policy => policy.RequireAuthenticatedUser()),
            };
            valid.Packages.Add(sharedPackage);

            await using WebApplication app = KernApp.Build([], valid);
            Assert.NotNull(app.Services.GetRequiredService<Kern.Contrib.Teams.KernTeamsOptions>());
        }
    }

    [Fact]
    public async Task KernSharingPackage_SatisfiesPackageContract_IdempotentAndValidated()
    {
        KernOptions invalid = new() { EnableStaticAssets = false };
        invalid.Packages.Add(new Kern.Contrib.Sharing.KernSharingPackage(static s => s.MaxSharesPerResource = 0));
        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernApp.Build([], invalid));
        Assert.Contains("MaxSharesPerResource", ex.Message, StringComparison.Ordinal);

        Kern.Contrib.Sharing.KernSharingPackage sharedPackage = new();
        for (int i = 0; i < 2; i++)
        {
            KernOptions valid = new() { EnableStaticAssets = false };
            valid.Packages.Add(sharedPackage);
            await using WebApplication app = KernApp.Build([], valid);
            Assert.NotNull(app.Services.GetRequiredService<Kern.Contrib.Sharing.KernSharingOptions>());
        }
    }

    [Fact]
    public async Task KernMonitorPackage_SatisfiesPackageContract_FailClosedAndIdempotent()
    {
        KernOptions invalid = new() { EnableStaticAssets = false };
        invalid.Packages.Add(new Kern.Contrib.Monitor.KernMonitorPackage());
        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernApp.Build([], invalid));
        Assert.Contains("AuthorizationPolicy", ex.Message, StringComparison.Ordinal);

        Kern.Contrib.Monitor.KernMonitorPackage shared = new(static m => m.AuthorizationPolicy = "Ops");
        for (int i = 0; i < 2; i++)
        {
            KernOptions valid = new()
            {
                EnableStaticAssets = false,
                ConfigureServices = static services => services.AddAuthorizationBuilder()
                    .AddPolicy("Ops", static p => p.RequireAuthenticatedUser()),
            };
            valid.Packages.Add(shared);
            await using WebApplication app = KernApp.Build([], valid);
            Assert.NotNull(app.Services.GetRequiredService<Kern.Contrib.Monitor.KernMonitorOptions>());
        }
    }

    [Fact]
    public async Task KernAnalyticsPackage_SatisfiesPackageContract_FailClosedAndIdempotent()
    {
        KernOptions invalid = new() { EnableStaticAssets = false };
        invalid.Packages.Add(new Kern.Contrib.Analytics.KernAnalyticsPackage());
        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernApp.Build([], invalid));
        Assert.Contains("AuthorizationPolicy", ex.Message, StringComparison.Ordinal);

        Kern.Contrib.Analytics.KernAnalyticsPackage shared = new(static a => a.AuthorizationPolicy = "Ops");
        for (int i = 0; i < 2; i++)
        {
            KernOptions valid = new()
            {
                EnableStaticAssets = false,
                ConfigureServices = static services => services.AddAuthorizationBuilder()
                    .AddPolicy("Ops", static p => p.RequireAuthenticatedUser()),
            };
            valid.Packages.Add(shared);
            await using WebApplication app = KernApp.Build([], valid);
            Assert.NotNull(app.Services.GetRequiredService<Kern.Contrib.Analytics.KernAnalyticsOptions>());
        }
    }

    [Fact]
    public async Task KernMlPackage_SatisfiesPackageContract_IdempotentAndValidated()
    {
        KernOptions invalid = new() { EnableStaticAssets = false };
        invalid.Packages.Add(new Kern.Contrib.ML.KernMlPackage(static ml => ml.MaxWorkers = 0));
        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernApp.Build([], invalid));
        Assert.Contains("MaxWorkers", ex.Message, StringComparison.Ordinal);

        Kern.Contrib.ML.KernMlPackage shared = new();
        for (int i = 0; i < 2; i++)
        {
            KernOptions valid = new() { EnableStaticAssets = false };
            valid.Packages.Add(shared);
            await using WebApplication app = KernApp.Build([], valid);
            Assert.NotNull(app.Services.GetRequiredService<Kern.Contrib.ML.KernMlOptions>());
        }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Kern.Contrib.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Kern.Contrib.slnx from test output directory.");
    }
}
