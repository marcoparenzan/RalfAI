using System.Diagnostics;
using System.Text.Json;
using RalfAI.NotebookCheck;

// Separate smoke mode: it never executes notebook cells. Requires a trusted executable path.
if (args.Length == 2 && args[0] == "--tool")
    return await InstalledToolCheck.RunAsync(args[1], Console.Out);

CheckOptions options;
try { options = CheckOptions.Parse(args); }
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(CheckOptions.Usage);
    return 2;
}
if (options.Help) { Console.WriteLine(CheckOptions.Usage); return 0; }
if (options.ReportPath is not null && File.Exists(options.ReportPath))
{
    Console.Error.WriteLine("Report already exists. Choose a new path or remove the existing file.");
    return 2;
}
// Only the known local demonstration cells are executed. CLI and paid AI cells are never run.
var notebookPath = options.NotebookPath;
using var notebook = JsonDocument.Parse(await File.ReadAllTextAsync(notebookPath));
string[] localCells = ["package", "fixture", "info", "resize", "crop", "rotate", "flip", "gray", "format", "pipeline", "validation", "comparison", "costs"];
var cells = notebook.RootElement.GetProperty("cells").EnumerateArray()
    .ToDictionary(c => c.GetProperty("id").GetString()!, c => string.Concat(c.GetProperty("source").EnumerateArray().Select(s => s.GetString())));
var scratch = Path.Combine(Path.GetTempPath(), "ralf-notebook-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
try
{
    var imports = string.Join('\n', cells["package"].Split('\n').Where(l => l.StartsWith("using ") && !l.Contains("Microsoft.DotNet.Interactive")));
    var source = imports + "\nvoid display(object? value) => Console.WriteLine(value);\n";
    foreach (var id in localCells.Skip(1))
    {
        if (!cells.TryGetValue(id, out var code)) throw new InvalidDataException($"Missing cell: {id}");
        if (id == "fixture")
            code = code.Replace("Path.Combine(Path.GetTempPath(), \"ralf-image-notebook\")", "Path.Combine(AppContext.BaseDirectory, \"images\")");
        source += $"\nConsole.WriteLine(\"Executing {id}\");\n" + code + "\n";
    }
    // Compile the opt-in batch cell inside a local function that is NEVER invoked.
    // Its syntax is checked even if the notebook's consent flag was changed by the user.
    source += "\nasync Task CompileRalfCellSyntaxOnlyAsync()\n{\n" + cells["ralf-batch"]
        + "\n}\n_ = (Func<Task>)CompileRalfCellSyntaxOnlyAsync;\n";
    source += "\nConsole.WriteLine(\"All local notebook cells passed. Ralf batch cell compiled only, never invoked. No AI requests sent.\");\nrecord HtmlString(string Html) { public override string ToString() => \"[Image preview generated]\"; }\n";
    await File.WriteAllTextAsync(Path.Combine(scratch, "Program.cs"), source);
    await File.WriteAllTextAsync(Path.Combine(scratch, "Check.csproj"), """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
          <ItemGroup>
            <PackageReference Include="SkiaSharp" Version="4.154.0" />
            <PackageReference Include="SkiaSharp.NativeAssets.Linux.NoDependencies" Version="4.154.0" />
          </ItemGroup>
        </Project>
        """);
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
    start.ArgumentList.Add("run");
    start.ArgumentList.Add("--project");
    start.ArgumentList.Add(Path.Combine(scratch, "Check.csproj"));
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
    await process.WaitForExitAsync();
    if (process.ExitCode == 0 && options.ReportPath is not null)
    {
        var imageFolder = Path.Combine(scratch, "bin", "Debug", "net11.0", "images");
        var images = Directory.EnumerateFiles(imageFolder, "*", SearchOption.AllDirectories)
            .Select(path => new GalleryImage(Path.GetRelativePath(imageFolder, path).Replace('\\', '/'), File.ReadAllBytes(path)));
        var html = ImageGallery.Render(images);
        Directory.CreateDirectory(Path.GetDirectoryName(options.ReportPath)!);
        await using var report = new FileStream(options.ReportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using var writer = new StreamWriter(report, System.Text.Encoding.UTF8);
        await writer.WriteAsync(html);
        Console.WriteLine("Offline gallery saved: " + options.ReportPath);
    }
    return process.ExitCode;
}
finally
{
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException ex) { Console.Error.WriteLine($"Temporary directory retained: {scratch}: {ex.Message}"); }
    catch (UnauthorizedAccessException ex) { Console.Error.WriteLine($"Temporary directory retained: {scratch}: {ex.Message}"); }
}
