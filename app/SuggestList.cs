using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>What a row of a <see cref="SuggestList"/> shows.</summary>
/// <param name="Picture">What stands before the words (an emoji, somebody's
/// picture), made only once the row is seen; none for a quick reply.</param>
/// <param name="Text">The words.</param>
/// <param name="Matched">The parts of them that were typed, picked out.</param>
/// <param name="Beside">What is said of them, paler: at the row's far side,
/// or, with <paramref name="Follows"/>, right after them.</param>
internal sealed record SuggestRow(
    Func<FrameworkElement>? Picture,
    string Text,
    IEnumerable<(int Start, int Length)>? Matched,
    string Beside,
    bool Follows = false);

/// <summary>
/// The list that comes up while typing: emoji for ":", people for "@", quick
/// replies for "/". A narrow card just above what is typed, that rises in; its
/// rows marked as the chat list marks its own, the picked one on a soft ground
/// with the accent bar at its side. Its ground is solid: acrylic took on the
/// colour of the message behind it, in patches. Only the rows seen are made, a
/// group's thousand people or not. The typing goes on in the text box
/// meanwhile: the list never takes the keyboard, its owner hands it the keys.
/// </summary>
internal sealed class SuggestList
{
    private const double RowHeight = 40;
    private const int RowsSeen = 6;
    /// <summary>Rows kept made above and below the ones seen, for a scroll to
    /// have something to show before its event comes.</summary>
    private const int RowsBeyond = 6;
    private const double Widest = 380;
    /// <summary>The nearest it comes to the sides of what it is in.</summary>
    private const double Side = 16;
    /// <summary>How far before the ":" it starts, for its emoji to stand over it.</summary>
    private const double Before = 14;

    /// <summary>A row made, moved to another place when its words are found
    /// there next (somebody's picture isn't loaded again).</summary>
    private sealed class Row
    {
        public required Grid Element;
        public required Border Ground;
        public required Border Bar;
        public required TextBlock Text;
        public required TextBlock Beside;
        public int Place;
        public bool Picked;
        public bool Under;
    }

    private readonly Action<int> _picked;
    private readonly Dictionary<string, Row> _made = new();
    private Grid _rows = new();
    private ScrollViewer _scroll = new();
    /// <summary>How far down the rows are laid out for.</summary>
    private double _top;
    private string _kind = "";
    private IReadOnlyList<string> _keys = Array.Empty<string>();
    private Func<int, SuggestRow> _row = _ => throw new InvalidOperationException();
    private TextBox? _box;
    private int _at;
    /// <summary>What it is in: it keeps to its sides as the window is resized.</summary>
    private FrameworkElement? _around;

