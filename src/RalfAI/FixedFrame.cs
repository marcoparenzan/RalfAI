using System.Text;

namespace RalfAI;

/// <summary>
/// A header and a footer that never scroll: the terminal's scroll region (DECSTBM) is limited to the rows between them, so
/// everything the chat writes scrolls inside it and the two bars stay where they are, always saying where we are (version,
/// context, model, folder · keys, cost). Plain ANSI, so it composes with Spectre.Console, which only ever moves the cursor
/// relatively. Full-screen panels (<see cref="FullScreenConsole.Overlay"/>) <see cref="Suspend"/> it and <see cref="Resume"/>
/// it afterwards. A window too small, a redirected output or a terminal without ANSI gets no frame at all.
/// </summary>
public sealed class FixedFrame : IDisposable
{
    /// <summary>Header: the information line and a rule under it.</summary>
    public const int HeaderRows = 2;
    /// <summary>Footer: a rule and the line with keys and cost.</summary>
    public const int FooterRows = 2;
    public const int MinHeight = 10;
    public const int MinWidth = 40;

    private const string Esc = "\x1b";
    private readonly TextWriter _out;
    private readonly Func<(int Width, int Height)> _size;
    private readonly object _gate = new();
    private Timer? _watcher;
    private string _header = "";
    private string _footerLeft = "";
    private string _footerRight = "";
    private int _width, _height;
    private bool _suspended;
    private bool _disposed;

    /// <summary>The frame of the running session, so panels and /clear can find it.</summary>
    public static FixedFrame? Current { get; private set; }

    /// <summary>Set by <c>--no-frame</c>.</summary>
    public static bool Disabled { get; set; }

    public FixedFrame(TextWriter output, Func<(int Width, int Height)> size)
    {
        _out = output;
        _size = size;
    }

    /// <summary>Starts a frame on the real console, or returns null when this is not an interactive ANSI terminal of a usable size.</summary>
    public static FixedFrame? TryStart(string? setting, bool ansi)
    {
        if (Disabled || string.Equals(setting, "false", StringComparison.OrdinalIgnoreCase)) return null;
        if (!ansi || Console.IsOutputRedirected || Console.IsInputRedirected) return null;

        var frame = new FixedFrame(Console.Out, () => (Console.WindowWidth, Console.WindowHeight));
        if (!frame.Fits(frame._size())) return null;
        frame.Start();
        return frame;
    }

    public bool Fits((int Width, int Height) size) => size.Width >= MinWidth && size.Height >= MinHeight;

    /// <summary>Clears the screen, draws the bars and puts the cursor on the first line of the scrolling area.</summary>
    public void Start()
    {
        lock (_gate)
        {
            (_width, _height) = _size();
            _out.Write(Esc + "[2J" + Layout(restoreCursor: false) + Esc + $"[{HeaderRows + 1};1H");
            _out.Flush();
            Current = this;
            // A window dragged to another size is noticed within a quarter of a second.
            _watcher = new Timer(_ => Refresh(), null, 250, 250);
        }
    }

    /// <summary>The information line; redrawn at once when it changed.</summary>
    public void SetHeader(string text)
    {
        lock (_gate)
        {
            if (text == _header) return;
            _header = text;
            Redraw();
        }
    }

    /// <summary>The footer: keys on the left, cost or state on the right.</summary>
    public void SetFooter(string left, string right = "")
    {
        lock (_gate)
        {
            if (left == _footerLeft && right == _footerRight) return;
            _footerLeft = left;
            _footerRight = right;
            Redraw();
        }
    }

    /// <summary>Redraws the bars when the window changed size; does nothing otherwise.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            if (_disposed || _suspended) return;
            var size = _size();
            if (size == (_width, _height) || !Fits(size)) return;
            (_width, _height) = size;
            // The old cursor row may lie outside the new area: continue at the bottom of the scrolling area.
            _out.Write(Esc + "[2J" + Layout(restoreCursor: false) + Esc + $"[{_height - FooterRows};1H");
            _out.Flush();
        }
    }

    /// <summary>Gives the whole screen back (for a full-screen panel).</summary>
    public void Suspend()
    {
        lock (_gate)
        {
            if (_disposed || _suspended) return;
            _suspended = true;
            _out.Write(Esc + "[r");
            _out.Flush();
        }
    }

    /// <summary>Takes the screen again after a panel, leaving the cursor where the panel restored it.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (_disposed || !_suspended) return;
            _suspended = false;
            (_width, _height) = _size();
            if (!Fits((_width, _height))) return;
            _out.Write(Layout(restoreCursor: true));
            _out.Flush();
        }
    }

    /// <summary>/clear: wipes the scrolling area and keeps the bars.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (_suspended) return;
            _out.Write(Esc + "[2J" + Layout(restoreCursor: false) + Esc + $"[{HeaderRows + 1};1H");
            _out.Flush();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher?.Dispose();
            if (Current == this) Current = null;
            // Scroll region back to the whole screen, and the cursor under what was written.
            _out.Write(Esc + "[r" + Esc + $"[{Math.Max(1, _height)};1H\n");
            _out.Flush();
        }
    }

    private void Redraw()
    {
        if (_disposed || _suspended || _width == 0) return;
        _out.Write(Bars(restoreCursor: true));
        _out.Flush();
    }

    /// <summary>The scroll region and both bars. With <paramref name="restoreCursor"/> the cursor ends where it was.</summary>
    private string Layout(bool restoreCursor)
    {
        var text = new StringBuilder();
        if (restoreCursor) text.Append(Esc + "7");
        text.Append(Esc + $"[{HeaderRows + 1};{_height - FooterRows}r");       // moves the cursor home
        text.Append(DrawBars());
        if (restoreCursor) text.Append(Esc + "8");
        return text.ToString();
    }

    private string Bars(bool restoreCursor) => (restoreCursor ? Esc + "7" : "") + DrawBars() + (restoreCursor ? Esc + "8" : "");

    private string DrawBars()
    {
        var room = _width - 1;                          // the last column of a row is never written: it would wrap
        var rule = new string('─', room);
        var footer = FooterLine(room);
        return Esc + "[1;1H" + Esc + "[2K" + Esc + "[1;36m" + Fit(_header, room) + Esc + "[0m"
             + Esc + "[2;1H" + Esc + "[2K" + Esc + "[2m" + rule + Esc + "[0m"
             + Esc + $"[{_height - 1};1H" + Esc + "[2K" + Esc + "[2m" + rule + Esc + "[0m"
             + Esc + $"[{_height};1H" + Esc + "[2K" + Esc + "[2m" + footer + Esc + "[0m";
    }

    /// <summary>Keys on the left, the right text against the right edge; the keys give way when both do not fit.</summary>
    internal string FooterLine(int room)
    {
        if (_footerRight.Length == 0) return Fit(_footerLeft, room);
        var right = Fit(_footerRight, room);
        var leftRoom = room - right.Length - 2;
        if (leftRoom < 8) return right.PadLeft(room);
        var left = Fit(_footerLeft, leftRoom);
        return left + new string(' ', room - left.Length - right.Length) + right;
    }

    /// <summary>One line of at most <paramref name="room"/> characters: line breaks become spaces, a long text ends with an ellipsis.</summary>
    public static string Fit(string text, int room)
    {
        var line = text.ReplaceLineEndings(" ");
        if (room <= 0) return "";
        return line.Length <= room ? line : room == 1 ? "…" : line[..(room - 1)] + "…";
    }

    /// <summary>The text last handed to <see cref="SetHeader"/> (for tests).</summary>
    internal string HeaderText => _header;
}
