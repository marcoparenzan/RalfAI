using System.Text;

namespace RalfAI.Studio.Services;

/// <summary>What the clipboard holds, as the window reads it (files copied in Explorer, or a picture such as a screenshot).</summary>
public interface IClipboardSource
{
    /// <summary>Full paths of the files and folders on the clipboard; empty when there are none.</summary>
    IReadOnlyList<string> Files();
    /// <summary>The picture on the clipboard encoded as PNG; null when there is none.</summary>
    byte[]? ImagePng();
}

/// <param name="RelativePath">Relative to the session folder with '/': how the agent's file tools name it.</param>
public sealed record Attachment(string Name, string FullPath, string RelativePath, bool IsImage, long Size);

public sealed record AttachResult(IReadOnlyList<Attachment> Added, IReadOnlyList<string> Warnings);

/// <summary>
/// Turns the clipboard into attachments of the next message. A file already inside the session folder is used where it is;
/// any other file, and a picture with no file behind it, is saved under <c>.ralfai/attachments</c> so the agent can read it by path.
/// Nothing here deletes: those copies stay until the user removes them.
/// </summary>
public static class ClipboardAttachments
{
    public const string Folder = ".ralfai/attachments";
    public const int MaxPending = 12;
    public const long MaxFileBytes = 10 * 1024 * 1024;

    public static AttachResult Read(IClipboardSource source, string sessionFolder, int alreadyPending = 0)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sessionFolder));
        var added = new List<Attachment>();
        var warnings = new List<string>();

        void Add(Attachment attachment)
        {
            if (alreadyPending + added.Count >= MaxPending) { warnings.Add($"At most {MaxPending} attachments per message; skipped {attachment.Name}."); return; }
            added.Add(attachment);
        }

        var files = source.Files();
        foreach (var path in files)
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            if (Directory.Exists(path)) { warnings.Add($"{name}: folders are not attached (import it in Files and mention it instead)."); continue; }
            if (!File.Exists(path)) { warnings.Add($"{name}: the file no longer exists."); continue; }
            var size = new FileInfo(path).Length;
            if (size > MaxFileBytes) { warnings.Add($"{name}: {size / 1024 / 1024} MB is over the {MaxFileBytes / 1024 / 1024} MB limit."); continue; }

            var full = Path.GetFullPath(path);
            var inside = full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                         && !Relative(root, full).StartsWith(".ralfai/undo", StringComparison.OrdinalIgnoreCase);
            if (!inside) full = CopyIn(root, full);
            Add(new Attachment(name, full, Relative(root, full), ImageAttachments.IsImagePath(full), size));
        }

        if (files.Count == 0 && source.ImagePng() is { Length: > 0 } png)
        {
            var folder = Path.Combine(root, Folder.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(folder);
            var full = Unique(folder, $"clip-{DateTime.Now:yyyyMMdd-HHmmss}", ".png");
            File.WriteAllBytes(full, png);
            Add(new Attachment(Path.GetFileName(full), full, Relative(root, full), true, png.Length));
        }
        else if (files.Count == 0)
            warnings.Add("The clipboard holds no files or picture.");

        return new AttachResult(added, warnings);
    }

    /// <summary>The line added to the text the model gets, so it knows where each attachment is. The user's own text is not changed.</summary>
    public static string Describe(IReadOnlyList<Attachment> attachments)
    {
        if (attachments.Count == 0) return "";
        var text = new StringBuilder("\n\nAttached by the user (paths relative to the project folder; pictures are also shown to you):");
        foreach (var a in attachments) text.Append("\n- ").Append(a.RelativePath);
        return text.ToString();
    }

    private static string CopyIn(string root, string source)
    {
        var folder = Path.Combine(root, Folder.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(folder);
        var destination = Unique(folder, Path.GetFileNameWithoutExtension(source), Path.GetExtension(source));
        File.Copy(source, destination);
        return destination;
    }

    private static string Unique(string folder, string stem, string extension)
    {
        var candidate = Path.Combine(folder, stem + extension);
        for (var n = 2; File.Exists(candidate); n++) candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
        return candidate;
    }

    private static string Relative(string root, string full) => full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
}
