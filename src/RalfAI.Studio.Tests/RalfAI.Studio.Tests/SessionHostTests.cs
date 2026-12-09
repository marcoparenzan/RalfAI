using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class SessionHostTests : IDisposable
{
    private readonly List<string> _folders = [];

    private async Task<SessionHost> Open(Microsoft.Extensions.AI.IChatClient model, bool shell = false)
    {
        var (session, folder) = await Sessions.Open(model, shell);
        _folders.Add(folder);
        return session;
    }

    [Fact]
    public async Task A_request_adds_the_question_and_the_answer_and_returns_to_idle()
    {
        var session = await Open(new FakeModel());
        var changes = 0;
        session.Changed += () => Interlocked.Increment(ref changes);

        Assert.True(session.Send("  hi  "));
        await session.Running;

        Assert.Equal(SessionState.Idle, session.State);
        Assert.Equal([EntryKind.User, EntryKind.Assistant], session.Entries.Select(e => e.Kind));
        Assert.Equal("hi", session.Entries[0].Text);
        Assert.Equal("hello", session.Entries[1].Text);
        Assert.True(changes >= 3);
        Assert.Equal("", session.Streaming);
    }

    [Fact]
    public async Task An_empty_request_is_ignored()
    {
        var session = await Open(new FakeModel());
        Assert.False(session.Send("   "));
        Assert.Empty(session.Entries);
    }

    [Fact]
    public async Task A_second_request_is_refused_while_one_is_running()
    {
        var gate = new TaskCompletionSource();
        var session = await Open(new FakeModel(gate: gate));

        Assert.True(session.Send("first"));
        Assert.Equal(SessionState.Working, session.State);
        Assert.False(session.Send("second"));

        gate.SetResult();
        await session.Running;
        Assert.Equal(2, session.Entries.Count);          // first question and its answer only
    }

    [Fact]
    public async Task Cancel_interrupts_the_request_and_the_session_is_usable_again()
    {
        var gate = new TaskCompletionSource();           // never opened: the model is stuck
        var session = await Open(new FakeModel(gate: gate));

        session.Send("stuck");
        session.Cancel();
        await session.Running;

        Assert.Equal(SessionState.Idle, session.State);
        Assert.Contains(session.Entries, e => e.Kind == EntryKind.Info && e.Text == "Interrupted.");
        Assert.True(session.Send("again"));
        await session.Running;
        Assert.Equal("hello", session.Entries.Last().Text);
    }

    [Fact]
    public async Task A_command_that_needs_approval_waits_for_the_answer()
    {
        var session = await Open(new FakeModel(askShell: true), shell: true);
        var asked = new TaskCompletionSource();
        session.Changed += () => { if (session.PendingPermission is not null) asked.TrySetResult(); };

        session.Send("run it");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(SessionState.WaitingPermission, session.State);
        Assert.Equal("Shell_Run", session.PendingPermission!.ToolName);
        Assert.EndsWith(" Write-Output ok", session.PendingPermission.Command);

        session.Answer(PermissionAnswer.AllowOnce);
        await session.Running;

        Assert.Null(session.PendingPermission);
        Assert.Equal("done", session.Entries.Last().Text);
        Assert.Contains(session.Entries, e => e.Kind == EntryKind.Tool);
    }

    [Fact]
    public async Task Denying_a_command_lets_the_request_finish()
    {
        var session = await Open(new FakeModel(askShell: true), shell: true);
        var asked = new TaskCompletionSource();
        session.Changed += () => { if (session.PendingPermission is not null) asked.TrySetResult(); };

        session.Send("run it");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        session.Answer(PermissionAnswer.Deny);
        await session.Running;

        Assert.Equal(SessionState.Idle, session.State);
        Assert.DoesNotContain(session.Entries, e => e.Kind == EntryKind.Error);
    }

    [Fact]
    public async Task Cancelling_while_a_question_is_pending_answers_no()
    {
        var session = await Open(new FakeModel(askShell: true), shell: true);
        var asked = new TaskCompletionSource();
        session.Changed += () => { if (session.PendingPermission is not null) asked.TrySetResult(); };

        session.Send("run it");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        session.Cancel();
        await session.Running.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(SessionState.Idle, session.State);
        Assert.Null(session.PendingPermission);
    }

    [Fact]
    public async Task The_tab_title_is_the_folder_name()
    {
        var session = await Open(new FakeModel());
        Assert.StartsWith("ralf-studio-test-", session.Title);
    }

    [Fact]
    public async Task The_manager_shows_the_session_it_was_given()
    {
        var session = await Open(new FakeModel());
        var manager = new SessionManager(Sessions.Config(false), new MemoryList());
        var raised = 0;
        manager.Changed += () => raised++;

        manager.Add(session);

        Assert.Same(session, manager.Active);
        Assert.Equal(1, raised);
    }

    public void Dispose()
    {
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
