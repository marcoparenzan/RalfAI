using System.Text.Json;
using Xunit;

namespace RalfAI.Tests;

public class ImageNotebookTests
{
    [Fact]
    public void NotebookHasCSharpKernelAndAllImageTools()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "notebooks", "ralf-images.ipynb")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var text = File.ReadAllText(Path.Combine(directory.FullName, "src", "notebooks", "ralf-images.ipynb"));
        Assert.Contains("SkiaSharp, 4.154.0", text);
        Assert.Contains("SkiaSharp.NativeAssets.Linux.NoDependencies, 4.154.0", text);
        Assert.DoesNotContain("SixLabors", text);
        Assert.DoesNotContain("ImageSharp", text);
        var verifier = File.ReadAllText(Path.Combine(directory.FullName, "src", "RalfAI.NotebookCheck", "RalfAI.NotebookCheck", "Program.cs"));
        Assert.Contains("Include=\"SkiaSharp\" Version=\"4.154.0\"", verifier);
        Assert.Contains("Include=\"SkiaSharp.NativeAssets.Linux.NoDependencies\" Version=\"4.154.0\"", verifier);
        Assert.DoesNotContain("ImageSharp", verifier);
        Assert.Contains("\"validation\"", verifier);
        Assert.DoesNotContain("3.1.12", text);
        using var notebook = JsonDocument.Parse(text);
        var root = notebook.RootElement;
        Assert.Equal(4, root.GetProperty("nbformat").GetInt32());
        Assert.Equal(".net-csharp", root.GetProperty("metadata").GetProperty("kernelspec").GetProperty("name").GetString());
        var ids = new HashSet<string>();
        foreach (var cell in root.GetProperty("cells").EnumerateArray())
        {
            Assert.True(ids.Add(cell.GetProperty("id").GetString()!));
            Assert.Equal(JsonValueKind.Array, cell.GetProperty("source").ValueKind);
            if (cell.GetProperty("cell_type").GetString() == "code")
            {
                Assert.Equal(JsonValueKind.Null, cell.GetProperty("execution_count").ValueKind);
                Assert.Empty(cell.GetProperty("outputs").EnumerateArray());
            }
        }
        var launch = root.GetProperty("cells").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "ralf-launch");
        var launchCode = string.Concat(launch.GetProperty("source").EnumerateArray().Select(s => s.GetString()));
        Assert.Contains("start.Arguments = $\"/c start \\\"Ralf immagini\\\" ralf \\\"{workspace}\\\"\";", launchCode);
        Assert.DoesNotContain("\\\\\\\"", launchCode);
        foreach (var id in new[] { "package", "fixture", "info", "resize", "crop", "rotate", "flip", "gray", "format", "pipeline", "validation", "comparison", "costs" })
            Assert.Contains(id, ids);
        var batch = root.GetProperty("cells").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "ralf-batch");
        var batchCode = string.Concat(batch.GetProperty("source").EnumerateArray().Select(s => s.GetString()));
        Assert.Contains("var enableRalfApi = false", batchCode);
        Assert.Contains("--prompt-file", batchCode);
        Assert.Contains("--allow-api", batchCode);
        Assert.Contains("--timeout-seconds", batchCode);
        Assert.Contains("ralfExecutable", batchCode);
        Assert.Contains("Kill(entireProcessTree: true)", batchCode);
        Assert.Contains("ReadLineAsync(watchdog.Token)", batchCode);
        Assert.Contains("cells[\"ralf-batch\"]", verifier);
        Assert.Contains("_ = (Func<Task>)CompileRalfCellSyntaxOnlyAsync", verifier);
        Assert.DoesNotContain("await CompileRalfCellSyntaxOnlyAsync()", verifier);
        foreach (var tool in new[] { "GetInfo", "Resize", "Crop", "Rotate", "Flip", "Grayscale", "ConvertFormat", "View", "GenerateAI" })
            Assert.Contains("Image_" + tool, text);
    }
}
