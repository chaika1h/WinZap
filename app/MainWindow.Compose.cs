using System.Text.Json.Nodes;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// The paperclip's menu: first what sends something there is (photos, a file,
/// the camera, a sound), then what makes something to send (a contact card, a
/// place, a poll, an event, a sticker), each of these in a window of its own.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly string[] AudioTypes = { ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".amr", ".flac" };

    /// <summary>WhatsApp's sticker: a rounded square with a corner peeled.</summary>
    private const string StickerPath =
        "M5,1.5 H11 A3.5,3.5 0 0 1 14.5,5 V8.5 L8.5,14.5 H5 A3.5,3.5 0 0 1 1.5,11 V5 A3.5,3.5 0 0 1 5,1.5 Z M14.5,8.5 H11.5 A3,3 0 0 0 8.5,11.5 V14.5";

    /// <summary>The sticker icon, drawn: the icon fonts have none like it.</summary>
    private static FrameworkElement StickerIcon(double size, Brush? brush) => new Viewbox
    {
        Width = size,
        Height = size,
        Child = new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 16,
            Height = 16,
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), StickerPath),
            Stroke = brush,
            StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round,
        },
    };

    private static SolidColorBrush Colour(byte red, byte green, byte blue) => new(Windows.UI.Color.FromArgb(0xFF, red, green, blue));

    private MenuFlyout AttachMenu()
    {
        var menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft);
        void Item(string text, string icon, Action click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = FluentIcons.ForMenu(icon) };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Item(Strings.T("Photo and video"), FluentIcons.Images, () => _ = PickAsync(photos: true));
        Item(Strings.T("Document"), FluentIcons.Document, () => _ = PickAsync(photos: false));
        Item(Strings.T("Camera"), FluentIcons.Camera, () => _ = CameraToChatAsync());
        Item(Strings.T("Audio file"), FluentIcons.Audio, () => _ = PickAudioAsync());
        menu.Items.Add(new MenuFlyoutSeparator());
        Item(Strings.T("Contact"), FluentIcons.Contact, () => _ = ShareContactsAsync());
        Item(Strings.T("Location"), FluentIcons.Location, () => _ = SendLocationAsync());
        Item(Strings.T("Poll"), FluentIcons.Poll, () => _ = CreatePollAsync());
        Item(Strings.T("Event"), FluentIcons.Calendar, () => _ = CreateEventAsync());
        Item(Strings.T("New sticker"), FluentIcons.StickerAdd, () => _ = NewStickerAsync());
        return menu;
    }

    /// <summary>The message being answered, if it is in this chat.</summary>
    private string? ReplyId() => _replyTo is not null && _replyTo.Chat == _open?.Id ? _replyTo.Id : null;

    // --- camera and audio ------------------------------------------------------

    /// <summary>A photo taken with the camera, then the usual preview to
    /// add a caption and send.</summary>
    private async Task CameraToChatAsync()
    {
        if (_open is not { } chat || await TakePhotoAsync(Strings.T("Take photo"), chat) is not { } file)
        {
            return;
        }
        using IRandomAccessStream stream = await file.OpenReadAsync();
        PreparedPhoto? photo = await PreparePhotoAsync(stream, _settings.HdPhotos);
        if (photo is not null)
        {
            await ConfirmPhotoAsync(photo, file);
        }
    }

    /// <summary>The window something is made in to be sent to a chat.</summary>
    private SendDialog NewSendDialog(string title, FrameworkElement body, ChatItem chat, Func<string> lacks, bool footed = true) =>
        new(Content.XamlRoot, title, body, (CallAvatar(chat.Id, chat.Name, 20), chat.Name), lacks, footed: footed);

    /// <summary>Audio files, sent as audio (not voice messages), after
    /// they could be listened to.</summary>
    private async Task PickAudioAsync()
    {
        if (_open is null)
        {
            return;
        }
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        foreach (string type in AudioTypes)
        {
            picker.FileTypeFilter.Add(type);
        }
        var drafts = new List<MediaDraft>();
        foreach (StorageFile file in await picker.PickMultipleFilesAsync())
        {
            uint seconds = 0;
            try
            {
                Windows.Storage.FileProperties.MusicProperties music = await file.Properties.GetMusicPropertiesAsync();
                seconds = (uint)Math.Round(music.Duration.TotalSeconds);
            }
            catch (Exception)
            {
            }
            drafts.Add(new MediaDraft
            {
                Kind = "audio",
                SourceFile = file,
                Path = file.Path,
                FileName = file.Name,
                MimeType = DocumentMimeType(file.Name, file.ContentType),
                Duration = seconds,
                FileSize = (long)(await file.GetBasicPropertiesAsync()).Size,
            });
        }
        await ConfirmMediaBatchAsync(drafts, asPhotos: null);
    }

    // --- contact cards -----------------------------------------------------------

    /// <summary>WhatsApp's Send contacts: us first, then the address book
    /// by name, each with their picture (and about, when known), ticked
    /// and sent as cards (several in one message).</summary>
    private async Task ShareContactsAsync()
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        AskProfileOnce();
        // Abouts known from groups' infos, by number.
        var abouts = new Dictionary<string, string>();
        foreach (Dictionary<string, string> known in _aboutsCache.Values)
        {
            foreach ((string number, string about) in known)
            {
                if (about.Trim().Length > 0)
                {
                    abouts[number] = about.Trim();
                }
            }
        }
        if (_me.Length > 0 && OwnAbout().Length > 0)
        {
            abouts[_me.Split('@')[0]] = OwnAbout();
        }
        string About(string id) => abouts.GetValueOrDefault(id.Split('@')[0], "");
        List<PersonRow> Rows(string query)
        {
            var rows = new List<PersonRow>();
            string me = _meUsername.Length > 0 ? "@" + _meUsername : _meName.Text.Length > 0 ? _meName.Text : Strings.T("You");
            if (_me.Length > 0 && Found(query, _me, me))
            {
                if (query.Length == 0)
                {
                    rows.Add(Heading(Strings.T("You")));
                }
                rows.Add(new PersonRow(_me, me, Under: About(_me)));
            }
            rows.AddRange(PeopleRows(query, person => person with { Under = About(person.Id) }));
            return rows;
        }
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = Strings.T("Send contacts"),
            About = ChatRow(chat),
            Under = chat.Name,
            Hint = Strings.T("Search name or number"),
            Rows = Rows,
            Act = count => count > 1 ? Strings.F($"Send {count} contacts") : Strings.T("Send"),
        });
        if (answer is not null)
        {
            Engine.SendContacts(chat.Id, answer.People.Select(person => person.Id), ReplyId());
            CancelReply();
        }
    }

    // --- polls -------------------------------------------------------------------

    private async Task CreatePollAsync()
    {
        if (_open is not { } chat)
        {
            return;
        }
        SendDialog? dialog = null;
        var poll = new PollMaker(() => dialog?.Check());
        dialog = NewSendDialog(Strings.T("Create poll"), poll.View, chat, poll.Lacks);
        dialog.First = poll.First;
        if (await dialog.AskAsync())
        {
            Engine.SendPoll(chat.Id, poll.Question, poll.Options, poll.Many);
        }
    }

    // --- events ------------------------------------------------------------------

    private async Task CreateEventAsync()
    {
        if (_open is not { } chat)
        {
            return;
        }
        SendDialog? dialog = null;
        var made = new EventMaker(() => dialog?.Check());
        dialog = NewSendDialog(Strings.T("Create event"), made.View, chat, made.Lacks);
        dialog.First = made.First;
        if (!await dialog.AskAsync())
        {
            return;
        }
        Engine.SendEvent(new JsonObject
        {
            ["cmd"] = "send_event",
            ["chat"] = chat.Id,
            ["name"] = made.Name,
            ["description"] = made.About.Replace("\r\n", "\n").Replace('\r', '\n'),
            ["start"] = EventMaker.Seconds(made.Start),
            ["end"] = made.End is { } end ? EventMaker.Seconds(end) : null,
            ["location"] = made.Place,
            ["guests"] = made.Guests,
        });
    }

    // --- stickers ------------------------------------------------------------------

    /// <summary>New sticker: opens the animated / sound sticker maker for images,
    /// GIFs, WebPs, and short video clips.</summary>
    private Task NewStickerAsync() => OpenStickerMakerAsync();

    // --- location --------------------------------------------------------------

    private async Task SendLocationAsync()
    {
        if (_open is not { } chat)
        {
            return;
        }
        SendDialog? dialog = null;
        PlaceMaker? place = null;
        place = new PlaceMaker(_settings, () => dialog!.Footed = place!.Spot is not null);
        using (place)
        {
            _placing = place;
            dialog = NewSendDialog(Strings.T("Send location"), place.View, chat, () => "", footed: false);
            dialog.First = place.First;
            if (await dialog.AskAsync() && place.Spot is { } spot)
            {
                place.Keep();
                string? answered = ReplyId();
                CancelReply();
                Engine.SendLocation(chat.Id, spot.Latitude, spot.Longitude, place.Name, place.Address, spot.Page, await place.MapAsync(), answered);
            }
            if (ReferenceEquals(_placing, place))
            {
                _placing = null;
            }
        }
    }

    /// <summary>The place being picked, for its map to come to.</summary>
    private PlaceMaker? _placing;

    /// <summary>Where one was is nobody else's: the account's places go with it.</summary>
    private void ClearSentPlacesOnLogout()
    {
        if (_settings.SentPlaces.Count > 0)
        {
            _settings.SentPlaces.Clear();
            _settings.Save();
        }
    }
}
