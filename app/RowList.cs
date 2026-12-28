using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>A row of a <see cref="RowList"/> or of <see cref="KeptRows"/>.</summary>
/// <param name="key">Whose row it is: the same one in the next list.</param>
/// <param name="look">All that is seen on it, in words: as long as that is
/// the same, what was made for it stays.</param>
/// <param name="make">Makes what is seen on it.</param>
/// <param name="click">What a click on it does; none for a heading.</param>
/// <param name="name">What a screen reader says.</param>
/// <param name="live">What is on it is clicked, not the row itself.</param>
/// <param name="words">What is picked out on it: other words, and only
/// <paramref name="say"/> is asked again, the rest of it (its picture) left as
/// it is.</param>
/// <param name="say">Writes what those words are picked out in.</param>
internal sealed partial class ListRow(string key, string look, Func<FrameworkElement> make, Action? click = null, string name = "", bool live = false,
    string words = "", Action<string>? say = null)
{
    public string Key { get; } = key;

    public string Look { get; } = look;

    public Func<FrameworkElement> Make { get; } = make;

    public Action? Click { get; private set; } = click;

    private string _words = words;

    /// <summary>What is seen on it, with its words picked out.</summary>
    public FrameworkElement Made()
    {
        FrameworkElement made = Make();
        say?.Invoke(_words);
        return made;
    }

    /// <summary>The same row in the next list: its words are those now, and so
    /// is what a click does.</summary>
    /// <returns>The words are others.</returns>
    public bool Renew(ListRow next)
    {
        Click = next.Click;
        bool other = _words != next._words;
        _words = next._words;
        return other;
    }

    public void SayAgain() => say?.Invoke(_words);

    public string Name { get; } = name;

    public bool Live { get; } = live;
}

/// <summary>
/// A long list of rows that are each made by code (the calls, those to call).
/// Only the ones on screen are ever made, and shown again with new contents
/// only those that changed are made again: every visit to a section made all
/// of its rows anew, which held the window still for a third of a second and
/// made every picture in it blink.
/// </summary>
internal sealed class RowList
{
    private ObservableCollection<ListRow> _rows = new();
    private readonly bool _marks;
    private readonly bool _bare;
    private string? _marked;
    /// <summary>The containers that aren't lit under the pointer: what is on
    /// their row is clicked, not the row.</summary>
    private readonly HashSet<DependencyObject> _unlit = new();

