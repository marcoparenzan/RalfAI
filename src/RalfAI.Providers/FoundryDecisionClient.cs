using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RalfAI.Decisions;

namespace RalfAI.Providers;

/// <summary>
/// <see cref="IDecisionClient"/> for Microsoft-Decision-1 on Azure AI Foundry:
/// <c>POST {resource}/providers/microsoft/v1/systemone</c> with an <c>api-key</c> header.
/// Errors name the HTTP status and the service's error message but never the key or the request.
/// </summary>
public sealed class FoundryDecisionClient : IDecisionClient
{
    public const string DefaultDeployment = "Decision-1";
    private const string Path = "providers/microsoft/v1/systemone";

    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _apiKey;
    private readonly string _deployment;

    /// <param name="resourceRoot">https://&lt;resource&gt;.services.ai.azure.com (a project endpoint is reduced to its host).</param>
    /// <param name="deployment">The deployment name (not the model name).</param>
    public FoundryDecisionClient(Uri resourceRoot, string apiKey, string deployment = DefaultDeployment, HttpClient? http = null, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(resourceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _endpoint = new Uri($"{resourceRoot.Scheme}://{resourceRoot.Authority}/{Path}");
        _apiKey = apiKey;
        _deployment = string.IsNullOrWhiteSpace(deployment) ? DefaultDeployment : deployment;
        _http = http ?? new HttpClient();
        if (http is null) _http.Timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>The service URI used (no secrets).</summary>
    public Uri Endpoint => _endpoint;

    public async Task<DecisionResult> DecideAsync(DecisionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Questions.Count == 0) throw new ArgumentException("At least one question is required.", nameof(request));

        using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(BuildBody(request).ToJsonString(), Encoding.UTF8, "application/json")
        };
        message.Headers.Add("api-key", _apiKey);

        HttpResponseMessage response;
        try { response = await _http.SendAsync(message, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new DecisionException($"Decision service unreachable: {ex.Message}", null, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new DecisionException("Decision service timed out.", null, ex); }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new DecisionException($"Decision service returned {(int)response.StatusCode}: {ServiceMessage(text)}", (int)response.StatusCode);
            try { return Parse(text, request); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                throw new DecisionException("Decision service returned an unexpected response.", (int)response.StatusCode, ex);
            }
        }
    }

    private JsonObject BuildBody(DecisionRequest request)
    {
        var questions = new JsonObject();
        foreach (var (name, q) in request.Questions)
        {
            var node = new JsonObject { ["type"] = q.Type.ToString().ToLowerInvariant(), ["instructions"] = q.Instructions };
            if (q.Type == DecisionQuestionType.Score)
            {
                if (q.Levels is not { Count: >= 2 }) throw new ArgumentException($"Question '{name}': a score needs at least two levels.", nameof(request));
                node["criteria"] = new JsonArray(q.Levels.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
            }
            else if (q.Criteria is { Count: > 0 })
            {
                var criteria = new JsonObject();
                foreach (var (option, description) in q.Criteria) criteria[option] = description;
                node["criteria"] = criteria;
            }
            else if (q.Type == DecisionQuestionType.Choice)
                throw new ArgumentException($"Question '{name}': a choice needs options.", nameof(request));
            questions[name] = node;
        }

        return new JsonObject
        {
            ["model"] = _deployment,
            ["state"] = request.State is string s ? JsonValue.Create(s) : JsonSerializer.SerializeToNode(request.State),
            ["questions"] = questions
        };
    }

    private static DecisionResult Parse(string text, DecisionRequest request)
    {
        var root = JsonNode.Parse(text)?.AsObject() ?? throw new InvalidOperationException("empty response");
        var answers = new Dictionary<string, DecisionAnswer>(StringComparer.Ordinal);
        foreach (var (name, node) in root["answers"]?.AsObject() ?? throw new InvalidOperationException("no answers"))
        {
            var o = node!.AsObject();
            var probs = new Dictionary<string, double>(StringComparer.Ordinal);
            if (o["probabilities"] is JsonObject po)
                foreach (var (k, v) in po) probs[k] = v!.GetValue<double>();
            else if (o["probabilities"] is JsonArray pa)
                for (var i = 0; i < pa.Count; i++) probs[i.ToString()] = pa[i]!.GetValue<double>();

            var type = request.Questions.TryGetValue(name, out var asked)
                ? asked.Type
                : Enum.Parse<DecisionQuestionType>(o["type"]?.GetValue<string>() ?? "choice", ignoreCase: true);
            answers[name] = new DecisionAnswer(type,
                o["choice"]?.GetValue<string>(),
                o["confidence"]?.GetValue<double>(),
                o["probability"]?.GetValue<double>(),
                o["score"]?.GetValue<double>(),
                probs);
        }

        var usage = root["usage"];
        return new DecisionResult(root["model"]?.GetValue<string>() ?? "",
            answers,
            usage?["input_tokens"]?.GetValue<int>() ?? 0,
            usage?["output_tokens"]?.GetValue<int>() ?? 0);
    }

    /// <summary>The service's error message if it has one, else a short fixed text - never the raw body.</summary>
    private static string ServiceMessage(string body)
    {
        try
        {
            var m = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(m)) return m.Length > 300 ? m[..300] : m;
        }
        catch (JsonException) { }
        return "no details";
    }
}

/// <summary>A failed decision call; <see cref="StatusCode"/> is null when there was no HTTP response.</summary>
public sealed class DecisionException(string message, int? statusCode, Exception? inner = null) : Exception(message, inner)
{
    public int? StatusCode { get; } = statusCode;
}
