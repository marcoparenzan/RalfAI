using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace RalfAI;

public enum PermissionMode { Ask, Allow, Deny }

public enum PermissionDecision { Allow, Ask, Deny }

/// <summary><see cref="AllowRestOfTurn"/>: everything the agent asks until the end of the current request, except what a Deny rule or an earlier refusal forbids.</summary>
public enum PermissionAnswer { AllowOnce, AllowAlways, Deny, AllowRestOfTurn }

/// <summary>What the agent wants to run. <see cref="AlwaysPattern"/> is the rule a "always allow" answer adds for the session.</summary>
public sealed record PermissionRequest(string ToolName, string Command, string AlwaysPattern, string Why);

/// <summary>Asks the user (or whoever drives the engine) about a command. Return <see cref="PermissionAnswer.Deny"/> when nobody can be asked.</summary>
public delegate Task<PermissionAnswer> PermissionHandler(PermissionRequest request, CancellationToken cancellationToken);

/// <summary>
/// Decides whether the agent may run a command through the process tools (dotnet, cargo, rustup).
/// File tools are sandboxed to the project folder and undoable, so they are not gated; these tools can run arbitrary code.
///
/// Order of rules: <c>Permissions:Deny</c> first, then <c>Permissions:Allow</c>, then what the user answered "always" to
/// in this session, then the built-in "ask" list (running the project's code, installing software), then the built-in
/// "allow" list (build, test, scaffold, format…), and finally the mode (<c>Permissions:Mode</c>: ask by default).
/// Rules are globs over the lower-cased command line, e.g. <c>dotnet run*</c>. Mode <c>allow</c> skips every prompt
/// (only the Deny list still applies).
/// </summary>
public sealed class PermissionPolicy
{
    private static readonly string[] BuiltInAsk =
    [
        "dotnet run*", "dotnet tool*", "dotnet new install*", "dotnet new uninstall*", "dotnet nuget*", "dotnet workload*",
        "dotnet dev-certs*", "dotnet user-secrets*", "dotnet exec*",
        "cargo run*", "cargo install*", "cargo uninstall*", "cargo publish*", "cargo login*", "cargo yank*", "cargo owner*",
        "rust install-toolchain",
    ];

    private static readonly string[] BuiltInAllow =
    [
        "dotnet build*", "dotnet test*", "dotnet restore*", "dotnet clean*", "dotnet new*", "dotnet add*", "dotnet remove*",
        "dotnet sln*", "dotnet list*", "dotnet format*", "dotnet publish*", "dotnet pack*", "dotnet msbuild*", "dotnet --*", "dotnet help*",
        "cargo build*", "cargo check*", "cargo test*", "cargo new*", "cargo init*", "cargo add*", "cargo remove*", "cargo fmt*",
        "cargo clippy*", "cargo doc*", "cargo clean*", "cargo metadata*", "cargo tree*", "cargo fetch*", "cargo update*",
        "cargo --*", "cargo version*",
        "rustup show*", "rustup --*", "rustup which*", "rustup component list*", "rustup target list*", "rustup toolchain list*",
    ];

    private static readonly List<Regex> AskRules = BuiltInAsk.Select(Glob).ToList();
    private static readonly List<Regex> AllowRules = BuiltInAllow.Select(Glob).ToList();

    private readonly List<Regex> _userAllow;
    private readonly List<Regex> _userDeny;
    private readonly List<Regex> _sessionAllow = [];
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sessionExact = new(StringComparer.Ordinal);   // shell commands allowed "always": this exact command only
    private bool _restOfTurn;   // the user said "go on until the end": no more questions until the request ends
    private readonly object _gate = new();

    public PermissionPolicy(PermissionMode mode, IEnumerable<string>? allow = null, IEnumerable<string>? deny = null)
    {
        Mode = mode;
        _userAllow = (allow ?? []).Select(Glob).ToList();
        _userDeny = (deny ?? []).Select(Glob).ToList();
    }

    public PermissionMode Mode { get; }

