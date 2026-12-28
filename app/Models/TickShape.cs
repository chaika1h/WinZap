using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>The tick marks, from our icon font: one for sent, two for
/// delivered (blue once read), a clock until then, and an exclamation mark for
/// one that couldn't be sent. The same as the bubbles'
/// in MainWindow.xaml: in the time's own line of text, at its size, so they
/// share its baseline and nothing cuts them off; and all as wide, so that
/// nothing moves as one becomes the other.</summary>
internal static class TickShape
{
    public const string Pending = "\uE003";
    public const string Failed = "\uE006";
    public const string Sent = "\uE001";
    public const string Delivered = "\uE002";

    /// <summary>The time and (on ours) the ticks after it, in one line of text.</summary>
    public static TextBlock Stamp(string time, Brush? timeBrush, bool twice, Brush? tickBrush, bool ticks = true)
    {
        var stamp = new TextBlock
        {
            Style = Theme.Lookup("CaptionTextBlockStyle") as Style,
            Foreground = timeBrush,
            TextWrapping = TextWrapping.NoWrap,
        };
        stamp.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = time });
        if (ticks)
        {
            stamp.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = twice ? Delivered : Sent,
                FontFamily = Theme.Lookup("WinZapIcons") as FontFamily,
                Foreground = tickBrush,
            });
        }
        return stamp;
    }
}
