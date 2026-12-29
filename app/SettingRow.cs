using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A setting on its page: what it is called, a word on what it does under
/// that, and at its end what changes it (a switch, a choice). Where there is
/// no room for that beside the words, it goes under them. One found by the
/// search is lit for a moment, to be seen among the others.
/// </summary>
internal sealed class SettingRow
{
    /// <summary>Its least height, and that of one with nothing under its name
    /// in a long list (the shortcuts).</summary>
    public const double High = 48, Slim = 38;
    /// <summary>The words' least width beside what is at the end.</summary>
    private const double Least = 170;
    /// <summary>One that waits for another setting.</summary>
    private const double Faint = 0.45;

    private readonly Border _lit;
    private readonly Grid _line;
    private readonly TextBlock _under;
    private readonly FrameworkElement? _end;
    private double _endWide;
    private bool _below;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _litFor;

    public Grid View { get; }

    /// <summary>The row itself, when a click anywhere on it does something.</summary>
    public Button? Button { get; }

    /// <param name="end">What is at its end.</param>
    /// <param name="lead">Before its words: a face, an icon.</param>
    /// <param name="click">What a click anywhere on it does.</param>
    public SettingRow(string name, string under, FrameworkElement? end, FrameworkElement? lead = null, Action? click = null, double high = High)
    {
        TextBlock called = InfoPieces.Words(name, 14);
        called.TextWrapping = TextWrapping.Wrap;
        called.LineHeight = 20;
        _under = InfoPieces.Words("", 12.5, second: true);
        _under.TextWrapping = TextWrapping.Wrap;
        _under.TextTrimming = TextTrimming.None;
        _under.LineHeight = 17;
        Under = under;
        var words = new StackPanel { Spacing = 1, Children = { called, _under } };
        _end = end;
        var cells = new List<(FrameworkElement, bool)>();
        if (lead is not null)
        {
            cells.Add((lead, false));
        }
        cells.Add((words, true));
        if (end is not null)
        {
            cells.Add((end, false));
        }
        _line = InfoPieces.Columns(16, cells.ToArray());
        double sides = high < High ? 4 : 7;
        _line.Padding = new Thickness(10, sides, 10, sides);
        _line.MinHeight = high;
        if (end is not null)
        {
            _line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _line.SizeChanged += (_, args) => Settle(args.NewSize.Width);
        }
        _lit = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        FrameworkElement seen = _line;
        if (click is not null)
        {
            Button = InfoPieces.Row(_line, double.NaN, click);
            AutomationProperties.SetName(Button, name);
            seen = Button;
        }
        View = new Grid { Margin = new Thickness(6, 0, 6, 0), Children = { _lit, seen } };
    }

    /// <summary>The words under its name; empty, there are none.</summary>
    public string Under
    {
        set
        {
            _under.Text = value;
            _under.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Whether it does anything now, or waits for another setting.</summary>
    public bool Able
    {
        set
        {
            _line.Opacity = value ? 1 : Faint;
            _line.IsHitTestVisible = value;
        }
    }

    /// <summary>What is at the end goes under the words, or back beside them,
    /// as there is room.</summary>
    private void Settle(double width)
    {
        if (_end is null || width <= 0)
        {
            return;
        }
        if (!_below)
        {
            _endWide = _end.DesiredSize.Width;
        }
        bool below = _endWide > 0 && width - _endWide < Least;
        if (below == _below)
        {
            return;
        }
        _below = below;
        int last = _line.ColumnDefinitions.Count - 1;
        Grid.SetRow(_end, below ? 1 : 0);
        Grid.SetColumn(_end, below ? last - 1 : last);
        _end.HorizontalAlignment = below ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _line.RowSpacing = below ? 8 : 0;
    }

    /// <summary>Lit for a moment: this is the one that was looked for.</summary>
    public void Light()
    {
        Motion.Fade(_lit, 0.18, Motion.Normal, Motion.DecelerateMid);
        if (_litFor is null)
        {
            _litFor = View.DispatcherQueue.CreateTimer();
            _litFor.Interval = TimeSpan.FromMilliseconds(1600);
            _litFor.IsRepeating = false;
            _litFor.Tick += (_, _) => Motion.Fade(_lit, 0, Motion.Slower, Motion.EasyEase);
        }
        _litFor.Stop();
        _litFor.Start();
    }
}

/// <summary>
/// One of several, a list of which opens from it: what is chosen now, and
/// that there is a list. WinUI's own box for this opens a list of another
/// look than every menu here has.
/// </summary>
internal sealed class ValuePick
{
    private readonly string _name;
    private readonly Func<IReadOnlyList<(string Key, string Name)>> _choices;
    private readonly Func<string> _now;
    private readonly TextBlock _words;

    public Button View { get; }

    /// <param name="name">What is chosen, for a screen reader.</param>
    /// <param name="choices">Asked again each time the list opens.</param>
    /// <param name="last">Under them, what isn't one of them ("Choose a file…").</param>
    /// <param name="opens">One that asks for more ("My contacts except…"): it
    /// does so again when it is picked again, to change what was said.</param>
    public ValuePick(string name, Func<IReadOnlyList<(string Key, string Name)>> choices, Func<string> now, Action<string> pick,
        (string Words, Action Do)? last = null, string? opens = null)
    {
        _name = name;
        _choices = choices;
        _now = now;
        _words = InfoPieces.Words("", 13.5);
        _words.MaxWidth = 210;
        View = new Button
        {
            Height = 32,
            MinWidth = 0,
            Padding = new Thickness(12, 0, 10, 0),
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { _words, FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 12, Theme.Brush("TextFillColorSecondaryBrush")) },
            },
        };
        Cursors.Hand(View);
        View.Click += (_, _) =>
        {
            MenuFlyout menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
            string at = _now();
            foreach ((string key, string choice) in _choices())
            {
                var item = new MenuFlyoutItem { Text = choice, Icon = key == at ? new FontIcon { Glyph = "\uE73E" } : null };
                AutomationProperties.SetItemStatus(item, key == at ? Strings.T("Selected") : "");
                item.Click += (_, _) =>
                {
                    if (key != _now() || key == opens)
                    {
                        pick(key);
                    }
                    Show();
                };
                menu.Items.Add(item);
            }
            if (last is { } other)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                var item = new MenuFlyoutItem { Text = other.Words };
                item.Click += (_, _) => other.Do();
                menu.Items.Add(item);
            }
            menu.ShowAt(View);
        };
        Show();
    }

    /// <summary>A longer name is cut there.</summary>
    public double Widest
    {
        set => _words.MaxWidth = Math.Max(24, value);
    }

    /// <summary>The one chosen now, by its name.</summary>
    public void Show()
    {
        string at = _now();
        string value = _choices().FirstOrDefault(choice => choice.Key == at).Name ?? "";
        _words.Text = value;
        AutomationProperties.SetName(View, value.Length > 0 ? $"{_name}: {value}" : _name);
    }
}

