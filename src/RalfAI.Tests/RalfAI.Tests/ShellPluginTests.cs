using System.Diagnostics;
using RalfAI.Plugins;
using Xunit;

namespace RalfAI.Tests;

/// <summary>These run real shells: a test is skipped (not passed) on a machine that does not have the shell it needs.</summary>
public sealed class ShellPluginTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ralf-shell-").FullName;
    private static readonly ShellOptions Defaults = new(Enabled: true, ScrubEnvironment: false, DefaultTimeoutSeconds: 120, MaxTimeoutSeconds: 600, MaxOutputChars: 20_000);

    private ShellPlugin Plugin(ShellOptions? options = null) => new(_root, options ?? Defaults);

    private static string AnyPowerShell()
    {
        Assert.SkipUnless(ShellPlugin.IsAvailable("pwsh") || ShellPlugin.IsAvailable("powershell"), "no PowerShell on this machine");
        return ShellPlugin.IsAvailable("pwsh") ? "pwsh" : "powershell";
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    public async Task PowerShellReturnsOutputAndKeepsUnicodeAndQuotes(string shell)
    {
        Assert.SkipUnless(ShellPlugin.IsAvailable(shell), $"{shell} is not installed");

        var result = await Plugin().Run("""Write-Output "x $(1+1) y: it's è ✓" """, shell);

        Assert.Contains($"Shell: {shell}", result);
        Assert.Contains("Exit code: 0", result);
        Assert.Contains("x 2 y: it's è ✓", result);
    }

    [Fact]
    public async Task PowerShellExitCodeFollowsTheOutcome()
    {
        var shell = AnyPowerShell();

        Assert.Contains("Exit code: 3", await Plugin().Run("exit 3", shell));
        var error = await Plugin().Run("Write-Error 'boom'", shell);
        Assert.Contains("Exit code: 1", error);
        Assert.Contains("boom", error);
        Assert.Contains("Exit code: 0", await Plugin().Run("Get-Date | Out-Null", shell));
        if (OperatingSystem.IsWindows()) Assert.Contains("Exit code: 5", await Plugin().Run("cmd /c exit 5", shell));
    }

    [Fact]
    public async Task CmdRunsAnOneLinerAndReportsItsExitCode()
    {
        Assert.SkipUnless(ShellPlugin.IsAvailable("cmd"), "cmd is Windows only");

        var ok = await Plugin().Run("echo hello  world", "cmd");
        var failed = await Plugin().Run("exit /b 7", "cmd");

        Assert.Contains("Exit code: 0", ok);
        Assert.Contains("hello  world", ok);
        Assert.Contains("Exit code: 7", failed);
    }

    [Fact]
    public async Task BashRunsAScriptAndReportsItsExitCode()
    {
        Assert.SkipUnless(ShellPlugin.IsAvailable("bash"), "no bash on this machine");

        var result = await Plugin().Run("echo \"a b\"; echo err >&2; exit 2", "bash");

        Assert.Contains("Exit code: 2", result);
        Assert.Contains("a b", result);
        Assert.Contains("err", result);
    }

    [Fact]
    public async Task WslRunsLinuxCommandsInTheWorkingDirectory()
    {
        Assert.SkipUnless(WslHasADistribution(), "WSL is not installed or has no distribution");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));

        var result = await Plugin().Run("uname -s; pwd", "wsl", "sub");

        Assert.Contains("Exit code: 0", result);
        Assert.Contains("Linux", result);
        Assert.Contains("/sub", result);
    }

    [Fact]
    public async Task TheCommandGetsNoInputAndCannotHang()
    {
        var shell = AnyPowerShell();
        var watch = Stopwatch.StartNew();

        var result = await Plugin().Run("$x=[Console]::In.ReadToEnd(); \"len=$($x.Length)\"", shell);

        Assert.Contains("len=0", result);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task ATimeoutKillsTheProcessAndSaysSo()
    {
        var shell = AnyPowerShell();
        var watch = Stopwatch.StartNew();

        var result = await Plugin().Run("'before'; Start-Sleep -Seconds 60", shell, timeoutSeconds: 2);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40), $"took {watch.Elapsed}");
        Assert.Contains("TIMEOUT after 2s", result);
        Assert.Contains("before", result);
    }

    [Fact]
    public async Task InterruptingTheTurnKillsTheProcessAndThrows()
    {
        var shell = AnyPowerShell();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin().Run("Start-Sleep -Seconds 60", shell, cancellationToken: cancel.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task LongOutputKeepsTheStartAndTheEnd()
    {
        var shell = AnyPowerShell();
        var small = Defaults with { MaxOutputChars = 2_000 };

        var result = await Plugin(small).Run("1..5000 | ForEach-Object { \"line $_ xxxxxxxxxxxxxxxxxxxx\" }", shell);

        Assert.Contains("line 1 ", result);
        Assert.Contains("line 5000 ", result);
        Assert.Contains("characters omitted", result);
        Assert.True(result.Length < 6_000, $"result was {result.Length} characters");
    }

    [Fact]
    public async Task TheWorkingDirectoryIsInsideTheProject()
    {
        var shell = AnyPowerShell();
        Directory.CreateDirectory(Path.Combine(_root, "sub"));

        var inside = await Plugin().Run("(Get-Location).Path", shell, "sub");
        var outside = await Plugin().Run("Get-Date", shell, "..");
        var missing = await Plugin().Run("Get-Date", shell, "nope");

        Assert.Contains("sub", inside);
        Assert.StartsWith("Error: Path traversal blocked", outside);
        Assert.StartsWith("Error: the working directory does not exist", missing);
    }

    [Fact]
    public async Task SecretLookingVariablesAreRemovedOnlyWhenAsked()
    {
        var shell = AnyPowerShell();
        Environment.SetEnvironmentVariable("RALFTEST_API_KEY", "s3cret-value");
        Environment.SetEnvironmentVariable("RALFTEST_PLAIN", "visible-value");
        try
        {
            const string show = "\"[$env:RALFTEST_API_KEY][$env:RALFTEST_PLAIN]\"";
            var scrubbed = await Plugin(Defaults with { ScrubEnvironment = true }).Run(show, shell);
            var open = await Plugin().Run(show, shell);

            Assert.Contains("[][visible-value]", scrubbed);
            Assert.DoesNotContain("s3cret-value", scrubbed);
            Assert.Contains("[s3cret-value][visible-value]", open);
        }
        finally
        {
            Environment.SetEnvironmentVariable("RALFTEST_API_KEY", null);
            Environment.SetEnvironmentVariable("RALFTEST_PLAIN", null);
        }
    }

    [Fact]
    public async Task BadRequestsAreAnswersNotExceptions()
    {
        Assert.StartsWith("Error: the command is empty", await Plugin().Run("   "));
        Assert.StartsWith("Error: Unknown shell 'fish'", await Plugin().Run("echo", "fish"));
    }

    [Fact]
    public void ShellNamesAreCanonicalAndDescribedWithVisibleLineBreaks()
    {
        Assert.Equal("powershell", ShellPlugin.Canonical("  PowerShell "));
        Assert.Equal(ShellPlugin.Canonical("auto"), ShellPlugin.Canonical(""));
        Assert.Throws<ArgumentException>(() => ShellPlugin.Canonical("fish"));

        Assert.Equal("cmd dir", ShellPlugin.Describe("cmd", "dir"));
        Assert.Equal("bash a ⏎ b ⏎ c", ShellPlugin.Describe("bash", "a\nb\r\nc"));
        Assert.Equal("fish ls", ShellPlugin.Describe("fish", "ls"));   // the call will fail later; describing it must not throw
    }

    private static bool WslHasADistribution()
    {
        if (!ShellPlugin.IsAvailable("wsl")) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(ShellPlugin.Locate("wsl")!, "-l -q")
            { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.Unicode, CreateNoWindow = true })!;
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);
            return process.ExitCode == 0 && text.Replace("\0", "").Trim().Length > 0;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* a killed process may still hold the folder for a moment */ }
    }
}
