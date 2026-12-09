using System.ComponentModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace RalfAI.Studio.Services;

/// <summary>Limits of the Session_* tools (<c>Sessions</c> in the config).</summary>
public sealed record SessionToolsOptions(bool Enabled, int MaxSendsPerTurn, double TimeoutMinutes, int MaxReplyChars)
{
    public static SessionToolsOptions FromConfig(IConfiguration config) => new(
        !string.Equals(config["Sessions:Enabled"], "false", StringComparison.OrdinalIgnoreCase),
        Positive(config["Sessions:MaxSendsPerTurn"], 5),
        double.TryParse(config["Sessions:TimeoutMinutes"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) && m > 0 ? m : 15,
        Positive(config["Sessions:MaxReplyChars"], 8000));

    private static int Positive(string? text, int fallback) => int.TryParse(text, out var n) && n > 0 ? n : fallback;
}

/// <summary>
/// What lets one session of Studio (the master) work with another tab (the child): list the open sessions, send a message to one and
/// wait for its answer, read what it said. The child is a real tab: the message shows in its conversation, it uses its own folder,
/// model and context, and when it needs a permission the question is asked of the user in that tab - the master cannot answer it.
/// Limits: a session being driven cannot drive another (no loops), a busy session is refused, the messages a master sends in one
/// turn are capped, the wait has a timeout, and Stop on the master interrupts the child it is waiting for.
/// </summary>
public sealed class SessionTools(SessionManager manager, SessionToolsOptions options)
{
    private SessionHost? _self;
    private int _sends;

    /// <summary>The session these tools belong to (known only after its engine exists).</summary>
    public void Bind(SessionHost self) => _self = self;

    /// <summary>A new request of the user to the master: the count of messages it may send starts again.</summary>
    public void StartTurn() => Interlocked.Exchange(ref _sends, 0);

    public IReadOnlyList<AITool> Tools => options.Enabled
        ?
        [
            AIFunctionFactory.Create(List, name: "Session_List"),
            AIFunctionFactory.Create(Send, name: "Session_Send"),
            AIFunctionFactory.Create(Read, name: "Session_Read"),
        ]
        : [];

    [Description("Lists the other sessions (tabs) the user has open in this window: name, folder, state and model. Use the name with Session_Send and Session_Read.")]
    public string List()
    {
        var others = manager.Sessions.Where(s => !ReferenceEquals(s, _self)).ToList();
        if (others.Count == 0) return "No other session is open. Ask the user to open a folder in another tab.";
        return string.Join('\n', others.Select(s => $"- {s.Title} | {s.Folder} | {StateText(s)} | {s.Engine.ModelId}"));
    }

    [Description("Sends a message to another session (tab) as if the user had typed it there, and waits for its answer. The other session works in its own folder with its own model; " +
                 "if it needs permission to run a command, the user is asked in that tab. Give it a complete, self-contained request. A session that is busy is refused. " +
                 "The number of messages per request is limited: use them for real hand-offs, not for chatting.")]
    public async Task<string> Send(
        [Description("The session's name, as Session_List shows it (the folder's name)")] string session,
        [Description("The message to send")] string message,
        CancellationToken cancellationToken = default)
    {
        if (_self is null) return "ERROR: this session is not ready to talk to others.";
        if (_self.DrivenBy is { } driver) return $"ERROR: this session is being driven by {driver.Title} and cannot drive another. Answer the request directly.";
        if (string.IsNullOrWhiteSpace(message)) return "ERROR: the message is empty.";
        var target = Resolve(session, out var error);
        if (target is null) return error!;
        if (target.State != SessionState.Idle) return $"ERROR: {target.Title} is busy ({StateText(target)}). Try later, or use Session_Read to see what it is doing.";
        if (Interlocked.Increment(ref _sends) > options.MaxSendsPerTurn)
            return $"ERROR: at most {options.MaxSendsPerTurn} messages to other sessions per request. Report to the user what is done, or ask them to continue.";

        var before = target.Entries.Count;
        if (!target.Send(message, _self)) return $"ERROR: {target.Title} did not accept the message (it became busy).";
        try { await target.Running.WaitAsync(TimeSpan.FromMinutes(options.TimeoutMinutes), cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { target.Cancel(); throw; }          // Stop on the master stops what it started
        catch (TimeoutException) { return $"{target.Title} is still working after {options.TimeoutMinutes:0.#} minutes. It goes on; use Session_Read later."; }

        var reply = target.Entries.Skip(before).LastOrDefault(e => e.Kind is EntryKind.Assistant or EntryKind.Error);
        if (reply is null) return $"{target.Title} finished without an answer.";
        return $"{target.Title} {(reply.Kind == EntryKind.Error ? "failed" : "answered")}:\n{Cut(reply.Text)}";
    }

    [Description("Reads the end of another session's conversation (what was asked and answered) and its state, without sending anything. Use it to see the progress of a session that was still working.")]
    public string Read(
        [Description("The session's name, as Session_List shows it")] string session,
        [Description("How many of the last lines of its conversation (1-20, default 6)")] int lastEntries = 6)
    {
        var target = Resolve(session, out var error);
        if (target is null) return error!;
        var lines = target.Entries.Where(e => e.Kind != EntryKind.Tool).TakeLast(Math.Clamp(lastEntries, 1, 20))
            .Select(e => $"[{e.Kind.ToString().ToLowerInvariant()}] {e.Text}").ToList();
        if (target.State != SessionState.Idle && target.Streaming.Length > 0) lines.Add($"[writing now] {target.Streaming}");
        return Cut($"{target.Title} - {StateText(target)}\n" + (lines.Count == 0 ? "(nothing yet)" : string.Join("\n\n", lines)));
    }

    private SessionHost? Resolve(string name, out string? error)
    {
        error = null;
        var others = manager.Sessions.Where(s => !ReferenceEquals(s, _self)).ToList();
        name = (name ?? "").Trim();
        var found = others.Where(s => string.Equals(s.Title, name, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Folder, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0) found = others.Where(s => s.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase) && name.Length > 0).ToList();
        if (found.Count == 1) return found[0];
        error = found.Count == 0
            ? $"ERROR: no other session is called '{name}'. Open sessions: {(others.Count == 0 ? "none" : string.Join(", ", others.Select(s => s.Title)))}."
            : $"ERROR: '{name}' matches {found.Count} sessions ({string.Join(", ", found.Select(s => s.Folder))}); use the full folder path.";
        return null;
    }

    private static string StateText(SessionHost s) => s.State switch
    {
        SessionState.Working => "working",
        SessionState.WaitingPermission => "waiting for the user's permission",
        _ => "idle"
    };

    private string Cut(string text) => text.Length <= options.MaxReplyChars ? text : text[..options.MaxReplyChars] + $"\n… (cut at {options.MaxReplyChars} characters)";
}
