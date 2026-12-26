using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// The room a message's words leave for its time, which stands at the end of
/// their last line: spaces that don't break, as wide as the time, after the
/// last word. With no room left on that line they go to the next, and the
/// time with them. How far a text's last line reaches can't be asked of a
/// TextBlock before it is on screen, and asked then, the row would change
/// its height under the reader.
/// </summary>
internal static class TimeRoom
{
    private const char Hard = '\u00A0';
    /// <summary>Nothing to see and no width, yet no space either.</summary>
    private const char Joiner = '\u2060';

    /// <summary>Between the words and the time.</summary>
    private const double Gap = 12;
    /// <summary>The time's size, and that of the spaces.</summary>
    public const double Size = 12;
    /// <summary>How many times are remembered (there are 1440 in a day, and
    /// as many edited, starred...).</summary>
    private const int Most = 2000;

    private static readonly Dictionary<(string Time, bool Ticks), string> Known = [];
    private static TextBlock? _words;
    private static TextBlock? _ticks;
    /// <summary>A space's width; 0 before it was measured.</summary>
    private static double _space;
    /// <summary>What goes after the spaces for them to count.</summary>
    private static string? _end;

    /// <summary>Whether spaces at a line's end can be made to count here:
    /// if not, the time keeps a line of its own.</summary>
    public static bool Works
    {
        get
        {
            Learn();
            return _end is not null;
        }
    }

    /// <summary>The spaces for a time, and for the ticks beside it.</summary>
    public static string For(string time, bool ticks)
    {
        Learn();
        if (_end is null)
        {
            return "";
        }
        if (Known.TryGetValue((time, ticks), out string? room))
        {
            return room;
        }
        double wide = Gap + Wide(_words!, time) + (ticks ? Wide(_ticks!, TickShape.Delivered) : 0);
        room = " " + new string(Hard, (int)Math.Ceiling(wide / _space)) + _end;
        if (Known.Count >= Most)
        {
            Known.Clear();
        }
        Known[(time, ticks)] = room;
        return room;
    }

    /// <summary>Whether a run is only such room.</summary>
    public static bool Is(string text) => text.Contains(Hard) && Bare(text).Length == 0;

    /// <summary>Words without the room after them, to be copied.</summary>
    public static string Bare(string text) => text.TrimEnd(Hard, Joiner, ' ');

    private static void Learn()
    {
        if (_space > 0)
        {
            return;
        }
        _words = new TextBlock { Style = Theme.Lookup("CaptionTextBlockStyle") as Style, TextWrapping = TextWrapping.NoWrap };
        _ticks = new TextBlock { FontFamily = Theme.Lookup("WinZapIcons") as FontFamily, FontSize = Size, TextWrapping = TextWrapping.NoWrap };
        // Between two letters it always counts; at a line's end a text may
        // leave spaces out of its width.
        const int Some = 20;
        string spaces = new(Hard, Some);
        double all = Wide(_words, "x" + spaces + "x") - Wide(_words, "xx");
        _space = Math.Max(1, all / Some);
        foreach (string end in new[] { "", Joiner.ToString() })
        {
            if (Wide(_words, "x" + spaces + end) - Wide(_words, "x") > all * 0.9)
            {
                _end = end;
                return;
            }
        }
    }

    private static double Wide(TextBlock ruler, string text)
    {
        ruler.Text = text;
        ruler.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return ruler.DesiredSize.Width;
    }

    /// <summary>Whether any of it is written from right to left: such a line
    /// ends on the left, or where its order says, and the time is given a
    /// line of its own.</summary>
    public static bool RightToLeft(string text)
    {
        foreach (char letter in text)
        {
            if (letter is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC')
            {
                return true;
            }
        }
        return false;
    }
}
