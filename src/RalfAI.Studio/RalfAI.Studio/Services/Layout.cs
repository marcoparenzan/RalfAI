using System.Text.Json;

namespace RalfAI.Studio.Services;

/// <summary>How the window looks: the font of the page and of the native bars (a family installed on this PC, and a size in points).</summary>
public sealed record StudioLayout(string FontFamily, double FontSize)
{
    public const double MinSize = 8, MaxSize = 28;

    public static StudioLayout Default { get; } = new("Segoe UI", 11);

    /// <summary>The same settings with a usable size (a damaged or hand-edited file must not make the text vanish).</summary>
    public StudioLayout Normalized() => new(
        string.IsNullOrWhiteSpace(FontFamily) ? Default.FontFamily : FontFamily.Trim(),
        double.IsFinite(FontSize) ? Math.Clamp(FontSize, MinSize, MaxSize) : Default.FontSize);

    /// <summary>The size in CSS pixels (a point is 4/3 of a pixel).</summary>
    public double Pixels => Math.Round(FontSize * 96 / 72, 1);
}

public interface ILayoutStore
{
    StudioLayout Load();
    void Save(StudioLayout settings);
}

/// <summary>The settings in a JSON file under the user's local application data.</summary>
public sealed class JsonLayoutStore(string path) : ILayoutStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RalfAI", "studio-layout.json");

    public StudioLayout Load()
    {
        try
        {
            if (!File.Exists(path)) return StudioLayout.Default;
            return (JsonSerializer.Deserialize<StudioLayout>(File.ReadAllText(path)) ?? StudioLayout.Default).Normalized();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return StudioLayout.Default;
        }
    }

    public void Save(StudioLayout settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: the look is lost at the next start, nothing else
        }
    }
}

/// <summary>The look in use. A change is saved and announced, so the page and the native bars follow at once.</summary>
public sealed class LayoutService(ILayoutStore? store = null)
{
    private readonly ILayoutStore _store = store ?? new JsonLayoutStore(JsonLayoutStore.DefaultPath);
    private StudioLayout? _current;

    public StudioLayout Current => _current ??= _store.Load();

    public event Action? Changed;

    public void Set(StudioLayout settings)
    {
        var normalized = settings.Normalized();
        if (normalized == Current) return;
        _current = normalized;
        _store.Save(normalized);
        Changed?.Invoke();
    }
}
