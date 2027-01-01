using Kern.Contrib.Teams.Commands;
using Kern.Core;
using Kern.Core.Audit;
using Kern.Data.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Spectre.Console.Testing;

namespace Kern.Contrib.Teams.Tests;

public sealed class TeamsDomainAndSecurityTests
{
    private static readonly DateTimeOffset _fixedNow = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernTeamsOptions options = new()
        {
            RoutePrefix = "teams/",
            EnableUi = true,
            AuthorizationPolicy = null,
            Title = " ",
            InvitationLifetime = TimeSpan.FromMinutes(1),
            MaxTeamsPerUser = 0,
            ActiveTeamCookieName = "bad cookie!",
            DefaultOwnerRole = "missing-owner",
            DefaultMemberRole = "missing-member",
            ManageMembersPermission = "BAD PERM",
        };
        options.AddRole("admin", "projects:edit");
        options.AddRole("admin", "BAD:PERM!");

        IReadOnlyList<string> problems = KernTeamsValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("RoutePrefix", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("AuthorizationPolicy", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Title", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("InvitationLifetime", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxTeamsPerUser", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("ActiveTeamCookieName", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Duplicate team role", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("DefaultOwnerRole", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("DefaultMemberRole", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("ManageMembersPermission", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TeamManagerAndStore_EnforceLifecycleLastOwnerRedactionExpiryAndAudit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new(_fixedNow);

        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureServices = services => services.AddSingleton<TimeProvider>(clock),
        };
        options.Packages.Add(new KernAuditPackage());
        options.Packages.Add(new KernTeamsPackage(static teams =>
        {
            teams.EnableUi = false;
            teams.MaxTeamsPerUser = 2;
            teams.AddRole("owner", "*", "members:manage", "team:delete");
            teams.AddRole("admin", "members:manage", "projects:edit");
            teams.AddRole("member", "projects:edit");
            teams.AddRole("viewer");
        }));

        await using WebApplication app = KernApp.Build([], options);
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        IKernTeamManager manager = scope.ServiceProvider.GetRequiredService<IKernTeamManager>();
        IKernTeamEvaluator evaluator = scope.ServiceProvider.GetRequiredService<IKernTeamEvaluator>();
        IKernAuditLog auditLog = scope.ServiceProvider.GetRequiredService<IKernAuditLog>();

        TeamRecord team = await manager.CreateTeamAsync("Acme Engineering", "user-owner", cancellationToken: ct);
        Assert.Equal("acme-engineering", team.Slug);

        // Duplicate slug rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.CreateTeamAsync("Other", "user-owner", slug: "acme-engineering", cancellationToken: ct));

        // Owner has wildcard + declared permissions; undeclared permission fails loudly.
        Assert.True(await evaluator.HasPermissionAsync("user-owner", team.Id, "team:delete", ct));
        Assert.True(await evaluator.HasPermissionAsync("user-owner", team.Id, "projects:edit", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => evaluator.HasPermissionAsync("user-owner", team.Id, "typo:permission", ct));

        // Cannot demote or remove the last owner.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.SetMemberRoleAsync(team.Id, "user-owner", "member", "user-owner", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.RemoveMemberAsync(team.Id, "user-owner", "user-owner", ct));

        // Create invitation -> redacted email & token redacted in ToString().
        IssuedTeamInvitation issued = await manager.CreateInvitationAsync(team.Id, "Alice@Example.com", "member", "user-owner", ct);
        Assert.StartsWith("kern_tinv_", issued.PlaintextToken, StringComparison.Ordinal);
        Assert.Equal("a***@example.com", issued.Invitation.RedactedEmail);
        Assert.DoesNotContain(issued.PlaintextToken, issued.ToString(), StringComparison.Ordinal);

        // Accept invitation -> single-use; replay rejected.
        AcceptInvitationResult accepted = await manager.AcceptInvitationAsync(issued.PlaintextToken, "user-alice", ct);
        Assert.True(accepted.Succeeded);
        Assert.Equal("member", accepted.Member?.Role);
        Assert.True(await evaluator.HasPermissionAsync("user-alice", team.Id, "projects:edit", ct));
        Assert.False(await evaluator.HasPermissionAsync("user-alice", team.Id, "members:manage", ct));

        AcceptInvitationResult replay = await manager.AcceptInvitationAsync(issued.PlaintextToken, "user-bob", ct);
        Assert.False(replay.Succeeded);

        // Expired invitation is rejected.
        IssuedTeamInvitation expiring = await manager.CreateInvitationAsync(team.Id, "bob@example.com", "viewer", "user-owner", ct);
        clock.Advance(TimeSpan.FromDays(8));
        AcceptInvitationResult expired = await manager.AcceptInvitationAsync(expiring.PlaintextToken, "user-bob", ct);
        Assert.False(expired.Succeeded);
        Assert.Contains("expired", expired.FailureReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // Audit log recorded events without leaking plaintext token or raw email (Rule 14).
        IReadOnlyList<AuditEvent> events = await auditLog.QueryAsync(new AuditQuery { Limit = 20 }, ct);
        Assert.Contains(events, static e => e.Action == "teams.create");
        Assert.Contains(events, static e => e.Action == "teams.invitation.create");
        Assert.Contains(events, static e => e.Action == "teams.invitation.accept");
        foreach (AuditEvent ev in events)
        {
            foreach (KeyValuePair<string, string> meta in ev.Metadata)
            {
                Assert.DoesNotContain(issued.PlaintextToken, meta.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("Alice@Example.com", meta.Value, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task CliCommands_CreateListAndMembers_WorkAndRedactUserIds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new() { EnableStaticAssets = false };
        options.Packages.Add(new KernTeamsPackage(static t => t.EnableUi = false));

        await using WebApplication app = KernApp.Build([], options);
        TestConsole console = new();

        int badExit = await new TeamsCreateCommand().ExecuteAsync(
            new KernCommandContext(app, ["--unknown"], console, [], TimeProvider.System, options), ct);
        Assert.Equal(2, badExit);

        int createExit = await new TeamsCreateCommand().ExecuteAsync(
            new KernCommandContext(app, ["Core Team", "--owner", "secret-user-42", "--slug", "core-team"], console, [], TimeProvider.System, options), ct);
        Assert.Equal(0, createExit);

        TestConsole listConsole = new();
        int listExit = await new TeamsListCommand().ExecuteAsync(
            new KernCommandContext(app, [], listConsole, [], TimeProvider.System, options), ct);
        Assert.Equal(0, listExit);
        Assert.Contains("core-team", listConsole.Output, StringComparison.Ordinal);

        TestConsole membersConsole = new();
        int membersExit = await new TeamsMembersCommand().ExecuteAsync(
            new KernCommandContext(app, ["core-team"], membersConsole, [], TimeProvider.System, options), ct);
        Assert.Equal(0, membersExit);
        Assert.Contains("owner", membersConsole.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-user-42", membersConsole.Output, StringComparison.Ordinal);
    }
}
