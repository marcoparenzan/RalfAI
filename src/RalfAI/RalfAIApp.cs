using Microsoft.Extensions.Configuration;
using Spectre.Console;
using RalfAI.Contexts;
using Spectre.Console.Rendering;

namespace RalfAI;

/// <summary>
/// Console frontend on top of <see cref="AgentEngine"/>: renders the chat loop with
/// Spectre.Console (spinner, tool-call lines, panels) and collects input via
/// <see cref="InputCollector"/>. All agent logic (Microsoft Agent Framework, rate limiting,
/// logging, voice) lives in <see cref="AgentEngine"/> so other frontends can reuse it unchanged.
/// </summary>
public sealed class RalfAIApp
{
    private readonly IConfiguration _config;
    private AgentEngine _session;
    private string _contextKey;
    private bool _debug;

    // Set just before each LLM call so tool-call event handlers can update the spinner.
    private StatusContext? _liveStatus;

    // Streaming state for the current turn: which kind of text is being printed, the partial
    // line not yet terminated by a newline, and whether each section already reached the screen.
    private StreamKind? _streamKind;
    private readonly System.Text.StringBuilder _streamLine = new();
    private bool _streamedThinking;
    private bool _streamedAnswer;
    private bool _warnedLongOutput;

    private RalfAIApp(IConfiguration config, string contextKey, bool debug, AgentEngine session)
    {
        _config = config;
        _contextKey = contextKey;
        _debug = debug;
        _session = session;
        AttachSessionEvents();
    }

    public static async Task<RalfAIApp> CreateAsync(
        IConfiguration config, string targetFolder, string contextKey, IAgentContext context, bool debug)
    {
        var session = await AgentEngine.CreateAsync(config, targetFolder, contextKey, context);
        return new RalfAIApp(config, contextKey, debug, session);
    }

    private void AttachSessionEvents()
    {
        _session.ToolCallStarted += OnToolCallStarted;
        _session.ToolCallCompleted += OnToolCallCompleted;
        _session.Notice += OnNotice;
        _session.Progress += OnProgress;
        _session.Streamed += OnStreamed;
        _session.RateChanged += OnRateChanged;
        // With piped input there is nobody to ask: leave the handler unset so the model is told the session cannot ask.
        _session.Permission = Console.IsInputRedirected ? null : AskPermissionAsync;
    }

    private void DetachSessionEvents()
    {
        _session.ToolCallStarted -= OnToolCallStarted;
        _session.ToolCallCompleted -= OnToolCallCompleted;
        _session.Notice -= OnNotice;
        _session.Progress -= OnProgress;
        _session.Streamed -= OnStreamed;
        _session.RateChanged -= OnRateChanged;
        _session.Permission = null;
    }

    // ── Main loop ────────────────────────────────────────────────────────────

