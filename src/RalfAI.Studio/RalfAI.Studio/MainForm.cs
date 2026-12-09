using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using RalfAI.Studio.Components;
using RalfAI.Studio.Services;

namespace RalfAI.Studio;

/// <summary>
/// The window: a native flat toolbar on top, the Blazor page (tabs, conversation or files, prompt) in the middle, a native status bar
/// below. What is enabled or pressed, and what the status bar says, comes from <see cref="StudioCommands"/>; this class only draws it.
/// </summary>
public sealed class MainForm : Form
{
    private readonly StudioCommands _commands;
    private readonly LayoutService _layout;
    private readonly ToolStrip _toolbar = new();
    private readonly StatusStrip _status = new();
    private readonly Dictionary<Cmd, ToolStripButton> _buttons = [];
    private readonly ToolStripDropDownButton _modelMenu = new() { DisplayStyle = ToolStripItemDisplayStyle.Text, AutoToolTip = false };
    private string _modelsSignature = "";
    private readonly ToolStripStatusLabel _state = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft, AutoToolTip = false };
    private readonly ToolStripStatusLabel _note = new() { ForeColor = Color.DarkGoldenrod, Visible = false };
    private readonly ToolStripStatusLabel _context = new() { BorderSides = ToolStripStatusLabelBorderSides.Left, BorderStyle = Border3DStyle.Flat };
    private readonly ToolStripStatusLabel _model = new() { BorderSides = ToolStripStatusLabelBorderSides.Left, BorderStyle = Border3DStyle.Flat };
    private readonly ToolStripStatusLabel _cost = new() { BorderSides = ToolStripStatusLabelBorderSides.Left, BorderStyle = Border3DStyle.Flat };
    private readonly ToolStripStatusLabel _folder = new() { BorderSides = ToolStripStatusLabelBorderSides.Left, BorderStyle = Border3DStyle.Flat };

    public MainForm(IServiceProvider services)
    {
        _commands = (StudioCommands)services.GetService(typeof(StudioCommands))!;
        _layout = (LayoutService)services.GetService(typeof(LayoutService))!;
        Text = $"RalfAI Studio v{typeof(MainForm).Assembly.GetName().Version?.ToString(3)}";
        Width = 1300;
        Height = 850;
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;       // the size above is what it restores to

        var webView = new BlazorWebView
        {
            Dock = DockStyle.Fill,
            HostPage = "wwwroot/index.html",
            Services = services
        };
        webView.RootComponents.Add<App>("#app");

        BuildToolbar();
        BuildStatusBar();
        // Added in this order so docking puts the toolbar on top and the status bar at the bottom, with the page filling the rest.
        Controls.Add(webView);
        Controls.Add(_status);
        Controls.Add(_toolbar);

        ApplyFont();
        _layout.Changed += OnLayoutChanged;
        _commands.Changed += OnCommandsChanged;
        Refresh_();
    }

    private void BuildToolbar()
    {
        _toolbar.GripStyle = ToolStripGripStyle.Hidden;
        _toolbar.Dock = DockStyle.Top;
        _toolbar.RenderMode = ToolStripRenderMode.Professional;
        _toolbar.Renderer = FlatRenderer();
        _toolbar.Padding = new Padding(4, 2, 4, 2);

        Add(Cmd.OpenFolder, "Open folder…", "Open a folder in a new tab");
        Add(Cmd.CloseTab, "Close tab", "Close the current tab");
        _toolbar.Items.Add(new ToolStripSeparator());
        Add(Cmd.Chat, "Chat", "Show the conversation");
        Add(Cmd.Files, "Files", "Browse and edit the files of the folder");
        _toolbar.Items.Add(new ToolStripSeparator());
        Add(Cmd.Attach, "Attach", "Attach the files or picture on the clipboard to the next message (or paste them with Ctrl+V)");
        Add(Cmd.Send, "Send", "Send the message (Shift+Enter in the prompt)");
        Add(Cmd.Stop, "Stop", "Interrupt the request in progress");
        _toolbar.Items.Add(new ToolStripSeparator());
        Add(Cmd.NewFile, "New file", "New file in the folder shown");
        Add(Cmd.NewFolder, "New folder", "New folder in the folder shown");
        Add(Cmd.Import, "Import…", "Copy files from anywhere into the folder shown");
        Add(Cmd.Rename, "Rename", "Rename the selected file or folder");
        Add(Cmd.CopyTo, "Copy to…", "Copy the selection into another folder");
        Add(Cmd.MoveTo, "Move to…", "Move the selection into another folder");
        Add(Cmd.Delete, "Delete", "Move the selection to the Recycle Bin");
        _toolbar.Items.Add(new ToolStripSeparator());
        Add(Cmd.Save, "Save", "Save the file in the editor (Ctrl+S)");
        Add(Cmd.Discard, "Discard", "Throw away the unsaved changes");
        Add(Cmd.CloseFile, "Close file", "Close the file in the editor");

        // The model of the active tab, at the right edge: each tab keeps its own.
        var font = Add(Cmd.Font, "Font…", "Browse the installed fonts and choose the one (and the size) of the window");
        font.Alignment = ToolStripItemAlignment.Right;
        _modelMenu.Alignment = ToolStripItemAlignment.Right;
        _modelMenu.ToolTipText = "The model this tab talks to (the conversation continues with the new one)";
        _toolbar.Items.Add(_modelMenu);
    }

    /// <summary>Fills the model menu from the active tab; only when what it offers changed, so an open menu is not rebuilt under the user.</summary>
    private void RefreshModels()
    {
        var connections = _commands.Connections;
        var current = _commands.CurrentConnection;
        var signature = string.Join('|', connections.Select(c => c.Id)) + "#" + current;
        _modelMenu.Visible = connections.Count > 0;
        _modelMenu.Enabled = _commands.CanSelectConnection;
        _modelMenu.Text = "Model: " + (connections.FirstOrDefault(c => c.Id == current)?.Model ?? "default");
        if (signature == _modelsSignature) return;
        _modelsSignature = signature;
        _modelMenu.DropDownItems.Clear();
        foreach (var connection in connections)
        {
            var item = new ToolStripMenuItem(connection.Label) { Checked = connection.Id == current, Tag = connection.Id };
            item.Click += async (_, _) =>
            {
                try { await _commands.SelectConnectionAsync(connection.Id); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { MessageBox.Show(this, ex.Message, "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            _modelMenu.DropDownItems.Add(item);
        }
    }

    private ToolStripButton Add(Cmd command, string text, string tip)
    {
        var button = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = tip, AutoToolTip = false };
        button.Click += async (_, _) =>
        {
            try { await _commands.RunAsync(command); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { MessageBox.Show(this, ex.Message, "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        _buttons[command] = button;
        _toolbar.Items.Add(button);
        return button;
    }

    private void BuildStatusBar()
    {
        _status.RenderMode = ToolStripRenderMode.Professional;
        _status.Renderer = FlatRenderer();
        _status.SizingGrip = false;
        _status.Items.AddRange([_state, _note, _context, _model, _cost, _folder]);
    }

    /// <summary>A flat look: system colours, no gradients, no rounded corners.</summary>
    private static ToolStripProfessionalRenderer FlatRenderer()
        => new(new FlatColors()) { RoundedEdges = false };

    /// <summary>System colours with every gradient flattened to one colour.</summary>
    private sealed class FlatColors : ProfessionalColorTable
    {
        public FlatColors() => UseSystemColors = true;
        public override Color ToolStripGradientBegin => SystemColors.Control;
        public override Color ToolStripGradientMiddle => SystemColors.Control;
        public override Color ToolStripGradientEnd => SystemColors.Control;
        public override Color ToolStripBorder => SystemColors.ControlLight;
        public override Color StatusStripGradientBegin => SystemColors.Control;
        public override Color StatusStripGradientEnd => SystemColors.Control;
    }

    private Font? _font;

    private void OnLayoutChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(ApplyFont); } catch (InvalidOperationException) { /* the window is closing */ }
    }

    /// <summary>The native bars use the chosen font; the page gets it by its own script (see App.razor).</summary>
    private void ApplyFont()
    {
        var settings = _layout.Current;
        var old = _font;
        try { _font = new Font(settings.FontFamily, (float)settings.FontSize); }
        catch (ArgumentException) { _font = new Font(StudioLayout.Default.FontFamily, (float)StudioLayout.Default.FontSize); }
        _toolbar.Font = _font;
        _status.Font = _font;
        old?.Dispose();
    }

    private void OnCommandsChanged()
    {
        // Raised from whatever thread a session works on.
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(Refresh_); } catch (InvalidOperationException) { /* the window is closing */ }
    }

    private void Refresh_()
    {
        foreach (var (command, button) in _buttons)
        {
            button.Enabled = _commands.Enabled(command);
            button.Checked = _commands.Checked(command);
        }
        RefreshModels();
        var status = _commands.Status;
        _state.Text = status.State;
        _note.Text = status.Note ?? "";
        _note.Visible = status.Note is not null;
        _context.Text = status.Context;
        _model.Text = status.Model;
        _cost.Text = status.Cost;
        _folder.Text = status.Folder;
        _folder.ToolTipText = status.Folder;
        foreach (var label in new[] { _context, _model, _cost, _folder }) label.Visible = label.Text.Length > 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _commands.Changed -= OnCommandsChanged; _layout.Changed -= OnLayoutChanged; _font?.Dispose(); }
        base.Dispose(disposing);
    }
}
