using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace RalfAI.Plugins;

/// <summary>Settings of <see cref="ShellPlugin"/> (the <c>Shell</c> section of the config).</summary>
/// <param name="Enabled"><c>Shell:Enabled</c>, default true: the tool exists. Every command still goes through <see cref="PermissionPolicy"/>.</param>
/// <param name="ScrubEnvironment"><c>Shell:ScrubEnvironment</c>, default false: remove variables that look like secrets (keys, tokens, passwords) from the child's environment.</param>
public sealed record ShellOptions(bool Enabled, bool ScrubEnvironment, int DefaultTimeoutSeconds, int MaxTimeoutSeconds, int MaxOutputChars)
{
    public static ShellOptions FromConfig(IConfiguration config) => new(
        !string.Equals(config["Shell:Enabled"], "false", StringComparison.OrdinalIgnoreCase),
        string.Equals(config["Shell:ScrubEnvironment"], "true", StringComparison.OrdinalIgnoreCase),
        Number(config["Shell:DefaultTimeoutSeconds"], 120, 1, 3600),
        Number(config["Shell:MaxTimeoutSeconds"], 600, 1, 3600),
        Number(config["Shell:MaxOutputChars"], 20_000, 1_000, 200_000));

    private static int Number(string? text, int fallback, int min, int max)
        => int.TryParse(text, out var value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>
/// Lets the agent run a command in a real shell: PowerShell (Windows PowerShell or PowerShell 7), cmd, bash (Git for Windows on
/// Windows) or WSL - and, on Linux/macOS, bash or pwsh. The command always runs with the privileges of whoever runs the host,
/// so it is gated by <see cref="PermissionPolicy"/> (the user is asked) and bounded: a working directory inside the project, a
/// timeout that kills the whole process tree, a cap on the output. The working directory is a starting point, not a sandbox:
/// a shell can leave it.
/// </summary>
public sealed class ShellPlugin(string rootFolder, ShellOptions options)
{
    public const string ToolName = "Shell_Run";
    public static readonly IReadOnlyList<string> Shells = ["powershell", "pwsh", "cmd", "bash", "wsl"];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex Secretish = new(@"(KEY|SECRET|PASSWORD|PASSWD|TOKEN|CREDENTIAL|CONNECTIONSTRING)|^PORTAL__",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public AITool CreateTool() => AIFunctionFactory.Create(Run, name: ToolName);

    [Description("Runs a command in a shell on the user's machine and returns its exit code and output (stdout and stderr together). " +
                 "The user is asked to approve each command. Prefer the dedicated tools (FileSystem.*, DotNet.*) when they do the job; " +
                 "use this for what they cannot do. Shells: 'auto' (PowerShell 7 or Windows PowerShell on Windows, bash elsewhere), 'powershell', " +
                 "'pwsh', 'cmd', 'bash', 'wsl' (the default WSL distribution, for Linux commands). Non-interactive: the command gets no input.")]
    public async Task<string> Run(
        [Description("The command or script text, in the syntax of the chosen shell.")] string command,
        [Description("auto (default), powershell, pwsh, cmd, bash or wsl.")] string shell = "auto",
        [Description("Working directory, relative to the project folder (default: the project folder itself).")] string workingDirectory = ".",
        [Description("Timeout in seconds (default 120, at most 600). The process tree is killed when it expires.")] int timeoutSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command)) return "Error: the command is empty.";
        string kind;
        try { kind = Canonical(shell); }
        catch (ArgumentException ex) { return "Error: " + ex.Message; }

        var executable = Locate(kind);
        if (executable is null)
            return $"Error: the shell '{kind}' is not available on this machine. Available: {AvailableList()}.";

        string cwd;
        try { cwd = SafePath.Resolve(rootFolder, string.IsNullOrWhiteSpace(workingDirectory) ? "." : workingDirectory); }
        catch (UnauthorizedAccessException ex) { return "Error: " + ex.Message; }
        if (!Directory.Exists(cwd)) return $"Error: the working directory does not exist: {workingDirectory}";

        var timeout = Math.Clamp(timeoutSeconds <= 0 ? options.DefaultTimeoutSeconds : timeoutSeconds, 1, options.MaxTimeoutSeconds);
        var info = BuildStartInfo(kind, executable, command, cwd);
        if (options.ScrubEnvironment)
            foreach (var name in info.Environment.Keys.Where(k => Secretish.IsMatch(k)).ToList()) info.Environment.Remove(name);

        var output = new OutputBuffer(options.MaxOutputChars);
        var watch = Stopwatch.StartNew();
        var timedOut = false;
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) output.AppendLine(e.Data); };
        try { process.Start(); }
        catch (Exception ex) { return $"Error: could not start {kind}: {ex.Message}"; }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { process.StandardInput.Close(); } catch (IOException) { /* it already exited */ }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(timeout));
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            process.WaitForExit();   // lets the asynchronous output readers finish
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            if (cancellationToken.IsCancellationRequested) throw;   // the user interrupted the turn
            timedOut = true;
        }

        var result = new StringBuilder()
            .Append($"Shell: {kind} | Working dir: {Path.GetRelativePath(rootFolder, cwd)} | ")
            .Append(timedOut ? $"TIMEOUT after {timeout}s: the process tree was killed" : $"Exit code: {process.ExitCode}")
            .AppendLine($" | {watch.Elapsed.TotalSeconds:F1}s");
        var text = output.ToString(kind == "wsl");
        result.AppendLine("--- OUTPUT ---").Append(text.Length == 0 ? "(no output)" : text.TrimEnd());
        return result.ToString();
    }

    // ── What the permission policy sees ──────────────────────────────────────

    /// <summary>
    /// The command line shown to the user and matched by the permission rules: the canonical shell name, then the command.
    /// Line breaks are shown as <c>⏎</c> so that a multi-line script cannot be mistaken for a single line.
    /// </summary>
    public static string Describe(string? shell, string? command)
    {
        string kind;
        try { kind = Canonical(shell); } catch (ArgumentException) { kind = string.IsNullOrWhiteSpace(shell) ? "shell" : shell.Trim().ToLowerInvariant(); }
        return kind + " " + Regex.Replace(command ?? "", @"\r\n|\n|\r", " ⏎ ");
    }

    // ── Shells ───────────────────────────────────────────────────────────────

    /// <summary>The shell name behind a request: <c>auto</c> and empty become the preferred shell of this machine.</summary>
    public static string Canonical(string? shell)
    {
        var name = (shell ?? "").Trim().ToLowerInvariant();
        if (name is "" or "auto") return Auto();
        if (!Shells.Contains(name)) throw new ArgumentException($"Unknown shell '{shell}'. Use auto, {string.Join(", ", Shells)}.");
        return name;
    }

    private static string Auto()
    {
        if (OperatingSystem.IsWindows()) return Locate("pwsh") is not null ? "pwsh" : "powershell";
        return Locate("bash") is not null ? "bash" : "pwsh";
    }

    public static bool IsAvailable(string shell) => Locate(shell) is not null;

    public static string AvailableList()
    {
        var list = Shells.Where(IsAvailable).ToList();
        return list.Count == 0 ? "none" : string.Join(", ", list);
    }

    /// <summary>The full path of a shell's executable, or null when this machine does not have it.</summary>
    public static string? Locate(string shell)
    {
        if (OperatingSystem.IsWindows())
        {
            var system = Environment.SystemDirectory;
            return shell switch
            {
                "powershell" => Existing(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe")),
                "pwsh" => OnPath("pwsh") ?? Existing(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe")),
                "cmd" => Existing(Path.Combine(system, "cmd.exe")),
                // Not the first "bash" on the PATH: C:\Windows\System32\bash.exe is the WSL launcher, which is the 'wsl' shell.
                "bash" => GitBash() ?? OnPath("bash", skipFolder: system),
                "wsl" => Existing(Path.Combine(system, "wsl.exe")),
                _ => null,
            };
        }
        return shell switch { "pwsh" => OnPath("pwsh"), "bash" => OnPath("bash"), _ => null };
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string? GitBash()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            if (Existing(Path.Combine(Environment.GetFolderPath(folder), "Git", "bin", "bash.exe")) is { } path) return path;
        return null;
    }

    private static string? OnPath(string name, string? skipFolder = null)
    {
        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat", "" } : new[] { "" };
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (skipFolder is not null && string.Equals(Path.TrimEndingDirectorySeparator(folder.Trim()), Path.TrimEndingDirectorySeparator(skipFolder), StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var extension in extensions)
            {
                string candidate;
                try { candidate = Path.Combine(folder.Trim().Trim('"'), name + extension); } catch (ArgumentException) { continue; }
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static ProcessStartInfo BuildStartInfo(string kind, string executable, string command, string cwd)
    {
        var info = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        switch (kind)
        {
            case "powershell" or "pwsh":
                info.ArgumentList.Add("-NoLogo");
                info.ArgumentList.Add("-NoProfile");
                info.ArgumentList.Add("-NonInteractive");
                if (OperatingSystem.IsWindows()) { info.ArgumentList.Add("-ExecutionPolicy"); info.ArgumentList.Add("Bypass"); }
                // -EncodedCommand (UTF-16, base64) avoids every quoting problem between the model's text and the command line.
                // The epilogue turns the outcome into the process exit code: a failing native command or a final error.
                var script = "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false);$OutputEncoding=[Console]::OutputEncoding;$ProgressPreference='SilentlyContinue'\n"
                             + command
                             + "\n$__ok=$?;$__code=$LASTEXITCODE;if($__code -is [int] -and $__code -ne 0){exit $__code};if(-not $__ok){exit 1}";
                info.ArgumentList.Add("-EncodedCommand");
                info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
                break;
            case "cmd":
                // One command line: cmd does not understand the quoting .NET would apply to an argument list. /s strips the outer quotes.
                info.Arguments = $"/d /s /c \"chcp 65001>nul & {command}\"";
                break;
            case "bash":
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add(command);
                break;
            case "wsl":
                foreach (var argument in new[] { "--cd", cwd, "--exec", "bash", "-c", command }) info.ArgumentList.Add(argument);
                break;
        }
        return info;
    }

    private static void KillTree(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { /* it already exited */ }
        try { process.WaitForExit(3000); } catch { /* nothing more to do */ }
    }

    /// <summary>Output kept within a bound: the first half and the last half are kept, the middle is counted and dropped.</summary>
    private sealed class OutputBuffer(int maxChars)
    {
        private readonly object _gate = new();
        private readonly StringBuilder _head = new(), _tail = new();
        private readonly int _half = Math.Max(500, maxChars / 2);
        private long _total;

        public void AppendLine(string line)
        {
            lock (_gate)
            {
                _total += line.Length + 1;
                if (_head.Length < _half) _head.AppendLine(line);
                else
                {
                    _tail.AppendLine(line);
                    if (_tail.Length > _half * 2) _tail.Remove(0, _tail.Length - _half);
                }
            }
        }

        public string ToString(bool stripNul)
        {
            lock (_gate)
            {
                var tail = _tail.Length > _half ? _tail.ToString(_tail.Length - _half, _half) : _tail.ToString();
                var omitted = _total - _head.Length - tail.Length;
                var text = _head + (omitted > 0 ? $"\n[... {omitted} characters omitted ...]\n" : "") + tail;
                return stripNul ? text.Replace("\0", "") : text;   // wsl.exe writes its own messages in UTF-16
            }
        }
    }
}
