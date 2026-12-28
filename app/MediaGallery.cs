using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>A photo, video, document or link of a gallery.</summary>
internal sealed class GalleryItem : GalleryBox
{
    public required MessageItem Message { get; init; }
    /// <summary>The small picture it came with (base64), if any.</summary>
    public string Thumb { get; init; } = "";
    /// <summary>Who sent it, "You" for ours.</summary>
    public string Who { get; init; } = "";
    /// <summary>The chat it is in; empty when that says nothing more (a
    /// chat's own page, or a chat with that person).</summary>
    public string Room { get; init; } = "";
    /// <summary>Whose picture stands for the sender.</summary>
    public string Sender { get; init; } = "";
    /// <summary>What its photo shows now, kept a while after it scrolled off.</summary>
    public ImageSource? Picture;
    /// <summary>How many pixels wide its own file was drawn for that; 0 while
    /// it is only the small preview.</summary>
    public int Drawn;
    /// <summary>How many its tile has asked for.</summary>
    public int Wanted;

    public (string Chat, string Id) Key => (Message.Chat, Message.Id);

    /// <summary>Its file is on this computer.</summary>
    public bool Here => MessageItem.CachedFileExists(Message.MediaPath);
}

/// <summary>What is under one heading of a gallery.</summary>
internal sealed class GallerySection(string title, string dates) : GalleryGroup<GalleryItem>
{
    public string Title { get; } = title;
    public string Dates { get; } = dates;
}

/// <summary>How a gallery's new contents come: into a gallery just opened,
/// from the side of the tab picked, or in place of others of the same tab
/// (searched, sorted, filtered), which go to their new places.</summary>
internal enum GalleryEntrance { Open, FromRight, FromLeft, Again }

/// <summary>What a gallery asks of the window it is in.</summary>
internal interface IGalleryHost
{
    /// <summary>The sender's picture.</summary>
    FrameworkElement Face(GalleryItem item, double size);
    /// <summary>Puts a photo's (or a link's) picture on its tile, now and as
    /// better ones come.</summary>
    void Draw(Image image, GalleryItem item, int pixels);
    /// <summary>The tile went: nothing more is to come to it.</summary>
    void Undraw(Image image, GalleryItem item);
    void Open(MediaGallery gallery, GalleryItem item);
    /// <summary>A link in the browser, whatever it is a link to.</summary>
    void OpenOutside(GalleryItem item);
    /// <summary>What a link's message says besides the link.</summary>
    string Said(GalleryItem item);
    MenuFlyout Menu(MediaGallery gallery, GalleryItem item);
    void Forward(MediaGallery gallery, List<MessageItem> messages);
    void Download(MediaGallery gallery, List<MessageItem> messages);
    void CopyLinks(MediaGallery gallery, List<MessageItem> messages);
    void Delete(MediaGallery gallery, List<MessageItem> messages);
    /// <summary>Its end is near: the next page is wanted, if there is one.</summary>
    void NearEnd(MediaGallery gallery);
}

