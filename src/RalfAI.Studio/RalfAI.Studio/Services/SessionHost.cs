using Microsoft.Extensions.Configuration;
using RalfAI.Contexts;

namespace RalfAI.Studio.Services;

public enum SessionState { Idle, Working, WaitingPermission }

/// <summary>The models a session can switch between, the one in use, and how to create an engine for another one.</summary>
public sealed record ConnectionOptions(IReadOnlyList<Connection> Available, string? CurrentId, Func<Connection, Task<AgentEngine>> Create);

public enum EntryKind { User, Assistant, Tool, Error, Info }

/// <summary>One line of the conversation as the window shows it.</summary>
public sealed record ChatEntry(EntryKind Kind, string Text, string? Details = null);

/// <summary>
/// One session of Studio: a folder, an <see cref="AgentEngine"/> and the conversation shown for it. It runs a request in its
/// own task, so several sessions work at once, and it tells the window by <see cref="Changed"/> (raised from any thread).
/// The window never touches the engine: it reads this object and calls <see cref="Send"/>, <see cref="Cancel"/> and <see cref="Answer"/>.
/// </summary>
public sealed class SessionHost
{
    private readonly object _gate = new();
    private readonly List<ChatEntry> _entries = [];
    private CancellationTokenSource? _turn;
    private Task _running = Task.CompletedTask;
    private TaskCompletionSource<PermissionAnswer>? _answer;
    private string _streaming = "";
    private string _progress = "";
    private SessionState _state;
    private PermissionRequest? _pending;

    private readonly ConnectionOptions? _connections;

    public SessionHost(AgentEngine engine, ConnectionOptions? connections = null)
    {
        _connections = connections;
        ConnectionId = connections?.CurrentId;
        Engine = engine;
        Wire(engine);
    }

    private void Wire(AgentEngine engine)
    {
        engine.Progress += p => SetProgress(p.Message);
        engine.ToolCallStarted += call =>
        {
            var what = FirstSentence(call.Description);
            Add(new ChatEntry(EntryKind.Tool, what));
            SetProgress(what + "…");
        };
        engine.Notice += notice => Add(new ChatEntry(EntryKind.Info, notice.Message));
        engine.Streamed += chunk =>
        {
            if (chunk.Kind != StreamKind.Answer) return;
            lock (_gate) _streaming += chunk.Text;
            Changed?.Invoke();
        };
        engine.Permission = AskAsync;
    }

    public Guid Id { get; } = Guid.NewGuid();
    /// <summary>What was typed and not sent yet: it stays with the session when another tab is shown.</summary>
    public string Draft
    {
        get => _draft;
        set
        {
            var wasEmpty = string.IsNullOrWhiteSpace(_draft);
            _draft = value;
            // The toolbar's Send is enabled by having something to send: tell it when that changes, not on every key.
            if (wasEmpty != string.IsNullOrWhiteSpace(value)) Changed?.Invoke();
        }
    }
    private string _draft = "";
    public AgentEngine Engine { get; private set; }
    public string Folder => Engine.TargetFolder;

    /// <summary>The models this tab can use (empty when only the one it has is configured).</summary>
    public IReadOnlyList<Connection> AvailableConnections => _connections?.Available ?? [];

    /// <summary>The id of the connection in use (see <see cref="Connections"/>), or null when it was never chosen.</summary>
    public string? ConnectionId { get; private set; }

    /// <summary>True when another model can be chosen now: there is one, and no request is running.</summary>
    public bool CanSwitchConnection => AvailableConnections.Count > 1 && State == SessionState.Idle;

    /// <summary>
    /// Continues this conversation with another model: a new engine on the same folder (it resumes the conversation from the log)
    /// with the chosen connection. Only while idle; when the new engine cannot be created the tab keeps the one it has.
    /// </summary>
    public async Task<bool> SwitchConnectionAsync(string id)
    {
        var target = _connections is null ? null : Connections.Find(_connections.Available, id);
        if (target is null || string.Equals(target.Id, ConnectionId, StringComparison.OrdinalIgnoreCase)) return false;
        lock (_gate)
        {
            if (_state != SessionState.Idle) return false;
            _state = SessionState.Working;
            _progress = $"switching to {target.Label}…";
        }
        Changed?.Invoke();
        try
        {
            var engine = await _connections!.Create(target);
            var old = Engine;
            old.Permission = null;
            Wire(engine);
            Engine = engine;
            ConnectionId = target.Id;
            FolderConfigStore.SaveConnection(Folder, target.Id);
            Add(new ChatEntry(EntryKind.Info, $"Now talking to {target.Label}."));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(new ChatEntry(EntryKind.Error, $"Could not switch to {target.Label}: {ex.Message}"));
            return false;
        }
        finally
        {
            lock (_gate) { _progress = ""; _state = SessionState.Idle; }
            Changed?.Invoke();
        }
    }

