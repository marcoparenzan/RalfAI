using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class FileWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ralf-workspace-test-" + Guid.NewGuid().ToString("N"));
    private readonly FileWorkspace _workspace;

    public FileWorkspaceTests()
    {
        Directory.CreateDirectory(_root);
        _workspace = new FileWorkspace(new ProjectFiles(_root, full =>
        {
            if (Directory.Exists(full)) Directory.Delete(full, true); else File.Delete(full);
        }));
    }

    private string P(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public void Navigating_into_a_folder_and_back_up()
    {
        Directory.CreateDirectory(P("src/inner"));
        _workspace.Navigate("src/inner");
        Assert.Equal("src/inner", _workspace.Folder);
        Assert.Equal("src", _workspace.Parent);
        _workspace.Navigate("src");
        Assert.Equal("", _workspace.Parent);
        _workspace.Navigate("");
        Assert.Null(_workspace.Parent);
    }

    [Fact]
    public void Navigating_to_a_missing_folder_stays_put_and_says_why()
    {
        _workspace.Navigate("nope");
        Assert.Equal("", _workspace.Folder);
        Assert.True(_workspace.MessageIsError);
    }

    [Fact]
    public void Opening_editing_and_saving_a_file()
    {
        File.WriteAllText(P("a.txt"), "one");

        Assert.True(_workspace.Open("a.txt"));
        Assert.Equal("one", _workspace.Buffer);
        Assert.False(_workspace.Dirty);

        _workspace.Edit("two");
        Assert.True(_workspace.Dirty);
        Assert.Equal("one", File.ReadAllText(P("a.txt")));   // nothing written before Save

        Assert.True(_workspace.Save());
        Assert.False(_workspace.Dirty);
        Assert.Equal("two", File.ReadAllText(P("a.txt")));
    }

    [Fact]
    public void Another_file_cannot_be_opened_over_unsaved_changes()
    {
        File.WriteAllText(P("a.txt"), "one");
        File.WriteAllText(P("b.txt"), "other");
        _workspace.Open("a.txt");
        _workspace.Edit("changed");

        Assert.False(_workspace.Open("b.txt"));
        Assert.Equal("a.txt", _workspace.OpenPath);
        Assert.Equal("changed", _workspace.Buffer);
        Assert.True(_workspace.MessageIsError);

        _workspace.Discard();
        Assert.Equal("one", _workspace.Buffer);
        Assert.True(_workspace.Open("b.txt"));
    }

    [Fact]
    public void Opening_a_new_text_loads_it_into_the_editor_by_bumping_the_revision()
    {
        File.WriteAllText(P("a.txt"), "one");
        var before = _workspace.Revision;
        _workspace.Open("a.txt");
        var opened = _workspace.Revision;
        _workspace.Edit("typing");
        Assert.True(opened > before);
        Assert.Equal(opened, _workspace.Revision);           // typing does not reload the editor
        _workspace.Discard();
        Assert.True(_workspace.Revision > opened);
    }

    [Fact]
    public void A_binary_file_is_not_opened()
    {
        File.WriteAllBytes(P("x.bin"), [0, 1, 2]);
        Assert.False(_workspace.Open("x.bin"));
        Assert.Null(_workspace.OpenPath);
        Assert.True(_workspace.MessageIsError);
    }

    [Fact]
    public void A_new_file_is_created_in_the_browsed_folder_and_can_be_opened_and_saved()
    {
        Directory.CreateDirectory(P("docs"));
        _workspace.Navigate("docs");
        _workspace.NewFile("notes.md");

        Assert.Equal("docs/notes.md", _workspace.Selected);
        Assert.True(File.Exists(P("docs/notes.md")));
        _workspace.Open("docs/notes.md");
        _workspace.Edit("# Notes");
        _workspace.Save();
        Assert.Equal("# Notes", File.ReadAllText(P("docs/notes.md")));
    }

    [Fact]
    public void A_new_folder_and_an_empty_name()
    {
        _workspace.NewFolder("made");
        Assert.True(Directory.Exists(P("made")));
        _workspace.NewFile("  ");
        Assert.True(_workspace.MessageIsError);
    }

    [Fact]
    public void Renaming_the_open_file_keeps_it_open_under_the_new_name()
    {
        File.WriteAllText(P("a.txt"), "one");
        _workspace.Open("a.txt");
        _workspace.Rename("b.txt");

        Assert.Equal("b.txt", _workspace.OpenPath);
        Assert.Equal("b.txt", _workspace.Selected);
        Assert.True(File.Exists(P("b.txt")));
        _workspace.Edit("two");
        _workspace.Save();
        Assert.Equal("two", File.ReadAllText(P("b.txt")));
    }

    [Fact]
    public void Moving_a_folder_moves_the_file_open_inside_it()
    {
        Directory.CreateDirectory(P("src"));
        Directory.CreateDirectory(P("dst"));
        File.WriteAllText(P("src/a.txt"), "one");
        _workspace.Open("src/a.txt");
        _workspace.Select("src");
        _workspace.MoveTo("dst");

        Assert.Equal("dst/src/a.txt", _workspace.OpenPath);
        Assert.True(File.Exists(P("dst/src/a.txt")));
    }

    [Fact]
    public void Deleting_the_open_file_closes_the_editor()
    {
        File.WriteAllText(P("a.txt"), "one");
        _workspace.Open("a.txt");
        _workspace.Delete();

        Assert.Null(_workspace.OpenPath);
        Assert.Null(_workspace.Selected);
        Assert.False(File.Exists(P("a.txt")));
    }

    [Fact]
    public void Operations_need_a_selection()
    {
        _workspace.Delete();
        Assert.True(_workspace.MessageIsError);
        _workspace.Rename("x");
        Assert.True(_workspace.MessageIsError);
    }

    [Fact]
    public void Copy_and_import_work_on_the_browsed_folder()
    {
        File.WriteAllText(P("a.txt"), "one");
        _workspace.Select("a.txt");
        _workspace.CopyTo("");
        Assert.True(File.Exists(P("a (2).txt")));

        var outside = Path.Combine(Path.GetTempPath(), "ralf-import-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "imported");
        try
        {
            _workspace.Import([outside]);
            Assert.True(File.Exists(P(Path.GetFileName(outside))));
            Assert.Equal(Path.GetFileName(outside), _workspace.Selected);
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public void Every_change_raises_the_event()
    {
        var raised = 0;
        _workspace.Changed += () => raised++;
        _workspace.NewFile("a.txt");
        _workspace.Select("a.txt");
        _workspace.Navigate("");
        Assert.True(raised >= 3);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
