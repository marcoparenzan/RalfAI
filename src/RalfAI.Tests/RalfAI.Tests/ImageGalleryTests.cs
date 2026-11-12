using RalfAI.NotebookCheck;
using Xunit;

namespace RalfAI.Tests;

public sealed class ImageGalleryTests
{
    [Fact]
    public void GalleryEmbedsSupportedImagesAndSkipsOtherFiles()
    {
        var html = ImageGallery.Render([
            new("sample.png", [1, 2, 3]), new("photo.JPEG", [4, 5]), new("notes.txt", [6])]);
        Assert.Contains("data:image/png;base64,AQID", html);
        Assert.Contains("data:image/jpeg;base64,BAU=", html);
        Assert.Contains("2 immagini", html);
        Assert.DoesNotContain("notes.txt", html);
        Assert.DoesNotContain("<script", html);
        Assert.Contains("default-src 'none'", html);
    }

    [Fact]
    public void GalleryEscapesNamesInTextAndAttributes()
    {
        var html = ImageGallery.Render([new("<img onerror=\"evil\">.png", [1])]);
        Assert.DoesNotContain("<img onerror=", html);
        Assert.Contains("&lt;img onerror=&quot;evil&quot;&gt;.png", html);
    }

    [Fact]
    public void EmptyGalleryHasZeroCount()
        => Assert.Contains("0 immagini", ImageGallery.Render([]));

    [Fact]
    public void OptionsAcceptReportAndNotebookInEitherOrder()
    {
        var options = CheckOptions.Parse(["--report", "gallery.html", "example.ipynb"]);
        Assert.Equal(Path.GetFullPath("gallery.html"), options.ReportPath);
        Assert.Equal(Path.GetFullPath("example.ipynb"), options.NotebookPath);
        Assert.False(options.Help);
    }

    [Theory]
    [InlineData("--report")]
    [InlineData("--unknown")]
    public void OptionsRejectInvalidFlag(string flag)
        => Assert.Throws<ArgumentException>(() => CheckOptions.Parse([flag]));

    [Fact]
    public void OptionsRejectNonHtmlReportAndDuplicateArguments()
    {
        Assert.Throws<ArgumentException>(() => CheckOptions.Parse(["--report", "report.txt"]));
        Assert.Throws<ArgumentException>(() => CheckOptions.Parse(["one.ipynb", "two.ipynb"]));
        Assert.Throws<ArgumentException>(() => CheckOptions.Parse(["--report", "one.html", "--report", "two.html"]));
    }

    [Fact]
    public void HelpDoesNotRequireNotebookExecution()
        => Assert.True(CheckOptions.Parse(["--help"]).Help);
}
