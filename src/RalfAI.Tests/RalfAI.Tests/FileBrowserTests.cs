using Xunit;

namespace RalfAI.Tests;

public sealed class FileBrowserTests
{
    [Fact]
    public void ResolveFolderCommandReplacesEveryPlaceholderAndKeepsTemplateQuoting()
    {
        var resolved = FileBrowser.ResolveFolderCommand(
            "wt -d \"$currentFolder\" && echo $CurrentFolder", @"D:\My Projects\demo");

        Assert.Equal("wt -d \"D:\\My Projects\\demo\" && echo D:\\My Projects\\demo", resolved);
    }

    [Fact]
    public void ResolveFolderCommandWithoutPlaceholderIsUnchanged()
        => Assert.Equal("explorer .", FileBrowser.ResolveFolderCommand("explorer .", @"C:\x"));
}
