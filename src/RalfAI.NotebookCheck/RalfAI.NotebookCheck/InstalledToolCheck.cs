using System.Diagnostics;
using System.Text.Json;

namespace RalfAI.NotebookCheck;

public sealed record SmokeCommandResult(int ExitCode, string Output, string Error);

/// <summary>Checks a trusted Ralf executable using requests that are rejected before engine/provider creation.</summary>
public static class InstalledToolCheck
{
    public static async Task<int> RunAsync(string executable, TextWriter output)
    {
        var fullPath = Path.GetFullPath(executable);
        if (!File.Exists(fullPath)) { await output.WriteLineAsync("Tool executable not found: " + fullPath); return 2; }
        var sandbox = Path.Combine(Path.GetTempPath(), "ralf-tool-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            var prompt = Path.Combine(sandbox, "prompt.txt");
            await File.WriteAllTextAsync(prompt, "Smoke test: must never reach the provider.");
            async Task<SmokeCommandResult> Execute(string[] args, CancellationToken ct)
            {
                var start = new ProcessStartInfo(fullPath)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = sandbox
                };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start tool.");
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                try { await process.WaitForExitAsync(deadline.Token); }
                finally
                {
                    if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
                }
                return new(process.ExitCode, await stdout, await stderr);
            }
            await VerifyAsync(Execute, sandbox, prompt, output);
            if (Directory.Exists(Path.Combine(sandbox, ".ralfai")))
                throw new InvalidOperationException("Unexpected .ralfai state: invalid requests should not create an agent session.");
            await output.WriteLineAsync("Installed tool smoke checks passed. No valid AI request was submitted.");
            return 0;
        }
        catch (Exception ex)
        {
            await output.WriteLineAsync("Tool smoke check failed: " + ex.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(sandbox, recursive: true); }
            catch (IOException ex) { await output.WriteLineAsync("Temporary directory retained: " + sandbox + ": " + ex.Message); }
        }
    }

    public static async Task VerifyAsync(Func<string[], CancellationToken, Task<SmokeCommandResult>> execute,
        string workspace, string prompt, TextWriter output, CancellationToken ct = default)
    {
        var versionResult = await execute(["--version"], ct);
        var text = versionResult.Output.Trim();
        if (versionResult.ExitCode != 0 || !text.StartsWith("RalfAI ", StringComparison.Ordinal)
            || !Version.TryParse(text[7..], out var version) || version < new Version(1, 20, 2))
            throw new InvalidOperationException("Expected RalfAI >= 1.20.2. Refusing further checks on an older or unknown executable: " + text);
        await output.WriteLineAsync("Version verified: " + text);
        await ExpectRejected([workspace, "--prompt-file", prompt], "--allow-api");
        await ExpectRejected([workspace, "--prompt-file", prompt, "--allow-api", "--timeout-seconds", "0"], "--timeout-seconds");

        async Task ExpectRejected(string[] args, string expectedError)
        {
            var result = await execute(args, ct);
            using var json = JsonDocument.Parse(result.Output);
            var root = json.RootElement;
            if (result.ExitCode != 2 || root.GetProperty("success").GetBoolean()
                || root.GetProperty("error").GetString()?.Contains(expectedError, StringComparison.Ordinal) != true)
                throw new InvalidOperationException("Invalid input was not rejected correctly: " + result.Output + result.Error);
            await output.WriteLineAsync("Rejection verified: " + expectedError);
        }
    }
}
