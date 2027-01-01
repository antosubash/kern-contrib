using System.Security.Claims;
using Kern.Contrib.Teams.Components;
using Kern.Core.UI;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Kern.Contrib.Teams;

internal static class KernTeamsEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints, KernTeamsOptions options)
    {
        RouteGroupBuilder group = endpoints.MapGroup(options.RoutePrefix)
            .RequireAuthorization(options.AuthorizationPolicy!);

        group.MapGet("/", RenderIndexAsync).WithName("kern.teams.index");
        group.MapGet("/{slug}", RenderDetailAsync).WithName("kern.teams.detail");

        group.MapPost("/create", CreateTeamAsync).DisableAntiforgery().WithName("kern.teams.create");
        group.MapPost("/switch", SwitchTeamAsync).DisableAntiforgery().WithName("kern.teams.switch");
        group.MapPost("/invitations/accept", AcceptInvitationAsync).DisableAntiforgery().WithName("kern.teams.invitations.accept");
        group.MapPost("/{slug}/members/role", UpdateMemberRoleAsync).DisableAntiforgery().WithName("kern.teams.members.role");
        group.MapPost("/{slug}/members/remove", RemoveMemberAsync).DisableAntiforgery().WithName("kern.teams.members.remove");
        group.MapPost("/{slug}/invitations/create", CreateInvitationAsync).DisableAntiforgery().WithName("kern.teams.invitations.create");
        group.MapPost("/{slug}/invitations/revoke", RevokeInvitationAsync).DisableAntiforgery().WithName("kern.teams.invitations.revoke");
    }

    private static RazorComponentResult<TeamsPage> RenderIndexAsync(
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamContextAccessor teamContext,
        IKernUiContextAccessor uiContext,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(http);
        string? status = MapStatusMessage(http.Request.Query["status"].FirstOrDefault());

        return new RazorComponentResult<TeamsPage>(new Dictionary<string, object?>
        {
            [nameof(TeamsPage.Title)] = options.Title,
            [nameof(TeamsPage.RoutePrefix)] = options.RoutePrefix,
            [nameof(TeamsPage.UiContext)] = uiContext.Current,
            [nameof(TeamsPage.TeamContext)] = teamContext.Current,
            [nameof(TeamsPage.AntiforgeryFieldName)] = tokens.FormFieldName,
            [nameof(TeamsPage.AntiforgeryToken)] = tokens.RequestToken ?? string.Empty,
            [nameof(TeamsPage.StatusMessage)] = status,
        });
    }

    private static async Task<IResult> RenderDetailAsync(
        string slug,
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IKernTeamEvaluator evaluator,
        IKernUiContextAccessor uiContext,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        TeamRecord? team = await manager.GetTeamBySlugAsync(slug, http.RequestAborted);
        if (team is null)
        {
            return Results.NotFound();
        }

        string? role = await evaluator.GetRoleAsync(userId, team.Id, http.RequestAborted);
        if (role is null)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        bool canManage = await evaluator.HasPermissionAsync(userId, team.Id, options.ManageMembersPermission, http.RequestAborted);
        IReadOnlyList<TeamMemberRecord> members = await manager.ListMembersAsync(team.Id, http.RequestAborted);
        IReadOnlyList<TeamInvitationRecord> invitations = await manager.ListPendingInvitationsAsync(team.Id, http.RequestAborted);
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(http);
        string? status = MapStatusMessage(http.Request.Query["status"].FirstOrDefault());

        return new RazorComponentResult<TeamDetailPage>(new Dictionary<string, object?>
        {
            [nameof(TeamDetailPage.Title)] = options.Title,
            [nameof(TeamDetailPage.RoutePrefix)] = options.RoutePrefix,
            [nameof(TeamDetailPage.UiContext)] = uiContext.Current,
            [nameof(TeamDetailPage.Team)] = team,
            [nameof(TeamDetailPage.CurrentUserRole)] = role,
            [nameof(TeamDetailPage.CanManageMembers)] = canManage,
            [nameof(TeamDetailPage.Members)] = members,
            [nameof(TeamDetailPage.Invitations)] = invitations,
            [nameof(TeamDetailPage.Roles)] = options.GetEffectiveRoles(),
            [nameof(TeamDetailPage.DefaultMemberRole)] = options.DefaultMemberRole,
            [nameof(TeamDetailPage.AntiforgeryFieldName)] = tokens.FormFieldName,
            [nameof(TeamDetailPage.AntiforgeryToken)] = tokens.RequestToken ?? string.Empty,
            [nameof(TeamDetailPage.StatusMessage)] = status,
        });
    }

    private static async Task<IResult> CreateTeamAsync(
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "name", "slug"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        string name = form["name"].ToString();
        string? slug = string.IsNullOrWhiteSpace(form["slug"]) ? null : form["slug"].ToString();

        try
        {
            TeamRecord team = await manager.CreateTeamAsync(name, userId, slug, http.RequestAborted);
            SetActiveTeamCookie(http, options, team.Id);
            return Results.Redirect($"{options.RoutePrefix}/{team.Slug}?status=team-created");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> SwitchTeamAsync(
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamEvaluator evaluator,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "teamId"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        if (!Guid.TryParse(form["teamId"].ToString(), out Guid teamId))
        {
            return Results.BadRequest(new { error = "Invalid teamId." });
        }

        string? role = await evaluator.GetRoleAsync(userId, teamId, http.RequestAborted);
        if (role is null)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        SetActiveTeamCookie(http, options, teamId);
        return Results.Redirect($"{options.RoutePrefix}?status=team-switched");
    }

    private static async Task<IResult> UpdateMemberRoleAsync(
        string slug,
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IKernTeamEvaluator evaluator,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        TeamRecord? team = await manager.GetTeamBySlugAsync(slug, http.RequestAborted);
        if (team is null)
        {
            return Results.NotFound();
        }

        if (!await evaluator.HasPermissionAsync(userId, team.Id, options.ManageMembersPermission, http.RequestAborted))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "userId", "role"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        try
        {
            await manager.SetMemberRoleAsync(team.Id, form["userId"].ToString(), form["role"].ToString(), userId, http.RequestAborted);
            return Results.Redirect($"{options.RoutePrefix}/{team.Slug}?status=role-updated");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> RemoveMemberAsync(
        string slug,
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IKernTeamEvaluator evaluator,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        TeamRecord? team = await manager.GetTeamBySlugAsync(slug, http.RequestAborted);
        if (team is null)
        {
            return Results.NotFound();
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "userId"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        string targetUserId = form["userId"].ToString();
        bool isSelf = string.Equals(userId, targetUserId, StringComparison.Ordinal);
        if (!isSelf && !await evaluator.HasPermissionAsync(userId, team.Id, options.ManageMembersPermission, http.RequestAborted))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            await manager.RemoveMemberAsync(team.Id, targetUserId, userId, http.RequestAborted);
            return Results.Redirect(isSelf
                ? $"{options.RoutePrefix}?status=member-removed"
                : $"{options.RoutePrefix}/{team.Slug}?status=member-removed");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> CreateInvitationAsync(
        string slug,
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IKernTeamEvaluator evaluator,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        TeamRecord? team = await manager.GetTeamBySlugAsync(slug, http.RequestAborted);
        if (team is null)
        {
            return Results.NotFound();
        }

        if (!await evaluator.HasPermissionAsync(userId, team.Id, options.ManageMembersPermission, http.RequestAborted))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "email", "role"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        try
        {
            _ = await manager.CreateInvitationAsync(team.Id, form["email"].ToString(), form["role"].ToString(), userId, http.RequestAborted);
            return Results.Redirect($"{options.RoutePrefix}/{team.Slug}?status=invitation-created");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> RevokeInvitationAsync(
        string slug,
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IKernTeamEvaluator evaluator,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        TeamRecord? team = await manager.GetTeamBySlugAsync(slug, http.RequestAborted);
        if (team is null)
        {
            return Results.NotFound();
        }

        if (!await evaluator.HasPermissionAsync(userId, team.Id, options.ManageMembersPermission, http.RequestAborted))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "invitationId"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        if (!Guid.TryParse(form["invitationId"].ToString(), out Guid invitationId))
        {
            return Results.BadRequest(new { error = "Invalid invitationId." });
        }

        await manager.RevokeInvitationAsync(team.Id, invitationId, userId, http.RequestAborted);
        return Results.Redirect($"{options.RoutePrefix}/{team.Slug}?status=invitation-revoked");
    }

    private static async Task<IResult> AcceptInvitationAsync(
        HttpContext http,
        KernTeamsOptions options,
        IKernTeamManager manager,
        IAntiforgery antiforgery)
    {
        SetNoStore(http);
        IResult? csrfError = await ValidateCsrfAsync(http, antiforgery);
        if (csrfError is not null)
        {
            return csrfError;
        }

        string? userId = GetUserId(http);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        IFormCollection form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (!HasOnlyAllowedFields(form, ["__RequestVerificationToken", "token"]))
        {
            return Results.BadRequest(new { error = "Unknown form field." });
        }

        AcceptInvitationResult result = await manager.AcceptInvitationAsync(form["token"].ToString(), userId, http.RequestAborted);
        if (!result.Succeeded || result.Team is null)
        {
            return Results.BadRequest(new { error = result.FailureReason ?? "Invitation could not be accepted." });
        }

        SetActiveTeamCookie(http, options, result.Team.Id);
        return Results.Redirect($"{options.RoutePrefix}/{result.Team.Slug}?status=invitation-accepted");
    }

    private static async Task<IResult?> ValidateCsrfAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest(new { error = "Invalid or missing antiforgery token." });
        }
    }

    private static bool HasOnlyAllowedFields(IFormCollection form, HashSet<string> allowed)
    {
        foreach (string key in form.Keys)
        {
            if (!allowed.Contains(key))
            {
                return false;
            }
        }

        return true;
    }

    private static void SetActiveTeamCookie(HttpContext http, KernTeamsOptions options, Guid teamId)
    {
        http.Response.Cookies.Append(
            options.ActiveTeamCookieName,
            teamId.ToString("D"),
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                IsEssential = true,
                Path = "/",
            });
    }

    private static void SetNoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
    }

    private static string? GetUserId(HttpContext http)
    {
        string? id = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    private static string? MapStatusMessage(string? status) => status switch
    {
        "team-created" => "Team created.",
        "team-switched" => "Switched active team.",
        "role-updated" => "Member role updated.",
        "member-removed" => "Member removed.",
        "invitation-created" => "Invitation created.",
        "invitation-revoked" => "Invitation revoked.",
        "invitation-accepted" => "Invitation accepted.",
        _ => null,
    };
}
