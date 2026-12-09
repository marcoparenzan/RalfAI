using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RalfAI.Studio.Components;
using RalfAI.Studio.Services;
using SkiaSharp;

namespace RalfAI.Studio.Tests;

internal sealed class FakeClipboard : IClipboardSource
{
    public List<string> Paths { get; } = [];
    public byte[]? Png { get; set; }
    public IReadOnlyList<string> Files() => Paths;
    public byte[]? ImagePng() => Png;
}

public sealed class AttachmentTests : TestContext, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ralf-attach-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "ralf-attach-outside-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClipboard _clipboard = new();
    private readonly List<string> _folders = [];

    public AttachmentTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IClipboardSource>(_clipboard);
        Services.AddSingleton<IDialogs>(new FakeDialogs());
    }

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(4, 4);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private string Outside(string name, string content = "x")
    {
        var path = Path.Combine(_outside, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ── ClipboardAttachments ─────────────────────────────────────────────────

    [Fact]
    public void A_file_from_elsewhere_is_copied_under_ralfai_attachments()
    {
        _clipboard.Paths.Add(Outside("notes.txt", "hello"));

        var result = ClipboardAttachments.Read(_clipboard, _root);

        var a = Assert.Single(result.Added);
        Assert.Equal(".ralfai/attachments/notes.txt", a.RelativePath);
        Assert.False(a.IsImage);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(_root, ".ralfai", "attachments", "notes.txt")));
        Assert.True(File.Exists(Path.Combine(_outside, "notes.txt")));    // copied, not moved
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void A_file_already_in_the_folder_is_used_where_it_is()
    {
        var path = Path.Combine(_root, "src", "a.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "class A {}");
        _clipboard.Paths.Add(path);

        var a = Assert.Single(ClipboardAttachments.Read(_clipboard, _root).Added);

        Assert.Equal("src/a.cs", a.RelativePath);
        Assert.False(Directory.Exists(Path.Combine(_root, ".ralfai")));
    }

    [Fact]
    public void A_name_that_is_taken_gets_a_number()
    {
        _clipboard.Paths.Add(Outside("a.txt", "one"));
        ClipboardAttachments.Read(_clipboard, _root);
        var again = ClipboardAttachments.Read(_clipboard, _root).Added.Single();
        Assert.Equal(".ralfai/attachments/a (2).txt", again.RelativePath);
    }

    [Fact]
    public void Several_files_a_folder_and_a_missing_file_are_each_handled()
    {
        _clipboard.Paths.AddRange([Outside("a.txt"), Outside("pic.png"), _outside, Path.Combine(_outside, "gone.txt")]);

        var result = ClipboardAttachments.Read(_clipboard, _root);

        Assert.Equal(["a.txt", "pic.png"], result.Added.Select(a => a.Name));
        Assert.True(result.Added[1].IsImage);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(result.Warnings, w => w.Contains("folders are not attached"));
        Assert.Contains(result.Warnings, w => w.Contains("gone.txt"));
    }

    [Fact]
    public void A_file_over_the_limit_is_refused()
    {
        var path = Path.Combine(_outside, "big.bin");
        using (var stream = File.Create(path)) stream.SetLength(ClipboardAttachments.MaxFileBytes + 1);
        _clipboard.Paths.Add(path);

        var result = ClipboardAttachments.Read(_clipboard, _root);

        Assert.Empty(result.Added);
        Assert.Contains("limit", Assert.Single(result.Warnings));
    }

    [Fact]
    public void A_picture_on_the_clipboard_is_saved_as_a_png()
    {
        _clipboard.Png = Png();

        var a = Assert.Single(ClipboardAttachments.Read(_clipboard, _root).Added);

        Assert.True(a.IsImage);
        Assert.StartsWith(".ralfai/attachments/clip-", a.RelativePath);
        Assert.EndsWith(".png", a.RelativePath);
        Assert.Equal(_clipboard.Png, File.ReadAllBytes(a.FullPath));
    }

    [Fact]
    public void Files_win_over_the_picture_that_Explorer_may_add_next_to_them()
    {
        _clipboard.Paths.Add(Outside("a.txt"));
        _clipboard.Png = Png();
        Assert.Equal(["a.txt"], ClipboardAttachments.Read(_clipboard, _root).Added.Select(a => a.Name));
    }

    [Fact]
    public void An_empty_clipboard_says_so()
    {
        var result = ClipboardAttachments.Read(_clipboard, _root);
        Assert.Empty(result.Added);
        Assert.Contains("no files or picture", Assert.Single(result.Warnings));
    }

    [Fact]
    public void At_most_twelve_attachments_wait_for_one_message()
    {
        for (var i = 0; i < 5; i++) _clipboard.Paths.Add(Outside($"f{i}.txt"));

        var result = ClipboardAttachments.Read(_clipboard, _root, alreadyPending: 10);

        Assert.Equal(2, result.Added.Count);
        Assert.Equal(3, result.Warnings.Count);
    }

    [Fact]
    public void The_description_lists_the_paths()
    {
        var text = ClipboardAttachments.Describe([new Attachment("a.txt", "x", ".ralfai/attachments/a.txt", false, 1)]);
        Assert.Contains("- .ralfai/attachments/a.txt", text);
        Assert.Equal("", ClipboardAttachments.Describe([]));
    }

    // ── SessionHost ──────────────────────────────────────────────────────────

    private async Task<(SessionHost Session, FakeModel Model)> Open()
    {
        var model = new FakeModel();
        var (session, folder) = await Sessions.Open(model);
        _folders.Add(folder);
        return (session, model);
    }

    [Fact]
    public async Task Attachments_wait_with_the_session_and_go_with_the_next_message()
    {
        var (session, model) = await Open();
        _clipboard.Paths.Add(Outside("data.csv", "a,b"));
        _clipboard.Png = null;

        session.AttachFromClipboard(_clipboard);
        Assert.Equal(["data.csv"], session.Attachments.Select(a => a.Name));

        Assert.True(session.Send("what is in it?"));
        await session.Running;

        Assert.Empty(session.Attachments);                                  // the chips are emptied
        var (text, pictures) = model.LastUser;
        Assert.StartsWith("what is in it?", text);
        Assert.Contains("- .ralfai/attachments/data.csv", text);            // the model knows where the file is
        Assert.Equal(0, pictures);
        var shown = session.Entries[0];
        Assert.Equal("what is in it?", shown.Text);                          // the conversation shows what was typed
        Assert.Equal("📎 data.csv", shown.Details);
    }

    [Fact]
    public async Task An_attached_picture_is_shown_to_the_model()
    {
        var (session, model) = await Open();
        _clipboard.Png = Png();

        session.AttachFromClipboard(_clipboard);
        session.Send("describe it");
        await session.Running;

        Assert.Equal(1, model.LastUser.Pictures);
    }

    [Fact]
    public async Task A_picture_mentioned_with_an_at_sign_is_shown_too_and_not_twice()
    {
        var (session, model) = await Open();
        File.WriteAllBytes(Path.Combine(session.Folder, "logo.png"), Png());
        _clipboard.Paths.Add(Path.Combine(session.Folder, "logo.png"));

        session.AttachFromClipboard(_clipboard);
        session.Send("look at @logo.png");
        await session.Running;

        Assert.Equal(1, model.LastUser.Pictures);
    }

    [Fact]
    public async Task A_removed_attachment_is_not_sent()
    {
        var (session, model) = await Open();
        _clipboard.Paths.AddRange([Outside("a.txt"), Outside("b.txt")]);
        session.AttachFromClipboard(_clipboard);

        session.RemoveAttachment(session.Attachments[0]);
        session.Send("go");
        await session.Running;

        var text = model.LastUser.Text;
        Assert.DoesNotContain("a.txt", text);
        Assert.Contains("b.txt", text);
    }

    [Fact]
    public async Task A_message_without_attachments_is_unchanged()
    {
        var (session, model) = await Open();
        session.Send("plain");
        await session.Running;
        Assert.Equal("plain", model.LastUser.Text);
        Assert.Null(session.Entries[0].Details);
    }

    [Fact]
    public async Task An_unreadable_picture_becomes_a_note_and_the_message_still_goes()
    {
        var (session, _) = await Open();
        var fake = Outside("broken.png", "this is not a png");
        _clipboard.Paths.Add(fake);
        session.AttachFromClipboard(_clipboard);

        session.Send("see");
        await session.Running;

        Assert.Contains(session.Entries, e => e.Kind == EntryKind.Info && e.Text.Contains("broken.png"));
        Assert.Contains(session.Entries, e => e.Kind == EntryKind.Assistant);
    }

    // ── The window ───────────────────────────────────────────────────────────

    private static Task Run(IRenderedComponent<SessionView> view, StudioCommands commands, Cmd command)
        => view.InvokeAsync(() => commands.RunAsync(command));

    [Fact]
    public async Task The_attach_command_shows_a_chip_and_the_x_removes_it()
    {
        var (session, _) = await Open();
        var commands = Studio.Commands(session, clipboard: _clipboard);
        _clipboard.Paths.Add(Outside("report.pdf"));
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        await Run(view, commands, Cmd.Attach);
        Assert.Contains("report.pdf", view.Find("#attachments .chip").TextContent);

        view.Find(".chip-remove").Click();
        Assert.Empty(view.FindAll("#attachments"));
    }

    [Fact]
    public async Task An_empty_clipboard_shows_a_note_that_goes_away_when_a_message_is_sent()
    {
        var (session, _) = await Open();
        var commands = Studio.Commands(session, clipboard: _clipboard);
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        await Run(view, commands, Cmd.Attach);
        Assert.Contains("no files or picture", view.Find("#attach-note").TextContent);
        Assert.Contains("no files or picture", commands.Status.Note);          // also in the status bar

        view.Find("#prompt").Input("hi");
        await Run(view, commands, Cmd.Send);
        await session.Running;
        view.WaitForAssertion(() => Assert.Empty(view.FindAll("#attach-note")));
        Assert.Null(commands.Status.Note);
    }

    [Fact]
    public async Task The_sent_message_shows_its_attachments_under_the_text()
    {
        var (session, _) = await Open();
        var commands = Studio.Commands(session, clipboard: _clipboard);
        _clipboard.Paths.Add(Outside("a.txt"));
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        await Run(view, commands, Cmd.Attach);
        view.Find("#prompt").Input("read it");
        await Run(view, commands, Cmd.Send);
        await session.Running;

        view.WaitForAssertion(() => Assert.Contains("📎 a.txt", view.Find("#messages .bubble .attached").TextContent));
    }

    [Fact]
    public async Task Attach_is_off_while_working_and_without_a_clipboard()
    {
        var gate = new TaskCompletionSource();
        var (session, folder) = await Sessions.Open(new FakeModel(gate: gate));
        _folders.Add(folder);
        var commands = Studio.Commands(session, clipboard: _clipboard);
        Assert.True(commands.Enabled(Cmd.Attach));
        Assert.False(Studio.Commands(session).Enabled(Cmd.Attach));             // no clipboard source

        session.Send("go");

        Assert.False(commands.Enabled(Cmd.Attach));
        gate.SetResult();
        await session.Running;
    }

    [Fact]
    public async Task Pasting_files_into_the_prompt_attaches_them()
    {
        var (session, _) = await Open();
        _clipboard.Paths.Add(Outside("pasted.txt"));
        var view = RenderComponent<SessionView>(p => p.Add(x => x.Session, session));

        await view.InvokeAsync(() => view.Instance.PasteAttachments());

        Assert.Contains("pasted.txt", view.Find("#attachments .chip").TextContent);
    }

    public new void Dispose()
    {
        base.Dispose();
        foreach (var folder in _folders.Concat([_root, _outside]))
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
