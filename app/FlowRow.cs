using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A row that wraps: its children side by side while they fit, the next
/// on a line of its own when one doesn't, each centred down its line. A
/// group member's name and tag, as WhatsApp's: the tag beside the name,
/// or under it when both don't fit the bubble. Collapsed children take no
/// room (nor a gap).
/// </summary>
/// <remarks>
/// Lines are broken against the width measured, not only the width given
/// to arrange in. The two can differ by a hair at display scales over 100%
/// (sums of rounded sizes), and the tag then went to a line of its own
/// that no height had been asked for, over the message under it.
/// </remarks>
public sealed partial class FlowRow : Panel
{
    /// <summary>Between children on a line, and between lines. They can be
    /// set, not only begun with: the code WinUI makes for XAML does.</summary>
    public double Gap { get; set; } = 8;
    public double LineGap { get; set; } = 3;
    /// <summary>What a sum of rounded sizes may be off by.</summary>
    private const double Slack = 0.5;
    /// <summary>The widest line measured: every line measured fits in it.</summary>
    private double _measuredWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        double height = 0;
        double lineWidth = 0;
        double lineHeight = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(availableSize);
            Size size = child.DesiredSize;
            if (child.Visibility == Visibility.Collapsed || (size.Width <= 0 && size.Height <= 0))
            {
                continue;
            }
            if (lineWidth > 0 && lineWidth + Gap + size.Width > availableSize.Width + Slack)
            {
                width = Math.Max(width, lineWidth);
                height += lineHeight + LineGap;
                lineWidth = size.Width;
                lineHeight = size.Height;
            }
            else
            {
                lineWidth += (lineWidth > 0 ? Gap : 0) + size.Width;
                lineHeight = Math.Max(lineHeight, size.Height);
            }
        }
        width = Math.Max(width, lineWidth);
        height += lineHeight;
        _measuredWidth = width;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Lines first (which children, how tall), then each placed. Never
        // more lines than measured (only as much height was asked for).
        double limit = Math.Max(finalSize.Width, _measuredWidth) + Slack;
        var lines = new List<(List<UIElement> Children, double Height)>();
        var line = new List<UIElement>();
        double lineWidth = 0;
        double lineHeight = 0;
        foreach (UIElement child in Children)
        {
            Size size = child.DesiredSize;
            if (child.Visibility == Visibility.Collapsed || (size.Width <= 0 && size.Height <= 0))
            {
                child.Arrange(new Rect(0, 0, 0, 0));
                continue;
            }
            if (line.Count > 0 && lineWidth + Gap + size.Width > limit)
            {
                lines.Add((line, lineHeight));
                line = [];
                lineWidth = 0;
                lineHeight = 0;
            }
            lineWidth += (line.Count > 0 ? Gap : 0) + size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
            line.Add(child);
        }
        if (line.Count > 0)
        {
            lines.Add((line, lineHeight));
        }
        double top = 0;
        foreach ((List<UIElement> children, double height) in lines)
        {
            double left = 0;
            foreach (UIElement child in children)
            {
                Size size = child.DesiredSize;
                double width = Math.Min(size.Width, Math.Max(0, finalSize.Width - left));
                child.Arrange(new Rect(left, top + (height - size.Height) / 2, width, size.Height));
                left += size.Width + Gap;
            }
            top += height + LineGap;
        }
        return finalSize;
    }
}
