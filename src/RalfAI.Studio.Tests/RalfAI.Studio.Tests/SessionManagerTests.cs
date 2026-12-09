using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RalfAI.Studio.Components;
using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

internal sealed class MemoryList : ISessionList
{
    public SavedSessions Saved { get; private set; } = new([], null);
    public int Saves { get; private set; }
    public SavedSessions Load() => Saved;
    public void Save(SavedSessions sessions) { Saved = sessions; Saves++; }
}

internal sealed class FakeDialogs : IDialogs
{
    public string? Picked { get; set; }
    public bool Answer { get; set; } = true;
    public List<string> Questions { get; } = [];
    public string? PickFolder() => Picked;
    public List<string> PickedFiles { get; } = [];
    public IReadOnlyList<string> PickFiles() => PickedFiles;
    public bool Confirm(string question) { Questions.Add(question); return Answer; }
    public StudioLayout? Font { get; set; }
    public StudioLayout? PickFont(StudioLayout current) => Font;
}

public sealed class SessionManagerTests : IDisposable
{
    private readonly List<string> _folders = [];

    private string NewFolder(string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-" + Guid.NewGuid().ToString("N")[..8], name);
        Directory.CreateDirectory(folder);
        _folders.Add(Path.GetDirectoryName(folder)!);
        return folder;
    }