    /// <param name="marks">One of the rows can be the one shown beside it,
    /// lit as the open chat's is.</param>
    /// <param name="bare">The rows are as high and as wide as what is on them.</param>
    public RowList(bool marks, bool bare = false)
    {
        _marks = marks;
        _bare = bare;
        View = new ListView
        {
            SelectionMode = marks ? ListViewSelectionMode.Single : ListViewSelectionMode.None,
            // The arrow keys only go through them.
            SingleSelectionFollowsFocus = false,
            IsItemClickEnabled = true,
            Padding = new Thickness(0, 0, 0, 16),
            ItemContainerTransitions = new TransitionCollection(),
            // At its top it stays there, a new row first in it showing.
            ItemsPanel = Xaml.Load<ItemsPanelTemplate>(
                "<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
                "<ItemsStackPanel CacheLength=\"1\" ItemsUpdatingScrollMode=\"KeepScrollOffset\"/>" +
                "</ItemsPanelTemplate>"),
            ItemTemplate = Xaml.Load<DataTemplate>(
                "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></DataTemplate>"),
            ItemsSource = _rows,
        };
        View.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not ListRow row || args.ItemContainer.ContentTemplateRoot is not Grid cell)
            {
                return;
            }
            if (_bare && args.ItemContainer.MinHeight > 0)
            {
                args.ItemContainer.MinHeight = 0;
                args.ItemContainer.Padding = new Thickness(0);
                args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            }
            bool clicks = row.Click is not null;
            args.ItemContainer.IsHitTestVisible = clicks || row.Live;
            Lit(args.ItemContainer, clicks || !row.Live);
            args.ItemContainer.IsTabStop = clicks;
            AutomationProperties.SetName(args.ItemContainer, row.Name);
            if (!ReferenceEquals(cell.Tag, row))
            {
                Fill(cell, row);
            }
        };
        // What is on a row that isn't one to pick (a few faces, a card) was
        // clicked beside: WinUI lights it all the same.
        View.SelectionChanged += (_, _) =>
        {
            if (View.SelectedItem is ListRow { Click: null })
            {
                Mark();
            }
        };
        View.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is ListRow { Click: { } click })
            {
                click();
            }
        };
    }

    /// <summary>Whether a container is lit under the pointer, as WinUI's are.</summary>
    private void Lit(DependencyObject container, bool lit)
    {
        if (_unlit.Contains(container) != lit || VisualTreeHelper.GetChildrenCount(container) == 0
            || VisualTreeHelper.GetChild(container, 0) is not ListViewItemPresenter surface)
        {
            return;
        }
        if (lit)
        {
            _unlit.Remove(container);
            surface.PointerOverBackground = Theme.Brush("SubtleFillColorSecondaryBrush");
            surface.PressedBackground = Theme.Brush("SubtleFillColorTertiaryBrush");
        }
        else
        {
            _unlit.Add(container);
            surface.PointerOverBackground = surface.PressedBackground = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    public ListView View { get; }

    /// <summary>The key of the row lit, whether it is in the list or not.</summary>
    public string? Marked
    {
        get => _marked;
        set
        {
            _marked = value;
            Mark();
        }
    }

    /// <summary>Rows on their way out (<see cref="Close"/>).</summary>
    private Storyboard? _closing;
    private readonly HashSet<string> _closed = new();

    public void Show(IEnumerable<ListRow> rows)
    {
        _closing?.Stop();
        _closing = null;
        _closed.Clear();
        var known = new Dictionary<(string, string), ListRow>();
        foreach (ListRow row in _rows)
        {
            known[(row.Key, row.Look)] = row;
        }
        int kept = 0;
        var now = new List<ListRow>();
        var said = new List<ListRow>();
        foreach (ListRow row in rows)
        {
            if (known.Remove((row.Key, row.Look), out ListRow? same))
            {
                kept++;
                now.Add(same);
                if (same.Renew(row))
                {
                    said.Add(same);
                }
            }
            else
            {
                now.Add(row);
            }
        }
        foreach (ListRow row in said)
        {
            // Those not on screen say it as they are made.
            if (View.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: Grid cell } && ReferenceEquals(cell.Tag, row))
            {
                row.SayAgain();
            }
        }
        if (now.Count == _rows.Count && kept == now.Count && now.Zip(_rows).All(pair => ReferenceEquals(pair.First, pair.Second)))
        {
            return;
        }
        if (kept * 2 < Math.Max(now.Count, _rows.Count))
        {
            // Another list altogether (the first one, or one searched): all
            // at once, rather than told of row by row.
            View.ItemsSource = _rows = new ObservableCollection<ListRow>(now);
        }
        else
        {
            ListOrder.Apply(_rows, now, keep: null);
        }
        Mark();
    }

    /// <summary>These rows close up, those under them following, and
    /// <paramref name="then"/> they are to be left out of the list. At once for
    /// those not on screen.</summary>
    public void Close(IEnumerable<string> keys, Action then)
    {
        // Those still closing go on with these, from their whole height.
        _closing?.Stop();
        _closed.UnionWith(keys);
        List<ListViewItem> going = _rows.Where(row => _closed.Contains(row.Key))
            .Select(row => View.ContainerFromItem(row)).OfType<ListViewItem>().Where(row => row.ActualHeight > 0).ToList();
        if (going.Count == 0 || !Motion.Enabled)
        {
            then();
            return;
        }
        var storyboard = new Storyboard();
        foreach (ListViewItem row in going)
        {
            storyboard.Children.Add(Motion.Tween(row, "Height", row.ActualHeight, 0, Motion.Gentle, Motion.DecelerateMax, layout: true));
            storyboard.Children.Add(Motion.Tween(row, "Opacity", 1, 0, Motion.Fast, Motion.DecelerateMin));
        }
        storyboard.Completed += (_, _) =>
        {
            // The containers are used again: left as they were.
            storyboard.Stop();
            if (ReferenceEquals(_closing, storyboard))
            {
                then();
            }
        };
        _closing = storyboard;
        storyboard.Begin();
    }

    /// <summary>Scrolled as little as it takes to see that row.</summary>
    public void See(string key)
    {
        if (_rows.FirstOrDefault(row => row.Key == key) is ListRow row)
        {
            View.ScrollIntoView(row);
        }
    }

    /// <summary>Back at its top: what it lists is something else.</summary>
    public void ToTop()
    {
        if (_rows.Count > 0)
        {
            View.ScrollIntoView(_rows[0]);
        }
    }

    /// <summary>The next row that can be clicked is lit, or the one before.</summary>
    public void Step(int way)
    {
        int at = _rows.ToList().FindIndex(row => row.Key == _marked);
        for (int index = at < 0 ? (way > 0 ? 0 : -1) : at + way; index >= 0 && index < _rows.Count; index += way)
        {
            if (_rows[index].Click is null)
            {
                continue;
            }
            Marked = _rows[index].Key;
            if (_rows.Take(index).Any(row => row.Click is not null))
            {
                View.ScrollIntoView(_rows[index]);
            }
            else
            {
                // The first: the heading over it too.
                ToTop();
            }
            return;
        }
    }

    /// <summary>As a click on the row lit, or on the first.</summary>
    /// <returns>There is one.</returns>
    public bool Open()
    {
        ListRow? row = _rows.FirstOrDefault(row => row.Key == _marked && row.Click is not null) ?? _rows.FirstOrDefault(row => row.Click is not null);
        row?.Click?.Invoke();
        return row is not null;
    }

    /// <summary>Those rows made again where they are, their picture another now.</summary>
    public void Redraw(Predicate<ListRow> which)
    {
        foreach (ListRow row in _rows)
        {
            if (which(row) && View.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: Grid cell } && ReferenceEquals(cell.Tag, row))
            {
                Fill(cell, row);
            }
        }
    }

    private static void Fill(Grid cell, ListRow row)
    {
        cell.Tag = row;
        cell.Children.Clear();
        cell.Children.Add(row.Made());
    }

    private void Mark()
    {
        if (!_marks)
        {
            return;
        }
        ListRow? lit = _marked is null ? null : _rows.FirstOrDefault(row => row.Key == _marked);
        if (!ReferenceEquals(View.SelectedItem, lit))
        {
            View.SelectedItem = lit;
        }
    }
}

