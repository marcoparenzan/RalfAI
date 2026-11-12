using SkiaSharp;

namespace RalfAI.Tests;

/// <summary>Builds small images for the image tests.</summary>
internal static class TestImages
{
    /// <summary>A <paramref name="width"/> x <paramref name="height"/> bitmap filled with <paramref name="color"/> (transparent by default).</summary>
    public static SKBitmap Solid(int width, int height, SKColor? color = null)
    {
        var bitmap = Raster.Create(width, height);
        bitmap.Erase(color ?? SKColors.Transparent);
        return bitmap;
    }

    /// <summary>Writes the image as PNG, JPEG or WebP depending on the extension of <paramref name="path"/>.</summary>
    public static void Save(SKBitmap bitmap, string path)
    {
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".webp" => SKEncodedImageFormat.Webp,
            ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
            _ => SKEncodedImageFormat.Png,
        };
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    public static void SaveSolid(string path, int width, int height, SKColor? color = null)
    {
        using var bitmap = Solid(width, height, color);
        Save(bitmap, path);
    }

    public static byte[] PngBytes(SKBitmap bitmap) => Raster.Encode(bitmap, SKEncodedImageFormat.Png);
}
