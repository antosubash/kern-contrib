using System.Text.Json.Serialization;

namespace Kern.Contrib.Pages;

[JsonConverter(typeof(JsonStringEnumConverter<PageStatus>))]
public enum PageStatus
{
    Draft = 0,
    Published = 1,
}

public sealed record PageBlock(
    string Id,
    string Type,
    IReadOnlyDictionary<string, string> Props);

public sealed record PageRecord(
    Guid Id,
    string Slug,
    string Title,
    string? Description,
    PageStatus Status,
    IReadOnlyList<PageBlock> Blocks,
    int Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt);

public sealed record PageRevision(
    Guid PageId,
    int Revision,
    string Title,
    IReadOnlyList<PageBlock> Blocks,
    DateTimeOffset SavedAt,
    string? SavedBy);

public sealed record PageUpsertInput(
    string Slug,
    string Title,
    string? Description,
    IReadOnlyList<PageBlock> Blocks,
    string? SavedBy = null);

public static class PageSlugValidator
{
    public const int MaxSlugLength = 120;
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 500;

    public static bool IsValidSlug(string? slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > MaxSlugLength)
        {
            return false;
        }

        if (slug[0] == '-' || slug[^1] == '-')
        {
            return false;
        }

        bool prevHyphen = false;
        foreach (char c in slug)
        {
            bool isLowerAlpha = c is >= 'a' and <= 'z';
            bool isDigit = c is >= '0' and <= '9';
            if (isLowerAlpha || isDigit)
            {
                prevHyphen = false;
                continue;
            }

            if (c == '-' && !prevHyphen)
            {
                prevHyphen = true;
                continue;
            }

            return false;
        }

        return true;
    }

    public static bool IsSafeHref(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        if (trimmed.StartsWith('/', StringComparison.Ordinal) && !trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed)
            && (string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));
    }
}
