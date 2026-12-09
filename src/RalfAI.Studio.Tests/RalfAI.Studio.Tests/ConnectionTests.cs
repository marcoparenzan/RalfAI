using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using RalfAI.Providers;
using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class ConnectionTests : IDisposable
{
    private readonly List<string> _folders = [];

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static IConfiguration Full() => Config(new()
    {
        ["AIProvider"] = "foundry",
        ["AzureAIFoundry:Endpoint"] = "https://example.services.ai.azure.com/",
        ["AzureAIFoundry:ApiKey"] = "key",
        ["AzureAIFoundry:ModelId"] = "gpt-main",
        ["AzureAIFoundry:Models:deepseek:ModelId"] = "DeepSeek-R1",
        ["AzureAIFoundry:ContextModels:test"] = "deepseek",
        ["OpenAI:ApiKey"] = "sk-test",
        ["OpenAI:ModelId"] = "gpt-5.1",
        ["OpenAI:Models:gpt-5.1-mini:ModelId"] = "",
        ["Anthropic:ApiKey"] = "<your-anthropic-api-key>",
        ["Anthropic:ModelId"] = "claude-sonnet-4-5",
    });

    [Fact]
    public void Lists_the_configured_providers_and_models_the_selected_provider_first_and_skips_placeholders()
    {
        var list = Connections.List(Full());

        Assert.Equal(["foundry", "foundry/deepseek", "openai", "openai/gpt-5.1-mini"], list.Select(c => c.Id));
        Assert.Equal("DeepSeek-R1", list[1].Model);
        Assert.DoesNotContain(list, c => c.Provider == "anthropic");           // the key is still a placeholder
        Assert.Equal("foundry · gpt-main", list[0].Label);
    }

    [Fact]
    public void A_foundry_without_endpoint_is_not_offered_and_nothing_configured_gives_nothing()
    {
        Assert.Empty(Connections.List(Config(new() { ["AzureAIFoundry:ApiKey"] = "key", ["AzureAIFoundry:ModelId"] = "m" })));
        Assert.Empty(Connections.List(Config([])));
    }

    [Fact]
    public void The_default_is_the_model_of_the_selected_provider()
    {
        var config = Config(new() { ["AIProvider"] = "OpenAI", ["OpenAI:ApiKey"] = "k", ["OpenAI:ModelId"] = "gpt-5.1", ["Anthropic:ApiKey"] = "k", ["Anthropic:ModelId"] = "claude" });
        var list = Connections.List(config);

        Assert.Equal("openai", Connections.Default(list, config)?.Id);
        Assert.Equal("openai", list[0].Id);                                       // the selected provider comes first
    }

    [Fact]
    public void Applying_a_connection_makes_the_provider_factory_build_that_model()
    {
        var config = Full();
        var list = Connections.List(config);

        Assert.Equal("gpt-main", ChatClientFactory.Create(Connections.Apply(config, list[0], "test"), "test").ModelId);        // ContextModels:test is overridden
        Assert.Equal("DeepSeek-R1", ChatClientFactory.Create(Connections.Apply(config, list[1], "test"), "test").ModelId);
        Assert.Equal("gpt-5.1", ChatClientFactory.Create(Connections.Apply(config, Connections.Find(list, "openai"), "test"), "test").ModelId);
        Assert.Equal("gpt-5.1-mini", ChatClientFactory.Create(Connections.Apply(config, Connections.Find(list, "openai/gpt-5.1-mini"), "test"), "test").ModelId);
        Assert.Same(config, Connections.Apply(config, null, "test"));
        Assert.Equal("foundry", config["AIProvider"]);                                                                  // the base is not touched
    }

    private async Task<SessionHost> Session(string? current = "foundry")
    {
        var config = Full();
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-test-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        _folders.Add(folder);
        var available = Connections.List(config);
        var engine = await AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel(), "gpt-main");
        return new SessionHost(engine, new ConnectionOptions(available, current,
            c => AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel(), c.Model)));
    }

    [Fact]
    public async Task Switching_gives_the_tab_a_new_engine_remembers_it_for_the_folder_and_tells_the_conversation()
    {
        var session = await Session();

        Assert.True(await session.SwitchConnectionAsync("foundry/deepseek"));

        Assert.Equal("DeepSeek-R1", session.Engine.ModelId);
        Assert.Equal("foundry/deepseek", session.ConnectionId);
        Assert.Equal("foundry/deepseek", FolderConfigStore.LoadConnection(session.Folder));
        Assert.Contains(session.Entries, e => e.Kind == EntryKind.Info && e.Text.Contains("DeepSeek-R1"));
        Assert.Equal(SessionState.Idle, session.State);
    }

    [Fact]
    public async Task The_new_engine_answers_and_asks_permission_through_the_tab()
    {
        var session = await Session();
        await session.SwitchConnectionAsync("openai");

        Assert.True(session.Send("hi"));
        await session.Running;

        Assert.Equal("hello", session.Entries.Last(e => e.Kind == EntryKind.Assistant).Text);
        Assert.NotNull(session.Engine.Permission);
    }

    [Fact]
    public async Task Switching_to_the_model_in_use_to_an_unknown_one_or_while_working_does_nothing()
    {
        var gate = new TaskCompletionSource();
        var (busy, folder) = await Sessions.Open(new FakeModel(gate: gate));
        _folders.Add(folder);
        var config = Full();
        var working = new SessionHost(busy.Engine, new ConnectionOptions(Connections.List(config), "foundry", _ => throw new InvalidOperationException("must not be called")));
        working.Send("hi");
        Assert.False(working.CanSwitchConnection);
        Assert.False(await working.SwitchConnectionAsync("openai"));
        gate.SetResult();
        await working.Running;

        var session = await Session();
        Assert.False(await session.SwitchConnectionAsync("foundry"));            // already this one
        Assert.False(await session.SwitchConnectionAsync("nobody/none"));        // not offered
        Assert.Equal("gpt-main", session.Engine.ModelId);
    }

    [Fact]
    public async Task A_model_that_cannot_be_created_leaves_the_tab_as_it_was_and_says_why()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ralf-studio-test-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        _folders.Add(folder);
        var engine = await AgentEngine.CreateAsync(Sessions.Config(false), folder, "test", new FakeContext(), new FakeModel(), "gpt-main");
        var session = new SessionHost(engine, new ConnectionOptions(Connections.List(Full()), "foundry", _ => throw new InvalidOperationException("OpenAI:ApiKey missing")));

        Assert.False(await session.SwitchConnectionAsync("openai"));

        Assert.Same(engine, session.Engine);
        Assert.Equal("foundry", session.ConnectionId);
        Assert.Null(FolderConfigStore.LoadConnection(folder));
        Assert.Contains(session.Entries, e => e.Kind == EntryKind.Error && e.Text.Contains("ApiKey missing"));
        Assert.Equal(SessionState.Idle, session.State);
    }

    [Fact]
    public async Task The_commands_expose_the_active_tabs_models_and_switch_only_when_there_is_a_choice()
    {
        var session = await Session();
        var commands = Studio.Commands(session);

        Assert.Equal(4, commands.Connections.Count);
        Assert.Equal("foundry", commands.CurrentConnection);
        Assert.True(commands.CanSelectConnection);
        await commands.SelectConnectionAsync("openai");
        Assert.Equal("openai", commands.CurrentConnection);
        Assert.Equal("gpt-5.1", commands.Status.Model);

        var (single, folder) = await Sessions.Open(new FakeModel());          // a tab with one model: no menu
        _folders.Add(folder);
        Assert.Empty(Studio.Commands(single).Connections);
        Assert.False(Studio.Commands(single).CanSelectConnection);
    }

    public void Dispose()
    {
        foreach (var folder in _folders)
            try { Directory.Delete(folder, true); } catch (IOException) { }
    }
}
