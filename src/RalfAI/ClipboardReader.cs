using System.Diagnostics;

namespace RalfAI;

public static class ClipboardReader
{
    public static string? ReadText()
    {
        var (fileName, arguments) = GetCommand();
        try
        {
            using var process = Process.Start(new ProcessStartInfo(fileName, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null) return null;
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            return process.ExitCode == 0 ? text : null;
        }
        catch
        {
            return null;
        }
    }

    private static (string FileName, string Arguments) GetCommand()
    {
        if (OperatingSystem.IsWindows())
            return ("powershell.exe", "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-Clipboard -Raw\"");
        if (OperatingSystem.IsMacOS()) return ("pbpaste", "");
        return ("sh", "-c \"command -v wl-paste >/dev/null && wl-paste --no-newline || xclip -selection clipboard -o\"");
    }

    public const int MaxFiles = 20;

    /// <summary>
    /// Attachments on the clipboard, if any: a bitmap (screenshot, copied image) is saved as a PNG under
    /// <c>&lt;targetFolder&gt;/.ralfai/attachments</c>; files copied in Explorer or a file manager (any type) are
    /// returned as paths inside the target folder, copied into the attachments folder when they live elsewhere
    /// (see <see cref="ImportFiles"/>). Best effort: Windows (always) and Linux with wl-paste/xclip; empty elsewhere.
    /// </summary>
    public static List<string> TryReadAttachments(string targetFolder)
    {
        try
        {
            var folder = Path.Combine(targetFolder, ".ralfai", "attachments");
            var file = Path.Combine(folder, $"clip-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            var found = OperatingSystem.IsWindows() ? ReadWindows(folder, file)
                : OperatingSystem.IsLinux() ? ReadLinux(folder, file)
                : [];
            return ImportFiles(found, targetFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }
        return [];
    }

    /// <summary>
    /// Keeps the existing files among <paramref name="paths"/> (folders and missing paths are skipped, at most
    /// <see cref="MaxFiles"/>). A file outside <paramref name="targetFolder"/> is copied into
    /// <c>.ralfai/attachments</c>, since the agent's tools only reach the target folder; a copy with the same
    /// name and content is reused, a different file with the same name gets a numbered name.
    /// </summary>
    public static List<string> ImportFiles(IEnumerable<string> paths, string targetFolder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFolder));
        var folder = Path.Combine(root, ".ralfai", "attachments");
        var result = new List<string>();
        foreach (var path in paths.Select(Path.GetFullPath).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles))
        {
            if (path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(path);
                continue;
            }

            Directory.CreateDirectory(folder);
            var name = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            var target = Path.Combine(folder, name + extension);
            for (var n = 1; File.Exists(target) && !SameContent(target, path); n++)
                target = Path.Combine(folder, $"{name}-{n}{extension}");
            if (!File.Exists(target)) File.Copy(path, target);
            result.Add(target);
        }
        return result;
    }

    private static bool SameContent(string a, string b)
        => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    private static List<string> ReadWindows(string folder, string file)
    {
        Directory.CreateDirectory(folder);
        var quoted = file.Replace("'", "''");
        // Copied files first: Explorer can put a thumbnail bitmap next to the file list.
        var script = $$"""
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            if ([System.Windows.Forms.Clipboard]::ContainsFileDropList()) {
                [System.Windows.Forms.Clipboard]::GetFileDropList() | ForEach-Object { $_ }
            } elseif ([System.Windows.Forms.Clipboard]::ContainsImage()) {
                $image = [System.Windows.Forms.Clipboard]::GetImage()
                $image.Save('{{quoted}}', [System.Drawing.Imaging.ImageFormat]::Png)
                '{{quoted}}'
            }
            """;

        var info = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-STA", "-Command", script }) info.ArgumentList.Add(arg);

        using var process = Process.Start(info);
        if (process is null) return [];
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(8000)) { try { process.Kill(); } catch (InvalidOperationException) { } return []; }

        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static List<string> ReadLinux(string folder, string file)
    {
        var files = ReadLinuxFileList();
        return files.Count > 0 ? files : ReadLinuxImage(folder, file);
    }

    /// <summary>Files copied in a file manager travel as a text/uri-list of file:// URIs.</summary>
    private static List<string> ReadLinuxFileList()
    {
        var info = new ProcessStartInfo("sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("(command -v wl-paste >/dev/null && wl-paste --type text/uri-list || xclip -selection clipboard -t text/uri-list -o) 2>/dev/null");

        using var process = Process.Start(info);
        if (process is null) return [];
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(5000) || process.ExitCode != 0) return [];
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#') && Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile)
            .Select(line => new Uri(line).LocalPath)
            .ToList();
    }

    private static List<string> ReadLinuxImage(string folder, string file)
    {
        Directory.CreateDirectory(folder);
        var info = new ProcessStartInfo("sh")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("(command -v wl-paste >/dev/null && wl-paste --type image/png || xclip -selection clipboard -t image/png -o) > \"$1\" 2>/dev/null");
        info.ArgumentList.Add("sh");
        info.ArgumentList.Add(file);

        using var process = Process.Start(info);
        if (process is null || !process.WaitForExit(5000)) return [];
        var written = new FileInfo(file);
        if (process.ExitCode == 0 && written.Exists && written.Length > 0) return [file];
        if (written.Exists) written.Delete();
        return [];
    }
}
