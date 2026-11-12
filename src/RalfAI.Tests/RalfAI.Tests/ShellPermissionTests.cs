using Microsoft.Extensions.AI;
using RalfAI.Plugins;
using Xunit;
using static RalfAI.Tests.ScriptedChatClient;

namespace RalfAI.Tests;

public sealed class ShellPermissionPolicyTests
{
    private static PermissionPolicy Ask(string[]? allow = null, string[]? deny = null, PermissionMode mode = PermissionMode.Ask) => new(mode, allow, deny);

    private static IEnumerable<KeyValuePair<string, object?>> Args(params (string Key, object? Value)[] items)
        => items.Select(i => new KeyValuePair<string, object?>(i.Key, i.Value));

    [Fact]
    public void AShellCommandIsDescribedWithItsShellAndLineBreaks()
    {
        Assert.Equal("powershell Get-ChildItem -Recurse", PermissionPolicy.Describe("Shell_Run", Args(("shell", "powershell"), ("command", "Get-ChildItem   -Recurse"))));
        Assert.Equal(ShellPlugin.Canonical("auto") + " dir", PermissionPolicy.Describe("Shell_Run", Args(("command", "dir"))));
        Assert.Equal("bash a ⏎ b", PermissionPolicy.Describe("Shell_Run", Args(("shell", "bash"), ("command", "a\nb"))));
    }

    [Fact]
    public void NothingRunsInAShellWithoutAskingUnlessARuleSaysSo()
    {
        Assert.Equal(PermissionDecision.Ask, Ask().Evaluate("powershell get-childitem", shell: true));
        Assert.Equal(PermissionDecision.Ask, Ask().Evaluate("bash ls", shell: true));
        Assert.Equal(PermissionDecision.Deny, Ask(mode: PermissionMode.Deny).Evaluate("bash ls", shell: true));
        Assert.Equal(PermissionDecision.Allow, Ask(mode: PermissionMode.Allow).Evaluate("bash ls", shell: true));
        // The built-in "allow" list of build/test/scaffold commands is for the dotnet and cargo tools, not for a shell.
        Assert.Equal(PermissionDecision.Ask, Ask().Evaluate("powershell dotnet build", shell: true));
    }

    [Theory]
    [InlineData("powershell Get-ChildItem -Recurse", PermissionDecision.Allow)]
    [InlineData("powershell get-childitem", PermissionDecision.Allow)]
    [InlineData("powershell Get-ChildItem; Remove-Item x", PermissionDecision.Ask)]
    [InlineData("powershell Get-ChildItem | Remove-Item", PermissionDecision.Ask)]
    [InlineData("powershell Get-ChildItem && echo x", PermissionDecision.Ask)]
    [InlineData("powershell Get-ChildItem > out.txt", PermissionDecision.Ask)]
    [InlineData("powershell Get-ChildItem $(whoami)", PermissionDecision.Ask)]
    [InlineData("powershell Get-ChildItem ⏎ Remove-Item x", PermissionDecision.Ask)]
    [InlineData("powershell Get-ChildItem `n Remove-Item x", PermissionDecision.Ask)]
    [InlineData("bash ls", PermissionDecision.Ask)]
    public void AnAllowRuleCoversOneSimpleCommandNotAChain(string command, PermissionDecision expected)
        => Assert.Equal(expected, Ask(allow: ["powershell get-childitem*"]).Evaluate(command, shell: true));

