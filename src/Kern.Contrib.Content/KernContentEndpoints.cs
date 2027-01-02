using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kern.Contrib.Pages;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kern.Contrib.Content;

internal static class KernContentEndpoints
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> _subscribeFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "email",
    };

    private static readonly HashSet<string> _saveFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "collection", "slug", "title", "summary", "markdown", "blocksJson", "tags",
    };

    private static readonly HashSet<string> _publishFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "entryId",
    };

    private static readonly HashSet<string> _campaignFields = new(StringComparer.Ordinal)
    {
        "__RequestVerificationToken", "subject", "markdown",
    };

    public static IEndpointRouteBuilder MapKernContent(this IEndpointRouteBuilder endpoints, KernContentOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);

        string pub = options.RoutePrefix;
        endpoints.MapGet($"{pub}/{{collection}}", RenderCollectionAsync).WithName("KernContent.Collection");
        endpoints.MapGet($"{pub}/{{collection}}/feed.xml", RenderRssFeedAsync).WithName("KernContent.Rss");
        endpoints.MapGet($"{pub}/{{collection}}/atom.xml", RenderAtomFeedAsync).WithName("KernContent.Atom");
        endpoints.MapGet($"{pub}/{{collection}}/{{slug}}", RenderEntryAsync).WithName("KernContent.Entry");

        endpoints.MapPost($"{pub}/newsletter/subscribe", SubscribeActionAsync).WithName("KernContent.Subscribe");
        endpoints.MapGet($"{pub}/newsletter/confirm", ConfirmActionAsync).WithName("KernContent.Confirm");
        endpoints.MapGet($"{pub}/newsletter/unsubscribe", UnsubscribeActionAsync).WithName("KernContent.Unsubscribe");

        RouteGroupBuilder studio = endpoints.MapGroup(options.StudioRoutePrefix)
            .RequireAuthorization(options.AuthorizationPolicy!);

        studio.MapGet("", RenderStudioAsync).WithName("KernContent.Studio");
        studio.MapPost("/actions/save", SaveEntryActionAsync).WithName("KernContent.SaveAction");
        studio.MapPost("/actions/publish", PublishEntryActionAsync).WithName("KernContent.PublishAction");
        studio.MapPost("/actions/campaign", SendCampaignActionAsync).WithName("KernContent.CampaignAction");

        return endpoints;
    }

    private static async Task<IResult> RenderCollectionAsync(
        string collection,
        IContentStore store,
        KernContentOptions options,
        CancellationToken cancellationToken)
    {
        if (!PageSlugValidator.IsValidSlug(collection))
        {
            return Results.NotFound();
        }

        IReadOnlyList<ContentEntry> entries = await store.ListEntriesAsync(collection, ContentStatus.Published, 100, cancellationToken);
        HtmlEncoder encoder = HtmlEncoder.Default;
        StringBuilder html = new(1024);
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\" /><title>")
            .Append(encoder.Encode(options.SiteTitle))
            .Append(" - ")
            .Append(encoder.Encode(collection))
            .Append("</title><link rel=\"stylesheet\" href=\"/_kern/theme.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-ui.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-parts.css\" /><link rel=\"alternate\" type=\"application/rss+xml\" href=\"")
            .Append(encoder.Encode(options.RoutePrefix))
            .Append('/')
            .Append(Uri.EscapeDataString(collection))
            .Append("/feed.xml\" /></head><body><main class=\"content\"><h1>")
            .Append(encoder.Encode(collection))
            .Append("</h1><ul>");

        foreach (ContentEntry entry in entries)
        {
            html.Append("<li><a href=\"")
                .Append(encoder.Encode(options.RoutePrefix))
                .Append('/')
                .Append(Uri.EscapeDataString(collection))
                .Append('/')
                .Append(Uri.EscapeDataString(entry.Slug))
                .Append("\">")
                .Append(encoder.Encode(entry.Title))
                .Append("</a></li>");
        }

        html.Append("</ul></main></body></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> RenderEntryAsync(
        string collection,
        string slug,
        IContentStore store,
        KernBlockRegistry? blockRegistry,
        CancellationToken cancellationToken)
    {
        if (!PageSlugValidator.IsValidSlug(collection) || !PageSlugValidator.IsValidSlug(slug))
        {
            return Results.NotFound();
        }

        ContentEntry? entry = await store.GetEntryAsync(collection, slug, cancellationToken);
        if (entry is null || entry.Status != ContentStatus.Published)
        {
            return Results.NotFound();
        }

        HtmlEncoder encoder = HtmlEncoder.Default;
        StringBuilder html = new(1024);
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\" /><title>")
            .Append(encoder.Encode(entry.Title))
            .Append("</title><link rel=\"stylesheet\" href=\"/_kern/theme.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-ui.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-parts.css\" /></head><body><main class=\"content\"><article><h1>")
            .Append(encoder.Encode(entry.Title))
            .Append("</h1>")
            .Append(ContentMarkdownParser.RenderSafeHtml(entry.MarkdownBody));

        if (entry.Blocks.Count > 0 && blockRegistry is not null)
        {
            html.Append(blockRegistry.RenderBlocksHtml(entry.Blocks));
        }

        html.Append("</article></main></body></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> RenderRssFeedAsync(
        string collection,
        IContentStore store,
        KernContentOptions options,
        CancellationToken cancellationToken)
    {
        if (!PageSlugValidator.IsValidSlug(collection))
        {
            return Results.NotFound();
        }

        IReadOnlyList<ContentEntry> entries = await store.ListEntriesAsync(collection, ContentStatus.Published, 50, cancellationToken);
        string xml = ContentFeedBuilder.BuildRss2(options, collection, entries);
        return Results.Content(xml, "application/rss+xml; charset=utf-8");
    }

    private static async Task<IResult> RenderAtomFeedAsync(
        string collection,
        IContentStore store,
        KernContentOptions options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!PageSlugValidator.IsValidSlug(collection))
        {
            return Results.NotFound();
        }

        IReadOnlyList<ContentEntry> entries = await store.ListEntriesAsync(collection, ContentStatus.Published, 50, cancellationToken);
        string xml = ContentFeedBuilder.BuildAtom1(options, collection, entries, timeProvider.GetUtcNow());
        return Results.Content(xml, "application/atom+xml; charset=utf-8");
    }

    private static async Task<IResult> SubscribeActionAsync(
        HttpContext context,
        IKernNewsletterService newsletter,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _subscribeFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        string email = form["email"].ToString();
        try
        {
            _ = await newsletter.SubscribeAndSendConfirmAsync(email, cancellationToken);
            return Results.Accepted();
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> ConfirmActionAsync(
        string? token,
        IContentStore store,
        CancellationToken cancellationToken)
    {
        bool ok = !string.IsNullOrWhiteSpace(token) && await store.ConfirmSubscriptionAsync(token, cancellationToken);
        return ok
            ? Results.Content("<h1>Subscription confirmed</h1>", "text/html; charset=utf-8")
            : Results.NotFound();
    }

    private static async Task<IResult> UnsubscribeActionAsync(
        string? token,
        IContentStore store,
        CancellationToken cancellationToken)
    {
        bool ok = !string.IsNullOrWhiteSpace(token) && await store.UnsubscribeAsync(token, cancellationToken);
        return ok
            ? Results.Content("<h1>You have been unsubscribed</h1>", "text/html; charset=utf-8")
            : Results.NotFound();
    }

    private static async Task<IResult> RenderStudioAsync(
        HttpContext context,
        IContentStore store,
        KernContentOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(context);
        string csrf = HtmlEncoder.Default.Encode(tokens.RequestToken ?? string.Empty);
        IReadOnlyList<ContentEntry> entries = await store.ListEntriesAsync(limit: 100, cancellationToken: cancellationToken);
        IReadOnlyList<NewsletterSubscriber> subs = await store.ListSubscribersAsync(limit: 200, cancellationToken: cancellationToken);
        HtmlEncoder encoder = HtmlEncoder.Default;

        StringBuilder html = new(2048);
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\" /><title>")
            .Append(encoder.Encode(options.SiteTitle))
            .Append(" Studio</title><link rel=\"stylesheet\" href=\"/_kern/theme.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-ui.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-frame.css\" /><link rel=\"stylesheet\" href=\"/vendor/kern-ui/kern-parts.css\" /></head><body><main class=\"content\"><h1>")
            .Append(encoder.Encode(options.SiteTitle))
            .Append(" Studio</h1><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"")
            .Append(csrf)
            .Append("\" /><h2>Entries (")
            .Append(entries.Count)
            .Append(")</h2><ul>");

        foreach (ContentEntry e in entries)
        {
            html.Append("<li>")
                .Append(encoder.Encode(e.Collection))
                .Append('/')
                .Append(encoder.Encode(e.Slug))
                .Append(" — ")
                .Append(encoder.Encode(e.Title))
                .Append(" (")
                .Append(e.Status)
                .Append(")</li>");
        }

        html.Append("</ul><h2>Subscribers (")
            .Append(subs.Count)
            .Append(")</h2><ul>");

        foreach (NewsletterSubscriber s in subs)
        {
            // Rule 14: redact subscriber email addresses in studio HTML output.
            html.Append("<li>")
                .Append(encoder.Encode(ContentSecurity.RedactEmail(s.Email)))
                .Append(" (")
                .Append(s.Status)
                .Append(")</li>");
        }

        html.Append("</ul></main></body></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    private static async Task<IResult> SaveEntryActionAsync(
        HttpContext context,
        IContentStore store,
        KernContentOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _saveFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        string collection = form["collection"].ToString();
        string slug = form["slug"].ToString();
        string rawMarkdown = form["markdown"].ToString();
        ParsedMarkdownDocument parsed = ContentMarkdownParser.ParseFrontmatter(rawMarkdown);

        string title = !string.IsNullOrWhiteSpace(form["title"].ToString())
            ? form["title"].ToString()
            : parsed.Title ?? string.Empty;
        string? summary = !string.IsNullOrWhiteSpace(form["summary"].ToString())
            ? form["summary"].ToString()
            : parsed.Summary;
        string[] tags = !string.IsNullOrWhiteSpace(form["tags"].ToString())
            ? form["tags"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : parsed.Tags.ToArray();

        PageBlock[] blocks;
        try
        {
            string blocksJson = form["blocksJson"].ToString();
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
            ContentEntry saved = await store.SaveEntryAsync(
                new ContentUpsertInput(collection, slug, title, summary, parsed.Body, blocks, tags),
                cancellationToken);
            return Results.Redirect($"{options.StudioRoutePrefix}?notice=saved&slug={Uri.EscapeDataString(saved.Slug)}");
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> PublishEntryActionAsync(
        HttpContext context,
        IContentStore store,
        KernContentOptions options,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _publishFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        if (!Guid.TryParse(form["entryId"].ToString(), out Guid entryId))
        {
            return Results.Problem("Invalid entryId.", statusCode: StatusCodes.Status400BadRequest);
        }

        ContentEntry? published = await store.PublishEntryAsync(entryId, cancellationToken);
        return published is null
            ? Results.NotFound()
            : Results.Redirect($"{options.StudioRoutePrefix}?notice=published");
    }

    private static async Task<IResult> SendCampaignActionAsync(
        HttpContext context,
        IKernNewsletterService newsletter,
        IAntiforgery antiforgery,
        CancellationToken cancellationToken)
    {
        IResult? invalid = await ValidateFormAsync(context, antiforgery, _campaignFields, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
        string subject = form["subject"].ToString();
        string markdown = form["markdown"].ToString();
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(markdown))
        {
            return Results.Problem("Subject and markdown body are required.", statusCode: StatusCodes.Status400BadRequest);
        }

        NewsletterCampaignResult result = await newsletter.SendCampaignAsync(subject, markdown, cancellationToken);
        return Results.Ok(result);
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
