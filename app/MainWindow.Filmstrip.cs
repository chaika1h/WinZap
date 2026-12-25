using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The viewer's filmstrip: a rounded tile for each photo and video, in a
/// floating Fluent 2 card, the one showing framed in the accent. A chat's
/// history can be long, so a tile is only its place until it comes near
/// the part in view: then it gets what it shows, and its picture, a few
/// at a time and from the middle out, so the photo on the stage and the
/// viewer's motion are not kept waiting for them. The older photos that join
/// it leave the tiles it has as they are.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A filmstrip tile's side, and from one tile's start to the next.</summary>
    private const double FilmTile = 64;
    private const double FilmGap = 4;
    private const double FilmStride = FilmTile + FilmGap;

    /// <summary>The width a tile's photo is decoded at.</summary>
    private const int FilmPixels = 144;

    /// <summary>How many photos either side of the one opened are downloaded
    /// for the filmstrip.</summary>
    private const int FilmstripFetch = 12;

    private sealed class FilmstripTile(ViewerItem item)
    {
        public ViewerItem Item { get; } = item;
        public int Index { get; set; }
        public Border Frame { get; } = new() { Width = FilmTile, Height = FilmTile };
        /// <summary>Null while the tile is only its place.</summary>
        public Image? Picture { get; set; }
        /// <summary>The file its picture is of, once it is the photo's own.</summary>
        public string File { get; set; } = "";
        /// <summary>Its tick, shown while selecting (ViewerSelect).</summary>
        public Border? Mark { get; set; }
        public FontIcon? Tick { get; set; }
        /// <summary>Stops listening to its bubble.</summary>
        public Action? Unwatch { get; set; }
    }

    private StackPanel _filmstrip = null!;
    private ScrollViewer _filmstripScroll = null!;
    private Border _filmstripCard = null!;
    /// <summary>One for each of the viewer's items, in their order.</summary>
    private readonly List<FilmstripTile> _filmTiles = [];
    private FilmstripTile? _filmHovered;
    /// <summary>Kept unseen, its place held, until the chat's history has
    /// joined it: it had shown the few the chat has loaded, then grown.</summary>
    private bool _filmstripWaiting;
    private DispatcherQueueTimer? _filmstripWait;
    /// <summary>Tiles' photos are decoded this many at a time.</summary>
    private readonly SemaphoreSlim _filmDecoding = new(3);

    private Border BuildFilmstripCard()
    {
        _filmstrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = FilmGap, Padding = new Thickness(2) };
        _filmstripScroll = new ScrollViewer
        {
            Content = _filmstrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _filmstripScroll.PointerWheelChanged += (_, args) =>
        {
            int delta = args.GetCurrentPoint(_filmstripScroll).Properties.MouseWheelDelta;
            if (delta != 0)
            {
                args.Handled = true;
                _filmstripScroll.ChangeView(_filmstripScroll.HorizontalOffset - delta * 0.75, null, null, false);
            }
        };
        // Tiles filled as they come into view; the chat's older photos
        // asked for as the strip nears its start.
        _filmstripScroll.ViewChanged += (_, _) =>
        {
            if (_filmstripWaiting)
            {
                return;
            }
            LoadFilmstripNear(_filmstripScroll.HorizontalOffset);
            if (_filmstripScroll.HorizontalOffset < FilmStride * 4)
            {
                AskOlderViewerHistory();
            }
        };
        _filmstripScroll.SizeChanged += (_, _) =>
        {
            if (!_filmstripWaiting)
            {
                LoadFilmstripNear(_filmstripScroll.HorizontalOffset);
            }
        };
        _filmstripCard = FloatingCard(_filmstripScroll, 12);
        _filmstripCard.Padding = new Thickness(8, 6, 8, 6);
        _filmstripCard.HorizontalAlignment = HorizontalAlignment.Center;
        _filmstripCard.Margin = new Thickness(16, 4, 16, 14);
        return _filmstripCard;
    }

    // --- opening ----------------------------------------------------------------

    /// <summary>The viewer opens: a strip of its items, unseen until
    /// <see cref="SettleFilmstrip"/>, which comes with the chat's history
    /// (<paramref name="history"/>; or without it, if that takes too
    /// long), else at once.</summary>
    private void OpenFilmstrip(bool history)
    {
        ClearFilmstrip();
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
        _filmTiles.Clear();
        _filmHovered = null;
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
        var tile = new FilmstripTile(item);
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
        double offset = _filmstripScroll.HorizontalOffset + before * FilmStride;
        _filmstripCard.Visibility = _viewerItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _filmstripScroll.UpdateLayout();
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
        void FillNear(int index)
        {
            if (index >= first && index <= last && _filmTiles[index].Picture is null)
            {
                FillFilmstripTile(_filmTiles[index]);
            }
        }
    }

    /// <summary>What a tile shows: its picture, a video's length in a compact
    /// corner pill, the tick while selecting, and its frame.</summary>
    private void FillFilmstripTile(FilmstripTile tile)
    {
        ViewerItem item = tile.Item;
        var image = new Image { Stretch = Stretch.UniformToFill };
        tile.Picture = image;
        var inside = new Grid();
        inside.Children.Add(image);
        if (item.Kind is "video" or "audio")
        {
            inside.Children.Add(FilmstripPill(item));
        }
        inside.Children.Add(FilmstripTick(tile));
        Border frame = tile.Frame;
        frame.Padding = new Thickness(2);
        frame.CornerRadius = new CornerRadius(9);
        frame.BorderThickness = new Thickness(2);
        frame.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        frame.Child = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Child = inside,
        };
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
            _viewerIndex = tile.Index;
            ShowViewerItem();
        };
        PaintFilmstripFrame(tile);
        PaintFilmstripTick(tile);
        LoadFilmstripTile(tile);
    }

    private static Border FilmstripPill(ViewerItem item)
    {
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(new FontIcon
        {
            Glyph = item.Kind == "video" ? "\uE714" : "\uE8D6",
            FontSize = 9,
            Foreground = white,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (item.Duration > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = Format.Duration(item.Duration),
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = white,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return new Border
        {
            Margin = new Thickness(3),
            Padding = new Thickness(4, 1, 5, 2),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xB8, 0x10, 0x10, 0x10)),
            IsHitTestVisible = false,
            Child = content,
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
        if (photo is null)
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

    private void PaintFilmstripFrame(FilmstripTile? tile)
    {
        // One that is only its place has no frame to paint.
        if (tile?.Picture is null)
        {
            return;
        }
        tile.Frame.BorderBrush = tile.Index == _viewerIndex
            ? Res<Brush>("AccentFillColorDefaultBrush")
            : ReferenceEquals(tile, _filmHovered)
                ? Res<Brush>("ControlStrongStrokeColorDefaultBrush") ?? Res<Brush>("TextFillColorTertiaryBrush")
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    /// <summary>The one showing framed in the accent (and with
    /// <paramref name="bringIntoView"/>, brought to the middle).</summary>
    private void MarkFilmstrip(bool bringIntoView = true)
    {
        foreach (FilmstripTile tile in _filmTiles)
        {
            PaintFilmstripFrame(tile);
        }
        // Not while it waits to be seen: SettleFilmstrip puts it in its place.
        if (bringIntoView && !_filmstripWaiting)
        {
            CenterFilmstrip(animate: true);
        }
    }

    /// <summary>The one showing brought to the strip's middle, or as near
    /// as the strip goes. Where the strip will be.</summary>
    private double CenterFilmstrip(bool animate)
    {
        double middle = _filmstrip.Padding.Left + _viewerIndex * FilmStride + FilmTile / 2;
        double offset = Math.Clamp(middle - _filmstripScroll.ViewportWidth / 2, 0, Math.Max(0, _filmstripScroll.ScrollableWidth));
        _filmstripScroll.ChangeView(offset, null, null, !animate);
        return offset;
    }
}