/// <summary>
/// A word that is on or off, among others like it (which files come by
/// themselves, a colour that has a name): the accent's soft ground and ink
/// while it is on.
/// </summary>
internal sealed class Chip
{
    private const double High = 30;

    private readonly string _name;
    private readonly Border _soft;
    private readonly Border _ground;
    private readonly TextBlock _words;
    private readonly Microsoft.UI.Xaml.Shapes.Path? _icon;

    public Button View { get; }

    /// <param name="icon">Before the word, one of <see cref="FluentIcons"/>, in its colour.</param>
    public Chip(string name, string icon, Action click)
        : this(name, click, FluentIcons.Make(icon, 16, 20, Theme.Brush("TextFillColorSecondaryBrush"), out Microsoft.UI.Xaml.Shapes.Path shape), 6) =>
        _icon = shape;

    /// <param name="mark">Before the word: the colour it stands for.</param>
    /// <param name="apart">Between the two.</param>
    public Chip(string name, Action click, FrameworkElement? mark = null, double apart = 8)
    {
        _name = name;
        _words = InfoPieces.Words(name, 13, second: true);
        var inside = new StackPanel { Orientation = Orientation.Horizontal, Spacing = apart, Margin = new Thickness(mark is null ? 12 : 8, 0, 12, 0) };
        if (mark is not null)
        {
            inside.Children.Add(mark);
        }
        inside.Children.Add(_words);
        _ground = new Border
        {
            CornerRadius = new CornerRadius(High / 2),
            BorderThickness = new Thickness(1),
            Background = PanelSearch.Ground,
            BorderBrush = PanelSearch.Line,
            IsHitTestVisible = false,
        };
        _soft = new Border
        {
            CornerRadius = new CornerRadius(High / 2),
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        View = InfoPieces.Quiet(new Grid { Children = { _ground, _soft, inside } }, High, null, click);
        View.CornerRadius = new CornerRadius(High / 2);
        View.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        View.VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetName(View, name);
    }

    public bool On { get; private set; }

    /// <param name="still">As it stands from the start, not a change to see.</param>
    public void Set(bool on, bool still = false)
    {
        bool same = On == on;
        On = on;
        _words.Foreground = Theme.Brush(on ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        if (_icon is not null)
        {
            _icon.Fill = _words.Foreground;
        }
        _ground.BorderBrush = on ? Theme.Brush("AccentFillColorDefaultBrush") : PanelSearch.Line;
        AutomationProperties.SetName(View, on ? $"{_name}, {Strings.T("Selected")}" : _name);
        double soft = on ? 0.16 : 0;
        if (same || still || !Motion.Enabled)
        {
            Motion.Cancel(_soft);
            _soft.Opacity = soft;
        }
        else
        {
            Motion.Fade(_soft, soft, Motion.Fast, Motion.DecelerateMin);
        }
    }
}

/// <summary>Keys of the keyboard, drawn as keys.</summary>
internal static class KeyCaps
{
    public static StackPanel Row(IEnumerable<string> keys)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        Fill(row, keys);
        return row;
    }

    public static void Fill(StackPanel row, IEnumerable<string> keys)
    {
        row.Children.Clear();
        foreach (string key in keys)
        {
            TextBlock words = InfoPieces.Words(key, 12.5);
            words.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(Cap(words, 26, 7));
        }
    }

    /// <summary>One key, with a word or an icon on it.</summary>
    /// <param name="side">Left free at its left and right.</param>
    public static Border Cap(FrameworkElement on, double size, double side) => new()
    {
        Height = size,
        MinWidth = size,
        Padding = new Thickness(side, 0, side, 1),
        CornerRadius = new CornerRadius(5),
        // Its lower edge is thicker: it stands out as a key does.
        BorderThickness = new Thickness(1, 1, 1, 2),
        Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Theme.Brush("ControlStrokeColorDefaultBrush"),
        Child = on,
    };
}
