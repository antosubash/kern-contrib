using System.Text;
using System.Text.Encodings.Web;

namespace Kern.Contrib.Pages;

public interface IPageBlockRenderer
{
    string BlockType { get; }

    string Label { get; }

    IReadOnlyList<string> AllowedPropKeys { get; }

    void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder);
}

public sealed class KernBlockRegistry
{
    private readonly Dictionary<string, IPageBlockRenderer> _renderers = new(StringComparer.Ordinal);
    private readonly int _maxBlocksPerPage;
    private readonly int _maxPropValueLength;

    public KernBlockRegistry(KernPagesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _maxBlocksPerPage = options.MaxBlocksPerPage;
        _maxPropValueLength = options.MaxPropValueLength;

        Register(new HeroBlockRenderer());
        Register(new TextBlockRenderer());
        Register(new CalloutBlockRenderer());
        Register(new ImageBlockRenderer());
        Register(new CtaBlockRenderer());
        Register(new DividerBlockRenderer());

        foreach (IPageBlockRenderer custom in options.CustomBlocks)
        {
            Register(custom);
        }
    }

    public IReadOnlyCollection<IPageBlockRenderer> All => _renderers.Values;

    public bool TryGetRenderer(string blockType, out IPageBlockRenderer renderer)
        => _renderers.TryGetValue(blockType, out renderer!);

    public void ValidateBlocks(IReadOnlyList<PageBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count > _maxBlocksPerPage)
        {
            throw new ArgumentException($"Page cannot exceed {_maxBlocksPerPage} blocks.", nameof(blocks));
        }

        HashSet<string> seenIds = new(StringComparer.Ordinal);
        foreach (PageBlock block in blocks)
        {
            if (string.IsNullOrWhiteSpace(block.Id) || block.Id.Length > 64)
            {
                throw new ArgumentException("Every block must have a non-empty Id (<= 64 chars).", nameof(blocks));
            }

            if (!seenIds.Add(block.Id))
            {
                throw new ArgumentException($"Duplicate block Id '{block.Id}'.", nameof(blocks));
            }

            if (!_renderers.TryGetValue(block.Type, out IPageBlockRenderer? renderer))
            {
                throw new ArgumentException($"Unknown block type '{block.Type}'.", nameof(blocks));
            }

            foreach (KeyValuePair<string, string> prop in block.Props)
            {
                if (!renderer.AllowedPropKeys.Contains(prop.Key, StringComparer.Ordinal))
                {
                    throw new ArgumentException(
                        $"Unknown property '{prop.Key}' on block type '{block.Type}'.",
                        nameof(blocks));
                }

                if (prop.Value.Length > _maxPropValueLength)
                {
                    throw new ArgumentException(
                        $"Property '{prop.Key}' exceeds max length {_maxPropValueLength}.",
                        nameof(blocks));
                }

                if ((string.Equals(prop.Key, "href", StringComparison.Ordinal)
                        || string.Equals(prop.Key, "src", StringComparison.Ordinal))
                    && !string.IsNullOrEmpty(prop.Value)
                    && !PageSlugValidator.IsSafeHref(prop.Value))
                {
                    throw new ArgumentException(
                        $"Unsafe URL in property '{prop.Key}' on block '{block.Id}'.",
                        nameof(blocks));
                }
            }
        }
    }

    public string RenderBlocksHtml(IReadOnlyList<PageBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        StringBuilder html = new(blocks.Count * 160);
        HtmlEncoder encoder = HtmlEncoder.Default;

        foreach (PageBlock block in blocks)
        {
            if (_renderers.TryGetValue(block.Type, out IPageBlockRenderer? renderer))
            {
                renderer.Render(block, html, encoder);
            }
        }

        return html.ToString();
    }

    private void Register(IPageBlockRenderer renderer)
    {
        _renderers[renderer.BlockType] = renderer;
    }

    private sealed class HeroBlockRenderer : IPageBlockRenderer
    {
        public string BlockType => "hero";
        public string Label => "Hero";
        public IReadOnlyList<string> AllowedPropKeys { get; } = ["heading", "subheading"];

        public void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder)
        {
            block.Props.TryGetValue("heading", out string? heading);
            block.Props.TryGetValue("subheading", out string? subheading);
            html.Append("<section class=\"kern-block kern-block-hero\"><h1>")
                .Append(encoder.Encode(heading ?? string.Empty))
                .Append("</h1>");
            if (!string.IsNullOrWhiteSpace(subheading))
            {
                html.Append("<p>").Append(encoder.Encode(subheading)).Append("</p>");
            }

            html.Append("</section>");
        }
    }

    private sealed class TextBlockRenderer : IPageBlockRenderer
    {
        public string BlockType => "text";
        public string Label => "Text";
        public IReadOnlyList<string> AllowedPropKeys { get; } = ["body"];

        public void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder)
        {
            block.Props.TryGetValue("body", out string? body);
            html.Append("<div class=\"kern-block kern-block-text\"><p>")
                .Append(encoder.Encode(body ?? string.Empty))
                .Append("</p></div>");
        }
    }

    private sealed class CalloutBlockRenderer : IPageBlockRenderer
    {
        public string BlockType => "callout";
        public string Label => "Callout";
        public IReadOnlyList<string> AllowedPropKeys { get; } = ["title", "body"];

        public void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder)
        {
            block.Props.TryGetValue("title", out string? title);
            block.Props.TryGetValue("body", out string? body);
            html.Append("<aside class=\"kern-block kern-block-callout\">");
            if (!string.IsNullOrWhiteSpace(title))
            {
                html.Append("<strong>").Append(encoder.Encode(title)).Append("</strong>");
            }

            html.Append("<p>").Append(encoder.Encode(body ?? string.Empty)).Append("</p></aside>");
        }
    }

    private sealed class ImageBlockRenderer : IPageBlockRenderer
    {
        public string BlockType => "image";
        public string Label => "Image";
        public IReadOnlyList<string> AllowedPropKeys { get; } = ["src", "alt"];

        public void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder)
        {
            block.Props.TryGetValue("src", out string? src);
            block.Props.TryGetValue("alt", out string? alt);
            if (!PageSlugValidator.IsSafeHref(src))
            {
                return;
            }

            html.Append("<figure class=\"kern-block kern-block-image\"><img src=\"")
                .Append(encoder.Encode(src!.Trim()))
                .Append("\" alt=\"")
                .Append(encoder.Encode(alt ?? string.Empty))
                .Append("\" loading=\"lazy\" /></figure>");
        }
    }

    private sealed class CtaBlockRenderer : IPageBlockRenderer
    {
        public string BlockType => "cta";
        public string Label => "Call to Action";
        public IReadOnlyList<string> AllowedPropKeys { get; } = ["label", "href"];

        public void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder)
        {
            block.Props.TryGetValue("label", out string? label);
            block.Props.TryGetValue("href", out string? href);
            if (!PageSlugValidator.IsSafeHref(href))
            {
                return;
            }

            html.Append("<div class=\"kern-block\"><a class=\"kern-block-cta\" href=\"")
                .Append(encoder.Encode(href!.Trim()))
                .Append("\">")
                .Append(encoder.Encode(label ?? "Learn more"))
                .Append("</a></div>");
        }
    }

    private sealed class DividerBlockRenderer : IPageBlockRenderer
    {
        public string BlockType => "divider";
        public string Label => "Divider";
        public IReadOnlyList<string> AllowedPropKeys { get; } = [];

        public void Render(PageBlock block, StringBuilder html, HtmlEncoder encoder)
        {
            html.Append("<hr class=\"kern-block kern-block-divider\" />");
        }
    }
}
