using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using RalfAI.NotebookCheck;
using Xunit;

namespace RalfAI.Tests;

public sealed class NotebookReadbackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotebookComparesSyntheticOutputsAndReportsPartialCosts(bool mismatch)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "notebooks", "ralf-images.ipynb"))) root = root.Parent;
        Assert.NotNull(root);
        var notebook = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root.FullName, "src", "notebooks", "ralf-images.ipynb")))!;
        var validation = notebook["cells"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == "validation")!;
        var code = string.Concat(validation["source"]!.AsArray().Select(s => s!.GetValue<string>()));
        // Synthetic test fixtures, not files produced by an AI provider. Confined to the checker's scratch workspace.
        code += """

            foreach (var path in Directory.EnumerateFiles(FilePath("output"), "csharp-*"))
                File.Copy(path, FilePath("output/" + Path.GetFileName(path).Replace("csharp-", "ralf-")), true);
            Directory.CreateDirectory(FilePath(".ralfai"));
            File.WriteAllText(FilePath(".ralfai/cost-history.jsonl"),
                "{\"Timestamp\":\"2026-01-01T00:00:00Z\",\"Provider\":\"synthetic\",\"ModelId\":\"test\",\"InputTokens\":100,\"OutputTokens\":10,\"EstimatedCostUsd\":0.0004}\n" +
                "{\"Timestamp\":\"2026-01-01T00:01:00Z\",\"Provider\":\"synthetic\",\"ModelId\":\"test\",\"InputTokens\":null,\"OutputTokens\":null,\"EstimatedCostUsd\":null}\n" +
                "not-json\n");
            """;
        if (mismatch) code += "\nFile.Copy(FilePath(\"output/csharp-crop.png\"), FilePath(\"output/ralf-resize.png\"), true);\n";
        validation["source"] = new JsonArray(JsonValue.Create(code));
        var folder = Path.Combine(Path.GetTempPath(), "ralf-readback-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "test.ipynb");
            await File.WriteAllTextAsync(file, notebook.ToJsonString());
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "exec", "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "RalfAI.Tests.runtimeconfig.json"), typeof(CheckOptions).Assembly.Location, file })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
            var text = await stdout + await stderr;
            Assert.True(mismatch ? process.ExitCode != 0 : process.ExitCode == 0, text);
            if (mismatch)
                Assert.Contains("DIFFERENZA: ralf-resize.png", text);
            else
            {
                Assert.Contains("Confrontati: 10; mancanti: 0; differenti: 0", text);
                Assert.Contains("Turni validi: 2; con costo: 1; senza costo: 1; righe non leggibili: 1", text);
                Assert.Contains("turni con token incompleti: 1", text);
                Assert.Contains("USD 0.000400", text);
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
