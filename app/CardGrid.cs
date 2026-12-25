using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Cards side by side, all as wide as each other: as many to a row as there
/// is room for, and never fewer than two. A row is as high as its highest.
/// </summary>
internal sealed partial class CardGrid : Panel
{
    private const double Gap = 8;
    /// <summary>A card isn't narrower than this, while three fit.</summary>
    private const double Least = 190;

    /// <summary>A card is about to be this wide: what in it goes by that is
    /// made to fit.</summary>
    public Action<UIElement, double>? Widened { get; set; }

    private static (int Across, double Wide) Columns(double width)
    {
        int across = Math.Max(2, (int)((width + Gap) / (Least + Gap)));
        return (across, Math.Max(1, (width - (Gap * (across - 1))) / across));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? (Least * 3) + (Gap * 2) : availableSize.Width;
        (int across, double wide) = Columns(width);
        double height = 0, row = 0;
        for (int at = 0; at < Children.Count; at++)
        {
            if (at % across == 0)
            {
                height += at == 0 ? 0 : row + Gap;
                row = 0;
            }
            Widened?.Invoke(Children[at], wide);
            Children[at].Measure(new Size(wide, double.PositiveInfinity));
            row = Math.Max(row, Children[at].DesiredSize.Height);
        }
        return new Size(width, height + row);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (int across, double wide) = Columns(finalSize.Width);
        double top = 0;
        for (int first = 0; first < Children.Count; first += across)
        {
            UIElement[] row = Children.Skip(first).Take(across).ToArray();
            double high = row.Max(card => card.DesiredSize.Height);
            for (int at = 0; at < row.Length; at++)
            {
                row[at].Arrange(new Rect(at * (wide + Gap), top, wide, high));
            }
            top += high + Gap;
        }
        return finalSize;
    }
}
