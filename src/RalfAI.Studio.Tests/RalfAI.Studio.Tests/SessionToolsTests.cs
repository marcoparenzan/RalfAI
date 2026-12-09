using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class SessionToolsTests : IDisposable
{
    private readonly List<string> _folders = [];
    private readonly SessionManager _manager = new(Sessions.Config(false), new MemoryList());
    private static readonly SessionToolsOptions Defaults = new(true, 5, 15, 8000);

    private async Task<(SessionHost Host, SessionTools Tools)> Tab(string name, FakeModel? model = null, bool shell = false, SessionToolsOptions? options = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-test-" + Guid.NewGuid(), name);
        Directory.CreateDirectory(folder);
        _folders.Add(Path.GetDirectoryName(folder)!);
        var tools = new SessionTools(_manager, options ?? Defaults);
        var engine = await AgentEngine.CreateAsync(Sessions.Config(shell), folder, "test", new FakeContext(), model ?? new FakeModel(), "test-model", tools.Tools);
        var host = new SessionHost(engine) { Links = tools };
        tools.Bind(host);
        _manager.Add(host);
        return (host, tools);
    }

    [Fact]
    public async Task List_shows_the_other_tabs_and_not_itself()
    {
        var (_, tools) = await Tab("master");
        Assert.Contains("No other session", tools.List());

        await Tab("worker");
        var list = tools.List();
        Assert.Contains("worker", list);
        Assert.Contains("idle", list);
        Assert.DoesNotContain("master", list.Replace("ralf-studio-test", ""));
    }

    [Fact]
    public async Task Send_puts_the_message_in_the_other_tab_and_returns_its_answer()
    {
        var childModel = new FakeModel(answer: "the report is ready");
        var (master, tools) = await Tab("master");
        var (child, _) = await Tab("worker", childModel);

        var result = await tools.Send("worker", "write the report");

        Assert.Equal("worker answered:\nthe report is ready", result);
        Assert.Equal("write the report", childModel.LastUser.Text);
        var shown = child.Entries.First(e => e.Kind == EntryKind.User);
        Assert.Equal("write the report", shown.Text);
        Assert.Equal("from master", shown.Details);
        Assert.Null(child.DrivenBy);                                    // the request is over
        Assert.Equal(SessionState.Idle, child.State);
        Assert.Equal(SessionState.Idle, master.State);
    }

    [Fact]
    public async Task A_master_request_reaches_the_child_through_the_engine_tool_call()
    {
        var call = ("Session_Send", new Dictionary<string, object?> { ["session"] = "worker", ["message"] = "do it" });
        var (master, _) = await Tab("master", new FakeModel(call: call));
        var (child, _) = await Tab("worker", new FakeModel(answer: "done by worker"));

        Assert.True(master.Send("ask the worker"));
        await master.Running;

        Assert.Contains(child.Entries, e => e.Kind == EntryKind.Assistant && e.Text == "done by worker");
        Assert.Equal("done", master.Entries.Last(e => e.Kind == EntryKind.Assistant).Text);
        Assert.Contains(master.Entries, e => e.Kind == EntryKind.Tool);          // the hand-off is visible in the master
    }

    [Fact]
    public async Task Unknown_ambiguous_and_busy_sessions_are_refused_with_a_reason()
    {
        var gate = new TaskCompletionSource();
        var (_, tools) = await Tab("master");
        var (busy, _) = await Tab("busy-one", new FakeModel(gate: gate));
        await Tab("busy-two");

        Assert.StartsWith("ERROR: no other session is called 'nobody'", await tools.Send("nobody", "hi"));
        Assert.Contains("matches 2 sessions", await tools.Send("busy", "hi"));            // a prefix that fits both

        busy.Send("work");
        Assert.Contains("is busy", await tools.Send("busy-one", "hi"));
        gate.SetResult();
        await busy.Running;
    }

    [Fact]
    public async Task The_number_of_messages_per_request_is_capped_and_a_new_request_starts_again()
    {
        var (master, tools) = await Tab("master", options: new SessionToolsOptions(true, 2, 15, 8000));
        await Tab("worker");

        Assert.StartsWith("worker answered", await tools.Send("worker", "one"));
        Assert.StartsWith("worker answered", await tools.Send("worker", "two"));
        Assert.StartsWith("ERROR: at most 2 messages", await tools.Send("worker", "three"));

        master.Send("next request");                       // the user's own request: the count starts again
        await master.Running;
        Assert.StartsWith("worker answered", await tools.Send("worker", "four"));
    }

    [Fact]
    public async Task A_tab_that_is_being_driven_cannot_drive_another()
    {
        var gate = new TaskCompletionSource();
        var (_, masterTools) = await Tab("master");
        var (middle, middleTools) = await Tab("middle", new FakeModel(gate: gate));
        await Tab("third");

        var pending = masterTools.Send("middle", "go");                 // middle is working on master's request
        await Task.Delay(100);
        Assert.NotNull(middle.DrivenBy);
        Assert.Contains("being driven by master", await middleTools.Send("third", "and you?"));
        gate.SetResult();
        Assert.StartsWith("middle answered", await pending);
    }

    [Fact]
    public async Task Stop_on_the_master_stops_the_child_it_was_waiting_for()
    {
        var gate = new TaskCompletionSource();
        var (_, tools) = await Tab("master");
        var (child, _) = await Tab("worker", new FakeModel(gate: gate));
        using var stop = new CancellationTokenSource();

        var pending = tools.Send("worker", "long job", stop.Token);
        await Task.Delay(100);
        Assert.Equal(SessionState.Working, child.State);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        await child.Running;
        Assert.Contains(child.Entries, e => e.Text == "Interrupted.");
    }

    [Fact]
    public async Task The_childs_permission_question_waits_for_the_user_in_the_child_tab()
    {
        var (_, tools) = await Tab("master");
        var (child, _) = await Tab("worker", new FakeModel(askShell: true), shell: true);

        var pending = tools.Send("worker", "run something");
        for (var i = 0; i < 100 && child.State != SessionState.WaitingPermission; i++) await Task.Delay(50);
        Assert.Equal(SessionState.WaitingPermission, child.State);
        Assert.False(pending.IsCompleted);                              // the master cannot answer for the user

        child.Answer(PermissionAnswer.AllowOnce);
        Assert.StartsWith("worker answered", await pending);
    }

    [Fact]
    public async Task Read_shows_the_end_of_the_conversation_and_the_reply_is_cut_at_the_limit()
    {
        var (_, tools) = await Tab("master", options: new SessionToolsOptions(true, 5, 15, 60));
        var (child, _) = await Tab("worker", new FakeModel(answer: new string('x', 500)));
        child.Send("first");
        await child.Running;

        var read = tools.Read("worker", 5);
        Assert.StartsWith("worker - idle", read);
        Assert.Contains("[user] first", read);
        Assert.Contains("cut at 60 characters", read);
    }

    [Fact]
    public async Task With_sessions_turned_off_there_are_no_tools()
    {
        var (_, tools) = await Tab("master", options: new SessionToolsOptions(false, 5, 15, 8000));
        Assert.Empty(tools.Tools);
        Assert.Equal(3, new SessionTools(_manager, Defaults).Tools.Count);
        Assert.False(SessionToolsOptions.FromConfig(Sessions.Config(false, new() { ["Sessions:Enabled"] = "false" })).Enabled);
        Assert.True(SessionToolsOptions.FromConfig(Sessions.Config(false)).Enabled);          // on unless the config says otherwise
        Assert.Equal(5, SessionToolsOptions.FromConfig(Sessions.Config(false)).MaxSendsPerTurn);
    }

    public void Dispose()
    {
        foreach (var folder in _folders)
            try { Directory.Delete(folder, true); } catch (IOException) { }
    }
}
