using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RalfAI;

/// <summary>
/// A single-pane file browser: navigate the filesystem, view files, open them in an external
/// editor, and rename/delete/create folders — used both to pick RalfAI's target folder (at
/// startup with no CLI argument, or via F7 during a session) and as a lightweight
/// general-purpose browser. Runs entirely inside the console via raw key reads, like
/// <see cref="InputCollector"/>.
/// </summary>
public sealed class FileBrowser
{
    /// <summary>Default external editor command when nothing is configured (see <see cref="Pick"/>).</summary>
    public const string DefaultEditor = "code.exe";

    /// <summary>Placeholder in the <c>FolderCommand</c> template replaced with the current folder.</summary>
    public const string CurrentFolderPlaceholder = "$currentFolder";

    private readonly string _editorCommand;
    private readonly string? _folderCommand;
    private string _path;
    private List<DirectoryEntry> _entries = [];
    private int _selected;
    private int _scrollOffset;
    private string? _message;

    private FileBrowser(string startDirectory, string editorCommand, string? folderCommand)
    {
        _path = Directory.Exists(startDirectory) ? Path.GetFullPath(startDirectory) : Directory.GetCurrentDirectory();
        _editorCommand = editorCommand;
        _folderCommand = string.IsNullOrWhiteSpace(folderCommand) ? null : folderCommand.Trim();
        Reload();
    }

    /// <summary>
    /// Opens the file browser. Returns the folder the user picked with F9, or <c>null</c> if
    /// they cancelled (F10/Esc). Falls back to a plain text prompt when stdin is redirected,
    /// since key-by-key reading requires a real console.
    /// </summary>
    /// <param name="editorCommand">
    /// Command used by F4 to open the selected file externally — resolved by the caller from
    /// the <c>Editor</c> config key (falls back to <see cref="DefaultEditor"/>, VS Code).
    /// </param>
    /// <param name="folderCommand">
    /// Optional command template from the <c>FolderCommand</c> config key (e.g.
    /// <c>wt -d "$currentFolder"</c>): when set, the browser shows it resolved against the
    /// current folder and F5 runs it. <c>null</c>/empty hides F5.
    /// </param>
    public static string? Pick(string startDirectory, string editorCommand = DefaultEditor, string? folderCommand = null)
    {
        if (Console.IsInputRedirected)
        {
            // Spectre's TextPrompt reads key-by-key via its own input abstraction, which throws
            // on redirected stdin even for plain text — use Console.ReadLine() directly instead,
            // same as InputCollector.CollectPlain() does for the same reason.
            AnsiConsole.MarkupLine($"[dim]Input non interattivo — invio vuoto usa {Markup.Escape(startDirectory)}.[/]");
            AnsiConsole.Markup("Target folder: ");
            string? path;
            try { path = Console.ReadLine(); }
            catch { return null; }

            path = string.IsNullOrWhiteSpace(path) ? startDirectory : path.Trim();
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }

        // Drawn over the conversation, which comes back untouched when the picker closes.
        using var overlay = FullScreenConsole.Overlay();
        return new FileBrowser(startDirectory, editorCommand, folderCommand).Run();
    }

    // ── Main loop ────────────────────────────────────────────────────────────

