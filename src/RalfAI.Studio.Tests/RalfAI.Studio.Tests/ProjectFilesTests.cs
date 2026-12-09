using System.Text;
using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class ProjectFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ralf-files-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "ralf-files-outside-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _deleted = [];
    private readonly ProjectFiles _files;

    public ProjectFilesTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        // Deletes are recorded and carried out for real, without touching the Recycle Bin.
        _files = new ProjectFiles(_root, full =>
        {
            _deleted.Add(full);
            if (Directory.Exists(full)) Directory.Delete(full, true); else File.Delete(full);
        });
    }

    private string P(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public void Listing_puts_folders_first_and_hides_git_and_ralfai()
    {
        Directory.CreateDirectory(P("b-folder"));
        Directory.CreateDirectory(P(".git"));
        Directory.CreateDirectory(P(".ralfai"));
        File.WriteAllText(P("a.txt"), "x");
        File.WriteAllText(P("B.txt"), "xyz");

        var nodes = _files.List();

        Assert.Equal(["b-folder", "a.txt", "B.txt"], nodes.Select(n => n.Name));
        Assert.True(nodes[0].IsFolder);
        Assert.Equal(3, nodes[2].Size);
        Assert.Equal("b-folder", nodes[0].Path);
    }

    [Fact]
    public void Paths_are_relative_with_forward_slashes()
    {
        Directory.CreateDirectory(P("src/deep"));
        File.WriteAllText(P("src/deep/x.cs"), "");
        Assert.Equal("src/deep/x.cs", _files.List("src/deep").Single().Path);
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("a/../../escape.txt")]
    [InlineData("..\\escape.txt")]
    public void Anything_outside_the_folder_is_refused(string path)
    {
        Assert.Throws<InvalidOperationException>(() => _files.WriteText(path, "x"));
        Assert.Throws<InvalidOperationException>(() => _files.ReadText(path));
        Assert.Throws<InvalidOperationException>(() => _files.Delete(path));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "escape.txt")));
    }

    [Fact]
    public void A_sibling_folder_with_the_same_prefix_is_outside()
    {
        Assert.Throws<InvalidOperationException>(() => _files.Resolve("../" + Path.GetFileName(_root) + "-evil/x"));
    }

    [Fact]
    public void Text_is_read_and_written_and_new_folders_are_created()
    {
        _files.WriteText("new/deep/file.txt", "héllo");
        Assert.Equal("héllo", _files.ReadText("new/deep/file.txt").Content);
    }

    [Fact]
    public void A_new_file_has_no_bom_and_an_existing_bom_is_kept()
    {
        _files.WriteText("plain.txt", "a");
        Assert.NotEqual(0xEF, File.ReadAllBytes(P("plain.txt"))[0]);

        File.WriteAllText(P("bom.txt"), "a", new UTF8Encoding(true));
        var read = _files.ReadText("bom.txt");
        Assert.True(read.HasBom);
        Assert.Equal("a", read.Content);

        _files.WriteText("bom.txt", "changed");
        Assert.Equal(0xEF, File.ReadAllBytes(P("bom.txt"))[0]);
        Assert.Equal("changed", _files.ReadText("bom.txt").Content);
    }

    [Fact]
    public void Binary_and_big_files_are_refused()
    {
        File.WriteAllBytes(P("image.bin"), [1, 2, 0, 3]);
        Assert.Throws<InvalidDataException>(() => _files.ReadText("image.bin"));

        File.WriteAllBytes(P("big.txt"), new byte[ProjectFiles.MaxEditableBytes + 1]);
        Assert.Throws<InvalidDataException>(() => _files.ReadText("big.txt"));
    }

    [Fact]
    public void Creating_something_that_exists_is_refused()
    {
        _files.CreateFile("a.txt");
        Assert.Throws<IOException>(() => _files.CreateFile("a.txt"));
        _files.CreateFolder("d");
        Assert.Throws<IOException>(() => _files.CreateFolder("d"));
        Assert.Throws<IOException>(() => _files.CreateFile("d"));
    }

    [Fact]
    public void Rename_changes_the_name_and_refuses_paths_and_clashes()
    {
        File.WriteAllText(P("a.txt"), "1");
        File.WriteAllText(P("b.txt"), "2");

        Assert.Equal("c.txt", _files.Rename("a.txt", "c.txt"));
        Assert.True(File.Exists(P("c.txt")));
        Assert.Throws<IOException>(() => _files.Rename("c.txt", "b.txt"));
        Assert.Throws<ArgumentException>(() => _files.Rename("c.txt", "x/y.txt"));
        Assert.Throws<ArgumentException>(() => _files.Rename("c.txt", ""));
    }

    [Fact]
    public void Move_puts_a_file_in_another_folder_and_a_folder_cannot_enter_itself()
    {
        Directory.CreateDirectory(P("dst"));
        Directory.CreateDirectory(P("src/inner"));
        File.WriteAllText(P("a.txt"), "1");

        Assert.Equal("dst/a.txt", _files.Move("a.txt", "dst"));
        Assert.False(File.Exists(P("a.txt")));
        Assert.Throws<IOException>(() => _files.Move("src", "src/inner"));
    }

    [Fact]
    public void Copy_keeps_the_original_and_numbers_a_name_that_is_taken()
    {
        File.WriteAllText(P("a.txt"), "1");

        Assert.Equal("a (2).txt", _files.Copy("a.txt", ""));
        Assert.Equal("a (3).txt", _files.Copy("a.txt", ""));
        Assert.Equal("1", File.ReadAllText(P("a (3).txt")));
        Assert.True(File.Exists(P("a.txt")));
    }

    [Fact]
    public void Copying_a_folder_copies_everything_inside_and_not_into_itself()
    {
        Directory.CreateDirectory(P("src/inner"));
        File.WriteAllText(P("src/a.txt"), "1");
        File.WriteAllText(P("src/inner/b.txt"), "2");

        Assert.Equal("src (2)", _files.Copy("src", ""));
        Assert.Equal("2", File.ReadAllText(P("src (2)/inner/b.txt")));
        Assert.Throws<IOException>(() => _files.Copy("src", "src/inner"));
    }

    [Fact]
    public void Import_brings_files_and_folders_from_outside()
    {
        var file = Path.Combine(_outside, "note.txt");
        File.WriteAllText(file, "n");
        Directory.CreateDirectory(Path.Combine(_outside, "dir"));
        File.WriteAllText(Path.Combine(_outside, "dir", "x.txt"), "x");

        var imported = _files.Import([file, Path.Combine(_outside, "dir")], "");
        var again = _files.Import([file], "");

        Assert.Equal(["note.txt", "dir"], imported);
        Assert.Equal("x", File.ReadAllText(P("dir/x.txt")));
        Assert.Equal(["note (2).txt"], again);
        Assert.True(File.Exists(file));                      // imported, not moved
        Assert.Throws<FileNotFoundException>(() => _files.Import([Path.Combine(_outside, "missing.txt")], ""));
    }

    [Fact]
    public void Delete_goes_through_the_deleter_and_the_root_cannot_be_deleted()
    {
        File.WriteAllText(P("a.txt"), "1");
        Directory.CreateDirectory(P("d"));

        _files.Delete("a.txt");
        _files.Delete("d");

        Assert.Equal([P("a.txt"), P("d")], _deleted);
        Assert.Throws<InvalidOperationException>(() => _files.Delete(""));
        Assert.Throws<FileNotFoundException>(() => _files.Delete("gone.txt"));
    }

    [Fact]
    public void Changes_are_announced_to_the_undo_journal_before_they_happen()
    {
        File.WriteAllText(P("old.txt"), "old");
        File.WriteAllText(P("gone.txt"), "x");
        Directory.CreateDirectory(P("tree"));
        File.WriteAllText(P("tree/inner.txt"), "x");

        var journal = new UndoJournal(_root, keep: 5);
        journal.BeginTurn("studio edit");
        _files.WriteText("old.txt", "new");
        _files.WriteText("fresh.txt", "created");
        _files.Delete("gone.txt");
        _files.Delete("tree");
        var turn = journal.EndTurn();
        journal.Dispose();

        Assert.NotNull(turn);
        var paths = turn!.Files.Select(f => f.Path.Replace('\\', '/')).ToHashSet();
        Assert.Contains("old.txt", paths);
        Assert.Contains("fresh.txt", paths);
        Assert.Contains("gone.txt", paths);
        Assert.Contains("tree/inner.txt", paths);

        // And /undo brings the old content back.
        var journal2 = new UndoJournal(_root, keep: 5);
        journal2.BeginTurn("again");
        _files.WriteText("old.txt", "second");
        journal2.EndTurn();
        journal2.Undo();
        journal2.Dispose();
        Assert.Equal("new", File.ReadAllText(P("old.txt")));
    }

    public void Dispose()
    {
        foreach (var folder in new[] { _root, _outside })
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
