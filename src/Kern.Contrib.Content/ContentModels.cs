using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Kern.Contrib.Pages;

namespace Kern.Contrib.Content;

[JsonConverter(typeof(JsonStringEnumConverter<ContentStatus>))]
public enum ContentStatus
{
    Draft = 0,
    Published = 1,
}

[JsonConverter(typeof(JsonStringEnumConverter<NewsletterSubscriberStatus>))]
public enum NewsletterSubscriberStatus
{
    Pending = 0,
    Confirmed = 1,
    Unsubscribed = 2,
}

public sealed record ContentCollectionConfig(string Slug, string Name, string? Description = null);

public sealed record ContentEntry(
    Guid Id,
    string Collection,
    string Slug,
    string Title,
    string? Summary,
    string MarkdownBody,
    IReadOnlyList<PageBlock> Blocks,
    IReadOnlyList<string> Tags,
    ContentStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt);

public sealed record ContentUpsertInput(
    string Collection,
    string Slug,
    string Title,
    string? Summary,
    string MarkdownBody,
    IReadOnlyList<PageBlock> Blocks,
    IReadOnlyList<string> Tags);

public sealed record NewsletterSubscriber(
    Guid Id,
    string Email,
    NewsletterSubscriberStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? UnsubscribedAt);

public sealed record NewsletterSubscribeResult(
    NewsletterSubscriber Subscriber,
    string ConfirmToken,
    string UnsubscribeToken);

public sealed record NewsletterCampaignResult(int SentCount, int SkippedCount);

public sealed record ParsedMarkdownDocument(
    string? Title,
    string? Summary,
    IReadOnlyList<string> Tags,
    string Body);

public static partial class ContentMarkdownParser
{
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex CodeRegex();

    public static ParsedMarkdownDocument ParseFrontmatter(string rawMarkdown)
    {
        ArgumentNullException.ThrowIfNull(rawMarkdown);
        string normalized = rawMarkdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return new ParsedMarkdownDocument(null, null, [], normalized);
        }

        int closing = normalized.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (closing < 0)
        {
            return new ParsedMarkdownDocument(null, null, [], normalized);
        }

        string header = normalized[4..closing];
        string body = normalized[(closing + 5)..].TrimStart('\n');
        string? title = null;
        string? summary = null;
        List<string> tags = [];

        foreach (string line in header.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            string key = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim().Trim('"', '\'');
            if (string.Equals(key, "title", StringComparison.OrdinalIgnoreCase))
            {
                title = value;
            }
            else if (string.Equals(key, "summary", StringComparison.OrdinalIgnoreCase))
            {
                summary = value;
            }
            else if (string.Equals(key, "tags", StringComparison.OrdinalIgnoreCase))
            {
                tags.AddRange(value.Trim('[', ']')
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(static t => t.Trim('"', '\''))
                    .Where(static t => !string.IsNullOrWhiteSpace(t)));
            }
        }

        return new ParsedMarkdownDocument(title, summary, tags, body);
    }

    public static string RenderSafeHtml(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        HtmlEncoder encoder = HtmlEncoder.Default;
        StringBuilder html = new(markdown.Length * 2);
        string normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);

        foreach (string rawLine in normalized.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                html.Append("<h3>").Append(RenderInline(line[4..], encoder)).Append("</h3>");
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                html.Append("<h2>").Append(RenderInline(line[3..], encoder)).Append("</h2>");
            }
            else if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                html.Append("<h1>").Append(RenderInline(line[2..], encoder)).Append("</h1>");
            }
            else
            {
                html.Append("<p>").Append(RenderInline(line, encoder)).Append("</p>");
            }
        }

        return html.ToString();
    }

    private static string RenderInline(string text, HtmlEncoder encoder)
    {
        string encoded = encoder.Encode(text);
        encoded = CodeRegex().Replace(encoded, "<code>$1</code>");
        encoded = BoldRegex().Replace(encoded, "<strong>$1</strong>");
        encoded = LinkRegex().Replace(encoded, static m =>
        {
            string label = m.Groups[1].Value;
            string href = m.Groups[2].Value;
            return PageSlugValidator.IsSafeHref(href)
                ? $"<a href=\"{href}\">{label}</a>"
                : label;
        });
        return encoded;
    }
}

public static class ContentSecurity
{
    public static string HashToken(string rawToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawToken);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexStringLower(hash);
    }

    public static string GenerateToken()
        => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string RedactEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return "***";
        }

        int at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == email.Length - 1)
        {
            return "***";
        }

        return $"{email[0]}***{email[at..]}";
    }

    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254)
        {
            return false;
        }

        string trimmed = email.Trim();
        int at = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != trimmed.LastIndexOf('@', StringComparison.Ordinal) || at >= trimmed.Length - 3)
        {
            return false;
        }

        return trimmed[(at + 1)..].Contains('.', StringComparison.Ordinal)
            && !trimmed.Any(char.IsWhiteSpace);
    }
}
