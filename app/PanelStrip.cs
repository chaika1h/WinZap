using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// A row of tabs, in the emoji panel (the categories, a tab's shelves, or the
/// panel's own three along the bottom) and over a gallery (Media, Docs,
/// Links), marked the same way in all of them:
/// one short line in the open chat's colour under the tab picked, which runs
/// over to the next, the end it leads with ahead of the other. The tab
/// picked is in the text's own colour, the others a shade under it.
/// </summary>
internal sealed class PanelStrip
{
    private const double PillWidth = 16, PillHeight = 3;
    /// <summary>How long the end in front takes, and the one behind it.</summary>
    private const double Lead = 170, Trail = 340;
    /// <summary>How far apart in time the run's steps are worked out.</summary>
    private const int Step = 10;

    private readonly List<(PanelTab Tab, double Middle)> _tabs = new();
    private readonly StackPanel _row;
    private readonly Grid _pill;
    /// <summary>The line's two round ends, and what is between them: it is
    /// stretched, and the ends would be with it, were it one shape.</summary>
    private readonly TranslateTransform _head = new(), _tail = new();
    private readonly CompositeTransform _between = new();
    private Storyboard? _run;
    private (double Left, double Right) _from, _to;
    private long _since;
    private bool _toRight;

    public Grid View { get; }

    /// <summary>The tab marked, or -1.</summary>
    public int Marked { get; private set; } = -1;

    /// <param name="height">The strip's; its tabs are in the middle of it.</param>
    /// <param name="low">How far over its lower edge the line is.</param>
    /// <param name="aside">What else is in it, at its right end.</param>
    /// <param name="line">The line's colour, if not the open chat's.</param>
    public PanelStrip(double height, double low, IEnumerable<PanelTab> tabs, FrameworkElement? aside = null, Brush? line = null)
    {
        line ??= ChatAccent.Fill;
        // The Tab key stops at a strip once; the arrows go along it.
        StackPanel row = _row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            TabFocusNavigation = KeyboardNavigationMode.Once,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };
        double at = 0;
        foreach (PanelTab tab in tabs)
        {
            row.Children.Add(tab.View);
            _tabs.Add((tab, at + tab.Width / 2));
            at += tab.Width;
        }
        _pill = new Grid
        {
            Height = PillHeight,
            Margin = new Thickness(0, 0, 0, low),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) },
            Children =
            {
                new Rectangle { Width = 1, Height = PillHeight, HorizontalAlignment = HorizontalAlignment.Left, Fill = line, RenderTransform = _between },
                End(_head, line),
                End(_tail, line),
            },
        };
        View = new Grid { Height = height, Children = { row, _pill } };
        if (aside is not null)
        {
            aside.HorizontalAlignment = HorizontalAlignment.Right;
            aside.VerticalAlignment = VerticalAlignment.Center;
            View.Children.Add(aside);
        }
    }

    /// <summary>Its tabs go into another strip.</summary>
    public void LetGo()
    {
        _run?.Stop();
        _run = null;
        if (Marked >= 0)
        {
            _tabs[Marked].Tab.Picked(false);
        }
        _row.Children.Clear();
    }

    private static Ellipse End(TranslateTransform move, Brush line) => new()
    {
        Width = PillHeight,
        Height = PillHeight,
        HorizontalAlignment = HorizontalAlignment.Left,
        Fill = line,
        RenderTransform = move,
    };

    /// <summary>The tab picked; -1, none of them (a search is over them all).
    /// The line runs to it while the strip is on screen, and is there
    /// already when it comes on.</summary>
    public void Mark(int index)
    {
        if (index == Marked)
        {
            return;
        }
        bool shown = Marked >= 0;
        if (shown)
        {
            _tabs[Marked].Tab.Picked(false);
        }
        Marked = index;
        _pill.Opacity = index >= 0 ? 1 : 0;
        if (index < 0)
        {
            return;
        }
        _tabs[index].Tab.Picked(true);
        double left = _tabs[index].Middle - PillWidth / 2;
        Go((left, left + PillWidth), shown && View.IsLoaded && Motion.Enabled);
    }

    private void Go((double Left, double Right) to, bool run)
    {
        // From where it is seen, should it be on its way still.
        _from = _run is null ? _to : At(Stopwatch.GetElapsedTime(_since).TotalMilliseconds);
        _to = to;
        _toRight = _to.Left > _from.Left;
        _since = Stopwatch.GetTimestamp();
        _run?.Stop();
        _run = null;
        Place(to);
        if (!run)
        {
            return;
        }
        var ends = new List<(double Left, double Right)>();
        for (int passed = 0; passed < Trail; passed += Step)
        {
            ends.Add(At(passed));
        }
        ends.Add(to);
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Along(_head, "X", ends.Select(end => end.Left), Step));
        storyboard.Children.Add(Motion.Along(_tail, "X", ends.Select(end => end.Right - PillHeight), Step));
        storyboard.Children.Add(Motion.Along(_between, "TranslateX", ends.Select(end => end.Left + PillHeight / 2), Step));
        storyboard.Children.Add(Motion.Along(_between, "ScaleX", ends.Select(end => end.Right - end.Left - PillHeight), Step));
        storyboard.Completed += (_, _) =>
        {
            storyboard.Stop();
            if (ReferenceEquals(_run, storyboard))
            {
                _run = null;
            }
        };
        _run = storyboard;
        storyboard.Begin();
    }

    /// <summary>The line's ends so far into its run.</summary>
    private (double Left, double Right) At(double passed)
    {
        double Gone(double takes) => Motion.At(Motion.DecelerateMax, passed / takes);
        return (
            _from.Left + (_to.Left - _from.Left) * Gone(_toRight ? Trail : Lead),
            _from.Right + (_to.Right - _from.Right) * Gone(_toRight ? Lead : Trail));
    }

    private void Place((double Left, double Right) ends)
    {
        _head.X = ends.Left;
        _tail.X = ends.Right - PillHeight;
        _between.TranslateX = ends.Left + PillHeight / 2;
        _between.ScaleX = ends.Right - ends.Left - PillHeight;
    }
}

