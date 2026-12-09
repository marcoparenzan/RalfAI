using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using RalfAI.Contexts;
using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

/// <summary>
/// A model with no network: it answers "hello". With <c>askShell</c> the first call asks for the shell and the second
/// answers "done" after the tool result. With a <c>gate</c> the first call waits until the test opens it.
/// </summary>
internal sealed class FakeModel(bool askShell = false, TaskCompletionSource? gate = null, (string Tool, Dictionary<string, object?> Args)? call = null, string answer = "hello") : IChatClient
{
    private int _calls;

    /// <summary>What the model was sent the last time.</summary>
    public IReadOnlyList<ChatMessage> Last { get; private set; } = [];

    /// <summary>The text of the last user message, and how many pictures went with it.</summary>
    public (string Text, int Pictures) LastUser
    {
        get
        {
            var user = Last.Last(m => m.Role == ChatRole.User);
            return (string.Concat(user.Contents.OfType<TextContent>().Select(t => t.Text)), user.Contents.OfType<DataContent>().Count());
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var n = Interlocked.Increment(ref _calls);
        Last = messages.ToList();
        if (gate is not null && n == 1) await gate.Task.WaitAsync(cancellationToken);
        await Task.Yield();
        if (call is { } c && n % 2 == 1)
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent($"call-{n}", c.Tool, c.Args)]) { MessageId = $"tools-{n}" };
        else if (askShell && n % 2 == 1)
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent($"call-{n}", "Shell_Run",
                new Dictionary<string, object?> { ["command"] = "Write-Output ok", ["shell"] = "auto" })]) { MessageId = $"tools-{n}" };
        else
            yield return new ChatResponseUpdate(ChatRole.Assistant, askShell || call is not null ? "done" : answer) { MessageId = $"m-{n}" };
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in GetStreamingResponseAsync(messages, options, cancellationToken)) updates.Add(update);
        return updates.ToChatResponse();
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

internal sealed class FakeContext : IAgentContext
{
    public string Name => "test";
    public string Description => "test";
    public string BuildSystemPrompt(string targetFolder) => "You are a test.";
    public IEnumerable<AITool> GetTools(string targetFolder) => [];
}

internal static class Sessions
{
    public static IConfiguration Config(bool shell, Dictionary<string, string?>? extra = null) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(extra ?? [])
    {
        ["Shell:Enabled"] = shell ? "true" : "false",
        ["Shell:ScrubEnvironment"] = "true",
        ["Permissions:Mode"] = "ask",
        ["AzureAIFoundry:RateLimits:RequestsPerMinute"] = "0",
        ["AzureAIFoundry:RateLimits:TokensPerMinute"] = "0",
    }).Build();

    public static async Task<(SessionHost Session, string Folder)> Open(IChatClient model, bool shell = false)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-test-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var engine = await AgentEngine.CreateAsync(Config(shell), folder, "test", new FakeContext(), model);
        return (new SessionHost(engine), folder);
    }
}

internal static class Studio
{
    /// <summary>The commands of a window whose active tab is <paramref name="session"/>: what the toolbar would drive.</summary>
    public static StudioCommands Commands(SessionHost session, IDialogs? dialogs = null, IClipboardSource? clipboard = null)
    {
        var manager = new SessionManager(Sessions.Config(false), new MemoryList());
        manager.Add(session);
        return new StudioCommands(manager, dialogs ?? new FakeDialogs(), clipboard);
    }
}