    [Fact]
    public void ADenyRuleAlsoSeesEveryPieceOfAChain()
    {
        var policy = Ask(deny: ["powershell remove-item*"]);
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Get-ChildItem; Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Get-ChildItem | Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Get-Date ⏎ Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Deny, Ask(deny: ["powershell remove-item*"], mode: PermissionMode.Allow).Evaluate("powershell a && Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Ask, policy.Evaluate("powershell Get-ChildItem", shell: true));
    }

    [Fact]
    public void AlwaysAllowOnAShellCommandMeansThatExactCommand()
    {
        var policy = Ask();
        policy.Grant(new PermissionRequest("Shell_Run", "powershell Get-Date", "powershell Get-Date", "runs a shell command"));

        Assert.Equal(PermissionDecision.Allow, policy.Evaluate("powershell Get-Date", shell: true));
        Assert.Equal(PermissionDecision.Allow, policy.Evaluate("  POWERSHELL   get-date ", shell: true));
        Assert.Equal(PermissionDecision.Ask, policy.Evaluate("powershell Get-Date -Format x", shell: true));
        Assert.Equal(PermissionDecision.Ask, policy.Evaluate("powershell Get-Date; Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Ask, policy.Evaluate("bash Get-Date", shell: true));
    }

    [Fact]
    public void AlwaysAllowOnOtherToolsStillGrantsThePattern()
    {
        var policy = Ask();
        policy.Grant(new PermissionRequest("DotNet_RunCommand", "dotnet run --project a", "dotnet run*", "runs the project's code"));

        Assert.Equal(PermissionDecision.Allow, policy.Evaluate("dotnet run --project b"));
    }

    [Fact]
    public void RestOfTurnStopsTheQuestionsButNotTheDenyRulesOrEarlierRefusals()
    {
        var policy = Ask(deny: ["*remove-item*"]);
        policy.Refuse("powershell Get-Date");
        policy.AllowRestOfTurn();

        Assert.Equal(PermissionDecision.Allow, policy.Evaluate("powershell New-Item x", shell: true));
        Assert.Equal(PermissionDecision.Allow, policy.Evaluate("powershell New-Item x; Get-Location", shell: true));
        Assert.Equal(PermissionDecision.Allow, policy.Evaluate("dotnet run --project a"));
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Remove-Item x", shell: true));
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell New-Item x; Remove-Item y", shell: true));
        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Get-Date", shell: true));

        policy.EndTurn();

        Assert.Equal(PermissionDecision.Ask, policy.Evaluate("powershell New-Item x", shell: true));
        Assert.Equal(PermissionDecision.Ask, policy.Evaluate("dotnet run --project a"));
    }

    [Fact]
    public void ARefusedShellCommandIsNotAskedAgain()
    {
        var policy = Ask();
        policy.Refuse("powershell Get-Date");

        Assert.Equal(PermissionDecision.Deny, policy.Evaluate("powershell Get-Date", shell: true));
    }

    [Theory]
    [InlineData("powershell Get-Date", "runs a shell command")]
    [InlineData("pwsh -c x", "runs a shell command")]
    [InlineData("cmd dir", "runs a shell command")]
    [InlineData("bash ls", "runs a shell command")]
    [InlineData("wsl uname", "runs a shell command")]
    [InlineData("dotnet run", "runs the project's code")]
    public void WhyAskNamesTheReason(string command, string expected)
        => Assert.Equal(expected, PermissionPolicy.WhyAsk(command));
}

public sealed class EngineShellTests
{
    private static Dictionary<string, object?> Run(string command, string shell = "auto") => new() { ["command"] = command, ["shell"] = shell };

    private static ScriptedChatClient OneShellCall(params (string Command, string Shell)[] calls) => Of(call => call.Index == 0
        ? [ToolCalls(calls.Select(c => ("Shell_Run", Run(c.Command, c.Shell))).ToArray())]
        : [Text("fatto")]);

    private static bool HasShellTool(ScriptedCall call) => call.Options?.Tools?.OfType<AIFunction>().Any(t => t.Name == "Shell_Run") == true;

    // The agent's instructions travel in the options; some clients get them as a system message instead.
    private static string SystemText(ScriptedCall call) =>
        call.Options?.Instructions + "\n" + string.Join("\n", call.Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));

    private static string PowerShell()
    {
        Assert.SkipUnless(ShellPlugin.IsAvailable("pwsh") || ShellPlugin.IsAvailable("powershell"), "no PowerShell on this machine");
        return ShellPlugin.IsAvailable("pwsh") ? "pwsh" : "powershell";
    }

    [Fact]
    public async Task TheShellToolIsOfferedByDefaultAndExplainedToTheModel()
    {
        var client = OneShellCall();
        using var h = await EngineHarness.CreateAsync(client, context: new StubContext());

        await h.Engine.SendAsync("ciao");

        Assert.True(HasShellTool(client.Calls[0]));
        Assert.Contains("Shell.Run", SystemText(client.Calls[0]));
    }

    [Fact]
    public async Task ShellEnabledFalseRemovesTheToolAndItsPrompt()
    {
        var client = OneShellCall();
        using var h = await EngineHarness.CreateAsync(client, new() { ["Shell:Enabled"] = "false" }, new StubContext());

        await h.Engine.SendAsync("ciao");

        Assert.False(HasShellTool(client.Calls[0]));
        Assert.DoesNotContain("Shell.Run", SystemText(client.Calls[0]));
    }

    [Fact]
    public async Task WithNobodyToAskTheCommandDoesNotRun()
    {
        var client = OneShellCall(("New-Item -ItemType File marker.txt", "auto"));
        using var h = await EngineHarness.CreateAsync(client, context: new StubContext());

        await h.Engine.SendAsync("crea un file");

        Assert.False(File.Exists(Path.Combine(h.Folder, "marker.txt")));
        Assert.Contains(ToolResults(client.Calls[1]), r => r.StartsWith("Permission denied") && r.Contains("cannot ask"));
    }

    [Fact]
    public async Task TheUserSeesTheShellAndTheExactCommandAndCanRefuse()
    {
        var shell = PowerShell();
        var client = OneShellCall(("New-Item -ItemType File marker.txt", shell));
        using var h = await EngineHarness.CreateAsync(client, context: new StubContext());
        PermissionRequest? seen = null;
        h.Engine.Permission = (request, _) => { seen = request; return Task.FromResult(PermissionAnswer.Deny); };

        await h.Engine.SendAsync("crea un file");

        Assert.Equal("Shell_Run", seen!.ToolName);
        Assert.Equal($"{shell} New-Item -ItemType File marker.txt", seen.Command);
        Assert.Equal(seen.Command, seen.AlwaysPattern);   // "always" is this exact command, never a prefix pattern
        Assert.Equal("runs a shell command", seen.Why);
        Assert.False(File.Exists(Path.Combine(h.Folder, "marker.txt")));
        Assert.Contains(ToolResults(client.Calls[1]), r => r.Contains("the user said no"));
    }

    [Fact]
    public async Task AnApprovedCommandRunsInTheProjectFolderAndItsOutputReachesTheModel()
    {
        var shell = PowerShell();
        var client = OneShellCall(("Set-Content -Path marker.txt -Value ciao; Get-Content marker.txt", shell));
        using var h = await EngineHarness.CreateAsync(client, context: new StubContext());
        h.Engine.Permission = (_, _) => Task.FromResult(PermissionAnswer.AllowOnce);

        await h.Engine.SendAsync("scrivi e rileggi");

        Assert.True(File.Exists(Path.Combine(h.Folder, "marker.txt")));
        Assert.Contains(ToolResults(client.Calls[1]), r => r.Contains("Exit code: 0") && r.Contains("ciao"));
    }

    [Fact]
    public async Task AlwaysAllowCoversOnlyTheSameCommandNextTime()
    {
        var shell = PowerShell();
        var asked = new List<string>();
        var client = Of(call => call.Index switch
        {
            0 => [ToolCalls(("Shell_Run", Run("Get-Date | Out-Null", shell)))],
            1 => [ToolCalls(("Shell_Run", Run("Get-Date | Out-Null", shell)), ("Shell_Run", Run("Get-Date | Out-Null; Get-Location | Out-Null", shell)))],
            _ => [Text("fatto")],
        });
        using var h = await EngineHarness.CreateAsync(client, context: new StubContext());
        h.Engine.Permission = (request, _) => { asked.Add(request.Command); return Task.FromResult(asked.Count == 1 ? PermissionAnswer.AllowAlways : PermissionAnswer.Deny); };

        await h.Engine.SendAsync("tre comandi");

        // 1st: asked, always allowed. 2nd (same command): not asked. 3rd (the same command chained with another): asked again, refused.
        Assert.Equal([$"{shell} Get-Date | Out-Null", $"{shell} Get-Date | Out-Null; Get-Location | Out-Null"], asked);
    }
}