    /// <summary>The Files view of this session: browsed folder, selection, the open file and its unsaved edits.</summary>
    public FileWorkspace Workspace
    {
        get
        {
            if (_workspace is null)
            {
                _workspace = new FileWorkspace(new ProjectFiles(Folder));
                _workspace.Changed += () => Changed?.Invoke();       // the toolbar follows selection and unsaved changes
            }
            return _workspace;
        }
    }
    private FileWorkspace? _workspace;
    /// <summary>Which view the tab shows: the conversation or the files.</summary>
    public bool ShowFiles
    {
        get => _showFiles;
        set { _showFiles = value; if (value) FilesOpened = true; }
    }
    private bool _showFiles;
    /// <summary>True once the Files view was shown: it is then kept (hidden) so the editor and its unsaved text survive a switch back to the chat.</summary>
    public bool FilesOpened { get; private set; }

    /// <summary>Tells the window (and the toolbar) that something it shows has changed.</summary>
    public void RaiseChanged() => Changed?.Invoke();

    /// <summary>The folder's name, for the tab.</summary>
    public string Title
    {
        get
        {
            var trimmed = Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
    }

    public SessionState State { get { lock (_gate) return _state; } }
    public string Progress { get { lock (_gate) return _progress; } }
    public PermissionRequest? PendingPermission { get { lock (_gate) return _pending; } }
    public IReadOnlyList<ChatEntry> Entries { get { lock (_gate) return [.. _entries]; } }
    /// <summary>The answer being written right now, before the turn ends.</summary>
    public string Streaming { get { lock (_gate) return _streaming; } }
    /// <summary>The request in progress (completed when idle); tests await it.</summary>
    public Task Running { get { lock (_gate) return _running; } }

    /// <summary>Raised from any thread whenever something the window shows changed.</summary>
    public event Action? Changed;

    public static async Task<SessionHost> OpenAsync(IConfiguration config, string folder, string? contextKey = null, SessionManager? manager = null)
    {
        Directory.CreateDirectory(folder);
        var key = contextKey ?? FolderConfigStore.LoadContext(folder) ?? config["AgentContext"] ?? ContextRegistry.DefaultName;
        IAgentContext context;
        try { context = ContextRegistry.Create(key, folder); }
        catch (ArgumentException)
        {
            // A context remembered by the folder may have been deleted or renamed: the context designer is always there.
            key = ContextRegistry.IntegratedName;
            context = ContextRegistry.Create(key, folder);
        }
        FolderConfigStore.SaveContext(folder, key);

        // The model this folder used last, when it is still configured; otherwise the config's own choice.
        var available = Connections.List(config);
        var chosen = Connections.Find(available, FolderConfigStore.LoadConnection(folder));
        var current = chosen ?? Connections.Default(available, config);
        // With other tabs around, the session can hand work to them (Session_List / Session_Send / Session_Read).
        var links = manager is null ? null : new SessionTools(manager, SessionToolsOptions.FromConfig(config));
        var extra = links?.Tools is { Count: > 0 } tools ? tools : null;
        var engine = await AgentEngine.CreateAsync(Connections.Apply(config, chosen, key), folder, key, context, default, extra);
        var options = new ConnectionOptions(available, current?.Id,
            connection => AgentEngine.CreateAsync(Connections.Apply(config, connection, key), folder, key, engine.Context, default, extra));
        var host = new SessionHost(engine, options) { Links = extra is null ? null : links };
        if (extra is not null) links!.Bind(host);
        return host;
    }

    /// <summary>The session whose Session_Send started the request now running here (null for the user's own requests).</summary>
    public SessionHost? DrivenBy { get; private set; }

    /// <summary>The Session_* tools of this session (null when they are off).</summary>
    public SessionTools? Links { get; set; }

    /// <summary>Starts a request in its own task. Ignored while another one runs or when the text is empty.</summary>
    public bool Send(string text) => Send(text, null);

    /// <summary>The same, for a message another session sends (shown as coming from it).</summary>
    internal bool Send(string text, SessionHost? driver)
    {
        text = text.Trim();
        if (text.Length == 0) return false;
        lock (_gate)
        {
            if (_state != SessionState.Idle) return false;
            _state = SessionState.Working;
            _streaming = "";
            // The pending attachments go with this message and the chips are emptied.
            var attached = _attachments.ToArray();
            _attachments.Clear();
            AttachNote = null;
            DrivenBy = driver;
            if (driver is null) Links?.StartTurn();
            var details = new List<string>();
            if (driver is not null) details.Add($"from {driver.Title}");
            if (attached.Length > 0) details.Add("📎 " + string.Join(", ", attached.Select(a => a.Name)));
            _entries.Add(new ChatEntry(EntryKind.User, text, details.Count == 0 ? null : string.Join(" · ", details)));
            var turn = _turn = new CancellationTokenSource();
            _running = Task.Run(() => RunAsync(text, attached, turn));
        }
        Changed?.Invoke();
        return true;
    }

    private readonly List<Attachment> _attachments = [];

    /// <summary>Why something was not attached (or null); shown next to the attachments and cleared by the next message.</summary>
    public string? AttachNote { get; private set; }

    /// <summary>Files and pictures waiting to go with the next message.</summary>
    public IReadOnlyList<Attachment> Attachments { get { lock (_gate) return [.. _attachments]; } }

    /// <summary>Adds what the clipboard holds to the next message; returns what was added and what was refused (and why).</summary>
    public AttachResult AttachFromClipboard(IClipboardSource clipboard)
    {
        AttachResult result;
        lock (_gate)
        {
            result = ClipboardAttachments.Read(clipboard, Folder, _attachments.Count);
            _attachments.AddRange(result.Added);
            AttachNote = result.Warnings.Count == 0 ? null : string.Join(" ", result.Warnings);
        }
        Changed?.Invoke();
        return result;
    }

    public void RemoveAttachment(Attachment attachment)
    {
        lock (_gate) _attachments.Remove(attachment);
        Changed?.Invoke();
    }

    /// <summary>Interrupts the request in progress; a pending question is answered "no".</summary>
    public void Cancel()
    {
        CancellationTokenSource? turn;
        lock (_gate) turn = _turn;
        try { turn?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>The user's answer to <see cref="PendingPermission"/>.</summary>
    public void Answer(PermissionAnswer answer)
    {
        TaskCompletionSource<PermissionAnswer>? waiting;
        lock (_gate) waiting = _answer;
        waiting?.TrySetResult(answer);
    }

    private async Task RunAsync(string text, IReadOnlyList<Attachment> attached, CancellationTokenSource turn)
    {
        try
        {
            var (images, warnings) = LoadImages(text, attached);
            foreach (var warning in warnings) Add(new ChatEntry(EntryKind.Info, warning));
            // The model is told where the attachments are; the conversation keeps showing what the user typed.
            var result = await Engine.SendAsync(text + ClipboardAttachments.Describe(attached), images, turn.Token);
            if (result.Error is not null) Add(new ChatEntry(EntryKind.Error, result.Error));
            else Add(new ChatEntry(EntryKind.Assistant, result.FinalText ?? "No answer.", Metrics(result)));
        }
        catch (OperationCanceledException) { Add(new ChatEntry(EntryKind.Info, "Interrupted.")); }
        catch (Exception ex) { Add(new ChatEntry(EntryKind.Error, ex.Message)); }
        finally
        {
            lock (_gate)
            {
                _streaming = "";
                _progress = "";
                _turn = null;
                DrivenBy = null;
                _state = SessionState.Idle;
            }
            turn.Dispose();
            Changed?.Invoke();
        }
    }

    /// <summary>The pictures to show the model: the attached ones, then those the text mentions with @path (as in the CLI).</summary>
    private (List<ImageAttachment> Images, List<string> Warnings) LoadImages(string text, IReadOnlyList<Attachment> attached)
    {
        var (images, warnings) = ImageAttachments.Resolve(text, Folder);
        var known = new HashSet<string>(images.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        var fromClipboard = new List<ImageAttachment>();
        foreach (var attachment in attached.Where(a => a.IsImage && !known.Contains(a.FullPath)))
        {
            var (image, error) = ImageAttachments.TryLoad(attachment.FullPath);
            if (image is null) warnings.Add($"{attachment.Name}: {error}");
            else fromClipboard.Add(image);
        }
        var all = fromClipboard.Concat(images).ToList();
        if (all.Count > ImageAttachments.MaxImages)
        {
            warnings.Add($"Only the first {ImageAttachments.MaxImages} pictures are shown to the model.");
            all = all.Take(ImageAttachments.MaxImages).ToList();
        }
        return (all, warnings);
    }

    private async Task<PermissionAnswer> AskAsync(PermissionRequest request, CancellationToken ct)
    {
        var waiting = new TaskCompletionSource<PermissionAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _answer = waiting;
            _pending = request;
            _state = SessionState.WaitingPermission;
        }
        Changed?.Invoke();
        try
        {
            await using var _ = ct.Register(() => waiting.TrySetResult(PermissionAnswer.Deny));
            return await waiting.Task;
        }
        finally
        {
            lock (_gate)
            {
                _answer = null;
                _pending = null;
                if (_state == SessionState.WaitingPermission) _state = SessionState.Working;
            }
            Changed?.Invoke();
        }
    }

    private void Add(ChatEntry entry)
    {
        lock (_gate) _entries.Add(entry);
        Changed?.Invoke();
    }

    private void SetProgress(string text)
    {
        lock (_gate) _progress = text;
        Changed?.Invoke();
    }

    private static string Metrics(AgentTurnResult result)
    {
        var usage = result.Usage;
        var parts = new List<string>();
        if (result.Duration is { } d) parts.Add($"{d.TotalSeconds:F1}s");
        if (usage?.InputTokens is { } i) parts.Add($"in {i:N0}");
        if (usage?.OutputTokens is { } o) parts.Add($"out {o:N0}");
        if (usage?.EstimatedCostUsd is { } c) parts.Add($"${c:F4}");
        return string.Join(" · ", parts);
    }

    private static string FirstSentence(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        var end = line.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 ? line[..(end + 1)] : line;
    }
}
