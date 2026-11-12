using System.Text.Json;
using Microsoft.Extensions.AI;
using RalfAI.Plugins;
using RalfAI.SubAgents;
using Xunit;

namespace RalfAI.Tests;

public sealed class AgentPluginTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ralf-agents-{Guid.NewGuid():N}");
    private readonly List<AgentNotice> _notices = [];

    public AgentPluginTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "Parser.cs"), "class Parser {}");
        File.WriteAllText(Path.Combine(_root, "src", "Generator.cs"), "class Generator {}");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private static SubAgentOptions Options(int parallel = 3, double minutes = 15)
        => new(Enabled: true, parallel, minutes, MaxToolCalls: 60, MaxCopyMegabytes: 500);

    private AgentPlugin Plugin(ChildRunner runner, SubAgentOptions? options = null, TurnLimits? limits = null)
        => new(_root, options ?? Options(), limits ?? new TurnLimits(150, 0, 0), runner, _notices.Add);

    private static SubAgentSpec Spec(string name, string[]? readOnly = null)
        => new() { Name = name, Task = $"do {name}", Acceptance = "the build passes", ReadOnly = readOnly };

    /// <summary>A runner that writes one file in the agent's copy and reports.</summary>
    private static ChildRunner Writes(string file, string content, string report = "MET")
        => (spec, work, _) =>
        {
            var path = Path.Combine(work, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return Task.FromResult(new ChildOutcome(report, 3, 100, 20, false));
        };

    private static string IdOf(string runOutput, string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(runOutput, $@"### {name} - \w+ \(id ([\w-]+),");
        Assert.True(match.Success, runOutput);
        return match.Groups[1].Value;
    }

    [Fact]
    public async Task AnAgentWorksInItsOwnCopyAndNothingReachesTheProjectUntilApply()
    {
        var plugin = Plugin(Writes("src/PgParser.cs", "class PgParser {}", "MET - parser done"));

        var output = await plugin.Run([Spec("parser")]);

        Assert.Contains("PARSER".ToLowerInvariant(), output.ToLowerInvariant());
        Assert.Contains("COMPLETED", output);
        Assert.Contains("C src/PgParser.cs", output);
        Assert.Contains("MET - parser done", output);
        Assert.False(File.Exists(Path.Combine(_root, "src", "PgParser.cs")));

        var id = IdOf(output, "parser");
        var applied = plugin.Apply(id);

        Assert.Contains("1 files applied", applied);
        Assert.True(File.Exists(Path.Combine(_root, "src", "PgParser.cs")));
        // fully applied: the copy is gone, the result stays
        Assert.False(Directory.Exists(Path.Combine(SubAgentWorkspace.FolderOf(_root, id), "work")));
        Assert.True(SubAgentResult.Load(_root, id)!.Applied);
        Assert.Contains("applied", plugin.Results());
    }

    [Fact]
    public async Task AgentsRunAtTheSameTime()
    {
        // each waits for the other: this only finishes if both are running together
        var arrived = 0;
        var both = new TaskCompletionSource();
        ChildRunner runner = async (spec, work, ct) =>
        {
            if (Interlocked.Increment(ref arrived) == 2) both.SetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            return new ChildOutcome("MET", 1, null, null, false);
        };

        var output = await Plugin(runner).Run([Spec("parser"), Spec("generator")]);

        Assert.Equal(2, output.Split("COMPLETED").Length - 1);
    }

    [Fact]
    public async Task NoMoreAgentsThanMaxParallelRunAtOnce()
    {
        int running = 0, peak = 0;
        ChildRunner runner = async (spec, work, ct) =>
        {
            var now = Interlocked.Increment(ref running);
            lock (this) peak = Math.Max(peak, now);
            await Task.Delay(50, ct);
            Interlocked.Decrement(ref running);
            return new ChildOutcome("MET", 1, null, null, false);
        };

        await Plugin(runner, Options(parallel: 2)).Run([Spec("a"), Spec("b"), Spec("c"), Spec("d")]);

        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task AFailedAgentDoesNotStopTheOthersAndStillLeavesItsResult()
    {
        ChildRunner runner = (spec, work, ct) =>
        {
            if (spec.Name == "broken") throw new InvalidOperationException("model exploded");
            File.WriteAllText(Path.Combine(work, "ok.txt"), "x");
            return Task.FromResult(new ChildOutcome("MET", 1, 5, 6, false));
        };

        var output = await Plugin(runner).Run([Spec("broken"), Spec("fine")]);

        Assert.Contains("broken - FAILED", output);
        Assert.Contains("model exploded", output);
        Assert.Contains("fine - COMPLETED", output);
        var results = SubAgentResult.List(_root);
        Assert.Equal(2, results.Count);
        Assert.Equal(SubAgentStatus.Failed, results.Single(r => r.Name == "broken").Status);
        Assert.Equal(5, results.Single(r => r.Name == "fine").InputTokens);
    }

    [Fact]
    public async Task AnAgentThatRunsOutOfTimeKeepsWhatItChangedSoFar()
    {
        ChildRunner runner = async (spec, work, ct) =>
        {
            File.WriteAllText(Path.Combine(work, "partial.txt"), "half done");
            await Task.Delay(Timeout.Infinite, ct);
            return new ChildOutcome("never", 0, null, null, false);
        };

        var output = await Plugin(runner, Options(minutes: 0.005)).Run([Spec("stuck")]);

        Assert.Contains("stuck - TIMEOUT", output);
        Assert.Contains("C partial.txt", output);
        var id = IdOf(output, "stuck");
        var result = SubAgentResult.Load(_root, id)!;
        Assert.Equal(SubAgentStatus.Timeout, result.Status);
        Assert.Equal(["C partial.txt"], result.Changes);
        Assert.True(File.Exists(Path.Combine(SubAgentWorkspace.FolderOf(_root, id), "result.md")));
        // the partial work can still be applied
        Assert.Contains("1 files applied", Plugin(runner).Apply(id));
    }

    [Fact]
    public async Task TheUsersCancellationStopsEveryoneAndStillSavesTheResults()
    {
        using var cts = new CancellationTokenSource();
        ChildRunner runner = async (spec, work, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return new ChildOutcome("never", 0, null, null, false);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin(runner).Run([Spec("a")], cts.Token));

        Assert.Equal(SubAgentStatus.Cancelled, Assert.Single(SubAgentResult.List(_root)).Status);
    }

    [Fact]
    public async Task ReachingTheToolCallLimitIsReportedAsLimit()
    {
        ChildRunner runner = (spec, work, ct) => Task.FromResult(new ChildOutcome("Tool call limit reached", 61, null, null, LimitReached: true));

        Assert.Contains("a - LIMIT", await Plugin(runner).Run([Spec("a")]));
    }

    [Fact]
    public async Task ReadOnlyContractsAreEnforcedInTheCopyAndOnApply()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "Ast"));
        File.WriteAllText(Path.Combine(_root, "src", "Ast", "Node.cs"), "class Node {}");
        UnauthorizedAccessException? blocked = null;
        ChildRunner runner = (spec, work, ct) =>
        {
            try { File.WriteAllText(Path.Combine(work, "src", "Ast", "Node.cs"), "changed"); }
            catch (UnauthorizedAccessException ex) { blocked = ex; }
            File.WriteAllText(Path.Combine(work, "src", "Ast", "Extra.cs"), "sneaky");
            File.WriteAllText(Path.Combine(work, "src", "Parser.cs"), "class Parser { int x; }");
            return Task.FromResult(new ChildOutcome("MET", 2, null, null, false));
        };
        var plugin = Plugin(runner);

        var output = await plugin.Run([Spec("parser", readOnly: ["src/Ast/**"])]);
        var applied = plugin.Apply(IdOf(output, "parser"));

        Assert.NotNull(blocked);
        Assert.Contains("REJECTED", applied);
        Assert.Contains("C src/Ast/Extra.cs", applied);
        Assert.Contains("1 files applied", applied);
        Assert.False(File.Exists(Path.Combine(_root, "src", "Ast", "Extra.cs")));
        Assert.Equal("class Node {}", File.ReadAllText(Path.Combine(_root, "src", "Ast", "Node.cs")));
        // not fully applied, so the copy stays for the coordinator
        Assert.Contains("copy is kept", applied);
    }

    [Fact]
    public async Task ApplyReportsConflictsWithTheProjectTheCoordinatorChanged()
    {
        var plugin = Plugin(Writes("src/Parser.cs", "agent version"));
        var output = await plugin.Run([Spec("parser")]);
        File.WriteAllText(Path.Combine(_root, "src", "Parser.cs"), "coordinator version");

        var applied = plugin.Apply(IdOf(output, "parser"));

        Assert.Contains("CONFLICTS", applied);
        Assert.Contains("M src/Parser.cs", applied);
        Assert.Equal("coordinator version", File.ReadAllText(Path.Combine(_root, "src", "Parser.cs")));
    }

    [Fact]
    public async Task DiscardDropsTheCopyButKeepsTheReport()
    {
        var plugin = Plugin(Writes("a.txt", "x"));
        var id = IdOf(await plugin.Run([Spec("a")]), "a");

        Assert.Equal($"Discarded {id}.", plugin.Discard(id));

        Assert.False(Directory.Exists(Path.Combine(SubAgentWorkspace.FolderOf(_root, id), "work")));
        Assert.Contains("discarded", plugin.Results());
        Assert.StartsWith("ERROR", plugin.Apply(id));
    }

    [Fact]
    public async Task ResultsFromEarlierSessionsAreStillThere()
    {
        var id = IdOf(await Plugin(Writes("a.txt", "x")).Run([Spec("a")]), "a");

        var later = Plugin((_, _, _) => throw new InvalidOperationException("not used"));

        Assert.Contains(id, later.Results());
        Assert.Contains("1 files applied", later.Apply(id));
    }

    [Theory]
    [InlineData("", "do x", "ok", "every agent needs a name")]
    [InlineData("x", "", "ok", "no task")]
    [InlineData("x", "do x", "", "no acceptance")]
    public async Task EveryAgentNeedsANameATaskAndACheckableAcceptance(string name, string task, string acceptance, string expected)
    {
        var run = false;
        var plugin = Plugin((_, _, _) => { run = true; return Task.FromResult(new ChildOutcome("", 0, null, null, false)); });

        var output = await plugin.Run([new SubAgentSpec { Name = name, Task = task, Acceptance = acceptance }]);

        Assert.StartsWith("ERROR", output);
        Assert.Contains(expected, output);
        Assert.False(run);
    }

    [Fact]
    public async Task NamesMustBeUnique()
    {
        var output = await Plugin(Writes("a.txt", "x")).Run([Spec("same"), Spec("SAME")]);
        Assert.Contains("unique", output);
        Assert.Empty(SubAgentResult.List(_root));
    }

    [Fact]
    public async Task OnlySoManyAgentsCanBeStartedInOneTurn()
    {
        var limits = new TurnLimits(150, 0, 0, maxSubAgents: 3);
        var plugin = Plugin(Writes("a.txt", "x"), limits: limits);

        Assert.Contains("COMPLETED", await plugin.Run([Spec("a"), Spec("b")]));
        var over = await plugin.Run([Spec("c"), Spec("d")]);

        Assert.StartsWith("ERROR: at most 3 sub-agents per turn", over);
        limits.StartTurn();   // a new turn starts afresh
        Assert.Contains("COMPLETED", await plugin.Run([Spec("c"), Spec("d")]));
    }

    [Fact]
    public async Task TurnedOffTheToolSaysSo()
    {
        var options = Options() with { Enabled = false };
        Assert.Contains("turned off", await Plugin(Writes("a.txt", "x"), options).Run([Spec("a")]));
    }

    [Fact]
    public async Task ProgressIsAnnounced()
    {
        await Plugin(Writes("a.txt", "x")).Run([Spec("alpha")]);

        Assert.Contains(_notices, n => n.Message.Contains("Sub-agent alpha started"));
        Assert.Contains(_notices, n => n.Message.Contains("Sub-agent alpha completed"));
    }
    [Fact]
    public async Task AModelsJsonArgumentsBindToTheAgentSpecs()
    {
        SubAgentSpec? seen = null;
        var plugin = Plugin((spec, work, ct) => { seen = spec; return Task.FromResult(new ChildOutcome("MET", 1, null, null, false)); });
        var tool = AIFunctionFactory.Create(plugin.Run, name: "Agent_Run");

        // what a model sends: camelCase names, readOnly optional
        var json = """{ "agents": [ { "name": "parser", "task": "write it", "acceptance": "tests pass", "readOnly": ["src/Ast/**"] } ] }""";
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["agents"] = JsonDocument.Parse(json).RootElement.GetProperty("agents") });

        Assert.Contains("COMPLETED", result?.ToString());
        Assert.Equal(("parser", "write it", "tests pass"), (seen!.Name, seen.Task, seen.Acceptance));
        Assert.Equal(["src/Ast/**"], seen.ReadOnly!);

        // the schema the model is shown names the same properties and requires the first three
        var schema = tool.JsonSchema.ToString();
        foreach (var property in new[] { "name", "task", "acceptance", "readOnly" }) Assert.Contains($"\"{property}\"", schema);
        Assert.DoesNotContain("cancellationToken", schema);
    }
}
