using Xunit;
using RalfAI;

namespace RalfAI.Tests;

public class FixedFrameTests
{
    private static (FixedFrame Frame, StringWriter Out, Func<(int, int)> Size, Action<int, int> Resize) Create(int width = 80, int height = 24)
    {
        var size = (width, height);
        var output = new StringWriter();
        var frame = new FixedFrame(output, () => size);
        return (frame, output, () => size, (w, h) => size = (w, h));
    }

    [Fact]
    public void Start_limits_the_scroll_region_between_the_two_bars()
    {
        var (frame, output, _, _) = Create(80, 24);
        frame.Start();
        frame.Dispose();
        var text = output.ToString();

        Assert.Contains("\x1b[3;22r", text);                  // rows 3..22 scroll; 1-2 header, 23-24 footer
        Assert.Contains("\x1b[1;1H", text);
        Assert.Contains("\x1b[24;1H", text);
    }

    [Fact]
    public void Header_and_footer_are_drawn_without_moving_the_cursor()
    {
        var (frame, output, _, _) = Create();
        frame.Start();
        output.GetStringBuilder().Clear();

        frame.SetHeader(" RalfAI · folder");
        frame.SetFooter(" F1 help", "3 turns · $0.12 ");
        var text = output.ToString();
        frame.Dispose();

        Assert.Contains("RalfAI · folder", text);
        Assert.Contains("F1 help", text);
        Assert.Contains("3 turns · $0.12", text);
        Assert.StartsWith("\u001b7", text);                   // cursor saved before drawing
        Assert.Contains("\u001b8", text);                     // and restored after
        Assert.DoesNotContain("\x1b[2J", text);               // nothing else on screen is touched
    }

    [Fact]
    public void An_unchanged_text_writes_nothing()
    {
        var (frame, output, _, _) = Create();
        frame.Start();
        frame.SetHeader("same");
        output.GetStringBuilder().Clear();

        frame.SetHeader("same");

        Assert.Equal("", output.ToString());
        frame.Dispose();
    }

    [Fact]
    public void A_resize_redraws_the_bars_for_the_new_height()
    {
        var (frame, output, _, resize) = Create(80, 24);
        frame.Start();
        output.GetStringBuilder().Clear();

        resize(100, 40);
        frame.Refresh();
        var text = output.ToString();
        frame.Dispose();

        Assert.Contains("\x1b[3;38r", text);
        Assert.Contains("\x1b[40;1H", text);
        Assert.EndsWith("\x1b[38;1H", text);                  // continues at the bottom of the scrolling area
    }

    [Fact]
    public void Refresh_without_a_change_writes_nothing()
    {
        var (frame, output, _, _) = Create();
        frame.Start();
        output.GetStringBuilder().Clear();

        frame.Refresh();

        Assert.Equal("", output.ToString());
        frame.Dispose();
    }

    [Fact]
    public void Suspend_gives_the_whole_screen_back_and_Resume_takes_it_again()
    {
        var (frame, output, _, _) = Create();
        frame.Start();
        output.GetStringBuilder().Clear();

        frame.Suspend();
        Assert.Equal("\x1b[r", output.ToString());
        frame.SetHeader("changed while a panel was open");     // not drawn over the panel
        Assert.Equal("\x1b[r", output.ToString());

        frame.Resume();
        var text = output.ToString();
        frame.Dispose();

        Assert.Contains("\x1b[3;22r", text);
        Assert.Contains("changed while a panel was open", text);
        Assert.StartsWith("\u001b[r\u001b7", text);
        Assert.EndsWith("\u001b8", text);
    }

    [Fact]
    public void Dispose_restores_the_full_scroll_region_and_ends_below_the_text()
    {
        var (frame, output, _, _) = Create(80, 24);
        frame.Start();
        output.GetStringBuilder().Clear();

        frame.Dispose();

        Assert.Equal("\x1b[r\x1b[24;1H\n", output.ToString());
        Assert.Null(FixedFrame.Current);
    }

    [Fact]
    public void Current_is_the_running_frame()
    {
        var (frame, _, _, _) = Create();
        frame.Start();
        Assert.Same(frame, FixedFrame.Current);
        frame.Dispose();
    }

    [Theory]
    [InlineData(80, 24, true)]
    [InlineData(39, 24, false)]
    [InlineData(80, 9, false)]
    public void Only_a_window_of_usable_size_gets_a_frame(int width, int height, bool fits)
        => Assert.Equal(fits, Create().Frame.Fits((width, height)));

    [Fact]
    public void Fit_cuts_a_long_line_with_an_ellipsis_and_joins_line_breaks()
    {
        Assert.Equal("short", FixedFrame.Fit("short", 10));
        Assert.Equal("abcd…", FixedFrame.Fit("abcdefghij", 5));
        Assert.Equal("a b", FixedFrame.Fit("a\nb", 10));
        Assert.Equal("", FixedFrame.Fit("x", 0));
    }

    [Fact]
    public void The_footer_keeps_the_right_text_against_the_edge_and_shortens_the_keys()
    {
        var (frame, _, _, _) = Create();
        frame.Start();
        frame.SetFooter(" F1 help · F5 clear · F6 context · F7 folder", "$1.00 ");
        var line = frame.FooterLine(40);
        frame.Dispose();

        Assert.Equal(40, line.Length);
        Assert.EndsWith("$1.00 ", line);
        Assert.Contains("…", line);
    }

    [Fact]
    public void Header_text_never_exceeds_the_width()
    {
        var (frame, output, _, _) = Create(50, 24);
        frame.Start();
        output.GetStringBuilder().Clear();

        frame.SetHeader(new string('x', 200));
        var text = output.ToString();
        frame.Dispose();

        Assert.DoesNotContain(new string('x', 50), text);     // at most width - 1 characters, so the row never wraps
        Assert.Contains(new string('x', 48) + "…", text);
    }
}
