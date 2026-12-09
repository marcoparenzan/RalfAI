using Microsoft.Extensions.Configuration;

namespace RalfAI.Studio.Services;

/// <summary>
/// One way to reach a model: a provider (foundry, openai, anthropic) and a model of it. <see cref="Id"/> is what a folder remembers.
/// </summary>
/// <param name="Id">"foundry", "openai" or "anthropic" for the model the config names by default, "provider/name" for one of its Models.</param>
/// <param name="Name">The key under Models, or null for the default model of the provider.</param>
public sealed record Connection(string Id, string Provider, string? Name, string Model)
{
    public string Label => $"{Provider} · {Model}";
}

/// <summary>
/// The connections the configuration offers, and the configuration a session is created with to use one of them. The base
/// configuration stays what the user wrote: a connection is only an overlay of AIProvider and the model of that provider,
/// so the engine, the pricing and the rate limits keep working unchanged.
/// <code>
/// "AzureAIFoundry": { "Endpoint": "...", "ApiKey": "...", "ModelId": "gpt", "Models": { "deepseek": { "ModelId": "DeepSeek-R1" } } }
/// "OpenAI":    { "ApiKey": "...", "ModelId": "gpt-5.1", "Models": { "gpt-5.1-mini": {} } }
/// "Anthropic": { "ApiKey": "...", "ModelId": "claude-sonnet-4-5", "Models": { "claude-opus-4-5": {} } }
/// </code>
/// A provider whose key is missing or still a placeholder ("&lt;your-api-key&gt;") is not offered.
/// </summary>
public static class Connections
{
    private static readonly (string Provider, string Section)[] Providers =
        [("foundry", "AzureAIFoundry"), ("openai", "OpenAI"), ("anthropic", "Anthropic")];

    /// <summary>The usable connections, the provider the config selects first.</summary>
    public static IReadOnlyList<Connection> List(IConfiguration config)
    {
        var list = new List<Connection>();
        foreach (var (provider, section) in Providers)
        {
            if (!IsSet(config[$"{section}:ApiKey"])) continue;
            if (provider == "foundry" && !IsSet(config[$"{section}:Endpoint"])) continue;

            var model = config[$"{section}:ModelId"];
            if (IsSet(model)) list.Add(new Connection(provider, provider, null, model!));
            foreach (var named in config.GetSection($"{section}:Models").GetChildren())
                list.Add(new Connection($"{provider}/{named.Key}", provider, named.Key, IsSet(named["ModelId"]) ? named["ModelId"]! : named.Key));
        }
        var selected = Selected(config);
        return [.. list.OrderBy(c => c.Provider == selected ? 0 : 1)];
    }

    /// <summary>The provider the base configuration selects (foundry when it says nothing).</summary>
    public static string Selected(IConfiguration config) => (config["AIProvider"] ?? "foundry").Trim().ToLowerInvariant();

    public static Connection? Find(IReadOnlyList<Connection> list, string? id)
        => id is null ? null : list.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The connection a session uses when nothing was chosen: the default model of the selected provider.</summary>
    public static Connection? Default(IReadOnlyList<Connection> list, IConfiguration config)
        => list.FirstOrDefault(c => c.Provider == Selected(config) && c.Name is null) ?? list.FirstOrDefault(c => c.Provider == Selected(config));

    /// <summary>
    /// The configuration to create an engine with for <paramref name="connection"/> (null leaves the base configuration as it is).
    /// <paramref name="contextKey"/> matters for foundry only, whose ContextModels would otherwise pick a deployment by context.
    /// </summary>
    public static IConfiguration Apply(IConfiguration config, Connection? connection, string contextKey)
    {
        if (connection is null) return config;
        var overlay = new Dictionary<string, string?> { ["AIProvider"] = connection.Provider };
        switch (connection.Provider)
        {
            case "foundry":
                // ChatClientFactory: ContextModels:{context} ?? DefaultModel names a key of Models; none means ModelId.
                overlay[$"AzureAIFoundry:ContextModels:{contextKey}"] = connection.Name;
                overlay["AzureAIFoundry:DefaultModel"] = connection.Name;
                break;
            case "openai": overlay["OpenAI:ModelId"] = connection.Model; break;
            case "anthropic": overlay["Anthropic:ModelId"] = connection.Model; break;
        }
        return new ConfigurationBuilder().AddConfiguration(config).AddInMemoryCollection(overlay).Build();
    }

    private static bool IsSet(string? value) => !string.IsNullOrWhiteSpace(value) && !value.TrimStart().StartsWith('<');
}
