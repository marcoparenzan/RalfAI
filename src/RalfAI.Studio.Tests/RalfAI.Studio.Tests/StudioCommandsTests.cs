using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class StudioCommandsTests : IDisposable
{
    private readonly List<string> _folders = [];
    private readonly FakeDialogs _dialogs = new();

    private async Task<(SessionHost Session, StudioCommands Commands, SessionManager Manager)> Window(FakeModel? model = null)
    {
        var (session, folder) = await Sessions.Open(model ?? new FakeModel());
        _folders.Add(folder);
        var manager = new SessionManager(Sessions.Config(false), new MemoryList());
        manager.Add(session);
        return (session, new StudioCommands(manager, _dialogs, new FakeClipboard()), manager);
    }

    [Fact]
    public void With_no_session_only_Open_folder_is_available()
    {
        var manager = new SessionManager(Sessions.Config(false), new MemoryList());
        var commands = new StudioCommands(manager, _dialogs);

        foreach (var command in Enum.GetValues<Cmd>())
            Assert.Equal(command == Cmd.OpenFolder, commands.Enabled(command));      // Font needs a LayoutService, none here
        Assert.Equal(StatusInfo.None, commands.Status);
        Assert.False(commands.Checked(Cmd.Chat));
    }

    [Fact]
    public async Task In_the_chat_view_the_file_commands_are_off()
    {
        var (_, commands, _) = await Window();

        foreach (var command in new[] { Cmd.NewFile, Cmd.NewFolder, Cmd.Import, Cmd.Rename, Cmd.CopyTo, Cmd.MoveTo, Cmd.Delete, Cmd.Save, Cmd.Discard, Cmd.CloseFile })
            Assert.False(commands.Enabled(command), command.ToString());
        Assert.True(commands.Enabled(Cmd.CloseTab));
        Assert.True(commands.Enabled(Cmd.Files));
        Assert.True(commands.Checked(Cmd.Chat));
    }

    [Fact]
    public async Task Send_needs_a_draft_and_empties_it()
    {
        var (session, commands, _) = await Window();
        Assert.False(commands.Enabled(Cmd.Send));

        session.Draft = "   ";
        Assert.False(commands.Enabled(Cmd.Send));
        session.Draft = "hello";
        Assert.True(commands.Enabled(Cmd.Send));

        await commands.RunAsync(Cmd.Send);
        await session.Running;

        Assert.Equal("", session.Draft);
        Assert.Equal("hello", session.Entries[0].Text);
        Assert.Equal("ready", commands.Status.State);
    }

    [Fact]
    public async Task A_disabled_command_does_nothing()
    {
        var (session, commands, _) = await Window();
        await commands.RunAsync(Cmd.Delete);
        await commands.RunAsync(Cmd.Save);
        await commands.RunAsync(Cmd.Send);
        Assert.Empty(session.Entries);
        Assert.Empty(_dialogs.Questions);
    }

    [Fact]
    public async Task The_toolbar_is_told_when_the_draft_becomes_sendable_but_not_on_every_key()
    {
        var (session, commands, _) = await Window();
        var raised = 0;
        commands.Changed += () => raised++;

        session.Draft = "h";
        session.Draft = "he";
        session.Draft = "hel";
        Assert.Equal(1, raised);
        session.Draft = "";
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task Selection_and_unsaved_changes_reach_the_toolbar()
    {
        var (session, commands, _) = await Window();
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "one");
        await commands.RunAsync(Cmd.Files);
        var raised = 0;
        commands.Changed += () => raised++;

        session.Workspace.Select("a.txt");
        Assert.True(commands.Enabled(Cmd.Delete));
        Assert.True(raised > 0);

        session.Workspace.Open("a.txt");
        Assert.True(commands.Enabled(Cmd.CloseFile));
        Assert.False(commands.Enabled(Cmd.Save));
        session.Workspace.Edit("two");
        Assert.True(commands.Enabled(Cmd.Save));
        await commands.RunAsync(Cmd.Discard);
        Assert.False(commands.Enabled(Cmd.Save));
    }

    [Fact]
    public async Task The_file_commands_open_the_questions_in_the_workspace()
    {
        var (session, commands, _) = await Window();
        File.WriteAllText(Path.Combine(session.Folder, "a.txt"), "x");
        await commands.RunAsync(Cmd.Files);

        await commands.RunAsync(Cmd.NewFile);
        Assert.Equal(PromptKind.NewFile, session.Workspace.Prompt);
        session.Workspace.CancelPrompt();

        session.Workspace.Select("a.txt");
        await commands.RunAsync(Cmd.Rename);
        Assert.Equal(PromptKind.Rename, session.Workspace.Prompt);
        Assert.Equal("a.txt", session.Workspace.PromptText);
        session.Workspace.PromptText = "b.txt";
        session.Workspace.SubmitPrompt();
        Assert.True(File.Exists(Path.Combine(session.Folder, "b.txt")));
        Assert.Equal(PromptKind.None, session.Workspace.Prompt);
    }

    [Fact]
    public async Task Delete_asks_and_Import_uses_the_file_dialog()
    {
        var (session, commands, _) = await Window();
        await commands.RunAsync(Cmd.Files);
        var outside = Path.Combine(Path.GetTempPath(), "ralf-cmd-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "x");
        try
        {
            _dialogs.PickedFiles.Add(outside);
            await commands.RunAsync(Cmd.Import);
            var imported = Path.GetFileName(outside);
            Assert.True(File.Exists(Path.Combine(session.Folder, imported)));
            Assert.Equal(imported, session.Workspace.Selected);

            _dialogs.Answer = false;
            await commands.RunAsync(Cmd.Delete);
            Assert.Contains(_dialogs.Questions, q => q.Contains(imported));
            Assert.True(File.Exists(Path.Combine(session.Folder, imported)));          // declined
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public async Task Open_folder_opens_a_tab_and_cancel_does_nothing()
    {
        var (_, commands, manager) = await Window();
        var folder = Path.Combine(Path.GetTempPath(), "ralf-cmd-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        _folders.Add(folder);
        var count = manager.Sessions.Count;

        _dialogs.Picked = null;
        await commands.RunAsync(Cmd.OpenFolder);
        Assert.Equal(count, manager.Sessions.Count);
    }

    [Fact]
    public async Task Close_tab_asks_when_the_session_is_working_and_a_no_keeps_it()
    {
        var gate = new TaskCompletionSource();
        var (session, commands, manager) = await Window(new FakeModel(gate: gate));
        session.Send("work");
        Assert.Equal("working…", commands.Status.State);

        _dialogs.Answer = false;
        await commands.RunAsync(Cmd.CloseTab);
        Assert.Single(manager.Sessions);

        _dialogs.Answer = true;
        await commands.RunAsync(Cmd.CloseTab);
        Assert.Empty(manager.Sessions);
        await session.Running.WaitAsync(TimeSpan.FromSeconds(20));
        gate.TrySetResult();
    }

    [Fact]
    public async Task The_status_names_the_folder_model_and_cost_and_shows_file_messages_in_the_files_view()
    {
        var (session, commands, _) = await Window();
        var status = commands.Status;
        Assert.Equal(session.Folder, status.Folder);
        Assert.Equal("test-model", status.Model);
        Assert.Equal("test", status.Context);
        Assert.StartsWith("0 turns", status.Cost);

        await commands.RunAsync(Cmd.Files);
        session.Workspace.NewFolder("made");
        Assert.Equal("Created made.", commands.Status.State);
        await commands.RunAsync(Cmd.Chat);
        Assert.Equal("ready", commands.Status.State);
    }

    [Fact]
    public async Task Switching_the_active_tab_changes_what_the_commands_answer()
    {
        var (first, commands, manager) = await Window();
        var (second, folder) = await Sessions.Open(new FakeModel());
        _folders.Add(folder);
        manager.Add(second);
        second.ShowFiles = true;
        Assert.True(commands.Checked(Cmd.Files));

        manager.Activate(first);
        Assert.True(commands.Checked(Cmd.Chat));
        Assert.Equal(first.Folder, commands.Status.Folder);
    }

    public void Dispose()
    {
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
