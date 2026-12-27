using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// What the info panes (a person's, a group's, a community's) are made of:
/// the tiles under the name, cards, their heads, and the rows in them. Every
/// row and tile is a button, so the keyboard reaches all of them.
/// </summary>
internal static class InfoPieces
{
    /// <summary>What leaves or deletes something: a red that reads as text
    /// on the card, in each theme.</summary>
    public static readonly SolidColorBrush Danger = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0xC0, 0x27, 0x3A), Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9F, 0xA8));

    private static Brush? Ink => Theme.Brush("TextFillColorPrimaryBrush");

    private static Brush? Ink2 => Theme.Brush("TextFillColorSecondaryBrush");

    // --- words -------------------------------------------------------------

    public static TextBlock Words(string text, double size, bool second = false, bool strong = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = second ? Ink2 : Ink,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    // --- buttons -------------------------------------------------------------

    /// <summary>A button with nothing round it until it is pointed at.</summary>
    public static Button Quiet(UIElement content, double height, string? tip, Action click)
    {
        Button button = PanelTab.Quiet(content, height, 6);
        if (tip is not null)
        {
            ToolTipService.SetToolTip(button, tip);
            AutomationProperties.SetName(button, tip);
        }
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>An icon alone.</summary>
    public static Button Tool(string icon, string tip, Action click, double width = 36, double height = 32, double size = 17, bool second = false)
    {
        Button button = Quiet(FluentIcons.Make(icon, size, second ? Ink2 : Ink), height, tip, click);
        button.Width = width;
        return button;
    }

    /// <summary>An icon and a word ("Add").</summary>
    public static Button Tool(string icon, string word, string tip, Action click)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { FluentIcons.Make(icon, 17), Words(word, 13.5) } };
        Button button = Quiet(content, 32, tip, click);
        button.Padding = new Thickness(8, 0, 10, 0);
        return button;
    }

    /// <summary>A small word under a text ("Show more").</summary>
    public static Button Small(TextBlock words, Action click)
    {
        Button button = Quiet(words, 26, null, click);
        button.Padding = new Thickness(10, 0, 10, 0);
        return button;
    }

    // --- the tiles under the name --------------------------------------------

    /// <summary>The tiles, as wide as each other.</summary>
    public static Grid Tiles(IReadOnlyList<FrameworkElement> tiles)
    {
        var row = new Grid { ColumnSpacing = 8 };
        for (int column = 0; column < tiles.Count; column++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(tiles[column], column);
            row.Children.Add(tiles[column]);
        }
        return row;
    }

    // --- cards -------------------------------------------------------------

    public static Border Card(Thickness padding, params UIElement[] children)
    {
        var inside = new StackPanel();
        foreach (UIElement child in children)
        {
            inside.Children.Add(child);
        }
        return new Border
        {
            Padding = padding,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            Child = inside,
        };
    }

    /// <summary>A card's title, and what can be done with it on the right.</summary>
    public static Grid Head(string title, params UIElement[] tools)
    {
        TextBlock words = Words(title, 14, strong: true);
        AutomationProperties.SetHeadingLevel(words, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (UIElement tool in tools)
        {
            right.Children.Add(tool);
        }
        Grid head = TwoEnds(8, words, right);
        head.Height = 44;
        head.Padding = new Thickness(14, 0, 8, 0);
        return head;
    }

    /// <summary>Two things at the two ends of a line: the second as wide as
    /// it needs, the first what that leaves it.</summary>
    public static Grid TwoEnds(double gap, FrameworkElement first, FrameworkElement last)
    {
        var line = new Grid { ColumnSpacing = gap, Children = { first, last } };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(last, 1);
        return line;
    }

    /// <summary>A thin line across a card.</summary>
    public static Border Line() => new()
    {
        Height = 1,
        Margin = new Thickness(10, 5, 10, 5),
        Background = Theme.Brush("DividerStrokeColorDefaultBrush"),
    };

    // --- rows --------------------------------------------------------------

    /// <summary>A row of a card, lit under the pointer.</summary>
    public static Button Row(FrameworkElement content, double height, Action click)
    {
        Button row = Quiet(content, height, null, click);
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        row.VerticalContentAlignment = VerticalAlignment.Stretch;
        return row;
    }

    /// <summary>What a row holds, in columns: those that take what they need,
    /// and one (null) that takes the rest.</summary>
    public static Grid Columns(double gap, params (FrameworkElement Element, bool Fills)[] cells)
    {
        // Seen by the pointer all over, not only where something is drawn.
        var grid = new Grid { ColumnSpacing = gap, Padding = new Thickness(10, 0, 10, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        for (int column = 0; column < cells.Length; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = cells[column].Fills ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            cells[column].Element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[column].Element, column);
            grid.Children.Add(cells[column].Element);
        }
        return grid;
    }

    /// <summary>How tall a row of somebody (or a group) is, and their face in it.</summary>
    public const double PersonHeight = 52, Face = 36;

    /// <summary>A face, a name, a line under it, and what goes on the right.</summary>
    public static Grid Person(FrameworkElement face, FrameworkElement name, FrameworkElement? line, FrameworkElement? right)
    {
        var words = new StackPanel { Spacing = 1, Children = { name } };
        if (line is not null)
        {
            words.Children.Add(line);
        }
        return right is null
            ? Columns(12, (face, false), (words, true))
            : Columns(12, (face, false), (words, true), (right, false));
    }

    /// <summary>What somebody is ("Admin"), at the end of their row.</summary>
    public static Border Tag(string text) => new()
    {
        Height = 20,
        Padding = new Thickness(8, 0, 8, 1),
        CornerRadius = new CornerRadius(10),
        Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
        Child = Words(text, 12, second: true),
    };

    /// <summary>The rest of a list: a few of its faces, one over the other,
    /// and how many they are.</summary>
    public static Button More(IReadOnlyList<FrameworkElement> faces, string text, Action click)
    {
        Grid few = Few(faces, 24);
        few.Width = Math.Max(Face, few.Width);
        return Row(Columns(12, (few, false), (Words(text, 14, second: true), true)), 44, click);
    }

    /// <summary>A few faces, one over the other.</summary>
    /// <param name="size">How wide each of them is.</param>
    public static Grid Few(IReadOnlyList<FrameworkElement> faces, double size)
    {
        const double over = 8, ring = 2;
        var few = new Grid { Width = size + ((faces.Count - 1) * (size - over)), VerticalAlignment = VerticalAlignment.Center };
        for (int index = 0; index < faces.Count; index++)
        {
            few.Children.Add(new Border
            {
                // A ring of the pane's colour, cutting the one under it.
                Width = size + (2 * ring),
                Height = size + (2 * ring),
                Margin = new Thickness((index * (size - over)) - ring, 0, 0, 0),
                CornerRadius = new CornerRadius((size / 2) + ring),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = Theme.Brush("SolidBackgroundFillColorTertiaryBrush"),
                Child = faces[index],
            });
        }
        return few;
    }

    /// <summary>A setting: its icon and name, what it is at, and that it
    /// opens a page.</summary>
    /// <param name="shown">Before the value (the chat theme's colours).</param>
    public static Button Setting(string icon, string text, string value, Action click, out TextBlock valueText, FrameworkElement? shown = null)
    {
        valueText = Words(value, 13, second: true);
        TextBlock name = Words(text, 14);
        FrameworkElement end = FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, Ink2);
        FrameworkElement mark = FluentIcons.Make(icon, 18);
        return Row(shown is null
            ? Columns(12, (mark, false), (name, true), (valueText, false), (end, false))
            : Columns(12, (mark, false), (name, true), (shown, false), (valueText, false), (end, false)), 42, click);
    }

    /// <summary>Something that is so, not to be changed here.</summary>
    public static FrameworkElement Fact(string icon, string text, string value, string tip)
    {
        Grid row = Columns(12, (FluentIcons.Make(icon, 18), false), (Words(text, 14), true), (Words(value, 13, second: true), false));
        row.Height = 42;
        ToolTipService.SetToolTip(row, tip);
        return row;
    }

    /// <summary>Something done with the chat; <paramref name="danger"/>, in red.</summary>
    public static Button Deed(string icon, string text, bool danger, Action click)
    {
        Brush? ink = danger ? Danger : Ink;
        TextBlock name = Words(text, 14);
        name.Foreground = ink;
        return Row(Columns(12, (FluentIcons.Make(icon, 18, ink), false), (name, true)), 42, click);
    }

    /// <summary>Two rows side by side, as many times as it takes; one left
    /// over is as wide as two.</summary>
    public static Grid Pairs(IReadOnlyList<FrameworkElement> cells)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int index = 0; index < cells.Count; index++)
        {
            if (index % 2 == 0)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            Grid.SetRow(cells[index], index / 2);
            Grid.SetColumn(cells[index], index % 2);
            Grid.SetColumnSpan(cells[index], index % 2 == 0 && index == cells.Count - 1 ? 2 : 1);
            grid.Children.Add(cells[index]);
        }
        return grid;
    }
}

