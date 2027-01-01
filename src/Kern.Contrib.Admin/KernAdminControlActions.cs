using System.Globalization;
using System.Security.Claims;
using Kern.Core.Audit;
using Kern.Core.Features;
using Kern.Core.Maintenance;
using Kern.Jobs;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kern.Contrib.Admin;

/// <summary>
/// Fail-closed, CSRF-protected, audit-logged operational control-plane actions for <c>Kern.Contrib.Admin</c>.
/// Never echoes or logs secrets, bypass tokens, or raw credentials (Rule 14).
/// </summary>
internal static class KernAdminControlActions
{
    public static async Task<IResult> ToggleMaintenanceAsync(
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

        IKernMaintenanceService? maintenance = httpContext.RequestServices.GetService<IKernMaintenanceService>();
        if (maintenance is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Maintenance subsystem unavailable",
                detail: "No IKernMaintenanceService is registered in this application.");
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
        IResult? unknownFieldError = RejectUnknownFields(
            form,
            tokenField,
            "mode",
            "retryAfterSeconds",
            "message",
            "pauseWorkers");
        if (unknownFieldError is not null)
        {
            return unknownFieldError;
        }

        string mode = form["mode"].ToString().Trim();
        if (string.Equals(mode, "up", StringComparison.OrdinalIgnoreCase))
        {
            await maintenance.DisableAsync(cancellationToken);
            await RecordAdminAuditAsync(
                httpContext,
                "admin.maintenance.disable",
                resourceType: "maintenance",
                resourceId: "cluster",
                metadata: null,
                cancellationToken);
            return Results.Redirect($"{options.RoutePrefix}?notice=maintenance-disabled", permanent: false, preserveMethod: false);
        }

        if (!string.Equals(mode, "down", StringComparison.OrdinalIgnoreCase))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid maintenance mode",
                detail: "Field 'mode' must be 'down' or 'up'.");
        }

        int retryAfterSeconds = KernMaintenanceValidation.DefaultRetryAfterSeconds;
        if (form.TryGetValue("retryAfterSeconds", out var retryValues) && !string.IsNullOrWhiteSpace(retryValues.ToString()))
        {
            if (!int.TryParse(retryValues.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out retryAfterSeconds)
                || retryAfterSeconds < KernMaintenanceValidation.MinRetryAfterSeconds
                || retryAfterSeconds > KernMaintenanceValidation.MaxRetryAfterSeconds)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid retryAfterSeconds",
                    detail: $"retryAfterSeconds must be between {KernMaintenanceValidation.MinRetryAfterSeconds} and {KernMaintenanceValidation.MaxRetryAfterSeconds}.");
            }
        }

        string? message = form.TryGetValue("message", out var msgValues) ? msgValues.ToString() : null;
        try
        {
            message = KernMaintenanceValidation.NormalizeAndValidateMessage(message);
        }
        catch (ArgumentException ex)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid maintenance message",
                detail: ex.Message);
        }

        bool pauseWorkers = form.TryGetValue("pauseWorkers", out var pauseValues)
            && string.Equals(pauseValues.ToString(), "true", StringComparison.OrdinalIgnoreCase);

        await maintenance.EnableAsync(
            new MaintenanceEnableRequest(retryAfterSeconds, message, BypassSecret: null, PauseQueueWorkers: pauseWorkers),
            cancellationToken);

        await RecordAdminAuditAsync(
            httpContext,
            "admin.maintenance.enable",
            resourceType: "maintenance",
            resourceId: "cluster",
            metadata: new Dictionary<string, string>
            {
                ["retryAfterSeconds"] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture),
                ["pauseWorkers"] = pauseWorkers ? "true" : "false",
            },
            cancellationToken);

        return Results.Redirect($"{options.RoutePrefix}?notice=maintenance-enabled", permanent: false, preserveMethod: false);
    }

    public static async Task<IResult> ToggleFeatureFlagAsync(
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

        IFeatureFlagStore? flagStore = httpContext.RequestServices.GetService<IFeatureFlagStore>();
        if (flagStore is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Feature flags subsystem unavailable",
                detail: "No IFeatureFlagStore is registered in this application.");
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
        IResult? unknownFieldError = RejectUnknownFields(form, tokenField, "flag", "enabled");
        if (unknownFieldError is not null)
        {
            return unknownFieldError;
        }

        string flagName = form["flag"].ToString().Trim();
        if (string.IsNullOrWhiteSpace(flagName) || flagName.Length > 128)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid flag name",
                detail: "Field 'flag' must be a non-empty feature flag name.");
        }

        string rawEnabled = form["enabled"].ToString().Trim();
        if (!bool.TryParse(rawEnabled, out bool enabled))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid enabled value",
                detail: "Field 'enabled' must be 'true' or 'false'.");
        }

        await flagStore.EnsureSchemaAsync(cancellationToken);
        FeatureFlagDefinition? existing = await flagStore.GetAsync(flagName, cancellationToken);
        if (existing is null)
        {
            return Results.Redirect($"{options.RoutePrefix}?notice=feature-missing", permanent: false, preserveMethod: false);
        }

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        FeatureFlagDefinition updated = existing with
        {
            Enabled = enabled,
            UpdatedAt = clock.GetUtcNow(),
        };
        await flagStore.SetAsync(updated, cancellationToken);

        await RecordAdminAuditAsync(
            httpContext,
            "admin.feature.toggle",
            resourceType: "feature_flag",
            resourceId: flagName,
            metadata: new Dictionary<string, string> { ["enabled"] = enabled ? "true" : "false" },
            cancellationToken);

        return Results.Redirect($"{options.RoutePrefix}?notice=feature-updated", permanent: false, preserveMethod: false);
    }

    public static async Task<IResult> ForgetFailedJobAsync(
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
        IResult? unknownFieldError = RejectUnknownFields(form, tokenField, "jobId");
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

        int forgotten = await queueDriver.ForgetFailedAsync(jobId, cancellationToken);
        await RecordAdminAuditAsync(
            httpContext,
            "admin.jobs.forget",
            resourceType: "job",
            resourceId: jobId?.ToString(CultureInfo.InvariantCulture) ?? "all",
            metadata: new Dictionary<string, string> { ["forgotten"] = forgotten.ToString(CultureInfo.InvariantCulture) },
            cancellationToken);

        string flash = forgotten > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{options.RoutePrefix}?notice=job-forgotten&count={forgotten}")
            : $"{options.RoutePrefix}?notice=job-forget-missing";

        return Results.Redirect(flash, permanent: false, preserveMethod: false);
    }

    public static async Task RecordAdminAuditAsync(
        HttpContext httpContext,
        string action,
        string? resourceType,
        string? resourceId,
        IReadOnlyDictionary<string, string>? metadata,
        CancellationToken cancellationToken)
    {
        IKernAuditLog? auditLog = httpContext.RequestServices.GetService<IKernAuditLog>();
        if (auditLog is null)
        {
            return;
        }

        string? actorId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.Identity?.Name;

        await auditLog.RecordAsync(
            new AuditEventInput
            {
                Action = action,
                ActorType = string.IsNullOrEmpty(actorId) ? AuditActorType.System : AuditActorType.User,
                Outcome = AuditOutcome.Success,
                ActorId = actorId,
                ResourceType = resourceType,
                ResourceId = resourceId,
                Metadata = metadata,
            },
            cancellationToken);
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

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult? RejectUnknownFields(IFormCollection form, params string[] allowedFields)
    {
        foreach (string key in form.Keys)
        {
            bool allowed = false;
            for (int i = 0; i < allowedFields.Length; i++)
            {
                if (string.Equals(key, allowedFields[i], StringComparison.Ordinal))
                {
                    allowed = true;
                    break;
                }
            }

            if (!allowed)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Unknown form field",
                    detail: $"Unexpected field '{key}' is not allowed on this admin action.");
            }
        }

        return null;
    }
}
