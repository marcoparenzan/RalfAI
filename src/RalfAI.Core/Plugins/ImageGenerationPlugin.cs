using System.ComponentModel;
using RalfAI.ImageGeneration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;

namespace RalfAI.Plugins;

/// <summary>
/// Lets the agent generate new images (logos, icons, illustrations) from a text prompt via
/// <see cref="ImageGenerationService"/>. Only registered when an image-generation model is
/// configured for the active AI provider. Always saves as JPG/PNG, converting the model's raw
/// output with ImageSharp if the requested extension differs.
/// </summary>
public sealed class ImageGenerationPlugin(ImageGenerationService imageGen, string rootFolder)
{
    private static readonly string[] SupportedExtensions = [".jpg", ".jpeg", ".png"];

    public const int MaxReferences = 16;
    private const int MaxReferenceSide = 2048;

    [Description(
        "Generate a new image with AI and save it as JPG/PNG in the target folder - e.g. a logo, an icon, illustrative art. " +
        "Give referencePaths (images of the project) to keep a character's identity, a drawing style or a layout: the " +
        "generator then sees those pixels instead of only your words, e.g. a character sheet plus a pose sketch. " +
        "Look at the result with Image.View before relying on it. Can take a while to respond.")]
    public async Task<string> GenerateAI(
        [Description("Detailed description of the image to generate (subject, style, colors, mood); with references, say what to take from each")] string prompt,
        [Description("Relative path to save the result, with a .jpg/.jpeg or .png extension")] string outputPath,
        [Description("Image size, e.g. 1024x1024 (default), 1536x1024 or 1024x1536 for gpt-image models; 1792x1024 or 1024x1792 for DALL-E 3")] string size = "1024x1024",
        [Description("Optional reference images of the project (PNG, JPEG, WebP, GIF), up to 16, in order of importance")] string[]? referencePaths = null,
        [Description("true for a transparent background (PNG output)")] bool transparentBackground = false)
    {
        var extension = Path.GetExtension(outputPath);
        if (!SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return $"ERROR: unsupported output extension '{extension}' — only .jpg/.jpeg/.png are supported.";

        string fullPath;
        try
        {
            fullPath = ResolveSafe(outputPath);
        }
        catch (UnauthorizedAccessException ex)
        {
            return $"ERROR: {ex.Message}";
        }

        var (references, referenceError) = LoadReferences(referencePaths);
        if (referenceError is not null) return $"ERROR: {referenceError}";

        var (bytes, error) = await imageGen.GenerateAsync(prompt, size, transparentBackground, references);
        if (bytes is null)
            return $"ERROR: image generation failed — {error}";

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        using var image = Image.Load(bytes.ToArray());
        IImageEncoder encoder = extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            ? new PngEncoder()
            : new JpegEncoder();
        FileChangeNotifier.BeforeChange(rootFolder, fullPath);
        await image.SaveAsync(fullPath, encoder);

        var from = references.Count == 0 ? "" : $", from {references.Count} reference image(s): {string.Join(", ", referencePaths!.Where(p => !string.IsNullOrWhiteSpace(p)))}";
        return $"OK — generated and written {outputPath} ({image.Width}x{image.Height} px, model: {imageGen.ModelId}{from})";
    }

    /// <summary>
    /// The reference images as the edits endpoint takes them: PNG or JPEG (WebP and GIF are converted to PNG), at most 2048 px a side.
    /// </summary>
    internal (IReadOnlyList<ImageReference> References, string? Error) LoadReferences(string[]? paths)
    {
        var list = paths?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        if (list.Count > MaxReferences) return ([], $"at most {MaxReferences} reference images, got {list.Count}.");

        var references = new List<ImageReference>();
        foreach (var path in list)
        {
            string full;
            try { full = ResolveSafe(path); }
            catch (UnauthorizedAccessException ex) { return ([], ex.Message); }
            if (!ImageAttachments.IsImagePath(path)) return ([], $"reference {path} is not a PNG, JPEG, WebP or GIF file.");
            if (!File.Exists(full)) return ([], $"reference {path} not found.");

            var (loaded, error) = ImageAttachments.TryLoad(full, MaxReferenceSide);
            if (loaded is null) return ([], $"reference {path}: {error}");

            var (content, mediaType) = (loaded.Content, loaded.MediaType);
            if (mediaType is not "image/png" and not "image/jpeg")
            {
                using var image = Image.Load(content.ToArray());
                using var png = new MemoryStream();
                image.Save(png, new PngEncoder());
                (content, mediaType) = (BinaryData.FromBytes(png.ToArray()), "image/png");
            }
            var fileName = Path.ChangeExtension(Path.GetFileName(full), mediaType == "image/png" ? ".png" : Path.GetExtension(full));
            references.Add(new ImageReference(content, fileName, mediaType));
        }
        return (references, null);
    }

    private string ResolveSafe(string relativePath)
    {
        return SafePath.Resolve(rootFolder, relativePath);
    }
}