    private SessionManager Manager(MemoryList list, List<string>? opened = null, Func<string, bool>? fails = null)
        => new(Sessions.Config(false), list, async folder =>
        {
            if (fails?.Invoke(folder) == true) throw new IOException("cannot open " + Path.GetFileName(folder));
            opened?.Add(folder);
            var engine = await AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel());
            return new SessionHost(engine);
        });

    [Fact]
    public async Task Opening_a_folder_adds_a_tab_makes_it_active_and_saves_the_list()
    {
        var list = new MemoryList();
        var manager = Manager(list);
        var a = NewFolder("alpha");
        var b = NewFolder("beta");

        await manager.OpenAsync(a);
        var second = await manager.OpenAsync(b);

        Assert.Equal(["alpha", "beta"], manager.Sessions.Select(s => s.Title));
        Assert.Same(second, manager.Active);
        Assert.Equal([a, b], list.Saved.Folders);
        Assert.Equal(b, list.Saved.Active);
    }

    [Fact]
    public async Task Opening_the_same_folder_again_shows_its_tab_instead_of_a_second_one()
    {
        var opened = new List<string>();
        var manager = Manager(new MemoryList(), opened);
        var a = NewFolder("alpha");
        var first = await manager.OpenAsync(a);
        await manager.OpenAsync(NewFolder("beta"));

        var again = await manager.OpenAsync(a.ToUpperInvariant() + Path.DirectorySeparatorChar);

        Assert.Same(first, again);
        Assert.Same(first, manager.Active);
        Assert.Equal(2, manager.Sessions.Count);
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public async Task Restore_brings_back_the_saved_sessions_in_order_with_the_active_tab()
    {
        var a = NewFolder("alpha");
        var b = NewFolder("beta");
        var c = NewFolder("gamma");
        var list = new MemoryList();
        list.Save(new SavedSessions([a, b, c], b));
        var manager = Manager(list);

        var failed = await manager.RestoreAsync();

        Assert.Empty(failed);
        Assert.Equal(["alpha", "beta", "gamma"], manager.Sessions.Select(s => s.Title));
        Assert.Equal("beta", manager.Active!.Title);
    }

    [Fact]
    public async Task Restore_skips_a_folder_that_is_gone_and_reports_one_that_cannot_open()
    {
        var a = NewFolder("alpha");
        var broken = NewFolder("broken");
        var gone = Path.Combine(Path.GetTempPath(), "ralf-studio-gone-" + Guid.NewGuid());
        var list = new MemoryList();
        list.Save(new SavedSessions([a, gone, broken], gone));
        var manager = Manager(list, fails: f => f.EndsWith("broken"));

        var failed = await manager.RestoreAsync();

        Assert.Equal(["alpha"], manager.Sessions.Select(s => s.Title));
        Assert.Equal("alpha", manager.Active!.Title);                 // the saved active tab is gone: the first one is shown
        Assert.Single(failed);
        Assert.Contains("cannot open broken", failed[0]);
        Assert.Equal([a], list.Saved.Folders);                        // the list is rewritten without them
    }

    [Fact]
    public async Task Restore_with_nothing_saved_leaves_the_window_empty()
    {
        var manager = Manager(new MemoryList());
        Assert.Empty(await manager.RestoreAsync());
        Assert.Empty(manager.Sessions);
        Assert.Null(manager.Active);
    }

    [Fact]
    public async Task Closing_the_active_tab_shows_its_neighbour_and_saves()
    {
        var list = new MemoryList();
        var manager = Manager(list);
        var a = await manager.OpenAsync(NewFolder("alpha"));
        var b = await manager.OpenAsync(NewFolder("beta"));
        var c = await manager.OpenAsync(NewFolder("gamma"));
        manager.Activate(b);

        manager.Close(b);

        Assert.Same(a, manager.Active);
        Assert.Equal(["alpha", "gamma"], manager.Sessions.Select(s => s.Title));
        Assert.Equal(2, list.Saved.Folders.Count);
        manager.Close(c);
        Assert.Same(a, manager.Active);                               // closing another tab does not change the shown one
        manager.Close(a);
        Assert.Null(manager.Active);
        Assert.Empty(list.Saved.Folders);
    }

    [Fact]
    public async Task Closing_a_tab_interrupts_its_running_request()
    {
        var manager = Manager(new MemoryList());
        var gate = new TaskCompletionSource();
        var folder = NewFolder("stuck");
        var engine = await AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel(gate: gate));
        var session = new SessionHost(engine);
        manager.Add(session);
        session.Send("never ends");

        manager.Close(session);
        await session.Running.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(SessionState.Idle, session.State);
    }

    [Fact]
    public async Task A_change_in_any_session_reaches_the_window()
    {
        var manager = Manager(new MemoryList());
        var a = await manager.OpenAsync(NewFolder("alpha"));
        await manager.OpenAsync(NewFolder("beta"));          // alpha is now in the background
        var raised = 0;
        manager.Changed += () => Interlocked.Increment(ref raised);

        a.Send("hi");
        await a.Running;

        Assert.True(raised >= 2);
    }

    [Fact]
    public void The_list_survives_a_restart_and_a_damaged_file_means_an_empty_list()
    {
        var file = Path.Combine(NewFolder("state"), "studio-sessions.json");
        var list = new JsonSessionList(file);
        Assert.Empty(list.Load().Folders);

        list.Save(new SavedSessions(["C:\\one", "D:\\two"], "D:\\two"));
        var loaded = new JsonSessionList(file).Load();
        Assert.Equal(["C:\\one", "D:\\two"], loaded.Folders);
        Assert.Equal("D:\\two", loaded.Active);

        File.WriteAllText(file, "{ not json");
        Assert.Empty(list.Load().Folders);
    }

    public void Dispose()
    {
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed class TabBarTests : TestContext, IDisposable
{
    private readonly List<string> _folders = [];
    private readonly MemoryList _list = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly SessionManager _manager;

    public TabBarTests()
    {
        _manager = new SessionManager(Sessions.Config(false), _list, async folder =>
        {
            var engine = await AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel());
            return new SessionHost(engine);
        });
        Services.AddSingleton(_manager);
        Services.AddSingleton<IDialogs>(_dialogs);
        Services.AddSingleton(new StudioCommands(_manager, _dialogs));
        Services.AddSingleton(new LayoutService(new MemoryLayout()));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private string NewFolder(string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-" + Guid.NewGuid().ToString("N")[..8], name);
        Directory.CreateDirectory(folder);
        _folders.Add(Path.GetDirectoryName(folder)!);
        return folder;
    }

    [Fact]
    public void With_no_session_the_window_offers_to_open_a_folder()
    {
        var view = RenderComponent<App>();

        Assert.Empty(view.FindAll(".tab"));
        Assert.Contains("No session open", view.Markup);
        Assert.NotNull(view.Find("#add-session"));
    }

    [Fact]
    public async Task Each_session_is_a_tab_and_the_active_one_is_shown()
    {
        await _manager.OpenAsync(NewFolder("alpha"));
        await _manager.OpenAsync(NewFolder("beta"));

        var view = RenderComponent<App>();

        Assert.Equal(["alpha", "beta"], view.FindAll(".tab .tab-title").Select(t => t.TextContent));
        Assert.Contains("active", view.FindAll(".tab").ToArray()[1].ClassList);
        Assert.Equal("beta", _manager.Active!.Title);
    }

    [Fact]
    public async Task Clicking_a_tab_shows_that_session_and_keeps_the_draft_of_each()
    {
        await _manager.OpenAsync(NewFolder("alpha"));
        await _manager.OpenAsync(NewFolder("beta"));
        var view = RenderComponent<App>();

        view.Find("#prompt").Input("draft for beta");
        view.FindAll(".tab").ToArray()[0].Click();
        Assert.Equal("alpha", _manager.Active!.Title);
        Assert.Equal("", view.Find("#prompt").GetAttribute("value") ?? "");

        view.FindAll(".tab").ToArray()[1].Click();
        Assert.Equal("draft for beta", view.Find("#prompt").GetAttribute("value"));
    }

    [Fact]
    public async Task The_tab_shows_what_the_session_is_doing()
    {
        var gate = new TaskCompletionSource();
        var folder = NewFolder("busy");
        var engine = await AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel(gate: gate));
        var busy = new SessionHost(engine);
        _manager.Add(busy);
        await _manager.OpenAsync(NewFolder("other"));         // the busy one goes to the background
        var view = RenderComponent<App>();
        Assert.Contains("idle", view.FindAll(".tab").ToArray()[0].ClassList);

        busy.Send("work");

        view.WaitForAssertion(() => Assert.Contains("working", view.FindAll(".tab").ToArray()[0].ClassList));
        gate.SetResult();
        await busy.Running;
        view.WaitForAssertion(() => Assert.Contains("idle", view.FindAll(".tab").ToArray()[0].ClassList));
    }

    [Fact]
    public void Plus_opens_the_chosen_folder_in_a_new_tab_and_cancel_does_nothing()
    {
        var view = RenderComponent<App>();

        _dialogs.Picked = null;
        view.Find("#add-session").Click();
        Assert.Empty(view.FindAll(".tab"));

        _dialogs.Picked = NewFolder("chosen");
        view.Find("#add-session").Click();
        view.WaitForState(() => view.FindAll(".tab").Count == 1);
        Assert.Equal("chosen", view.Find(".tab .tab-title").TextContent);
    }

    [Fact]
    public async Task Closing_an_idle_tab_asks_nothing_and_a_working_one_asks_first()
    {
        var gate = new TaskCompletionSource();
        await _manager.OpenAsync(NewFolder("alpha"));
        var engine = await AgentEngine.CreateAsync(Sessions.Config(false), NewFolder("busy"), "test", new FakeContext(), new FakeModel(gate: gate));
        var busy = new SessionHost(engine);
        _manager.Add(busy);
        var view = RenderComponent<App>();

        busy.Send("work");
        view.WaitForAssertion(() => Assert.Contains("working", view.FindAll(".tab").ToArray()[1].ClassList));
        _dialogs.Answer = false;
        await CloseTab(view, 1);
        Assert.Equal(2, _manager.Sessions.Count);                     // refused: still open
        Assert.Contains("still working", Assert.Single(_dialogs.Questions));

        _dialogs.Answer = true;
        await CloseTab(view, 1);
        await busy.Running.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(_manager.Sessions);

        await CloseTab(view, 0);                                      // idle: no question
        Assert.Equal(2, _dialogs.Questions.Count);
        Assert.Empty(_manager.Sessions);
    }

    // The page redraws on its own while a session works: find and click in one step, so the handler cannot go stale in between.
    private static Task CloseTab(IRenderedComponent<App> view, int index)
        => view.InvokeAsync(() => view.FindAll(".tab-close").ToArray()[index].Click());

    public new void Dispose()
    {
        base.Dispose();
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
