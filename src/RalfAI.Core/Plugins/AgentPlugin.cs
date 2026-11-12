using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using RalfAI.SubAgents;

namespace RalfAI.Plugins;

/// <summary>One sub-agent for <see cref="AgentPlugin.Run"/>.</summary>
public sealed class SubAgentSpec
{
    [Description("Short unique name, e.g. parser-postgres")]
    public string Name { get; set; } = "";

    [Description("What to do, specific and self-contained: the agent has no memory of this conversation. Name the files or modules it owns.")]
    public string Task { get; set; } = "";

    [Description("How to tell it is done, checkable by the agent itself: e.g. 'dotnet test --filter Parser passes and the corpus in tests/corpus parses'. Not 'keep going'.")]
    public string Acceptance { get; set; } = "";

    [Description("Files and folders the agent must NOT change (shared contracts: AST, tokens, errors, serialization), as globs relative to the project, e.g. src/Ast/**")]
    public string[]? ReadOnly { get; set; }
}

/// <summary>What a sub-agent's run produced, as reported by the runner.</summary>
public sealed record ChildOutcome(string Report, int ToolCalls, long? InputTokens, long? OutputTokens, bool LimitReached);

/// <summary>Runs one sub-agent whose tools are rooted at <paramref name="workRoot"/> (its own copy of the project) until it finishes.</summary>
public delegate Task<ChildOutcome> ChildRunner(SubAgentSpec spec, string workRoot, CancellationToken cancellationToken);

/// <summary>Limits for sub-agents (<c>SubAgents</c> in the config).</summary>
public sealed record SubAgentOptions(bool Enabled, int MaxParallel, double TimeoutMinutes, int MaxToolCalls, int MaxCopyMegabytes)
{
    public static SubAgentOptions FromConfig(Microsoft.Extensions.Configuration.IConfiguration config) => new(
        !string.Equals(config["SubAgents:Enabled"], "false", StringComparison.OrdinalIgnoreCase),
        Positive(config["SubAgents:MaxParallel"], 3),
        PositiveDouble(config["SubAgents:TimeoutMinutes"], 15),
        Positive(config["SubAgents:MaxToolCalls"], 60),
        Positive(config["SubAgents:MaxCopyMegabytes"], 500));

    private static int Positive(string? text, int fallback) => int.TryParse(text, out var n) && n > 0 ? n : fallback;

    private static double PositiveDouble(string? text, double fallback)
        => double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : fallback;
}

/// <summary>
/// The coordinator's tools for delegating work to sub-agents, each in its own copy of the project (see <see cref="SubAgentWorkspace"/>).
/// <c>Run</c> starts them together and reports; <c>Apply</c> brings an agent's changes into the project once the coordinator
/// has judged them. Only the main agent has these tools - a sub-agent cannot start others.
/// </summary>
public sealed class AgentPlugin(string projectRoot, SubAgentOptions options, TurnLimits limits, ChildRunner runChild, Action<AgentNotice>? notice = null)
{
    private const int MaxReportChars = 6000;

