using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RalfAI.SubAgents;

public enum WorkspaceChangeKind { Created, Modified, Deleted }

/// <param name="Path">Relative to the project, with forward slashes.</param>
public sealed record WorkspaceChange(string Path, WorkspaceChangeKind Kind)
{
    public string Short => $"{Kind.ToString()[0]} {Path}";
}

/// <param name="Applied">Files brought into the project.</param>
/// <param name="Conflicts">Files changed in the project since the copy was made: left alone.</param>
/// <param name="Rejected">Files the agent was not allowed to change (read-only contracts): left alone.</param>
public sealed record ApplyReport(IReadOnlyList<string> Applied, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Rejected);

/// <summary>
/// A sub-agent's own copy of the project, under <c>.ralfai/agents/&lt;id&gt;/work</c>. Several agents can build, test and edit at
/// the same time without touching each other or the project; what they changed is found by comparing the copy with a snapshot
/// taken when it was made, and is brought back into the project only on request (<see cref="Apply"/>), file by file, refusing
/// any file the project changed in the meantime and any read-only contract. Applied files go through
/// <see cref="FileChangeNotifier"/>, so <c>/undo</c> reverts them.
/// </summary>
public sealed class SubAgentWorkspace
{
    /// <summary>Folders that are not copied (and not compared): version control, RalfAI's own state, build output, dependencies.</summary>
    public static readonly string[] SkippedFolders =
        [".git", ".ralfai", "bin", "obj", "node_modules", ".vs", ".idea", "target", ".venv", "__pycache__"];

    private readonly Dictionary<string, string> _snapshot;

    private SubAgentWorkspace(string projectRoot, string id, Dictionary<string, string> snapshot)
    {
        ProjectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        Id = id;
        _snapshot = snapshot;
    }

    public string Id { get; }
    public string ProjectRoot { get; }

    /// <summary><c>.ralfai/agents/&lt;id&gt;</c>: the copy, the snapshot and the result live here.</summary>
    public string Folder => FolderOf(ProjectRoot, Id);

    /// <summary>The agent's copy of the project: its tools are rooted here.</summary>
    public string WorkRoot => Path.Combine(Folder, "work");

    public static string AgentsFolder(string projectRoot) => Path.Combine(Path.GetFullPath(projectRoot), ".ralfai", "agents");

    public static string FolderOf(string projectRoot, string id) => Path.Combine(AgentsFolder(projectRoot), id);

    /// <summary>
    /// Copies the project (without <see cref="SkippedFolders"/>) and records what it looked like. Throws
    /// <see cref="InvalidOperationException"/> if the copy would be over <paramref name="maxBytes"/> (0 = no limit).
    /// </summary>
    public static SubAgentWorkspace Create(string projectRoot, string id, long maxBytes = 0)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        var files = EnumerateFiles(root).ToList();
        if (maxBytes > 0)
        {
            var total = files.Sum(f => new FileInfo(f).Length);
            if (total > maxBytes)
                throw new InvalidOperationException(
                    $"the project is {total / 1024 / 1024} MB without build output, over the {maxBytes / 1024 / 1024} MB allowed for a sub-agent's copy (SubAgents:MaxCopyMegabytes)");
        }

        var snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var workspace = new SubAgentWorkspace(root, id, snapshot);
        Directory.CreateDirectory(workspace.WorkRoot);
        foreach (var file in files)
        {
            var relative = Relative(root, file);
            var target = Path.Combine(workspace.WorkRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            snapshot[relative] = Hash(file);
        }

        File.WriteAllText(Path.Combine(workspace.Folder, "snapshot.json"), JsonSerializer.Serialize(snapshot));
        return workspace;
    }

