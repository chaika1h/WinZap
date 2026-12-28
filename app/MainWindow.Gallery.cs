using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// What the two galleries (MediaGallery: the Media window, and a chat's
/// media page) ask of the window: pictures for their tiles, and what a click
/// on one or its menu does. The same in both, but for the Media window
/// stepping aside for whatever opens over the chat.
/// </summary>
public sealed partial class MainWindow : IGalleryHost
{
    private IEnumerable<MediaGallery> Galleries()
    {
        yield return _mediaGallery;
        if (_mwGallery is not null)
        {
            yield return _mwGallery;
        }
    }

    /// <summary>A message of an "all_media" or "chat_media" event; null for
    /// a link that isn't one.</summary>
    /// <param name="name">Its chat's.</param>
    /// <param name="everywhere">Among others from any chat: which it is from is said.</param>
    private static GalleryItem? GalleryItemOf(JsonElement json, string tab, string name, bool everywhere)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        MessageItem message = MessageItem.From(json, chat.EndsWith("@g.us", StringComparison.Ordinal), lazy: true);
        if (!MessageItem.CachedFileExists(message.MediaPath))
        {
            message.MediaPath = "";
        }
        if (tab == "links" && message.LinkUri is null)
        {
            return null;
        }
        string who = message.FromMe ? Strings.T("You")
            : message.SenderName.Length > 0 ? Strings.Us(message.SenderName)
            : name;
        return new GalleryItem
        {
            Message = message,
            Thumb = json.GetProperty("thumb").GetString() ?? "",
            Who = who,
            Room = everywhere && name != who ? name : "",
            Sender = message.FromMe ? "" : message.SenderId.Length > 0 ? message.SenderId : chat,
            Ratio = GalleryLayout.RatioOf(message.Width, message.Height),
            High = tab switch { "docs" => GalleryDoc.HighFor(message), "links" => GalleryLink.High, _ => 0 },
        };
    }

    // --- pictures ----------------------------------------------------------------------

    FrameworkElement IGalleryHost.Face(GalleryItem item, double size) =>
        Picture(item.Message.FromMe ? _me : item.Sender, item.Who, false, size);

    void IGalleryHost.Draw(Image image, GalleryItem item, int pixels)
    {
        MessageItem message = item.Message;
        ForgetTile(image, item.Key);
        if (item.Picture is not null)
        {
            image.Source = item.Picture;
            if (item.Drawn >= pixels)
            {
                return;
            }
        }
        // The one it shows meanwhile, if any, stays until this is decoded.
        if (item.Here && message.Kind == "image")
        {
            item.Drawn = pixels;
            if (item.Picture is null)
            {
                image.Source = Pictures.Load(message.MediaPath, pixels);
            }
            else
            {
                _ = SetPhotoAsync(image, message.MediaPath, pixels);
            }
        }
        else if (item.Here && message.IsVideo)
        {
            // Any size will do: it is scaled as it is drawn.
            item.Drawn = int.MaxValue;
            _ = PreviewThenFrameAsync();
        }
        else
        {
            var tile = new WaitingTile(image, message.Kind, pixels, "gallery", message.FileSize);
            if (item.Picture is null)
            {
                ShowPreview(tile, item.Key, item.Thumb);
            }
            else
            {
                WaitForFile(tile, item.Key);
            }
        }

        async Task PreviewThenFrameAsync()
        {
            if (item.Picture is null && item.Thumb.Length > 0)
            {
                await SetPreviewAsync(image, Convert.FromBase64String(item.Thumb));
            }
            else if (item.Picture is null)
            {
                SayEmpty(image, message.Kind, item.Key);
            }
            await SetVideoFrameAsync(image, message.MediaPath, 480);
        }
    }

    void IGalleryHost.Undraw(Image image, GalleryItem item) => ForgetTile(image, item.Key);

    /// <summary>One tile gone: nothing more is to come to it.</summary>
    private void ForgetTile(Image image, (string Chat, string Id) key)
    {
        if (_tilesWaiting.TryGetValue(key, out List<WaitingTile>? tiles)
            && tiles.RemoveAll(tile => ReferenceEquals(tile.Image, image)) > 0 && tiles.Count == 0)
        {
            _tilesWaiting.Remove(key);
        }
    }

    // --- opening one -------------------------------------------------------------------

    /// <summary>A photo or video in the viewer, among all the gallery has
    /// shown; a document in the reader or its own app; a link, in WinZap
    /// when it is WhatsApp's own.</summary>
    void IGalleryHost.Open(MediaGallery gallery, GalleryItem item)
    {
        switch (gallery.Tab)
        {
            case "docs":
                OpenDocument(item.Message);
                break;
            case "links" when item.Message.LinkUri is Uri uri:
                if (OpensInWinZap(uri))
                {
                    AsideFor(gallery);
                    OpenLinkWhenReady(uri.OriginalString);
                }
                else
                {
                    ExternalLinks.Open(uri);
                }
                break;
            case "media":
                // The bubble itself, when the chat has it loaded (so Reply,
                // Forward and React work as from the chat).
                Dictionary<string, MessageItem> loaded = new();
                foreach (MessageItem message in gallery.Everywhere ? Enumerable.Empty<MessageItem>() : Messages.Where(message => message.Chat == _mediaChat))
                {
                    loaded[message.Id] = message;
                }
                List<ViewerItem> items = gallery.Items.Select(of => loaded.TryGetValue(of.Message.Id, out MessageItem? bubble)
                    ? ViewerItemOf(bubble, _mediaChatName)
                    : ViewerItemOf(of)).ToList();
                int index = gallery.Items.TakeWhile(of => !ReferenceEquals(of, item)).Count();
                // The Media window comes back where it was: its place is
                // known only while it is open.
                Windows.Foundation.Rect? lay = gallery.Everywhere ? PlaceInWindow(gallery.Frame) : null;
                if (gallery.Everywhere)
                {
                    _viewerBackToMedia = true;
                    _mediaWindow?.Hide();
                }
                OpenViewer(items, index, of => gallery.TileOf(of.Chat, of.Id) is { } tile && (lay ?? PlaceInWindow(gallery.Frame)) is { } frame
                    ? (new Windows.Foundation.Rect(frame.X + tile.X, frame.Y + tile.Y, tile.Width, tile.Height), frame)
                    : null);
                break;
        }
    }

    private static ViewerItem ViewerItemOf(GalleryItem item) => new()
    {
        Chat = item.Message.Chat,
        Id = item.Message.Id,
        Kind = item.Message.Kind,
        Title = item.Room.Length > 0 ? $"{item.Who} • {item.Room}" : item.Who,
        SenderId = item.Sender,
        Time = Format.When(item.Message.Ts),
        Ts = item.Message.Ts,
        Caption = item.Message.Caption,
        Width = item.Message.Width,
        Height = item.Message.Height,
        Duration = item.Message.Duration,
        FileSize = item.Message.FileSize,
        Path = item.Message.MediaPath,
        Preview = item.Picture,
        Thumb = item.Thumb,
    };

    void IGalleryHost.OpenOutside(GalleryItem item)
    {
        if (item.Message.LinkUri is Uri uri)
        {
            ExternalLinks.Open(uri);
        }
    }

    string IGalleryHost.Said(GalleryItem item) => LinkPattern().Replace(item.Message.Text, "").Trim();

    /// <summary>To the chat: the Media window goes, if this is it.</summary>
    private void AsideFor(MediaGallery gallery)
    {
        if (gallery.Everywhere)
        {
            _mediaWindow?.Hide();
        }
    }

    // --- its menu ----------------------------------------------------------------------

    /// <summary>As WhatsApp's: Select, Go to message, Reply, Reply privately
    /// (someone else's, in a group), Copy, Forward, Star and Delete; a
    /// link's also opens or copies it.</summary>
    MenuFlyout IGalleryHost.Menu(MediaGallery gallery, GalleryItem item)
    {
        MessageItem message = item.Message;
        Uri? link = gallery.Tab == "links" ? message.LinkUri : null;
        var menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedLeft);
        if (gallery.Everywhere)
        {
            OverPopup(menu);
        }
        MenuFlyoutItem add(string glyph, string text, Action action)
        {
            var entry = new MenuFlyoutItem { Text = text, Icon = Glyphs.Fix(new FontIcon { Glyph = glyph }) };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
            return entry;
        }
        add("\uE73A", Strings.T("Select"), () => gallery.Pick(item, true));
        menu.Items.Add(new MenuFlyoutSeparator());
        add("\uE8BD", Strings.T("Go to message"), () => GoToFromGallery(gallery, message));
        if (link is not null)
        {
            add("\uE8A7", Strings.T("Open in the browser"), () => ExternalLinks.Open(link));
        }
        add("\uE97A", Strings.T("Reply"), () =>
        {
            GoToFromGallery(gallery, message);
            if (_open?.Id == message.Chat)
            {
                StartReply(message);
            }
        });
        if (message.Chat.EndsWith("@g.us", StringComparison.Ordinal) && !message.FromMe && message.SenderId.Length > 0)
        {
            add("\uE77B", Strings.T("Reply privately"), () =>
            {
                AsideFor(gallery);
                ReplyPrivately(message);
            });
        }
        if (link is not null)
        {
            add("\uE8C8", Strings.T("Copy link"), () => CopyText(link.OriginalString));
        }
        else
        {
            add("\uE8C8", Strings.T("Copy"), () =>
            {
                if (message.IsPicture)
                {
                    // The picture itself, as WhatsApp copies it.
                    WithMedia(message, path => CopyMediaAsync(message, path));
                }
                else
                {
                    CopyMessages(new[] { message });
                }
            });
        }
        add(Glyphs.Forward, Strings.T("Forward"), () => ForwardFromGallery(gallery, new[] { message }));
        add(message.Starred ? "\uE8D9" : "\uE734", message.Starred ? Strings.T("Unstar") : Strings.T("Star"), () =>
        {
            bool star = !message.Starred;
            Engine.Star(message.Chat, message.Id, star);
            message.Starred = star;
            Toast(star ? Strings.T("Message starred.") : Strings.T("Unstarred."), ToastKind.Success);
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        MenuFlyoutItem delete = add("\uE74D", Strings.T("Delete"), () => _ = DeleteFromGalleryAsync(gallery, new List<MessageItem> { message }));
        delete.Foreground = Res<Brush>("SystemFillColorCriticalBrush");
        if (delete.Icon is FontIcon deleteIcon)
        {
            deleteIcon.Foreground = Res<Brush>("SystemFillColorCriticalBrush");
        }
        return menu;
    }

    /// <summary>Its chat, scrolled to it.</summary>
    private void GoToFromGallery(MediaGallery gallery, MessageItem message)
    {
        AsideFor(gallery);
        GoToMessage(message);
    }

    private void GoToMessage(MessageItem message) =>
        OpenMessage(message.Chat, message.Id, _allChats.FirstOrDefault(chat => chat.Id == message.Chat)?.Name ?? "");

    // --- what is picked ----------------------------------------------------------------

    void IGalleryHost.Forward(MediaGallery gallery, List<MessageItem> messages)
    {
        gallery.Select(false);
        ForwardFromGallery(gallery, messages);
    }

    private void ForwardFromGallery(MediaGallery gallery, IReadOnlyList<MessageItem> messages) =>
        _ = gallery.Everywhere ? AwayFromMediaWindowAsync(() => ForwardAsync(messages)) : ForwardAsync(messages);

    void IGalleryHost.Download(MediaGallery gallery, List<MessageItem> messages)
    {
        gallery.Select(false);
        foreach (MessageItem message in messages)
        {
            WithMedia(message, path => SaveToDownloadsAsync(message, path));
        }
    }

    void IGalleryHost.CopyLinks(MediaGallery gallery, List<MessageItem> messages)
    {
        gallery.Select(false);
        CopyText(string.Join(Environment.NewLine, messages.Select(message => message.LinkUri?.OriginalString)));
        Toast(Strings.T("Copied"), ToastKind.Success);
    }

    void IGalleryHost.Delete(MediaGallery gallery, List<MessageItem> messages) => _ = DeleteFromGalleryAsync(gallery, messages);

    private async Task DeleteFromGalleryAsync(MediaGallery gallery, List<MessageItem> messages)
    {
        bool deleted = false;
        if (gallery.Everywhere)
        {
            await AwayFromMediaWindowAsync(async () =>
            {
                deleted = await DeleteAsync(messages);
                if (deleted && ReferenceEquals(gallery, _mwGallery))
                {
                    // The next page starts as many sooner: from now on, as it
                    // may be asked for as soon as the window is back.
                    _mwShown = Math.Max(0, _mwShown - messages.Count);
                }
            });
        }
        else
        {
            deleted = await DeleteAsync(messages);
        }
        if (deleted)
        {
            // Once it is back on screen, for the others to be seen closing up.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                gallery.Remove(messages);
                gallery.Select(false);
                // None left of those that came: the ones after them, if any.
                bool none = gallery.Items.Count == 0;
                if (none && ReferenceEquals(gallery, _mwGallery))
                {
                    RestartMediaWindow(GalleryEntrance.Open);
                }
                else if (none && ReferenceEquals(gallery, _mediaGallery) && _mediaPane.Visibility == Visibility.Visible)
                {
                    LoadMediaTab(_mediaTab, GalleryEntrance.Open);
                }
            });
        }
    }

    // --- what comes later --------------------------------------------------------------

    void IGalleryHost.NearEnd(MediaGallery gallery)
    {
        if (gallery.Everywhere)
        {
            MoreMediaWindow();
        }
        else
        {
            MoreMediaPane();
        }
    }

    /// <summary>The "media" event: the document it is, if a gallery shows it.</summary>
    private MessageItem? GalleryFileArrived(string chat, string id, string path)
    {
        MessageItem? found = null;
        foreach (MediaGallery gallery in Galleries())
        {
            found = gallery.FileCame(chat, id, path) ?? found;
        }
        return found;
    }

    /// <summary>The "media_failed" event: a document says why.</summary>
    private void GalleryFileFailed(string chat, string id, string why)
    {
        foreach (MediaGallery gallery in Galleries())
        {
            if (gallery.Find(chat, id) is { Message: { Kind: "document" } document })
            {
                MarkUnavailable(document, why);
            }
        }
    }
}
