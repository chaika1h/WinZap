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
/// The paperclip's menu, as WhatsApp's: Document, Photos and videos, Camera,
/// Audio, Contact, Poll, Event and New sticker, each with its coloured icon,
/// and the small windows that make a poll, an event, a contact card or a
/// sticker.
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
        MenuFlyoutItem Item(string text, IconElement icon, Action click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = icon, Padding = new Thickness(12, 10, 24, 10) };
            item.Click += (_, _) => click();
            return item;
        }
        FontIcon Glyph(string glyph, SolidColorBrush brush) => new() { Glyph = glyph, Foreground = brush };
        menu.Items.Add(Item(Strings.T("Document"), Glyph("", Colour(0x7F, 0x66, 0xFF)), () => _ = PickAsync(photos: false)));
        menu.Items.Add(Item(Strings.T("Photos & videos"), Glyph("", Colour(0x00, 0x7B, 0xFC)), () => _ = PickAsync(photos: true)));
        menu.Items.Add(Item(Strings.T("Camera"), Glyph("", Colour(0xFF, 0x2E, 0x74)), () => _ = CameraToChatAsync()));
        menu.Items.Add(Item(Strings.T("Audio"), Glyph("", Colour(0xFA, 0x65, 0x33)), () => _ = PickAudioAsync()));
        menu.Items.Add(Item(Strings.T("Contact"), Glyph("", Colour(0x00, 0x9D, 0xE2)), () => _ = ShareContactsAsync()));
        menu.Items.Add(Item(Strings.T("Location"), Glyph("\uE707", Colour(0x1F, 0xA8, 0x55)), () => _ = SendLocationAsync()));
        menu.Items.Add(Item(Strings.T("Poll"), Glyph("", Colour(0xFF, 0xBC, 0x38)), () => _ = CreatePollAsync()));
        menu.Items.Add(Item(Strings.T("Event"), Glyph("", Colour(0xEF, 0x44, 0x62)), () => _ = CreateEventAsync()));
        menu.Items.Add(Item(Strings.T("New sticker"), new PathIcon
        {
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
                "M5,1 H11 A4,4 0 0 1 15,5 V8.7 L8.7,15 H5 A4,4 0 0 1 1,11 V5 A4,4 0 0 1 5,1 Z"),
            Foreground = Colour(0x02, 0xA6, 0x98),
        }, () => _ = NewStickerAsync()));
        return menu;
    }

    /// <summary>The message being answered, if it is in this chat.</summary>
    private string? ReplyId() => _replyTo is not null && _replyTo.Chat == _open?.Id ? _replyTo.Id : null;

    // --- camera and audio ------------------------------------------------------

    /// <summary>A photo taken with the camera, then the usual preview to
    /// add a caption and send.</summary>
    private Task CameraToChatAsync() => TakePictureAsync(async file =>
    {
        using IRandomAccessStream stream = await file.OpenReadAsync();
        PreparedPhoto? photo = await PreparePhotoAsync(stream, _settings.HdPhotos);
        if (photo is not null)
        {
            await ConfirmPhotoAsync(photo, file);
        }
    });

    /// <summary>Audio files, sent as audio (not voice messages).</summary>
    private async Task PickAudioAsync()
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        foreach (string type in AudioTypes)
        {
            picker.FileTypeFilter.Add(type);
        }
        IReadOnlyList<StorageFile> files = await picker.PickMultipleFilesAsync();
        foreach (StorageFile file in files ?? [])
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
            Engine.SendMedia(new JsonObject
            {
                ["cmd"] = "send_media",
                ["chat"] = chat.Id,
                ["kind"] = "audio",
                ["path"] = file.Path,
                ["mimetype"] = string.IsNullOrEmpty(file.ContentType) ? "audio/mpeg" : file.ContentType,
                ["file_name"] = file.Name,
                ["duration"] = seconds,
                ["ptt"] = false,
                ["reply_to"] = ReplyId(),
            });
        }
        if (files?.Count > 0)
        {
            CancelReply();
        }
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

    /// <summary>WhatsApp's Create poll: the question, the options (a new box
    /// appears as the last one is filled, up to 12), and whether more than
    /// one answer is allowed.</summary>
    private async Task CreatePollAsync()
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        const int MaxOptions = 12;
        var question = new TextBox { Header = Strings.T("Question"), PlaceholderText = Strings.T("Ask question"), MaxLength = 255 };
        var options = new StackPanel { Spacing = 6 };
        var multiple = new ToggleSwitch { Header = Strings.T("Allow multiple answers"), IsOn = true };
        var content = new StackPanel { Spacing = 12, Width = 380 };
        content.Children.Add(question);
        content.Children.Add(new TextBlock { Text = Strings.T("Options"), Style = Res<Style>("BodyStrongTextBlockStyle") });
        content.Children.Add(options);
        content.Children.Add(multiple);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Create poll"),
            Content = new ScrollViewer { Content = content, MaxHeight = 520 },
            PrimaryButtonText = Strings.T("Send"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        List<string> Filled() => options.Children.OfType<TextBox>()
            .Select(box => box.Text.Trim()).Where(text => text.Length > 0).ToList();
        void Check()
        {
            List<string> filled = Filled();
            dialog.IsPrimaryButtonEnabled = question.Text.Trim().Length > 0 && filled.Count >= 2
                && filled.Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == filled.Count;
        }
        void AddOption()
        {
            var box = new TextBox { PlaceholderText = Strings.T("+ Add"), MaxLength = 100 };
            box.TextChanged += (_, _) =>
            {
                // The last box filled: another below it, as WhatsApp's.
                var boxes = options.Children.OfType<TextBox>().ToList();
                if (ReferenceEquals(box, boxes[^1]) && box.Text.Length > 0 && boxes.Count < MaxOptions)
                {
                    AddOption();
                }
                Check();
            };
            options.Children.Add(box);
        }
        AddOption();
        AddOption();
        question.TextChanged += (_, _) => Check();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Engine.SendPoll(chat.Id, question.Text.Trim(), Filled(), multiple.IsOn);
        }
    }

    // --- events ------------------------------------------------------------------

    /// <summary>WhatsApp's Create event: a name, a description, when it
    /// starts (and maybe ends), where, and whether guests may bring others.</summary>
    private async Task CreateEventAsync()
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        DateTimeOffset soon = DateTimeOffset.Now.AddHours(1);
        soon = new DateTimeOffset(soon.Year, soon.Month, soon.Day, soon.Hour, 0, 0, soon.Offset);
        var name = new TextBox { Header = Strings.T("Event name"), PlaceholderText = Strings.T("Event name"), MaxLength = 100 };
        var about = new TextBox
        {
            Header = Strings.T("Description"),
            PlaceholderText = Strings.T("Description (optional)"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 72,
            MaxLength = 2048,
        };
        var startDay = new CalendarDatePicker { Header = Strings.T("Start date"), Date = soon, MinDate = DateTimeOffset.Now.Date, HorizontalAlignment = HorizontalAlignment.Stretch };
        var startTime = new TimePicker { Header = Strings.T("Start time"), Time = soon.TimeOfDay, ClockIdentifier = "24HourClock", MinuteIncrement = 5 };
        var hasEnd = new CheckBox { Content = Strings.T("Add end time") };
        var endDay = new CalendarDatePicker { Header = Strings.T("End date"), Date = soon, MinDate = DateTimeOffset.Now.Date, HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        var endTime = new TimePicker { Header = Strings.T("End time"), Time = soon.AddHours(1).TimeOfDay, ClockIdentifier = "24HourClock", MinuteIncrement = 5, Visibility = Visibility.Collapsed };
        hasEnd.Checked += (_, _) => endDay.Visibility = endTime.Visibility = Visibility.Visible;
        hasEnd.Unchecked += (_, _) => endDay.Visibility = endTime.Visibility = Visibility.Collapsed;
        var place = new TextBox { Header = Strings.T("Location"), PlaceholderText = Strings.T("Location (optional)"), MaxLength = 200 };
        var guests = new ToggleSwitch { Header = Strings.T("Allow guests"), IsOn = false };
        var content = new StackPanel { Spacing = 12, Width = 380 };
        foreach (FrameworkElement element in new FrameworkElement[] { name, about, startDay, startTime, hasEnd, endDay, endTime, place, guests })
        {
            content.Children.Add(element);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Create event"),
            Content = new ScrollViewer { Content = content, MaxHeight = 560 },
            PrimaryButtonText = Strings.T("Send"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        static long At(CalendarDatePicker day, TimePicker time)
        {
            DateTimeOffset date = day.Date ?? DateTimeOffset.Now;
            var local = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Local) + time.Time;
            return new DateTimeOffset(local).ToUnixTimeSeconds();
        }
        long start = At(startDay, startTime);
        long? end = hasEnd.IsChecked == true ? At(endDay, endTime) : null;
        if (end <= start)
        {
            end = null;
        }
        Engine.SendEvent(new JsonObject
        {
            ["cmd"] = "send_event",
            ["chat"] = chat.Id,
            ["name"] = name.Text.Trim(),
            ["description"] = about.Text.Trim(),
            ["start"] = start,
            ["end"] = end,
            ["location"] = place.Text.Trim(),
            ["guests"] = guests.IsOn,
        });
    }

    // --- stickers ------------------------------------------------------------------

    /// <summary>New sticker: opens the animated / sound sticker maker for images,
    /// GIFs, WebPs, and short video clips.</summary>
    private Task NewStickerAsync() => OpenStickerMakerAsync();

    // --- location --------------------------------------------------------------

    private async Task SendLocationAsync()
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        var linkBox = new TextBox
        {
            Header = Strings.T("Paste a Maps link or coordinates"),
            PlaceholderText = "https://maps.google.com/... or 41.0082, 28.9784",
        };
        var latBox = new TextBox { Header = Strings.T("Latitude"), PlaceholderText = "41.0082" };
        var lonBox = new TextBox { Header = Strings.T("Longitude"), PlaceholderText = "28.9784" };
        var coords = new Grid { ColumnSpacing = 8 };
        coords.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        coords.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        coords.Children.Add(latBox);
        Grid.SetColumn(lonBox, 1);
        coords.Children.Add(lonBox);

        var nameBox = new TextBox { Header = Strings.T("Place name (optional)"), PlaceholderText = Strings.T("e.g. Home, Office, Cafe") };
        var addressBox = new TextBox { Header = Strings.T("Address (optional)"), PlaceholderText = Strings.T("Street, city") };

        var body = new StackPanel { Spacing = 10, Width = 380 };
        body.Children.Add(linkBox);
        body.Children.Add(coords);
        body.Children.Add(nameBox);
        body.Children.Add(addressBox);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Send location"),
            Content = body,
            PrimaryButtonText = Strings.T("Send"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };

        bool TryRead(out double lat, out double lon)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var style = System.Globalization.NumberStyles.Float;
            if (double.TryParse(latBox.Text.Trim(), style, inv, out lat)
                && double.TryParse(lonBox.Text.Trim(), style, inv, out lon)
                && double.IsFinite(lat) && double.IsFinite(lon)
                && lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
            {
                return true;
            }
            lat = lon = 0;
            return false;
        }

        void RefreshValid() => dialog.IsPrimaryButtonEnabled = TryRead(out _, out _);

        linkBox.TextChanged += (_, _) =>
        {
            if (TryParseCoordinates(linkBox.Text, out double lat, out double lon))
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                latBox.Text = lat.ToString("0.######", inv);
                lonBox.Text = lon.ToString("0.######", inv);
            }
            RefreshValid();
        };
        latBox.TextChanged += (_, _) => RefreshValid();
        lonBox.TextChanged += (_, _) => RefreshValid();

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && TryRead(out double sendLat, out double sendLon))
        {
            Engine.SendLocation(chat.Id, sendLat, sendLon, nameBox.Text.Trim(), addressBox.Text.Trim(), ReplyId());
            CancelReply();
        }
    }

    private static bool TryParseCoordinates(string input, out double lat, out double lon)
    {
        lat = lon = 0;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var style = System.Globalization.NumberStyles.Float;
        // Match common map URL patterns: @lat,lon | q=lat,lon | ll=lat,lon | #map=z/lat/lon | plain "lat, lon"
        string[] patterns =
        [
            @"@(-?\d{1,2}\.\d+),\s*(-?\d{1,3}\.\d+)",
            @"[?&](?:q|query|ll)=(-?\d{1,2}\.\d+)(?:,|%2C)\s*(-?\d{1,3}\.\d+)",
            @"#map=\d+/(-?\d{1,2}\.\d+)/(-?\d{1,3}\.\d+)",
            @"mlat=(-?\d{1,2}\.\d+)&mlon=(-?\d{1,3}\.\d+)",
            @"^\s*(-?\d{1,2}(?:\.\d+)?)\s*,\s*(-?\d{1,3}(?:\.\d+)?)\s*$",
        ];
        foreach (string pattern in patterns)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(input, pattern);
            if (m.Success
                && double.TryParse(m.Groups[1].Value, style, inv, out double a)
                && double.TryParse(m.Groups[2].Value, style, inv, out double b)
                && a is >= -90 and <= 90 && b is >= -180 and <= 180)
            {
                lat = a;
                lon = b;
                return true;
            }
        }
        return false;
    }
}
