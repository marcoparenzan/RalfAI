using RalfAI.Plugins;
using SkiaSharp;
using Xunit;

namespace RalfAI.Tests;

public sealed class ImagePluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ralf-imgplugin-{Guid.NewGuid():N}");
    private readonly ImagePlugin _plugin;

    public ImagePluginTests()
    {
        Directory.CreateDirectory(_root);
        _plugin = new ImagePlugin(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>A bitmap whose left half is red and right half blue, top half opaque, saved under <paramref name="name"/>.</summary>
    private void MakeTwoTone(string name, int width, int height)
    {
        using var bitmap = TestImages.Solid(width, height, SKColors.Red);
        for (var y = 0; y < height; y++)
            for (var x = width / 2; x < width; x++)
                bitmap.SetPixel(x, y, SKColors.Blue);
        TestImages.Save(bitmap, Path.Combine(_root, name));
    }

    private SKBitmap Load(string name) => Raster.Decode(File.ReadAllBytes(Path.Combine(_root, name)));

    [Fact]
    public async Task GetInfoReportsSizeFormatAndBytes()
    {
        MakeTwoTone("a.png", 30, 20);
        MakeTwoTone("b.jpg", 8, 4);

        var png = await _plugin.GetInfo("a.png");
        Assert.StartsWith("30x20 px, format: PNG, ", png);
        Assert.StartsWith("8x4 px, format: JPEG, ", await _plugin.GetInfo("b.jpg"));
    }

    [Fact]
    public async Task GetInfoRejectsFilesThatAreNotImages()
    {
        File.WriteAllText(Path.Combine(_root, "fake.png"), "not an image");
        Assert.StartsWith("ERROR: not a recognizable", await _plugin.GetInfo("fake.png"));
    }

    [Theory]
    [InlineData(50, 0, true, 50, 25)]     // width only: height follows
    [InlineData(0, 10, true, 20, 10)]     // height only: width follows
    [InlineData(40, 40, true, 40, 20)]    // fit in a box
    [InlineData(40, 40, false, 40, 40)]   // stretch to the box
    [InlineData(20, 0, false, 20, 10)]    // stretch with one side derived
    public async Task ResizeKeepsOrStretchesTheAspectRatio(int width, int height, bool keep, int expectedWidth, int expectedHeight)
    {
        MakeTwoTone("a.png", 100, 50);

        var result = await _plugin.Resize("a.png", "out.png", width, height, keep);

        Assert.StartsWith("OK", result);
        using var image = Load("out.png");
        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
    }

    [Fact]
    public async Task ResizeNeedsAtLeastOneSide()
        => Assert.StartsWith("ERROR:", await ResizeZero());

    private async Task<string> ResizeZero()
    {
        MakeTwoTone("a.png", 10, 10);
        return await _plugin.Resize("a.png", "out.png", 0, 0);
    }

    [Fact]
    public async Task CropKeepsOnlyTheRectangleAndClampsToTheImage()
    {
        MakeTwoTone("a.png", 20, 10);

        Assert.StartsWith("OK", await _plugin.Crop("a.png", "right.png", 10, 0, 10, 10));
        using (var right = Load("right.png"))
        {
            Assert.Equal((10, 10), (right.Width, right.Height));
            Assert.Equal(SKColors.Blue, right.GetPixel(0, 0));
        }

        Assert.StartsWith("OK", await _plugin.Crop("a.png", "clamped.png", 15, 5, 100, 100));
        using var clamped = Load("clamped.png");
        Assert.Equal((5, 5), (clamped.Width, clamped.Height));

        Assert.StartsWith("ERROR:", await _plugin.Crop("a.png", "none.png", 50, 50, 5, 5));
        Assert.False(File.Exists(Path.Combine(_root, "none.png")));
    }

    [Fact]
    public async Task RotateBy90SwapsTheSidesAndMovesThePixelsClockwise()
    {
        MakeTwoTone("a.png", 20, 10);   // red left, blue right

        Assert.StartsWith("OK", await _plugin.Rotate("a.png", "r.png", 90));

        using var image = Load("r.png");
        Assert.Equal((10, 20), (image.Width, image.Height));
        Assert.Equal(SKColors.Red, image.GetPixel(5, 2));      // the left half is now on top
        Assert.Equal(SKColors.Blue, image.GetPixel(5, 17));    // the right half is now at the bottom
    }

    [Fact]
    public async Task RotateByAnArbitraryAngleGrowsTheCanvasWithTransparentCorners()
    {
        MakeTwoTone("a.png", 20, 20);

        await _plugin.Rotate("a.png", "r.png", 45);

        using var image = Load("r.png");
        Assert.InRange(image.Width, 28, 29);   // 20 * sqrt(2)
        Assert.Equal(0, image.GetPixel(0, 0).Alpha);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FlipMirrorsTheImage(bool horizontal)
    {
        MakeTwoTone("a.png", 20, 10);   // red left, blue right

        await _plugin.Flip("a.png", "f.png", horizontal);

        using var image = Load("f.png");
        Assert.Equal((20, 10), (image.Width, image.Height));
        Assert.Equal(horizontal ? SKColors.Blue : SKColors.Red, image.GetPixel(2, 5));
        Assert.Equal(horizontal ? SKColors.Red : SKColors.Blue, image.GetPixel(17, 5));
    }

    [Fact]
    public async Task GrayscaleRemovesTheColorAndKeepsTheSize()
    {
        MakeTwoTone("a.png", 10, 10);

        await _plugin.Grayscale("a.png", "g.png");

        using var image = Load("g.png");
        Assert.Equal((10, 10), (image.Width, image.Height));
        var red = image.GetPixel(1, 1);
        Assert.Equal(red.Red, red.Green);
        Assert.Equal(red.Green, red.Blue);
        Assert.InRange(red.Red, 50, 60);   // 0.2126 * 255
    }

    [Fact]
    public async Task ConvertFormatWritesTheOtherFormatAndKeepsTransparencyForPng()
    {
        using (var bitmap = TestImages.Solid(6, 6)) TestImages.Save(bitmap, Path.Combine(_root, "clear.png"));

        Assert.StartsWith("OK", await _plugin.ConvertFormat("clear.png", "clear.jpg"));
        Assert.StartsWith("OK", await _plugin.ConvertFormat("clear.png", "copy.png"));

        Assert.StartsWith("6x6 px, format: JPEG", await _plugin.GetInfo("clear.jpg"));
        using var jpeg = Load("clear.jpg");
        Assert.Equal(255, jpeg.GetPixel(2, 2).Red);   // transparency becomes white in a JPEG, not black
        using var copy = Load("copy.png");
        Assert.Equal(0, copy.GetPixel(2, 2).Alpha);
    }

    [Fact]
    public async Task OutputsAndInputsAreConfinedToTheProjectAndToJpgPng()
    {
        MakeTwoTone("a.png", 10, 10);

        Assert.Contains("Path traversal blocked", await _plugin.Grayscale("a.png", "../out.png"));
        Assert.StartsWith("ERROR: unsupported output extension", await _plugin.Grayscale("a.png", "out.gif"));
        Assert.StartsWith("ERROR: unsupported extension", await _plugin.GetInfo("a.gif"));
        Assert.StartsWith("ERROR: file not found", await _plugin.GetInfo("missing.png"));
    }
}
