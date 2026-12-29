using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The viewer's filmstrip, in the middle of the line under the photo: a small
/// tile for each photo and video, the one showing opened out to its own shape
/// and always in the middle. A chat's history can be long, so a tile is only
/// its place until it comes near the part in view: then it gets what it
/// shows, and its picture, a few at a time and from the middle out, so the
/// photo on the stage and the viewer's motion are not kept waiting for them.
/// The older photos that join it leave the tiles it has as they are.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A tile's height and width; the one showing is wider, as its
    /// photo is. And from one tile's start to the next.</summary>
    private const double FilmTall = 44, FilmThin = 34, FilmWidest = 78, FilmSpace = 4;

    /// <summary>The same in whole pixels of the screen it is on. Windows lays
    /// a row out in those: at 125 % each tile was 0.4 wider than was reckoned
    /// here, and at 150 % a little was left to scroll past the last one.</summary>
    private double _filmNarrow = FilmThin, _filmGap = FilmSpace;
    private double FilmStride => _filmNarrow + _filmGap;

    private double FilmWhole(double length)
    {
        double scale = Math.Max(1, MessageItem.PixelsPerPoint);
        return Math.Round(length * scale) / scale;
    }

    /// <summary>The tiles as wide as this screen draws them.</summary>
    private void MeasureFilm()
    {
        (double was, _filmNarrow, _filmGap) = (_filmNarrow, FilmWhole(FilmThin), FilmWhole(FilmSpace));
        _filmstrip.Spacing = _filmGap;
        if (was == _filmNarrow)
        {
            return;
        }
        foreach (FilmstripTile tile in _filmTiles.Where(tile => tile.Frame.Width == was))
        {
            tile.Frame.Width = _filmNarrow;
        }
    }

    /// <summary>How long it takes from one to another, and how near the
    /// strip's ends its tiles begin to fade.</summary>
    private const double FilmMs = 380, FilmFades = 44;

    /// <summary>A tile's picture when it isn't the one showing.</summary>
    private const double FilmDim = 0.62;

    /// <summary>The width a tile's photo is decoded at.</summary>
    private const int FilmPixels = 144;

    /// <summary>How many photos either side of the one opened are downloaded
    /// for the filmstrip.</summary>
    private const int FilmstripFetch = 12;

    private sealed class FilmstripTile(ViewerItem item, double wide)
    {
        public ViewerItem Item { get; } = item;
        public int Index { get; set; }
        public Border Frame { get; } = new() { Width = wide, Height = FilmTall };
        /// <summary>What is in it, dimmed while it isn't the one showing.</summary>
        public Border? Inside { get; set; }
        /// <summary>Null while the tile is only its place.</summary>
        public Image? Picture { get; set; }
        /// <summary>The file its picture is of, once it is the photo's own.</summary>
        public string File { get; set; } = "";
        /// <summary>Its tick, shown while selecting (ViewerSelect).</summary>
        public Border? Mark { get; set; }
        public FrameworkElement? Tick { get; set; }
        /// <summary>It answers the pointer: once, however often it is filled.</summary>
        public bool Wired { get; set; }
        /// <summary>Stops listening to its bubble.</summary>
        public Action? Unwatch { get; set; }
    }

    private StackPanel _filmstrip = null!;
    private ScrollViewer _filmstripScroll = null!;
    /// <summary>Round the strip: unseen until the strip is in its place.</summary>
    private Grid _filmstripCard = null!;
    /// <summary>One for each of the viewer's items, in their order.</summary>
    private readonly List<FilmstripTile> _filmTiles = [];
    private FilmstripTile? _filmHovered;
    /// <summary>Kept unseen, its place held, until the chat's history has
    /// joined it: it had shown the few the chat has loaded, then grown.</summary>
    private bool _filmstripWaiting;
    private DispatcherQueueTimer? _filmstripWait;
    /// <summary>Those that show something: near the part in view.</summary>
    private readonly HashSet<FilmstripTile> _filmFilled = [];
    /// <summary>How far from the part in view a tile keeps its picture.</summary>
    private const int FilmKept = 60;
    private FilmstripTile? _filmMarked;
    /// <summary>Tiles' photos are decoded this many at a time.</summary>
    private readonly SemaphoreSlim _filmDecoding = new(3);

    private Grid BuildFilmstrip()
    {
        _filmstrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = FilmSpace, VerticalAlignment = VerticalAlignment.Center };
        _filmstripScroll = new ScrollViewer
        {
            Content = _filmstrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
        };
        _filmstripScroll.PointerWheelChanged += (_, args) =>
        {
            int delta = args.GetCurrentPoint(_filmstripScroll).Properties.MouseWheelDelta;
            if (delta != 0)
            {
                args.Handled = true;
                EndFilm();
                _filmstripScroll.ChangeView(_filmstripScroll.HorizontalOffset - delta * 0.75, null, null, false);
            }
        };
        _filmstrip.PointerPressed += (_, _) => EndFilm();
        // Tiles filled as they come into view; the chat's older photos
        // asked for as the strip nears its start.
        _filmstripScroll.ViewChanged += (_, _) =>
        {
            if (_filmstripWaiting || !_viewerOpen)
            {
                return;
            }
            LoadFilmstripNear(_filmstripScroll.HorizontalOffset);
            FadeFilmEnds(_filmstripScroll.HorizontalOffset);
            if (_filmstripScroll.HorizontalOffset - _filmstrip.Padding.Left < FilmStride * 4)
            {
                AskOlderViewerHistory();
            }
        };
        _filmstripScroll.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_filmstripWaiting && _viewerOpen)
            {
                MeasureFilm();
                LoadFilmstripNear(CenterFilmstrip(animate: false));
            }
        });
        _filmstripCard = new Grid { Children = { _filmstripScroll } };
        return _filmstripCard;
    }

    /// <summary>As much clear at each end as brings the first and the last one
    /// to the strip's middle, and no further.</summary>
    private void PadFilmstrip()
    {
        if (_filmTiles.Count == 0)
        {
            return;
        }
        double half = _filmstripScroll.ActualWidth / 2;
        var clear = new Thickness(FilmClear(half, _filmTiles[0].Frame.Width), 0, FilmClear(half, _filmTiles[^1].Frame.Width), 0);
        if (_filmstrip.Padding != clear)
        {
            _filmstrip.Padding = clear;
        }
    }

    private double FilmClear(double half, double wide) => FilmWhole(Math.Max(0, half - (wide / 2)));

    // --- opening ----------------------------------------------------------------

    /// <summary>The viewer opens: a strip of its items, unseen until
    /// <see cref="SettleFilmstrip"/>, which comes with the chat's history
    /// (<paramref name="history"/>; or without it, if that takes too
    /// long), else at once.</summary>
    private void OpenFilmstrip(bool history)
    {
        ClearFilmstrip();
        MeasureFilm();
        MergeFilmstrip();
        _filmstripWaiting = true;
        Motion.Cancel(_filmstripCard);
        _filmstripCard.Opacity = 0;
        _filmstripCard.Visibility = history || _viewerItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (!history)
        {
            DispatcherQueue.TryEnqueue(SettleFilmstrip);
            return;
        }
        if (_filmstripWait is null)
        {
            _filmstripWait = DispatcherQueue.CreateTimer();
            _filmstripWait.Interval = TimeSpan.FromMilliseconds(400);
            _filmstripWait.IsRepeating = false;
            _filmstripWait.Tick += (_, _) => SettleFilmstrip();
        }
        _filmstripWait.Start();
    }

    /// <summary>The strip in its place, around the one showing, and seen.</summary>
    private void SettleFilmstrip()
    {
        if (!_filmstripWaiting || !_viewerOpen)
        {
            return;
        }
        _filmstripWaiting = false;
        _filmstripWait?.Stop();
        _filmstripCard.Opacity = 1;
        if (_viewerItems.Count < 2)
        {
            _filmstripCard.Visibility = Visibility.Collapsed;
            return;
        }
        _filmstripScroll.UpdateLayout();
        LoadFilmstripNear(CenterFilmstrip(animate: false));
        FadeFilmEnds(_filmTo);
        Motion.FadeIn(_filmstripCard);
    }

    /// <summary>Its tiles and their pictures go.</summary>
    private void ClearFilmstrip()
    {
        _filmstripWaiting = false;
        _filmstripWait?.Stop();
        foreach (FilmstripTile tile in _filmTiles)
        {
            tile.Unwatch?.Invoke();
        }
        EndFilm();
        _filmChanging.Clear();
        _filmTiles.Clear();
        _filmFilled.Clear();
        _filmHovered = null;
        _filmMarked = null;
        _filmstrip.Children.Clear();
        ForgetTiles("viewer");
    }

    /// <summary>A tile for each of the viewer's items, in their order: those
    /// it has already stay as they are, the new ones go in between.</summary>
    private void MergeFilmstrip()
    {
        var had = new Dictionary<ViewerItem, FilmstripTile>(ReferenceEqualityComparer.Instance);
        foreach (FilmstripTile tile in _filmTiles)
        {
            had[tile.Item] = tile;
        }
        for (int index = 0; index < _viewerItems.Count; index++)
        {
            ViewerItem item = _viewerItems[index];
            if (index < _filmTiles.Count && ReferenceEquals(_filmTiles[index].Item, item))
            {
                _filmTiles[index].Index = index;
                continue;
            }
            if (had.TryGetValue(item, out FilmstripTile? tile))
            {
                int from = _filmTiles.IndexOf(tile);
                _filmTiles.RemoveAt(from);
                _filmstrip.Children.RemoveAt(from);
            }
            else
            {
                tile = NewFilmstripTile(item);
            }
            tile.Index = index;
            _filmTiles.Insert(index, tile);
            _filmstrip.Children.Insert(index, tile.Frame);
        }
    }

    private FilmstripTile NewFilmstripTile(ViewerItem item)
    {
        var tile = new FilmstripTile(item, _filmNarrow);
        if (item.Message is MessageItem message)
        {
            PropertyChangedEventHandler handler = (_, args) =>
            {
                if (args.PropertyName == nameof(MessageItem.Picture))
                {
                    PreviewChanged(tile.Index);
                }
            };
            message.PropertyChanged += handler;
            tile.Unwatch = () => message.PropertyChanged -= handler;
        }
        return tile;
    }

    /// <summary>The chat's older photos joined the viewer's items: their
    /// tiles, with what is in view kept where it was.</summary>
    private void FilmstripGrew(int before)
    {
        MergeFilmstrip();
        if (_filmstripWaiting)
        {
            SettleFilmstrip();
            return;
        }
        bool moving = _filmMoving;
        EndFilm();
        double was = _filmstrip.Padding.Left;
        PadFilmstrip();
        double offset = _filmstripScroll.HorizontalOffset + (before * FilmStride) + (_filmstrip.Padding.Left - was);
        _filmstripCard.Visibility = _viewerItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _filmstripScroll.UpdateLayout();
        if (moving)
        {
            offset = CenterFilmstrip(animate: false);
        }
        _filmstripScroll.ChangeView(offset, null, null, true);
        LoadFilmstripNear(offset);
    }

    // --- its tiles --------------------------------------------------------------

    /// <summary>The tiles in view with the strip at <paramref name="offset"/>,
    /// and a few either side, filled: the middle ones first.</summary>
    private void LoadFilmstripNear(double offset)
    {
        double width = _filmstripScroll.ViewportWidth > 0 ? _filmstripScroll.ViewportWidth : Root.ActualWidth;
        double left = offset - _filmstrip.Padding.Left;
        int first = Math.Max(0, (int)Math.Floor(left / FilmStride) - 8);
        int last = Math.Min(_filmTiles.Count - 1, (int)Math.Ceiling((left + width) / FilmStride) + 8);
        int middle = (first + last) / 2;
        for (int away = 0; middle - away >= first || middle + away <= last; away++)
        {
            FillNear(middle + away);
            if (away > 0)
            {
                FillNear(middle - away);
            }
        }
        // A long way through a long history: those far back are let go.
        if (_filmFilled.Count > last - first + 2 * FilmKept)
        {
            foreach (FilmstripTile far in _filmFilled.Where(tile => tile.Index < first - FilmKept || tile.Index > last + FilmKept).ToList())
            {
                EmptyFilmstripTile(far);
            }
        }
        void FillNear(int index)
        {
            if (index >= first && index <= last && _filmTiles[index].Picture is null)
            {
                FillFilmstripTile(_filmTiles[index]);
            }
        }
    }

    /// <summary>Only its place again.</summary>
    private void EmptyFilmstripTile(FilmstripTile tile)
    {
        _filmFilled.Remove(tile);
        if (tile.Inside is Border inside)
        {
            Motion.Cancel(inside);
        }
        tile.Frame.Child = null;
        (tile.Picture, tile.Inside, tile.Mark, tile.Tick, tile.File) = (null, null, null, null, "");
    }

    /// <summary>What a tile shows: its picture, a video's sign, the tick while
    /// selecting, and the edge of a ticked one.</summary>
    private void FillFilmstripTile(FilmstripTile tile)
    {
        ViewerItem item = tile.Item;
        _filmFilled.Add(tile);
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        tile.Picture = image;
        var inside = new Grid { Children = { image } };
        if (item.Kind is "video" or "audio")
        {
            inside.Children.Add(new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Child = FluentIcons.Make(item.Kind == "video" ? FluentIcons.Play : FluentIcons.Audio, 12, new SolidColorBrush(Microsoft.UI.Colors.White)),
            });
        }
        tile.Inside = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Child = inside,
        };
        tile.Frame.Child = new Grid { Children = { tile.Inside, FilmstripTick(tile) } };
        WireFilmstripTile(tile);
        PaintFilmstripFrame(tile, atOnce: true);
        PaintFilmstripTick(tile);
        LoadFilmstripTile(tile);
    }

    private void WireFilmstripTile(FilmstripTile tile)
    {
        if (tile.Wired)
        {
            return;
        }
        tile.Wired = true;
        Border frame = tile.Frame;
        frame.CornerRadius = new CornerRadius(8);
        frame.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // Pointed at, it lifts a little.
        frame.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        AutomationProperties.SetName(frame, tile.Item.Kind == "video" ? Strings.T("Video") : Strings.T("Photo"));
        Cursors.Clickable(frame);
        frame.PointerEntered += (_, _) =>
        {
            FilmstripTile? was = _filmHovered;
            _filmHovered = tile;
            PaintFilmstripFrame(was);
            PaintFilmstripFrame(tile);
        };
        frame.PointerExited += (_, _) =>
        {
            if (ReferenceEquals(_filmHovered, tile))
            {
                _filmHovered = null;
                PaintFilmstripFrame(tile);
            }
        };
        frame.Tapped += (_, _) =>
        {
            if (_viewerSelecting)
            {
                TogglePicked(tile.Index);
            }
            if (tile.Index != _viewerIndex)
            {
                GoToViewerItem(tile.Index);
            }
        };
    }

    private void LoadFilmstripTile(FilmstripTile tile)
    {
        ViewerItem item = tile.Item;
        Image image = tile.Picture!;
        bool downloaded = item.Path.Length > 0 && File.Exists(item.Path);
        if (item.Message is null)
        {
            // From the chat's history, no bubble here: what its tile shows
            // is the viewer's preview of it too.
            image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (image.Source is not null && item.Preview is null)
                {
                    item.Preview = image.Source;
                }
            });
        }
        if (item.Kind == "image" && downloaded)
        {
            _ = ShowFilmstripPhotoAsync(tile, item.Path);
            return;
        }
        if (item.Message is not MessageItem message)
        {
            // Its picture as the Media window's tiles get theirs.
            ShowTilePicture(image, item.Chat, item.Id, item.Kind, item.Path, item.Thumb, downloaded, 160, "viewer", item.FileSize);
            return;
        }
        // A bubble never scrolled to hasn't decoded its picture yet.
        message.LoadVisuals();
        image.Source = item.Preview;
        if (image.Source is null && item.Kind == "video" && downloaded)
        {
            _ = SetVideoFrameAsync(image, item.Path);
        }
        // Photos near the one opened are fetched for their tiles; the rest,
        // and videos, get the server's small preview if they came without one.
        if (item.Kind == "image" && !downloaded && Math.Abs(tile.Index - _viewerIndex) <= FilmstripFetch && _settings.AutoDownloadPhotos
            && !message.MediaRequested)
        {
            message.MediaRequested = true;
            Engine.GetMedia(item.Chat, item.Id, auto: true);
        }
        if (item.Kind is "image" or "video" && !downloaded && item.Preview is null && !message.HasPreview && !message.ThumbRequested)
        {
            message.ThumbRequested = true;
            Engine.GetThumb(item.Chat, item.Id);
        }
        if (image.Source is null && item.Kind is "image" or "video")
        {
            SayEmpty(image, item.Kind, (item.Chat, item.Id));
        }
    }

    /// <summary>A downloaded photo on its tile, in its turn.</summary>
    private async Task ShowFilmstripPhotoAsync(FilmstripTile tile, string path)
    {
        if (tile.Picture is not Image image || tile.File == path)
        {
            return;
        }
        tile.File = path;
        ImageSource? photo = null;
        await _filmDecoding.WaitAsync();
        try
        {
            // Not one whose viewer closed while it waited.
            if (tile.Index < _filmTiles.Count && ReferenceEquals(_filmTiles[tile.Index], tile))
            {
                photo = await Pictures.LoadReadyAsync(path, FilmPixels);
            }
        }
        finally
        {
            _filmDecoding.Release();
        }
        if (photo is null
            || tile.Index >= _filmTiles.Count
            || !ReferenceEquals(_filmTiles[tile.Index], tile)
            || !ReferenceEquals(tile.Picture, image))
        {
            return;
        }
        bool blank = image.Source is null;
        image.Source = photo;
        if (blank)
        {
            Motion.FadeIn(image);
        }
    }

    /// <summary>What an item's tile shows now, if it shows anything.</summary>
    private ImageSource? FilmstripPicture(ViewerItem item) =>
        _viewerIndex < _filmTiles.Count && ReferenceEquals(_filmTiles[_viewerIndex].Item, item)
            ? _filmTiles[_viewerIndex].Picture?.Source
            : null;

    /// <summary>An item's preview or picture changed: its tile, and the stage
    /// while it waits for the file.</summary>
    private void PreviewChanged(int index)
    {
        if (index >= _filmTiles.Count)
        {
            return;
        }
        FilmstripTile tile = _filmTiles[index];
        ViewerItem item = tile.Item;
        if (tile.Picture is Image image)
        {
            if (item.Kind == "image" && item.Path.Length > 0 && File.Exists(item.Path))
            {
                _ = ShowFilmstripPhotoAsync(tile, item.Path);
            }
            else if (item.Preview is ImageSource preview)
            {
                image.Source = preview;
            }
        }
        if (index == _viewerIndex && _viewerOpen && _viewerRing.IsActive)
        {
            PhotoPreviewChanged(item);
        }
    }

    // --- the one showing --------------------------------------------------------

    private void PaintFilmstripFrame(FilmstripTile? tile, bool atOnce = false)
    {
        // One that is only its place has nothing to paint.
        if (tile?.Inside is not Border inside)
        {
            return;
        }
        bool hovered = ReferenceEquals(tile, _filmHovered), picked = _viewerSelecting && _viewerPicked.Contains(tile.Item);
        double seen = tile.Index == _viewerIndex || hovered || _viewerSelecting ? 1 : FilmDim;
        if (atOnce)
        {
            inside.Opacity = seen;
        }
        else if (inside.Opacity != seen)
        {
            Motion.Fade(inside, seen, Motion.Fast, Motion.EasyEase);
        }
        tile.Frame.Translation = new System.Numerics.Vector3(0, hovered && Motion.Enabled ? -3 : 0, 0);
        tile.Frame.BorderThickness = new Thickness(picked ? 2 : 0);
        tile.Frame.BorderBrush = picked ? Theme.Brush("AccentFillColorDefaultBrush") : null;
    }

    /// <summary>The one showing bright (and with
    /// <paramref name="bringIntoView"/>, opened out in the middle).</summary>
    private void MarkFilmstrip(bool bringIntoView = true)
    {
        // Only the one it was and the one it is: there can be thousands.
        FilmstripTile? was = _filmMarked;
        _filmMarked = _viewerIndex < _filmTiles.Count ? _filmTiles[_viewerIndex] : null;
        if (!ReferenceEquals(was, _filmMarked))
        {
            PaintFilmstripFrame(was);
        }
        PaintFilmstripFrame(_filmMarked);
        // Not while it waits to be seen: SettleFilmstrip puts it in its place.
        if (bringIntoView && !_filmstripWaiting)
        {
            CenterFilmstrip(animate: true);
        }
    }

    // --- from one to another ------------------------------------------------------

    /// <summary>The tiles on their way to another width: the one opened out,
    /// and those that were.</summary>
    private readonly List<(FilmstripTile Tile, double From, double To)> _filmChanging = [];
    private double _filmFrom, _filmTo;
    private long _filmSince;
    private bool _filmMoving;

    private double FilmWidth(ViewerItem item) =>
        FilmWhole(item.Width > 0 && item.Height > 0 ? Math.Clamp(FilmTall * item.Width / item.Height, FilmTall, FilmWidest) : FilmTall);

    /// <summary>The one showing opened out and brought to the strip's middle,
    /// the last one closed: both with each frame, so that neither pulls the
    /// strip away from the other. Returns where the strip will be.</summary>
    private double CenterFilmstrip(bool animate)
    {
        if (_viewerIndex >= _filmTiles.Count)
        {
            return _filmstripScroll.HorizontalOffset;
        }
        FilmstripTile showing = _filmTiles[_viewerIndex];
        List<FilmstripTile> others = _filmChanging.Select(change => change.Tile).Where(tile => !ReferenceEquals(tile, showing)).ToList();
        _filmChanging.Clear();
        foreach (FilmstripTile tile in others.Where(tile => tile.Frame.Width != _filmNarrow))
        {
            _filmChanging.Add((tile, tile.Frame.Width, _filmNarrow));
        }
        double wide = FilmWidth(showing.Item);
        _filmChanging.Add((showing, showing.Frame.Width, wide));
        _filmFrom = _filmstripScroll.HorizontalOffset;
        double half = _filmstripScroll.ActualWidth / 2;
        _filmTo = Math.Max(0, FilmClear(half, _viewerIndex == 0 ? wide : _filmNarrow) + (_viewerIndex * FilmStride) + (wide / 2) - half);
        if (!animate || !Motion.Enabled)
        {
            EndFilm();
            PutFilm(1);
            return _filmTo;
        }
        _filmSince = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_filmMoving)
        {
            _filmMoving = true;
            CompositionTarget.Rendering += FilmFrame;
        }
        return _filmTo;
    }

    private void FilmFrame(object? sender, object args)
    {
        double moment = System.Diagnostics.Stopwatch.GetElapsedTime(_filmSince).TotalMilliseconds / FilmMs;
        if (moment >= 1)
        {
            EndFilm();
            PutFilm(1);
            return;
        }
        PutFilm(Motion.At(Motion.DecelerateMax, moment));
    }

    private void PutFilm(double along)
    {
        foreach ((FilmstripTile tile, double from, double to) in _filmChanging)
        {
            tile.Frame.Width = from + ((to - from) * along);
        }
        PadFilmstrip();
        if (along >= 1)
        {
            // As wide as it gets, before it is told how far to go; with the
            // last one in the middle all the way, so that nothing is left for
            // the wheel to move.
            _filmstripScroll.UpdateLayout();
            if (_viewerIndex == _filmTiles.Count - 1)
            {
                _filmTo = _filmstripScroll.ScrollableWidth;
            }
        }
        _filmstripScroll.ChangeView(_filmFrom + ((_filmTo - _filmFrom) * along), null, null, true);
    }

    /// <summary>The strip is moved by something else now: the widths are what
    /// they were to be.</summary>
    private void EndFilm()
    {
        if (!_filmMoving)
        {
            return;
        }
        _filmMoving = false;
        CompositionTarget.Rendering -= FilmFrame;
        foreach ((FilmstripTile tile, _, double to) in _filmChanging)
        {
            tile.Frame.Width = to;
        }
        PadFilmstrip();
    }

    /// <summary>The strip's tiles fade towards its ends.</summary>
    private void FadeFilmEnds(double offset)
    {
        double wide = _filmstripScroll.ActualWidth;
        int first = Math.Max(0, (int)Math.Floor((offset - _filmstrip.Padding.Left) / FilmStride) - 2);
        int last = Math.Min(_filmTiles.Count - 1, first + (int)Math.Ceiling(wide / FilmStride) + 4);
        for (int index = first; index <= last; index++)
        {
            Border frame = _filmTiles[index].Frame;
            // The one opened out pushes those after it on.
            double pushed = index > _viewerIndex && _viewerIndex < _filmTiles.Count ? _filmTiles[_viewerIndex].Frame.Width - _filmNarrow : 0;
            double middle = _filmstrip.Padding.Left + (index * FilmStride) + pushed + (frame.Width / 2) - offset;
            frame.Opacity = Math.Clamp(Math.Min(middle, wide - middle) / FilmFades, 0, 1);
        }
    }
}