    public async Task RunAsync(CancellationToken appToken = default)
    {
        // Ctrl+C cancels the current LLM call (first press); second press exits.
        using var globalCts = CancellationTokenSource.CreateLinkedTokenSource(appToken);

        Console.CancelKeyPress += (_, e) =>
        {
            if (!globalCts.IsCancellationRequested)
            {
                e.Cancel = true;
                globalCts.Cancel();
                AnsiConsole.MarkupLine(
                    "\n  [yellow]⚠ Ctrl+C received — interrupting. Press Ctrl+C again to force quit.[/]");
            }
        };

        // Header and footer that never scroll (not with piped input, a tiny window or Ui:FixedFrame false).
        using var frame = FixedFrame.TryStart(_config["Ui:FixedFrame"], AnsiConsole.Profile.Capabilities.Ansi);

        var input = new InputCollector(_session.Speech, () => _session.TargetFolder);

        while (!appToken.IsCancellationRequested)
        {

            // Recreate per-turn CTS so Ctrl+C only cancels the current turn.
            using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(appToken);

            // Background task: detect Escape or Ctrl+X during processing.
            // Runs only while we're waiting for the LLM.
            using var escSrc = new CancellationTokenSource();
            var escListener = ListenForEscapeAsync(turnCts, escSrc.Token);

            UpdateFrame(frame);
            var text = input.Collect(frame is null ? BuildStatusLine() : null);

            // Stop the escape listener — we're reading input now.
            await escSrc.CancelAsync();
            await escListener.ConfigureAwait(false);

            if (text is null) break;

            // ── Special commands handled by the app (not sent to the agent) ──
            if (text.Equals("/speak", StringComparison.OrdinalIgnoreCase))
            {
                // Listen for Esc/Ctrl+X while audio is playing so it can be interrupted.
                using var escSrcSpeak = new CancellationTokenSource();
                var escListenerSpeak  = ListenForEscapeAsync(turnCts, escSrcSpeak.Token);

                await SpeakLastResponseAsync(turnCts.Token);

                await escSrcSpeak.CancelAsync();
                await escListenerSpeak.ConfigureAwait(false);
                continue;
            }

            if (text.Equals("/clear", StringComparison.OrdinalIgnoreCase))
            {
                if (frame is not null) frame.Clear();
                else AnsiConsole.Clear();
                continue;
            }

            if (text.Equals("/switch-context", StringComparison.OrdinalIgnoreCase))
            {
                await SwitchContext();
                continue;
            }

            if (text.Equals("/switch-folder", StringComparison.OrdinalIgnoreCase))
            {
                await SwitchFolder();
                continue;
            }

            if (text.Equals("/undo", StringComparison.OrdinalIgnoreCase))
            {
                UndoLastTurn();
                continue;
            }

            if (text.Equals("/toggle-debug", StringComparison.OrdinalIgnoreCase))
            {
                ToggleDebug();
                continue;
            }

            // ── LLM processing turn ──────────────────────────────────────────
            AgentTurnResult? turnResult = null;
            ResetStreamState();

            // Image files mentioned with @ (or pasted from the clipboard) travel with the message.
            var (images, imageWarnings) = ImageAttachments.Resolve(text, _session.TargetFolder);
            foreach (var warning in imageWarnings)
                AnsiConsole.MarkupLine($"  [yellow]⚠ {Markup.Escape(warning)}[/]");
            foreach (var image in images)
                AnsiConsole.MarkupLine(
                    $"  [dim]📎 {Markup.Escape(image.FileName)} · {image.Width}×{image.Height} · {image.SizeBytes / 1024:N0} KB" +
                    (image.Resized ? " (scaled down)" : "") + "[/]");

            // Start the escape listener again while the LLM is working.
            using var escSrc2  = new CancellationTokenSource();
            var escListener2   = ListenForEscapeAsync(turnCts, escSrc2.Token);

            try
            {
                await AnsiConsole.Status()
                    .Spinner(Spinner.Known.Dots2)
                    .SpinnerStyle(Style.Parse("cyan"))
                    .StartAsync("[dim cyan]thinking…[/]", async ctx =>
                    {
                        _liveStatus = ctx;
                        try
                        {
                            turnResult = await _session.SendAsync(text, images, turnCts.Token);
                        }
                        finally
                        {
                            _liveStatus = null;
                            FlushStreamLine();
                        }
                    });
            }
            catch (OperationCanceledException)
            {
                AnsiConsole.MarkupLine("  [yellow]↩ Processing cancelled.[/]");
                ShowTurnChanges(_session.LastTurnChanges);
            }

            // Stop escape listener.
            await escSrc2.CancelAsync();
            await escListener2.ConfigureAwait(false);

            if (turnResult is null) continue;

            if (turnResult.Error is not null)
            {
                AnsiConsole.MarkupLine($"\n  [red]⛔ Error: {Markup.Escape(turnResult.Error)}[/]");
                ShowTurnChanges(turnResult.Changes);
                continue;
            }

            ShowAgentResponse(turnResult.Thinking, turnResult.FinalText!, turnResult.Usage, turnResult.Duration, _session.GetCostSummary(),
                _streamedThinking, _streamedAnswer, turnResult.TokensPerSecond, _session.SessionTokensPerSecond);
            ShowTurnChanges(turnResult.Changes);
        }

        frame?.Dispose();
        AnsiConsole.Write(new Rule().RuleStyle("grey dim"));
        AnsiConsole.MarkupLine(
            $"  [dim]Session saved → {_session.LogPath}[/]");
    }

