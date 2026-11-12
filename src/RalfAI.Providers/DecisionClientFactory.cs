using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RalfAI.Decisions;

namespace RalfAI.Providers;

/// <summary>
/// Builds an <see cref="IDecisionClient"/> from the same config shape ChatClientFactory reads:
/// <c>AzureAIFoundry:Endpoint</c> (a resource or project endpoint), <c>AzureAIFoundry:ApiKey</c> and the
/// optional <c>AzureAIFoundry:DecisionModelId</c> (the deployment, default "Decision-1").
/// </summary>
public static class DecisionClientFactory
{
    public static IDecisionClient Create(IConfiguration config, HttpClient? http = null) =>
        Create(config["AzureAIFoundry:Endpoint"], config["AzureAIFoundry:ApiKey"], config["AzureAIFoundry:DecisionModelId"], http);

    /// <summary>Explicit, opt-in: reads only the AzureAIFoundry group of a Ralf-style JSON config file.</summary>
    public static IDecisionClient CreateFromConfigFile(string path, HttpClient? http = null)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!doc.RootElement.TryGetProperty("AzureAIFoundry", out var f))
            throw new InvalidOperationException("AzureAIFoundry section missing in the config file.");
        string? Get(string name) => f.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return Create(Get("Endpoint"), Get("ApiKey"), Get("DecisionModelId"), http);
    }

    private static IDecisionClient Create(string? endpoint, string? key, string? deployment, HttpClient? http)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) throw new InvalidOperationException("AzureAIFoundry:Endpoint missing");
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("AzureAIFoundry:ApiKey missing");
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("AzureAIFoundry:Endpoint must be an absolute HTTPS URL");
        return new FoundryDecisionClient(uri, key, deployment ?? FoundryDecisionClient.DefaultDeployment, http);
    }

    /// <summary>Registers <see cref="IDecisionClient"/> as a singleton built from <see cref="IConfiguration"/>.</summary>
    public static IServiceCollection AddRalfDecision(this IServiceCollection services) =>
        services.AddSingleton(sp => Create(sp.GetRequiredService<IConfiguration>()));
}
