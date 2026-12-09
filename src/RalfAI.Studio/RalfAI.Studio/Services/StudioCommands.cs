namespace RalfAI.Studio.Services;

public enum Cmd
{
    OpenFolder, CloseTab,
    Chat, Files,
    Attach, Send, Stop,
    NewFile, NewFolder, Import, Rename, CopyTo, MoveTo, Delete,
    Save, Discard, CloseFile,
    Font,
}

/// <summary>What the status bar shows about the active session.</summary>
public sealed record StatusInfo(string State, string Context, string Model, string Cost, string Folder, string? Note)
{
    public static StatusInfo None { get; } = new("no session", "", "", "", "", null);
}

/// <summary>
/// Everything the toolbar can do and whether it can do it now, for the active session. The native toolbar and status bar of the window
/// only draw this: which buttons are enabled or pressed, and what the status bar says, are decided (and tested) here.
/// </summary>
public sealed class StudioCommands : IDisposable
{
    private readonly SessionManager _manager;
    private readonly IDialogs _dialogs;
    private readonly IClipboardSource? _clipboard;
    private readonly LayoutService? _layout;

    public StudioCommands(SessionManager manager, IDialogs dialogs, IClipboardSource? clipboard = null, LayoutService? layout = null)
    {
        _layout = layout;
        _manager = manager;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _manager.Changed += Relay;
    }

    /// <summary>Raised when any answer of <see cref="Enabled"/>, <see cref="Checked"/> or <see cref="Status"/> may have changed (from any thread).</summary>
    public event Action? Changed;

    private void Relay() => Changed?.Invoke();
    public void Dispose() => _manager.Changed -= Relay;

    private SessionHost? Session => _manager.Active;

    public bool Enabled(Cmd command)
    {
        var session = Session;
        if (command == Cmd.OpenFolder) return true;
        if (command == Cmd.Font) return _layout is not null;
        if (session is null) return false;
        var files = session.ShowFiles;
        var workspace = files ? session.Workspace : null;
        var idle = session.State == SessionState.Idle;
        return command switch
        {
            Cmd.CloseTab or Cmd.Chat or Cmd.Files => true,
            Cmd.Attach => idle && _clipboard is not null,
            Cmd.Send => idle && !string.IsNullOrWhiteSpace(session.Draft),
            Cmd.Stop => !idle,
            Cmd.NewFile or Cmd.NewFolder or Cmd.Import => files,
            Cmd.Rename or Cmd.CopyTo or Cmd.MoveTo or Cmd.Delete => workspace?.Selected is not null,
            Cmd.Save or Cmd.Discard => workspace?.Dirty == true,
            Cmd.CloseFile => workspace?.OpenPath is not null,
            _ => false
        };
    }

    /// <summary>The models the active tab can use; empty when there is no tab or nothing to choose between.</summary>
    public IReadOnlyList<Connection> Connections => Session is { AvailableConnections.Count: > 1 } s ? s.AvailableConnections : [];

    /// <summary>The id of the model the active tab uses (null when it was never chosen).</summary>
    public string? CurrentConnection => Session?.ConnectionId;

    /// <summary>The model menu is usable: a tab with a choice, and no request running in it.</summary>
    public bool CanSelectConnection => Session?.CanSwitchConnection == true;

    /// <summary>Continues the active tab's conversation with another model.</summary>
    public async Task SelectConnectionAsync(string id)
    {
        if (Session is not { } session || !session.CanSwitchConnection) return;
        await session.SwitchConnectionAsync(id);
        Changed?.Invoke();
    }

    /// <summary>Pressed state of the two view buttons.</summary>
    public bool Checked(Cmd command) => command switch
    {
        Cmd.Chat => Session is { ShowFiles: false },
        Cmd.Files => Session is { ShowFiles: true },
        _ => false
    };

    public StatusInfo Status
    {
        get
        {
            if (Session is not { } session) return StatusInfo.None;
            var state = session.State switch
            {
                SessionState.Working => session.Progress.Length > 0 ? session.Progress : "working…",
                SessionState.WaitingPermission => "waiting for your answer…",
                _ => session.ShowFiles && session.Workspace.Message is { } message ? message : "ready"
            };
            var cost = session.Engine.GetCostSummary();
            return new StatusInfo(state, session.Engine.Context.Name, session.Engine.ModelId, $"{cost.Turns} turns · ${cost.TotalCostUsd:F2}", session.Folder, session.AttachNote);
        }
    }

    public async Task RunAsync(Cmd command)
    {
        if (!Enabled(command)) return;
        var session = Session;
        switch (command)
        {
            case Cmd.OpenFolder: await OpenFolderAsync(); break;
            case Cmd.CloseTab: if (session is not null) RequestClose(session); break;
            case Cmd.Chat: Show(session, files: false); break;
            case Cmd.Files: Show(session, files: true); break;
            case Cmd.Attach: if (_clipboard is not null) session!.AttachFromClipboard(_clipboard); break;
            case Cmd.Send: SendDraft(session!); break;
            case Cmd.Stop: session!.Cancel(); break;
            case Cmd.NewFile: session!.Workspace.Ask(PromptKind.NewFile); break;
            case Cmd.NewFolder: session!.Workspace.Ask(PromptKind.NewFolder); break;
            case Cmd.Rename: session!.Workspace.Ask(PromptKind.Rename); break;
            case Cmd.CopyTo: session!.Workspace.Ask(PromptKind.Copy); break;
            case Cmd.MoveTo: session!.Workspace.Ask(PromptKind.Move); break;
            case Cmd.Import: ImportFiles(session!); break;
            case Cmd.Delete: DeleteSelected(session!); break;
            case Cmd.Save: session!.Workspace.Save(); break;
            case Cmd.Discard: session!.Workspace.Discard(); break;
            case Cmd.CloseFile: session!.Workspace.CloseFile(); break;
            case Cmd.Font: ChooseFont(); break;
        }
        Changed?.Invoke();
    }

    /// <summary>Browse the installed fonts and apply the one chosen to the page and the native bars.</summary>
    private void ChooseFont()
    {
        if (_layout is not null && _dialogs.PickFont(_layout.Current) is { } picked) _layout.Set(picked);
    }

    /// <summary>Asks for a folder and opens it as a tab.</summary>
    public async Task OpenFolderAsync()
    {
        var folder = _dialogs.PickFolder();
        if (folder is null) return;
        try { await _manager.OpenAsync(folder); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _dialogs.Confirm($"Could not open {folder}: {ex.Message}"); }
    }

    /// <summary>Closes a tab; one still working asks first and its request is interrupted.</summary>
    public void RequestClose(SessionHost session)
    {
        if (session.State != SessionState.Idle && !_dialogs.Confirm($"{session.Title} is still working. Close it and interrupt the request?")) return;
        _manager.Close(session);
    }

    private static void Show(SessionHost? session, bool files)
    {
        if (session is null) return;
        session.ShowFiles = files;
        session.RaiseChanged();
    }

    private static void SendDraft(SessionHost session)
    {
        var text = session.Draft;
        if (session.Send(text)) session.Draft = "";
    }

    private void ImportFiles(SessionHost session)
    {
        var picked = _dialogs.PickFiles();
        if (picked.Count > 0) session.Workspace.Import(picked);
    }

    private void DeleteSelected(SessionHost session)
    {
        if (session.Workspace.Selected is not { } selected) return;
        if (_dialogs.Confirm($"Move {selected} to the Recycle Bin?")) session.Workspace.Delete();
    }
}