    private static volatile bool s_askingPermission;

    /// <summary>
    /// The agent wants to run a command that is not allowed outright. Shows it and waits for y / a / n (Esc = no) without
    /// stopping the spinner. With piped input there is nobody to ask, so the answer is no.
    /// </summary>
    private async Task<PermissionAnswer> AskPermissionAsync(PermissionRequest request, CancellationToken ct)
    {
        if (Console.IsInputRedirected) return PermissionAnswer.Deny;

        s_askingPermission = true;
        try
        {
            _liveStatus?.Status("[yellow]waiting for your permission…[/]");
            AnsiConsole.MarkupLine($"  [yellow]⚠ Permission needed[/] [dim]- this {Markup.Escape(request.Why)}[/]");
            AnsiConsole.MarkupLine($"    [bold]{Markup.Escape(request.Command)}[/]");
            AnsiConsole.MarkupLine($"    [dim][[y]] allow once   [[a]] always allow {Markup.Escape(request.AlwaysPattern)} this session   [[t]] allow everything until this request ends   [[n]] deny (Esc too)[/]");

            // Keys typed while the agent was working must not answer a question they were never about.
            while (Console.KeyAvailable) Console.ReadKey(intercept: true);

            var answer = await Task.Run(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    if (Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(intercept: true);
                        if (key.Key == ConsoleKey.Escape) return PermissionAnswer.Deny;
                        switch (char.ToLowerInvariant(key.KeyChar))
                        {
                            case 'y': return PermissionAnswer.AllowOnce;
                            case 'a': return PermissionAnswer.AllowAlways;
                            case 't': return PermissionAnswer.AllowRestOfTurn;
                            case 'n': return PermissionAnswer.Deny;
                        }
                    }
                    Thread.Sleep(30);
                }
                return PermissionAnswer.Deny;
            }, CancellationToken.None);

