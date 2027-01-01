using System.Globalization;
using Kern.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace Kern.Contrib.Teams.Commands;

public sealed class TeamsListCommand : IKernCommand
{
    public string Name => "teams:list";

    public string Description => "List teams and member counts.";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Arguments.Count > 0)
        {
            context.Console.MarkupLine("[red]ERROR:[/] teams:list does not accept arguments.");
            return 2;
        }

        await using AsyncServiceScope scope = context.App.Services.CreateAsyncScope();
        IKernTeamManager manager = scope.ServiceProvider.GetRequiredService<IKernTeamManager>();
        IReadOnlyList<TeamSummary> teams = await manager.ListTeamsAsync(100, cancellationToken);

        Table table = new();
        table.AddColumn("Slug");
        table.AddColumn("Name");
        table.AddColumn("Members");
        table.AddColumn("Created (UTC)");

        foreach (TeamSummary team in teams)
        {
            table.AddRow(
                Markup.Escape(team.Slug),
                Markup.Escape(team.Name),
                team.MemberCount.ToString(CultureInfo.InvariantCulture),
                team.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        context.Console.Write(table);
        return 0;
    }
}

public sealed class TeamsCreateCommand : IKernCommand
{
    public string Name => "teams:create";

    public string Description => "Create a new team: teams:create <name> --owner <userId> [--slug <slug>]";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? name = null;
        string? owner = null;
        string? slug = null;

        for (int i = 0; i < context.Arguments.Count; i++)
        {
            string arg = context.Arguments[i];
            if (arg == "--owner" && i + 1 < context.Arguments.Count)
            {
                owner = context.Arguments[++i];
            }
            else if (arg == "--slug" && i + 1 < context.Arguments.Count)
            {
                slug = context.Arguments[++i];
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                context.Console.MarkupLine($"[red]ERROR:[/] Unknown option: {Markup.Escape(arg)}");
                return 2;
            }
            else if (name is null)
            {
                name = arg;
            }
            else
            {
                context.Console.MarkupLine($"[red]ERROR:[/] Unexpected argument: {Markup.Escape(arg)}");
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(owner))
        {
            context.Console.MarkupLine("[red]ERROR:[/] Usage: teams:create <name> --owner <userId> [--slug <slug>]");
            return 2;
        }

        await using AsyncServiceScope scope = context.App.Services.CreateAsyncScope();
        IKernTeamManager manager = scope.ServiceProvider.GetRequiredService<IKernTeamManager>();
        TeamRecord created = await manager.CreateTeamAsync(name, owner, slug, cancellationToken);
        context.Console.MarkupLine($"[green]OK:[/] Created team [bold]{Markup.Escape(created.Name)}[/] ({Markup.Escape(created.Slug)}).");
        return 0;
    }
}

public sealed class TeamsMembersCommand : IKernCommand
{
    public string Name => "teams:members";

    public string Description => "List members of a team with redacted user IDs: teams:members <slug>";

    public async Task<int> ExecuteAsync(KernCommandContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Arguments.Count != 1 || context.Arguments[0].StartsWith("--", StringComparison.Ordinal))
        {
            context.Console.MarkupLine("[red]ERROR:[/] Usage: teams:members <slug>");
            return 2;
        }

        await using AsyncServiceScope scope = context.App.Services.CreateAsyncScope();
        IKernTeamManager manager = scope.ServiceProvider.GetRequiredService<IKernTeamManager>();
        TeamRecord? team = await manager.GetTeamBySlugAsync(context.Arguments[0], cancellationToken);
        if (team is null)
        {
            context.Console.MarkupLine($"[red]ERROR:[/] Team '{Markup.Escape(context.Arguments[0])}' not found.");
            return 1;
        }

        IReadOnlyList<TeamMemberRecord> members = await manager.ListMembersAsync(team.Id, cancellationToken);
        Table table = new();
        table.AddColumn("User (redacted)");
        table.AddColumn("Role");
        table.AddColumn("Joined (UTC)");

        foreach (TeamMemberRecord member in members)
        {
            table.AddRow(
                KernTeamManager.RedactUserId(member.UserId),
                Markup.Escape(member.Role),
                member.JoinedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }

        context.Console.Write(table);
        return 0;
    }
}
