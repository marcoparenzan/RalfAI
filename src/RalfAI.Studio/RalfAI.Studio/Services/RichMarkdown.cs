using Ganss.Xss;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace RalfAI.Studio.Services;

/// <summary>Markdown to sanitized HTML. Images the model names relative to the session's folder are embedded as data URIs.</summary>
public static class RichMarkdown
{
    private const long MaxInlineImageBytes = 5 * 1024 * 1024;
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    public static string Render(string text, string? folder = null)
    {
        var document = Markdown.Parse(text, Pipeline);
        if (folder is not null)
            foreach (var link in document.Descendants<LinkInline>())
                if (link.IsImage && InlineImage(folder, link.Url) is { } uri)
                    link.Url = uri;

        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Clear();
        foreach (var scheme in new[] { "https", "http", "mailto", "data" }) sanitizer.AllowedSchemes.Add(scheme);
        return sanitizer.Sanitize(Markdown.ToHtml(document, Pipeline));
    }

    /// <summary>A data URI for an image inside <paramref name="folder"/>; null for anything else (absolute URLs, other folders, big or missing files).</summary>
    public static string? InlineImage(string folder, string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('/') || url.StartsWith('\\') || url.Contains(':')) return null;
        var relative = Uri.UnescapeDataString(url.Split('?', '#')[0]).Replace('/', Path.DirectorySeparatorChar);
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        var mime = Path.GetExtension(full).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            _ => null
        };
        if (mime is null || new FileInfo(full).Length > MaxInlineImageBytes) return null;
        return $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(full))}";
    }
}
