using System.Globalization;
using Kern.Auth;
using Kern.Contrib.Admin.Components;
using Kern.Core.UI;
using Kern.Jobs;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Kern.Contrib.Admin;

public static class KernAdminExtensions
{
    public static IServiceCollection AddKernAdmin(
        this IServiceCollection services,
        Action<KernAdminOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        KernAdminOptions options = new();
        configure?.Invoke(options);
        return services.AddKernAdmin(options);
    }

    public static IServiceCollection AddKernAdmin(
        this IServiceCollection services,
        KernAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        KernAdminValidator.Validate(options);

        services.AddKernUi();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddScoped<KernAdminSnapshotService>();
        services.AddAntiforgery(static antiforgery =>
        {
            antiforgery.HeaderName = "X-CSRF-TOKEN";
            antiforgery.Cookie.HttpOnly = true;
            antiforgery.Cookie.SameSite = SameSiteMode.Lax;
        });

        RegisterAuthorizationResultHandler(services);

        return services;
    }

    public static IEndpointRouteBuilder MapKernAdmin(
        this IEndpointRouteBuilder endpoints,
        KernAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);

        KernAdminValidator.Validate(options);

        string prefix = options.RoutePrefix;
        string policyName = options.AuthorizationPolicy!;

        endpoints.MapGet(prefix, RenderDashboardAsync)
            .RequireAuthorization(policyName)
            .WithName("kern.admin.dashboard")
            .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: false, options.Title));

        RouteGroupBuilder group = endpoints.MapGroup(prefix)
            .RequireAuthorization(policyName);

        group.MapGet("/api/snapshot", GetSnapshotAsync)
            .WithName("kern.admin.snapshot")
            .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: true, options.Title));

        if (options.EnableSafeActions)
        {
            group.MapPost("/actions/jobs/retry", RetryFailedJobAsync)
                .WithName("kern.admin.jobs.retry")
                .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: true, options.Title));

            group.MapPost("/actions/jobs/forget", KernAdminControlActions.ForgetFailedJobAsync)
                .WithName("kern.admin.jobs.forget")
                .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: true, options.Title));

            group.MapPost("/actions/sessions/revoke", RevokeSessionAsync)
                .WithName("kern.admin.sessions.revoke")
                .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: true, options.Title));

            group.MapPost("/actions/maintenance/toggle", KernAdminControlActions.ToggleMaintenanceAsync)
                .WithName("kern.admin.maintenance.toggle")
                .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: true, options.Title));

            group.MapPost("/actions/features/toggle", KernAdminControlActions.ToggleFeatureFlagAsync)
                .WithName("kern.admin.features.toggle")
                .WithMetadata(new KernAdminEndpointMetadata(IsJsonApi: true, options.Title));
        }

        return endpoints;
    }

    private static void RegisterAuthorizationResultHandler(IServiceCollection services)
    {
        if (services.Any(static d => d.ServiceType == typeof(KernAdminAuthorizationResultHandler)))
        {
            return;
        }

        ServiceDescriptor? existingResultHandler = services.FirstOrDefault(
            static d => d.ServiceType == typeof(IAuthorizationMiddlewareResultHandler));

        services.AddSingleton<KernAdminAuthorizationResultHandler>(sp =>
        {
            IAuthorizationMiddlewareResultHandler? inner = existingResultHandler switch
            {
                { ImplementationInstance: IAuthorizationMiddlewareResultHandler instance } => instance,
                { ImplementationType: { } type } => ActivatorUtilities.CreateInstance(sp, type) as IAuthorizationMiddlewareResultHandler,
                { ImplementationFactory: { } factory } => factory(sp) as IAuthorizationMiddlewareResultHandler,
                _ => null,
            };

            return new KernAdminAuthorizationResultHandler(inner);
        });

        services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler>(
            static sp => sp.GetRequiredService<KernAdminAuthorizationResultHandler>()));
    }

    private static async Task<RazorComponentResult<AdminDashboardPage>> RenderDashboardAsync(
        HttpContext httpContext,
        KernAdminOptions options,
        KernAdminSnapshotService snapshotService,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        AdminDashboardSnapshot snapshot = await snapshotService.CaptureAsync(cancellationToken);
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(httpContext);
        KernUiContext uiContext = KernUiContext.FromHttpContext(httpContext);
        (string? flashKind, string? flashMessage) = ReadFlash(httpContext.Request.Query);

        httpContext.Response.Headers.CacheControl = "no-store";

        return new RazorComponentResult<AdminDashboardPage>(new
        {
            Snapshot = snapshot,
            RoutePrefix = options.RoutePrefix,
            EnableSafeActions = options.EnableSafeActions,
            UiContext = uiContext,
            AntiforgeryFieldName = tokens.FormFieldName,
            AntiforgeryToken = tokens.RequestToken ?? string.Empty,
            FlashKind = flashKind,
            FlashMessage = flashMessage,
        });
    }

    private static async Task<Ok<AdminDashboardSnapshot>> GetSnapshotAsync(
        HttpContext httpContext,
        KernAdminSnapshotService snapshotService,
        CancellationToken cancellationToken)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        AdminDashboardSnapshot snapshot = await snapshotService.CaptureAsync(cancellationToken);
        return TypedResults.Ok(snapshot);
    }

    private static async Task<IResult> RetryFailedJobAsync(
        HttpContext httpContext,
        KernAdminOptions options,
        IAntiforgery antiforgery,
        IOptions<AntiforgeryOptions> antiforgeryOptions,
        CancellationToken cancellationToken)
    {
        IResult? csrfFailure = await ValidateAntiforgeryAsync(httpContext, antiforgery);
        if (csrfFailure is not null)
        {
            return csrfFailure;
        }

        IQueueDriver? queueDriver = httpContext.RequestServices.GetService<IQueueDriver>();
        if (queueDriver is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Queue subsystem unavailable",
                detail: "No IQueueDriver is registered in this application.");
        }

        if (!httpContext.Request.HasFormContentType)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid form submission",
                detail: "Expected an application/x-www-form-urlencoded or multipart/form-data request.");
        }

        IFormCollection form = await httpContext.Request.ReadFormAsync(cancellationToken);
        string tokenField = antiforgeryOptions.Value.FormFieldName ?? "__RequestVerificationToken";
        IResult? unknownFieldError = RejectUnknownFormFields(form, tokenField, "jobId");
        if (unknownFieldError is not null)
        {
            return unknownFieldError;
        }

        long? jobId = null;
        if (form.TryGetValue("jobId", out Microsoft.Extensions.Primitives.StringValues jobIdValues))
        {
            string rawJobId = jobIdValues.ToString();
            if (jobIdValues.Count != 1
                || !long.TryParse(rawJobId, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedId)
                || parsedId <= 0)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid jobId",
                    detail: "jobId must be a positive integer when provided.");
            }

            jobId = parsedId;
        }

        int retried = await queueDriver.RetryFailedAsync(jobId, cancellationToken);
        await KernAdminControlActions.RecordAdminAuditAsync(
            httpContext,
            "admin.jobs.retry",
            resourceType: "job",
            resourceId: jobId?.ToString(CultureInfo.InvariantCulture) ?? "all",
            metadata: new Dictionary<string, string> { ["retried"] = retried.ToString(CultureInfo.InvariantCulture) },
            cancellationToken);
        string flash = retried > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{options.RoutePrefix}?notice=job-retried&count={retried}")
            : $"{options.RoutePrefix}?notice=job-missing";

        return Results.Redirect(flash, permanent: false, preserveMethod: false);
    }

    private static async Task<IResult> RevokeSessionAsync(
        HttpContext httpContext,
        KernAdminOptions options,
        IAntiforgery antiforgery,
        IOptions<AntiforgeryOptions> antiforgeryOptions,
        CancellationToken cancellationToken)
    {
        IResult? csrfFailure = await ValidateAntiforgeryAsync(httpContext, antiforgery);
        if (csrfFailure is not null)
        {
            return csrfFailure;
        }

        IKernSessionManager? sessionManager = httpContext.RequestServices.GetService<IKernSessionManager>();
        if (sessionManager is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Auth session subsystem unavailable",
                detail: "No IKernSessionManager is registered in this application.");
        }

        if (!httpContext.Request.HasFormContentType)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid form submission",
                detail: "Expected an application/x-www-form-urlencoded or multipart/form-data request.");
        }

        IFormCollection form = await httpContext.Request.ReadFormAsync(cancellationToken);
        string tokenField = antiforgeryOptions.Value.FormFieldName ?? "__RequestVerificationToken";
        IResult? unknownFieldError = RejectUnknownFormFields(form, tokenField, "sessionId");
        if (unknownFieldError is not null)
        {
            return unknownFieldError;
        }

        string rawSessionId = form["sessionId"].ToString();
        if (!Guid.TryParseExact(rawSessionId, "D", out Guid sessionId) || sessionId == Guid.Empty)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid sessionId",
                detail: "sessionId must be a valid non-empty GUID.");
        }

        bool revoked = await sessionManager.RevokeSessionAsync(sessionId, cancellationToken);
        await KernAdminControlActions.RecordAdminAuditAsync(
            httpContext,
            "admin.sessions.revoke",
            resourceType: "session",
            resourceId: sessionId.ToString("D", CultureInfo.InvariantCulture),
            metadata: new Dictionary<string, string> { ["revoked"] = revoked ? "true" : "false" },
            cancellationToken);
        string flash = revoked
            ? $"{options.RoutePrefix}?notice=session-revoked"
            : $"{options.RoutePrefix}?notice=session-missing";

        return Results.Redirect(flash, permanent: false, preserveMethod: false);
    }

    private static async Task<IResult?> ValidateAntiforgeryAsync(HttpContext httpContext, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid antiforgery token",
                detail: "A valid CSRF token is required for this admin action.");
        }
    }

    private static ProblemHttpResult? RejectUnknownFormFields(IFormCollection form, string allowedTokenField, string allowedValueField)
    {
        foreach (string key in form.Keys)
        {
            if (!string.Equals(key, allowedTokenField, StringComparison.Ordinal)
                && !string.Equals(key, allowedValueField, StringComparison.Ordinal))
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Unknown form field",
                    detail: $"Unexpected field '{key}' is not allowed on this admin action.");
            }
        }

        return null;
    }

    private static (string? Kind, string? Message) ReadFlash(IQueryCollection query)
    {
        if (!query.TryGetValue("notice", out Microsoft.Extensions.Primitives.StringValues noticeValues))
        {
            return (null, null);
        }

        string notice = noticeValues.ToString();
        return notice switch
        {
            "job-retried" => ("success", FormatRetriedMessage(query)),
            "job-missing" => ("warning", "No matching failed job was found to retry."),
            "job-forgotten" => ("success", FormatForgottenMessage(query)),
            "job-forget-missing" => ("warning", "No matching failed job was found to forget."),
            "session-revoked" => ("success", "Session revoked across active nodes."),
            "session-missing" => ("warning", "Session was already revoked or not found."),
            "maintenance-enabled" => ("warning", "Cluster-wide maintenance mode enabled."),
            "maintenance-disabled" => ("success", "Cluster-wide maintenance mode disabled."),
            "feature-updated" => ("success", "Feature flag updated across active nodes."),
            "feature-missing" => ("warning", "Feature flag was not found."),
            _ => (null, null),
        };
    }

    private static string FormatRetriedMessage(IQueryCollection query)
    {
        if (query.TryGetValue("count", out Microsoft.Extensions.Primitives.StringValues countValues)
            && int.TryParse(countValues.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            && count > 0)
        {
            return count == 1
                ? "Re-queued 1 failed job."
                : string.Create(CultureInfo.InvariantCulture, $"Re-queued {count} failed jobs.");
        }

        return "Re-queued failed jobs.";
    }

    private static string FormatForgottenMessage(IQueryCollection query)
    {
        if (query.TryGetValue("count", out Microsoft.Extensions.Primitives.StringValues countValues)
            && int.TryParse(countValues.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            && count > 0)
        {
            return count == 1
                ? "Forgotten 1 failed job."
                : string.Create(CultureInfo.InvariantCulture, $"Forgotten {count} failed jobs.");
        }

        return "Forgotten failed jobs.";
    }
}
