using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A chat's media in its info: how many photos, documents and links there
/// are, each opening the pane at its tab, over the newest few photos and
/// videos. Those are as wide as they were taken and one row high across the
/// card, as in the gallery; as few as it takes, and none missing.
/// </summary>
public sealed partial class MainWindow
{
    private sealed class InfoMedia
    {
        /// <summary>How many are asked for: more never fit in the row.</summary>
        public const int Most = 6;
        private const double Gap = 4;
        /// <summary>The row's height at most; and, when there are too few to
        /// reach across at that, what they are then.</summary>
        private const double Tallest = 132, WhenFew = 116, TabHigh = 34;

        private readonly MainWindow _window;
        private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = Gap };
        /// <summary>Where the row will be, till it is known what is in it; it
        /// goes as they come, over it.</summary>
        private readonly Border _room = new() { CornerRadius = new CornerRadius(6), Background = MediaGallery.Under, Visibility = Visibility.Collapsed };
        private readonly Grid _photos = new() { Margin = new Thickness(0, 6, 0, 0) };
        private readonly List<Button> _tiles = new();
        private readonly List<ViewerItem> _forViewer = new();
        private List<JsonElement> _items = new();
        private string? _shown;
        private double _across;

        public string Chat { get; }
        public string Name { get; }
        public Border View { get; }

        /// <summary>Asked for, and not come yet.</summary>
        public bool Waiting { get; set; }

        /// <summary>What comes into it when it fills late.</summary>
        public FrameworkElement[] Late => View.Visibility == Visibility.Visible && _tabs.MinHeight > 0 ? [_tabs, _row] : [View];

        /// <summary>There is something in it: what was kept, or what came.</summary>
        public bool Filled => _shown is not null;

        public InfoMedia(MainWindow window, string chat, string name)
        {
            _window = window;
            Chat = chat;
            Name = name;
            _photos.Children.Add(_room);
            _photos.Children.Add(_row);
            View = InfoPieces.Card(new Thickness(10, 8, 10, 10), _tabs, _photos);
            // Nothing to see until it is known that there is something.
            View.Visibility = Visibility.Collapsed;
            ((FrameworkElement)View.Child).SizeChanged += (_, args) =>
            {
                if (Math.Abs(args.NewSize.Width - _across) >= 1)
                {
                    _across = args.NewSize.Width;
                    Lay();
                }
            };
        }

        /// <summary>There are photos, though which isn't known yet: their
        /// place is kept, so that nothing moves when they come.</summary>
        public void Expect()
        {
            if (Filled || !Waiting)
            {
                return;
            }
            _tabs.MinHeight = TabHigh;
            _photos.MinHeight = Tallest;
            _room.Visibility = Visibility.Visible;
            View.Visibility = Visibility.Visible;
        }