    public static PermissionPolicy FromConfig(IConfiguration config)
    {
        var mode = Enum.TryParse<PermissionMode>(config["Permissions:Mode"], ignoreCase: true, out var parsed) ? parsed : PermissionMode.Ask;
        return new PermissionPolicy(mode, ReadList(config, "Permissions:Allow"), ReadList(config, "Permissions:Deny"));
    }

    private static List<string> ReadList(IConfiguration config, string key)
        => config.GetSection(key).GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToList();

    // ── What a tool call would run ───────────────────────────────────────────

    /// <summary>The command a gated tool call would run, or null when the tool is not gated.</summary>
    public static string? Describe(string toolName, IEnumerable<KeyValuePair<string, object?>> arguments)
    {
        var args = arguments.ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase);
        string Text(string name) => args.TryGetValue(name, out var v) ? ArgumentText(v) : "";

        var command = toolName switch
        {
            "DotNet_RunCommand" => "dotnet " + Text("arguments"),
            "DotNet_RunDotnetNew" => string.Join(' ', new[] { "dotnet new", Text("template"), Text("name"), Text("additionalArgs") }.Where(p => p.Length > 0)),
            "DotNet_RunBuild" => ("dotnet build " + Text("projectPath")),
            "DotNet_RunTest" => ("dotnet test " + Text("projectPath")),
            "DotNet_RunPublish" => string.Join(' ', new[] { "dotnet publish", Text("projectPath"), Text("additionalArgs") }.Where(p => p.Length > 0)),
            // Packs, then installs software for the user: asks like 'dotnet tool install' does.
            "DotNet_InstallGlobalTool" => "dotnet tool update -g " + Text("projectPath"),
            "Rust_RunCargo" => "cargo " + Text("arguments"),
            "Rust_RunRustup" => "rustup " + Text("arguments"),
            "Rust_EnsureToolchain" => "rust install-toolchain",
            Plugins.ShellPlugin.ToolName => Plugins.ShellPlugin.Describe(Text("shell"), Text("command")),
            _ => null,
        };
        return command is null ? null : Normalize(command);
    }

    private static string ArgumentText(object? value) => value switch
    {
        null => "",
        string s => s,
        JsonElement { ValueKind: JsonValueKind.Array } array => string.Join(' ', array.EnumerateArray().Select(e => e.ToString())),
        JsonElement element => element.ToString(),
        System.Collections.IEnumerable items => string.Join(' ', items.Cast<object?>().Select(i => i?.ToString() ?? "")),
        _ => value.ToString() ?? "",
    };

    private static string Normalize(string command) => Regex.Replace(command.Trim(), @"\s+", " ");

    /// <summary>The "always allow" rule for a command: its first two words plus a wildcard (<c>cargo install*</c>).</summary>
    public static string PatternFor(string command)
    {
        var words = Normalize(command).ToLowerInvariant().Split(' ');
        return string.Join(' ', words.Take(Math.Min(2, words.Length))) + "*";
    }

    public static string WhyAsk(string command)
    {
        var c = command.ToLowerInvariant();
        if (IsShellCommand(c)) return "runs a shell command";
        if (c.StartsWith("dotnet run") || c.StartsWith("cargo run") || c.StartsWith("dotnet exec")) return "runs the project's code";
        if (c.Contains("install") || c.StartsWith("rustup") || c.StartsWith("dotnet tool") || c.StartsWith("dotnet workload")) return "downloads or installs software";
        if (c.Contains("publish") || c.Contains("login") || c.Contains("push") || c.Contains("yank")) return "talks to a package registry";
        return "is not on the list of commands allowed without asking";
    }

    // ── Decision ─────────────────────────────────────────────────────────────

    /// <summary>True for a command line made by <see cref="Plugins.ShellPlugin.Describe"/>: a shell name, then the command.</summary>
    private static bool IsShellCommand(string lowerCommand)
        => lowerCommand.Split(' ', 2)[0] is var first && (first == "shell" || Plugins.ShellPlugin.Shells.Contains(first));

    // What chains or redirects commands (; & | < > ` $( and the ⏎ that stands for a line break).
    private static readonly Regex ShellOperators = new(@"[;&|<>`⏎]|\$\(", RegexOptions.CultureInvariant);

    /// <summary>The parts of a shell command line that can run on their own, each with the shell name in front, so that Deny rules can see them.</summary>
    private static IEnumerable<string> ShellSegments(string lowerCommand)
    {
        var parts = lowerCommand.Split(' ', 2);
        if (parts.Length < 2) yield break;
        foreach (var segment in Regex.Split(parts[1], @"[;&|`⏎]+|\$\(").Select(s => s.Trim()).Where(s => s.Length > 0))
            yield return parts[0] + " " + segment;
    }

    /// <param name="shell">True for a command made by the shell tool: <c>Allow</c> rules do not cover chained commands, "always" means this exact command, and <c>Deny</c> rules also match every piece of a chain.</param>
    public PermissionDecision Evaluate(string command, bool shell = false)
    {
        var c = Normalize(command).ToLowerInvariant();
        lock (_gate)
        {
            if (_refused.Contains(c) || _userDeny.Any(r => r.IsMatch(c))) return PermissionDecision.Deny;
            if (shell && ShellSegments(c).Any(segment => _userDeny.Any(r => r.IsMatch(segment)))) return PermissionDecision.Deny;
            if (Mode == PermissionMode.Allow || _restOfTurn) return PermissionDecision.Allow;
            if (shell)
            {
                if (_sessionExact.Contains(c)) return PermissionDecision.Allow;
                if (!ShellOperators.IsMatch(c) && _userAllow.Any(r => r.IsMatch(c))) return PermissionDecision.Allow;
                return Mode == PermissionMode.Deny ? PermissionDecision.Deny : PermissionDecision.Ask;
            }
            if (_userAllow.Any(r => r.IsMatch(c)) || _sessionAllow.Any(r => r.IsMatch(c))) return PermissionDecision.Allow;
            if (AskRules.Any(r => r.IsMatch(c))) return Mode == PermissionMode.Deny ? PermissionDecision.Deny : PermissionDecision.Ask;
            if (AllowRules.Any(r => r.IsMatch(c))) return PermissionDecision.Allow;
            return Mode == PermissionMode.Deny ? PermissionDecision.Deny : PermissionDecision.Ask;
        }
    }

    /// <summary>"Always allow" for the rest of the session.</summary>
    public void GrantSession(string pattern)
    {
        lock (_gate) _sessionAllow.Add(Glob(pattern));
    }

    /// <summary>
    /// "Go on until the end": no more questions until <see cref="EndTurn"/>. The Deny rules and the commands the user already
    /// refused still apply (they are checked before this), so the answer cannot unlock what the configuration forbids.
    /// </summary>
    public void AllowRestOfTurn()
    {
        lock (_gate) _restOfTurn = true;
    }

    /// <summary>The request is over: questions start again. Called by the engine at the end of every turn.</summary>
    public void EndTurn()
    {
        lock (_gate) _restOfTurn = false;
    }

    /// <summary>"Always allow" for this exact shell command only (a pattern would also admit <c>ls; rm -rf x</c>).</summary>
    public void GrantSessionExact(string command)
    {
        lock (_gate) _sessionExact.Add(Normalize(command).ToLowerInvariant());
    }

    /// <summary>Applies an "always allow" answer: the exact command for the shell tool, the request's pattern for the others.</summary>
    public void Grant(PermissionRequest request)
    {
        if (request.ToolName == Plugins.ShellPlugin.ToolName) GrantSessionExact(request.Command);
        else GrantSession(request.AlwaysPattern);
    }

    /// <summary>The user said no to exactly this command: refuse it again without asking.</summary>
    public void Refuse(string command)
    {
        lock (_gate) _refused.Add(Normalize(command).ToLowerInvariant());
    }

    private static Regex Glob(string pattern)
        => new("^" + Regex.Escape(pattern.Trim().ToLowerInvariant()).Replace("\\*", ".*") + "$", RegexOptions.CultureInvariant);
}
