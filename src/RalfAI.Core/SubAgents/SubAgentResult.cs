using System.Text;
using System.Text.Json;

namespace RalfAI.SubAgents;

/// <summary>How a sub-agent run ended.</summary>
public static class SubAgentStatus
{
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Timeout = "timeout";
    public const string Limit = "limit";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// What a sub-agent run left behind, saved in <c>.ralfai/agents/&lt;id&gt;/result.json</c> (and a readable <c>result.md</c>) whatever
/// the outcome, so a stuck, failed or timed-out agent still leaves its report and its changes for the coordinator, even in a later session.
/// </summary>
public sealed record SubAgentResult(
    string Id, string Name, string Task, string Acceptance, string[] ReadOnly,
    string Status, string Report, DateTimeOffset Started, double Seconds, int ToolCalls,
    long? InputTokens, long? OutputTokens, string[] Changes, bool Applied = false, bool Discarded = false)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Save(string projectRoot, SubAgentResult result)
    {
        var folder = SubAgentWorkspace.FolderOf(projectRoot, result.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(result, Json));
        File.WriteAllText(Path.Combine(folder, "result.md"), result.ToMarkdown());
    }

    public static SubAgentResult? Load(string projectRoot, string id)
    {
        if (id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var path = Path.Combine(SubAgentWorkspace.FolderOf(projectRoot, id), "result.json");
        try { return File.Exists(path) ? JsonSerializer.Deserialize<SubAgentResult>(File.ReadAllText(path)) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>All saved results, newest first.</summary>
    public static IReadOnlyList<SubAgentResult> List(string projectRoot)
    {
        var folder = SubAgentWorkspace.AgentsFolder(projectRoot);
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateDirectories(folder)
            .Select(d => Load(projectRoot, Path.GetFileName(d)))
            .OfType<SubAgentResult>()
            .OrderByDescending(r => r.Started)
            .ToList();
    }

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {Name} - {Status}{(Applied ? ", applied" : "")}{(Discarded ? ", discarded" : "")}");
        sb.AppendLine();
        sb.AppendLine($"- id: `{Id}`");
        sb.AppendLine($"- started: {Started:yyyy-MM-dd HH:mm:ss zzz}, {Seconds:0.#} s, {ToolCalls} tool calls");
        if (InputTokens is not null || OutputTokens is not null) sb.AppendLine($"- tokens: {InputTokens:N0} in, {OutputTokens:N0} out");
        if (ReadOnly.Length > 0) sb.AppendLine($"- read-only: {string.Join(", ", ReadOnly)}");
        sb.AppendLine().AppendLine("## Task").AppendLine().AppendLine(Task);
        sb.AppendLine().AppendLine("## Acceptance").AppendLine().AppendLine(Acceptance);
        sb.AppendLine().AppendLine("## Changes").AppendLine();
        if (Changes.Length == 0) sb.AppendLine("(none)");
        foreach (var change in Changes) sb.AppendLine($"- {change}");
        sb.AppendLine().AppendLine("## Report").AppendLine().AppendLine(Report);
        return sb.ToString();
    }
}
