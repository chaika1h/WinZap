using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>A row of a <see cref="PeopleList"/>.</summary>
/// <param name="Id">Whose it is, or which of the window's own deeds.</param>
/// <param name="Group">Without a picture it has a group's icon.</param>
/// <param name="Under">A line under the name.</param>
/// <param name="Verified">With WhatsApp's badge after the name.</param>
/// <param name="Icon">A deed's, in a picture's place (one of <see cref="FluentIcons"/>).</param>
/// <param name="Heading">Only words, over the rows under them.</param>
/// <param name="Off">There to be seen, not to be picked (in the group already).</param>
/// <param name="Count">Unread messages, at its end.</param>
internal sealed partial record PersonRow(
    string Id, string Name, bool Group = false, string Under = "", bool Verified = false, string Icon = "", bool Heading = false,
    bool Off = false, int Count = 0)
{
    public bool Pickable => !Heading && !Off;
}

/// <summary>
/// The people and chats to pick from, in every window that asks for some
/// (<see cref="PeopleWindow"/>, New chat). Several are ticked, or a click on
/// one is all there is; the arrow keys and Enter pick from the search box.
/// Only the rows on screen are ever made, each filled as it comes there (its
/// picture a moment after its words, so that rows rushed past ask for none),
/// and the rows are left alone when they would be the same again: with all of
/// them made before the window showed, and once more as the address book came,
/// a window opened late and stuttered.
/// </summary>
internal sealed class PeopleList
{
    private const double Face = 40, RowHigh = 52;
    /// <summary>How many rows rise in as the list first shows.</summary>
    private const int Risers = 12;

    private readonly Action<PersonPicture, PersonRow> _face;
    private readonly bool _many;
    private readonly List<PersonRow> _chosen = new();
    private List<PersonRow> _rows = new();
    /// <summary>The row Enter picks, from the search box.</summary>
    private PersonRow? _at;
    private bool _opening = true;

