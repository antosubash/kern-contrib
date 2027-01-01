using Kern.Contrib.Sharing.Commands;
using Kern.Core;
using Kern.Core.Audit;
using Kern.Data.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Spectre.Console.Testing;

namespace Kern.Contrib.Sharing.Tests;

public sealed class SharingDomainAndSecurityTests
{
    private static readonly DateTimeOffset _fixedNow = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record SampleDocument(string Id, string Title);

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernSharingOptions options = new()
        {
            MaxSharesPerResource = 0,
            DefaultExpiration = TimeSpan.FromSeconds(10),
            PostgresConnectionString = "   ",
        };
        options.SetRoleHierarchy("viewer", "viewer", "BAD ROLE!");

        IReadOnlyList<string> problems = KernSharingValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("MaxSharesPerResource", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("DefaultExpiration", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("PostgresConnectionString", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Duplicate sharing role", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("is invalid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SharingService_EnforcesRoleHierarchyMultiSubjectExpiryQueryableAndAudit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new(_fixedNow);

        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureServices = services => services.AddSingleton<TimeProvider>(clock),
        };
        options.Packages.Add(new KernAuditPackage());
        options.Packages.Add(new KernSharingPackage(static s =>
        {
            s.MaxSharesPerResource = 5;
            s.SetRoleHierarchy("viewer", "commenter", "editor", "admin");
        }));

        await using WebApplication app = KernApp.Build([], options);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        IKernSharingService sharing = scope.ServiceProvider.GetRequiredService<IKernSharingService>();
        IKernAuditLog auditLog = scope.ServiceProvider.GetRequiredService<IKernAuditLog>();

        ShareResource doc1 = new("document", "doc-1");
        ShareResource doc2 = new("document", "doc-2");
        ShareSubject alice = ShareSubject.User("alice");
        ShareSubject engTeam = ShareSubject.Team("team-eng");

        // Share doc1 to alice as viewer and to engTeam as editor.
        _ = await sharing.ShareAsync(doc1, alice, "viewer", "owner-1", cancellationToken: ct);
        _ = await sharing.ShareAsync(doc1, engTeam, "editor", "owner-1", cancellationToken: ct);
        _ = await sharing.ShareAsync(doc2, alice, "viewer", "owner-1", expiresAt: _fixedNow.AddHours(1), cancellationToken: ct);

        // Multi-subject highest role wins (editor > viewer).
        ShareSubject[] aliceWithTeam = [alice, engTeam];
        Assert.Equal("editor", await sharing.GetEffectiveRoleAsync(doc1, aliceWithTeam, ct));
        Assert.True(await sharing.CanAccessAsync(doc1, aliceWithTeam, "viewer", ct));
        Assert.True(await sharing.CanAccessAsync(doc1, aliceWithTeam, "editor", ct));
        Assert.False(await sharing.CanAccessAsync(doc1, aliceWithTeam, "admin", ct));

        // Undeclared role fails loudly.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => sharing.CanAccessAsync(doc1, aliceWithTeam, "superadmin", ct));

        // ListAccessibleResourceIds + WhereSharedWith filter.
        IReadOnlyList<string> editableIds = await sharing.ListAccessibleResourceIdsAsync("document", aliceWithTeam, "editor", cancellationToken: ct);
        Assert.Single(editableIds);
        Assert.Equal("doc-1", editableIds[0]);

        SampleDocument[] corpus = [new("doc-1", "Spec"), new("doc-2", "Notes"), new("doc-3", "Private")];
        List<SampleDocument> filtered = corpus.AsQueryable().WhereSharedWith(editableIds, static d => d.Id).ToList();
        Assert.Single(filtered);
        Assert.Equal("doc-1", filtered[0].Id);

        // Advance past doc-2 expiration -> access denied and pruned via CLI command.
        clock.Advance(TimeSpan.FromHours(2));
        Assert.False(await sharing.CanAccessAsync(doc2, [alice], "viewer", ct));

        TestConsole console = new();
        int exitCode = await new SharingPruneCommand().ExecuteAsync(
            new KernCommandContext(app, [], console, [], clock, options), ct);
        Assert.Equal(0, exitCode);
        Assert.Contains("Pruned 1", console.Output, StringComparison.Ordinal);

        // Revoke all & verify audit events.
        Assert.Equal(2, await sharing.RevokeAllAsync(doc1, "owner-1", ct));
        Assert.False(await sharing.CanAccessAsync(doc1, aliceWithTeam, "viewer", ct));

        IReadOnlyList<AuditEvent> events = await auditLog.QueryAsync(new AuditQuery { Limit = 20 }, ct);
        Assert.Contains(events, static e => e.Action == "sharing.grant");
        Assert.Contains(events, static e => e.Action == "sharing.revoke_all");
    }
}
