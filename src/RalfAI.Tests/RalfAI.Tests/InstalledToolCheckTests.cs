using System.Text.Json;
using RalfAI.NotebookCheck;
using Xunit;

namespace RalfAI.Tests;

public sealed class InstalledToolCheckTests
{
    [Fact]
    public async Task SmokeVerifiesVersionAndOnlySendsInvalidRequests()
    {
        var calls = new List<string[]>();
        Task<SmokeCommandResult> Execute(string[] args, CancellationToken _)
        {
            calls.Add(args);
            if (args.SequenceEqual(["--version"])) return Task.FromResult(new SmokeCommandResult(0, "RalfAI 1.20.2", ""));
            var message = args.Contains("--allow-api") ? "--timeout-seconds invalid" : "--allow-api required";
            return Task.FromResult(new SmokeCommandResult(2, JsonSerializer.Serialize(new { success = false, error = message }), ""));
        }
        var output = new StringWriter();
        await InstalledToolCheck.VerifyAsync(Execute, "workspace with spaces", "prompt with spaces.txt", output);
        Assert.Equal(3, calls.Count);
        Assert.DoesNotContain("--allow-api", calls[1]);
        Assert.Equal("0", calls[2][^1]);
        Assert.Contains("Rejection verified: --timeout-seconds", output.ToString());
    }

    [Theory]
    [InlineData("RalfAI 1.20.1")]
    [InlineData("unknown")]
    public async Task OldOrUnknownToolStopsBeforeAnyPrompt(string version)
    {
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => InstalledToolCheck.VerifyAsync((_, _) =>
        {
            calls++;
            return Task.FromResult(new SmokeCommandResult(0, version, ""));
        }, "workspace", "prompt.txt", new StringWriter()));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task IncorrectRejectionFailsCheck()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => InstalledToolCheck.VerifyAsync((args, _) =>
            Task.FromResult(args[0] == "--version"
                ? new SmokeCommandResult(0, "RalfAI 1.20.2", "")
                : new SmokeCommandResult(0, "{\"success\":true,\"error\":null}", "")),
            "workspace", "prompt.txt", new StringWriter()));
    }
}