    /// <param name="face">Shows somebody's picture; the PersonPicture may be
    /// another's by the time one comes.</param>
    /// <param name="many">Rows are ticked, as many as wanted; without, a click
    /// on one is all there is.</param>
    /// <param name="chosen">Those ticked already; in a list without ticks, the
    /// one it is on now, marked so.</param>
    public PeopleList(Action<PersonPicture, PersonRow> face, bool many, IEnumerable<PersonRow>? chosen = null)
    {
        _face = face;
        _many = many;
        if (chosen is not null)
        {
            _chosen.AddRange(chosen);
        }
        View = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            Padding = new Thickness(4, 0, 4, 8),
            // Its own slide every row in again at each letter searched for.
            ItemContainerTransitions = new TransitionCollection(),
            ItemTemplate = Xaml.Load<DataTemplate>(
                "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></DataTemplate>"),
        };
        View.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not PersonRow row || args.ItemContainer.ContentTemplateRoot is not Grid root)
            {
                return;
            }
            PersonCell cell = root.Tag as PersonCell ?? new PersonCell(args.ItemContainer, root, _many, marks: !_many && _chosen.Count > 0);
            Fill(args.ItemContainer, cell, row);
            if (_opening && args.ItemIndex < Risers)
            {
                Motion.Rise(root, args.ItemIndex);
            }
            else
            {
                // Another's row till now, which may have been rising still.
                Motion.Cancel(root);
            }
            if (!row.Heading && row.Icon.Length == 0)
            {
                args.RegisterUpdateCallback((_, later) =>
                {
                    if (!later.InRecycleQueue && later.Item is PersonRow now
                        && later.ItemContainer.ContentTemplateRoot is Grid { Tag: PersonCell its })
                    {
                        _face(its.Face, now);
                    }
                });
            }
        };
        // Those that come from here on are scrolled to, or found.
        View.Loaded += (_, _) => View.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _opening = false);
        View.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is PersonRow row)
            {
                Pick(row);
            }
        };
    }

    public ListView View { get; }

    /// <summary>Who is ticked, listed at the moment or not, in the order they
    /// were.</summary>
    public IReadOnlyList<PersonRow> Chosen => _chosen;

    /// <summary>Somebody was ticked, or no longer is.</summary>
    public event Action<PersonRow, bool>? Changed;

    /// <summary>A row was clicked, in a list without ticks.</summary>
    public event Action<PersonRow>? Clicked;

    /// <summary>What it lists from here on.</summary>
    /// <param name="ready">Enter picks its first, before any arrow key.</param>
    public void Show(IReadOnlyList<PersonRow> rows, bool ready)
    {
        bool same = _rows.SequenceEqual(rows);
        List<PersonRow> now = same ? _rows : rows.ToList();
        PersonRow? at = ready ? now.Find(row => row.Pickable) : null;
        if (same)
        {
            Light(at);
            return;
        }
        _rows = now;
        _at = at;
        View.ItemsSource = _rows;
    }

    /// <summary>The arrow keys, from the search box: the next one that can be
    /// picked, lit.</summary>
    public void Step(int by)
    {
        int from = _at is null ? -1 : _rows.IndexOf(_at);
        for (int index = from + by; index >= 0 && index < _rows.Count; index += by)
        {
            if (!_rows[index].Pickable)
            {
                continue;
            }
            Light(_rows[index]);
            // With the words over it, for the first of all.
            View.ScrollIntoView(_rows.FindIndex(row => row.Pickable) == index ? _rows[0] : _rows[index]);
            return;
        }
    }

    /// <summary>Enter: the lit row, as if clicked. False when none is.</summary>
    public bool PickLit()
    {
        if (_at is null)
        {
            return false;
        }
        Pick(_at);
        return true;
    }

    /// <summary>Clicked, or taken back out of those chosen.</summary>
    public void Pick(PersonRow row)
    {
        if (!row.Pickable)
        {
            return;
        }
        if (!_many)
        {
            Clicked?.Invoke(row);
            return;
        }
        bool on = _chosen.RemoveAll(one => one.Id == row.Id) == 0;
        if (on)
        {
            _chosen.Add(row);
        }
        foreach (PersonRow its in _rows.Where(other => other.Id == row.Id && !other.Heading))
        {
            if (CellOf(its) is (ListViewItem item, PersonCell cell))
            {
                cell.Pick(on, still: false);
                Name(item, its);
            }
        }
        Changed?.Invoke(row, on);
    }

    /// <summary>Scrolled as little as it takes to see somebody's row; not at
    /// all when they aren't listed now, or nowhere near.</summary>
    public void Keep(PersonRow person)
    {
        if (_rows.FindLast(row => row.Id == person.Id && !row.Heading) is PersonRow row && CellOf(row) is not null)
        {
            View.ScrollIntoView(row);
        }
    }

    private bool IsChosen(PersonRow row) => _chosen.Exists(one => one.Id == row.Id);

    private (ListViewItem Item, PersonCell Cell)? CellOf(PersonRow row) =>
        View.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: Grid { Tag: PersonCell cell } } item ? (item, cell) : null;

    private void Light(PersonRow? row)
    {
        PersonRow? before = _at;
        _at = row;
        if (before is not null && before != row)
        {
            CellOf(before)?.Cell.Lit(false);
        }
        if (row is not null)
        {
            CellOf(row)?.Cell.Lit(true);
        }
    }

    private void Name(DependencyObject container, PersonRow row)
    {
        AutomationProperties.SetName(container, row.Under.Length > 0 ? $"{row.Name}, {row.Under}" : row.Name);
        AutomationProperties.SetItemStatus(container, row.Pickable && IsChosen(row) ? Strings.T("Selected") : "");
    }

    private void Fill(Control container, PersonCell cell, PersonRow row)
    {
        container.IsHitTestVisible = container.IsTabStop = row.Pickable;
        Name(container, row);
        cell.Show(row);
        if (row.Heading)
        {
            return;
        }
        cell.Pick(IsChosen(row), still: true);
        cell.Lit(row == _at);
        if (row.Icon.Length > 0)
        {
            return;
        }
        // Whoever's row this was before: their picture isn't this one's.
        cell.Face.Tag = null;
        Faces.Show(cell.Face, row.Id, row.Name, null, row.Group);
        Faces.Wait(cell.Face);
    }

    /// <summary>What is seen of one row, made once and filled again for every
    /// row that comes into its place.</summary>
    private sealed partial class PersonCell
    {
        private readonly TextBlock _heading;
        private readonly Grid _body;
        private readonly Border _picked, _lit, _deed, _count;
        private readonly Microsoft.UI.Xaml.Shapes.Path _icon;
        private readonly TextBlock _name, _under, _unread;
        private readonly FrameworkElement _badge;
        private readonly Grid _lines;
        private readonly RoundTick? _tick;
        /// <summary>Without ticks: that a click goes on from here, or
        /// (<see cref="_marks"/>) that it is the one.</summary>
        private readonly FrameworkElement? _go;
        private readonly bool _marks;
        private bool _over, _isLit;

        public PersonPicture Face { get; }

        public PersonCell(Control container, Grid root, bool many, bool marks)
        {
            _marks = marks;
            container.Padding = new Thickness(0);
            container.MinHeight = 0;
            root.Tag = this;
            root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _heading = InfoPieces.Words("", 12.5, second: true, strong: true);
            _heading.Margin = new Thickness(16, 10, 16, 6);

            // Where WinUI draws its own under the pointer.
            Border Ground(Brush? fill) => new()
            {
                Margin = new Thickness(4, 2, 4, 2),
                CornerRadius = new CornerRadius(4),
                Background = fill,
                Opacity = 0,
                IsHitTestVisible = false,
            };
            _picked = Ground(AccentTint.Row);
            _lit = Ground(Theme.Brush("SubtleFillColorSecondaryBrush"));
            Face = new PersonPicture { Width = PeopleList.Face, Height = PeopleList.Face };
            FrameworkElement icon = FluentIcons.Make(FluentIcons.Chat, 20, 20, Theme.Brush("TextOnAccentFillColorPrimaryBrush"), out _icon);
            _deed = new Border
            {
                Width = PeopleList.Face,
                Height = PeopleList.Face,
                CornerRadius = new CornerRadius(PeopleList.Face / 2),
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                Child = icon,
            };
            _name = InfoPieces.Words("", 14);
            _badge = MainWindow.VerifiedBadge(14);
            _under = InfoPieces.Words("", 12, second: true);
            _lines = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                ColumnSpacing = 5,
                RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto } },
                ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
                Children = { _name, _badge, _under },
            };
            Grid.SetColumn(_badge, 1);
            Grid.SetRow(_under, 1);
            Grid.SetColumnSpan(_under, 2);
            _unread = InfoPieces.Words("", 11, strong: true);
            _unread.Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush");
            _unread.HorizontalAlignment = HorizontalAlignment.Center;
            _count = new Border
            {
                MinWidth = 20,
                Height = 20,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(10),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                Child = _unread,
            };
            var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _count } };
            if (many)
            {
                _tick = new RoundTick();
                end.Children.Add(_tick.View);
            }
            else if (marks)
            {
                _go = FluentIcons.MakeSmall(FluentIcons.Small.Tick, 15, Theme.Brush("AccentTextFillColorPrimaryBrush"));
                end.Children.Add(_go);
            }
            else
            {
                _go = FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, Theme.Brush("TextFillColorSecondaryBrush"));
                _go.Opacity = 0;
                if (Motion.Enabled)
                {
                    _go.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) };
                    _go.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
                }
                end.Children.Add(_go);
            }
            var row = new Grid { Margin = new Thickness(16, 0, 16, 0), ColumnSpacing = 12, Children = { Face, _deed, _lines, end } };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_lines, 1);
            Grid.SetColumn(end, 2);
            _body = new Grid { Height = RowHigh, Children = { _picked, _lit, row } };
            root.Children.Add(_heading);
            root.Children.Add(_body);
            if (_go is not null)
            {
                root.PointerEntered += (_, _) => Over(true);
                root.PointerExited += (_, _) => Over(false);
                root.PointerCanceled += (_, _) => Over(false);
            }
        }

        public void Show(PersonRow row)
        {
            static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
            _heading.Visibility = If(row.Heading);
            _body.Visibility = If(!row.Heading);
            if (row.Heading)
            {
                _heading.Text = row.Name;
                return;
            }
            _name.Text = row.Name;
            _badge.Visibility = If(row.Verified);
            _under.Text = row.Under;
            _under.Visibility = If(row.Under.Length > 0);
            Face.Visibility = If(row.Icon.Length == 0);
            _deed.Visibility = If(row.Icon.Length > 0);
            if (row.Icon.Length > 0)
            {
                _icon.Data = ShapeOf(row.Icon);
            }
            _count.Visibility = If(row.Count > 0);
            _unread.Text = row.Count > 99 ? "99+" : row.Count.ToString();
            Face.Opacity = _lines.Opacity = row.Off ? 0.6 : 1;
            if (_tick is not null)
            {
                _tick.View.Visibility = If(!row.Off);
            }
        }

        public void Pick(bool on, bool still)
        {
            _tick?.Show(on, still);
            if (_marks && _go is not null)
            {
                _go.Opacity = on ? 1 : 0;
            }
            if (still || !Motion.Enabled)
            {
                Motion.Cancel(_picked);
                _picked.Opacity = on ? 1 : 0;
            }
            else
            {
                Motion.Fade(_picked, on ? 1 : 0, Motion.Faster, Motion.DecelerateMin);
            }
        }

        /// <summary>Lit, as Enter would pick it.</summary>
        public void Lit(bool on)
        {
            _isLit = on;
            _lit.Opacity = on ? 1 : 0;
            Point();
        }

        private void Over(bool over)
        {
            _over = over;
            Point();
        }

        /// <summary>A click goes straight on from here: the chevron says so.</summary>
        private void Point()
        {
            if (_go is not null && !_marks)
            {
                _go.Opacity = _over || _isLit ? 1 : 0;
                _go.Translation = new System.Numerics.Vector3(_over || _isLit ? 0 : -6, 0, 0);
            }
        }
    }
}