/// <summary>A short column of rows, filled again and again as what they show
/// changes: a row that would look the same stays the one it is, picture and
/// all, and only the others are made.</summary>
internal sealed class KeptRows(StackPanel panel)
{
    private List<(ListRow Row, FrameworkElement Made)> _rows = new();

    /// <summary>What is made of the rows now.</summary>
    public IEnumerable<FrameworkElement> Made => _rows.Select(row => row.Made);

    /// <returns>The rows that were made just now.</returns>
    public List<FrameworkElement> Show(IEnumerable<ListRow> rows)
    {
        var known = new Dictionary<(string, string), FrameworkElement>();
        foreach ((ListRow row, FrameworkElement made) in _rows)
        {
            known[(row.Key, row.Look)] = made;
        }
        var now = new List<(ListRow, FrameworkElement)>();
        var fresh = new List<FrameworkElement>();
        foreach (ListRow row in rows)
        {
            if (!known.Remove((row.Key, row.Look), out FrameworkElement? made))
            {
                made = row.Made();
                fresh.Add(made);
            }
            now.Add((row, made));
        }
        var stay = now.Select(row => row.Item2).ToHashSet();
        foreach ((_, FrameworkElement made) in _rows)
        {
            if (!stay.Contains(made))
            {
                panel.Children.Remove(made);
            }
        }
        for (int index = 0; index < now.Count; index++)
        {
            FrameworkElement made = now[index].Item2;
            if (index < panel.Children.Count && ReferenceEquals(panel.Children[index], made))
            {
                continue;
            }
            panel.Children.Remove(made);
            panel.Children.Insert(index, made);
        }
        _rows = now;
        return fresh;
    }
}