    /// <param name="picked">A row was clicked: its place.</param>
    public SuggestList(Action<int> picked)
    {
        _picked = picked;
        Card = new Border
        {
            Padding = new Thickness(4),
            Margin = new Thickness(Side, 0, 0, 6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush"),
            Background = Res<Brush>("SolidBackgroundFillColorQuarternaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Translation = new System.Numerics.Vector3(0, 0, 32),
            Shadow = new ThemeShadow(),
        };
        // Being clicked, though the row that is may have handled it.
        Card.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Pressed = true), true);
        Card.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            Pressed = false;
            // Its scroll bar moved, say: the typing goes on where it was.
            _box?.Focus(FocusState.Programmatic);
        }), true);
        Card.PointerExited += (_, _) => Pressed = false;
        Card.PointerCanceled += (_, _) => Pressed = false;
        Card.PointerCaptureLost += (_, _) => Pressed = false;
    }

    /// <summary>The list itself, to be put over the bottom of what it is in.</summary>
    public Border Card { get; }

    public bool Open => Card.Visibility == Visibility.Visible;

    /// <summary>The picked row's place.</summary>
    public int Selected { get; private set; }

    /// <summary>The mouse is down on it: the text box losing the keyboard to
    /// that click isn't it being left.</summary>
    public bool Pressed { get; private set; }

    /// <summary>Shows these, over the character of the text box they are
    /// about. The same ones again keep the row picked; others start at the
    /// first.</summary>
    /// <param name="kind">What the list is of; another kind comes in anew.</param>
    /// <param name="keys">Each row, by what tells it from the others.</param>
    /// <param name="row">What the row at a place shows, asked once it is seen.</param>
    public void Show(string kind, IReadOnlyList<string> keys, Func<int, SuggestRow> row, TextBox box, int at)
    {
        bool anew = !Open || kind != _kind;
        bool same = !anew && keys.SequenceEqual(_keys);
        bool elsewhere = anew || box != _box || at != _at;
        (_kind, _keys, _row, _box, _at) = (kind, keys, row, box, at);
        if (anew)
        {
            Clear();
        }
        if (!same)
        {
            Selected = 0;
            _rows.Height = keys.Count * RowHeight;
            _scroll.Height = Math.Min(keys.Count, RowsSeen) * RowHeight;
            if (_top > 0)
            {
                _top = 0;
                _scroll.ChangeView(null, 0, null, true);
            }
        }
        Lay(anew: true);
        if (elsewhere)
        {
            Place();
            // Once more when the letter just typed has been laid out.
            Card.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (Open)
                {
                    Place();
                }
            });
        }
        if (anew)
        {
            Card.Visibility = Visibility.Visible;
            Motion.SlideUp(Card);
        }
    }

    public void Hide()
    {
        if (!Open)
        {
            return;
        }
        Motion.Cancel(Card);
        Card.Visibility = Visibility.Collapsed;
        Pressed = false;
        _keys = Array.Empty<string>();
    }

    /// <summary>The picked row moved up or down, round the ends, and kept in
    /// view.</summary>
    public void Move(int by)
    {
        if (_keys.Count == 0)
        {
            return;
        }
        Selected = (Selected + by + _keys.Count) % _keys.Count;
        double top = Selected * RowHeight;
        double seen = _scroll.Height;
        double to = top < _top ? top : top + RowHeight > _top + seen ? top + RowHeight - seen : _top;
        if (to != _top)
        {
            _top = to;
            _scroll.ChangeView(null, to, null, true);
        }
        Lay(anew: false);
    }

    /// <summary>Nothing in it, and a scroller of its own at the top: one
    /// hidden while scrolled down can't be sent back up.</summary>
    private void Clear()
    {
        _made.Clear();
        _top = 0;
        _rows = new Grid { VerticalAlignment = VerticalAlignment.Top };
        var scroll = new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowFocusOnInteraction = false,
            IsTabStop = false,
        };
        scroll.ViewChanged += (_, _) =>
        {
            if (scroll == _scroll && Math.Abs(scroll.VerticalOffset - _top) > 0.5)
            {
                _top = scroll.VerticalOffset;
                Lay(anew: false);
            }
        };
        _scroll = scroll;
        Card.Child = scroll;
    }

    /// <summary>The rows about where it is scrolled to: those still wanted
    /// moved to their place, the missing ones made, the rest let go.</summary>
    /// <param name="anew">Their words are said again (others were typed).</param>
    private void Lay(bool anew)
    {
        int first = Math.Max(0, (int)(_top / RowHeight) - RowsBeyond);
        int end = Math.Min(_keys.Count, (int)(_top / RowHeight) + RowsSeen + 1 + RowsBeyond);
        var wanted = new HashSet<string>();
        for (int i = first; i < end; i++)
        {
            wanted.Add(_keys[i]);
        }
        foreach (string gone in _made.Keys.Where(key => !wanted.Contains(key)).ToList())
        {
            _rows.Children.Remove(_made[gone].Element);
            _made.Remove(gone);
        }
        for (int i = first; i < end; i++)
        {
            bool made = _made.TryGetValue(_keys[i], out Row? row);
            if (!made)
            {
                SuggestRow shown = _row(i);
                row = Make(shown);
                Say(row, shown);
                _made[_keys[i]] = row;
                _rows.Children.Add(row.Element);
            }
            else if (anew)
            {
                Say(row!, _row(i));
            }
            row!.Place = i;
            row.Element.Margin = new Thickness(0, i * RowHeight, 0, 0);
            Mark(row, still: !made || anew);
        }
    }

    private Row Make(SuggestRow shown)
    {
        var ground = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Opacity = 0,
        };
        // The chat list's own mark: as wide, as tall, as round.
        var bar = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(1.5),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform { ScaleY = 0 },
        };
        var text = new TextBlock
        {
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var beside = new TextBlock
        {
            FontSize = 12.5,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var line = new Grid { ColumnSpacing = 12, Margin = new Thickness(12, 0, 12, 0) };
        var narrow = new ColumnDefinition { Width = GridLength.Auto };
        var wide = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        if (shown.Picture is not null)
        {
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(shown.Picture());
        }
        int column = line.ColumnDefinitions.Count;
        line.ColumnDefinitions.Add(shown.Follows ? narrow : wide);
        line.ColumnDefinitions.Add(shown.Follows ? wide : narrow);
        (shown.Follows ? text : beside).MaxWidth = 170;
        Grid.SetColumn(text, column);
        Grid.SetColumn(beside, column + 1);
        line.Children.Add(text);
        line.Children.Add(beside);
        var element = new Grid
        {
            Height = RowHeight,
            VerticalAlignment = VerticalAlignment.Top,
            // Not null: the mouse is over the row between its words too.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        element.Children.Add(ground);
        element.Children.Add(bar);
        element.Children.Add(line);
        var row = new Row { Element = element, Ground = ground, Bar = bar, Text = text, Beside = beside };
        element.PointerEntered += (_, _) =>
        {
            row.Under = true;
            Mark(row, still: false);
        };
        element.PointerExited += (_, _) =>
        {
            row.Under = false;
            Mark(row, still: false);
        };
        element.Tapped += (_, args) =>
        {
            args.Handled = true;
            Selected = row.Place;
            _picked(row.Place);
        };
        Cursors.Hand(element);
        return row;
    }

    private static void Say(Row row, SuggestRow shown)
    {
        row.Text.Inlines.Clear();
        AddPickedOut(row.Text, shown.Text, (shown.Matched ?? Array.Empty<(int, int)>()).OrderBy(span => span.Item1));
        row.Beside.Text = shown.Beside;
        row.Beside.Visibility = shown.Beside.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Element, shown.Beside.Length > 0 ? shown.Text + ", " + shown.Beside : shown.Text);
    }

    /// <summary>The row's ground and accent bar, as it is picked, under the
    /// mouse, or neither.</summary>
    private void Mark(Row row, bool still)
    {
        bool picked = row.Place == Selected;
        row.Ground.Opacity = picked || row.Under ? 1 : 0;
        if (picked != row.Picked)
        {
            row.Picked = picked;
            Motion.Grow(row.Bar, picked, still);
        }
    }

    private void Resized(object sender, SizeChangedEventArgs args)
    {
        if (Open)
        {
            Place();
        }
    }

    /// <summary>As wide as there is room for, over the character it is
    /// about.</summary>
    private void Place()
    {
        if (_box is not { IsLoaded: true } || Card.Parent is not FrameworkElement around || around.ActualWidth <= Side * 2)
        {
            return;
        }
        if (around != _around)
        {
            if (_around is not null)
            {
                _around.SizeChanged -= Resized;
            }
            _around = around;
            around.SizeChanged += Resized;
        }
        double width = Math.Min(Widest, around.ActualWidth - Side * 2);
        double left = Side;
        // Where a letter is, is told from the corner of what scrolls in the box.
        if (_at < _box.Text.Length && Descendant<ScrollContentPresenter>(_box) is { ActualWidth: > 0 } inside)
        {
            Rect letter = _box.GetRectFromCharacterIndex(_at, false);
            left = inside.TransformToVisual(around).TransformPoint(new Point(letter.X, 0)).X - Before;
        }
        Card.Width = width;
        Card.Margin = new Thickness(Math.Max(Side, Math.Min(left, around.ActualWidth - Side - width)), 0, 0, Card.Margin.Bottom);
    }
}
