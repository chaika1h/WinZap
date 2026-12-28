using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// A chat's "Media, links and docs": from the chat's info, a pane with a
/// gallery (MediaGallery) under its three tabs, as the Media window has for
/// every chat. Older ones load as it is scrolled down.
/// </summary>
public sealed partial class MainWindow
{
    private Border _mediaPane = null!;
    private PanelStrip _mediaStrip = null!;
    private MediaGallery _mediaGallery = null!;

    private string _mediaChat = "";
    private string _mediaChatName = "";
    private string _mediaTab = "media";
    private (long Ts, string Id)? _mediaOldest;
    private bool _mediaMore;
    private bool _mediaLoading;
    private GalleryEntrance _mediaEntrance;

    private const int MediaPage = 90;

    [GeneratedRegex(@"(https?://|www\.)[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    private void BuildMediaPane()
    {
        _mediaStrip = new PanelStrip(44, 0, MediaTabs.Select((tab, index) =>
            new PanelTab(MediaTabName(tab), 0, () => PickMediaTab(index), words: MediaTabName(tab), size: 14.5)));
        _mediaGallery = new MediaGallery(this, everywhere: false, PaneWidth, side: 14, ts => (MonthLabel(ts), ""), MediaDay);

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                GalleryBar.Tool(PanelIcons.Back, Strings.T("Back to the chat's info (Esc)"), () => HideMediaPane(backToInfo: true)),
                _mediaStrip.View,
            },
        };
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                GalleryBar.Tool(PanelIcons.Pick, Strings.T("Select"), () => _mediaGallery.Select(!_mediaGallery.Selecting), 36, 19),
                GalleryBar.Tool(PanelIcons.Download, Strings.T("Export media…"), () =>
                {
                    if (_mediaChat.Length > 0)
                    {
                        _ = ExportChatMediaAsync(_mediaChat, _mediaChatName);
                    }
                }, 36, 19),
            },
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(new Grid { Padding = new Thickness(6, 0, 8, 0), Children = { header, tools } });
        Grid.SetRow(_mediaGallery.View, 1);
        layout.Children.Add(_mediaGallery.View);
        _mediaPane = SidePane(layout);
        // Gone from sight, however it went: its pictures go too.
        _mediaPane.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (_mediaPane.Visibility == Visibility.Collapsed)
            {
                _mediaGallery.Clear();
            }
        });
    }

    /// <summary>From the chat's info: the pane, on one of its three tabs.</summary>
    private void ShowMediaPane(string chat, string name, int tab)
    {
        LeaveInfo();
        _mediaChat = chat;
        _mediaChatName = name;
        CloseSidePanes(keep: _mediaPane);
        ShowSidePane(_mediaPane);
        _mediaStrip.Mark(tab);
        _mediaGallery.Clear();
        LoadMediaTab(MediaTabs[tab], GalleryEntrance.Open);
    }

    private void HideMediaPane(bool backToInfo)
    {
        if (_mediaPane.Visibility != Visibility.Visible)
        {
            return;
        }
        Motion.SlideOut(_mediaPane);
        if (!backToInfo || !ReturnToInfo(_mediaChat))
        {
            ScheduleComposerFocusRestore();
        }
    }

    /// <summary>Esc while picking in the pane: the picking ends.</summary>
    private bool PaneSelectBack()
    {
        if (!_mediaGallery.Selecting || _mediaPane.Visibility != Visibility.Visible)
        {
            return false;
        }
        _mediaGallery.Select(false);
        return true;
    }

    private void PickMediaTab(int index)
    {
        if (MediaTabs[index] != _mediaTab)
        {
            GalleryEntrance entrance = index > Array.IndexOf(MediaTabs, _mediaTab) ? GalleryEntrance.FromRight : GalleryEntrance.FromLeft;
            _mediaStrip.Mark(index);
            LoadMediaTab(MediaTabs[index], entrance);
        }
    }

    private void LoadMediaTab(string tab, GalleryEntrance entrance)
    {
        _mediaGallery.Select(false);
        _mediaTab = tab;
        _mediaEntrance = entrance;
        _mediaOldest = null;
        _mediaMore = false;
        _mediaLoading = true;
        _mediaGallery.Wait(leave: entrance != GalleryEntrance.Open);
        Engine.GetChatMedia(_mediaChat, tab, null, MediaPage);
    }

    /// <summary>Near the end: the next page back.</summary>
    private void MoreMediaPane()
    {
        if (_mediaMore && !_mediaLoading)
        {
            _mediaLoading = true;
            Engine.GetChatMedia(_mediaChat, _mediaTab, _mediaOldest, MediaPage);
        }
    }

    /// <summary>The "chat_media" event: for the info pane's strip, or the pane.</summary>
    private void ChatMediaArrived(JsonElement json)
    {
        if (BulkExportChatMediaArrived(json))
        {
            return;
        }
        string chat = json.GetProperty("chat").GetString() ?? "";
        string tab = json.GetProperty("tab").GetString() ?? "";
        if (tab == ViewerHistoryTab)
        {
            ViewerHistoryArrived(chat, json);
            return;
        }
        if (tab == StripTab)
        {
            InfoMediaArrived(chat, json);
            TryRevealDetails();
            return;
        }
        bool paged = json.GetProperty("paged").GetBoolean();
        List<JsonElement> items = json.GetProperty("items").EnumerateArray().ToList();
        if (_mediaPane.Visibility != Visibility.Visible || !_mediaLoading || chat != _mediaChat || tab != _mediaTab || paged != (_mediaOldest is not null))
        {
            return;
        }
        _mediaLoading = false;
        _mediaMore = json.GetProperty("more").GetBoolean();
        if (items.Count > 0)
        {
            _mediaOldest = (items[^1].GetProperty("ts").GetInt64(), items[^1].GetProperty("id").GetString() ?? "");
        }
        List<GalleryItem> shown = items.Select(item => GalleryItemOf(item, tab, _mediaChatName, everywhere: false)).OfType<GalleryItem>().ToList();
        if (paged)
        {
            _mediaGallery.Add(shown);
        }
        else
        {
            _mediaGallery.Show(tab, shown, _mediaEntrance, tab switch
            {
                "docs" => Strings.T("No documents in this chat."),
                "links" => Strings.T("No links in this chat."),
                _ => Strings.T("No photos or videos in this chat."),
            });
        }
    }

    // --- media -------------------------------------------------------------------

    /// <summary>"This month", then the month's name (with the year when not
    /// this year), as WhatsApp groups them.</summary>
    private static string MonthLabel(long ts)
    {
        DateTime when = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
        DateTime now = DateTime.Now;
        return when.Year == now.Year && when.Month == now.Month ? Strings.T("This month")
            : when.ToString(Strings.Dates(when.Year == now.Year ? "MMMM" : "MMMM yyyy"));
    }

    /// <summary>A tile without its file's own picture yet: given the preview
    /// when it comes, and the photo (or a video's frame) once the file is
    /// here, opened in the viewer, say. Owner is the list it
    /// is in ("strip", "gallery"), which forgets it when it goes.</summary>
    private sealed record WaitingTile(Image Image, string Kind, int Size, string Owner, long FileSize);

    /// <summary>Tiles still to get a better picture, by message.</summary>
    private readonly Dictionary<(string Chat, string Id), List<WaitingTile>> _tilesWaiting = new();

    /// <summary>Those whose file couldn't be had, and why: a tile made again
    /// (scrolled back to, say) says so at once.</summary>
    private readonly Dictionary<(string Chat, string Id), string> _tilesFailed = new();

    /// <summary>What a tile without a picture says, as far as is known.</summary>
    private void SayEmpty(Image image, string kind, (string Chat, string Id) key)
    {
        if (image.Parent is null)
        {
            // Asked for before it is put on its tile, which is being made.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (image.Parent is not null)
                {
                    SayEmpty(image, kind, key);
                }
            });
            return;
        }
        EmptyTile.Show(image, kind, _tilesFailed.GetValueOrDefault(key) ?? "");
    }

    /// <summary>A list's tiles go with it.</summary>
    private void ForgetTiles(string owner)
    {
        foreach (KeyValuePair<(string Chat, string Id), List<WaitingTile>> entry in _tilesWaiting.ToList())
        {
            entry.Value.RemoveAll(tile => tile.Owner == owner);
            if (entry.Value.Count == 0)
            {
                _tilesWaiting.Remove(entry.Key);
            }
        }
    }

    /// <summary>A tile's picture: the photo itself when downloaded, the
    /// preview kept with the message, a frame of the downloaded video, or
    /// (when it came without one) the one WhatsApp keeps on its servers;
    /// failing that, the photo is fetched. One not yet showing its file
    /// waits for it.</summary>
    private void ShowTilePicture(Image image, string chat, string id, string kind, string path, string thumb, bool downloaded, int size, string owner, long fileSize = 0)
    {
        if (kind == "image" && downloaded)
        {
            image.Source = Pictures.Load(path, size);
            return;
        }
        if (!downloaded)
        {
            ShowPreview(new WaitingTile(image, kind, size, owner, fileSize), (chat, id), thumb);
        }
        else if (thumb.Length > 0)
        {
            _ = SetPreviewAsync(image, Convert.FromBase64String(thumb));
        }
        else if (kind is "video" or "ptv")
        {
            SayEmpty(image, kind, (chat, id));
            _ = SetVideoFrameAsync(image, path);
        }
    }

    /// <summary>One whose file isn't here: its preview, the one that came
    /// with the message or the one asked for, until the file is.</summary>
    private void ShowPreview(WaitingTile tile, (string Chat, string Id) key, string thumb)
    {
        WaitForFile(tile, key);
        if (thumb.Length > 0)
        {
            _ = SetPreviewAsync(tile.Image, Convert.FromBase64String(thumb));
        }
        else
        {
            SayEmpty(tile.Image, tile.Kind, key);
            Engine.GetThumb(key.Chat, key.Id);
        }
    }

    private void WaitForFile(WaitingTile tile, (string Chat, string Id) key)
    {
        if (!_tilesWaiting.TryGetValue(key, out List<WaitingTile>? tiles))
        {
            _tilesWaiting[key] = tiles = new List<WaitingTile>();
        }
        tiles.Add(tile);
    }

    /// <summary>The "thumb" event, for tiles that asked.</summary>
    private void TileThumbArrived(string chat, string id, byte[] bytes)
    {
        if (_tilesWaiting.TryGetValue((chat, id), out List<WaitingTile>? tiles))
        {
            foreach (WaitingTile tile in tiles)
            {
                _ = SetPreviewAsync(tile.Image, bytes);
            }
        }
    }

    /// <summary>The "thumb_failed" event: no preview to be had, so the file
    /// itself is fetched for its tile, as a chat would fetch it by itself
    /// (photos; videos up to the limit), and shown once here.</summary>
    private void TileThumbFailed(string chat, string id)
    {
        if (!_tilesWaiting.TryGetValue((chat, id), out List<WaitingTile>? tiles) || tiles.All(tile => tile.Image.Source is not null))
        {
            return;
        }
        if (tiles.Any(tile => tile.Image.Source is null && TileFetchesFile(tile)))
        {
            Engine.GetMedia(chat, id, auto: true);
        }
        else if (!_engineConnected)
        {
            // Not fetched by itself, but its preview may be there to be had.
            TileFailed(chat, id, "offline");
        }
    }

    /// <summary>The "media_failed" event: its tiles without a picture say so,
    /// those of the viewer's filmstrip too.</summary>
    private void TileFailed(string chat, string id, string why)
    {
        (string, string) key = (chat, id);
        _tilesFailed[key] = why;
        if (_tilesWaiting.TryGetValue(key, out List<WaitingTile>? tiles))
        {
            foreach (WaitingTile tile in tiles)
            {
                SayEmpty(tile.Image, tile.Kind, key);
            }
        }
        foreach (FilmstripTile tile in _filmTiles)
        {
            if (tile.Item.Chat == chat && tile.Item.Id == id && tile.Picture is { } picture && tile.Item.Kind is "image" or "video")
            {
                SayEmpty(picture, tile.Item.Kind, key);
            }
        }
    }

    /// <summary>Connected again: the tiles that got nothing for want of that
    /// ask once more.</summary>
    private void RetryTiles()
    {
        foreach ((string Chat, string Id) key in _tilesFailed.Where(failed => failed.Value == "offline").Select(failed => failed.Key).ToList())
        {
            _tilesFailed.Remove(key);
            if (_tilesWaiting.TryGetValue(key, out List<WaitingTile>? tiles) && tiles.Any(tile => tile.Image.Source is null))
            {
                foreach (WaitingTile tile in tiles)
                {
                    SayEmpty(tile.Image, tile.Kind, key);
                }
                Engine.GetThumb(key.Chat, key.Id);
            }
        }
    }

    private bool TileFetchesFile(WaitingTile tile) => tile.Kind switch
    {
        "image" => _settings.AutoDownloadPhotos,
        "video" or "ptv" => _settings.AutoDownloadVideos && tile.FileSize <= AutoDownloadLimit,
        _ => false,
    };

    /// <summary>A media item's file size from its JSON; 0 when unknown.</summary>
    private static long FileSizeOf(JsonElement item) =>
        item.TryGetProperty("file_size", out JsonElement size) && size.TryGetInt64(out long bytes) ? bytes : 0;

    /// <summary>A file arrived ("media"): its tiles show it.</summary>
    private void TileMediaArrived(string chat, string id, string path)
    {
        _tilesFailed.Remove((chat, id));
        if (!_tilesWaiting.Remove((chat, id), out List<WaitingTile>? tiles))
        {
            return;
        }
        foreach (WaitingTile tile in tiles)
        {
            if (tile.Kind == "image")
            {
                _ = SetPhotoAsync(tile.Image, path, tile.Size);
            }
            else if (tile.Kind is "video" or "ptv")
            {
                _ = SetVideoFrameAsync(tile.Image, path);
            }
        }
    }

    /// <summary>The photo, over its preview once decoded (no blank between).</summary>
    private static async Task SetPhotoAsync(Image image, string path, int size)
    {
        if (await Pictures.LoadReadyAsync(path, size) is ImageSource photo)
        {
            image.Source = photo;
        }
    }

    /// <summary>A downloaded video's picture, as File Explorer shows it.</summary>
    private static async Task SetVideoFrameAsync(Image image, string path, uint size = 256)
    {
        ImageSource? before = image.Source;
        try
        {
            Windows.Storage.StorageFile file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            ImageSource? picture = null;
            using (Windows.Storage.FileProperties.StorageItemThumbnail? shell = await file.GetThumbnailAsync(
                Windows.Storage.FileProperties.ThumbnailMode.SingleItem, size, Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail))
            {
                if (shell is not null && shell.Type == Windows.Storage.FileProperties.ThumbnailType.Image)
                {
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(shell);
                    picture = bitmap;
                }
            }
            // Windows has none for it (only the file type's icon): its
            // first frame, taken here as the video editor takes it.
            picture ??= (await VideoEditor.ExtractPreviewAsync(file)).Preview;
            // Not over a picture set while this one decoded.
            if (picture is not null && ReferenceEquals(image.Source, before))
            {
                image.Source = picture;
            }
        }
        catch (Exception)
        {
            // No frame: the tile stays plain.
        }
    }

    /// <summary>For the viewer: the bubble itself when the chat has it loaded
    /// (so Reply, Forward and React work as from the chat), else the item.</summary>
    /// <param name="chatName">The name of the chat it is from.</param>
    private ViewerItem GalleryViewerItem(JsonElement item, string path, string chatName)
    {
        string chat = item.GetProperty("chat").GetString() ?? "";
        string id = item.GetProperty("id").GetString() ?? "";
        return Messages.FirstOrDefault(message => message.Chat == chat && message.Id == id) is MessageItem loaded
            ? ViewerItemOf(loaded, chatName)
            : ViewerItemOf(item, path, chatName);
    }

    /// <summary>A photo or video from a "chat_media" event, for the viewer.</summary>
    private static ViewerItem ViewerItemOf(JsonElement item, string path, string chatName)
    {
        string chat = item.GetProperty("chat").GetString() ?? "";
        bool fromMe = item.GetProperty("from_me").GetBoolean();
        string rawSender = item.GetProperty("sender").GetString() ?? "";
        return new()
        {
            Chat = chat,
            Id = item.GetProperty("id").GetString() ?? "",
            Kind = item.GetProperty("kind").GetString() ?? "image",
            Title = Strings.Us(item.GetProperty("sender_name").GetString() ?? chatName),
            SenderId = fromMe ? "" : rawSender.Length > 0 ? rawSender : chat,
            Time = Format.When(item.GetProperty("ts").GetInt64()),
            Caption = item.GetProperty("caption").GetString() ?? "",
            Width = item.GetProperty("width").GetInt32(),
            Height = item.GetProperty("height").GetInt32(),
            Path = path,
        };
    }

    private static async Task SetPreviewAsync(Image image, byte[] bytes)
    {
        ImageSource? before = image.Source;
        try
        {
            var bitmap = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            // Not over the photo itself, set while this one decoded.
            if (ReferenceEquals(image.Source, before))
            {
                image.Source = bitmap;
            }
        }
        catch (Exception)
        {
            // No preview: the tile stays plain.
        }
    }

    // --- documents ---------------------------------------------------------------

    /// <summary>The file opens (a PDF in WinZap, anything else in its own
    /// app), downloaded first if need be.</summary>
    private void OpenDocument(MessageItem message)
    {
        if (message.MediaPath.Length > 0 && File.Exists(message.MediaPath))
        {
            OpenDocumentFile(message.MediaPath, message);
            return;
        }
        message.FileState = Strings.T("Downloading…");
        message.IsDownloading = true;
        _openWhenReady.Add((message.Chat, message.Id));
        Engine.GetMedia(message.Chat, message.Id);
    }
}
