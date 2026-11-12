namespace RalfAI.NotebookCheck;

public sealed record CheckOptions(string NotebookPath, string? ReportPath, bool Help)
{
    public const string Usage = "Usage: dotnet run --project src/RalfAI.NotebookCheck/RalfAI.NotebookCheck -- [notebook.ipynb] [--report gallery.html] [--help]\nOr: dotnet run --project src/RalfAI.NotebookCheck/RalfAI.NotebookCheck -- --tool <trusted-ralf-executable-path>";

    public static CheckOptions Parse(string[] args)
    {
        string? notebook = null, report = null;
        var help = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help" or "-h": help = true; break;
                case "--report":
                    if (report is not null || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException("--report requires one output HTML path.");
                    report = Path.GetFullPath(args[i]);
                    if (!Path.GetExtension(report).Equals(".html", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("The report path must end in .html.");
                    break;
                default:
                    if (args[i].StartsWith('-') || notebook is not null)
                        throw new ArgumentException("Unknown or duplicate argument: " + args[i]);
                    notebook = args[i];
                    break;
            }
        }
        return new(Path.GetFullPath(notebook ?? "src/notebooks/ralf-images.ipynb"), report, help);
    }
}