/// <summary>One tab of a <see cref="PanelStrip"/>: an icon, words, or both.</summary>
internal sealed class PanelTab
{
    private const double Height = 34;
    private readonly Path? _icon;
    private readonly TextBlock? _words;

    public Button View { get; }
    public double Width { get; }

    /// <param name="width">0: as wide as its words need.</param>
    /// <param name="icon">One of <see cref="PanelIcons"/>.</param>
    /// <param name="words">Shown; without them, <paramref name="name"/> is the tooltip.</param>
    /// <param name="size">The words'.</param>
    /// <param name="count">How much is new in it, after its words.</param>
    /// <param name="widest">Longer words are cut, for it to be no wider.</param>
    /// <param name="sides">The room beside its words, both together.</param>
    public PanelTab(string name, double width, Action click, string? icon = null, string? words = null, double size = 13.5,
        string count = "", double widest = double.PositiveInfinity, double sides = 24)
    {
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon is not null)
        {
            face.Children.Add(PanelIcons.Make(icon, words is null ? 20 : 18, words is null ? 1.6 : 1.7, out _icon));
        }
        if (words is not null)
        {
            _words = new TextBlock { Text = words, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            face.Children.Add(_words);
        }
        if (count.Length > 0)
        {
            face.Children.Add(new TextBlock
            {
                Text = count,
                FontSize = size - 1.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            name = $"{name}, {count}";
        }
        if (width <= 0)
        {
            face.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            width = Math.Ceiling(face.DesiredSize.Width) + sides;
            if (width > widest && _words is not null)
            {
                _words.MaxWidth = Math.Max(20, _words.DesiredSize.Width - (width - widest));
                _words.TextTrimming = TextTrimming.CharacterEllipsis;
                width = widest;
            }
        }
        Width = width;
        View = Quiet(face, Height, 6);
        View.Width = width;
        View.Click += (_, _) => click();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(View, name);
        if (words is null)
        {
            ToolTipService.SetToolTip(View, name);
        }
        Picked(false);
    }

    /// <summary>Which of the two inks it is in.</summary>
    public void Picked(bool on)
    {
        Brush? ink = Theme.Brush(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        if (_icon is not null)
        {
            _icon.Stroke = ink;
        }
        if (_words is not null)
        {
            _words.Foreground = ink;
        }
    }

    /// <summary>A button of the panel's: nothing round it until it is
    /// pointed at, and the search box keeps the typing when it is clicked.</summary>
    public static Button Quiet(UIElement content, double height, double radius)
    {
        var button = new Button
        {
            Content = content,
            Height = height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            AllowFocusOnInteraction = false,
        };
        MenuHover(button);
        button.CornerRadius = new CornerRadius(radius);
        return Cursors.Hand(button);
    }
}
