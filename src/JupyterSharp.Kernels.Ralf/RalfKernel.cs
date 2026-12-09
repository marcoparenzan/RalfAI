using System.Text.RegularExpressions;
using JupyterSharp.Kernels.Abstractions;
using Markdig;
using RalfAI;

namespace JupyterSharp.Kernels.Ralf;

/// <summary>
/// Runs "ralf" cells by forwarding the cell's text as a prompt to a RalfAI <see cref="AgentEngine"/>,
/// built lazily (and reused for the rest of the session) around a <see cref="JupyterSharpNotebookContext"/>
/// so the agent can act on the notebook's other cells. The agent works in the folder of the notebook.
/// Uses the same configuration as RalfAI's own CLI (<see cref="RalfAIConfig"/>): <c>RALFAI_CONFIG_PATH</c>
/// or an <c>appsettings.json</c> next to the host.
/// </summary>
public sealed partial class RalfKernel(INotebookHost notebook) : IKernel
{
    public string Id => "ralf";

    private AgentEngine? _agent;

    // Raw HTML in an answer stays text: it is the model's, and the notebook renders what the cell writes.
    private static readonly MarkdownPipeline Markup = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();

    public async Task ExecuteAsync(string code, IKernelOutputSink sink, CancellationToken cancellationToken)
    {
        // The VS Code extension starts the host in the folder of the notebook.
        var folder = Directory.GetCurrentDirectory();
        AgentEngine agent;
        try
        {
            agent = _agent ??= await AgentEngine.CreateAsync(
                RalfAIConfig.Load(),
                targetFolder: folder,
                contextKey: "jupytersharp",
                context: new JupyterSharpNotebookContext(notebook),
                ct: cancellationToken);
        }
        catch (Exception ex)
        {
            sink.WriteError(
                $"Could not start Ralf: {ex.Message}",
                "Set RALFAI_CONFIG_PATH to an existing RalfAI config.json, or place an " +
                "appsettings.json next to the JupyterSharp host with the same AIProvider/OpenAI|Anthropic|" +
                "AzureAIFoundry settings RalfAI's own CLI uses.");
            return;
        }

        void OnProgress(TurnProgress p) => sink.WriteText($"… {p.Message}\n");
        void OnNotice(AgentNotice n) => sink.WriteText($"[{n.Level}] {n.Message}\n");
        void OnToolStart(ToolCallStart t) => sink.WriteText($"→ {t.Name}({t.ArgsPreview})\n");
        void OnToolDone(ToolCallResult t)
        {
            sink.WriteText($"← {t.Name}: {Truncate(t.Result)}\n");
            ShowPicture(t, folder, sink);
        }

        agent.Progress += OnProgress;
        agent.Notice += OnNotice;
        agent.ToolCallStarted += OnToolStart;
        agent.ToolCallCompleted += OnToolDone;
        try
        {
            var result = await agent.SendAsync(code, cancellationToken);
            if (result.Error is not null)
            {
                sink.WriteError(result.Error);
                return;
            }

            sink.WriteHtml(Markdown.ToHtml(result.FinalText ?? "_(no final answer)_", Markup));
        }
        finally
        {
            agent.Progress -= OnProgress;
            agent.Notice -= OnNotice;
            agent.ToolCallStarted -= OnToolStart;
            agent.ToolCallCompleted -= OnToolDone;
        }
    }

    /// <summary>A generated picture is part of the cell's output, so that it is saved with the notebook.</summary>
    private static void ShowPicture(ToolCallResult call, string folder, IKernelOutputSink sink)
    {
        if (Written().Match(call.Result) is not { Success: true } match) return;
        var relative = match.Groups["path"].Value;
        var full = Path.GetFullPath(Path.Combine(folder, relative));
        if (!full.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var jpeg = Path.GetExtension(full).Equals(".png", StringComparison.OrdinalIgnoreCase) is false;
            sink.WriteImage(jpeg ? "image/jpeg" : "image/png", File.ReadAllBytes(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sink.WriteText($"(the picture {relative} could not be shown: {ex.Message})\n");
        }
    }

    // The answer of Image.GenerateAI when it has written a file.
    [GeneratedRegex(@"^OK — generated and written (?<path>.+?\.(png|jpe?g)) \(", RegexOptions.IgnoreCase)]
    private static partial Regex Written();

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200] + "…";
}
