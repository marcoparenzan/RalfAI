using System.Net;
using System.Text;

namespace RalfAI.NotebookCheck;

public sealed record GalleryImage(string Name, byte[] Content);

/// <summary>Standalone offline gallery. No script, remote assets or filesystem paths in the HTML.</summary>
public static class ImageGallery
{
    public static string Render(IEnumerable<GalleryImage> images)
    {
        var cards = new StringBuilder();
        var count = 0;
        foreach (var image in images.OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            var mime = Path.GetExtension(image.Name).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => null
            };
            if (mime is null) continue;
            var name = WebUtility.HtmlEncode(image.Name);
            cards.Append($"<figure><img loading=\"lazy\" alt=\"{name}\" src=\"data:{mime};base64,{Convert.ToBase64String(image.Content)}\"><figcaption>{name} · {image.Content.Length:N0} byte</figcaption></figure>\n");
            count++;
        }
        return $$"""
            <!doctype html>
            <html lang="it"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
            <title>Ralf · SkiaSharp gallery</title>
            <style>
            body{font-family:system-ui,sans-serif;background:#0f172a;color:#e2e8f0;margin:0;padding:24px}
            main{max-width:1400px;margin:auto}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,320px),1fr));gap:20px}
            figure{margin:0;padding:16px;background:#1e293b;border-radius:12px;overflow:hidden}
            img{max-width:100%;height:auto;background:repeating-conic-gradient(#fff 0% 25%,#ddd 0% 50%) 0 0/16px 16px}
            figcaption{margin-top:12px;overflow-wrap:anywhere}p{color:#cbd5e1}
            </style></head><body><main>
            <h1>Immagini con Ralf e SkiaSharp</h1>
            <p>Verifica locale completata · {{count}} immagini · nessuna richiesta AI. Preview incorporate, consultabili offline.</p>
            <section class="grid">{{cards}}</section>
            </main></body></html>
            """;
    }
}
