using System.Globalization;
using System.Xml.Linq;
using Kern.Mail;

namespace Kern.Contrib.Content;

public static class ContentFeedBuilder
{
    private static readonly XNamespace _atomNs = "http://www.w3.org/2005/Atom";

    public static string BuildRss2(
        KernContentOptions options,
        string collectionSlug,
        IReadOnlyList<ContentEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(entries);

        string baseUrl = options.SiteBaseUri.ToString().TrimEnd('/');
        string collectionUrl = $"{baseUrl}{options.RoutePrefix}/{Uri.EscapeDataString(collectionSlug)}";

        XElement channel = new("channel",
            new XElement("title", $"{options.SiteTitle} - {collectionSlug}"),
            new XElement("link", collectionUrl),
            new XElement("description", $"{options.SiteTitle} ({collectionSlug})"));

        foreach (ContentEntry entry in entries)
        {
            string itemUrl = $"{collectionUrl}/{Uri.EscapeDataString(entry.Slug)}";
            DateTimeOffset pubDate = entry.PublishedAt ?? entry.UpdatedAt;
            channel.Add(new XElement("item",
                new XElement("title", entry.Title),
                new XElement("link", itemUrl),
                new XElement("guid", itemUrl),
                new XElement("pubDate", pubDate.ToString("R", CultureInfo.InvariantCulture)),
                new XElement("description", entry.Summary ?? entry.Title)));
        }

        XDocument doc = new(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("rss", new XAttribute("version", "2.0"), channel));
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    public static string BuildAtom1(
        KernContentOptions options,
        string collectionSlug,
        IReadOnlyList<ContentEntry> entries,
        DateTimeOffset fallbackUpdated)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(entries);

        string baseUrl = options.SiteBaseUri.ToString().TrimEnd('/');
        string collectionUrl = $"{baseUrl}{options.RoutePrefix}/{Uri.EscapeDataString(collectionSlug)}";
        DateTimeOffset latest = entries.Count > 0
            ? entries.Max(static e => e.PublishedAt ?? e.UpdatedAt)
            : fallbackUpdated;

        XElement feed = new(_atomNs + "feed",
            new XElement(_atomNs + "id", collectionUrl),
            new XElement(_atomNs + "title", $"{options.SiteTitle} - {collectionSlug}"),
            new XElement(_atomNs + "updated", latest.ToString("O", CultureInfo.InvariantCulture)),
            new XElement(_atomNs + "link", new XAttribute("href", collectionUrl)));

        foreach (ContentEntry entry in entries)
        {
            string itemUrl = $"{collectionUrl}/{Uri.EscapeDataString(entry.Slug)}";
            DateTimeOffset updated = entry.PublishedAt ?? entry.UpdatedAt;
            feed.Add(new XElement(_atomNs + "entry",
                new XElement(_atomNs + "id", itemUrl),
                new XElement(_atomNs + "title", entry.Title),
                new XElement(_atomNs + "updated", updated.ToString("O", CultureInfo.InvariantCulture)),
                new XElement(_atomNs + "link", new XAttribute("href", itemUrl)),
                new XElement(_atomNs + "summary", entry.Summary ?? entry.Title)));
        }

        XDocument doc = new(new XDeclaration("1.0", "utf-8", null), feed);
        return doc.ToString(SaveOptions.DisableFormatting);
    }
}

public interface IKernNewsletterService
{
    Task<NewsletterSubscribeResult> SubscribeAndSendConfirmAsync(string email, CancellationToken cancellationToken = default);

    Task<NewsletterCampaignResult> SendCampaignAsync(string subject, string markdownBody, CancellationToken cancellationToken = default);
}

public sealed class KernNewsletterService(
    IContentStore store,
    KernContentOptions options,
    IKernMailer? mailer = null) : IKernNewsletterService
{
    public async Task<NewsletterSubscribeResult> SubscribeAndSendConfirmAsync(string email, CancellationToken cancellationToken = default)
    {
        NewsletterSubscribeResult result = await store.SubscribeAsync(email, cancellationToken);
        if (mailer is not null && result.Subscriber.Status == NewsletterSubscriberStatus.Pending)
        {
            string baseUrl = options.SiteBaseUri.ToString().TrimEnd('/');
            string confirmUrl = $"{baseUrl}{options.RoutePrefix}/newsletter/confirm?token={Uri.EscapeDataString(result.ConfirmToken)}";
            await mailer.SendAsync(new KernMailMessage
            {
                To = [new KernMailAddress(result.Subscriber.Email)],
                Subject = $"Confirm your subscription to {options.SiteTitle}",
                TextBody = $"Confirm your subscription: {confirmUrl}",
                HtmlBody = $"<p>Confirm your subscription to {System.Text.Encodings.Web.HtmlEncoder.Default.Encode(options.SiteTitle)}:</p><p><a href=\"{confirmUrl}\">Confirm subscription</a></p>",
            }, cancellationToken: cancellationToken);
        }

        return result;
    }

    public async Task<NewsletterCampaignResult> SendCampaignAsync(string subject, string markdownBody, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(markdownBody);

        IReadOnlyList<NewsletterSubscriber> confirmed = await store.ListSubscribersAsync(
            NewsletterSubscriberStatus.Confirmed,
            limit: 5000,
            cancellationToken: cancellationToken);

        if (mailer is null)
        {
            return new NewsletterCampaignResult(0, confirmed.Count);
        }

        string htmlBody = ContentMarkdownParser.RenderSafeHtml(markdownBody);
        int sent = 0;
        foreach (NewsletterSubscriber sub in confirmed)
        {
            await mailer.SendAsync(new KernMailMessage
            {
                To = [new KernMailAddress(sub.Email)],
                Subject = subject.Trim(),
                TextBody = markdownBody,
                HtmlBody = htmlBody,
            }, cancellationToken: cancellationToken);
            sent++;
        }

        return new NewsletterCampaignResult(sent, 0);
    }
}
