using System.Text.Json;

namespace RalfAI;

public sealed record BatchRequest(string Workspace, string PromptFile, string? ConfigPath, string? Context, int TimeoutSeconds = 300)
{
    public static BatchRequest Parse(string[] args)
    {
        string? workspace = null, prompt = null, config = null, context = null;
        var consent = false;
        var timeoutSeconds = 300;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--allow-api") { consent = true; continue; }
            if (arg is "--prompt-file" or "--config" or "--context" or "--timeout-seconds")
            {
                if (!seen.Add(arg) || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"{arg} requires exactly one value.");
                if (arg == "--prompt-file") prompt = args[i];
                else if (arg == "--config") config = args[i];
                else if (arg == "--context") context = args[i];
                else if (!int.TryParse(args[i], out timeoutSeconds) || timeoutSeconds is < 1 or > 86400)
                    throw new ArgumentException("--timeout-seconds must be an integer between 1 and 86400.");
            }
            else if (arg.StartsWith('-') || workspace is not null)
                throw new ArgumentException("Unknown or duplicate batch argument: " + arg);
            else workspace = arg;
        }
        if (!consent) throw new ArgumentException("Batch requests require --allow-api: they can incur API costs and modify workspace files.");
        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Usage: ralf <workspace> --prompt-file <UTF-8 file> --allow-api [--config file] [--context name] [--timeout-seconds 300]");
        return new(Path.GetFullPath(workspace), Path.GetFullPath(prompt), config, context, timeoutSeconds);
    }
}

public static class BatchRequestRunner
{
    // Factory injection lets tests run the actual AgentEngine with a scripted provider, without paid calls.
    public static async Task<int> RunAsync(string[] args, Func<BatchRequest, CancellationToken, Task<AgentEngine>> createEngine,
        TextWriter output, TextWriter progress, CancellationToken ct = default)
    {
        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var requestCt = linked.Token;
        try
        {
            var request = BatchRequest.Parse(args);
            timeout.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds));
            requestCt.ThrowIfCancellationRequested();
            if (!Directory.Exists(request.Workspace)) throw new ArgumentException("Workspace does not exist: " + request.Workspace);
            var prompt = await File.ReadAllTextAsync(request.PromptFile, requestCt);
            if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("The prompt file is empty.");
            await progress.WriteLineAsync($"RalfAI {AppVersion.Current}: preparing batch request.");
            var engine = await createEngine(request, requestCt);
            requestCt.ThrowIfCancellationRequested();
            var log = TextWriter.Synchronized(progress);
            void OnProgress(TurnProgress p) => log.WriteLine($"[{p.Elapsed.TotalSeconds:F1}s] {p.Phase}: {p.Message}");
            void OnStart(ToolCallStart t) => log.WriteLine("Tool started: " + t.Name);
            void OnDone(ToolCallResult t) => log.WriteLine("Tool completed: " + t.Name);
            engine.Progress += OnProgress;
            engine.ToolCallStarted += OnStart;
            engine.ToolCallCompleted += OnDone;
            try
            {
                var result = await engine.SendAsync(prompt, requestCt);
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    version = AppVersion.Current, success = result.Error is null,
                    answer = result.FinalText, error = result.Error,
                    durationSeconds = result.Duration?.TotalSeconds, usage = result.Usage,
                    costHistoryPath = engine.CostHistoryPath
                }));
                return result.Error is null ? 0 : 1;
            }
            finally
            {
                engine.Progress -= OnProgress;
                engine.ToolCallStarted -= OnStart;
                engine.ToolCallCompleted -= OnDone;
            }
        }
        catch (OperationCanceledException)
        {
            var timedOut = timeout.IsCancellationRequested && !ct.IsCancellationRequested;
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                version = AppVersion.Current, success = false,
                status = timedOut ? "timeout" : "cancelled",
                error = timedOut ? "Request timeout exceeded. Partial work or API charges may still exist." : "Request cancelled. Partial work or API charges may still exist."
            }));
            return timedOut ? 124 : 130;
        }
        catch (Exception ex)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            return ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException ? 2 : 1;
        }
    }
}
