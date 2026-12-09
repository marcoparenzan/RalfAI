using RalfAI.Studio.Services;

namespace RalfAI.Studio.Tests;

internal sealed class MemoryLayout(StudioLayout? start = null) : ILayoutStore
{
    public StudioLayout Stored { get; private set; } = start ?? StudioLayout.Default;
    public int Saves { get; private set; }
    public StudioLayout Load() => Stored;
    public void Save(StudioLayout settings) { Stored = settings; Saves++; }
}

public sealed class LayoutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ralf-studio-layout-" + Guid.NewGuid());

    [Fact]
    public void The_default_is_larger_than_before_and_a_point_is_four_thirds_of_a_pixel()
    {
        Assert.Equal("Segoe UI", StudioLayout.Default.FontFamily);
        Assert.Equal(14.7, StudioLayout.Default.Pixels);                 // 11 pt; the page used 12 px before
    }

    [Fact]
    public void Odd_values_are_brought_back_to_something_readable()
    {
        Assert.Equal(new StudioLayout("Segoe UI", StudioLayout.MinSize), new StudioLayout(" ", 1).Normalized());
        Assert.Equal(StudioLayout.MaxSize, new StudioLayout("Arial", 500).Normalized().FontSize);
        Assert.Equal(StudioLayout.Default.FontSize, new StudioLayout("Arial", double.NaN).Normalized().FontSize);
    }

    [Fact]
    public void The_file_keeps_the_choice_and_a_missing_or_damaged_one_means_the_default()
    {
        var path = Path.Combine(_folder, "nested", "layout.json");
        var store = new JsonLayoutStore(path);
        Assert.Equal(StudioLayout.Default, store.Load());

        store.Save(new StudioLayout("Cascadia Code", 13));
        Assert.Equal(new StudioLayout("Cascadia Code", 13), new JsonLayoutStore(path).Load());

        File.WriteAllText(path, "{ not json");
        Assert.Equal(StudioLayout.Default, store.Load());
    }

    [Fact]
    public void Setting_the_font_saves_it_and_announces_it_once_and_the_same_value_does_nothing()
    {
        var store = new MemoryLayout();
        var layout = new LayoutService(store);
        var announced = 0;
        layout.Changed += () => announced++;

        layout.Set(new StudioLayout("Consolas", 12));
        layout.Set(new StudioLayout("Consolas", 12));

        Assert.Equal(1, announced);
        Assert.Equal(1, store.Saves);
        Assert.Equal(new StudioLayout("Consolas", 12), layout.Current);
    }

    [Fact]
    public async Task The_font_command_applies_what_the_dialog_returns_and_a_cancel_changes_nothing()
    {
        var (session, folder) = await Sessions.Open(new FakeModel());
        var dialogs = new FakeDialogs();
        var layout = new LayoutService(new MemoryLayout());
        var manager = new SessionManager(Sessions.Config(false), new MemoryList());
        var commands = new StudioCommands(manager, dialogs, null, layout);

        Assert.True(commands.Enabled(Cmd.Font));                       // also with no tab open
        await commands.RunAsync(Cmd.Font);                              // the dialog was cancelled
        Assert.Equal(StudioLayout.Default, layout.Current);

        dialogs.Font = new StudioLayout("Verdana", 14);
        await commands.RunAsync(Cmd.Font);
        Assert.Equal(new StudioLayout("Verdana", 14), layout.Current);
        Directory.Delete(folder, true);
        _ = session;
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }
}
