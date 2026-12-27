using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace WinZap;

/// <summary>
/// A group call's people, a tile for each with their picture or their photo,
/// ours the last. Where they go is <see cref="CallGrid"/>'s; one that is
/// clicked comes to the front, the others in a strip beside it, and Esc or
/// another click puts them back. The tiles stay as long as their people do,
/// so a picture goes on while its tile moves. In the small window they are
/// the same ones, with nothing to click.
/// </summary>
internal sealed partial class CallWindow
{
    private const string GridShape =
        "F1 M7.5,11 C8.33,11,9,11.67,9,12.5 L9,16.5 C9,17.33,8.33,18,7.5,18 L3.5,18 A1.5,1.5,0,0,1,2,16.5 L2,12.5 "
        + "C2,11.67,2.67,11,3.5,11 Z M16.5,11 C17.33,11,18,11.67,18,12.5 L18,16.5 C18,17.33,17.33,18,16.5,18 L12.5,18 "
        + "A1.5,1.5,0,0,1,11,16.5 L11,12.5 C11,11.67,11.67,11,12.5,11 Z M7.5,12 L3.5,12 A0.5,0.5,0,0,0,3,12.5 L3,16.5 "
        + "C3,16.78,3.22,17,3.5,17 L7.5,17 A0.5,0.5,0,0,0,8,16.5 L8,12.5 A0.5,0.5,0,0,0,7.5,12 M16.5,12 L12.5,12 "
        + "A0.5,0.5,0,0,0,12,12.5 L12,16.5 C12,16.78,12.22,17,12.5,17 L16.5,17 A0.5,0.5,0,0,0,17,16.5 L17,12.5 "
        + "A0.5,0.5,0,0,0,16.5,12 M7.5,2 C8.33,2,9,2.67,9,3.5 L9,7.5 C9,8.33,8.33,9,7.5,9 L3.5,9 A1.5,1.5,0,0,1,2,7.5 "
        + "L2,3.5 C2,2.67,2.67,2,3.5,2 Z M16.5,2 C17.33,2,18,2.67,18,3.5 L18,7.5 C18,8.33,17.33,9,16.5,9 L12.5,9 "
        + "A1.5,1.5,0,0,1,11,7.5 L11,3.5 C11,2.67,11.67,2,12.5,2 Z M7.5,3 L3.5,3 A0.5,0.5,0,0,0,3,3.5 L3,7.5 "
        + "C3,7.78,3.22,8,3.5,8 L7.5,8 A0.5,0.5,0,0,0,8,7.5 L8,3.5 A0.5,0.5,0,0,0,7.5,3 M16.5,3 L12.5,3 "
        + "A0.5,0.5,0,0,0,12,3.5 L12,7.5 C12,7.78,12.22,8,12.5,8 L16.5,8 A0.5,0.5,0,0,0,17,7.5 L17,3.5 "
        + "A0.5,0.5,0,0,0,16.5,3";
    private const string LargerShape =
        "F1 M 15.5,4 c 0.28,0,0.5,0.22,0.5,0.5 v 6 a 0.5,0.5,0,0,1,-1,0 V 5.7 L 5.7,15 h 4.8 a 0.5,0.5,0,0,1,0,1 h -6 " +
        "a 0.5,0.5,0,0,1,-0.5,-0.5 v -6 a 0.5,0.5,0,0,1,1,0 v 4.8 L 14.3,5 H 9.5 a 0.5,0.5,0,0,1,0,-1 z";

    /// <summary>Between the tiles, and round them; closer in the small window.</summary>
    private const double TileGap = 8;
    private const double SmallGap = 3;
    /// <summary>The most people the small window shows at once, and its
    /// shape when it is more than one.</summary>
    private const int SmallMost = 4;
    private const double SmallShape = 1.5;
    /// <summary>What a narrower window has no room for beside its buttons:
    /// whose call it is.</summary>
    private const double AboutWidth = 760;

    private readonly Canvas _tiles = new();
    /// <summary>The tiles as they are laid out: people as the engine names
    /// them, then us.</summary>
    private readonly List<Tile> _order = new();
    private Tile _own = null!;
    /// <summary>Those who speak now, as the engine names them.</summary>
    private HashSet<string> _speaking = new();
    /// <summary>The one in front (empty for us); null while all are alike.</summary>
    private string? _front;
    private readonly TextBlock _moreCount = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Border _moreTile = null!;
    /// <summary>The tiles' place in the small window.</summary>
    private readonly Grid _pipTiles = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private bool _tilesShown;
    /// <summary>They are in the small window.</summary>
    private bool _tilesSmall;
    private double _smallShape;

