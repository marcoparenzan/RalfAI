using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

public sealed class SingleInstanceTests : IDisposable
{
    // A name of its own, so these tests never meet a Studio window that is really open.
    private readonly string _name = "RalfAI.Studio.Test." + Guid.NewGuid().ToString("N");
    private readonly List<SingleInstance> _open = [];

    private SingleInstance Acquire()
    {
        var instance = SingleInstance.TryAcquire(_name) ?? throw new InvalidOperationException("not first");
        _open.Add(instance);
        return instance;
    }

    [Fact]
    public void Only_the_first_process_becomes_the_window()
    {
        Acquire();
        Assert.Null(SingleInstance.TryAcquire(_name));
    }

    [Fact]
    public void The_right_comes_back_when_the_window_is_gone()
    {
        var first = Acquire();
        first.Dispose();
        _open.Clear();
        var again = SingleInstance.TryAcquire(_name);
        Assert.NotNull(again);
        again!.Dispose();
    }

    [Fact]
    public async Task A_second_process_hands_its_folder_to_the_window()
    {
        var received = new TaskCompletionSource<string>();
        Acquire().Listen(folder => received.TrySetResult(folder));

        var sent = await SingleInstance.SendAsync(@"D:\some folder\with spaces and è", _name);

        Assert.True(sent);
        Assert.Equal(@"D:\some folder\with spaces and è", await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Without_a_folder_the_window_is_only_asked_to_come_forward()
    {
        var received = new TaskCompletionSource<string>();
        Acquire().Listen(folder => received.TrySetResult(folder));

        Assert.True(await SingleInstance.SendAsync(null, _name));

        Assert.Equal("", await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Several_requests_in_a_row_all_arrive_in_order()
    {
        var received = new List<string>();
        var done = new TaskCompletionSource();
        Acquire().Listen(folder =>
        {
            lock (received) { received.Add(folder); if (received.Count == 5) done.TrySetResult(); }
        });

        for (var i = 0; i < 5; i++) Assert.True(await SingleInstance.SendAsync($"folder-{i}", _name));

        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(["folder-0", "folder-1", "folder-2", "folder-3", "folder-4"], received);
    }

    [Fact]
    public async Task A_request_that_throws_does_not_stop_the_listener()
    {
        var received = new TaskCompletionSource<string>();
        var first = true;
        Acquire().Listen(folder =>
        {
            if (first) { first = false; throw new InvalidOperationException("bad request"); }
            received.TrySetResult(folder);
        });

        await SingleInstance.SendAsync("one", _name);
        await SingleInstance.SendAsync("two", _name);

        Assert.Equal("two", await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Sending_to_nobody_gives_up_and_says_so()
    {
        var sent = await SingleInstance.SendAsync("x", _name, wait: TimeSpan.FromMilliseconds(600));
        Assert.False(sent);
    }

    [Fact]
    public async Task A_window_that_is_still_starting_is_waited_for()
    {
        var first = Acquire();
        var received = new TaskCompletionSource<string>();
        var sending = SingleInstance.SendAsync("late", _name, wait: TimeSpan.FromSeconds(10));
        await Task.Delay(700);                                // the second process is already trying; the window is not listening yet
        first.Listen(folder => received.TrySetResult(folder));

        Assert.True(await sending);
        Assert.Equal("late", await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    public void Dispose()
    {
        foreach (var instance in _open) instance.Dispose();
    }
}
