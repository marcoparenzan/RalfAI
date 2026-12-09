using System.Text.Json;

namespace RalfAI.Studio.Services;

/// <summary>The sessions that were open: their folders in tab order and the one that was shown.</summary>
public sealed record SavedSessions(IReadOnlyList<string> Folders, string? Active);

/// <summary>Remembers which sessions are open, so a start without arguments brings them back.</summary>
public interface ISessionList
{
    SavedSessions Load();
    void Save(SavedSessions sessions);
}

/// <summary>The list in a JSON file (by default under the user's local application data, not next to the program).</summary>
public sealed class JsonSessionList(string path) : ISessionList
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RalfAI", "studio-sessions.json");

    public SavedSessions Load()
    {
        try
        {
            if (!File.Exists(path)) return new([], null);
            return JsonSerializer.Deserialize<SavedSessions>(File.ReadAllText(path)) ?? new([], null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new([], null);                 // a damaged list only means starting empty
        }
    }

    public void Save(SavedSessions sessions)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(sessions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: not worth failing the window over
        }
    }
}

/// <summary>What the window asks of the operating system: choose a folder, confirm something.</summary>
public interface IDialogs
{
    string? PickFolder();
    /// <summary>Files to bring into the session folder; empty when the user cancels.</summary>
    IReadOnlyList<string> PickFiles();
    bool Confirm(string question);
    /// <summary>Lets the user browse the installed fonts and choose one; null when they cancel.</summary>
    StudioLayout? PickFont(StudioLayout current);
}
