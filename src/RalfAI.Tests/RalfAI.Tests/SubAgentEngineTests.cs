using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using RalfAI.Plugins;
using Xunit;
using static RalfAI.Tests.ScriptedChatClient;

namespace RalfAI.Tests;

/// <summary>The coordinator and a sub-agent through the real engine, with one scripted model playing both.</summary>
public sealed class SubAgentEngineTests
{
    private static bool IsSubAgent(ScriptedCall call)
        => (call.Options?.Instructions?.Contains("You are a sub-agent") ?? false)
           || call.Messages.Any(m => m.Role == ChatRole.System && m.Text.Contains("You are a sub-agent"));

    private static IEnumerable<string> ToolNames(ScriptedCall call) => call.Options?.Tools?.Select(t => t.Name) ?? [];

    [Fact]
    public async Task TheCoordinatorDelegatesReviewsAndAppliesAndUndoRevertsIt()
    {
        int parentCalls = 0, childCalls = 0;
        var client = ScriptedChatClient.Of(call =>
        {
            if (IsSubAgent(call))
            {
                return Interlocked.Increment(ref childCalls) == 1
                    ? [ToolCalls(("FileSystem_WriteFile", new() { ["relativePath"] = "out.txt", ["content"] = "from the agent" }))]
                    : [Text("MET - wrote out.txt"), Usage(10, 5)];
            }

            switch (Interlocked.Increment(ref parentCalls))
            {
                case 1:
                    return [ToolCalls(("Agent_Run", new()
                    {
                        ["agents"] = new[] { new SubAgentSpec { Name = "builder", Task = "write out.txt", Acceptance = "out.txt exists" } }
                    }))];
                case 2:
                    return [Text("reviewed"), Usage(20, 4)];
                case 3:
                    var id = Regex.Match(string.Join("\n", ToolResults(call)), @"\(id ([\w-]+),").Groups[1].Value;
                    return [ToolCalls(("Agent_Apply", new() { ["id"] = id }))];
                default:
                    return [Text("applied"), Usage(30, 4)];
            }
        });
        using var h = await EngineHarness.CreateAsync(client);
        var toolsSeen = new List<string>();
        h.Engine.ToolCallStarted += t => toolsSeen.Add(t.Name);

        // Turn 1: the sub-agent works in its own copy, and the project is untouched.
        var first = await h.Engine.SendAsync("write out.txt with an agent");

        Assert.Null(first.Error);
        Assert.Equal("reviewed", first.FinalText);
        Assert.False(File.Exists(h.PathOf("out.txt")));
        var agentsFolder = Path.Combine(h.Folder, ".ralfai", "agents");
        var work = Directory.GetDirectories(agentsFolder).Single();
        Assert.Equal("from the agent", File.ReadAllText(Path.Combine(work, "work", "out.txt")));
        Assert.Contains(toolsSeen, n => n == "[builder] FileSystem.WriteFile");
        Assert.Contains(h.Notices, n => n.Message.Contains("Sub-agent builder completed"));
        Assert.Contains(client.Calls.Where(c => !IsSubAgent(c)).SelectMany(ToolResultsOf), r => r.Contains("MET - wrote out.txt") && r.Contains("C out.txt"));
        // the model got the right tool sets: the coordinator can delegate, the sub-agent cannot
        Assert.Contains("Agent_Run", ToolNames(client.Calls.First(c => !IsSubAgent(c))));
        var childTools = ToolNames(client.Calls.First(IsSubAgent)).ToList();
        Assert.Contains("FileSystem_WriteFile", childTools);
        Assert.DoesNotContain(childTools, n => n.StartsWith("Agent_"));
        // the sub-agent's tokens are in the cost history, next to the coordinator's
        Assert.Equal(2, File.ReadAllLines(h.Engine.CostHistoryPath).Length);

        // Turn 2: the coordinator accepts it; the file arrives and is revertable like any other change.
        var second = await h.Engine.SendAsync("apply it");

        Assert.Null(second.Error);
        Assert.Equal("from the agent", File.ReadAllText(h.PathOf("out.txt")));
        Assert.Contains(h.Engine.LastTurnChanges!.Files, f => f.Path.Replace('\\', '/').EndsWith("out.txt"));
        h.Engine.Undo();
        Assert.False(File.Exists(h.PathOf("out.txt")));
    }

    [Fact]
    public async Task SubAgentsCanBeTurnedOff()
    {
        var client = ScriptedChatClient.Of(call => [Text("hi")]);
        using var h = await EngineHarness.CreateAsync(client, new() { ["SubAgents:Enabled"] = "false" });

        await h.Engine.SendAsync("hello");

        Assert.DoesNotContain(ToolNames(client.Calls[0]), n => n.StartsWith("Agent_"));
        Assert.DoesNotContain("Sub-agents", client.Calls[0].Options?.Instructions ?? "");
    }

    [Fact]
    public async Task TheCoordinatorIsToldHowToUseThem()
    {
        var client = ScriptedChatClient.Of(call => [Text("hi")]);
        using var h = await EngineHarness.CreateAsync(client);

        await h.Engine.SendAsync("hello");

        var prompt = client.Calls[0].Options?.Instructions ?? string.Join("\n", client.Calls[0].Messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        Assert.Contains("Agent.Run", prompt);
        Assert.Contains("readOnly", prompt);
    }

    private static IEnumerable<string> ToolResultsOf(ScriptedCall call) => ToolResults(call);
}