    private string? Run()
    {
        string? picked = null;

        while (true)
        {
            var action = Action.None;

            AnsiConsole.Live(RenderAll()).Start(ctx =>
            {
                var innerDone = false;
                while (!innerDone)
                {
                    ctx.UpdateTarget(RenderAll());
                    ctx.Refresh();

                    var key = Console.ReadKey(intercept: true);
                    _message = null;

                    switch (key.Key)
                    {
                        case ConsoleKey.UpArrow:   MoveSelection(-1); break;
                        case ConsoleKey.DownArrow: MoveSelection(1); break;
                        case ConsoleKey.PageUp:    MoveSelection(-10); break;
                        case ConsoleKey.PageDown:  MoveSelection(10); break;
                        case ConsoleKey.Enter:     EnterSelected(); break;
                        case ConsoleKey.Backspace: GoUp(); break;

                        case ConsoleKey.F1: action = Action.Help;         innerDone = true; break;
                        case ConsoleKey.F2: action = Action.Rename;       innerDone = true; break;
                        case ConsoleKey.F3: action = Action.View;         innerDone = true; break;
                        case ConsoleKey.F4: action = Action.OpenExternal; innerDone = true; break;
                        case ConsoleKey.F5: action = Action.FolderCommand; innerDone = true; break;
                        case ConsoleKey.F7: action = Action.MkDir;        innerDone = true; break;

                        case ConsoleKey.F8:
                        case ConsoleKey.Delete:
                            action = Action.Delete;
                            innerDone = true;
                            break;

                        case ConsoleKey.F9:
                            picked = _path;
                            action = Action.Quit;
                            innerDone = true;
                            break;

                        case ConsoleKey.F10:
                        case ConsoleKey.Escape:
                            picked = null;
                            action = Action.Quit;
                            innerDone = true;
                            break;
                    }
                }
            });

            switch (action)
            {
                case Action.Quit:         return picked;
                case Action.Help:         ShowHelp(); break;
                case Action.Rename:       RenameSelected(); break;
                case Action.View:         ViewSelected(); break;
                case Action.OpenExternal: OpenExternal(); break;
                case Action.FolderCommand: RunFolderCommand(); break;
                case Action.MkDir:        MakeDirectory(); break;
                case Action.Delete:       DeleteSelected(); break;
            }
        }
    }

    private enum Action { None, Quit, Help, Rename, View, OpenExternal, FolderCommand, MkDir, Delete }

    // ── Navigation ───────────────────────────────────────────────────────────

    private void MoveSelection(int delta)
    {
        if (_entries.Count == 0) return;
        _selected = Math.Clamp(_selected + delta, 0, _entries.Count - 1);
    }

    private void EnterSelected()
    {
        var entry = SelectedEntry();
        if (entry is null || !entry.Value.IsDirectory) return;

        var target = entry.Value.Name == ".."
            ? Directory.GetParent(_path)?.FullName ?? _path
            : Path.Combine(_path, entry.Value.Name);

        NavigateTo(target);
    }

    private void GoUp()
    {
        var parent = Directory.GetParent(_path)?.FullName;
        if (parent is not null) NavigateTo(parent);
    }

    private void NavigateTo(string path)
    {
        try
        {
            _path = Path.GetFullPath(path);
            Reload();
        }
        catch (Exception ex)
        {
            _message = $"[red]Cannot open folder: {Markup.Escape(ex.Message)}[/]";
        }
    }

    private DirectoryEntry? SelectedEntry()
        => _selected >= 0 && _selected < _entries.Count ? _entries[_selected] : null;

    private void Reload()
    {
        _entries = DirectoryListing.Load(_path);
        _selected = 0;
        _scrollOffset = 0;
    }

    // ── File operations (run outside the Live display) ─────────────────────

    private void RenameSelected()
    {
        var entry = SelectedEntry();
        if (entry is null || entry.Value.Name == "..")
        {
            _message = "[yellow]Nothing to rename.[/]";
            return;
        }

        var oldPath = Path.Combine(_path, entry.Value.Name);
        var newName = AnsiConsole.Prompt(
            new TextPrompt<string>($"New name for [bold]{Markup.Escape(entry.Value.Name)}[/]:")
                .DefaultValue(entry.Value.Name));

        if (string.IsNullOrWhiteSpace(newName) || newName == entry.Value.Name) return;

        var newPath = Path.Combine(_path, newName);
        try
        {
            if (entry.Value.IsDirectory) Directory.Move(oldPath, newPath);
            else File.Move(oldPath, newPath);
            _message = $"[green]Renamed to {Markup.Escape(newName)}.[/]";
        }
        catch (Exception ex)
        {
            _message = $"[red]Rename failed: {Markup.Escape(ex.Message)}[/]";
        }

        Reload();
    }

