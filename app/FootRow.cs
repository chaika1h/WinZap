using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A bubble's foot: its last child, the time, at the right end, the others
/// (the reactions, the answers, a link's site) from the left, all on one line.
/// A bubble too narrow for both, as over an upright photo, has the time on a
/// second one. A link's site gives way to the others.
/// </summary>
public sealed partial class FootRow : Panel
{
    /// <summary>Between what is on the left, and at least from it to the time.</summary>
    private const double Gap = 8;
    private const double Apart = 14;
    private const double LineGap = 3;
    /// <summary>What a sum of rounded sizes may be off by.</summary>
    private const double Slack = 0.5;
    /// <summary>A site is cut no shorter than this.</summary>
    private const double Least = 48;

    /// <summary>The time has a line of its own.</summary>
    private bool _two;

    private static bool Gives(UIElement child) => child is FrameworkElement { Tag: "link" };

    protected override Size MeasureOverride(Size availableSize)
    {
        _two = false;
        if (Children.Count == 0)
        {
            return default;
        }
        UIElement time = Children[^1];
        time.Measure(availableSize);
        (double left, double tall) = (0, 0);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int at = 0; at < Children.Count - 1; at++)
            {
                UIElement child = Children[at];
                // The one that gives way last, with what the others leave.
                if (Gives(child) != (pass == 1))
                {
                    continue;
                }
                child.Measure(pass == 0 ? availableSize : new Size(
                    Math.Max(Least, availableSize.Width - left - time.DesiredSize.Width - Gap - Apart), availableSize.Height));
                if (child.DesiredSize.Width > 0)
                {
                    left += (left > 0 ? Gap : 0) + child.DesiredSize.Width;
                    tall = Math.Max(tall, child.DesiredSize.Height);
                }
            }
        }
        Size end = time.DesiredSize;
        if (left <= 0 || end.Width <= 0)
        {
            return new Size(Math.Max(left, end.Width), Math.Max(tall, end.Height));
        }
        _two = left + Apart + end.Width > availableSize.Width + Slack;
        return _two
            ? new Size(Math.Max(left, end.Width), tall + LineGap + end.Height)
            : new Size(left + Apart + end.Width, Math.Max(tall, end.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0)
        {
            return finalSize;
        }
        Size end = Children[^1].DesiredSize;
        double line = _two ? Math.Max(0, finalSize.Height - end.Height - LineGap) : finalSize.Height;
        double left = 0;
        for (int at = 0; at < Children.Count - 1; at++)
        {
            Size size = Children[at].DesiredSize;
            Children[at].Arrange(new Rect(left, Math.Max(0, (line - size.Height) / 2), size.Width, size.Height));
            left += size.Width > 0 ? size.Width + Gap : 0;
        }
        Children[^1].Arrange(new Rect(
            Math.Max(0, finalSize.Width - end.Width),
            _two ? finalSize.Height - end.Height : Math.Max(0, (line - end.Height) / 2),
            end.Width, end.Height));
        return finalSize;
    }
}
