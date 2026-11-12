using Xunit;

namespace RalfAI.Tests;

public sealed class ClipboardReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ralf-clip-{Guid.NewGuid():N}");
    private readonly string _target;
    private readonly string _elsewhere;

    public ClipboardReaderTests()
    {
        _target = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        _elsewhere = Directory.CreateDirectory(Path.Combine(_root, "downloads")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Put(string folder, string name, string content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void FilesInsideTheTargetStayWhereTheyAre()
    {
        var inside = Put(_target, "spec.md", "# spec");
        Assert.Equal([inside], ClipboardReader.ImportFiles([inside], _target));
        Assert.False(Directory.Exists(Path.Combine(_target, ".ralfai", "attachments")));
    }

    [Fact]
    public void FilesOutsideAreCopiedIntoAttachments()
    {
        var outside = Put(_elsewhere, "report.pdf", "pdf bytes");
        var imported = Assert.Single(ClipboardReader.ImportFiles([outside], _target));
        Assert.Equal(Path.Combine(_target, ".ralfai", "attachments", "report.pdf"), imported);
        Assert.Equal("pdf bytes", File.ReadAllText(imported));
    }

    [Fact]
    public void SameNameIsReusedWhenEqualAndNumberedWhenDifferent()
    {
        var first = Put(_elsewhere, "notes.txt", "one");
        var copy = ClipboardReader.ImportFiles([first], _target)[0];
        Assert.Equal(copy, ClipboardReader.ImportFiles([first], _target)[0]);

        File.WriteAllText(first, "two");
        var second = ClipboardReader.ImportFiles([first], _target)[0];
        Assert.EndsWith("notes-1.txt", second);
        Assert.Equal("one", File.ReadAllText(copy));
    }

    [Fact]
    public void FoldersAndMissingPathsAreSkipped()
    {
        var file = Put(_elsewhere, "a.txt", "a");
        var result = ClipboardReader.ImportFiles([_elsewhere, Path.Combine(_elsewhere, "missing.txt"), file, file], _target);
        Assert.Single(result);
    }
}