/// <summary>The round mark at the end of a row that is ticked: a ring, and a
/// full circle in the accent with its tick once it is.</summary>
internal sealed class RoundTick
{
    private const double Size = 20;
    private readonly Ellipse _ring, _full;
    private readonly Grid _mark;
    private bool _on;

    public Grid View { get; }

    public RoundTick()
    {
        _ring = new Ellipse { StrokeThickness = 1.5, Stroke = Theme.Brush("ControlStrongStrokeColorDefaultBrush") };
        _full = new Ellipse { Fill = Theme.Brush("AccentFillColorDefaultBrush"), Opacity = 0 };
        // Its strokes stand in the middle of the circle, on a grid of 12.
        _mark = new Grid
        {
            Width = 12,
            Height = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new Polyline
                {
                    Points =
                    {
                        new Windows.Foundation.Point(2.4, 6.4),
                        new Windows.Foundation.Point(4.9, 8.9),
                        new Windows.Foundation.Point(9.7, 3.6),
                    },
                    Stroke = Theme.Brush("TextOnAccentFillColorPrimaryBrush"),
                    StrokeThickness = 1.7,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                },
            },
        };
        View = new Grid { Width = Size, Height = Size, VerticalAlignment = VerticalAlignment.Center, Children = { _ring, _full, _mark } };
    }

    public void Show(bool on, bool still)
    {
        if (on == _on)
        {
            if (still)
            {
                // Another's row now: not still being drawn for the last one.
                Motion.Cancel(_full);
                Motion.Drawn(_mark);
            }
            return;
        }
        _on = on;
        Motion.Cancel(_full);
        _full.Opacity = on ? 1 : 0;
        _mark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _ring.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on && !still)
        {
            Motion.FadeIn(_full);
            Motion.Draw(_mark, 12);
        }
        else
        {
            Motion.Drawn(_mark);
        }
    }
}
