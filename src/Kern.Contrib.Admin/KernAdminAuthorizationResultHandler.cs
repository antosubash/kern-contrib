using Kern.Contrib.Admin.Components;
using Kern.Core.UI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Kern.Contrib.Admin;

internal sealed record KernAdminEndpointMetadata(bool IsJsonApi, string Title);

/// <summary>
/// Scopes consistent 401/403 responses strictly to endpoints tagged with <see cref="KernAdminEndpointMetadata"/>
/// without altering authorization behavior for the rest of the host application.
/// </summary>
internal sealed class KernAdminAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly IAuthorizationMiddlewareResultHandler _fallback;

    public KernAdminAuthorizationResultHandler(IAuthorizationMiddlewareResultHandler? fallback = null)
    {
        _fallback = fallback ?? new AuthorizationMiddlewareResultHandler();
    }

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        KernAdminEndpointMetadata? adminMetadata = context.GetEndpoint()?.Metadata.GetMetadata<KernAdminEndpointMetadata>();
        if (adminMetadata is null)
        {
            await _fallback.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        if (authorizeResult.Challenged && adminMetadata.IsJsonApi)
        {
            ProblemHttpResult problem = TypedResults.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Authentication required",
                detail: "Sign in with an authorized account to access this admin endpoint.");
            await problem.ExecuteAsync(context);
            return;
        }

        if (authorizeResult.Forbidden)
        {
            if (adminMetadata.IsJsonApi)
            {
                ProblemHttpResult problem = TypedResults.Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Access denied",
                    detail: "Your account does not have permission to access this admin endpoint.");
                await problem.ExecuteAsync(context);
                return;
            }

            RazorComponentResult<AdminAccessDeniedPage> page = new(
                new
                {
                    Title = adminMetadata.Title,
                    UiContext = KernUiContext.FromHttpContext(context),
                })
            {
                StatusCode = StatusCodes.Status403Forbidden,
            };
            await page.ExecuteAsync(context);
            return;
        }

        await _fallback.HandleAsync(next, context, policy, authorizeResult);
    }
}
