namespace RalfAI.Decisions;

/// <summary>
/// Client for a decision model (Microsoft-Decision-1): it does not generate text, it answers typed
/// questions about a state (text or JSON) with a selected option and calibrated probabilities.
/// Use it to classify, route, gate or score; use an IChatClient when you need generated prose.
/// </summary>
public interface IDecisionClient
{
    Task<DecisionResult> DecideAsync(DecisionRequest request, CancellationToken ct = default);
}

public enum DecisionQuestionType
{
    /// <summary>Pick exactly one option from <see cref="DecisionQuestion.Criteria"/>.</summary>
    Choice,
    /// <summary>Yes/no: the probability (0..1) that the condition is true.</summary>
    Noul,
    /// <summary>Place the state on the ordered <see cref="DecisionQuestion.Levels"/> (lowest to highest).</summary>
    Score
}

/// <param name="State">The text or JSON-serialisable object the questions are about.</param>
/// <param name="Questions">Questions by name; the answers use the same names.</param>
public sealed record DecisionRequest(object State, IReadOnlyDictionary<string, DecisionQuestion> Questions);

/// <param name="Criteria">Option name -> description (Choice), or optional true/false descriptions (Noul).</param>
/// <param name="Levels">Ordered levels, lowest first (Score only).</param>
public sealed record DecisionQuestion(
    DecisionQuestionType Type,
    string Instructions,
    IReadOnlyDictionary<string, string>? Criteria = null,
    IReadOnlyList<string>? Levels = null)
{
    public static DecisionQuestion Choice(string instructions, IReadOnlyDictionary<string, string> options) =>
        new(DecisionQuestionType.Choice, instructions, options);

    public static DecisionQuestion Noul(string instructions, IReadOnlyDictionary<string, string>? criteria = null) =>
        new(DecisionQuestionType.Noul, instructions, criteria);

    public static DecisionQuestion Score(string instructions, IReadOnlyList<string> levels) =>
        new(DecisionQuestionType.Score, instructions, Levels: levels);
}

/// <param name="Model">The underlying model name reported by the service.</param>
public sealed record DecisionResult(
    string Model,
    IReadOnlyDictionary<string, DecisionAnswer> Answers,
    int InputTokens,
    int OutputTokens)
{
    public DecisionAnswer this[string question] => Answers[question];
}

/// <param name="Choice">Selected option (Choice).</param>
/// <param name="Confidence">Probability of the selected option (Choice).</param>
/// <param name="Probability">Probability that the condition is true (Noul).</param>
/// <param name="Score">Probability-weighted level index, 0..Levels-1 (Score).</param>
/// <param name="Probabilities">Probability of every option or level, by name or index.</param>
public sealed record DecisionAnswer(
    DecisionQuestionType Type,
    string? Choice,
    double? Confidence,
    double? Probability,
    double? Score,
    IReadOnlyDictionary<string, double> Probabilities);