        /// <summary>What there is. The same again changes nothing, so that
        /// no picture blinks.</summary>
        public void Fill(InfoStrip strip)
        {
            string raw = string.Join(',', strip.Counts) + string.Concat(strip.Items.Select(item => item.GetRawText()));
            if (raw == _shown)
            {
                return;
            }
            _shown = raw;
            if (_room.Visibility == Visibility.Visible)
            {
                _photos.MinHeight = 0;
                Motion.Fade(_room, 0, Motion.Enabled ? Motion.Gentle : 0, Motion.EasyEase, () => _room.Visibility = Visibility.Collapsed);
            }
            _items = strip.Items;
            _tabs.Children.Clear();
            for (int tab = 0; tab < MediaTabs.Length; tab++)
            {
                if (strip.Counts[tab] > 0)
                {
                    _tabs.Children.Add(Pill(tab, strip.Counts[tab]));
                }
            }
            View.Visibility = _tabs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _window.ForgetTiles("strip");
            _row.Children.Clear();
            _tiles.Clear();
            _forViewer.Clear();
            foreach (JsonElement item in _items)
            {
                string path = item.GetProperty("media_path").GetString() ?? "";
                _forViewer.Add(_window.GalleryViewerItem(item, MessageItem.CachedFileExists(path) ? path : "", Name));
            }
            _photos.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_across > 0)
            {
                Lay();
            }
        }

        private Button Pill(int tab, int count)
        {
            string name = MediaTabName(MediaTabs[tab]), many = count.ToString("N0");
            var words = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { InfoPieces.Words(name, 14, strong: true), InfoPieces.Words(many, 13, second: true) },
            };
            Button pill = InfoPieces.Quiet(words, TabHigh, null, () => _window.ShowMediaPane(Chat, Name, tab));
            pill.Padding = new Thickness(9, 0, 9, 0);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pill, $"{name}, {many}");
            return pill;
        }

        /// <summary>As many as make a row across the card that isn't too
        /// high; those there are, from the left, when they can't.</summary>
        private void Lay()
        {
            int count = 0;
            double ratios = 0, height = double.MaxValue;
            while (count < _items.Count && height > Tallest)
            {
                ratios += RatioOf(_items[count++]);
                height = (_across - (Gap * (count - 1))) / ratios;
            }
            bool across = height <= Tallest;
            height = across ? Math.Floor(height) : WhenFew;
            while (_row.Children.Count > count)
            {
                _row.Children.RemoveAt(_row.Children.Count - 1);
            }
            double left = _across;
            for (int index = 0; index < count; index++)
            {
                if (index == _tiles.Count)
                {
                    _tiles.Add(Tile(index));
                }
                Button tile = _tiles[index];
                // The last takes what the others' rounding leaves.
                tile.Width = across && index == count - 1 ? left : Math.Round(height * RatioOf(_items[index]));
                tile.Height = height;
                left -= tile.Width + Gap;
                if (index == _row.Children.Count)
                {
                    _row.Children.Add(tile);
                }
            }
        }

        /// <summary>Where a photo's tile is, and what it is seen through:
        /// null for one that isn't in the row.</summary>
        private (Windows.Foundation.Rect Place, Windows.Foundation.Rect Seen)? TileOf(ViewerItem item)
        {
            int index = _forViewer.FindIndex(of => of.Id == item.Id);
            return index >= 0 && index < _row.Children.Count
                && _window.PlaceInWindow((FrameworkElement)_row.Children[index]) is { } place
                && FindAncestor<ScrollViewer>(_row) is { } pane && _window.PlaceInWindow(pane) is { } seen
                    ? (place, seen)
                    : null;
        }

        private static double RatioOf(JsonElement item) =>
            GalleryLayout.RatioOf(item.GetProperty("width").GetInt32(), item.GetProperty("height").GetInt32());

        private Button Tile(int index)
        {
            JsonElement item = _items[index];
            string kind = item.GetProperty("kind").GetString() ?? "image";
            string path = item.GetProperty("media_path").GetString() ?? "";
            string thumb = item.GetProperty("thumb").GetString() ?? "";
            ViewerItem viewed = _forViewer[index];
            var image = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new ScaleTransform(),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            };
            image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => viewed.Preview = image.Source);
            double scale = _window.Content.XamlRoot?.RasterizationScale ?? 1;
            int pixels = (int)Math.Ceiling(Tallest * RatioOf(item) * scale);
            Pictured.FadeIn(image);
            _window.ShowTilePicture(image, Chat, viewed.Id, kind, path, thumb, MessageItem.CachedFileExists(path), pixels, "strip", FileSizeOf(item));
            var inside = new Grid { Children = { image } };
            if (kind is "video" or "ptv")
            {
                inside.Children.Add(Length(item.TryGetProperty("duration", out JsonElement length) ? length.GetInt32() : 0));
            }
            Button tile = PanelTab.Quiet(new Border { CornerRadius = new CornerRadius(6), Background = MediaGallery.Under, Child = inside }, Tallest, 6);
            tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            tile.VerticalContentAlignment = VerticalAlignment.Stretch;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, $"{viewed.Title}, {viewed.Time}");
            tile.Click += (_, _) => _window.OpenViewer(_forViewer.ToList(), index, TileOf);
            void Near(double by) => Motion.Scale(image, by, by, still: false, Motion.Slow);
            tile.PointerEntered += (_, _) => Near(Motion.Enabled ? 1.05 : 1);
            tile.PointerExited += (_, _) => Near(1);
            tile.PointerCanceled += (_, _) => Near(1);
            return tile;
        }

        /// <summary>That it is a video, and how long.</summary>
        internal static Border Length(int seconds)
        {
            var white = new SolidColorBrush(Microsoft.UI.Colors.White);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { GalleryPiece.Play(7) } };
            if (seconds > 0)
            {
                TextBlock length = InfoPieces.Words(Format.Duration(seconds), 11.5, strong: true);
                length.Foreground = white;
                row.Children.Add(length);
            }
            return new Border
            {
                Height = 18,
                Margin = new Thickness(6),
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA6, 0, 0, 0)),
                IsHitTestVisible = false,
                Child = row,
            };
        }
    }

    /// <summary>A chat's newest few, how many it has for each of the three
    /// tabs, and how many starred messages.</summary>
    private sealed record InfoStrip(List<JsonElement> Items, int[] Counts, int Starred);

    /// <summary>The info pane's media card; kept while the same chat's info
    /// is built again, its pictures with it.</summary>
    private InfoMedia? _infoMedia;

    /// <summary>Each chat's as last shown, for the session: there at once
    /// when its info opens again.</summary>
    private const int StripCacheLimit = 32;
    private readonly Dictionary<string, InfoStrip> _stripCache = new();
    private readonly LinkedList<string> _stripCacheOrder = new();

    /// <summary>The card, for the info being built.</summary>
    private Border MediaCard(string chat, string name)
    {
        if (_infoMedia is { } kept && kept.Chat == chat && TryDetach(kept.View))
        {
            return kept.View;
        }
        var card = new InfoMedia(this, chat, name) { Waiting = true };
        _infoMedia = card;
        if (_stripCache.TryGetValue(chat, out InfoStrip? known))
        {
            _stripCacheOrder.Remove(chat);
            _stripCacheOrder.AddLast(chat);
            card.Fill(known);
        }
        AskStrip(chat);
        return card.View;
    }

    /// <summary>The name the card's own few are asked for by, and come back
    /// with: never taken for the media pane's page, nor that for them.</summary>
    private const string StripTab = "strip";

    /// <summary>Asked once what is being done now is: after the rest of the
    /// chat's info, which the engine then has first.</summary>
    private void AskStrip(string chat) => DispatcherQueue.TryEnqueue(() => Engine.GetChatMedia(chat, StripTab, null, InfoMedia.Most));

    private DispatcherTimer? _starredCount;

    /// <summary>One of the messages of the info on screen was starred, or
    /// isn't any more: counted again, once several in a row are done.</summary>
    private void CountStarredSoon(string chat)
    {
        if (_infoStarred is null || _infoStarredOf != chat)
        {
            return;
        }
        if (_starredCount is null)
        {
            _starredCount = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _starredCount.Tick += (_, _) =>
            {
                _starredCount.Stop();
                if (_infoStarred is not null)
                {
                    AskStrip(_infoStarredOf);
                }
            };
        }
        _starredCount.Stop();
        _starredCount.Start();
    }

    /// <summary>How many of a chat's messages are starred, as far as is
    /// known yet.</summary>
    private int StarredOf(string chat) => _stripCache.TryGetValue(chat, out InfoStrip? known) ? known.Starred : 0;

    private void ClearStripCache()
    {
        _stripCache.Clear();
        _stripCacheOrder.Clear();
    }

    /// <summary>A chat's newest few and its numbers: kept, and shown should
    /// its info be open.</summary>
    private void InfoMediaArrived(string chat, JsonElement json)
    {
        var strip = new InfoStrip(
            json.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToList(),
            json.GetProperty("counts").EnumerateArray().Select(count => count.GetInt32()).ToArray(),
            json.GetProperty("starred").GetInt32());
        _stripCache[chat] = strip;
        _stripCacheOrder.Remove(chat);
        _stripCacheOrder.AddLast(chat);
        while (_stripCacheOrder.Count > StripCacheLimit && _stripCacheOrder.First is LinkedListNode<string> oldest)
        {
            _stripCache.Remove(oldest.Value);
            _stripCacheOrder.RemoveFirst();
        }
        if (_infoStarred is { } starred && _infoStarredOf == chat)
        {
            starred.Text = CountText(strip.Starred);
        }
        if (_infoMedia is not { } card || card.Chat != chat)
        {
            return;
        }
        card.Waiting = false;
        if (_revealFor is null && !card.Filled && strip.Counts.Any(count => count > 0))
        {
            // After the info was shown: it comes softly into the place kept
            // for it, or what is under it makes room.
            FrameworkElement[] late = card.Late;
            Motion.Reflow(card.View, () => card.Fill(strip), () => late);
        }
        else
        {
            card.Fill(strip);
        }
    }

    /// <summary>A number beside a setting; none for nothing.</summary>
    private static string CountText(int count) => count > 0 ? count.ToString("N0") : "";
}
