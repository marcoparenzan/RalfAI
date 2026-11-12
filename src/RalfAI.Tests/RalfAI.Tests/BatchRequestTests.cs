using System.Text.Json;
using Xunit;

namespace RalfAI.Tests;

public sealed class BatchRequestTests
{
    [Fact]
    public void VersionBelongsToRalfAssemblyNotTheTestHost()
    {
        var expected = typeof(AppVersion).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
        Assert.Equal(expected, AppVersion.Current);
    }

    [Fact]
    public void ParseRequiresConsentAndExplicitWorkspace()
    {
        Assert.Throws<ArgumentException>(() => BatchRequest.Parse([".", "--prompt-file", "p.txt"]));
        Assert.Throws<ArgumentException>(() => BatchRequest.Parse(["--prompt-file", "p.txt", "--allow-api"]));
        var result = BatchRequest.Parse([".", "--prompt-file", "p.txt", "--allow-api", "--context", "markdown"]);
        Assert.Equal(Path.GetFullPath("."), result.Workspace);
        Assert.Equal("markdown", result.Context);
    }

    [Fact]
    public void ParseRejectsMissingValuesAndUnexpectedFlags()
    {
        Assert.Throws<ArgumentException>(() => BatchRequest.Parse([".", "--prompt-file", "--allow-api"]));
        Assert.Throws<ArgumentException>(() => BatchRequest.Parse([".", "--prompt-file", "p.txt", "--allow-api", "--oops"]));
    }

    [Fact]
    public async Task WithoutConsentFactoryIsNeverCalled()
    {
        var output = new StringWriter();
        var code = await BatchRequestRunner.RunAsync([".", "--prompt-file", "p.txt"],
            (_, _) => throw new InvalidOperationException("Must not call provider"), output, new StringWriter());
        Assert.Equal(2, code);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Contains("--allow-api", json.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SendsPromptAndReturnsJsonUsageAndPersistentHistory()
    {
        var client = ScriptedChatClient.Of(_ => [ScriptedChatClient.Text("Done"), ScriptedChatClient.Usage(100, 20)]);
        using var harness = await EngineHarness.CreateAsync(client);
        var prompt = harness.PathOf("prompt.txt");
        await File.WriteAllTextAsync(prompt, "Describe sample.png");
        var output = new StringWriter();
        var progress = new StringWriter();
        var code = await BatchRequestRunner.RunAsync([harness.Folder, "--prompt-file", prompt, "--allow-api"],
            (_, _) => Task.FromResult(harness.Engine), output, progress);
        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Done", json.RootElement.GetProperty("answer").GetString());
        Assert.Equal(100, json.RootElement.GetProperty("usage").GetProperty("InputTokens").GetInt64());
        Assert.True(File.Exists(json.RootElement.GetProperty("costHistoryPath").GetString()));
        Assert.Contains("preparing batch request", progress.ToString());
        Assert.Single(client.Calls);
    }

    [Fact]
    public async Task BatchInvokesRealImageToolAndWritesSkiaOutput()
    {
        var client = ScriptedChatClient.Of(call => call.Index == 0
            ? [ScriptedChatClient.ToolCalls(("Image_Resize", new Dictionary<string, object?>
                { ["relativePath"] = "sample.png", ["outputPath"] = "output/resized.png", ["width"] = 32, ["height"] = 0, ["keepAspectRatio"] = true }))]
            : [ScriptedChatClient.Text("Resized"), ScriptedChatClient.Usage(80, 10)]);
        using var harness = await EngineHarness.CreateAsync(client);
        using (var bitmap = new SkiaSharp.SKBitmap(64, 40))
        {
            bitmap.Erase(SkiaSharp.SKColors.CornflowerBlue);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(harness.PathOf("sample.png"), png.ToArray());
        }
        var promptPath = harness.PathOf("prompt.txt");
        await File.WriteAllTextAsync(promptPath, "Resize sample.png to width 32.");
        var output = new StringWriter();
        var progress = new StringWriter();
        var exitCode = await BatchRequestRunner.RunAsync([harness.Folder, "--prompt-file", promptPath, "--allow-api"],
            (_, _) => Task.FromResult(harness.Engine), output, progress);
        Assert.Equal(0, exitCode);
        using var result = SkiaSharp.SKBitmap.Decode(harness.PathOf("output/resized.png"));
        Assert.NotNull(result);
        Assert.Equal(32, result.Width);
        Assert.Equal(20, result.Height);
        Assert.Contains("Tool started: Image.Resize", progress.ToString());
        Assert.Contains("Tool completed: Image.Resize", progress.ToString());
        Assert.Equal(2, client.Calls.Count);
        Assert.Contains(ScriptedChatClient.ToolResults(client.Calls[1]), text => text.Contains("32x20"));
        using var json = JsonDocument.Parse(output.ToString());
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        Assert.True(File.Exists(json.RootElement.GetProperty("costHistoryPath").GetString()));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("86401")]
    [InlineData("abc")]
    public void InvalidTimeoutIsRejected(string value)
        => Assert.Throws<ArgumentException>(() => BatchRequest.Parse([".", "--prompt-file", "p.txt", "--allow-api", "--timeout-seconds", value]));

    [Fact]
    public void TimeoutHasDefaultAndCanBeConfigured()
    {
        Assert.Equal(300, BatchRequest.Parse([".", "--prompt-file", "p.txt", "--allow-api"]).TimeoutSeconds);
        Assert.Equal(15, BatchRequest.Parse([".", "--prompt-file", "p.txt", "--allow-api", "--timeout-seconds", "15"]).TimeoutSeconds);
    }

    [Fact]
    public async Task TimeoutCancelsStreamingAndReturns124()
    {
        static async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> Wait(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            yield return ScriptedChatClient.Text("Must not complete");
        }
        using var harness = await EngineHarness.CreateAsync(new ScriptedChatClient((_, token) => Wait(token)));
        var promptPath = harness.PathOf("prompt.txt");
        await File.WriteAllTextAsync(promptPath, "Wait");
        var output = new StringWriter();
        var code = await BatchRequestRunner.RunAsync([harness.Folder, "--prompt-file", promptPath, "--allow-api", "--timeout-seconds", "1"],
            (_, _) => Task.FromResult(harness.Engine), output, new StringWriter());
        Assert.Equal(124, code);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal("timeout", json.RootElement.GetProperty("status").GetString());
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Single(harness.Client.Calls);
    }

    [Fact]
    public async Task CallerCancellationReturns130WithoutCreatingEngine()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var output = new StringWriter();
        var code = await BatchRequestRunner.RunAsync([".", "--prompt-file", "p.txt", "--allow-api"],
            (_, _) => throw new InvalidOperationException("Must not create engine"), output, new StringWriter(), cancelled.Token);
        Assert.Equal(130, code);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal("cancelled", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task EmptyPromptDoesNotCreateEngine()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var prompt = Path.Combine(folder, "empty.txt");
            await File.WriteAllTextAsync(prompt, " ");
            Assert.Equal(2, await BatchRequestRunner.RunAsync([folder, "--prompt-file", prompt, "--allow-api"],
                (_, _) => throw new InvalidOperationException("Must not call provider"), new StringWriter(), new StringWriter()));
        }
        finally { Directory.Delete(folder, true); }
    }
}
