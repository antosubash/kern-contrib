using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kern.Contrib.Teams;

public interface IKernTeamContextAccessor
{
    TeamContext Current { get; }
}

internal sealed class KernTeamContextAccessor : IKernTeamContextAccessor
{
    public TeamContext Current { get; internal set; } = TeamContext.Empty;
}

internal sealed class KernTeamContextMiddleware(RequestDelegate next, KernTeamsOptions options)
{
    public async Task InvokeAsync(HttpContext httpContext, ITeamStore store, IKernTeamContextAccessor accessor)
    {
        if (accessor is KernTeamContextAccessor mutable &&
            httpContext.User.Identity?.IsAuthenticated == true)
        {
            string? userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                IReadOnlyList<TeamMembershipSummary> memberships =
                    await store.ListUserMembershipsAsync(userId, httpContext.RequestAborted);

                TeamMembershipSummary? selected = null;
                if (httpContext.Request.Cookies.TryGetValue(options.ActiveTeamCookieName, out string? cookieVal) &&
                    Guid.TryParse(cookieVal, out Guid cookieTeamId))
                {
                    selected = memberships.FirstOrDefault(m => m.TeamId == cookieTeamId);
                }

                selected ??= memberships.Count > 0 ? memberships[0] : null;

                TeamRecord? currentTeam = selected is not null
                    ? await store.GetTeamByIdAsync(selected.TeamId, httpContext.RequestAborted)
                    : null;

                mutable.Current = new TeamContext(currentTeam, selected?.Role, memberships);
            }
        }

        await next(httpContext);
    }
}

public static class KernTeamsEndpointExtensions
{
    /// <summary>
    /// Enforces that the authenticated user has <paramref name="permission"/> in their active team.
    /// Returns 401 when unauthenticated and 403 when missing an active team or permission.
    /// </summary>
    public static TBuilder RequireTeamPermission<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        builder.AddEndpointFilter(async (context, next) =>
        {
            HttpContext http = context.HttpContext;
            if (http.User.Identity?.IsAuthenticated != true)
            {
                return Results.Unauthorized();
            }

            string? userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            IKernTeamContextAccessor accessor = http.RequestServices.GetRequiredService<IKernTeamContextAccessor>();
            TeamRecord? currentTeam = accessor.Current.CurrentTeam;
            if (string.IsNullOrWhiteSpace(userId) || currentTeam is null)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            IKernTeamEvaluator evaluator = http.RequestServices.GetRequiredService<IKernTeamEvaluator>();
            bool allowed = await evaluator.HasPermissionAsync(userId, currentTeam.Id, permission, http.RequestAborted);
            return allowed ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden);
        });

        return builder;
    }
}
