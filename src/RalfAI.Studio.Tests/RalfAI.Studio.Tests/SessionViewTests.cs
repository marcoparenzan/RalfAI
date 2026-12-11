using Bunit;
using RalfAI.Studio.Components;
using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class SessionViewTests : TestContext, IDisposable
{
    private readonly List<string> _folders = [];

    public SessionViewTests() => JSInterop.Mode = JSRuntimeMode.Loose;   // the prompt's key handling is page script

    private async Task<SessionHost> Open(Microsoft.Extensions.AI.IChatClient model, bool shell = false)
    {
        var (session, folder) = await Sessions.Open(model, shell);
        _folders.Add(folder);
        return session;
    }

    private static Task Run(IRenderedComponent<SessionView> view, StudioCommands commands, Cmd command)
        => view.InvokeAsync(() => commands.RunAsync(command));

    [Fact]
    public async Task The_page_is_a_scrolling_conversation_above_a_fixed_prompt_and_the_rest_is_native()
    {
        var session = await Open(new FakeModel());
        var commands = Studio.Commands(session);

        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        // No buttons, header or status line in the page: those are the window's toolbar and status bar.
        Assert.Equal(["MAIN", "FOOTER"], view.Find(".frame").Children.Select(c => c.TagName));
        Assert.Empty(view.FindAll("button"));
        Assert.NotNull(view.Find("#prompt"));
        var status = commands.Status;
        Assert.Equal("ready", status.State);
        Assert.Equal(session.Folder, status.Folder);
        Assert.Equal("test-model", status.Model);
    }

    [Fact]
    public async Task Sending_shows_the_question_and_the_rendered_answer()
    {
        var session = await Open(new FakeModel());
        var commands = Studio.Commands(session);
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));
        Assert.False(commands.Enabled(Cmd.Send));                 // nothing typed yet

        view.Find("#prompt").Input("**hi**");
        Assert.True(commands.Enabled(Cmd.Send));
        await Run(view, commands, Cmd.Send);
        await session.Running;
        view.WaitForAssertion(() => Assert.Contains("hello", view.Find("#messages").TextContent));

        Assert.Contains("**hi**", view.Find("#messages .bubble").TextContent);
        Assert.Equal("", view.Find("#prompt").GetAttribute("value") ?? "");
        Assert.False(commands.Enabled(Cmd.Send));
    }

    [Fact]
    public async Task Shift_Enter_in_the_prompt_sends_the_text_it_carries()
    {
        var session = await Open(new FakeModel());
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        await view.InvokeAsync(() => view.Instance.SendFromKey("typed and sent"));
        await session.Running;

        Assert.Equal("typed and sent", session.Entries[0].Text);
        Assert.Equal("", session.Draft);
    }

    [Fact]
    public async Task While_working_the_prompt_is_locked_Send_is_off_and_Stop_is_on()
    {
        var gate = new TaskCompletionSource();
        var session = await Open(new FakeModel(gate: gate));
        var commands = Studio.Commands(session);
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        view.Find("#prompt").Input("go");
        await Run(view, commands, Cmd.Send);

        Assert.True(commands.Enabled(Cmd.Stop));
        Assert.False(commands.Enabled(Cmd.Send));
        Assert.False(commands.Enabled(Cmd.Attach));
        view.WaitForAssertion(() => Assert.True(view.Find("#prompt").HasAttribute("disabled")));
        Assert.NotEqual("ready", commands.Status.State);       // "working…" or what the engine reports it is doing

        await Run(view, commands, Cmd.Stop);
        await session.Running;
        Assert.False(commands.Enabled(Cmd.Stop));
        Assert.Equal("ready", commands.Status.State);
        gate.TrySetResult();
    }

    [Fact]
    public async Task A_pending_command_shows_the_card_and_a_button_answers_it()
    {
        var session = await Open(new FakeModel(askShell: true), shell: true);
        var commands = Studio.Commands(session);
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        view.Find("#prompt").Input("run");
        await Run(view, commands, Cmd.Send);
        view.WaitForAssertion(() => Assert.Contains("Write-Output ok", view.Find("#permission-command").TextContent), TimeSpan.FromSeconds(20));
        Assert.Equal("waiting for your answer…", commands.Status.State);

        view.Find("#permission-allow-once").Click();
        await session.Running;
        view.WaitForAssertion(() => Assert.Empty(view.FindAll("#permission-command")));
        Assert.Contains("done", view.Find("#messages").TextContent);
    }

    [Fact]
    public void Images_in_the_session_folder_are_embedded_and_other_paths_are_not()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-img-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        _folders.Add(folder);
        File.WriteAllBytes(Path.Combine(folder, "sub", "a.png"), [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");

        Assert.StartsWith("data:image/png;base64,", RichMarkdown.InlineImage(folder, "sub/a.png"));
        Assert.Null(RichMarkdown.InlineImage(folder, "../outside.png"));
        Assert.Null(RichMarkdown.InlineImage(folder, "https://example.com/a.png"));
        Assert.Null(RichMarkdown.InlineImage(folder, "C:/Windows/x.png"));
        Assert.Null(RichMarkdown.InlineImage(folder, "notes.txt"));
        Assert.Null(RichMarkdown.InlineImage(folder, "missing.png"));
        Assert.Contains("data:image/png;base64,", RichMarkdown.Render("![a](sub/a.png)", folder));
    }

    [Fact]
    public void Rendered_markdown_drops_scripts_and_raw_html()
    {
        var html = RichMarkdown.Render("hi <script>alert(1)</script> <img src=x onerror=alert(1)> [x](javascript:alert(1))");

        // Raw HTML is shown as escaped text, never as a tag; a javascript: link is not a link.
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("href=\"javascript:", html);
    }

    public new void Dispose()
    {
        base.Dispose();
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
