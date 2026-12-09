using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RalfAI.Studio.Components;
using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class FilesViewTests : TestContext, IDisposable
{
    private readonly List<string> _folders = [];
    private readonly FakeDialogs _dialogs = new();

    public FilesViewTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;               // Monaco itself only runs in the real window
        Services.AddSingleton<IDialogs>(_dialogs);
    }

    private async Task<SessionHost> Open()
    {
        var (session, folder) = await Sessions.Open(new FakeModel());
        _folders.Add(folder);
        return session;
    }

    private StudioCommands _commands = default!;

    private IRenderedComponent<SessionView> Show(SessionHost session)
    {
        _commands = Studio.Commands(session, _dialogs);
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));
        Run(view, Cmd.Files);
        return view;
    }

    // The toolbar is native: its buttons are StudioCommands, run here on the page's dispatcher as a click would.
    private void Run(IRenderedComponent<SessionView> view, Cmd command) => view.InvokeAsync(() => _commands.RunAsync(command)).GetAwaiter().GetResult();

    private static IReadOnlyList<string> Names(IRenderedComponent<SessionView> view)
        => view.FindAll("#files-entries .entry-name").Select(e => e.TextContent).ToArray();

    [Fact]
    public async Task The_files_view_replaces_the_conversation_and_the_footer_stays()
    {
        var session = await Open();
        _commands = Studio.Commands(session, _dialogs);
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));
        Assert.Empty(view.FindAll("#files"));
        Assert.True(_commands.Checked(Cmd.Chat));

        Run(view, Cmd.Files);

        Assert.NotNull(view.Find("#files"));
        Assert.Contains("off", view.Find("#messages").ClassList);
        Assert.NotNull(view.Find("#prompt"));                 // the prompt is still there
        Assert.True(_commands.Checked(Cmd.Files));
        Assert.False(_commands.Checked(Cmd.Chat));
        Run(view, Cmd.Chat);
        Assert.DoesNotContain("off", view.Find("#messages").ClassList);
        Assert.Contains("off", view.Find(".files-slot").ClassList);
        Assert.NotNull(view.Find("#files"));                  // kept, so the editor survives
    }

    [Fact]
    public async Task The_list_shows_folders_first_and_hides_git()
    {
        var session = await Open();
        Directory.CreateDirectory(Path.Combine(session.Folder, "sub"));
        Directory.CreateDirectory(Path.Combine(session.Folder, ".git"));
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "x");

        var view = Show(session);

        Assert.Equal(["sub", "a.txt"], Names(view).Where(n => n is "sub" or "a.txt" or ".git"));
    }

    [Fact]
    public async Task Double_clicking_a_folder_enters_it_and_the_up_entry_goes_back()
    {
        var session = await Open();
        Directory.CreateDirectory(Path.Combine(session.Folder, "sub"));
        File.WriteAllText(Path.Combine(session.Folder, "sub", "inner.txt"), "x");
        var view = Show(session);

        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("sub")).DoubleClick();
        Assert.Contains("inner.txt", Names(view));
        Assert.Contains("/sub", view.Find("#files-path").TextContent);

        view.Find(".entry.up").DoubleClick();
        Assert.DoesNotContain("inner.txt", Names(view));
    }

    [Fact]
    public async Task Opening_a_file_hands_its_text_to_the_editor()
    {
        var session = await Open();
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "the text");
        var view = Show(session);

        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("a.txt")).DoubleClick();

        Assert.Equal("a.txt", view.Find("#editor-name").TextContent);
        view.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, i => i.Identifier == "ralfEditor.show" && (string?)i.Arguments[1] == "the text" && (string?)i.Arguments[2] == "a.txt"));
    }

    [Fact]
    public async Task An_edit_marks_the_file_dirty_and_Save_writes_it()
    {
        var session = await Open();
        var path = Path.Combine(session.Folder, "a.txt");
        File.WriteAllText(path, "one");
        var view = Show(session);
        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("a.txt")).DoubleClick();
        Assert.False(_commands.Enabled(Cmd.Save));

        var files = view.FindComponent<FilesView>();
        await view.InvokeAsync(() => files.Instance.OnEdited("two"));

        Assert.Contains("●", view.Find("#editor-name").TextContent);
        Assert.True(_commands.Enabled(Cmd.Save));
        Assert.True(_commands.Enabled(Cmd.Discard));
        Assert.Equal("one", File.ReadAllText(path));
        Run(view, Cmd.Save);
        Assert.Equal("two", File.ReadAllText(path));
        Assert.False(_commands.Enabled(Cmd.Save));
        Assert.DoesNotContain("●", view.Find("#editor-name").TextContent);
    }

    [Fact]
    public async Task Ctrl_S_in_the_editor_saves_with_the_text_the_editor_holds()
    {
        var session = await Open();
        var path = Path.Combine(session.Folder, "a.txt");
        File.WriteAllText(path, "one");
        var view = Show(session);
        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("a.txt")).DoubleClick();

        await view.InvokeAsync(() => view.FindComponent<FilesView>().Instance.OnSave("typed fast"));

        Assert.Equal("typed fast", File.ReadAllText(path));
    }

    [Fact]
    public async Task A_new_file_is_named_in_the_inline_form_and_appears_in_the_list()
    {
        var session = await Open();
        var view = Show(session);

        Run(view, Cmd.NewFile);
        view.Find("#files-input").Input("fresh.md");
        view.Find("#files-ask").Submit();

        Assert.Contains("fresh.md", Names(view));
        Assert.True(File.Exists(Path.Combine(session.Folder, "fresh.md")));
        Assert.Empty(view.FindAll("#files-ask"));
    }

    [Fact]
    public async Task Rename_starts_from_the_current_name()
    {
        var session = await Open();
        File.WriteAllText(Path.Combine(session.Folder, "old.txt"), "x");
        var view = Show(session);
        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("old.txt")).Click();

        Run(view, Cmd.Rename);
        Assert.Equal("old.txt", view.Find("#files-input").GetAttribute("value"));
        view.Find("#files-input").Input("new.txt");
        view.Find("#files-ask").Submit();

        Assert.Contains("new.txt", Names(view));
        Assert.DoesNotContain("old.txt", Names(view));
    }

    [Fact]
    public async Task The_selection_commands_are_off_until_something_is_selected()
    {
        var session = await Open();
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "x");
        var view = Show(session);

        foreach (var command in new[] { Cmd.Rename, Cmd.CopyTo, Cmd.MoveTo, Cmd.Delete }) Assert.False(_commands.Enabled(command));
        foreach (var command in new[] { Cmd.NewFile, Cmd.NewFolder, Cmd.Import }) Assert.True(_commands.Enabled(command));
        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("a.txt")).Click();
        foreach (var command in new[] { Cmd.Rename, Cmd.CopyTo, Cmd.MoveTo, Cmd.Delete }) Assert.True(_commands.Enabled(command));
    }

    [Fact]
    public async Task Delete_asks_first_and_a_no_keeps_the_file()
    {
        var session = await Open();
        var path = Path.Combine(session.Folder, "keep.txt");
        File.WriteAllText(path, "x");
        var view = Show(session);
        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("keep.txt")).Click();
        _dialogs.Answer = false;

        Run(view, Cmd.Delete);

        Assert.Contains(_dialogs.Questions, q => q.Contains("keep.txt") && q.Contains("Recycle Bin"));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Import_copies_the_chosen_files_into_the_folder()
    {
        var session = await Open();
        var outside = Path.Combine(Path.GetTempPath(), "ralf-import-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "from outside");
        _dialogs.PickedFiles.Add(outside);
        try
        {
            var view = Show(session);
            Run(view, Cmd.Import);

            Assert.Contains(Path.GetFileName(outside), Names(view));
            Assert.Equal("from outside", File.ReadAllText(Path.Combine(session.Folder, Path.GetFileName(outside))));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public async Task A_failure_is_shown_as_an_error_message()
    {
        var session = await Open();
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "x");
        var view = Show(session);

        Run(view, Cmd.NewFile);
        view.Find("#files-input").Input("a.txt");
        view.Find("#files-ask").Submit();

        Assert.Contains("already exists", view.Find("#files-message.error").TextContent);
    }

    [Fact]
    public async Task The_open_file_and_its_edits_survive_closing_and_reopening_the_view()
    {
        var session = await Open();
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "one");
        var view = Show(session);
        view.FindAll("#files-entries .entry").First(e => e.TextContent.Contains("a.txt")).DoubleClick();
        await view.InvokeAsync(() => view.FindComponent<FilesView>().Instance.OnEdited("unsaved"));

        view.Dispose();                                       // as when another tab is shown
        var again = Show(session);

        Assert.Contains("a.txt", again.Find("#editor-name").TextContent);
        Assert.Contains("●", again.Find("#editor-name").TextContent);
        Assert.Equal("unsaved", session.Workspace.Buffer);
    }

    public new void Dispose()
    {
        base.Dispose();
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
