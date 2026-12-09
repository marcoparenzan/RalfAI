namespace RalfAI.Studio.Services;

/// <summary>
/// What the Files view of one session shows: the folder being browsed, the selected entry and the file open in the editor with its unsaved text.
/// Kept on the session, not in the component, so changing tab does not lose the open file or its edits.
/// Failures never throw to the UI: they become <see cref="Message"/>.
/// </summary>
public enum PromptKind { None, NewFile, NewFolder, Rename, Copy, Move }

public sealed class FileWorkspace(ProjectFiles files)
{
    private string _saved = "";

    public ProjectFiles Files { get; } = files;

    /// <summary>The folder listed, relative to the session folder ("" is the root).</summary>
    public string Folder { get; private set; } = "";
    public string? Selected { get; private set; }
    /// <summary>The file in the editor, relative path; null when none.</summary>
    public string? OpenPath { get; private set; }
    public string Buffer { get; private set; } = "";
    public bool Dirty => OpenPath is not null && !string.Equals(Buffer, _saved, StringComparison.Ordinal);
    public string? Message { get; private set; }
    /// <summary>True once the message is an error, so the UI colours it.</summary>
    public bool MessageIsError { get; private set; }
    /// <summary>Bumped when the editor must replace its text (a file was opened or reloaded), not when the user types.</summary>
    public int Revision { get; private set; }

    public event Action? Changed;

    // ── The inline question that names a file or a target folder ─────────────

    public PromptKind Prompt { get; private set; }
    /// <summary>What is typed in the question; the window binds the text box to it.</summary>
    public string PromptText { get; set; } = "";

    public string PromptLabel => Prompt switch
    {
        PromptKind.NewFile => "New file name",
        PromptKind.NewFolder => "New folder name",
        PromptKind.Rename => "New name",
        PromptKind.Copy => "Copy into folder (relative path, empty = the root)",
        PromptKind.Move => "Move into folder (relative path, empty = the root)",
        _ => ""
    };

    /// <summary>Opens the question for <paramref name="kind"/>, starting from the current name or folder.</summary>
    public void Ask(PromptKind kind)
    {
        if (kind is PromptKind.Rename or PromptKind.Copy or PromptKind.Move && Selected is null)
        {
            Say("Select a file or folder first.", error: true);
            Raise();
            return;
        }
        Prompt = kind;
        PromptText = kind switch
        {
            PromptKind.Rename => Path.GetFileName(Selected ?? ""),
            PromptKind.Copy or PromptKind.Move => Folder,
            _ => ""
        };
        Raise();
    }

    public void CancelPrompt()
    {
        Prompt = PromptKind.None;
        Raise();
    }

    /// <summary>Carries out what the question asked, with what was typed.</summary>
    public void SubmitPrompt()
    {
        var kind = Prompt;
        var value = PromptText;
        Prompt = PromptKind.None;
        switch (kind)
        {
            case PromptKind.NewFile: NewFile(value); break;
            case PromptKind.NewFolder: NewFolder(value); break;
            case PromptKind.Rename: Rename(value.Trim()); break;
            case PromptKind.Copy: CopyTo(value.Trim().Trim('/', '\\')); break;
            case PromptKind.Move: MoveTo(value.Trim().Trim('/', '\\')); break;
            default: Raise(); break;
        }
    }