/// <summary>
/// A tile under the name in an info pane: an icon over a word. One that
/// stands for something that is on or off (muted) has the accent's soft
/// ground and ink while it is on.
/// </summary>
internal sealed class InfoTile
{
    private readonly Border _soft;
    private readonly TextBlock _words;
    private readonly Microsoft.UI.Xaml.Shapes.Path _icon;
    private readonly Brush? _accent;

    public Button View { get; }

    public bool On { get; private set; }

    /// <param name="accent">The ink it takes while it is on.</param>
    public InfoTile(string icon, string text, Action click, Brush? accent = null)
    {
        _accent = accent;
        FrameworkElement picture = FluentIcons.Make(icon, 20, 20, null, out _icon);
        _words = InfoPieces.Words(text, 12.5);
        _words.HorizontalAlignment = HorizontalAlignment.Center;
        // Never up to the tile's edges, and a word that is long in some
        // language smaller rather than cut.
        var fit = new Viewbox
        {
            Child = _words,
            StretchDirection = StretchDirection.DownOnly,
            MinHeight = 17,
            Margin = new Thickness(6, 0, 6, 0),
        };
        _soft = new Border { Background = accent, CornerRadius = new CornerRadius(7), Opacity = 0, IsHitTestVisible = false };
        View = new Button
        {
            Height = 60,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = new Grid
            {
                Children =
                {
                    _soft,
                    new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { picture, fit } },
                },
            },
        };
        View.Click += (_, _) => click();
        AutomationProperties.SetName(View, text);
        Cursors.Hand(View);
    }

    /// <summary>On or off, with the icon and word of that.</summary>
    public void Set(bool on, string icon, string text, bool still)
    {
        bool same = On == on;
        On = on;
        _icon.Data = ShapeOf(icon);
        _icon.Fill = on ? _accent : Theme.Brush("TextFillColorPrimaryBrush");
        _words.Text = text;
        _words.Foreground = _icon.Fill;
        AutomationProperties.SetName(View, text);
        double soft = on ? 0.16 : 0;
        if (still || same || !Motion.Enabled)
        {
            Motion.Cancel(_soft);
            _soft.Opacity = soft;
            return;
        }
        Motion.Fade(_soft, soft, Motion.Fast, Motion.DecelerateMin);
    }
}

