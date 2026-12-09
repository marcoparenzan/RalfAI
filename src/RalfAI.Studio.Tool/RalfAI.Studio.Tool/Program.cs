using System.Diagnostics;
using System.Reflection;

// ralfs: starts the RalfAI Studio window that ships next to this program (in "studio") and returns at once, so the terminal is free.
// A second `ralfs <folder>` is handled by the window itself: it hands the folder to the window already open and ends.
var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

if (args.Any(a => a is "--version" or "-v"))
{
    Console.WriteLine($"RalfAI Studio {version}");
    return 0;
}

if (args.Any(a => a is "--help" or "-h" or "-?"))
{
    Console.WriteLine($"RalfAI Studio {version}");
    Console.WriteLine("Usage: ralfs [folder] [--config <file or folder>]");
    Console.WriteLine("  folder    open it as a tab (in the window already open, if there is one)");
    Console.WriteLine("  (none)    reopen the sessions that were open at the last close");
    return 0;
}

var exe = Path.Combine(AppContext.BaseDirectory, "studio", "RalfAI.Studio.exe");
if (!File.Exists(exe))
{
    Console.Error.WriteLine($"RalfAI Studio is not where it should be: {exe}");
    Console.Error.WriteLine("Reinstall the tool (ops\\install-studio-tool.ps1).");
    return 1;
}

var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory };
foreach (var arg in args) start.ArgumentList.Add(arg);
try
{
    Process.Start(start)?.Dispose();
    return 0;
}
catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
{
    Console.Error.WriteLine($"Could not start RalfAI Studio: {ex.Message}");
    return 1;
}