    public IReadOnlyList<FileNode> Entries()
    {
        try { return Files.List(Folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Called while rendering: fall back to the root and say why, without raising a change.
            Folder = "";
            Say(ex.Message, error: true);
            return Files.List("");
        }
    }

    public string? Parent => Folder.Length == 0 ? null : Folder.Contains('/') ? Folder[..Folder.LastIndexOf('/')] : "";

    // ── Browsing ─────────────────────────────────────────────────────────────

    public void Navigate(string folder)
    {
        Run(() => { Files.List(folder); Folder = folder; Selected = null; Say(null); });
    }

    public void Select(string? path)
    {
        Selected = path;
        Raise();
    }

    // ── Editing ──────────────────────────────────────────────────────────────

    public bool Open(string path)
    {
        if (Dirty && !string.Equals(path, OpenPath, StringComparison.OrdinalIgnoreCase))
        {
            Say($"Save or discard the changes to {OpenPath} first.", error: true);
            return false;
        }
        return Run(() =>
        {
            var file = Files.ReadText(path);
            OpenPath = path; Selected = path; Buffer = _saved = file.Content; Revision++;
            Say(null);
        });
    }

    /// <summary>The editor reports its text; nothing is written until <see cref="Save"/>.</summary>
    public void Edit(string text)
    {
        if (OpenPath is null || text == Buffer) return;
        Buffer = text;
        Raise();
    }

    public bool Save()
    {
        if (OpenPath is null) return false;
        return Run(() =>
        {
            Files.WriteText(OpenPath, Buffer);
            _saved = Buffer;
            Say($"Saved {OpenPath}.");
        });
    }

    /// <summary>Throws the unsaved text away and loads the file again.</summary>
    public void Discard()
    {
        if (OpenPath is null) return;
        var path = OpenPath;
        Run(() => { var file = Files.ReadText(path); Buffer = _saved = file.Content; Revision++; Say(null); });
    }

    public void CloseFile()
    {
        if (Dirty) { Say($"Save or discard the changes to {OpenPath} first.", error: true); return; }
        OpenPath = null; Buffer = _saved = ""; Say(null);
    }

    // ── File operations (on the browsed folder and the selection) ────────────

    public void NewFile(string name) => Run(() =>
    {
        var path = Files.CreateFile(Combine(Folder, name));
        Selected = path;
        Say($"Created {path}.");
    });

    public void NewFolder(string name) => Run(() => { Selected = Files.CreateFolder(Combine(Folder, name)); Say($"Created {Selected}."); });

    public void Rename(string newName) => RunOnSelection(path =>
    {
        var renamed = Files.Rename(path, newName);
        Follow(path, renamed);
        Say($"Renamed to {renamed}.");
    });

    public void MoveTo(string folder) => RunOnSelection(path =>
    {
        var moved = Files.Move(path, folder);
        Follow(path, moved);
        Say($"Moved to {moved}.");
    });

    public void CopyTo(string folder) => RunOnSelection(path => Say($"Copied to {Files.Copy(path, folder)}."));

    public void Delete() => RunOnSelection(path =>
    {
        Files.Delete(path);
        if (OpenPath is not null && IsSameOrInside(OpenPath, path)) { OpenPath = null; Buffer = _saved = ""; }
        Selected = null;
        Say($"Deleted {path}.");
    });

    /// <summary>Copies files and folders from anywhere on the disk into the browsed folder.</summary>
    public void Import(IEnumerable<string> paths) => Run(() =>
    {
        var imported = Files.Import(paths, Folder);
        Selected = imported.Count > 0 ? imported[^1] : Selected;
        Say(imported.Count == 1 ? $"Imported {imported[0]}." : $"Imported {imported.Count} items into {(Folder.Length == 0 ? "the folder" : Folder)}.");
    });

    // ── Plumbing ─────────────────────────────────────────────────────────────

    private static string Combine(string folder, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Type a name first.");
        return folder.Length == 0 ? name : folder + "/" + name;
    }

    private static bool IsSameOrInside(string path, string folder)
        => string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The open file (or the selection) follows a rename or move.</summary>
    private void Follow(string from, string to)
    {
        if (OpenPath is not null && IsSameOrInside(OpenPath, from)) OpenPath = to + OpenPath[from.Length..];
        Selected = to;
    }

    private void RunOnSelection(Action<string> action)
    {
        if (Selected is null) { Say("Select a file or folder first.", error: true); return; }
        var path = Selected;
        Run(() => action(path));
    }

    private bool Run(Action action)
    {
        try { action(); Raise(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Fail(ex);
            return false;
        }
    }

    private void Fail(Exception ex)
    {
        Say(ex.Message, error: true);
        Raise();
    }

    private void Say(string? text, bool error = false) { Message = text; MessageIsError = error && text is not null; }

    private void Raise() => Changed?.Invoke();
}
