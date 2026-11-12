using SkiaSharp;

namespace RalfAI;

/// <summary>
/// The few raster operations the image tools need (decode, resize, crop, rotate, flip, grayscale,
/// flatten, encode), on top of SkiaSharp. Bitmaps are always <see cref="SKColorType.Rgba8888"/>
/// with unpremultiplied alpha, so pixels read back exactly as they were written.
/// </summary>
internal static class Raster
{
    private static readonly SKImageInfo Template = new(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul);

    /// <summary>Width, height and encoded format name of an image, without decoding its pixels; null if unreadable.</summary>
    public static (int Width, int Height, string Format)? Identify(byte[] bytes)
    {
        using var codec = SKCodec.Create(SKData.CreateCopy(bytes));
        return codec is null ? null : (codec.Info.Width, codec.Info.Height, codec.EncodedFormat.ToString().ToUpperInvariant());
    }

    /// <summary>Decodes an image (the first frame of a GIF); throws <see cref="InvalidDataException"/> if it is not one.</summary>
    public static SKBitmap Decode(byte[] bytes)
    {
        using var codec = SKCodec.Create(SKData.CreateCopy(bytes))
            ?? throw new InvalidDataException("not a readable image");
        var bitmap = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, Template.ColorType, Template.AlphaType));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            throw new InvalidDataException("not a readable image");
        }
        return bitmap;
    }

    public static SKBitmap Create(int width, int height) => new(new SKImageInfo(width, height, Template.ColorType, Template.AlphaType));

    public static bool HasTransparency(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixelSpan();
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] < 255) return true;
        return false;
    }

    /// <summary>Scales to exactly <paramref name="width"/> x <paramref name="height"/>.</summary>
    public static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var target = Create(width, height);
        if (!source.ScalePixels(target, new SKSamplingOptions(SKCubicResampler.Mitchell)))
        {
            target.Dispose();
            throw new InvalidDataException("could not resize the image");
        }
        return target;
    }

    /// <summary>
    /// The size to resize to. With <paramref name="keepAspectRatio"/> the image fits within the box (a 0 side is
    /// unbounded); without it the image is stretched to the box, and a 0 side is derived to keep the proportions.
    /// </summary>
    public static (int Width, int Height) FitSize(int sourceWidth, int sourceHeight, int width, int height, bool keepAspectRatio)
    {
        if (keepAspectRatio)
        {
            var ratio = Math.Min(width > 0 ? (double)width / sourceWidth : double.MaxValue,
                                 height > 0 ? (double)height / sourceHeight : double.MaxValue);
            return (Math.Max(1, (int)Math.Round(sourceWidth * ratio)), Math.Max(1, (int)Math.Round(sourceHeight * ratio)));
        }
        if (width <= 0) width = Math.Max(1, (int)Math.Round(sourceWidth * (double)height / sourceHeight));
        if (height <= 0) height = Math.Max(1, (int)Math.Round(sourceHeight * (double)width / sourceWidth));
        return (width, height);
    }

    public static SKBitmap Crop(SKBitmap source, SKRectI area)
    {
        var target = Create(area.Width, area.Height);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, area, new SKRect(0, 0, area.Width, area.Height));
        return target;
    }

    /// <summary>Rotates clockwise by <paramref name="degrees"/>; the canvas grows to hold the result, the corners stay transparent.</summary>
    public static SKBitmap Rotate(SKBitmap source, float degrees)
    {
        var radians = degrees * Math.PI / 180;
        double Clean(double value) => Math.Abs(value - Math.Round(value)) < 1e-6 ? Math.Round(value) : Math.Ceiling(value);
        var width = (int)Clean(Math.Abs(source.Width * Math.Cos(radians)) + Math.Abs(source.Height * Math.Sin(radians)));
        var height = (int)Clean(Math.Abs(source.Width * Math.Sin(radians)) + Math.Abs(source.Height * Math.Cos(radians)));

        var target = Create(Math.Max(1, width), Math.Max(1, height));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(target.Width / 2f, target.Height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f);
        return target;
    }

    public static SKBitmap Flip(SKBitmap source, bool horizontal)
    {
        var target = Create(source.Width, source.Height);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        if (horizontal) canvas.Translate(source.Width, 0);
        else canvas.Translate(0, source.Height);
        canvas.Scale(horizontal ? -1 : 1, horizontal ? 1 : -1);
        canvas.DrawBitmap(source, 0, 0);
        return target;
    }

    /// <summary>Luma (Rec. 709) grayscale, alpha untouched.</summary>
    public static SKBitmap Grayscale(SKBitmap source)
    {
        var target = Create(source.Width, source.Height);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        using var filter = SKColorFilter.CreateColorMatrix(
        [
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0,       0,       0,       1, 0,
        ]);
        using var paint = new SKPaint { ColorFilter = filter };
        canvas.DrawBitmap(source, 0, 0, paint);
        return target;
    }

    /// <summary>The image on an opaque background (white by default): what a viewer shows for transparent pixels.</summary>
    public static SKBitmap Flatten(SKBitmap source, SKColor? background = null)
    {
        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(target);
        canvas.Clear(background ?? SKColors.White);
        canvas.DrawBitmap(source, 0, 0);
        return target;
    }

    /// <summary>
    /// PNG or JPEG bytes. An opaque bitmap is written as RGB without an alpha channel; JPEG has no
    /// transparency, so a bitmap with some is flattened onto white first.
    /// </summary>
    public static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int jpegQuality = 90)
    {
        var flattened = format == SKEncodedImageFormat.Jpeg && bitmap.AlphaType != SKAlphaType.Opaque ? Flatten(bitmap) : null;
        try
        {
            using var image = SKImage.FromBitmap(flattened ?? bitmap);
            using var data = image.Encode(format, format == SKEncodedImageFormat.Jpeg ? jpegQuality : 100)
                ?? throw new InvalidDataException($"could not encode the image as {format}");
            return data.ToArray();
        }
        finally { flattened?.Dispose(); }
    }

    public static SKEncodedImageFormat FormatFor(string extension)
        => extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
}
