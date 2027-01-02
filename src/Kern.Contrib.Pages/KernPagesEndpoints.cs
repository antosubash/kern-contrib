using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kern.Contrib.Pages;

internal static class KernPagesEndpoints
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> _saveFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "slug", "title", "description", "blocksJson",
    };

    private static readonly HashSet<string> _reorderFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "pageId", "blockIds",
    };

    private static readonly HashSet<string> _publishFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "pageId", "publish",
    };

    private static readonly HashSet<string> _deleteFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "pageId",
    };

    public static IEndpointRouteBuilder MapKernPages(this IEndpointRouteBuilder endpoints, KernPagesOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);

        endpoints.MapGet($"{options.RoutePrefix}/{{slug}}", RenderPublishedPageAsync)
            .WithName("KernPages.PublicPage");

        RouteGroupBuilder studio = endpoints.MapGroup(options.StudioRoutePrefix)
            .RequireAuthorization(options.AuthorizationPolicy!);

        studio.MapGet("", RenderStudioAsync).WithName("KernPages.Studio");
        studio.MapGet("/api/pages", ListPagesApiAsync).WithName("KernPages.ListApi");
        studio.MapPost("/actions/save", SavePageActionAsync).WithName("KernPages.SaveAction");
        studio.MapPost("/actions/reorder", ReorderBlocksActionAsync).WithName("KernPages.ReorderAction");
        studio.MapPost("/actions/publish", PublishActionAsync).WithName("KernPages.PublishAction");
        studio.MapPost("/actions/delete", DeleteActionAsync).WithName("KernPages.DeleteAction");

        return endpoints;
    }

    private static async Task<IResult> RenderPublishedPageAsync(
        string slug,
        IPageStore store,
        KernBlockRegistry registry,
        CancellationToken cancellationToken)
    {
        if (!PageSlugValidator.IsValidSlug(slug))
        {
            return Results.NotFound();
        }

        PageRecord? page = await store.GetBySlugAsync(slug, cancellationToken);
        if (page is null || page.Status != PageStatus.Published)
        {
            return Results.NotFound();
        }

        HtmlEncoder encoder = HtmlEncoder.Default;
        StringBuilder html = new(1024);
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\" /><title>")
            .Append(encoder.Encode(page.Title))
            .Append("</title>");
        if (!string.IsNullOrWhiteSpace(page.Description))
        {
            html.Append("<meta name=\"description\" content=\"")
                .Append(encoder.Encode(page.Description))
                .Append("\" />");
        }

        html.Append("<link rel=\"stylesheet\" href=\"/_kern/theme.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-ui.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-parts.css\" /><link rel=\"stylesheet\" href=\"")
            .Append(KernPagesOptions.StylesheetPath)
            .Append("\" /></head><body><main class=\"kern-page-shell\">")
            .Append(registry.RenderBlocksHtml(page.Blocks))
            .Append("</main></body></html>");

        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> RenderStudioAsync(
        HttpContext context,
        IPageStore store,
        KernPagesOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(context);
        string csrf = HtmlEncoder.Default.Encode(tokens.RequestToken ?? string.Empty);
        IReadOnlyList<PageRecord> pages = await store.ListAsync(limit: 100, cancellationToken: cancellationToken);
        HtmlEncoder encoder = HtmlEncoder.Default;
        string prefix = encoder.Encode(options.StudioRoutePrefix);

        StringBuilder html = new(2048);
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\" /><title>")
            .Append(encoder.Encode(options.Title))
            .Append("</title><link rel=\"stylesheet\" href=\"/_kern/theme.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-ui.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-frame.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-parts.css\" /><link rel=\"stylesheet\" href=\"")
            .Append(KernPagesOptions.StylesheetPath)
            .Append("\" /></head><body><main class=\"content kern-page-shell\"><h1>")
            .Append(encoder.Encode(options.Title))
            .Append("</h1><section class=\"kern-studio-pages\"><ul class=\"kern-studio-list\">");

        foreach (PageRecord page in pages)
        {
            html.Append("<li class=\"kern-studio-block-item\"><span><strong>")
                .Append(encoder.Encode(page.Title))
                .Append("</strong> (<code>")
                .Append(encoder.Encode(page.Slug))
                .Append("</code>) — ")
                .Append(page.Status == PageStatus.Published ? "Published" : "Draft")
                .Append(" (rev ")
                .Append(page.Revision)
                .Append(")</span><form method=\"post\" action=\"")
                .Append(prefix)
                .Append("/actions/publish\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"")
                .Append(csrf)
                .Append("\" /><input type=\"hidden\" name=\"pageId\" value=\"")
                .Append(page.Id)
                .Append("\" /><input type=\"hidden\" name=\"publish\" value=\"")
                .Append(page.Status == PageStatus.Published ? "false" : "true")
                .Append("\" /><button type=\"submit\">")
                .Append(page.Status == PageStatus.Published ? "Unpublish" : "Publish")
                .Append("</button></form></li>");
        }

        html.Append("</ul></section><script src=\"")
            .Append(KernPagesOptions.ScriptPath)
            .Append("\" defer></script></main></body></html>");

        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> ListPagesApiAsync(
        IPageStore store,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<PageRecord> pages = await store.ListAsync(limit: 200, cancellationToken: cancellationToken);
        return Results.Ok(pages);
    }

    private static async Task<IResult> SavePageActionAsync(
        HttpContext context,
        IPageStore store,
        KernPagesOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _saveFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        string slug = form["slug"].ToString();
        string title = form["title"].ToString();
        string? description = form.TryGetValue("description", out Microsoft.Extensions.Primitives.StringValues descVal)
            ? descVal.ToString()
            : null;
        string blocksJson = form["blocksJson"].ToString();

        PageBlock[] blocks;
        try
        {
            blocks = string.IsNullOrWhiteSpace(blocksJson)
                ? []
                : JsonSerializer.Deserialize<PageBlock[]>(blocksJson, _jsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return Results.Problem("Invalid blocksJson payload.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            PageRecord saved = await store.SaveDraftAsync(
                new PageUpsertInput(slug, title, description, blocks, context.User.Identity?.Name),
                cancellationToken);
            return Results.Redirect($"{options.StudioRoutePrefix}?notice=saved&slug={Uri.EscapeDataString(saved.Slug)}");
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> ReorderBlocksActionAsync(
        HttpContext context,
        IPageStore store,
        KernPagesOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _reorderFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        if (!Guid.TryParse(form["pageId"].ToString(), out Guid pageId))
        {
            return Results.Problem("Invalid pageId.", statusCode: StatusCodes.Status400BadRequest);
        }

        string[] blockIds = form["blockIds"].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        try
        {
            PageRecord? updated = await store.ReorderBlocksAsync(pageId, blockIds, context.User.Identity?.Name, cancellationToken);
            return updated is null
                ? Results.NotFound()
                : Results.Redirect($"{options.StudioRoutePrefix}?notice=reordered&slug={Uri.EscapeDataString(updated.Slug)}");
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> PublishActionAsync(
        HttpContext context,
        IPageStore store,
        KernPagesOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _publishFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        if (!Guid.TryParse(form["pageId"].ToString(), out Guid pageId)
            || !bool.TryParse(form["publish"].ToString(), out bool publish))
        {
            return Results.Problem("Invalid pageId or publish flag.", statusCode: StatusCodes.Status400BadRequest);
        }

        PageRecord? updated = publish
            ? await store.PublishAsync(pageId, cancellationToken)
            : await store.UnpublishAsync(pageId, cancellationToken);

        return updated is null
            ? Results.NotFound()
            : Results.Redirect($"{options.StudioRoutePrefix}?notice={(publish ? "published" : "unpublished")}");
    }

    private static async Task<IResult> DeleteActionAsync(
        HttpContext context,
        IPageStore store,
        KernPagesOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _deleteFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        if (!Guid.TryParse(form["pageId"].ToString(), out Guid pageId))
        {
            return Results.Problem("Invalid pageId.", statusCode: StatusCodes.Status400BadRequest);
        }

        bool deleted = await store.DeleteAsync(pageId, cancellationToken);
        return deleted
            ? Results.Redirect($"{options.StudioRoutePrefix}?notice=deleted")
            : Results.NotFound();
    }

    private static async Task<IResult?> ValidateFormAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        HashSet<string> allowedFields,
        CancellationToken cancellationToken)
    {
        if (!context.Request.HasFormContentType)
        {
            return Results.Problem("Expected application/x-www-form-urlencoded form body.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem("Missing or invalid antiforgery token.", statusCode: StatusCodes.Status400BadRequest);
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        foreach (string key in form.Keys)
        {
            if (!allowedFields.Contains(key))
            {
                return Results.Problem($"Unknown form field '{key}'.", statusCode: StatusCodes.Status400BadRequest);
            }
        }

        return null;
    }
}
