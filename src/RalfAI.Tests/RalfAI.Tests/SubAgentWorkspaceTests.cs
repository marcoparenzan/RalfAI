using RalfAI.SubAgents;
using Xunit;

namespace RalfAI.Tests;

public sealed class SubAgentWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ralf-ws-{Guid.NewGuid():N}");

    public SubAgentWorkspaceTests()
    {
        Write("src/Ast/Node.cs", "class Node {}");
        Write("src/Parser.cs", "class Parser {}");
        Write("src/Generator.cs", "class Generator {}");
        Write("README.md", "hello");
        // never copied
        Write("bin/Debug/app.dll", "binary");
        Write("src/obj/x.txt", "build output");
        Write(".git/config", "git");
        Write(".ralfai/session.md", "log");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private string P(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(relative))!);
        File.WriteAllText(P(relative), content);
    }

    private static void WriteIn(SubAgentWorkspace ws, string relative, string content)
    {
        var path = Path.Combine(ws.WorkRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void TheCopyHasTheProjectWithoutBuildOutputGitOrRalfaiState()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");

        Assert.True(File.Exists(Path.Combine(ws.WorkRoot, "src", "Parser.cs")));
        Assert.True(File.Exists(Path.Combine(ws.WorkRoot, "README.md")));
        Assert.False(Directory.Exists(Path.Combine(ws.WorkRoot, "bin")));
        Assert.False(Directory.Exists(Path.Combine(ws.WorkRoot, "src", "obj")));
        Assert.False(Directory.Exists(Path.Combine(ws.WorkRoot, ".git")));
        Assert.Empty(ws.Changes());   // the copy itself, and the agents folder inside .ralfai, are not "changes"
    }

    [Fact]
    public void ACopyOverTheSizeLimitIsRefusedWithAClearReason()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SubAgentWorkspace.Create(_root, "big", maxBytes: 10));
        Assert.Contains("SubAgents:MaxCopyMegabytes", ex.Message);
    }

    [Fact]
    public void ChangesFindsCreatedModifiedAndDeletedFiles()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        WriteIn(ws, "src/Parser.cs", "class Parser { int x; }");
        WriteIn(ws, "src/PgParser.cs", "class PgParser {}");
        File.Delete(Path.Combine(ws.WorkRoot, "README.md"));

        Assert.Equal(["D README.md", "M src/Parser.cs", "C src/PgParser.cs"], ws.Changes().Select(c => c.Short));
    }

    [Fact]
    public void ApplyBringsTheChangesIntoTheProjectAndTheJournalCanUndoThem()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        WriteIn(ws, "src/Parser.cs", "class Parser { int x; }");
        WriteIn(ws, "src/PgParser.cs", "class PgParser {}");
        File.Delete(Path.Combine(ws.WorkRoot, "README.md"));

        var saved = new List<string>();
        FileChangeNotifier.Register(_root, saved.Add);
        try
        {
            var report = ws.Apply([]);

            Assert.Equal(3, report.Applied.Count);
            Assert.Empty(report.Conflicts);
            Assert.Empty(report.Rejected);
        }
        finally { FileChangeNotifier.Unregister(_root, saved.Add); }

        Assert.Equal("class Parser { int x; }", File.ReadAllText(P("src/Parser.cs")));
        Assert.True(File.Exists(P("src/PgParser.cs")));
        Assert.False(File.Exists(P("README.md")));
        // every file was announced before it changed, so /undo has its old content
        Assert.Equal(3, saved.Count);
        Assert.Contains(saved, p => p.EndsWith("Parser.cs") && !p.EndsWith("PgParser.cs"));
    }

    [Fact]
    public void AFileTheProjectChangedMeanwhileIsAConflictAndIsLeftAlone()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        WriteIn(ws, "src/Parser.cs", "agent version");
        WriteIn(ws, "src/Generator.cs", "agent generator");
        Write("src/Parser.cs", "coordinator version");      // the project moved on

        var report = ws.Apply([]);

        Assert.Equal(["M src/Parser.cs"], report.Conflicts);
        Assert.Equal(["M src/Generator.cs"], report.Applied);
        Assert.Equal("coordinator version", File.ReadAllText(P("src/Parser.cs")));
        Assert.Equal("agent generator", File.ReadAllText(P("src/Generator.cs")));
    }

    [Fact]
    public void ANewFileThatAppearedInTheProjectWithOtherContentIsAConflict()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        WriteIn(ws, "src/New.cs", "agent");
        Write("src/New.cs", "someone else");

        Assert.Equal(["C src/New.cs"], ws.Apply([]).Conflicts);
        Assert.Equal("someone else", File.ReadAllText(P("src/New.cs")));
    }

    [Fact]
    public void ApplyingTwiceIsHarmless()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        WriteIn(ws, "src/Parser.cs", "v2");

        ws.Apply([]);
        var second = ws.Apply([]);

        Assert.Empty(second.Conflicts);
        Assert.Equal("v2", File.ReadAllText(P("src/Parser.cs")));
    }

    [Fact]
    public void ReadOnlyContractsCannotBeChangedInTheCopyAndAreRejectedOnApply()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        ws.MarkReadOnly(["src/Ast/**"]);

        // the agent's file tools fail on the contract...
        Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(ws.WorkRoot, "src", "Ast", "Node.cs"), "changed"));
        // ...it can still add a file next to it, which Apply refuses
        WriteIn(ws, "src/Ast/Extra.cs", "sneaky");
        WriteIn(ws, "src/Parser.cs", "fine");

        var report = ws.Apply(["src/Ast/**"]);

        Assert.Equal(["C src/Ast/Extra.cs"], report.Rejected);
        Assert.Equal(["M src/Parser.cs"], report.Applied);
        Assert.False(File.Exists(P("src/Ast/Extra.cs")));
    }

    [Fact]
    public void AWorkspaceCanBeReopenedLaterAndDeletedEvenWithReadOnlyFiles()
    {
        var ws = SubAgentWorkspace.Create(_root, "a1");
        ws.MarkReadOnly(["src/Ast/**"]);
        WriteIn(ws, "src/Parser.cs", "v2");

        var again = SubAgentWorkspace.Open(_root, "a1");
        Assert.NotNull(again);
        Assert.Equal(["M src/Parser.cs"], again!.Changes().Select(c => c.Short));

        again.Delete();
        Assert.False(Directory.Exists(ws.WorkRoot));
        Assert.Null(SubAgentWorkspace.Open(_root, "a1"));
        Assert.Null(SubAgentWorkspace.Open(_root, "../escape"));
    }

    [Theory]
    [InlineData("src/Ast/**", "src/Ast/Node.cs", true)]
    [InlineData("src/Ast/**", "src/Ast/deep/Node.cs", true)]
    [InlineData("src/Ast/**", "src/Parser.cs", false)]
    [InlineData("src/Ast/", "src/Ast/Node.cs", true)]
    [InlineData("**/*.json", "a/b/c.json", true)]
    [InlineData("**/*.json", "c.json", true)]
    [InlineData("src/*.cs", "src/Parser.cs", true)]
    [InlineData("src/*.cs", "src/Ast/Node.cs", false)]
    [InlineData("README.md", "readme.md", true)]
    public void GlobsMatchRelativePaths(string pattern, string path, bool expected)
        => Assert.Equal(expected, SubAgentWorkspace.Glob(pattern).IsMatch(path));
}
