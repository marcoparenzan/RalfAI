using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using RalfAI.Decisions;
using RalfAI.Providers;
using Xunit;

namespace RalfAI.Tests;

public sealed class DecisionClientTests
{
    private const string Answer = """
        { "model": "microsoft-decision-1",
          "answers": {
            "verb": { "type": "choice", "choice": "take", "confidence": 0.99, "probabilities": { "take": 0.99, "look": 0.01 } },
            "urgent": { "type": "noul", "probability": 0.25 },
            "severity": { "type": "score", "score": 2.5, "probabilities": [0.1, 0.1, 0.3, 0.5] } },
          "usage": { "input_tokens": 114, "output_tokens": 2 } }
        """;

    private sealed class Fake(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static DecisionRequest Request() => new("raccatta il deck", new Dictionary<string, DecisionQuestion>
    {
        ["verb"] = DecisionQuestion.Choice("Quale azione?", new Dictionary<string, string> { ["take"] = "prendere", ["look"] = "guardare" }),
        ["urgent"] = DecisionQuestion.Noul("È urgente?"),
        ["severity"] = DecisionQuestion.Score("Quanto è grave?", ["Basso", "Medio", "Alto", "Critico"]),
    });

    [Fact]
    public async Task Sends_resource_root_url_api_key_and_typed_questions()
    {
        var fake = new Fake(HttpStatusCode.OK, Answer);
        // A project endpoint is reduced to the resource host.
        var client = new FoundryDecisionClient(new Uri("https://r.services.ai.azure.com/api/projects/p"), "secret-key", "Decision-1", new HttpClient(fake));

        await client.DecideAsync(Request());

        Assert.Equal("https://r.services.ai.azure.com/providers/microsoft/v1/systemone", fake.Request!.RequestUri!.ToString());
        Assert.Equal("secret-key", fake.Request.Headers.GetValues("api-key").Single());
        var body = JsonNode.Parse(fake.Body!)!;
        Assert.Equal("Decision-1", (string?)body["model"]);
        Assert.Equal("raccatta il deck", (string?)body["state"]);
        Assert.Equal("choice", (string?)body["questions"]!["verb"]!["type"]);
        Assert.Equal("prendere", (string?)body["questions"]!["verb"]!["criteria"]!["take"]);
        Assert.Equal("noul", (string?)body["questions"]!["urgent"]!["type"]);
        Assert.Equal("Critico", (string?)body["questions"]!["severity"]!["criteria"]![3]);
    }

    [Fact]
    public async Task Parses_choice_noul_and_score_answers()
    {
        var client = new FoundryDecisionClient(new Uri("https://r.services.ai.azure.com"), "k", http: new HttpClient(new Fake(HttpStatusCode.OK, Answer)));

        var result = await client.DecideAsync(Request());

        Assert.Equal("microsoft-decision-1", result.Model);
        Assert.Equal((114, 2), (result.InputTokens, result.OutputTokens));
        Assert.Equal("take", result["verb"].Choice);
        Assert.Equal(0.99, result["verb"].Confidence);
        Assert.Equal(0.25, result["urgent"].Probability);
        Assert.Equal(2.5, result["severity"].Score);
        Assert.Equal(0.5, result["severity"].Probabilities["3"]);
    }

    [Fact]
    public async Task Service_error_names_status_and_message_but_not_key_or_request()
    {
        var fake = new Fake(HttpStatusCode.BadRequest, """{ "error": { "message": "bad question" } }""");
        var client = new FoundryDecisionClient(new Uri("https://r.services.ai.azure.com"), "secret-key", http: new HttpClient(fake));

        var ex = await Assert.ThrowsAsync<DecisionException>(() => client.DecideAsync(Request()));

        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("bad question", ex.Message);
        Assert.DoesNotContain("secret-key", ex.Message);
        Assert.DoesNotContain("raccatta", ex.Message);
    }

    [Fact]
    public async Task Invalid_questions_are_rejected_before_any_call()
    {
        var fake = new Fake(HttpStatusCode.OK, Answer);
        var client = new FoundryDecisionClient(new Uri("https://r.services.ai.azure.com"), "k", http: new HttpClient(fake));
        var noOptions = new DecisionRequest("x", new Dictionary<string, DecisionQuestion> { ["q"] = new(DecisionQuestionType.Choice, "?") });

        await Assert.ThrowsAsync<ArgumentException>(() => client.DecideAsync(noOptions));
        Assert.Null(fake.Request);
    }

    [Fact]
    public void Factory_reads_foundry_config_and_defaults_the_deployment()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAIFoundry:Endpoint"] = "https://r.services.ai.azure.com/api/projects/p",
            ["AzureAIFoundry:ApiKey"] = "k",
        }).Build();

        var client = Assert.IsType<FoundryDecisionClient>(DecisionClientFactory.Create(config));

        Assert.Equal("https://r.services.ai.azure.com/providers/microsoft/v1/systemone", client.Endpoint.ToString());
    }

    [Fact]
    public void Factory_requires_endpoint_and_key()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AzureAIFoundry:Endpoint"] = "https://r.services.ai.azure.com" }).Build();
        Assert.Throws<InvalidOperationException>(() => DecisionClientFactory.Create(config));
    }
}