/// <summary>
/// What somebody says about themselves, or a group's description, under the
/// name in an info pane: its first two lines, and the rest when asked for.
/// </summary>
internal sealed class InfoAbout
{
    private readonly int _first;
    private readonly TextBlock _text;
    private readonly TextBlock _word;
    private readonly Button _more;
    private bool _whole;

    public StackPanel View { get; }

    /// <param name="pencil">Beside "Show more", for whoever may change it.</param>
    /// <param name="start">In a row of a list, not under a name: it begins
    /// where the row's words do, and has more of its lines from the start.</param>
    public InfoAbout(string text, Button? pencil = null, bool start = false)
    {
        _first = start ? 4 : 2;
        _text = new TextBlock
        {
            FontSize = 13.5,
            LineHeight = 19,
            MaxLines = _first,
            TextAlignment = start ? TextAlignment.Left : TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
        };
        _word = InfoPieces.Words(Strings.T("Show more"), 13, second: true);
        _more = InfoPieces.Small(_word, Turn);
        _more.Visibility = Visibility.Collapsed;
        var under = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = start ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            Spacing = 2,
            Children = { _more },
        };
        if (pencil is not null)
        {
            under.Children.Add(pencil);
        }
        _text.IsTextTrimmedChanged += (_, _) =>
        {
            if (!_whole)
            {
                _more.Visibility = _text.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        if (start)
        {
            // Its words under the text's own.
            under.Margin = new Thickness(-10, 0, 0, 0);
        }
        View = new StackPanel { Spacing = 2, Margin = start ? new Thickness(0) : new Thickness(18, 10, 18, 0), Children = { _text, under } };
        Text = text;
    }

    /// <summary>Whether there is more of it is known before it is on screen,
    /// for what opens as high as it will be.</summary>
    /// <param name="width">How wide it will be.</param>
    public void Settle(double width)
    {
        if (_whole || width <= 0)
        {
            return;
        }
        double High(int lines)
        {
            _text.MaxLines = lines;
            _text.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            return _text.DesiredSize.Height;
        }
        double all = High(0);
        _more.Visibility = all > High(_first) + 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Nothing of it is shown while it is empty.</summary>
    public string Text
    {
        set
        {
            if (_whole && value != _text.Text)
            {
                // Other words start at their first lines, as these did; if
                // they are cut there, it is told of (IsTextTrimmedChanged).
                _whole = false;
                _text.MaxLines = _first;
                _word.Text = Strings.T("Show more");
                _more.Visibility = Visibility.Collapsed;
            }
            _text.Text = value;
            View.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void Turn() => Motion.Reflow(_text, () =>
    {
        _whole = !_whole;
        _text.MaxLines = _whole ? 0 : _first;
        _word.Text = _whole ? Strings.T("Show less") : Strings.T("Show more");
    });
}