    [Description(
        "Run sub-agents in parallel, each on its own copy of the project, and wait for all of them. Use it only for independent pieces of " +
        "work on separate files or modules that are big enough to be worth it (a parser and a generator, say); do small tasks yourself. " +
        "Give every agent files of its own and put shared contracts in readOnly. Nothing reaches the project until you call Agent.Apply. " +
        "Returns each agent's id, status, changed files and report.")]
    public async Task<string> Run(
        [Description("The agents to run together (at most SubAgents:MaxParallel run at the same time; the rest wait)")] SubAgentSpec[] agents,
        CancellationToken cancellationToken = default)
    {
        if (!options.Enabled) return "ERROR: sub-agents are turned off (SubAgents:Enabled).";
        if (agents is null || agents.Length == 0) return "ERROR: no agents given.";

        var problems = new List<string>();
        foreach (var a in agents)
        {
            if (string.IsNullOrWhiteSpace(a.Name)) problems.Add("every agent needs a name");
            if (string.IsNullOrWhiteSpace(a.Task)) problems.Add($"{a.Name}: no task");
            if (string.IsNullOrWhiteSpace(a.Acceptance)) problems.Add($"{a.Name}: no acceptance - say how the agent can check that it is done");
        }
        if (agents.Select(a => (a.Name ?? "").Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != agents.Length)
            problems.Add("agent names must be unique");
        if (problems.Count > 0) return "ERROR: " + string.Join("; ", problems.Distinct()) + ".";

        var total = limits.CountSubAgents(agents.Length);
        if (limits.SubAgentBudgetExceeded(total))
            return $"ERROR: at most {limits.MaxSubAgents} sub-agents per turn ({total} would be reached). Do the rest yourself, or ask the user to continue.";

        using var gate = new SemaphoreSlim(options.MaxParallel);
        var results = await Task.WhenAll(agents.Select(spec => RunOneAsync(spec, gate, cancellationToken)));

        var sb = new StringBuilder();
        foreach (var r in results) sb.AppendLine(Describe(r, MaxReportChars)).AppendLine();
        sb.Append("Review the reports. Call Agent.Apply with the id of each agent whose work you accept (in the order that makes sense), " +
                  "then build and run the whole test suite yourself: an agent only checked its own copy.");
        return sb.ToString();
    }

    [Description("Bring a sub-agent's changes into the project. Files the project changed since the agent's copy was made are left alone and reported as conflicts, " +
                 "and so are files the agent had to leave read-only. Revertable with /undo.")]
    public string Apply([Description("The agent id from Agent.Run or Agent.Results")] string id)
    {
        var result = SubAgentResult.Load(projectRoot, id);
        if (result is null) return $"ERROR: no sub-agent with id '{id}'. Agent.Results lists them.";
        if (result.Discarded) return $"ERROR: {id} was discarded; its copy is gone.";
        var workspace = SubAgentWorkspace.Open(projectRoot, id);
        if (workspace is null) return $"ERROR: the copy of {id} is gone (applied or discarded already).";

        var report = workspace.Apply(result.ReadOnly);
        var complete = report.Conflicts.Count == 0 && report.Rejected.Count == 0;
        if (complete) workspace.Delete();
        SubAgentResult.Save(projectRoot, result with { Applied = complete });

        var sb = new StringBuilder($"{result.Name} ({id}): {report.Applied.Count} files applied");
        sb.AppendLine();
        foreach (var file in report.Applied) sb.AppendLine("  " + file);
        if (report.Conflicts.Count > 0)
        {
            sb.AppendLine($"CONFLICTS (changed in the project since the agent's copy; the agent's version is in .ralfai/agents/{id}/work):");
            foreach (var file in report.Conflicts) sb.AppendLine("  " + file);
        }
        if (report.Rejected.Count > 0)
        {
            sb.AppendLine("REJECTED (read-only contract, not applied):");
            foreach (var file in report.Rejected) sb.AppendLine("  " + file);
        }
        if (!complete) sb.AppendLine("The copy is kept. Merge the rest by hand, or call Agent.Apply again once the conflicts are resolved.");
        return sb.ToString().TrimEnd();
    }

    [Description("List the sub-agents run in this project (also from earlier sessions): id, status, whether applied, changed files.")]
    public string Results()
    {
        var all = SubAgentResult.List(projectRoot);
        if (all.Count == 0) return "No sub-agents have run in this project.";
        return string.Join(Environment.NewLine, all.Select(r =>
            $"- {r.Id}: {r.Name} - {r.Status}{(r.Applied ? ", applied" : r.Discarded ? ", discarded" : "")}, {r.Changes.Length} changed files, {r.Started:yyyy-MM-dd HH:mm}"));
    }

    [Description("Throw away a sub-agent's copy of the project without applying it (its report stays in Agent.Results).")]
    public string Discard([Description("The agent id")] string id)
    {
        var result = SubAgentResult.Load(projectRoot, id);
        if (result is null) return $"ERROR: no sub-agent with id '{id}'.";
        SubAgentWorkspace.Open(projectRoot, id)?.Delete();
        SubAgentResult.Save(projectRoot, result with { Discarded = !result.Applied });
        return $"Discarded {id}.";
    }

    // ── One agent ────────────────────────────────────────────────────────────

    private async Task<SubAgentResult> RunOneAsync(SubAgentSpec spec, SemaphoreSlim gate, CancellationToken userToken)
    {
        var name = spec.Name.Trim();
        var id = NewId(name);
        var readOnly = (spec.ReadOnly ?? []).Where(g => !string.IsNullOrWhiteSpace(g)).ToArray();
        var started = DateTimeOffset.Now;
        var timer = Stopwatch.StartNew();
        var status = SubAgentStatus.Failed;
        var report = "";
        ChildOutcome? outcome = null;
        SubAgentWorkspace? workspace = null;

        // The result is saved whatever happened, with the changes found in the copy so far.
        SubAgentResult Finish()
        {
            var changes = workspace?.Changes().Select(c => c.Short).ToArray() ?? [];
            var result = new SubAgentResult(id, name, spec.Task, spec.Acceptance, readOnly, status,
                string.IsNullOrWhiteSpace(report) ? "(the agent ended without a report)" : report,
                started, timer.Elapsed.TotalSeconds, outcome?.ToolCalls ?? 0, outcome?.InputTokens, outcome?.OutputTokens, changes);
            try { SubAgentResult.Save(projectRoot, result); }
            catch (IOException) { /* the report still goes back to the coordinator */ }
            notice?.Invoke(new($"Sub-agent {name} {status} in {timer.Elapsed.TotalSeconds:0}s, {changes.Length} changed files.",
                status == SubAgentStatus.Completed ? NoticeLevel.Info : NoticeLevel.Warning));
            return result;
        }

        await gate.WaitAsync(userToken).ConfigureAwait(false);
        try
        {
            try
            {
                workspace = SubAgentWorkspace.Create(projectRoot, id, options.MaxCopyMegabytes * 1024L * 1024L);
                workspace.MarkReadOnly(readOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                report = $"Could not make a copy of the project for this agent: {ex.Message}";
                return Finish();
            }

            notice?.Invoke(new($"Sub-agent {name} started (own copy in .ralfai/agents/{id}).", NoticeLevel.Info));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(userToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(options.TimeoutMinutes));
            try
            {
                outcome = await runChild(spec, workspace.WorkRoot, timeout.Token).ConfigureAwait(false);
                (status, report) = (outcome.LimitReached ? SubAgentStatus.Limit : SubAgentStatus.Completed, outcome.Report);
            }
            catch (OperationCanceledException) when (!userToken.IsCancellationRequested)
            {
                (status, report) = (SubAgentStatus.Timeout,
                    $"Stopped after {options.TimeoutMinutes} minutes (SubAgents:TimeoutMinutes). What it had changed so far is in its copy.");
            }
            catch (OperationCanceledException)
            {
                status = SubAgentStatus.Cancelled;
                Finish();
                throw;
            }
            catch (TurnStoppedException ex)
            {
                (status, report) = (SubAgentStatus.Limit, ex.Message);
            }
            catch (Exception ex)
            {
                (status, report) = (SubAgentStatus.Failed, $"The agent failed: {ex.Message}");
            }
            return Finish();
        }
        finally
        {
            gate.Release();
        }
    }

    private static string Describe(SubAgentResult r, int maxReportChars)
    {
        var report = r.Report.Length > maxReportChars
            ? r.Report[..maxReportChars] + $"\n[report cut at {maxReportChars} characters; full text in .ralfai/agents/{r.Id}/result.md]"
            : r.Report;
        var changes = r.Changes.Length == 0
            ? "no changes"
            : $"{r.Changes.Length} changed files: " + string.Join(", ", r.Changes.Take(40)) + (r.Changes.Length > 40 ? ", ..." : "");
        return $"### {r.Name} - {r.Status.ToUpperInvariant()} (id {r.Id}, {r.Seconds:0}s, {r.ToolCalls} tool calls)\n{changes}\n{report}";
    }

    private static string NewId(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 24) slug = slug[..24].Trim('-');
        return $"{DateTime.Now:yyyyMMdd-HHmmss}-{(slug.Length == 0 ? "agent" : slug)}-{Random.Shared.Next(0x1000):x3}";
    }
}
