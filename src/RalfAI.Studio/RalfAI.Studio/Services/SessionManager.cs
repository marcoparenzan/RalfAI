using Microsoft.Extensions.Configuration;

namespace RalfAI.Studio.Services;

/// <summary>
/// The open sessions of the window (one tab each) and which one is shown. Every change to the list is saved at once, so the
/// next start without arguments reopens what was open - also after a crash.
/// </summary>
public sealed class SessionManager
{
    private readonly List<SessionHost> _sessions = [];
    private readonly ISessionList _list;
    private readonly Func<string, Task<SessionHost>> _opener;

    public SessionManager(IConfiguration config, ISessionList? list = null, Func<string, Task<SessionHost>>? opener = null)
    {
        Configuration = config;
        _list = list ?? new JsonSessionList(JsonSessionList.DefaultPath);
        _opener = opener ?? (folder => SessionHost.OpenAsync(config, folder, null, this));
    }

    public IConfiguration Configuration { get; }
    public IReadOnlyList<SessionHost> Sessions => _sessions;
    public SessionHost? Active { get; private set; }

    /// <summary>Raised when sessions are added or removed, the active one changes, or any session changes (state, progress).</summary>
    public event Action? Changed;

    /// <summary>Opens a session on a folder, or shows the one already open on it. The new one becomes the active tab.</summary>
    public async Task<SessionHost> OpenAsync(string folder)
    {
        folder = Normalize(folder);
        var existing = Find(folder);
        if (existing is not null) { Activate(existing); return existing; }

        var session = await _opener(folder);
        // Two requests for the same folder may have crossed while it was opening.
        if (Find(folder) is { } raced) { Activate(raced); return raced; }
        Add(session);
        return session;
    }

    /// <summary>
    /// Reopens the saved sessions (those whose folder still exists), all at once, keeping their order and the tab that was
    /// shown. A folder that cannot be opened is skipped and reported; returns what could not be opened.
    /// </summary>
    public async Task<IReadOnlyList<string>> RestoreAsync()
    {
        var saved = _list.Load();
        var folders = saved.Folders.Where(Directory.Exists).Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var failed = new List<string>();
        var opened = await Task.WhenAll(folders.Select(async folder =>
        {
            try { return await _opener(folder); }
            catch (Exception ex) when (ex is not OperationCanceledException) { lock (failed) failed.Add($"{folder}: {ex.Message}"); return null; }
        }));
        foreach (var session in opened.OfType<SessionHost>()) Attach(session);
        var active = opened.OfType<SessionHost>().FirstOrDefault(s => saved.Active is not null && Same(s.Folder, saved.Active))
                     ?? opened.OfType<SessionHost>().FirstOrDefault();
        if (active is not null) Active = active;
        Save();
        Changed?.Invoke();
        return failed;
    }

    public void Add(SessionHost session)
    {
        Attach(session);
        Active = session;
        Save();
        Changed?.Invoke();
    }

    public void Activate(SessionHost session)
    {
        if (!_sessions.Contains(session)) return;
        Active = session;
        Save();
        Changed?.Invoke();
    }

    /// <summary>Closes a tab: a request still running is interrupted. The next tab to the left (or right) is shown.</summary>
    public void Close(SessionHost session)
    {
        var index = _sessions.IndexOf(session);
        if (index < 0) return;
        session.Cancel();
        session.Changed -= Relay;
        _sessions.RemoveAt(index);
        if (ReferenceEquals(Active, session))
            Active = _sessions.Count == 0 ? null : _sessions[Math.Min(Math.Max(index - 1, 0), _sessions.Count - 1)];
        Save();
        Changed?.Invoke();
    }

    private void Attach(SessionHost session)
    {
        if (_sessions.Contains(session)) return;
        _sessions.Add(session);
        session.Changed += Relay;
    }

    private void Relay() => Changed?.Invoke();

    private void Save() => _list.Save(new SavedSessions(_sessions.Select(s => s.Folder).ToList(), Active?.Folder));

    private SessionHost? Find(string folder) => _sessions.FirstOrDefault(s => Same(s.Folder, folder));

    private static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string folder) => Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
