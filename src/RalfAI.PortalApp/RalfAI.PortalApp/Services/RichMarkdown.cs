using Ganss.Xss;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
namespace RalfAI.PortalApp.Services;
public sealed class RichMarkdown
{
    private readonly MarkdownPipeline pipeline=new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    /// <summary>
    /// Renders sanitized HTML. With a <paramref name="conversationId"/>, relative image paths written by the model
    /// (e.g. <c>![x](picard.png)</c>) point to the conversation's workspace through the inline download endpoint.
    /// </summary>
    public string Render(string text, Guid? conversationId = null)
    {
        var document=Markdown.Parse(text,pipeline);
        if(conversationId is { } id)
            foreach(var link in document.Descendants<LinkInline>())
                if(link.IsImage && WorkspacePath(link.Url) is { } path)
                    link.Url=$"/download/{id}?path={Uri.EscapeDataString(path)}&inline=true";
        var sanitizer=new HtmlSanitizer(); sanitizer.AllowedSchemes.Clear(); sanitizer.AllowedSchemes.Add("https"); sanitizer.AllowedSchemes.Add("http"); sanitizer.AllowedSchemes.Add("mailto");
        return sanitizer.Sanitize(Markdown.ToHtml(document,pipeline));
    }

    /// <summary>The workspace-relative path of an image URL, or null when it is absolute (http:, data:, //host, /root).</summary>
    private static string? WorkspacePath(string? url)
    {
        if(string.IsNullOrWhiteSpace(url) || url.StartsWith('/') || url.StartsWith('\\') || url.Contains(':')) return null;
        var path=Uri.UnescapeDataString(url.Split('?','#')[0]).Replace('\\','/');
        while(path.StartsWith("./")) path=path[2..];
        return path.Length==0?null:path;
    }
}