            AnsiConsole.MarkupLine(answer switch
            {
                PermissionAnswer.AllowOnce => "    [green]allowed[/]",
                PermissionAnswer.AllowAlways => $"    [green]always allowed[/] [dim]({Markup.Escape(request.AlwaysPattern)})[/]",
                PermissionAnswer.AllowRestOfTurn => "    [green]allowed[/] [dim]- no more questions until this request ends (Deny rules still apply)[/]",
                _ => "    [red]denied[/]",
            });
            return answer;
        }
        finally
        {
            s_askingPermission = false;
        }
    }

    private const int MaxChangeLines = 12;

    /// <summary>One line per file the last turn changed, with a pointer to /undo when something can be reverted.</summary>
    private static void ShowTurnChanges(TurnChanges? changes)
    {
        if (changes is null || changes.Files.Count == 0) return;

        var revertible = changes.RestorableCount > 0;
        AnsiConsole.MarkupLine($"  [dim]✎ {changes.Files.Count} file{(changes.Files.Count == 1 ? "" : "s")} changed" +
                               (revertible ? " · /undo to revert" : "") + "[/]");
        foreach (var file in changes.Files.Take(MaxChangeLines))
            AnsiConsole.MarkupLine($"    [dim]{DescribeChange(file)}[/]");
        if (changes.Files.Count > MaxChangeLines)
            AnsiConsole.MarkupLine($"    [dim]… and {changes.Files.Count - MaxChangeLines} more[/]");
    }

    private static string DescribeChange(FileChange file)
    {
        var path = Markup.Escape(file.Path);
        var note = file.Restorable ? "" : " - changed by a command, cannot be reverted";
        return file.Kind switch
        {
            FileChangeKind.Created => $"+ {path}  [[new{(file.Added > 0 ? $", {file.Added} lines" : "")}]]",
            FileChangeKind.Deleted => $"- {path}  [[deleted]]{note}",
            _ => file.Restorable ? $"~ {path}  +{file.Added} -{file.Removed}" : $"~ {path}{note}",
        };
    }

    /// <summary>/undo: show what would be reverted, ask, and revert the last turn that changed files.</summary>
    private void UndoLastTurn()
    {
        var preview = _session.PreviewUndo();
        if (preview is null)
        {
            AnsiConsole.MarkupLine("  [dim]Nothing to undo.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"  [bold]Undo:[/] [dim]{Markup.Escape(preview.Label.ReplaceLineEndings(" "))}[/]");
        foreach (var file in preview.Files.Take(MaxChangeLines * 2))
            AnsiConsole.MarkupLine($"    [dim]{DescribeChange(file)}[/]");
        if (preview.RestorableCount == 0)
        {
            AnsiConsole.MarkupLine("  [yellow]Nothing in that turn can be reverted.[/]");
            return;
        }

        // Piped input (scripts, tests) has no keyboard to ask; the explicit /undo is the confirmation.
        if (!Console.IsInputRedirected && !AnsiConsole.Confirm("  Revert these changes?", defaultValue: false))
        {
            AnsiConsole.MarkupLine("  [dim]Undo cancelled.[/]");
            return;
        }

        var report = _session.Undo();
        foreach (var path in report.Restored) AnsiConsole.MarkupLine($"  [green]↩ restored[/] [dim]{Markup.Escape(path)}[/]");
        foreach (var path in report.Removed) AnsiConsole.MarkupLine($"  [green]↩ removed[/] [dim]{Markup.Escape(path)}[/]");
        foreach (var note in report.Skipped) AnsiConsole.MarkupLine($"  [yellow]⚠ skipped[/] [dim]{Markup.Escape(note)}[/]");
        var left = _session.UndoableTurns;
        AnsiConsole.MarkupLine($"  [dim]{report.Restored.Count + report.Removed.Count} change(s) reverted" +
                               (left > 0 ? $" · {left} earlier turn{(left == 1 ? "" : "s")} can still be undone" : "") + "[/]");
    }

    /// <summary>The fixed bars: where we are (header) and the keys and the cost so far (footer).</summary>
    private void UpdateFrame(FixedFrame? frame)
    {
        if (frame is null) return;
        var trimmed = _session.TargetFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var folderName = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(folderName)) folderName = trimmed;
        frame.SetHeader($" RalfAI v{AppVersion.Current} · {_session.Context.Name} · {_session.ModelId} · {_session.TargetFolder}"
                        + (_debug ? " · debug" : ""));

        var cost = _session.GetCostSummary();
        frame.SetFooter(" F1 help · F5 clear · F6 context · F7 folder · F8 debug · Esc interrupt",
                        $"{cost.Turns} turns · ${cost.TotalCostUsd:F2} ");
    }

    /// <summary>Context · model · folder shown above the prompt, so switching (F6/F7) stays visible.</summary>
    private string BuildStatusLine()
    {
        var trimmed = _session.TargetFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var folderName = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(folderName)) folderName = trimmed;

        return $"[dim]RalfAI v{Markup.Escape(AppVersion.Current)} · {Markup.Escape(_session.Context.Name)} · {Markup.Escape(_session.ModelId)} · {Markup.Escape(folderName)}[/]";
    }

    // ── AgentSession event handlers ──────────────────────────────────────────

    private void OnToolCallStarted(ToolCallStart call)
    {
        // Update the spinner status to the current tool — kept even with debug off, it's
        // transient progress feedback rather than debug noise. Shows the human-readable
        // [Description] instead of the raw Plugin.Function name.
        // The description is written for the model and often runs to several sentences: the first one says what it does.
        var description = FirstSentence(call.Description);
        _liveStatus?.Status($"[grey]{Markup.Escape(FitStatus(description + "…"))}[/]");

        // Also leave a permanent line above the spinner — always, not just with --debug — so
        // the screen scrolls through what the agent did instead of only ever showing the
        // latest status overwriting the last one. Plain dim text and a small "·" marker
        // rather than bright colors/symbols — a scrolling status log, not a "hacking" effect.
        // --debug adds the raw tool name/args on top; the tool's own result preview
        // (OnToolCallCompleted) stays debug-only, that's the genuinely verbose part.
        AnsiConsole.MarkupLine(_debug
            ? $"  [dim]·[/] [grey]{Markup.Escape(description)}[/] " +
              $"[dim]({Markup.Escape(call.Name)})[/][dim]({Markup.Escape(call.ArgsPreview)})[/]"
            : $"  [dim]·[/] [grey]{Markup.Escape(description)}…[/]");
    }

    private static string FirstSentence(string text)
    {
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return (end > 0 ? text[..end] : text).TrimEnd('.', ' ');
    }

    private void OnToolCallCompleted(ToolCallResult call)
    {
        if (!_debug) return;

        var preview = call.Result.Length > 120
            ? call.Result[..120].Replace("\n", " ") + "…"
            : call.Result.Replace("\n", " ");

        AnsiConsole.MarkupLine($"      [dim]{Markup.Escape(preview)}[/]");
    }

    private void OnProgress(TurnProgress progress)
    {
        _liveStatus?.Status($"[grey]{Markup.Escape(FitStatus($"{progress.Message} · {progress.Elapsed.TotalSeconds:F1}s"))}[/]");

        // Same reasoning as OnToolCallStarted: always leave a permanent, scrolling trace of
        // each phase instead of only the spinner's single line overwriting itself — plain dim
        // text with a small "·" marker, not a bright-colored symbol stream; --debug
        // additionally shows the internal phase code.
        AnsiConsole.MarkupLine(_debug
            ? $"  [dim]· {Markup.Escape(progress.Phase)} · {Markup.Escape(progress.Message)} · {progress.Elapsed.TotalSeconds:F1}s[/]"
            : $"  [dim]· {Markup.Escape(progress.Message)} · {progress.Elapsed.TotalSeconds:F1}s[/]");
    }

    // ── Streaming output ─────────────────────────────────────────────────────

    private void ResetStreamState()
    {
        _streamKind = null;
        _streamLine.Clear();
        _streamedThinking = false;
        _streamedAnswer = false;
        _warnedLongOutput = false;
    }

    private void OnStreamed(StreamChunk chunk)
    {
        if (_streamKind != chunk.Kind)
        {
            FlushStreamLine();
            BeginStreamSection(chunk.Kind);
            _streamKind = chunk.Kind;
        }

        _streamLine.Append(chunk.Text);
        var buffered = _streamLine.ToString();
        int newline;
        while ((newline = buffered.IndexOf('\n')) >= 0)
        {
            WriteStreamLine(buffered[..newline]);
            buffered = buffered[(newline + 1)..];
        }

        // Text without line breaks (reasoning summaries) would never produce a complete line and
        // nothing would scroll: wrap softly at the last space before the console width.
        var width = Math.Max(20, ConsoleWidth() - 4);
        while (buffered.Length > width)
        {
            var cut = buffered.LastIndexOf(' ', width);
            if (cut <= 0) cut = width;
            WriteStreamLine(buffered[..cut]);
            buffered = buffered[cut..].TrimStart();
        }
        _streamLine.Clear().Append(buffered);
    }

    private void BeginStreamSection(StreamKind kind)
    {
        if (kind == StreamKind.Reasoning)
        {
            AnsiConsole.Write(new Rule("[grey]✻ Thinking[/]").RuleStyle("grey dim").LeftJustified());
            _streamedThinking = true;
        }
        else if (!_streamedAnswer)
        {
            if (_streamedThinking) AnsiConsole.WriteLine();
            AnsiConsole.Write(new Rule("[cyan]agent[/]").RuleStyle("cyan dim"));
            _streamedAnswer = true;
        }
    }

    private void FlushStreamLine()
    {
        if (_streamLine.Length == 0) return;
        WriteStreamLine(_streamLine.ToString());
        _streamLine.Clear();
    }

    private void WriteStreamLine(string line)
    {
        // Console can't render Markdown: drop code-fence lines and strip inline syntax per line.
        if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) return;
        var text = Markup.Escape(MarkdownText.StripLine(line));
        AnsiConsole.MarkupLine(_streamKind == StreamKind.Reasoning ? $"[grey italic]{text}[/]" : text);
    }

    // A turn this long is usually a model stuck repeating itself, not real work.
    private const long LongOutputWarningTokens = 20_000;

    private void OnRateChanged(TokenRate rate)
    {
        if (!_warnedLongOutput && rate.TurnOutputTokens > LongOutputWarningTokens)
        {
            _warnedLongOutput = true;
            AnsiConsole.MarkupLine($"  [yellow]⚠ {rate.TurnOutputTokens:N0} output tokens in this turn and still going - press Esc to interrupt.[/]");
        }

        var tilde = rate.Estimated ? "~" : "";
        var parts = new List<string>
        {
            $"{tilde}{rate.InstantTokensPerSecond:F0} tok/s",
            $"avg {rate.TurnAverageTokensPerSecond:F0}"
        };
        if (rate.SessionAverageTokensPerSecond > 0) parts.Add($"session {rate.SessionAverageTokensPerSecond:F0}");
        parts.Add($"{tilde}{rate.TurnOutputTokens:N0} out tok");

        // Show the tail of the line still being written, so mid-line progress is visible too.
        // The whole status must fit on one line: a wrapped status breaks the spinner redraw.
        var head = "generating · " + string.Join(" · ", parts);
        var room = ConsoleWidth() - 4 /* spinner */ - head.Length - 3 /* " · " */ - 1;
        var partial = "";
        if (room >= 12)
        {
            var tail = MarkdownText.StripLine(_streamLine.ToString()).Trim();
            if (tail.Length > room) tail = "…" + tail[^(room - 1)..];
            if (tail.Length > 0) partial = $" · [dim]{Markup.Escape(tail)}[/]";
        }
        _liveStatus?.Status($"[grey]{Markup.Escape(head)}[/]{partial}");
    }

    private static int ConsoleWidth() => Math.Max(40, AnsiConsole.Profile.Width);

    /// <summary>
    /// The spinner status redraws by returning to its first line, so a status longer than the console wraps and every redraw
    /// leaves another copy behind (a tool description is a whole sentence). Cut it to one line.
    /// </summary>
    private static string FitStatus(string text)
    {
        var room = ConsoleWidth() - 4 /* spinner */ - 1;
        var oneLine = text.ReplaceLineEndings(" ");
        return oneLine.Length <= room ? oneLine : oneLine[..(room - 1)] + "…";
    }

    private void OnNotice(AgentNotice notice)
    {
        // Warnings and errors always surface; info pacing notices are debug noise.
        if (!_debug && notice.Level == NoticeLevel.Info) return;

        var color = notice.Level switch
        {
            NoticeLevel.Warning => "yellow",
            NoticeLevel.Error => "red",
            _ => "dim"
        };
        AnsiConsole.MarkupLine($"  [{color}]{Markup.Escape(notice.Message)}[/]");
    }

    // ── UI helpers ───────────────────────────────────────────────────────────

    private async Task SpeakLastResponseAsync(CancellationToken ct)
    {
        if (_session.Speech is null)
        {
            AnsiConsole.MarkupLine("  [red]Voice non configurata — imposta AzureSpeech in appsettings.json.[/]");
            return;
        }

        if (string.IsNullOrWhiteSpace(_session.LastFinalText))
        {
            AnsiConsole.MarkupLine("  [yellow]Nessuna risposta dell'agente da leggere ancora.[/]");
            return;
        }

        AnsiConsole.MarkupLine("  [cyan]🔊 Lettura in corso… [dim](Esc per interrompere)[/][/]");
        try
        {
            var error = await _session.Speech.SpeakAsync(_session.LastFinalText, ct);
            if (error is not null)
                AnsiConsole.MarkupLine($"  [red]{Markup.Escape(error)}[/]");
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("  [yellow]↩ Lettura interrotta.[/]");
        }
    }

    private static void ShowAgentResponse(string? thinking, string text, TurnUsage? usage, TimeSpan? duration, CostSummary? project,
        bool thinkingShown, bool answerShown, double? tokensPerSecond, double sessionTokensPerSecond)
    {
        // Sections already printed while streaming are not repeated here.
        if (!answerShown) AnsiConsole.WriteLine();

        if (!thinkingShown && !string.IsNullOrWhiteSpace(thinking))
        {
            AnsiConsole.Write(new Rule("[grey]✻ Thinking[/]").RuleStyle("grey dim").LeftJustified());
            AnsiConsole.MarkupLine($"[grey italic]{Markup.Escape(MarkdownText.StripFormatting(thinking))}[/]");
            AnsiConsole.WriteLine();
        }

        if (!answerShown)
        {
            AnsiConsole.Write(new Rule("[cyan]agent[/]").RuleStyle("cyan dim"));

            // Console can't render Markdown, so strip it before escaping Spectre markup characters.
            AnsiConsole.MarkupLine(Markup.Escape(MarkdownText.StripFormatting(text)));
        }

        if (duration is not null || usage?.IsReported == true)
        {
            var parts = new List<string>();
            if (duration is not null) parts.Add($"{duration.Value.TotalSeconds:F1}s");
            if (usage?.InputTokens is not null) parts.Add($"input {usage.InputTokens:N0} tok");
            if (usage?.OutputTokens is not null) parts.Add($"output {usage.OutputTokens:N0} tok");
            if (usage?.TotalTokens is not null) parts.Add($"total {usage.TotalTokens:N0} tok");
            if (tokensPerSecond is > 0)
                parts.Add($"{tokensPerSecond:F0} tok/s" + (sessionTokensPerSecond > 0 ? $" (session avg {sessionTokensPerSecond:F0})" : ""));
            parts.Add(usage?.EstimatedCostUsd is not null ? $"estimated ${usage.EstimatedCostUsd:F6}" : "cost unavailable (configure Pricing)");

            // Cumulative spend for this project (.ralfai/cost-history.jsonl), not per-turn —
            // answers "how much have I spent here so far", separate from "how much did this
            // one request cost" above.
            if (project is not null)
            {
                var turnWord = project.Turns == 1 ? "turn" : "turns";
                parts.Add(project.TurnsWithCost > 0
                    ? $"project total ${project.TotalCostUsd:F6} over {project.Turns:N0} {turnWord}"
                    : $"project total unavailable over {project.Turns:N0} {turnWord}");
            }

            AnsiConsole.MarkupLine($"[dim]{Markup.Escape(string.Join(" · ", parts))}[/]");
        }

        AnsiConsole.Write(new Rule().RuleStyle("cyan dim"));
        AnsiConsole.WriteLine();
    }

    private async Task SwitchContext()
    {
        var options = ContextRegistry.All(_session.TargetFolder).ToList();
        var selected = Math.Max(0, options.FindIndex(o => o.Key == _contextKey));
        (string Key, IAgentContext Context)? choice = null;

        using (FullScreenConsole.Overlay())
        AnsiConsole.Live(RenderContextMenu(options, selected)).Start(ctx =>
        {
            var done = false;
            while (!done)
            {
                ctx.UpdateTarget(RenderContextMenu(options, selected));
                ctx.Refresh();

                var key = Console.ReadKey(intercept: true);
                switch (key.Key)
                {
                    case ConsoleKey.UpArrow:
                        selected = Math.Max(0, selected - 1);
                        break;

                    case ConsoleKey.DownArrow:
                        selected = Math.Min(options.Count - 1, selected + 1);
                        break;

                    case ConsoleKey.Enter:
                        choice = options[selected];
                        done = true;
                        break;

                    case ConsoleKey.Escape:
                        done = true;
                        break;
                }
            }
        });


        if (choice is null)
        {
            AnsiConsole.MarkupLine("  [dim]Cambio contesto annullato.[/]");
            return;
        }

        if (choice.Value.Key == _contextKey)
        {
            AnsiConsole.MarkupLine($"  [dim]Già su {Markup.Escape(choice.Value.Context.Name)}.[/]");
            return;
        }

        DetachSessionEvents();
        _contextKey = choice.Value.Key;
        _session = await AgentEngine.CreateAsync(_config, _session.TargetFolder, _contextKey, choice.Value.Context);
        AttachSessionEvents();
        FolderConfigStore.SaveContext(_session.TargetFolder, _contextKey);

        AnsiConsole.MarkupLine(
            $"  [green]✓ Passato a {Markup.Escape(_session.Context.Name)}.[/] " +
            $"[dim]Modello: {Markup.Escape(_session.ModelId)} · " +
            $"({_session.ResumedMessageCount} messaggi ripresi dal log)[/]");
    }

    private static IRenderable RenderContextMenu(List<(string Key, IAgentContext Context)> options, int selected)
    {
        var lines = options.Select((o, i) =>
        {
            var label = Markup.Escape($"{o.Context.Name} — {o.Context.Description}");
            return i == selected ? $"[invert]{label}[/]" : label;
        });

        var panel = new Panel(string.Join("\n", lines))
        {
            Header = new PanelHeader(" Select generation context "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse("cyan"),
            Padding = new Padding(1, 0, 1, 0)
        };

        return new Rows(panel, new Markup("[dim]↑↓ move · Enter select · Esc cancel[/]"));
    }

    private async Task SwitchFolder()
    {
        var editorCommand = _config["Editor"] ?? FileBrowser.DefaultEditor;
        var picked = FileBrowser.Pick(_session.TargetFolder, editorCommand, _config["FolderCommand"]);

        if (picked is null)
        {
            AnsiConsole.MarkupLine("  [dim]Cambio cartella annullato.[/]");
            return;
        }

        var newFolder = Path.GetFullPath(picked);
        if (string.Equals(newFolder, _session.TargetFolder, StringComparison.OrdinalIgnoreCase))
        {
            AnsiConsole.MarkupLine("  [dim]Stessa cartella già in uso.[/]");
            return;
        }

        Directory.CreateDirectory(newFolder);
        LastFolderStore.Save(newFolder);

        // The destination folder may remember its own context (.ralfai/config.yaml);
        // fall back to whatever context is currently active if it doesn't.
        var newContextKey = FolderConfigStore.LoadContext(newFolder) ?? _contextKey;
        var context = ContextRegistry.Create(newContextKey, newFolder);
        FolderConfigStore.SaveContext(newFolder, newContextKey);

        DetachSessionEvents();
        _contextKey = newContextKey;
        _session = await AgentEngine.CreateAsync(_config, newFolder, _contextKey, context);
        AttachSessionEvents();

        AnsiConsole.MarkupLine(
            $"  [green]✓ Cartella target: {Markup.Escape(newFolder)}.[/] " +
            $"[dim]Contesto: {Markup.Escape(_session.Context.Name)} · Modello: {Markup.Escape(_session.ModelId)} · " +
            $"({_session.ResumedMessageCount} messaggi ripresi dal log)[/]");
    }

    private void ToggleDebug()
    {
        _debug = !_debug;
        FolderConfigStore.SaveDebug(_session.TargetFolder, _debug);

        AnsiConsole.MarkupLine(_debug
            ? "  [green]✓ Debug messages: ON[/] [dim](tool calls, rate-limit notices)[/]"
            : "  [dim]✓ Debug messages: OFF[/]");
    }

    // ── Key listener (Esc / Ctrl+X interrupts the current turn) ─────────────

    private static async Task ListenForEscapeAsync(
        CancellationTokenSource turnCts,
        CancellationToken listenerToken)
    {
        // Console.KeyAvailable throws when stdin is redirected (piped/scripted input) —
        // there are no keystrokes to listen for in that case.
        if (Console.IsInputRedirected) return;

        try
        {
            while (!listenerToken.IsCancellationRequested && !turnCts.IsCancellationRequested)
            {
                // While a permission question is on screen the keys belong to it, not to this listener.
                if (Console.KeyAvailable && !s_askingPermission)
                {
                    var key = Console.ReadKey(intercept: true);
                    var isEsc    = key.Key == ConsoleKey.Escape;
                    var isCtrlX  = key.Key == ConsoleKey.X &&
                                   key.Modifiers == ConsoleModifiers.Control;
                    if (isEsc || isCtrlX)
                    {
                        AnsiConsole.MarkupLine(
                            "\n  [yellow]⚠ Escape/Ctrl+X — interrupting turn…[/]");
                        await turnCts.CancelAsync();
                        return;
                    }
                }
                await Task.Delay(50, listenerToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* expected */ }
    }
}