/// <summary>
/// Photos and videos, documents or links under the days or months they are
/// from: the Media window, and a chat's own media page. Photos stand in rows
/// as wide as the page, each in its own shape; documents and links are cards
/// (GalleryLayout says where each goes, GalleryPieces.cs what each looks
/// like). Only what is on screen or near it is made, and it goes again once
/// it is far off, so that years of photos scroll like a day's.
///
/// Its motion: what a gallery opens with rises into place row after row, a
/// tab's contents come in from the tab's side, and those a search, a filter
/// or a deletion leaves go to their new places while the rest fade.
/// </summary>
internal sealed class MediaGallery
{
    /// <summary>Behind a photo that isn't here yet, or has see-through parts.</summary>
    public static readonly SolidColorBrush Under = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0xE4, 0xE0, 0xDD), Windows.UI.Color.FromArgb(0xFF, 0x3A, 0x38, 0x37));

    /// <summary>How many tiles gone from the screen keep their pictures.</summary>
    private const int PicturesKept = 60;
    /// <summary>More room at the end while picking, for the bar over it.</summary>
    private const double BarRoom = 64;

    private readonly IGalleryHost _host;
    private readonly Func<long, (string Title, string Dates)> _period;
    private readonly Func<long, string> _day;
    private readonly GalleryShape _shape;
    private readonly double _side;

    private readonly ScrollViewer _scroll;
    private readonly Canvas _page = new();
    private readonly TextBlock _hint;
    private readonly GalleryBar _bar;
    private readonly Border _dayPill;
    private readonly TextBlock _dayWords;
    private readonly DispatcherQueueTimer _dayTimer, _lateTimer;

    private readonly List<GalleryItem> _items = new();
    private readonly Dictionary<(string Chat, string Id), GalleryItem> _known = new();
    private readonly List<GallerySection> _sections = new();
    private readonly HashSet<GalleryItem> _picked = new();
    /// <summary>What is made now, by its item or its section.</summary>
    private readonly Dictionary<object, GalleryPiece> _shown = new();
    private readonly Queue<GalleryItem> _kept = new();

    private double _width;
    private double _laidFor;
    private double _madeAt;
    private double _seenAt;
    private string _single = "";

    public Grid View { get; }

    /// <summary>"media", "docs" or "links".</summary>
    public string Tab { get; private set; } = "media";

    /// <summary>Of every chat: each says whose it is and where it is from.</summary>
    public bool Everywhere { get; }

    public bool Selecting { get; private set; }

    public IReadOnlyList<GalleryItem> Items => _items;

    public IGalleryHost Host => _host;

    /// <param name="width">The gallery's, until it is laid out itself.</param>
    /// <param name="side">The room at each side of what it shows.</param>
    /// <param name="period">The heading something sent then is under.</param>
    /// <param name="day">What is said beside the scroll bar of that time.</param>
    public MediaGallery(IGalleryHost host, bool everywhere, double width, double side,
        Func<long, (string Title, string Dates)> period, Func<long, string> day)
    {
        _host = host;
        Everywhere = everywhere;
        _shape = everywhere ? GalleryShape.Window : GalleryShape.Pane;
        _side = side;
        _width = Math.Max(120, width - 2 * side);
        _period = period;
        _day = day;

        _page.Margin = new Thickness(side, 0, side, 0);
        _page.HorizontalAlignment = HorizontalAlignment.Left;
        _page.VerticalAlignment = VerticalAlignment.Top;
        _scroll = new ScrollViewer
        {
            Content = _page,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _scroll.ViewChanged += (_, _) => Scrolled();
        // Nothing here, or on its way: over the page, which it isn't part of.
        _hint = new TextBlock
        {
            Margin = new Thickness(24, everywhere ? 150 : 110, 24, 0),
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _dayWords = new TextBlock { FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _dayPill = FloatingCard(_dayWords, 7);
        _dayPill.Height = 28;
        _dayPill.Padding = new Thickness(11, 0, 11, 1);
        _dayPill.Margin = new Thickness(0, 0, 18, 0);
        _dayPill.HorizontalAlignment = HorizontalAlignment.Right;
        _dayPill.VerticalAlignment = VerticalAlignment.Top;
        _dayPill.IsHitTestVisible = false;
        _dayPill.Visibility = Visibility.Collapsed;
        _bar = new GalleryBar(this, words: everywhere);
        View = new Grid { Children = { _scroll, _hint, _dayPill, _bar.View } };
        View.SizeChanged += (_, args) => Sized(args.NewSize.Width);
        // On the screen, and how high is known: what it needs there is made.
        _scroll.Loaded += (_, _) =>
        {
            Make(_scroll.VerticalOffset);
            AskIfNear();
        };

        _dayTimer = View.DispatcherQueue.CreateTimer();
        _dayTimer.Interval = TimeSpan.FromMilliseconds(900);
        _dayTimer.IsRepeating = false;
        _dayTimer.Tick += (_, _) => Motion.Leave(_dayPill, 0);
        _lateTimer = View.DispatcherQueue.CreateTimer();
        _lateTimer.Interval = TimeSpan.FromMilliseconds(350);
        _lateTimer.IsRepeating = false;
        _lateTimer.Tick += (_, _) => Say(Strings.T("Loading…"));
    }

    // --- what it shows ---------------------------------------------------------------

    /// <summary>New contents were asked for. Another tab's go at once, those
    /// of the same tab stay until the new ones are here; should that take a
    /// moment, it says it is loading.</summary>
    public void Wait(bool leave)
    {
        if (leave)
        {
            _page.IsHitTestVisible = false;
            Say("");
            if (_shown.Count > 0 && Motion.Enabled)
            {
                Motion.Fade(_page, 0, Motion.Faster, Motion.EasyEase);
            }
            else
            {
                _page.Opacity = 0;
            }
        }
        if (leave || _items.Count == 0)
        {
            _lateTimer.Start();
        }
    }

    /// <summary>A tab's first page, in place of whatever there was.</summary>
    /// <param name="nothing">What to say when there is nothing.</param>
    /// <param name="single">Not by when they are from (sorted by size): the
    /// one heading over them all.</param>
    public void Show(string tab, IReadOnlyList<GalleryItem> items, GalleryEntrance entrance, string nothing, string single = "")
    {
        _lateTimer.Stop();
        Motion.Cancel(_page);
        _page.Opacity = 1;
        _page.IsHitTestVisible = true;
        _single = single;
        if (entrance == GalleryEntrance.Again && tab == Tab && _items.Count > 0)
        {
            // Those shown already stay the ones they are.
            Reflow(items.Select(item => _known.GetValueOrDefault(item.Key) ?? item).ToList(), top: true);
        }
        else
        {
            Clear();
            Tab = tab;
            Append(items);
            Lay();
            ScrollTo(0);
            Make(0);
            bool moves = items.Count > 0 && Motion.Enabled;
            if (moves && entrance is (GalleryEntrance.FromRight or GalleryEntrance.FromLeft))
            {
                Motion.DrillIn(_page, back: entrance == GalleryEntrance.FromLeft);
            }
            else if (moves)
            {
                Rise();
            }
        }
        Say(_items.Count == 0 ? nothing : "");
        _bar.Update();
        // Too few to scroll: the next page now.
        View.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, AskIfNear);
    }

    /// <summary>The next page.</summary>
    public void Add(IReadOnlyList<GalleryItem> items)
    {
        Append(items);
        Lay();
        Make(_scroll.VerticalOffset);
        View.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, AskIfNear);
    }

    /// <summary>Deleted: the others close up.</summary>
    public void Remove(IReadOnlyList<MessageItem> messages)
    {
        var gone = new HashSet<MessageItem>(messages);
        if (_items.Any(item => gone.Contains(item.Message)))
        {
            Reflow(_items.Where(item => !gone.Contains(item.Message)).ToList(), top: false);
            _bar.Update();
            AskIfNear();
        }
    }

    /// <summary>All of it goes: the tiles, and their pictures with them.</summary>
    public void Clear()
    {
        _lateTimer.Stop();
        _dayTimer.Stop();
        Motion.Cancel(_dayPill);
        _dayPill.Visibility = Visibility.Collapsed;
        Motion.Cancel(_page);
        foreach (GalleryPiece piece in _shown.Values)
        {
            piece.LetGo();
        }
        _shown.Clear();
        _page.Children.Clear();
        _items.Clear();
        _known.Clear();
        _sections.Clear();
        _picked.Clear();
        _kept.Clear();
        _page.Height = 0;
        if (Selecting)
        {
            Select(false);
        }
    }

    /// <summary>A file came: a photo's own, in its preview's place (the host
    /// draws it on the tile), or a document's.</summary>
    public MessageItem? FileCame(string chat, string id, string path)
    {
        if (Find(chat, id) is not { } item)
        {
            return null;
        }
        if (item.Message.Kind == "document")
        {
            item.Message.MediaArrived(path);
        }
        else
        {
            item.Message.MediaPath = path;
            // On its tile already, by who draws it (IGalleryHost.Draw).
            item.Drawn = _shown.ContainsKey(item) ? item.Wanted : 0;
        }
        return item.Message;
    }

    public GalleryItem? Find(string chat, string id) => _known.GetValueOrDefault((chat, id));

    /// <summary>What the tiles are seen through.</summary>
    public FrameworkElement Frame => _scroll;

    /// <summary>Where an item's tile is on the frame, scrolled as it is now;
    /// also while the gallery is off the screen. Null for one it hasn't.</summary>
    public Windows.Foundation.Rect? TileOf(string chat, string id) =>
        Find(chat, id) is { Width: > 0, Height: > 0 } item
            ? new Windows.Foundation.Rect(_side + item.X, item.Y - _scroll.VerticalOffset, item.Width, item.Height)
            : null;

    private void Say(string words)
    {
        bool said = _hint.Visibility == Visibility.Visible && _hint.Text == words;
        _hint.Text = words;
        _hint.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (words.Length > 0 && !said && Motion.Enabled)
        {
            Motion.SlideUp(_hint);
        }
    }

    private void Append(IReadOnlyList<GalleryItem> items)
    {
        foreach (GalleryItem item in items)
        {
            // Something that came meanwhile moved the pages on by one: what
            // was the last page's last is this one's first too.
            if (!_known.TryAdd(item.Key, item))
            {
                continue;
            }
            _items.Add(item);
            (string title, string dates) = _single.Length > 0 ? (_single, "") : _period(item.Message.Ts);
            if (_sections.Count == 0 || _sections[^1].Title != title || _sections[^1].Dates != dates)
            {
                _sections.Add(new GallerySection(title, dates));
            }
            _sections[^1].Boxes.Add(item);
        }
    }

    // --- where each is ---------------------------------------------------------------

    private void Lay()
    {
        if (_laidFor != _width)
        {
            _laidFor = _width;
            _sections.ForEach(section => section.Rows.Clear());
        }
        double high = Tab == "media"
            ? GalleryLayout.Photos<GalleryItem>(_sections, _width, _shape)
            : GalleryLayout.Cards<GalleryItem>(_sections, _width, Tab == "docs"
                ? GalleryLayout.Columns(_width, _shape.Docs, GalleryDoc.Narrowest)
                : GalleryLayout.Columns(_width, _shape.Links, GalleryLink.Narrowest));
        _page.Width = _width;
        _page.Height = _items.Count == 0 ? 0 : high + (Selecting ? BarRoom : 0) + 6;
    }

    /// <summary>The gallery has another width: laid out for it, at once.</summary>
    private void Sized(double width)
    {
        double room = Math.Max(120, width - 2 * _side);
        if (Math.Abs(room - _width) > 0.5)
        {
            _width = room;
            Lay();
        }
        Make(_scroll.VerticalOffset);
        AskIfNear();
    }

    /// <summary>How much of it is seen; before it is laid out, a guess.</summary>
    private double Seen => _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : 800;

    /// <summary>Where one is as last laid out: its tile may be elsewhere still.</summary>
    private static (double X, double Y, double Width, double Height) PlaceOf(object of) => of switch
    {
        GalleryItem item => (item.X, item.Y, item.Width, item.Height),
        GallerySection section => (section.X, section.Y, section.Width, GalleryHeading.High),
        _ => default,
    };

    /// <summary>Whether that is within this many screens of what is seen,
    /// with the page scrolled to there.</summary>
    private bool Near(object of, double top, int screens)
    {
        (_, double y, _, double height) = PlaceOf(of);
        return y + height >= top - screens * Seen && y <= top + (1 + screens) * Seen;
    }

    /// <summary>Makes what is on screen or a screen away from it, with the
    /// page scrolled to there, and lets go of what is far off.</summary>
    private void Make(double top)
    {
        _madeAt = top;
        double from = top - Seen, to = top + 2 * Seen;
        foreach (GallerySection section in _sections)
        {
            if (section.Y > to)
            {
                break;
            }
            if (section.Y + GalleryLayout.Head >= from)
            {
                Put(section, () => new GalleryHeading(this, section)).Place(section.X, section.Y, section.Width, GalleryHeading.High);
            }
            foreach (GalleryItem item in section.Boxes)
            {
                if (item.Y <= to && item.Y + item.Height >= from)
                {
                    Put(item, () => Tab switch
                    {
                        "docs" => new GalleryDoc(this, item),
                        "links" => new GalleryLink(this, item),
                        _ => new GalleryPhoto(this, item),
                    }).Place(item.X, item.Y, item.Width, item.Height);
                }
            }
        }
        foreach ((object of, GalleryPiece piece) in _shown.ToList())
        {
            if (Near(of, top, 2))
            {
                // Those a little farther off are moved along too, when it is
                // laid out anew: left where they were, they'd lie over others.
                (double x, double y, double width, double height) = PlaceOf(of);
                piece.Place(x, y, width, height);
            }
            else
            {
                Drop(of, piece);
                _page.Children.Remove(piece.View);
            }
        }
    }

    private GalleryPiece Put(object of, Func<GalleryPiece> make)
    {
        if (!_shown.TryGetValue(of, out GalleryPiece? piece))
        {
            _shown[of] = piece = make();
            piece.Show(Selecting, IsPicked(of), still: true);
            _page.Children.Add(piece.View);
        }
        return piece;
    }

    private void Drop(object of, GalleryPiece piece)
    {
        _shown.Remove(of);
        piece.LetGo();
        if (of is GalleryItem { Picture: not null } item)
        {
            Keep(item);
        }
    }

    /// <summary>A picture whose tile is gone (or was, by the time it was
    /// decoded): kept among the last few, for when it is scrolled back to.</summary>
    internal void Keep(GalleryItem item)
    {
        if (_shown.ContainsKey(item))
        {
            // It has another tile by now.
            return;
        }
        if (!ReferenceEquals(_known.GetValueOrDefault(item.Key), item))
        {
            item.Picture = null;
            item.Drawn = 0;
            return;
        }
        _kept.Enqueue(item);
        if (_kept.Count > PicturesKept && _kept.Dequeue() is { } oldest && !_shown.ContainsKey(oldest))
        {
            oldest.Picture = null;
            oldest.Drawn = 0;
        }
    }

    // --- motion ----------------------------------------------------------------------

    /// <summary>What it opens with rises into place, each row a moment after
    /// the one over it.</summary>
    private void Rise()
    {
        double seen = Seen;
        var storyboard = new Storyboard();
        foreach (GalleryPiece piece in _shown.Values.Where(piece => piece.Y < seen))
        {
            int after = (int)(Math.Max(0, piece.Y) / seen * 160);
            storyboard.Children.Add(Motion.Tween(piece.Move, "TranslateY", 20, 0, Motion.Slower, Motion.DecelerateMax, after: after));
            storyboard.Children.Add(Motion.Tween(piece.View, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMin, after: after));
        }
        if (storyboard.Children.Count > 0)
        {
            Motion.Play(_page, storyboard);
        }
    }

    /// <summary>Other items of the same tab, or fewer: those shown before go
    /// to their new places from where they are seen, new ones fade in and
    /// the rest (those now far from here too) fade out.</summary>
    /// <param name="top">From the top again; else where it is scrolled to.</param>
    private void Reflow(List<GalleryItem> items, bool top)
    {
        double was = _scroll.VerticalOffset, seen = Seen;
        Motion.Cancel(_page);
        // What is on screen, and where.
        Dictionary<GalleryPiece, (double X, double Y, double Width, double Height)> places = _shown.Values
            .Where(piece => piece.Y - was < seen && piece.Y + piece.Height > was)
            .ToDictionary(piece => piece, piece => (piece.X, piece.Y - was, piece.Width, piece.Height));
        List<GallerySection> before = _sections.ToList();
        _items.Clear();
        _known.Clear();
        _sections.Clear();
        Append(items);
        // A heading that stays is the same one, with others under it.
        for (int index = 0; index < _sections.Count; index++)
        {
            GallerySection section = _sections[index];
            if (before.Find(old => old.Title == section.Title && old.Dates == section.Dates) is { } same)
            {
                before.Remove(same);
                same.Boxes.Clear();
                same.Boxes.AddRange(section.Boxes);
                same.Rows.Clear();
                _sections[index] = same;
            }
        }
        _picked.IntersectWith(_items);
        Lay();
        double at = top ? 0 : Math.Clamp(was, 0, Math.Max(0, _page.Height - seen));

        var here = new HashSet<object>(_items);
        here.UnionWith(_sections);
        foreach ((object of, GalleryPiece piece) in _shown.Where(shown => !here.Contains(shown.Key) || !Near(shown.Key, at, 1)).ToList())
        {
            Drop(of, piece);
            if (Motion.Enabled && places.TryGetValue(piece, out var place))
            {
                // Under the others, where it was seen.
                Canvas.SetTop(piece.View, place.Y + at);
                Canvas.SetZIndex(piece.View, -1);
                piece.View.IsHitTestVisible = false;
                Motion.Fade(piece.View, 0, Motion.Faster, Motion.EasyEase, () => _page.Children.Remove(piece.View));
            }
            else
            {
                _page.Children.Remove(piece.View);
            }
        }
        ScrollTo(at);
        Make(at);
        foreach ((object of, GalleryPiece piece) in _shown)
        {
            piece.Show(Selecting, IsPicked(of), still: true);
        }
        if (!Motion.Enabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        foreach (GalleryPiece piece in _shown.Values)
        {
            if (!places.TryGetValue(piece, out var place))
            {
                if (piece.Y - at >= seen || piece.Y + piece.Height <= at)
                {
                    // Neither seen before nor now.
                    continue;
                }
                storyboard.Children.Add(Motion.Tween(piece.View, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMin, after: Motion.UltraFast));
                continue;
            }
            foreach ((string property, double from, double to) in new[]
            {
                ("TranslateX", place.X - piece.X, 0.0), ("TranslateY", place.Y - (piece.Y - at), 0.0),
                // A heading's words are never stretched.
                ("ScaleX", piece is GalleryHeading ? 1 : place.Width / piece.Width, 1.0),
                ("ScaleY", place.Height / piece.Height, 1.0),
            })
            {
                if (Math.Abs(from - to) > 0.001)
                {
                    storyboard.Children.Add(Motion.Tween(piece.Move, property, from, to, Motion.Slow, Motion.DecelerateMax));
                }
            }
        }
        if (storyboard.Children.Count > 0)
        {
            Motion.Play(_page, storyboard);
        }
    }

    // --- scrolling -------------------------------------------------------------------

    private void ScrollTo(double top)
    {
        // Not the user's doing: nothing is said of the day.
        _seenAt = top;
        if (_scroll.VerticalOffset != top)
        {
            _scroll.ChangeView(null, top, null, true);
        }
    }

    private void Scrolled()
    {
        // Out of the window for now (the viewer is open).
        if (!View.IsLoaded || _scroll.ViewportHeight <= 0)
        {
            return;
        }
        double top = _scroll.VerticalOffset;
        if (Math.Abs(top - _madeAt) > Seen * 0.3)
        {
            Make(top);
        }
        if (Math.Abs(top - _seenAt) > 0.5)
        {
            _seenAt = top;
            SayDay(top);
        }
        AskIfNear();
    }

    private void AskIfNear()
    {
        if (_items.Count > 0 && View.IsLoaded && _scroll.VerticalOffset > _scroll.ScrollableHeight - 800)
        {
            _host.NearEnd(this);
        }
    }

    /// <summary>While it is scrolled, beside the scroll bar: when what is at
    /// the top is from.</summary>
    private void SayDay(double top)
    {
        if (_single.Length > 0 || _scroll.ScrollableHeight <= 4
            || _items.Find(item => item.Y + item.Height > top + 8) is not { } first)
        {
            return;
        }
        _dayWords.Text = _day(first.Message.Ts);
        double room = _scroll.ViewportHeight;
        double thumb = Math.Max(32, room * room / _scroll.ExtentHeight);
        double at = Math.Clamp(top / _scroll.ScrollableHeight, 0, 1) * (room - thumb) + thumb / 2 - 14;
        _dayPill.Translation = new System.Numerics.Vector3(0, (float)Math.Clamp(at, 6, Math.Max(6, room - 34)), 32);
        if (Motion.Leaving(_dayPill))
        {
            Motion.Cancel(_dayPill);
        }
        else if (_dayPill.Visibility != Visibility.Visible)
        {
            _dayPill.Visibility = Visibility.Visible;
            Motion.FadeIn(_dayPill);
        }
        _dayTimer.Start();
    }

    // --- picking ---------------------------------------------------------------------

    private bool IsPicked(object of) => of switch
    {
        GalleryItem item => _picked.Contains(item),
        // A heading's are, when all of them are.
        GallerySection section => section.Boxes.Count > 0 && section.Boxes.TrueForAll(_picked.Contains),
        _ => false,
    };

    /// <summary>What is picked, in the order it is shown.</summary>
    public List<MessageItem> Picked() => _items.Where(_picked.Contains).Select(item => item.Message).ToList();

    public void Select(bool on)
    {
        if (Selecting == on)
        {
            return;
        }
        Selecting = on;
        _picked.Clear();
        Lay();
        ShowPicks();
    }

    public void Pick(GalleryItem item, bool on) => Pick(new[] { item }, on);

    /// <summary>Picks these, or lets go of them; the first one starts the picking.</summary>
    public void Pick(IReadOnlyList<GalleryItem> items, bool on)
    {
        if (on)
        {
            if (!Selecting)
            {
                Selecting = true;
                Lay();
            }
            _picked.UnionWith(items);
        }
        else
        {
            _picked.ExceptWith(items);
        }
        ShowPicks();
    }

    /// <summary>Clicked: picked while picking, else opened.</summary>
    public void Clicked(GalleryItem item)
    {
        if (Selecting)
        {
            Pick(item, !_picked.Contains(item));
        }
        else
        {
            _host.Open(this, item);
        }
    }

    public void Toggle(GalleryItem item) => Pick(item, !_picked.Contains(item));

    public void Toggle(GallerySection section) => Pick(section.Boxes, !IsPicked(section));

    private void ShowPicks()
    {
        foreach ((object of, GalleryPiece piece) in _shown)
        {
            piece.Show(Selecting, IsPicked(of), still: !Motion.Enabled);
        }
        _bar.Update();
    }

    public int PickedCount => _picked.Count;
}
