using System.IO.Pipes;
using System.Text;

namespace RalfAI.Studio.Services;

/// <summary>
/// One Studio window per user session. The first process holds a named mutex and listens on a named pipe; a later one finds the
/// mutex taken, sends its folder through the pipe and exits, and the first one opens a tab for it. This runs before any window
/// exists, needs no window handle, and the pipe is limited to the current user.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 8 * 1024;

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    /// <summary>Takes the right to be the window of this user session, or returns null when another process already has it.</summary>
    /// <param name="name">Makes the mutex and the pipe; tests pass their own so they do not meet a real window.</param>
    public static SingleInstance? TryAcquire(string name = "RalfAI.Studio")
    {
        var mutex = new Mutex(initiallyOwned: true, $@"Local\{name}", out var createdNew);
        if (createdNew) return new SingleInstance(mutex, $"{name}.{Environment.UserName}");
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// Tells the running window to open <paramref name="folder"/> (null: only to come forward). Waits a little for a window that is
    /// still starting. Returns false when nobody answered, so the caller can say so instead of silently doing nothing.
    /// </summary>
    public static async Task<bool> SendAsync(string? folder, string name = "RalfAI.Studio", TimeSpan? wait = null)
    {
        var deadline = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(8));
        var pipeName = $"{name}.{Environment.UserName}";
        var bytes = Encoding.UTF8.GetBytes(folder ?? "");
        while (true)
        {
            try
            {
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(500);
                await client.WriteAsync(bytes);
                await client.FlushAsync();
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(150);
            }
        }
    }

    /// <summary>Starts listening; <paramref name="onRequest"/> gets the folder another process asked for ("" = just come forward). It runs on a pool thread.</summary>
    public void Listen(Action<string> onRequest)
    {
        if (_listener is not null) throw new InvalidOperationException("Already listening.");
        // The pipe exists before this returns, so a second process that starts now finds it.
        var first = NewServer();
        _listener = Task.Run(() => LoopAsync(first, onRequest));
    }

    private NamedPipeServerStream NewServer()
        => new(_pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
               PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task LoopAsync(NamedPipeServerStream server, Action<string> onRequest)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
                var buffer = new byte[MaxMessageBytes];
                var length = 0;
                int read;
                while (length < buffer.Length && (read = await server.ReadAsync(buffer.AsMemory(length), _stop.Token)) > 0) length += read;
                var request = Encoding.UTF8.GetString(buffer, 0, length).Trim();
                try { onRequest(request); } catch (Exception) { /* a bad request must not stop the listener */ }
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { /* the client went away mid-message: wait for the next one */ }
            finally
            {
                await server.DisposeAsync();
            }
            if (_stop.IsCancellationRequested) break;
            server = NewServer();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
        _stop.Dispose();
    }
}