    /// <summary>A workspace made earlier (even by a previous session); null if there is none with that id.</summary>
    public static SubAgentWorkspace? Open(string projectRoot, string id)
    {
        if (id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var snapshotPath = Path.Combine(FolderOf(projectRoot, id), "snapshot.json");
        if (!File.Exists(snapshotPath) || !Directory.Exists(Path.Combine(FolderOf(projectRoot, id), "work"))) return null;
        var snapshot = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(snapshotPath));
        return snapshot is null ? null : new SubAgentWorkspace(projectRoot, id, new(snapshot, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Makes the files matching <paramref name="globs"/> read-only in the copy, so the agent's file tools cannot change or
    /// delete them (it can still add files next to them; <see cref="Apply"/> rejects those too).
    /// </summary>
    public void MarkReadOnly(IEnumerable<string> globs)
    {
        var rules = globs.Select(Glob).ToList();
        if (rules.Count == 0) return;
        foreach (var file in EnumerateFiles(WorkRoot))
            if (IsMatch(rules, Relative(WorkRoot, file)))
                File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
    }

    /// <summary>What the agent created, modified or deleted in its copy, compared with the snapshot.</summary>
    public IReadOnlyList<WorkspaceChange> Changes()
    {
        var changes = new List<WorkspaceChange>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in EnumerateFiles(WorkRoot))
        {
            var relative = Relative(WorkRoot, file);
            seen.Add(relative);
            if (!_snapshot.TryGetValue(relative, out var before)) changes.Add(new(relative, WorkspaceChangeKind.Created));
            else if (before != Hash(file)) changes.Add(new(relative, WorkspaceChangeKind.Modified));
        }
        changes.AddRange(_snapshot.Keys.Where(k => !seen.Contains(k)).Select(k => new WorkspaceChange(k, WorkspaceChangeKind.Deleted)));
        return changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Brings the agent's changes into the project. A file the project changed since the copy was made (or that appeared there
    /// meanwhile with different content) is a conflict, and a file matching <paramref name="readOnlyGlobs"/> is rejected: both are
    /// reported and left alone, the rest is applied.
    /// </summary>
    public ApplyReport Apply(IEnumerable<string> readOnlyGlobs)
    {
        var contracts = readOnlyGlobs.Select(Glob).ToList();
        var applied = new List<string>();
        var conflicts = new List<string>();
        var rejected = new List<string>();

        foreach (var change in Changes())
        {
            if (IsMatch(contracts, change.Path)) { rejected.Add(change.Short); continue; }

            var project = Path.Combine(ProjectRoot, change.Path.Replace('/', Path.DirectorySeparatorChar));
            var work = Path.Combine(WorkRoot, change.Path.Replace('/', Path.DirectorySeparatorChar));
            var current = File.Exists(project) ? Hash(project) : null;
            _snapshot.TryGetValue(change.Path, out var before);

            if (change.Kind == WorkspaceChangeKind.Deleted)
            {
                if (current is null) { applied.Add(change.Short); continue; }          // already gone
                if (current != before) { conflicts.Add(change.Short); continue; }
                FileChangeNotifier.BeforeChange(ProjectRoot, project);
                File.SetAttributes(project, FileAttributes.Normal);
                File.Delete(project);
                applied.Add(change.Short);
                continue;
            }

            var after = Hash(work);
            if (current == after) { applied.Add(change.Short); continue; }               // the project already has it
            if (current != before) { conflicts.Add(change.Short); continue; }            // changed (or created) there meanwhile

            FileChangeNotifier.BeforeChange(ProjectRoot, project);
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            if (File.Exists(project)) File.SetAttributes(project, FileAttributes.Normal);
            File.Copy(work, project, overwrite: true);
            File.SetAttributes(project, FileAttributes.Normal);
            applied.Add(change.Short);
        }
        return new(applied, conflicts, rejected);
    }

    /// <summary>Removes the copy and the snapshot (the saved result stays), including files made read-only.</summary>
    public void Delete()
    {
        if (Directory.Exists(WorkRoot))
        {
            foreach (var file in Directory.EnumerateFiles(WorkRoot, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(WorkRoot, recursive: true);
        }
        var snapshot = Path.Combine(Folder, "snapshot.json");
        if (File.Exists(snapshot)) File.Delete(snapshot);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static IEnumerable<string> EnumerateFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            foreach (var directory in Directory.EnumerateDirectories(folder))
                if (!SkippedFolders.Contains(Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase))
                    pending.Push(directory);
            foreach (var file in Directory.EnumerateFiles(folder))
                yield return file;
        }
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>A glob over relative paths: <c>*</c> within a folder name, <c>**</c> across folders, <c>?</c> one character.</summary>
    internal static Regex Glob(string pattern)
    {
        var normalized = pattern.Trim().Replace('\\', '/').TrimStart('/');
        if (normalized.EndsWith('/')) normalized += "**";
        var body = Regex.Escape(normalized).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new Regex("^" + body + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static bool IsMatch(IReadOnlyList<Regex> rules, string relativePath) => rules.Any(r => r.IsMatch(relativePath));
}
