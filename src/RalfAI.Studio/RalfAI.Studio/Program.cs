using Microsoft.Extensions.DependencyInjection;
using RalfAI.Studio.Services;

namespace RalfAI.Studio;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        if (args.Any(arg => arg is "--version" or "-v"))
        {
            MessageOrConsole($"RalfAI Studio {version}");
            return;
        }

        if (args.Any(arg => arg is "--help" or "-h"))
        {
            MessageOrConsole($"RalfAI Studio {version}\nUsage: RalfAI.Studio [folder] [--config <file or folder>]");
            return;
        }

        var configFlag = Array.IndexOf(args, "--config");
        var configPath = configFlag >= 0 && configFlag + 1 < args.Length ? args[configFlag + 1] : null;
        var folderArgument = args.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || args[i - 1] != "--config")).FirstOrDefault();

        // One window per user: a second launch hands its folder to the window that is open and ends, before any window of its own.
        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);   // so the open window may come to the front
            var handedOver = SingleInstance.SendAsync(folderArgument is null ? null : Path.GetFullPath(folderArgument)).GetAwaiter().GetResult();
            if (!handedOver)
            {
                ApplicationConfiguration.Initialize();
                MessageBox.Show("RalfAI Studio is already running but did not answer. Close it and start it again.", "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }

        ApplicationConfiguration.Initialize();

        // A folder on the command line opens that one session; without one, the sessions open at the last close come back.
        var folderToOpen = folderArgument is not null ? Path.GetFullPath(folderArgument) : null;
        var list = new JsonSessionList(JsonSessionList.DefaultPath);
        if (folderToOpen is null && list.Load().Folders.Count(Directory.Exists) == 0)
        {
            folderToOpen = LastFolderStore.Load() ?? new FormsDialogs().PickFolder();
            if (folderToOpen is null) return;
        }
        if (folderToOpen is not null) LastFolderStore.Save(folderToOpen);

        var services = new ServiceCollection();
        services.AddWindowsFormsBlazorWebView();
        var manager = new SessionManager(Load(configPath), list);
        services.AddSingleton(manager);
        var dialogs = new FormsDialogs();
        var clipboard = new FormsClipboard();
        services.AddSingleton<IDialogs>(dialogs);
        services.AddSingleton<IClipboardSource>(clipboard);
        var layout = new LayoutService();
        services.AddSingleton(layout);
        services.AddSingleton(new StudioCommands(manager, dialogs, clipboard, layout));
        using var provider = services.BuildServiceProvider();

        var form = new MainForm(provider);
        // Engines are created off the UI thread; the window shows the tabs as they arrive.
        form.Shown += async (_, _) =>
        {
            // From now on a second launch is answered: its folder opens as a tab here.
            instance.Listen(request => form.BeginInvoke((Action)(async () => await HandleRequestAsync(form, manager, request))));
            try
            {
                if (folderToOpen is not null) await manager.OpenAsync(folderToOpen);
                else
                {
                    var failed = await manager.RestoreAsync();
                    if (failed.Count > 0)
                        MessageBox.Show(form, "Could not reopen:" + Environment.NewLine + string.Join(Environment.NewLine, failed), "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, ex.Message, "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
                if (manager.Sessions.Count == 0) form.Close();
            }
        };
        Application.Run(form);
    }

    /// <summary>A second launch asked for a folder (or only to come forward): bring the window up and open the tab.</summary>
    private static async Task HandleRequestAsync(Form form, SessionManager manager, string request)
    {
        try
        {
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
            if (request.Length == 0) return;
            if (!Directory.Exists(request))
            {
                MessageBox.Show(form, $"The folder does not exist:{Environment.NewLine}{request}", "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            LastFolderStore.Save(request);
            await manager.OpenAsync(request);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MessageBox.Show(form, ex.Message, "RalfAI Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static Microsoft.Extensions.Configuration.IConfiguration Load(string? path)
    {
        try { return RalfAIConfig.Load(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            MessageBox.Show(ex.Message, "RalfAI Studio - configuration", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.Exit(1);
            throw;
        }
    }

    private static void MessageOrConsole(string text) => MessageBox.Show(text, "RalfAI Studio");
}

/// <summary>The Windows clipboard. Read on the UI thread (where Blazor events run): the clipboard needs a single-threaded apartment.</summary>
internal sealed class FormsClipboard : IClipboardSource
{
    public IReadOnlyList<string> Files()
        => Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList().Cast<string>().ToArray() : [];

    public byte[]? ImagePng()
    {
        if (!Clipboard.ContainsImage()) return null;
        using var image = Clipboard.GetImage();
        if (image is null) return null;
        using var stream = new MemoryStream();
        image.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }
}

/// <summary>The window's questions to the user, as Windows dialogs (called on the UI thread, which is where Blazor events run).</summary>
internal sealed class FormsDialogs : IDialogs
{
    public string? PickFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose the folder to work in", UseDescriptionForTitle = true };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
    }

    public IReadOnlyList<string> PickFiles()
    {
        using var dialog = new OpenFileDialog { Title = "Choose the files to import", Multiselect = true, CheckFileExists = true };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.FileNames : [];
    }

    public StudioLayout? PickFont(StudioLayout current)
    {
        // The system's own font dialog lists every installed family; the page and the bars take the family and the size.
        using var start = new Font(current.FontFamily, (float)current.FontSize);
        using var dialog = new FontDialog
        {
            Font = start, FontMustExist = true, ShowEffects = false, ShowColor = false, AllowVectorFonts = true,
            MinSize = (int)StudioLayout.MinSize, MaxSize = (int)StudioLayout.MaxSize
        };
        return dialog.ShowDialog() == DialogResult.OK ? new StudioLayout(dialog.Font.FontFamily.Name, dialog.Font.SizeInPoints) : null;
    }

    public bool Confirm(string question)
        => MessageBox.Show(question, "RalfAI Studio", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
}

internal static class NativeMethods
{
    public const int AnyProcess = -1;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool AllowSetForegroundWindow(int processId);
}