    private void MakeDirectory()
    {
        var name = AnsiConsole.Prompt(new TextPrompt<string>("New folder name:"));
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            Directory.CreateDirectory(Path.Combine(_path, name));
            _message = $"[green]Created {Markup.Escape(name)}.[/]";
        }
        catch (Exception ex)
        {
            _message = $"[red]Could not create folder: {Markup.Escape(ex.Message)}[/]";
        }

        Reload();
    }

    private void DeleteSelected()
    {
        var entry = SelectedEntry();
        if (entry is null || entry.Value.Name == "..")
        {
            _message = "[yellow]Nothing to delete.[/]";
            return;
        }

        var path = Path.Combine(_path, entry.Value.Name);
        var kind = entry.Value.IsDirectory ? "folder (and everything inside it)" : "file";
        var confirmed = AnsiConsole.Confirm(
            $"Delete {kind} [red]{Markup.Escape(entry.Value.Name)}[/]?", defaultValue: false);
        if (!confirmed) return;

        try
        {
            if (entry.Value.IsDirectory) Directory.Delete(path, recursive: true);
            else File.Delete(path);
            _message = $"[green]Deleted {Markup.Escape(entry.Value.Name)}.[/]";
        }
        catch (Exception ex)
        {
            _message = $"[red]Delete failed: {Markup.Escape(ex.Message)}[/]";
        }

        Reload();
    }

    private void ViewSelected()
    {
        var entry = SelectedEntry();
        if (entry is null || entry.Value.IsDirectory)
        {
            _message = "[yellow]Select a file to view.[/]";
            return;
        }

        FileViewer.Show(Path.Combine(_path, entry.Value.Name), entry.Value.Name);
        AnsiConsole.Clear();
    }

    /// <summary>
    /// Opens the selected file in the configured external editor (<see cref="_editorCommand"/>,
    /// resolved by the caller from the <c>Editor</c> config key — <see cref="DefaultEditor"/>,
    /// VS Code, if unset). Fire-and-forget: doesn't wait for the editor to close.
    /// </summary>
    private void OpenExternal()
    {
        var entry = SelectedEntry();
        if (entry is null || entry.Value.IsDirectory)
        {
            _message = "[yellow]Select a file to open.[/]";
            return;
        }

        var path = Path.Combine(_path, entry.Value.Name);
        try
        {
            var psi = new ProcessStartInfo(_editorCommand) { UseShellExecute = true };
            psi.ArgumentList.Add(path);
            Process.Start(psi);
            _message = $"[green]Opened {Markup.Escape(entry.Value.Name)} in {Markup.Escape(_editorCommand)}.[/]";
        }
        catch (Exception ex)
        {
            _message = $"[red]Could not open '{Markup.Escape(_editorCommand)}': {Markup.Escape(ex.Message)}. " +
                        "Set \"Editor\" in appsettings.json to the right command.[/]";
        }
    }

    /// <summary>
    /// The <c>FolderCommand</c> template with <see cref="CurrentFolderPlaceholder"/> replaced by
    /// <paramref name="folder"/> — quoting is up to the template (<c>"$currentFolder"</c>).
    /// </summary>
    public static string ResolveFolderCommand(string template, string folder)
        => template.Replace(CurrentFolderPlaceholder, folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs the configured <c>FolderCommand</c> on the current folder through the shell
    /// (<c>cmd /c</c> on Windows, <c>/bin/sh -c</c> elsewhere), in the current folder, without
    /// a console window of its own. Fire-and-forget, like <see cref="OpenExternal"/>.
    /// </summary>
    private void RunFolderCommand()
    {
        if (_folderCommand is null)
        {
            _message = "[yellow]No FolderCommand configured — set \"FolderCommand\" in appsettings.json " +
                       "(e.g. \"wt -d \\\"$currentFolder\\\"\").[/]";
            return;
        }

        var command = ResolveFolderCommand(_folderCommand, _path);
        try
        {
            // cmd gets the raw string: ArgumentList would escape the template's quotes as \",
            // which cmd doesn't understand.
            var psi = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("cmd.exe", "/c " + command)
                : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = _path;
            Process.Start(psi);
            _message = $"[green]Launched: {Markup.Escape(command)}[/]";
        }
        catch (Exception ex)
        {
            _message = $"[red]Could not run '{Markup.Escape(command)}': {Markup.Escape(ex.Message)}[/]";
        }
    }

    private void ShowHelp()
    {
        var table = new Table()
            .RoundedBorder()
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[bold]Key[/]").Centered())
            .AddColumn("[bold]What it does[/]");

        table.AddRow("[cyan]↑ / ↓[/]",       "Move selection");
        table.AddRow("[cyan]PgUp / PgDn[/]", "Move selection by 10");
        table.AddRow("[cyan]Enter[/]",       "Open folder");
        table.AddRow("[cyan]Backspace[/]",   "Go up one level");
        table.AddRow("[green]F9[/]",         "Use the current folder as RalfAI target");
        table.AddRow("[cyan]F3[/]",          "View file (scrollable, read-only)");
        table.AddRow("[cyan]F4[/]",          "Open file in external editor (Editor config, default VS Code)");
        table.AddRow("[cyan]F5[/]",          _folderCommand is null
            ? "[dim]Run FolderCommand on the current folder (not configured)[/]"
            : $"Run [bold]{Markup.Escape(ResolveFolderCommand(_folderCommand, _path))}[/]");
        table.AddRow("[cyan]F2[/]",          "Rename");
        table.AddRow("[cyan]F7[/]",          "Create new folder");
        table.AddRow("[red]F8 / Del[/]",     "Delete (asks for confirmation)");
        table.AddRow("[grey]F1[/]",          "Show this table");
        table.AddRow("[red]F10 / Esc[/]",    "Cancel and return");

        AnsiConsole.WriteLine();
        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[dim]Premi un tasto per continuare…[/]");
        Console.ReadKey(intercept: true);
    }

    // ── Rendering ────────────────────────────────────────────────────────────

    private IRenderable RenderAll()
    {
        var windowHeight = Console.IsOutputRedirected ? 24 : Console.WindowHeight;
        var listHeight = Math.Max(5, windowHeight - (_folderCommand is null ? 6 : 7));

        var panel = RenderPanel(listHeight);

        var hint = _message
            ?? "[dim]↑↓ move · PgUp/PgDn page · Enter open · ⌫ up · F9 use folder · " +
               "F2 rename · F7 mkdir · F8/Del delete · F3 view · F4 open external · " +
               (_folderCommand is null ? "" : "F5 run command · ") +
               "F1 help · F10/Esc cancel[/]";

        if (_folderCommand is null)
            return new Rows(panel, new Markup(hint));

        // The resolved command stays visible so it can also be copied and run by hand.
        var command = new Markup($"[dim]F5 ›[/] [yellow]{Markup.Escape(ResolveFolderCommand(_folderCommand, _path))}[/]");
        return new Rows(panel, command, new Markup(hint));
    }

    private IRenderable RenderPanel(int listHeight)
    {
        var start = Math.Clamp(_scrollOffset, 0, Math.Max(0, _entries.Count - listHeight));
        if (_selected < start) start = _selected;
        if (_selected >= start + listHeight) start = _selected - listHeight + 1;
        _scrollOffset = start;

        var lines = new List<string>();
        var end = Math.Min(_entries.Count, start + listHeight);
        for (var i = start; i < end; i++)
        {
            var e = _entries[i];
            var name = e.IsDirectory ? $"{e.Name}/" : e.Name;
            var sizeText = e.IsDirectory ? "" : DirectoryListing.FormatSize(e.Size);
            var line = $"{DirectoryListing.Truncate(name, 60),-60}{sizeText,10}";

            var escaped = Markup.Escape(line);
            if (i == _selected)
                lines.Add($"[invert]{escaped}[/]");
            else if (e.IsDirectory)
                lines.Add($"[blue]{escaped}[/]");
            else
                lines.Add(escaped);
        }

        if (_entries.Count == 0)
            lines.Add("[dim](empty)[/]");

        return new Panel(string.Join("\n", lines))
        {
            Header = new PanelHeader($" {Markup.Escape(DirectoryListing.Truncate(_path, 70))} "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse("cyan"),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true
        };
    }
}
