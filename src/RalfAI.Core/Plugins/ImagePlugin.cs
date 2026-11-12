using System.ComponentModel;
using SkiaSharp;

namespace RalfAI.Plugins;

/// <summary>
/// Basic JPG/PNG manipulation (info, resize, crop, rotate, flip, grayscale, format
/// conversion) inside the target folder. Registered as an engine-level tool (like AI.Ask), so
/// it's available in every context regardless of stack — image assets (icons, screenshots,
/// web assets) show up everywhere. Paths are resolved the same way as FileSystemPlugin:
/// relative to the target folder root, blocked from traversing out of it.
/// </summary>
public sealed class ImagePlugin(string rootFolder)
{
    private static readonly string[] SupportedExtensions = [".jpg", ".jpeg", ".png"];

    [Description("Get width, height, format and file size of a JPG/PNG image.")]
    public async Task<string> GetInfo(
        [Description("Relative path from project root")] string relativePath)
    {
        var fullPath = ResolveExisting(relativePath, out var error);
        if (fullPath is null) return error!;

        try
        {
            var bytes = await File.ReadAllBytesAsync(fullPath);
            var info = Raster.Identify(bytes);
            return info is var (width, height, format)
                ? $"{width}x{height} px, format: {format}, {bytes.Length} bytes"
                : $"ERROR: not a recognizable JPG/PNG image — {relativePath}";
        }
        catch (IOException ex)
        {
            return $"ERROR: {ex.Message}";
        }
    }

    [Description("Resize a JPG/PNG image, writing the result to a new (or the same) file. Set one of width/height to 0 to derive it automatically while keeping the aspect ratio.")]
    public Task<string> Resize(
        [Description("Relative path of the source image")] string relativePath,
        [Description("Relative path for the resized output (can equal the source)")] string outputPath,
        [Description("Target width in pixels (0 = derive from height)")] int width,
        [Description("Target height in pixels (0 = derive from width)")] int height,
        [Description("If true, fit within width x height preserving aspect ratio; if false, stretch to the exact size")] bool keepAspectRatio = true)
        => Transform(relativePath, outputPath, image =>
        {
            if (width <= 0 && height <= 0)
                throw new ArgumentException("At least one of width/height must be greater than 0.");

            var (w, h) = Raster.FitSize(image.Width, image.Height, Math.Max(width, 0), Math.Max(height, 0), keepAspectRatio);
            return Raster.Resize(image, w, h);
        });

    [Description("Crop a rectangular region out of a JPG/PNG image, writing the result to a new (or the same) file.")]
    public Task<string> Crop(
        [Description("Relative path of the source image")] string relativePath,
        [Description("Relative path for the cropped output (can equal the source)")] string outputPath,
        [Description("Left edge of the crop rectangle, in pixels")] int x,
        [Description("Top edge of the crop rectangle, in pixels")] int y,
        [Description("Width of the crop rectangle, in pixels")] int width,
        [Description("Height of the crop rectangle, in pixels")] int height)
        => Transform(relativePath, outputPath, image =>
        {
            var left = Math.Max(x, 0);
            var top = Math.Max(y, 0);
            var right = (int)Math.Min((long)x + width, image.Width);
            var bottom = (int)Math.Min((long)y + height, image.Height);
            if (right <= left || bottom <= top)
                throw new ArgumentException($"Crop rectangle ({x},{y},{width}x{height}) falls outside the image ({image.Width}x{image.Height}).");

            return Raster.Crop(image, new SKRectI(left, top, right, bottom));
        });

    [Description("Rotate a JPG/PNG image by an arbitrary angle (degrees, clockwise), writing the result to a new (or the same) file.")]
    public Task<string> Rotate(
        [Description("Relative path of the source image")] string relativePath,
        [Description("Relative path for the rotated output (can equal the source)")] string outputPath,
        [Description("Rotation angle in degrees, clockwise (e.g. 90, 180, -45)")] float degrees)
        => Transform(relativePath, outputPath, image => Raster.Rotate(image, degrees));

    [Description("Flip a JPG/PNG image horizontally or vertically, writing the result to a new (or the same) file.")]
    public Task<string> Flip(
        [Description("Relative path of the source image")] string relativePath,
        [Description("Relative path for the flipped output (can equal the source)")] string outputPath,
        [Description("true = mirror left-right (horizontal), false = mirror top-bottom (vertical)")] bool horizontal)
        => Transform(relativePath, outputPath,
            image => Raster.Flip(image, horizontal));

    [Description("Convert a JPG/PNG image to grayscale, writing the result to a new (or the same) file.")]
    public Task<string> Grayscale(
        [Description("Relative path of the source image")] string relativePath,
        [Description("Relative path for the grayscale output (can equal the source)")] string outputPath)
        => Transform(relativePath, outputPath, Raster.Grayscale);

    [Description("Convert a JPG/PNG image to the other format. The target format is inferred from outputPath's extension (.jpg/.jpeg or .png).")]
    public Task<string> ConvertFormat(
        [Description("Relative path of the source image")] string relativePath,
        [Description("Relative path for the converted output, with the target extension (.jpg/.jpeg or .png)")] string outputPath)
        => Transform(relativePath, outputPath, image => image.Copy());

    // ── Shared load/mutate/save pipeline ────────────────────────────────────

    private async Task<string> Transform(string relativePath, string outputPath, Func<SKBitmap, SKBitmap> mutate)
    {
        var fullPath = ResolveExisting(relativePath, out var error);
        if (fullPath is null) return error!;

        var outputExtension = Path.GetExtension(outputPath);
        if (!SupportedExtensions.Contains(outputExtension, StringComparer.OrdinalIgnoreCase))
            return $"ERROR: unsupported output extension '{outputExtension}' — only .jpg/.jpeg/.png are supported.";

        string fullOutputPath;
        try
        {
            fullOutputPath = ResolveSafe(outputPath);
        }
        catch (UnauthorizedAccessException ex)
        {
            return $"ERROR: {ex.Message}";
        }

        try
        {
            using var source = Raster.Decode(await File.ReadAllBytesAsync(fullPath));
            using var image = mutate(source);
            var encoded = Raster.Encode(image, Raster.FormatFor(outputExtension));

            Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
            FileChangeNotifier.BeforeChange(rootFolder, fullOutputPath);
            await File.WriteAllBytesAsync(fullOutputPath, encoded);

            return $"OK — written {outputPath} ({image.Width}x{image.Height} px)";
        }
        catch (InvalidDataException)
        {
            return $"ERROR: not a recognizable JPG/PNG image — {relativePath}";
        }
        catch (ArgumentException ex)
        {
            return $"ERROR: {ex.Message}";
        }
    }

    private string? ResolveExisting(string relativePath, out string? error)
    {
        var extension = Path.GetExtension(relativePath);
        if (!SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            error = $"ERROR: unsupported extension '{extension}' — only .jpg/.jpeg/.png are supported.";
            return null;
        }

        string fullPath;
        try
        {
            fullPath = ResolveSafe(relativePath);
        }
        catch (UnauthorizedAccessException ex)
        {
            error = $"ERROR: {ex.Message}";
            return null;
        }

        if (!File.Exists(fullPath))
        {
            error = $"ERROR: file not found — {relativePath}";
            return null;
        }

        error = null;
        return fullPath;
    }

    private string ResolveSafe(string relativePath)
    {
        return SafePath.Resolve(rootFolder, relativePath);
    }
}
