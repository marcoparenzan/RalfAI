using System.Runtime.CompilerServices;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using RalfAI.PortalApp.Components;
using RalfAI.PortalApp.Services;
namespace RalfAI.PortalApp.Tests;

/// <summary>A model that, once per message, asks for the shell and then answers: no network, no provider.</summary>
internal sealed class ShellAskingModel : IChatClient
{
    private int _calls;

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var n = Interlocked.Increment(ref _calls);
        await Task.Yield();
        if (n % 2 == 1)   // odd call: ask for the shell; even call: the answer after the tool result
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent($"call-{n}", "Shell_Run",
                new Dictionary<string, object?> { ["command"] = "Write-Output ok", ["shell"] = "auto" })]) { MessageId = $"tools-{n}" };
        else
            yield return new ChatResponseUpdate(ChatRole.Assistant, "fatto") { MessageId = $"m-{n}" };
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

public sealed class ShellPortalTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "ralf-portal-shell-" + Guid.NewGuid());

    private (ChatRunner Runner, PortalStore Store, Guid Id) Setup(bool shell)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portal:DataPath"] = temp,
            ["Shell:Enabled"] = shell ? "true" : "false",
            ["Shell:ScrubEnvironment"] = "true",
            ["Permissions:Mode"] = "ask",
            ["AzureAIFoundry:RateLimits:RequestsPerMinute"] = "0",
            ["AzureAIFoundry:RateLimits:TokensPerMinute"] = "0",
        }).Build();
        var store = new PortalStore(config);
        var model = new ShellAskingModel();
        var runner = new ChatRunner(config, store) { CreateEngine = (folder, context, ct) => AgentEngine.CreateAsync(config, folder, "portal", context, model) };
        return (runner, store, store.Create("alice").Id);
    }

    private static Task Send(ChatRunner runner, Guid id, Func<PermissionRequest, CancellationToken, Task<PermissionAnswer>>? permission)
        => runner.Send("alice", id, "esegui", _ => { }, _ => { }, permission, CancellationToken.None);

    [Fact]
    public async Task TheUserIsAskedTheExactCommandAndAnAlwaysAnswerIsRememberedForTheConversation()
    {
        var (runner, store, id) = Setup(shell: true);
        var asked = new List<PermissionRequest>();
        Task<PermissionAnswer> Always(PermissionRequest request, CancellationToken _) { asked.Add(request); return Task.FromResult(PermissionAnswer.AllowAlways); }

        await Send(runner, id, Always);
        await Send(runner, id, Always);   // a new engine, the same conversation: the answer is remembered

        var request = Assert.Single(asked);
        Assert.Equal("Shell_Run", request.ToolName);
        Assert.EndsWith(" Write-Output ok", request.Command);
        Assert.Equal(request.Command, request.AlwaysPattern);
        Assert.Equal("fatto", store.Get("alice", id)!.Messages.Last().Text);
        Assert.Equal(4, store.Get("alice", id)!.Messages.Count);
    }

    [Fact]
    public async Task AnAlwaysAnswerDoesNotLeakIntoAnotherConversation()
    {
        var (runner, store, first) = Setup(shell: true);
        var second = store.Create("alice").Id;
        var asked = 0;
        Task<PermissionAnswer> Always(PermissionRequest _, CancellationToken __) { asked++; return Task.FromResult(PermissionAnswer.AllowAlways); }

        await Send(runner, first, Always);
        await Send(runner, second, Always);

        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task ARefusalIsNotRememberedAndTheCommandIsAskedAgainNextMessage()
    {
        var (runner, _, id) = Setup(shell: true);
        var asked = 0;
        Task<PermissionAnswer> Deny(PermissionRequest _, CancellationToken __) { asked++; return Task.FromResult(PermissionAnswer.Deny); }

        await Send(runner, id, Deny);
        await Send(runner, id, Deny);

        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task WithNobodyToAskTheCommandIsRefusedAndTheTurnStillEnds()
    {
        var (runner, store, id) = Setup(shell: true);

        await Send(runner, id, permission: null);

        Assert.Equal("fatto", store.Get("alice", id)!.Messages.Last().Text);
    }

    [Fact]
    public async Task WithTheShellOffNothingIsEverAsked()
    {
        var (runner, store, id) = Setup(shell: false);
        var asked = 0;

        await Send(runner, id, (_, _) => { asked++; return Task.FromResult(PermissionAnswer.AllowOnce); });

        Assert.Equal(0, asked);
        Assert.NotEmpty(store.Get("alice", id)!.Messages);
    }

    [Fact]
    public void ThePromptAllowsTheShellOnlyWhenItIsEnabled()
    {
        var off = new PortalContext().BuildSystemPrompt("ws");
        var on = new PortalContext(shell: true).BuildSystemPrompt("ws");

        Assert.Contains("Non eseguire comandi.", off);
        Assert.DoesNotContain("Shell.Run", off);
        Assert.Contains("Shell.Run", on);
        Assert.DoesNotContain("Non eseguire comandi.", on);
        Assert.Contains("conferm", on);
    }

    [Fact]
    public void TheApprovalCardShowsTheCommandAndReportsTheAnswer()
    {
        using var ctx = new TestContext();
        PermissionAnswer? answer = null;
        var request = new PermissionRequest("Shell_Run", "pwsh Get-ChildItem ⏎ Remove-Item x", "pwsh Get-ChildItem ⏎ Remove-Item x", "runs a shell command");
        var cut = ctx.RenderComponent<PermissionCard>(p => p
            .Add(c => c.Request, request)
            .Add(c => c.OnAnswer, EventCallback.Factory.Create<PermissionAnswer>(this, a => answer = a)));

        Assert.Equal("pwsh Get-ChildItem\nRemove-Item x", cut.Find("#permission-command").TextContent);   // the line break is drawn as one
        Assert.Contains("esegue un comando nella shell", cut.Markup);
        Assert.Contains("Consenti sempre questo comando", cut.Find("#permission-allow-always").TextContent);

        cut.Find("#permission-allow-once").Click(); Assert.Equal(PermissionAnswer.AllowOnce, answer);
        cut.Find("#permission-allow-always").Click(); Assert.Equal(PermissionAnswer.AllowAlways, answer);
        cut.Find("#permission-allow-turn").Click(); Assert.Equal(PermissionAnswer.AllowRestOfTurn, answer);
        cut.Find("#permission-deny").Click(); Assert.Equal(PermissionAnswer.Deny, answer);
    }

    [Fact]
    public void TheApprovalCardEscapesWhatTheModelWrote()
    {
        using var ctx = new TestContext();
        var request = new PermissionRequest("Shell_Run", "bash echo <img src=x onerror=alert(1)>", "x", "runs a shell command");

        var cut = ctx.RenderComponent<PermissionCard>(p => p.Add(c => c.Request, request));

        Assert.Empty(cut.FindAll("#permission-command img"));
        Assert.Contains("<img src=x onerror=alert(1)>", cut.Find("#permission-command").TextContent);
    }

    public void Dispose() { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
}
