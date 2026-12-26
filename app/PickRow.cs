using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A row that opens something beside it, in a column that isn't a ListView
/// (its rows aren't all alike, or are under one another): a button, lit with
/// the accent's bar at its edge while what it opens is what shows, as the
/// chat list's rows are.
/// </summary>
internal sealed class PickRow
{
    private readonly Border _lit;
    private readonly Border _bar;
    private bool _picked;

    public Grid View { get; }

    /// <summary>What it opens.</summary>
    public string Key { get; }

    public PickRow(string key, string name, FrameworkElement content, double height, Action click)
    {
        Key = key;
        _lit = new Border
        {
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            CornerRadius = new CornerRadius(8),
            IsHitTestVisible = false,
            Opacity = 0,
        };
        _bar = new Border
        {
            Width = 3,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            CornerRadius = new CornerRadius(1.5),
            IsHitTestVisible = false,
            RenderTransform = new ScaleTransform { ScaleY = 0 },
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
        };
        Button button = InfoPieces.Row(content, height, click);
        button.CornerRadius = new CornerRadius(8);
        AutomationProperties.SetName(button, name);
        View = new Grid { Height = height, Tag = this, Children = { _lit, button, _bar } };
    }

    /// <summary>The row an element of a list is, if it is one.</summary>
    public static PickRow? Of(FrameworkElement made) => made.Tag as PickRow;

    /// <param name="still">As it stands from the start, not a change to see.</param>
    public void Pick(bool on, bool still = false)
    {
        if (_picked == on)
        {
            return;
        }
        _picked = on;
        _lit.Opacity = on ? 1 : 0;
        Motion.Grow(_bar, on, still);
    }
}
