using System.Text;

namespace RalfAI.Studio.Services;

/// <param name="Path">Relative to the session folder, with '/' separators; "" is the folder itself.</param>
public sealed record FileNode(string Path, string Name, bool IsFolder, long Size);

/// <param name="HasBom">Kept when the file is saved again, so editing does not change the encoding.</param>
public sealed record TextFile(string Content, bool HasBom);

/// <summary>
/// The file operations of the browser, confined to one session folder: list, read, write, create, rename, move, copy, delete, import.
/// Every change is announced to <see cref="FileChangeNotifier"/> first, so while the agent is working the journal of that folder
/// saves the old content and <c>/undo</c> reverts it as for the agent's own edits (between turns nothing is recorded: a manual edit is not an agent change).
/// </summary>
public sealed class ProjectFiles
{
    public const long MaxEditableBytes = 2 * 1024 * 1024;

    // Never useful to browse; .ralfai holds the agent's own state (undo checkpoints, logs).
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase) { ".git", ".ralfai" };

    private readonly string _root;
    private readonly Action<string> _delete;

    /// <param name="delete">How a file or folder is removed; by default it goes to the Recycle Bin, so a delete can be taken back.</param>
    public ProjectFiles(string root, Action<string>? delete = null)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _delete = delete ?? SendToRecycleBin;
    }

    private static void SendToRecycleBin(string full)
    {
        if (Directory.Exists(full))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    public string Root => _root;

    /// <summary>The full path of <paramref name="relative"/>, refusing anything that leaves the folder.</summary>
    public string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar).TrimStart('\\', '/')));
        if (!string.Equals(full, _root, StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"'{relative}' is outside the session folder.");
        return full;
    }

    private string Relative(string full)
        => full.Length <= _root.Length ? "" : full[(_root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');

    public IReadOnlyList<FileNode> List(string relativeFolder = "")
    {
        var folder = Resolve(relativeFolder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"'{relativeFolder}' is not a folder.");
        var folders = new DirectoryInfo(folder).EnumerateDirectories()
            .Where(d => !Hidden.Contains(d.Name))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new FileNode(Relative(d.FullName), d.Name, true, 0));
        var files = new DirectoryInfo(folder).EnumerateFiles()
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new FileNode(Relative(f.FullName), f.Name, false, f.Length));
        return [.. folders, .. files];
    }

    // ── Read and write ───────────────────────────────────────────────────────

    /// <summary>The text of a file; refuses big files and binaries (a NUL byte in the first 8 KB) rather than showing garbage.</summary>
    public TextFile ReadText(string relative)
    {
        var full = Resolve(relative);
        var info = new FileInfo(full);
        if (!info.Exists) throw new FileNotFoundException($"'{relative}' does not exist.");
        if (info.Length > MaxEditableBytes) throw new InvalidDataException($"'{relative}' is too big to edit ({info.Length / 1024} KB, limit {MaxEditableBytes / 1024} KB).");
        var bytes = File.ReadAllBytes(full);
        if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 8192)) >= 0) throw new InvalidDataException($"'{relative}' is a binary file.");
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return new TextFile(new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    /// <summary>Writes <paramref name="content"/>, creating the file and its folders if needed; an existing BOM is kept.</summary>
    public void WriteText(string relative, string content)
    {
        var full = Resolve(relative);
        if (Directory.Exists(full)) throw new IOException($"'{relative}' is a folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var keepBom = File.Exists(full) && HasBom(full);
        FileChangeNotifier.BeforeChange(_root, full);
        File.WriteAllText(full, content, new UTF8Encoding(keepBom));
    }

    private static bool HasBom(string full)
    {
        using var stream = File.OpenRead(full);
        Span<byte> head = stackalloc byte[3];
        return stream.Read(head) == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
    }

    // ── Create, rename, move, copy, delete ───────────────────────────────────

    public string CreateFile(string relative)
    {
        var full = Resolve(relative);
        if (File.Exists(full) || Directory.Exists(full)) throw new IOException($"'{relative}' already exists.");
        WriteText(relative, "");
        return Relative(full);
    }

    public string CreateFolder(string relative)
    {
        var full = Resolve(relative);
        if (File.Exists(full) || Directory.Exists(full)) throw new IOException($"'{relative}' already exists.");
        Directory.CreateDirectory(full);
        return Relative(full);
    }

    public string Rename(string relative, string newName)
    {
        if (newName.Length == 0 || newName.IndexOfAny(['/', '\\']) >= 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"'{newName}' is not a valid name.");
        var source = Resolve(relative);
        return MoveTo(source, Path.Combine(Path.GetDirectoryName(source)!, newName));
    }

    public string Move(string relative, string targetFolder)
    {
        var source = Resolve(relative);
        var folder = Resolve(targetFolder);
        if (Directory.Exists(source) && (string.Equals(folder, source, StringComparison.OrdinalIgnoreCase)
                                         || folder.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("A folder cannot be moved into itself.");
        return MoveTo(source, Path.Combine(folder, Path.GetFileName(source)));
    }

    private string MoveTo(string source, string destination)
    {
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) return Relative(source);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException($"'{Relative(destination)}' already exists.");
        Announce(source);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
        FileChangeNotifier.BeforeChange(_root, destination);
        return Relative(destination);
    }

    /// <summary>Copies into <paramref name="targetFolder"/>; a name already taken becomes "name (2).ext".</summary>
    public string Copy(string relative, string targetFolder)
    {
        var source = Resolve(relative);
        return CopyFrom(source, Resolve(targetFolder));
    }

    /// <summary>Brings files and folders from anywhere on the disk into <paramref name="targetFolder"/>; returns their new relative paths.</summary>
    public IReadOnlyList<string> Import(IEnumerable<string> externalPaths, string targetFolder)
    {
        var folder = Resolve(targetFolder);
        var imported = new List<string>();
        foreach (var path in externalPaths)
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException($"'{path}' does not exist.");
            imported.Add(CopyFrom(full, folder));
        }
        return imported;
    }

    private string CopyFrom(string source, string folder)
    {
        var isFolder = Directory.Exists(source);
        if (!isFolder && !File.Exists(source)) throw new FileNotFoundException($"'{source}' does not exist.");
        if (isFolder && (string.Equals(folder, source, StringComparison.OrdinalIgnoreCase)
                         || folder.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("A folder cannot be copied into itself.");
        Directory.CreateDirectory(folder);
        var destination = UniquePath(folder, Path.GetFileName(source), isFolder);
        if (isFolder) CopyDirectory(source, destination);
        else
        {
            FileChangeNotifier.BeforeChange(_root, destination);
            File.Copy(source, destination);
        }
        return Relative(destination);
    }

    private void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            FileChangeNotifier.BeforeChange(_root, target);
            File.Copy(file, target);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    private static string UniquePath(string folder, string name, bool isFolder)
    {
        var candidate = Path.Combine(folder, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? "" : Path.GetExtension(name);
        for (var n = 2; ; n++)
        {
            candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    public void Delete(string relative)
    {
        var full = Resolve(relative);
        if (string.Equals(full, _root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The session folder itself cannot be deleted.");
        if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException($"'{relative}' does not exist.");
        Announce(full);
        _delete(full);
    }

    /// <summary>Announces a file, or every file of a folder, that is about to disappear or move.</summary>
    private void Announce(string full)
    {
        if (File.Exists(full)) { FileChangeNotifier.BeforeChange(_root, full); return; }
        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            FileChangeNotifier.BeforeChange(_root, file);
    }

}
