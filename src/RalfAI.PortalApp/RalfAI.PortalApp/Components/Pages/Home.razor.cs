using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using RalfAI.PortalApp.Services;

namespace RalfAI.PortalApp.Components.Pages;

public partial class Home : IDisposable
{
    private const int MaxUploadBytes = 10 * 1024 * 1024;
    private const int MaxPreviewBytes = 1024 * 1024;
    private static readonly HashSet<string> PreviewExtensions = [".md", ".txt", ".json", ".cs", ".yaml", ".csv"];

    [CascadingParameter] private Task<AuthenticationState> AuthenticationStateTask { get; set; } = default!;
    [Inject] private PortalStore Store { get; set; } = default!;
    [Inject] private ChatRunner Runner { get; set; } = default!;
    [Inject] private ILogger<Home> Logger { get; set; } = default!;

    private string User = "", Prompt = "", Phase = "", StreamText = "";
    private string? Error, Preview;
    private bool Busy, ShowDraft, ConfirmDelete;
    private List<Conversation> Chats = [];
    private Conversation? Current;
    private List<string> Files = [];
    private readonly List<string> Logs = [];
    private readonly List<(string Path, string Label)> Pending = [];
    private CancellationTokenSource? Cancel;

    private const int MaxTitleLength = PortalStore.MaxTitleLength;
    private bool Renaming;
    private string RenameText = "";

    private bool CanSend => !string.IsNullOrWhiteSpace(Prompt) || Pending.Count > 0;

    protected override async Task OnInitializedAsync()
    {
        User = (await AuthenticationStateTask).User.Identity?.Name ?? throw new UnauthorizedAccessException();
        Refresh();
        if (Chats.Count > 0) Open(Chats[0].Id);
    }

    private void Refresh() => Chats = Store.List(User);

    private void Open(Guid id)
    {
        Current = Store.Get(User, id);
        Files = Current is null ? [] : Store.Files(User, id);
        Pending.Clear();
        Preview = null;
        ConfirmDelete = false;
        Renaming = false;
        Error = null;
    }

    private void StartRename()
    {
        if (Current is null || Busy) return;
        RenameText = Current.Title;
        Renaming = true;
        ConfirmDelete = false;
    }

    private void CancelRename() => Renaming = false;

    private void OnRenameKey(KeyboardEventArgs e)
    {
        if (e.Key == "Enter") SaveRename();
        else if (e.Key == "Escape") CancelRename();
    }

    private void SaveRename()
    {
        if (Current is null || Busy || string.IsNullOrWhiteSpace(RenameText)) return;
        try
        {
            Current = Store.Rename(User, Current.Id, RenameText) ?? Current;
            Renaming = false;
            Refresh();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Rename failed for conversation {Id}", Current.Id);
            Error = "Impossibile rinominare la conversazione.";
        }
    }

    private void NewChat()
    {
        var chat = Store.Create(User);
        Refresh();
        Open(chat.Id);
    }

    private void Delete()
    {
        if (Current is null || Busy) return;
        Store.Delete(User, Current.Id);
        Pending.Clear();
        Refresh();
        if (Chats.Count > 0) Open(Chats[0].Id);
        else { Current = null; Files = []; ConfirmDelete = false; Renaming = false; Preview = null; }
    }

    private void ToggleConfirmDelete() => ConfirmDelete = !ConfirmDelete;
    private void ToggleDraft() => ShowDraft = !ShowDraft;
    private void ClosePreview() => Preview = null;
    private void ClearPending() => Pending.Clear();
    private void Interrupt() => Cancel?.Cancel();

    private string Download(string file) => $"/download/{Current!.Id}?path={Uri.EscapeDataString(file)}";

    private void PreviewFile(string file)
    {
        try
        {
            var path = Store.Resolve(User, Current!.Id, file);
            if (new FileInfo(path).Length > MaxPreviewBytes) { Error = "Preview limitata a file di 1 MB."; return; }
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (!PreviewExtensions.Contains(ext)) { Error = "Usa Scarica per questo formato."; return; }
            var text = File.ReadAllText(path);
            Preview = ext == ".md" ? text : "~~~~\n" + text + "\n~~~~";
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Preview failed for {File}", file);
            Error = "Impossibile visualizzare il file.";
        }
    }

    private async Task Upload(InputFileChangeEventArgs e)
    {
        if (Busy) return;
        try
        {
            if (Current is null) NewChat();
            foreach (var file in e.GetMultipleFiles(10))
            {
                await using var stream = file.OpenReadStream(MaxUploadBytes);
                var name = await Store.Upload(User, Current!.Id, file.Name, stream);
                Pending.Add((name, file.Name));
            }
            Files = Store.Files(User, Current!.Id);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Upload failed");
            Error = "Upload non riuscito: " + ex.Message;
        }
    }

    private async Task Send()
    {
        if (Busy || !CanSend) return;
        if (Current is null) NewChat();

        var id = Current!.Id;
        var text = Prompt;
        if (Pending.Count > 0)
            text += "\n\nFile allegati nella workspace:\n" + string.Join('\n', Pending.Select(p => p.Path));

        Error = null;
        Busy = true;
        StreamText = "";
        Phase = "Invio…";
        Logs.Clear();
        Prompt = "";
        Pending.Clear();
        Cancel = new CancellationTokenSource();
        StateHasChanged(); // show the busy state before the long-running call

        try
        {
            Current = await Runner.Send(User, id, text, OnProgress, OnStream, AskPermission, Cancel.Token);
            Files = Store.Files(User, id);
            Refresh();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Chat request failed for conversation {Id}", id);
            Error = "Richiesta non completata. Ricarica la conversazione.";
        }
        finally
        {
            Busy = false;
            Cancel.Dispose();
            Cancel = null;
        }
    }

    // ── Approval of commands (the shell): the engine waits here until the user answers in the chat ──

    private PermissionRequest? PendingPermission;
    private TaskCompletionSource<PermissionAnswer>? PermissionAnswerSource;
    private static readonly TimeSpan PermissionTimeout = TimeSpan.FromMinutes(5);

    private async Task<PermissionAnswer> AskPermission(PermissionRequest request, CancellationToken ct)
    {
        var source = new TaskCompletionSource<PermissionAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        await InvokeAsync(() => { PermissionAnswerSource = source; PendingPermission = request; Phase = "In attesa della tua conferma…"; StateHasChanged(); });
        try { return await source.Task.WaitAsync(PermissionTimeout, ct); }
        catch (TimeoutException)
        {
            Logger.LogWarning("Command approval timed out and was refused: {Command}", request.Command);
            return PermissionAnswer.Deny;
        }
        finally
        {
            try { await InvokeAsync(() => { PendingPermission = null; PermissionAnswerSource = null; StateHasChanged(); }); }
            catch (ObjectDisposedException) { /* the circuit is gone: nobody to update */ }
        }
    }

    private void AnswerPermission(PermissionAnswer answer)
    {
        if (PendingPermission is { } request) Logger.LogInformation("Command {Answer} by the user: {Command}", answer, request.Command);
        PermissionAnswerSource?.TrySetResult(answer);
    }

    private void OnProgress(string message) => _ = InvokeAsync(() =>
    {
        Phase = message;
        Logs.Add(DateTime.Now.ToString("HH:mm:ss") + " " + message);
        if (Logs.Count > 100) Logs.RemoveAt(0);
        StateHasChanged();
    });

    private void OnStream(string chunk) => _ = InvokeAsync(() =>
    {
        StreamText += chunk;
        StateHasChanged();
    });

    public void Dispose() => Cancel?.Cancel();
}