    /// <summary>Whose call it is and for how long, at the left of the buttons.</summary>
    private StackPanel _about = null!;
    private readonly TextBlock _aboutStatus = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };

    /// <summary>The tiles' place in the window.</summary>
    private Grid GroupView()
    {
        _own = new Tile(this, "", _mirrored);
        _moreTile = new Border
        {
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _moreCount,
        };
        // Room for all of them: side by side.
        _moreTile.Tapped += (_, _) => BringForward(null);
        _tiles.Children.Add(_moreTile);
        _tiles.Children.Add(_own.Box);
        _order.Add(_own);
        _tiles.SizeChanged += (_, _) => PlaceTiles(glide: false);
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            if (_tilesShown && !_compact && _picker is null && _front is not null)
            {
                args.Handled = true;
                BringForward(null);
            }
        };
        _root.KeyboardAccelerators.Add(escape);
        var view = new Grid { Visibility = Visibility.Collapsed, Padding = new Thickness(TileGap) };
        view.Children.Add(_tiles);
        return view;
    }

    private StackPanel About(string name)
    {
        _aboutStatus.Style = Style("CaptionTextBlockStyle");
        _aboutStatus.Foreground = Theme.Brush("TextFillColorSecondaryBrush");
        _about = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        _about.Children.Add(new TextBlock { Text = name, Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        _about.Children.Add(_aboutStatus);
        return _about;
    }

    /// <summary>As much of it as there is room for beside the buttons, which
    /// are in the middle.</summary>
    private void FitAbout()
    {
        double room = ((_bar.ActualWidth - _controls.ActualWidth) / 2) - 18;
        _about.MaxWidth = Math.Max(0, room);
        _about.Visibility = _tilesShown && room >= 72 && _bar.ActualWidth + _bar.Margin.Left + _bar.Margin.Right >= AboutWidth
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SayAbout()
    {
        int here = 1 + _people.Count(person => person.State == "connected");
        _aboutStatus.Text = _state != "active" || Ended ? _status.Text
            : here == 1 ? $"{_status.Text} · {Strings.T("Only you")}"
            : $"{_status.Text} · {Strings.F($"{here} people")}";
    }

    // --- who is there ---------------------------------------------------------------

    public void SetPeople(IReadOnlyList<Person> people)
    {
        _people = people;
        FollowSharers();
        UpdateTiles();
        if (_drawer.Visibility == Visibility.Visible)
        {
            RebuildDrawer();
        }
    }

    /// <summary>What the tiles show, as things are now: who is there, whose
    /// microphone and camera is on, whose hand is up.</summary>
    private void UpdateTiles()
    {
        ShowTiles(!IsPersons && _people.Count > 0 && !Ringing && !Ended);
        if (!_tilesShown)
        {
            return;
        }
        foreach (Tile gone in _order.Where(tile => tile != _own && _people.All(person => person.Id != tile.Id)).ToList())
        {
            _order.Remove(gone);
            _tiles.Children.Remove(gone.Box);
            gone.LetGo();
        }
        Dictionary<string, Tile> known = _order.ToDictionary(tile => tile.Id);
        _order.Clear();
        foreach (Person person in _people)
        {
            if (person.Id.Length == 0 || _order.Any(tile => tile.Id == person.Id))
            {
                continue;
            }
            if (!known.TryGetValue(person.Id, out Tile? tile))
            {
                tile = new Tile(this, person.Id, new Moving());
                _tiles.Children.Add(tile.Box);
                // One without a photo may be waited for longer than the call lasts.
                var made = new WeakReference<Tile>(tile);
                _pictureFor(person.Id, photo =>
                {
                    if (made.TryGetTarget(out Tile? its))
                    {
                        its.SetPhoto(photo);
                    }
                });
            }
            _order.Add(tile);
            tile.Tell(person);
            tile.Talk(_speaking.Contains(person.Id));
        }
        _order.Add(_own);
        _own.Tell(new Person("", Strings.T("You"), "connected", _handRaised, _muted, Shares: _sharing));
        if (_front is not null && _order.All(tile => tile.Id != _front))
        {
            _front = null;
            _frontForScreen = false;
        }
        PicturesChanged();
        SayAbout();
        PlaceTiles(glide: true);
    }

    /// <summary>Who speaks now, and whether we do: their tiles are framed.</summary>
    public void SetSpeaking(bool us, HashSet<string> people)
    {
        _speaking = people;
        foreach (Tile tile in _order)
        {
            tile.Talk(tile == _own ? us : people.Contains(tile.Id));
        }
    }

    /// <summary>The tiles, in place of the group's photo and name; or those
    /// again, before anyone is known of and once the call is over.</summary>
    private void ShowTiles(bool shown)
    {
        if (shown != _tilesShown)
        {
            _tilesShown = shown;
            Visibility seen = shown ? Visibility.Visible : Visibility.Collapsed;
            _groupView.Visibility = seen;
            _pipTiles.Visibility = seen;
            // Ours goes from the corner to a tile of its own, or back.
            Motion.Cancel(_mirror);
            _mirror.Visibility = !shown && Shown && !Ended ? Visibility.Visible : Visibility.Collapsed;
            if (_mirrored.Any)
            {
                _mirrorShape = _mirrored.Shape;
                _mirrored.ShowIn(_mirrorImage);
            }
            PlaceMirror();
            bool waits = Shown && !_mirrored.Any;
            _mirrorWait.IsActive = waits && !shown;
            _own.Wait(waits && shown);
            _own.Seen();
            WatchFrames();
            FitAbout();
            PicturesChanged();
            if (Pip)
            {
                TurnPip();
            }
        }
        _single.Visibility = shown || _showingVideo ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The call is over: the pictures, each as large as it was sent,
    /// aren't kept till the window goes.</summary>
    private void LetGoOfTiles()
    {
        foreach (Tile tile in _order.Where(tile => tile != _own))
        {
            _tiles.Children.Remove(tile.Box);
            tile.LetGo();
        }
        _order.Clear();
        _own.LetGo();
    }

    /// <summary>One in front, or with null (or the same one again) all alike.</summary>
    private void BringForward(string? id)
    {
        _front = id == _front ? null : id;
        _frontForScreen = false;
        PlaceTiles(glide: true);
    }

    // --- where they go --------------------------------------------------------------

    /// <summary>The tiles in the small window, or in the large one.</summary>
    private void HouseTiles()
    {
        if (Pip == _tilesSmall)
        {
            return;
        }
        _tilesSmall = Pip;
        (_tilesSmall ? _groupView : _pipTiles).Children.Remove(_tiles);
        (_tilesSmall ? _pipTiles : _groupView).Children.Add(_tiles);
        foreach (Tile tile in _order)
        {
            tile.Look();
        }
        // The new place's size is told of, and they are laid out in it then.
    }

    /// <summary>Whom the small window shows while nobody is in front: those
    /// with a picture, or if there are none, some of those in the call. Not
    /// us.</summary>
    private List<Tile> SmallOnes()
    {
        List<Tile> others = _order.Where(tile => tile != _own).ToList();
        foreach (Func<Tile, bool> fits in new Func<Tile, bool>[] { tile => tile.Shape > 0, tile => tile.Here, _ => true })
        {
            List<Tile> found = others.Where(fits).Take(SmallMost).ToList();
            if (found.Count > 0)
            {
                return found;
            }
        }
        return others;
    }

    private Tile? InFront => _front is null ? null : _order.Find(tile => tile.Id == _front);

    /// <summary>The small window's shape: that of the only picture in it, or
    /// one that suits several.</summary>
    private double TilesShape
    {
        get
        {
            Tile? alone = InFront;
            if (alone is null && SmallOnes() is { Count: 1 } one)
            {
                alone = one[0];
            }
            return alone is { Shape: > 0 } ? alone.Shape : SmallShape;
        }
    }

    private void PlaceTiles(bool glide)
    {
        double width = _tiles.ActualWidth, height = _tiles.ActualHeight;
        if (!_tilesShown || width < 1 || height < 1)
        {
            return;
        }
        var places = new CallGrid.Place?[_order.Count];
        CallGrid.Place? more = null;
        int hidden = 0;
        int front = _order.FindIndex(tile => tile.Id == _front);
        if (_tilesSmall && front >= 0)
        {
            places[front] = new CallGrid.Place(0, 0, width, height);
        }
        else if (_tilesSmall)
        {
            List<Tile> shown = SmallOnes();
            CallGrid.Place[] even = CallGrid.Even(shown.Select(tile => tile.Shape).ToArray(), width, height, SmallGap);
            for (int at = 0; at < shown.Count; at++)
            {
                places[_order.IndexOf(shown[at])] = even[at];
            }
            hidden = _order.Count - 1 - shown.Count;
            more = hidden > 0 ? new CallGrid.Place(width - 46, 6, 40, 24) : null;
        }
        else if (front >= 0)
        {
            (places, more) = CallGrid.Front(_order.Count, front, width, height, TileGap);
            hidden = places.Count(place => place is null);
        }
        else
        {
            CallGrid.Place[] even = CallGrid.Even(_order.Select(tile => tile.Shape).ToArray(), width, height, TileGap);
            for (int at = 0; at < even.Length; at++)
            {
                places[at] = even[at];
            }
        }
        bool ours = _own.Placed;
        for (int at = 0; at < _order.Count; at++)
        {
            _order[at].Put(places[at], glide, front: at == front);
        }
        if (_own.Placed != ours)
        {
            WatchFrames();
        }
        ShowMore(more, hidden);
        if (_tilesSmall && Math.Abs(TilesShape - _smallShape) > 0.01)
        {
            _smallShape = TilesShape;
            TurnPip();
        }
    }

    /// <summary>How many there is no room for, in the cell after the last.</summary>
    private void ShowMore(CallGrid.Place? place, int hidden)
    {
        _moreTile.Visibility = place is null ? Visibility.Collapsed : Visibility.Visible;
        if (place is not CallGrid.Place at)
        {
            return;
        }
        _moreCount.Text = $"+{hidden}";
        Tip(_moreTile, Strings.F($"{hidden} more people"));
        _moreCount.FontSize = _tilesSmall ? 12 : 18;
        _moreCount.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _moreCount.Foreground = _tilesSmall ? new SolidColorBrush(Colors.White) : Theme.Brush("TextFillColorPrimaryBrush");
        _moreTile.Background = _tilesSmall ? new SolidColorBrush(ColorHelper.FromArgb(0xAA, 0, 0, 0)) : Theme.Brush("CardBackgroundFillColorDefaultBrush");
        _moreTile.BorderBrush = _tilesSmall ? null : Theme.Brush("CardStrokeColorDefaultBrush");
        _moreTile.CornerRadius = new CornerRadius(_tilesSmall ? 4 : 8);
        _moreTile.Width = at.Width;
        _moreTile.Height = at.Height;
        Canvas.SetLeft(_moreTile, at.X);
        Canvas.SetTop(_moreTile, at.Y);
        Canvas.SetZIndex(_moreTile, 2);
    }

    // --- what they show meanwhile ---------------------------------------------------

    /// <summary>A new frame of one of them.</summary>
    private void DrawTile(uint number)
    {
        if (_tilesShown && _order.Find(tile => tile.Picture == number) is { } tile && tile.Draw())
        {
            // The first one, or their phone was turned: it may take more room.
            PlaceTiles(glide: true);
        }
    }

    /// <summary>One person's place in a group call.</summary>
    private sealed class Tile
    {
        private static SolidColorBrush White => new(Colors.White);

        private readonly CallWindow _window;
        private readonly Moving _sight;
        private readonly Canvas _screen = new();
        private readonly Image _glow = new() { Stretch = Stretch.Fill };
        private readonly Image _picture = new() { Stretch = Stretch.Fill };
        private readonly StackPanel _absent;
        private readonly PersonPicture _photo = new();
        private readonly TextBlock _how = new() { HorizontalAlignment = HorizontalAlignment.Center };
        private readonly Button _ring;
        private readonly ProgressRing _waits;
        private readonly Border _chip;
        private readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        private readonly FontIcon _mute = new() { Glyph = MicOffGlyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly Microsoft.UI.Xaml.Shapes.Path _shares = Ui.ShapeIcon(ShareShape, 14, White);
        private readonly Border _hand;
        private readonly Border _reaction;
        private readonly TextBlock _emoji = new() { FontSize = 16 };
        private readonly Border _talks;
        private readonly Button _key;
        private readonly Border _keyBox;
        private readonly CompositeTransform _move = new();
        private CallGrid.Place? _place;
        private Person _person;
        private bool _inFront;
        private bool _pointed;
        /// <summary>What the engine was told: the picture isn't decoded while
        /// there is no room for it.</summary>
        private bool _watched = true;
        private bool _speaks;

        public Tile(CallWindow window, string id, Moving sight)
        {
            _window = window;
            _sight = sight;
            Id = id;
            _person = new Person(id, "", "connected");
            Faces.SetId(_photo, Own ? window._self : id);
            _photo.ProfilePicture = Own ? window._selfPicture : null;
            _screen.Children.Add(_glow);
            _screen.Children.Add(_picture);

            _how.Style = Style("CaptionTextBlockStyle");
            _ring = new Button
            {
                Content = Labelled(PhoneGlyph, Strings.T("Ring")),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            };
            _ring.Click += (_, _) => window.RingPressed?.Invoke(id);
            _ring.Tapped += (_, args) => args.Handled = true;
            _absent = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _absent.Children.Add(_photo);
            _absent.Children.Add(_how);
            _absent.Children.Add(_ring);
            _waits = new ProgressRing { Width = 24, Height = 24, IsActive = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10) };

            _name.Style = Style("BodyStrongTextBlockStyle");
            var who = new Grid { ColumnSpacing = 6 };
            who.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            who.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            who.Children.Add(_name);
            var signs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            signs.Children.Add(_shares);
            signs.Children.Add(_mute);
            Grid.SetColumn(signs, 1);
            who.Children.Add(signs);
            _chip = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(6), IsHitTestVisible = false, Child = who };

            _hand = Pill(HorizontalAlignment.Right, Theme.Brush("AccentFillColorDefaultBrush"), new TextBlock { Text = "✋", FontSize = 13 });
            _reaction = Pill(HorizontalAlignment.Left, new SolidColorBrush(ColorHelper.FromArgb(0x99, 0, 0, 0)), _emoji);
            _talks = new Border
            {
                BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
                BorderThickness = new Thickness(3),
                Opacity = 0,
                IsHitTestVisible = false,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) },
            };

            _key = PictureZoom.Key(new Border(), "", 32, () => window.BringForward(id));
            _key.Tapped += (_, args) => args.Handled = true;
            _keyBox = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0x99, 0, 0, 0)),
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
                Child = _key,
            };
            // By the keyboard it is reached all the same.
            _key.GettingFocus += (_, args) => Point(_pointed || args.InputDevice == FocusInputDeviceKind.Keyboard);
            _key.LostFocus += (_, _) => Point(_pointed);

            var inside = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
            foreach (UIElement part in new UIElement[] { _screen, _absent, _waits, _chip, _reaction, _hand, _talks, _keyBox })
            {
                inside.Children.Add(part);
            }
            Box = new Border
            {
                BorderThickness = new Thickness(1),
                RenderTransform = _move,
                Visibility = Visibility.Collapsed,
                Child = inside,
            };
            Box.Tapped += (_, _) => window.BringForward(id);
            Box.PointerEntered += (_, _) => Over(true);
            Box.PointerExited += (_, args) =>
            {
                // Also said when it only goes onto the button.
                Point at = args.GetCurrentPoint(Box).Position;
                Over(at.X > 0 && at.Y > 0 && at.X < Box.ActualWidth && at.Y < Box.ActualHeight);
            };
            Box.PointerCanceled += (_, _) => Over(false);
            Look();
        }

        public string Id { get; }

        public Border Box { get; }

        /// <summary>What the engine knows their picture by; 0 with none.
        /// Ours isn't one of the engine's.</summary>
        public uint Picture { get; private set; }

        /// <summary>Their picture's shape, wide by high; 0 with none.</summary>
        public double Shape => _sight.Shape;

        /// <summary>In the call: not rung for, nor gone.</summary>
        public bool Here => _person.State == "connected";

        /// <summary>There is room for it in the window.</summary>
        public bool Placed => _place is not null;

        private bool Own => Id.Length == 0;

        private bool Small => _window._tilesSmall;

        private static Border Pill(HorizontalAlignment side, Brush? fill, TextBlock sign) => new()
        {
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(12),
            Background = fill,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = sign,
        };

        public void SetPhoto(ImageSource photo) => _photo.ProfilePicture = photo;

        /// <summary>Its picture, and what moves of it: it isn't shown again,
        /// or ours only anew.</summary>
        public void LetGo()
        {
            Motion.Cancel(Box);
            Motion.Cancel(_screen);
            _sight.Clear();
            Wait(false);
            Seen();
        }

        /// <summary>What is known of them now.</summary>
        public void Tell(Person person)
        {
            if (!Own && person.Picture != Picture)
            {
                Picture = person.Picture;
                _watched = true;
                if (Picture == 0)
                {
                    _sight.Clear();
                    Seen();
                }
                else
                {
                    // One may have come before its number did.
                    Draw();
                }
            }
            _person = person;
            Look();
        }

        /// <summary>Their newest frame drawn; true when its shape is another
        /// than it was.</summary>
        public bool Draw()
        {
            double shape = _sight.Shape;
            return _sight.Take(Picture, out _) && Shows(shape);
        }

        /// <summary>A frame was drawn into what this shows.</summary>
        /// <param name="before">The picture's shape before it.</param>
        public bool Shows(double before)
        {
            _sight.ShowIn(_picture);
            Surround();
            if (Math.Abs(before - _sight.Shape) < 0.001)
            {
                return false;
            }
            Seen();
            if (before <= 0)
            {
                Motion.FadeIn(_screen);
            }
            return true;
        }

        /// <summary>There is a picture now, or none any more.</summary>
        public void Seen()
        {
            if (_sight.Any)
            {
                _sight.ShowIn(_picture);
                _waits.IsActive = false;
            }
            else
            {
                _picture.Source = null;
                _glow.Source = null;
            }
            Look();
        }

        /// <summary>Our camera is opening, or our screen's picture on its way.</summary>
        public void Wait(bool waits) => _waits.IsActive = waits;

        /// <summary>They speak now, or no longer.</summary>
        public void Talk(bool speaks)
        {
            _speaks = speaks;
            double shown = Here && !_person.Muted && speaks ? 1 : 0;
            if (_talks.Opacity != shown)
            {
                _talks.Opacity = shown;
            }
        }

        /// <summary>How it looks: over a picture white on dark, else in the
        /// theme's colours; in the small window, dark in either.</summary>
        public void Look()
        {
            bool seen = _sight.Any, small = Small;
            _screen.Visibility = seen ? Visibility.Visible : Visibility.Collapsed;
            _absent.Visibility = seen ? Visibility.Collapsed : Visibility.Visible;
            _photo.DisplayName = Own ? "" : MessageItem.AvatarDisplayName(_person.Name);
            _photo.Opacity = Here ? 1 : 0.55;
            string how = _person.State switch
            {
                "ringing" => Strings.T("Ringing…"),
                "left" => Strings.T("Not in the call"),
                _ => "",
            };
            _how.Text = how;
            _how.Visibility = how.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _how.Foreground = small ? White : Theme.Brush("TextFillColorSecondaryBrush");

            _name.Text = _person.Name;
            _name.FontSize = small ? 12 : 14;
            _name.Foreground = seen || small ? White : Theme.Brush("TextFillColorPrimaryBrush");
            _mute.Foreground = seen || small ? White : Theme.Brush("TextFillColorSecondaryBrush");
            _mute.Visibility = _person.Muted ? Visibility.Visible : Visibility.Collapsed;
            _shares.Fill = _name.Foreground;
            _shares.Visibility = _person.Shares ? Visibility.Visible : Visibility.Collapsed;
            _chip.Background = seen ? new SolidColorBrush(ColorHelper.FromArgb(0x99, 0, 0, 0)) : null;
            _chip.Padding = small ? new Thickness(6, 1, 6, 2) : new Thickness(seen ? 9 : 4, 3, 9, 4);
            _chip.Margin = new Thickness(small ? 4 : 8);

            _hand.Visibility = _person.HandRaised ? Visibility.Visible : Visibility.Collapsed;
            string emoji = _window._tileReactions.GetValueOrDefault(Id, "");
            _emoji.Text = emoji;
            _reaction.Visibility = emoji.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            Box.CornerRadius = new CornerRadius(small ? 4 : 8);
            _talks.CornerRadius = new CornerRadius(small ? 3 : 7);
            Box.Background = small ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x2C, 0x2C, 0x2C)) : Theme.Brush("CardBackgroundFillColorDefaultBrush");
            Box.BorderBrush = small ? null : Theme.Brush("CardStrokeColorDefaultBrush");
            string told = how.Length > 0 ? how
                : !_person.Shares ? ""
                : Own ? Strings.T("Sharing your screen") : Strings.T("Sharing their screen");
            AutomationProperties.SetName(Box, told.Length > 0 ? $"{_person.Name}, {told}" : _person.Name);
            Talk(_speaks);
            Fill();
        }

        private void Over(bool pointed)
        {
            _pointed = pointed;
            Point(pointed);
        }

        /// <summary>The button that brings it to the front, or back; a raised
        /// hand makes room for it.</summary>
        private void Point(bool shown)
        {
            _keyBox.Opacity = shown ? 1 : 0;
            _keyBox.IsHitTestVisible = shown;
            _hand.Margin = new Thickness(8, 8, shown ? 48 : 8, 8);
        }

        // --- its place ----------------------------------------------------------

        /// <summary>To its place, from where it is seen; with none, away. The
        /// engine is told whether it is looked at.</summary>
        public void Put(CallGrid.Place? place, bool glide, bool front)
        {
            if (front != _inFront || _key.Content is not PathIcon)
            {
                _inFront = front;
                _key.Content = new PathIcon { Data = Ui.ShapeOf(front ? GridShape : LargerShape), Width = 20, Height = 20 };
                Tip(_key, front ? Strings.T("Back to the grid") : Strings.T("Bring to front"));
            }
            Canvas.SetZIndex(Box, front ? 1 : 0);
            if (Picture != 0 && _watched != place is not null)
            {
                _watched = place is not null;
                Engine.WatchPicture(Picture, _watched);
            }
            if (place == _place)
            {
                return;
            }
            CallGrid.Place? before = _place;
            // As seen now: a glide may be under way.
            double x = (before?.X ?? 0) + _move.TranslateX, y = (before?.Y ?? 0) + _move.TranslateY;
            double wide = (before?.Width ?? 0) * _move.ScaleX, high = (before?.Height ?? 0) * _move.ScaleY;
            Motion.Cancel(Box);
            _place = place;
            if (place is not CallGrid.Place at)
            {
                Box.Visibility = Visibility.Collapsed;
                return;
            }
            Box.Visibility = Visibility.Visible;
            Box.Width = at.Width;
            Box.Height = at.Height;
            Canvas.SetLeft(Box, at.X);
            Canvas.SetTop(Box, at.Y);
            Fill();
            if (glide && before is null)
            {
                Motion.FadeIn(Box);
            }
            else if (glide)
            {
                Motion.Glide(Box, _move, x - at.X, y - at.Y, wide / at.Width, high / at.Height);
            }
        }

        /// <summary>What is in it, at its size.</summary>
        private void Fill()
        {
            if (_place is not CallGrid.Place at)
            {
                return;
            }
            double width = Math.Max(1, at.Width - 2), height = Math.Max(1, at.Height - 2);
            if (_sight.Any)
            {
                (double wide, double high) = CallGrid.Sized(_sight.Shape, width, height, whole: _person.Shares);
                _picture.Width = wide;
                _picture.Height = high;
                Canvas.SetLeft(_picture, (width - wide) / 2);
                // Of one that is cut, more of its top is kept: heads are there.
                Canvas.SetTop(_picture, (height - high) * (high > height ? 0.3 : 0.5));
                _glow.Width = width;
                _glow.Height = height;
                _screen.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };
                Surround();
            }
            _photo.Width = _photo.Height = Math.Clamp(Math.Min(width, height) * 0.42, 36, 112);
            _chip.MaxWidth = Math.Max(0, width - _chip.Margin.Left - _chip.Margin.Right);
            _ring.Visibility = _person.State == "left" && !Small && width >= 130 && height >= 170 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The picture's own colours round it, where it doesn't fill
        /// its place.</summary>
        private void Surround()
        {
            if (_place is CallGrid.Place at && _sight.Any && (_picture.Width < at.Width - 3 || _picture.Height < at.Height - 3))
            {
                _sight.GlowIn(_glow);
            }
        }
    }
}
