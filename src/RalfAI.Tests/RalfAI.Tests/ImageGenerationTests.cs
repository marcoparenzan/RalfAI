using System.Net;
using System.Text;
using RalfAI.ImageGeneration;
using RalfAI.Plugins;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace RalfAI.Tests;

public sealed class ImageGenerationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ralf-gen-{Guid.NewGuid():N}");
    private readonly List<(Uri Uri, string ContentType, string Body)> _requests = [];

    public ImageGenerationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void MakeImage(string name, int side = 8)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = new Image<Rgba32>(side, side, new Rgba32(10, 20, 30));
        if (name.EndsWith(".webp")) image.SaveAsWebp(path);
        else if (name.EndsWith(".jpg")) image.SaveAsJpeg(path);
        else image.SaveAsPng(path);
    }

    /// <summary>A Foundry-style REST service whose requests are recorded and answered with a 4x4 PNG.</summary>
    private ImageGenerationPlugin Plugin()
    {
        using var result = new Image<Rgba32>(4, 4);
        using var png = new MemoryStream();
        result.SaveAsPng(png);
        var answer = $$"""{ "data": [ { "b64_json": "{{Convert.ToBase64String(png.ToArray())}}" } ] }""";

        var http = new HttpClient(new Recorder(async request =>
        {
            var body = request.Content is null ? "" : Encoding.Latin1.GetString(await request.Content.ReadAsByteArrayAsync());
            _requests.Add((request.RequestUri!, request.Content?.Headers.ContentType?.MediaType ?? "", body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }));
        var service = new ImageGenerationService(new Uri("https://example.services.ai.azure.com/openai/v1/images/generations"), "key", "gpt-image-2", true, http);
        return new ImageGenerationPlugin(service, _root);
    }

    [Fact]
    public async Task WithoutReferencesItGeneratesFromTheText()
    {
        var result = await Plugin().GenerateAI("un logo", "logo.png");

        Assert.StartsWith("OK", result);
        var request = Assert.Single(_requests);
        Assert.EndsWith("/images/generations", request.Uri.AbsolutePath);
        Assert.True(File.Exists(Path.Combine(_root, "logo.png")));
    }

    [Fact]
    public async Task ReferenceImagesAreSentToTheEditsEndpoint()
    {
        MakeImage("marco1.png");
        MakeImage("poses/00000001.jpg");

        var result = await Plugin().GenerateAI("Marco che saluta", "poses/marco/saluta.png", referencePaths: ["marco1.png", "poses/00000001.jpg"]);

        Assert.StartsWith("OK", result);
        Assert.Contains("from 2 reference image(s): marco1.png, poses/00000001.jpg", result);
        var request = Assert.Single(_requests);
        Assert.EndsWith("/images/edits", request.Uri.AbsolutePath);
        Assert.Equal("multipart/form-data", request.ContentType);
        Assert.Contains("filename=marco1.png", request.Body);
        Assert.Contains("filename=00000001.jpg", request.Body);
        Assert.Equal(2, CountOccurrences(request.Body, "name=\"image[]\""));
        Assert.True(File.Exists(Path.Combine(_root, "poses", "marco", "saluta.png")));
    }

    [Fact]
    public void WebPReferencesAreConvertedToPngBecauseTheEndpointTakesOnlyPngAndJpeg()
    {
        MakeImage("refs/a.webp");

        var (references, error) = Plugin().LoadReferences(["refs/a.webp"]);

        Assert.Null(error);
        var reference = Assert.Single(references);
        Assert.Equal("image/png", reference.MediaType);
        Assert.Equal("a.png", reference.FileName);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, reference.Content.ToArray()[..4]);
    }

    [Fact]
    public void ATransparentBackgroundReachesTheModelsAsWhiteNotBlack()
    {
        var path = Path.Combine(_root, "drawing.png");
        using (var drawing = new Image<Rgba32>(10, 10, new Rgba32(0, 0, 0, 0)))       // transparent, like marco1.png
        {
            drawing[5, 5] = new Rgba32(0, 0, 0, 255);                                   // one black ink dot
            drawing.SaveAsPng(path);
        }

        var (references, _) = Plugin().LoadReferences(["drawing.png"]);
        var (viewed, _) = ImageAttachments.TryLoad(path, ImageViewPlugin.HighSide);

        foreach (var content in new[] { references[0].Content, viewed!.Content })
        {
            using var image = Image.Load<Rgba32>(content.ToArray());
            Assert.Equal(new Rgba32(255, 255, 255, 255), image[0, 0]);
            Assert.Equal(new Rgba32(0, 0, 0, 255), image[5, 5]);
            Assert.Equal(PixelAlphaRepresentation.None, Image.Identify(content.ToArray()).PixelType.AlphaRepresentation ?? PixelAlphaRepresentation.None);
        }
    }

    [Fact]
    public void BigReferencesAreShrunk()
    {
        MakeImage("big.png", 3000);
        var (references, _) = Plugin().LoadReferences(["big.png"]);
        using var image = Image.Load(references[0].Content.ToArray());
        Assert.Equal(2048, image.Width);
    }

    [Theory]
    [InlineData("missing.png", "not found")]
    [InlineData("../outside.png", "Path traversal blocked")]
    [InlineData("notes.txt", "not a PNG")]
    public async Task ABadReferenceStopsBeforeAnythingIsSent(string path, string expected)
    {
        var result = await Plugin().GenerateAI("x", "out.png", referencePaths: [path]);

        Assert.StartsWith("ERROR", result);
        Assert.Contains(expected, result);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task AtMostSixteenReferences()
    {
        var result = await Plugin().GenerateAI("x", "out.png", referencePaths: Enumerable.Range(0, 17).Select(i => $"r{i}.png").ToArray());
        Assert.Contains("at most 16", result);
        Assert.Empty(_requests);
    }

    private static int CountOccurrences(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private sealed class Recorder(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
