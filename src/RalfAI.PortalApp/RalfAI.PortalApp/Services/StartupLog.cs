using System.Text;
namespace RalfAI.PortalApp.Services;

/// <summary>
/// A log that works before the host exists and keeps working when the process dies: every line goes to the console and,
/// synchronously, to <c>portal.log</c> in every registered folder (see <see cref="Init"/> / <see cref="AddSink"/>).
/// Deployed to Azure the console is not always visible, so the same lines are also written to <c>$HOME/LogFiles</c>
/// (browsable from Kudu) and to <c>&lt;Portal:Home&gt;/logs</c>. The file is rotated at 1 MB (<c>portal.log.1</c>).
/// It never contains secrets: callers describe values, they do not print them.
/// </summary>
public static class StartupLog
{
    public const string FileName = "portal.log";
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly List<string> Files = [];

    /// <summary>The log files currently written.</summary>
    public static IReadOnlyList<string> Sinks { get { lock (Gate) return [.. Files]; } }

    /// <summary>
    /// Registers the first folders that can be written: <c>Portal__LogPath</c> if set, <c>$HOME/LogFiles</c> if it exists (Azure
    /// creates it), and, only when nothing else works, a folder in the system temp path.
    /// </summary>
    public static void Init()
    {
        AddSink(Environment.GetEnvironmentVariable("Portal__LogPath"));
        var azureHome = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(azureHome) && Directory.Exists(Path.Combine(azureHome, "LogFiles")))
            AddSink(Path.Combine(azureHome, "LogFiles"));
        if (Sinks.Count == 0) AddSink(Path.Combine(Path.GetTempPath(), "ralfai-portal"));
    }

    /// <summary>Adds a folder to write to. False (silently) when it cannot be created or written.</summary>
    public static bool AddSink(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        try
        {
            var file = Path.Combine(Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder.Trim().Trim('"'))), FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, "");
            lock (Gate) { if (!Files.Contains(file)) Files.Add(file); }
            return true;
        }
        catch { return false; }
    }

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Fatal(string message, Exception? ex = null) => Write("FTL", message, ex);

    public static void Write(string level, string message, Exception? ex = null, bool console = true)
    {
        var line = new StringBuilder().Append($"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z [{level}] {message}");
        if (ex is not null) line.AppendLine().Append(ex);
        var text = line.ToString();
        lock (Gate)
        {
            if (console)
            {
                try { (level is "FTL" or "ERR" ? Console.Error : Console.Out).WriteLine(text); } catch { /* no console */ }
            }
            foreach (var file in Files)
            {
                try
                {
                    if (new FileInfo(file) is { Exists: true } info && info.Length > MaxBytes) File.Move(file, file + ".1", true);
                    File.AppendAllText(file, text + Environment.NewLine);
                }
                catch { /* a full or read-only disk must not take the app down */ }
            }
        }
    }
}

/// <summary>Sends the application's <c>ILogger</c> output (at the configured levels) to the <see cref="StartupLog"/> files.</summary>
public sealed class StartupLogProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Sink(categoryName);
    public void Dispose() { }

    private sealed class Sink(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var level = logLevel switch { LogLevel.Trace => "TRC", LogLevel.Debug => "DBG", LogLevel.Information => "INF", LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "FTL" };
            StartupLog.Write(level, $"{category}: {formatter(state, exception)}", exception, console: false); // the console already has its own provider
        }
    }
}
