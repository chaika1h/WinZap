using System.Numerics;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Settings > Chats, as WhatsApp's: Display (Theme, Default chat theme) and
/// Chat settings (media upload quality, media auto-download, spell check,
/// replace text with emoji, Enter is send), and what they change: the chat's
/// wallpaper and doodles, our bubbles' colour, the box we type in.
/// </summary>
public sealed partial class MainWindow
{
    // --- the palette, as WhatsApp's -------------------------------------------

    private static Color Hex(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static string HexText(uint rgb) => "#" + rgb.ToString("X6");

    private static Color? Parse(string hex) =>
        hex.Length == 7 && hex[0] == '#' && uint.TryParse(hex[1..], System.Globalization.NumberStyles.HexNumber, null, out uint rgb)
            ? Hex(rgb)
            : null;

    /// <summary>WhatsApp's chat bubble colours, in its order: each strong
    /// colour, then its pale one. Each has a name, shown under the pointer
    /// as WhatsApp does (the themes' names where a theme uses the colour).</summary>
    private static readonly (uint Rgb, string Name)[] BubbleColors =
    [
        (0x1DAA61, "Green"), (0xD9FDD3, "Classic"), (0x5E47DE, "Iris"), (0xE6E0FF, "Lavender"),
        (0xC15BDE, "Orchid"), (0xF1D9F7, "Lilac"), (0xE76E55, "Coral"), (0xFEE1D8, "Peach"),
        (0x008069, "Teal"), (0xCDF1EC, "Seafoam"), (0x2D6AE8, "Ocean"), (0xD3E8FF, "Ice"),
        (0x0B4A7A, "Navy"), (0xD1E1EC, "Mist"), (0x3D513A, "Forest"), (0xDFE7DE, "Sage"),
        (0x741B31, "Maroon"), (0xFCCBD9, "Pink"), (0x333333, "Charcoal"), (0xDADBDB, "Light grey"),
        (0x2E90FF, "Blue"), (0xD3E7FF, "Powder blue"), (0x343537, "Graphite"), (0xDCDDDD, "Silver"),
        (0x009DE2, "Sky"), (0xD1E1EB, "Pale sky"), (0x9D6A46, "Brown"), (0xF2DDD3, "Blush"),
        (0xC2A887, "Tan"), (0xEFE7DE, "Cream"), (0x00A884, "Mint"), (0xD5FCEF, "Pale mint"),
        (0xE6C800, "Yellow"), (0xFDF7B0, "Lemon"), (0x6EA42F, "Olive"), (0xE4FDC4, "Lime"),
    ];

    /// <summary>The bubble colours' strong ones, and their pale ones (here,
    /// after them: static fields start in the order they are written, and
    /// across this class's files in no order at all).</summary>
    private static readonly (uint Rgb, string Name)[] BoldColours = BubbleColors.Where((_, index) => index % 2 == 0).ToArray();
    private static readonly (uint Rgb, string Name)[] SoftColours = BubbleColors.Where((_, index) => index % 2 == 1).ToArray();

    /// <summary>Wallpaper colours, as the light theme shows them (the dark
    /// theme shows a deep shade of each), and their names.</summary>
    private static readonly (uint Rgb, string Name)[] WallpaperColors =
    [
        (0xF5F1EB, "Classic"), (0xFFFFFF, "White"), (0xFDEEF3, "Light pink"), (0xFEEDE6, "Peach"),
        (0xFEF4E6, "Vanilla"), (0xF1F3EE, "Sage"), (0xE8F0FB, "Ice"), (0xEAF1F7, "Mist"),
        (0xF0F2EE, "Light grey"), (0xF3E9F7, "Lilac"), (0xE6F4F1, "Seafoam"), (0xF7F7F7, "Silver"),
        (0xFFF8D6, "Lemon"), (0xEDE4DA, "Sand"), (0xE4EDF5, "Powder blue"), (0xF6E9E4, "Rose"),
    ];

    /// <summary>The chat bubble setting for the Windows accent (as Windows
    /// shows it now, and following it when it changes).</summary>
    private const string AccentBubble = "accent";

    /// <summary>Windows' own accent colour, as it fills its accent buttons in
    /// the theme on screen: a shade darker in light, lighter in dark. Read
    /// from Windows itself, not the app's resources (which hold WhatsApp's
    /// green in its place).</summary>
    private Color WindowsAccent()
    {
        try
        {
            return _uiSettings.GetColorValue(Theme.Current == ElementTheme.Light ? Windows.UI.ViewManagement.UIColorType.AccentDark1 : Windows.UI.ViewManagement.UIColorType.AccentLight2);
        }
        catch (Exception)
        {
            return Hex(0x0078D4);
        }
    }

    /// <summary>WhatsApp's themes: a bubble and a wallpaper (with or without
    /// doodles) together. The first is WhatsApp's own look, its colours for
    /// each theme (green bubbles, deep green on dark).</summary>
    private static readonly (string Name, uint? Bubble, uint? Wallpaper, bool Doodles)[] ChatThemes =
    [
        (Strings.T("Default"), null, null, false),
        (Strings.T("Classic"), 0xD9FDD3, 0xF5F1EB, true),
        (Strings.T("Blue"), 0x2E90FF, 0xFFFFFF, false),
        (Strings.T("Charcoal"), 0x333333, 0xFFFFFF, false),
        (Strings.T("Sky"), 0x009DE2, 0xFFFFFF, false),
        (Strings.T("Iris"), 0x5E47DE, 0xFFFFFF, false),
        (Strings.T("Green"), 0x1DAA61, 0xF5F1EB, true),
        (Strings.T("Violet"), 0x5E47DE, 0xFDEEF3, true),
        (Strings.T("Orchid"), 0xC15BDE, 0xFEEDE6, true),
        (Strings.T("Coral"), 0xE76E55, 0xFEF4E6, true),
        (Strings.T("Teal"), 0x008069, 0xF1F3EE, true),
        (Strings.T("Ocean"), 0x2D6AE8, 0xE8F0FB, true),
        (Strings.T("Navy"), 0x0B4A7A, 0xEAF1F7, true),
        (Strings.T("Forest"), 0x3D513A, 0xF0F2EE, true),
        (Strings.T("Maroon"), 0x741B31, 0xFDEEF3, true),
        (Strings.T("Brown"), 0x9D6A46, 0xEDE4DA, true),
        (Strings.T("Mint"), 0x00A884, 0xE6F4F1, true),
        (Strings.T("Olive"), 0x6EA42F, 0xFFF8D6, true),
    ];

    /// <summary>A wallpaper colour for the theme on screen: as chosen in
    /// light, a deep shade of it in dark.</summary>
    private static Color Paper(Color light)
    {
        if (Theme.Current == ElementTheme.Light)
        {
            return light;
        }
        // WhatsApp's own wallpaper: its dark one, as its colour tables give it.
        if (light.R == 0xF5 && light.G == 0xF1 && light.B == 0xEB)
        {
            return Hex(0x161717);
        }
        // A colour picked that is dark already: as it is.
        if (Accent.Luminance(light) < 0.05)
        {
            return light;
        }
        // Its hue, deep and muted: each colour its own dark tone, as
        // WhatsApp's dark wallpapers are (a fixed near-black with a tenth of
        // the colour in it made them all look the same). The paler the
        // colour, the deeper.
        (double hue, double saturation, double lightness) = Accent.Hsl(light);
        return Accent.FromHsl(hue, Math.Min(1, saturation) * 0.42, Math.Clamp(0.105 + (1 - lightness) * 0.55, 0.085, 0.2));
    }

    /// <summary>The doodles' ink over a wallpaper (its light-theme colour;
    /// null: none, the window's own): whichever of near-black or white stands
    /// further from the background, as opaque as it takes to differ from it by
    /// a fixed step, so any colour shows them about as faintly as WhatsApp's
    /// own do.</summary>
    private static Color Ink(Color? paper)
    {
        Color background = paper is Color light
            ? Paper(light)
            : Theme.Current == ElementTheme.Light ? Hex(0xF3F3F3) : Hex(0x202020);
        const double DarkInk = 30, LightInk = 255;
        double luma = 0.2126 * background.R + 0.7152 * background.G + 0.0722 * background.B;
        (double ink, double step) = luma - DarkInk > LightInk - luma ? (DarkInk, 23.2) : (LightInk, 38.0);
        double alpha = Math.Clamp(step / Math.Max(1, Math.Abs(luma - ink)), 0.1, 0.4);
        return Color.FromArgb((byte)Math.Round(alpha * 255), (byte)ink, (byte)ink, (byte)ink);
    }

    // --- the page ---------------------------------------------------------------

    private void BuildChatsSection(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(PrivacyHeading(Strings.T("Display")));
        body.Children.Add(PrivacyRow(Strings.T("Theme"), ThemeLabel(_settings.Theme), () => _ = ChooseThemeAsync()));
        body.Children.Add(PrivacyRow(Strings.T("Default chat theme"), "", () => OpenChatsPage(Strings.T("Chat theme"), BuildChatThemePage)));
        body.Children.Add(PrivacyRow(Strings.T("App color"), AppColourLabel(), () => OpenChatsPage(Strings.T("App color"), BuildAppColourPage)));
        body.Children.Add(PrivacyHeading(Strings.T("Chat settings")));
        body.Children.Add(PrivacyRow(Strings.T("Media upload quality"), _settings.HdPhotos ? Strings.T("HD quality") : Strings.T("Standard quality"),
            () => OpenChatsPage(Strings.T("Media upload quality"), BuildUploadQualityPage)));
        body.Children.Add(PrivacyRow(Strings.T("Media auto-download"), "", () => OpenChatsPage(Strings.T("Media auto-download"), BuildAutoDownloadPage)));
        body.Children.Add(PrivacySwitch(Strings.T("Spell check"), Strings.T("Check spelling while typing"), null, _settings.SpellCheck, on =>
        {
            _settings.SpellCheck = on;
            ApplyComposerSettings();
        }));
        body.Children.Add(PrivacyRow(Strings.T("Spell check languages"), SpellLanguagesSummary(),
            () => OpenChatsPage(Strings.T("Spell check languages"), BuildSpellLanguagesPage)));
        body.Children.Add(PrivacySwitch(Strings.T("Replace text with emoji"), Strings.T("Emoji will replace specific text as you type"), null,
            _settings.ReplaceWithEmoji, on => _settings.ReplaceWithEmoji = on));
        body.Children.Add(PrivacySwitch(Strings.T("Enter is send"), Strings.T("Enter key will send your message"), null, _settings.EnterSends,
            on => _settings.EnterSends = on));
        body.Children.Add(PrivacyRow(Strings.T("Quick replies"), QuickRepliesSummary(),
            () => OpenChatsPage(Strings.T("Quick replies"), BuildQuickRepliesPage)));

        // WinZap's own, after WhatsApp's.
        body.Children.Add(PrivacyHeading(Strings.T("On this computer")));
        var more = new StackPanel { Spacing = 12, Padding = new Thickness(12, 0, 12, 0) };
        more.Children.Add(GiphyKeyBox());
        body.Children.Add(more);
    }

    private void OpenChatsPage(string title, Action<StackPanel> build) =>
        OpenSettingsPage(title, build, () => OpenSettingsPage(Strings.T("Chats"), BuildChatsSection));

    /// <summary>The Chats page or one of its colour pages again (after a
    /// theme switch: their colours are the theme's), when one is open.</summary>
    private void RefreshChatsPage()
    {
        if (new[] { "Chats", "Chat theme", "Chat bubble", "Wallpaper", "App color" }.Select(Strings.T).Contains(_settingsPageTitle.Text))
        {
            RefreshSettingsPage();
        }
    }

    private void BuildUploadQualityPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(new Border { Height = 8 });
        body.Children.Add(ChoiceRow("quality", Strings.T("Standard quality"), Strings.T("Standard media uses less storage and is faster to send"), !_settings.HdPhotos, () =>
        {
            _settings.HdPhotos = false;
            _settings.Save();
        }));
        body.Children.Add(ChoiceRow("quality", Strings.T("HD quality"), Strings.T("HD media is slower to send, can be 6 times larger"), _settings.HdPhotos, () =>
        {
            _settings.HdPhotos = true;
            _settings.Save();
        }));
    }

    private void BuildAutoDownloadPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(new Border { Height = 8 });
        body.Children.Add(PrivacySwitch(Strings.T("Photos"), "", null, _settings.AutoDownloadPhotos, on => _settings.AutoDownloadPhotos = on));
        body.Children.Add(PrivacySwitch(Strings.T("Audio"), "", null, _settings.AutoDownloadAudio, on => _settings.AutoDownloadAudio = on));
        body.Children.Add(PrivacySwitch(Strings.T("Videos"), "", null, _settings.AutoDownloadVideos, on =>
        {
            _settings.AutoDownloadVideos = on;
            GifPlayer.AutoDownloadEnabled = on;
        }));
        body.Children.Add(PrivacySwitch(Strings.T("Documents"), "", null, _settings.AutoDownloadDocuments, on => _settings.AutoDownloadDocuments = on));
        body.Children.Add(PrivacyNote(Strings.T("Voice messages are always automatically downloaded for the best communication experience. ") +
            Strings.F($"Videos and documents larger than {AutoDownloadLimit / (1024 * 1024)} MB wait for a click.")));
        var reset = new Grid { Padding = new Thickness(12, 10, 12, 10), ColumnSpacing = 14, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 12, 0, 0) };
        reset.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        reset.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        reset.Children.Add(new FontIcon { Glyph = "", FontSize = 16, Foreground = Res<Brush>("TextFillColorSecondaryBrush") });
        var words = new TextBlock { Text = Strings.T("Reset auto-download settings"), Foreground = Res<Brush>("TextFillColorSecondaryBrush") };
        Grid.SetColumn(words, 1);
        reset.Children.Add(words);
        Hover(reset);
        Cursors.Clickable(reset);
        reset.Tapped += (_, _) =>
        {
            _settings.AutoDownloadPhotos = _settings.AutoDownloadAudio = _settings.AutoDownloadVideos = _settings.AutoDownloadDocuments = true;
            GifPlayer.AutoDownloadEnabled = true;
            _settings.Save();
            RefreshSettingsPage();
        };
        body.Children.Add(reset);
    }

    /// <summary>Videos and documents above this size aren't fetched by themselves.</summary>
    private const long AutoDownloadLimit = 16L * 1024 * 1024;

    /// <summary>Whether a message's media comes by itself as it appears.</summary>
    private bool AutoDownloads(MessageItem message) => message.Kind switch
    {
        "image" => _settings.AutoDownloadPhotos,
        "sticker" => true,
        "audio" => message.FileName == "Voice message" || _settings.AutoDownloadAudio,
        "video" or "ptv" => _settings.AutoDownloadVideos && message.FileSize <= AutoDownloadLimit,
        "document" => _settings.AutoDownloadDocuments && message.FileSize <= AutoDownloadLimit,
        _ => false,
    };

    // --- Default chat theme -----------------------------------------------------

    private Color? ChosenBubble => _settings.ChatBubble == AccentBubble ? WindowsAccent() : Parse(_settings.ChatBubble);
    private Color? ChosenPaper => Parse(_settings.Wallpaper);

    /// <summary>The theme in use: its bubble and wallpaper. Not its doodles:
    /// those switch on and off by themselves, the theme staying chosen (as
    /// WhatsApp's), and choosing a theme brings its own.</summary>
    private bool IsChosen((string Name, uint? Bubble, uint? Wallpaper, bool Doodles) theme) =>
        _settings.WallpaperImage.Length == 0
        && _settings.ChatBubble == (theme.Bubble is uint bubble ? HexText(bubble) : "")
        && _settings.Wallpaper == (theme.Wallpaper is uint paper ? HexText(paper) : "");

    /// <summary>A theme chosen: shown where the page stands (the ring and
    /// tick move to its tile, the doodles switch and the Customize rows
    /// follow), the chat and the preview beside take it.</summary>
    private void SetChatTheme((string Name, uint? Bubble, uint? Wallpaper, bool Doodles) theme)
    {
        _settings.ChatBubble = theme.Bubble is uint bubble ? HexText(bubble) : "";
        _settings.Wallpaper = theme.Wallpaper is uint paper ? HexText(paper) : "";
        DeleteManagedWallpaper(_settings.WallpaperImage);
        _settings.WallpaperImage = "";
        _settings.WallpaperDim = 0;
        _settings.Doodles = theme.Doodles;
        ChatThemeShown();
        foreach ((Func<bool> chosen, Border ring, Border tick) in _themeMarks)
        {
            ShowThemeMark(ring, tick, chosen());
        }
        if (_doodlesToggle is { } toggle && toggle.IsOn != _settings.Doodles)
        {
            // Its own change shows the doodles where the theme has them.
            toggle.IsOn = _settings.Doodles;
        }
        RedrawDoodleTiles();
        if (_bubbleNow is not null)
        {
            Refill(_bubbleNow, Dot(ChosenBubble, 28, round: true));
        }
        if (_paperNow is not null)
        {
            Refill(_paperNow, WallpaperSwatch(_settings.WallpaperImage, ChosenPaper is Color paperNow ? Paper(paperNow) : null, 28));
        }
    }

    /// <summary>The theme tiles on the page open: whether each is the one,
    /// its ring and its tick.</summary>
    private readonly List<(Func<bool> Chosen, Border Ring, Border Tick)> _themeMarks = [];

    /// <summary>On the Chat theme page: its doodles switch, and the colours
    /// its Customize rows show.</summary>
    private ToggleSwitch? _doodlesToggle;
    private Border? _bubbleNow, _paperNow;

    private static readonly Vector3 MarkHidden = new(0.4f, 0.4f, 1);

    private static void ShowThemeMark(Border ring, Border tick, bool chosen)
    {
        ring.Opacity = chosen ? 1 : 0;
        tick.Opacity = chosen ? 1 : 0;
        tick.Scale = chosen ? Vector3.One : MarkHidden;
    }

    /// <summary>A colour shown in a row, for another: the new one fades in.</summary>
    private static void Refill(Border holder, FrameworkElement now)
    {
        now.Opacity = 0;
        now.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        now.Loaded += (_, _) => now.Opacity = 1;
        holder.Child = now;
    }

    /// <summary>A new theme page: the last one's parts are gone.</summary>
    private void ForgetThemeParts()
    {
        _doodleTiles.Clear();
        _themeMarks.Clear();
        _doodlesToggle = null;
        _bubbleNow = null;
        _paperNow = null;
    }

    private void ChatThemeChanged()
    {
        _settings.Save();
        ApplyChatTheme();
        FollowChatTheme();
        RefreshSettingsPage();
    }

    /// <summary>The chat theme changed on a page that shows the change where
    /// it is (a colour picker): saved and shown, the page left as it is.</summary>
    private void ChatThemeShown()
    {
        _settings.Save();
        ApplyChatTheme();
        FollowChatTheme();
    }

    /// <summary>A page under Chat theme: Back returns to it.</summary>
    private void OpenThemePart(string title, Action<StackPanel> build) =>
        OpenSettingsPage(title, build, () => OpenChatsPage(Strings.T("Chat theme"), BuildChatThemePage));

    private void BuildChatThemePage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        ForgetThemeParts();
        SetPageAction("", Strings.T("Reset chat theme"), () => SetChatTheme(ChatThemes[0]));
        var header = new Grid { Padding = new Thickness(12, 8, 12, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = Strings.T("Themes"), FontWeight = FontWeights.SemiBold });
        titles.Children.Add(new TextBlock
        {
            Text = Strings.T("The chat color and wallpaper will both change."),
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        header.Children.Add(titles);
        var seeAll = new Button
        {
            Content = new TextBlock { Text = Strings.T("See all"), FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush") },
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 4, 14, 5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        seeAll.Click += (_, _) => OpenThemePart(Strings.T("Themes"), BuildAllThemesPage);
        Grid.SetColumn(seeAll, 1);
        header.Children.Add(seeAll);
        body.Children.Add(header);

        // Two rows of themes, scrolled sideways, as WhatsApp's.
        var tiles = new VariableSizedWrapGrid
        {
            Orientation = Orientation.Vertical,
            MaximumRowsOrColumns = 2,
            ItemWidth = 124,
            ItemHeight = 92,
            Margin = new Thickness(12, 0, 12, 8),
        };
        foreach (var theme in ChatThemes.Take(10))
        {
            tiles.Children.Add(ThemeTile(theme, 114, 82));
        }
        body.Children.Add(new ScrollViewer
        {
            Content = tiles,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        });

        Grid doodles = DoodlesSwitch();
        _doodlesToggle = doodles.Children.OfType<ToggleSwitch>().FirstOrDefault();
        body.Children.Add(doodles);
        body.Children.Add(new Border { Height = 1, Margin = new Thickness(12, 8, 12, 0), Background = Res<Brush>("DividerStrokeColorDefaultBrush") });
        body.Children.Add(PrivacyHeading(Strings.T("Customize")));
        body.Children.Add(CustomizeRow("", Strings.T("Chat bubble"), _bubbleNow = new Border { Child = Dot(ChosenBubble, 28, round: true) }, () => OpenThemePart(Strings.T("Chat bubble"), BuildBubblePage)));
        body.Children.Add(CustomizeRow("", Strings.T("Wallpaper"),
            _paperNow = new Border { Child = WallpaperSwatch(_settings.WallpaperImage, ChosenPaper is Color paper ? Paper(paper) : null, 28) },
            () => OpenThemePart(Strings.T("Wallpaper"), BuildWallpaperPage)));
    }

    /// <summary>WhatsApp doodles, on or off: the chat, the preview beside
    /// and the tiles on the page gain or lose them where they are (the page
    /// isn't made again, the theme chosen stays chosen).</summary>
    private Grid DoodlesSwitch() => PrivacySwitchWithIcon("", Strings.T("WhatsApp doodles"), _settings.Doodles, on =>
    {
        _settings.Doodles = on;
        _settings.Save();
        ApplyChatTheme();
        RedrawDoodleTiles();
    });

    /// <summary>The tiles on the theme page open that can show doodles: each
    /// with its wallpaper, the doodles' size, and whether it shows them now.</summary>
    private readonly List<(Grid Tile, Color? Light, float Scale, Func<bool> Shows)> _doodleTiles = [];

    private void RedrawDoodleTiles()
    {
        foreach ((Grid tile, Color? light, float scale, Func<bool> shows) in _doodleTiles)
        {
            CanvasControl? drawn = tile.Children.OfType<CanvasControl>().FirstOrDefault();
            bool wanted = shows();
            if (wanted == drawn is not null)
            {
                continue;
            }
            if (drawn is not null)
            {
                drawn.RemoveFromVisualTree();
                tile.Children.Remove(drawn);
            }
            else
            {
                // Under the bubbles and the tick.
                tile.Children.Insert(0, Doodles(Ink(light), scale));
            }
        }
    }

    /// <summary>"See all": every theme, two to a row.</summary>
    private void BuildAllThemesPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        ForgetThemeParts();
        var tiles = new VariableSizedWrapGrid
        {
            Orientation = Orientation.Horizontal,
            MaximumRowsOrColumns = 2,
            ItemWidth = 172,
            ItemHeight = 124,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 8),
        };
        foreach (var theme in ChatThemes)
        {
            tiles.Children.Add(ThemeTile(theme, 160, 112));
        }
        body.Children.Add(tiles);
    }

    /// <summary>Chat bubble: WhatsApp's own, the Windows accent (as Windows
    /// shows it now), then WhatsApp's colours, bold and soft, and any other.</summary>
    private void BuildBubblePage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        SetPageAction("\uE72C", Strings.T("Back to the default"), () =>
        {
            _settings.ChatBubble = "";
            ChatThemeChanged();
        });
        body.Children.Add(new Border { Height = 4 });
        body.Children.Add(ColourPicker(_settings.ChatBubble, "bubble", BubbleOptions(), BubbleGroups, key =>
        {
            _settings.ChatBubble = key;
            ChatThemeShown();
        }));
    }

    /// <summary>Wallpaper: custom image or colours, with WhatsApp's doodles over them if on.</summary>
    private void BuildWallpaperPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        _doodleTiles.Clear();
        SetPageAction("", Strings.T("No wallpaper"), () =>
        {
            _settings.Wallpaper = "";
            DeleteManagedWallpaper(_settings.WallpaperImage);
            _settings.WallpaperImage = "";
            _settings.WallpaperDim = 0;
            ChatThemeChanged();
        });
        body.Children.Add(DoodlesSwitch());

        bool hasImage = _settings.WallpaperImage.Length > 0 && File.Exists(_settings.WallpaperImage);
        body.Children.Add(BuildCustomWallpaperCard(
            imagePath: hasImage ? _settings.WallpaperImage : "",
            dim: _settings.WallpaperDim,
            margin: new Thickness(12, 8, 12, 4),
            onPick: async () =>
            {
                if (await PickWallpaperImageAsync("default") is string copied)
                {
                    DeleteManagedWallpaper(_settings.WallpaperImage);
                    _settings.WallpaperImage = copied;
                    if (_settings.WallpaperDim == 0 && Theme.Current == ElementTheme.Dark)
                    {
                        _settings.WallpaperDim = 25;
                    }
                    ChatThemeChanged();
                }
            },
            onRemove: hasImage ? () =>
            {
                DeleteManagedWallpaper(_settings.WallpaperImage);
                _settings.WallpaperImage = "";
                _settings.WallpaperDim = 0;
                ChatThemeChanged();
            } : null,
            onDimChanged: dim =>
            {
                if (dim == _settings.WallpaperDim)
                {
                    return;
                }
                _settings.WallpaperDim = dim;
                _settings.Save();
                UpdateWallpaperDimLive(forChat: _open is null || !_settings.ChatThemes.ContainsKey(_open.Id), dim);
            }));

        body.Children.Add(PrivacyHeading(Strings.T("Colors")));
        body.Children.Add(ColourPicker(hasImage ? "image" : _settings.Wallpaper, "wallpaper",
            [new ColourOption("", Strings.T("No wallpaper"), Strings.T("The window's own background"), null)],
            [new ColourGroup("", WallpaperColors)],
            key =>
            {
                _settings.Wallpaper = key;
                bool hadImage = _settings.WallpaperImage.Length > 0;
                DeleteManagedWallpaper(_settings.WallpaperImage);
                _settings.WallpaperImage = "";
                _settings.WallpaperDim = 0;
                // A picture gone: its card above shows none now.
                if (hadImage)
                {
                    ChatThemeChanged();
                }
                else
                {
                    ChatThemeShown();
                }
            },
            shown: Paper,
            customHint: Strings.T("Dark mode shows light colors as a deep shade of them.")));
    }

    /// <summary>A colour as a circle (a bubble) or a rounded card (a
    /// wallpaper); none: WhatsApp's own bubble, or for a wallpaper the plain
    /// layer.</summary>
    private Border Dot(Color? color, double size, bool round, bool wallpaper = false) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(round ? size / 2 : 6),
        BorderThickness = new Thickness(1),
        BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
        Background = color is Color chosen
            ? new SolidColorBrush(chosen)
            : wallpaper ? Res<Brush>("LayerFillColorDefaultBrush") : MessageItem.WhatsAppOwnBrush,
    };

    /// <summary>A Customize row: icon, name, and the colour now; it opens its page.</summary>
    private Grid CustomizeRow(string glyph, string title, FrameworkElement now, Action open)
    {
        var row = new Grid { Padding = new Thickness(12, 10, 12, 10), ColumnSpacing = 16, CornerRadius = new CornerRadius(6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        var name = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        now.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(now, 2);
        row.Children.Add(now);
        Hover(row);
        Cursors.Clickable(row);
        row.Tapped += (_, _) => open();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
        return row;
    }

    /// <summary>A theme as a small chat: its wallpaper (and doodles), a bubble
    /// from them and one of ours.</summary>
    private FrameworkElement ThemeTile((string Name, uint? Bubble, uint? Wallpaper, bool Doodles) theme, double width, double height)
    {
        bool chosen = IsChosen(theme);
        Color? light = theme.Wallpaper is uint paper ? Hex(paper) : null;
        var tile = new Grid
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Background = light is Color color ? new SolidColorBrush(Paper(color)) : Res<Brush>("LayerFillColorDefaultBrush"),
        };
        // The chosen theme with the doodles as switched; the others with their own.
        float doodleScale = (float)(width / 300);
        if (chosen ? _settings.Doodles : theme.Doodles)
        {
            tile.Children.Add(Doodles(Ink(light), doodleScale));
        }
        _doodleTiles.Add((tile, light, doodleScale, () => IsChosen(theme) ? _settings.Doodles : theme.Doodles));
        double scale = width / 114;
        tile.Children.Add(new Border
        {
            Width = 34 * scale,
            Height = 13 * scale,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(26 * scale, 12 * scale, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = MessageItem.IncomingBubbleBrush,
        });
        tile.Children.Add(new Border
        {
            Width = 40 * scale,
            Height = 13 * scale,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 30 * scale, 18 * scale, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = theme.Bubble is uint bubble ? new SolidColorBrush(Hex(bubble)) : MessageItem.WhatsAppOwnBrush,
        });
        // The one chosen: ringed and ticked; another chosen, the ring fades
        // over to it and the tick pops up there. Each starts as it is, the
        // transitions set after: set before, every tile's ring and tick
        // would fade out from showing as the page came in.
        var ring = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(2),
            BorderBrush = Res<Brush>("TextFillColorPrimaryBrush"),
            IsHitTestVisible = false,
            Opacity = chosen ? 1 : 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        var tick = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = Res<Brush>("TextFillColorPrimaryBrush"),
            Child = new FontIcon { Glyph = "\uE73E", FontSize = 11, Foreground = Res<Brush>("SolidBackgroundFillColorBaseBrush") },
            CenterPoint = new Vector3(11, 11, 0),
            Opacity = chosen ? 1 : 0,
            Scale = chosen ? Vector3.One : MarkHidden,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Gentle) },
        };
        tile.Children.Add(ring);
        tile.Children.Add(tick);
        _themeMarks.Add((() => IsChosen(theme), ring, tick));
        ToolTipService.SetToolTip(tile, theme.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, theme.Name);
        Cursors.Clickable(tile);
        Lift(tile);
        tile.Tapped += (_, _) => SetChatTheme(theme);
        return tile;
    }

    private Grid PrivacySwitchWithIcon(string glyph, string title, bool on, Action<bool> changed)
    {
        Grid row = PrivacySwitch(title, "", null, on, changed);
        row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        foreach (UIElement child in row.Children)
        {
            Grid.SetColumn((FrameworkElement)child, Grid.GetColumn((FrameworkElement)child) + 1);
        }
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    // --- the preview beside the theme pages ---------------------------------------

    /// <summary>The right side of Settings: WhatsApp's start buttons, or,
    /// beside the theme pages, how a chat looks with the theme.</summary>
    private Grid? _settingsSide;
    private FrameworkElement? _settingsEmpty;

    private bool ShowsThemePreview => _settingsPage.Visibility == Visibility.Visible
        && new[] { "Chat theme", "Themes", "Chat bubble", "Wallpaper" }.Select(Strings.T).Contains(_settingsPageTitle.Text);

    /// <summary>The preview's parts a theme changes, each changed in place as
    /// a colour is picked: the paper's colour glides over, a new picture
    /// fades in over the old, new doodles fade in as the old fade out, and
    /// our bubbles take their new colour. (It was built afresh under the old
    /// one, and the two, see-through, showed the doodles and bubbles twice
    /// over while the old one faded away.)</summary>
    private Grid? _previewPaper, _previewPictures, _previewInks;
    private readonly List<Border> _previewOwn = new();
    private ElementTheme _previewTheme;
    private string _previewPicturePath = "";
    private Color? _previewInk;
    private (Color? Fill, Color? Text, Color? Subtle)? _previewOwnLook;

    private void UpdateSettingsSide()
    {
        if (_settingsSide is null || _settingsEmpty is null)
        {
            return;
        }
        bool showing = _previewPaper is not null && _settingsSide.Children.Count > 0
            && !_settingsSide.Children.Contains(_settingsEmpty);
        if (ShowsThemePreview && showing && _previewTheme == Theme.Current)
        {
            // From one theme page to the next, or a colour picked: only what
            // changed changes.
            PaintPreview(animate: true);
            return;
        }
        ReleaseCanvases(_settingsSide);
        _settingsSide.Children.Clear();
        _previewPaper = _previewPictures = _previewInks = null;
        _previewDimBorder = null;
        _previewOwn.Clear();
        _settingsSide.Children.Add(ShowsThemePreview ? ThemePreview() : _settingsEmpty);
    }

    private FrameworkElement ThemePreview()
    {
        _previewTheme = Theme.Current;
        var view = new Grid();
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        view.Children.Add(new Border
        {
            Padding = new Thickness(16, 14, 16, 14),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            Child = new TextBlock { Text = Strings.T("Theme preview"), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center },
        });
        var chat = new Grid();
        Grid.SetRow(chat, 1);
        // The paper: its colour, and over it a picture, the picture's dim
        // and the doodles, each in a layer of its own.
        _previewPictures = new Grid();
        _previewDimBorder = new Border { Visibility = Visibility.Collapsed };
        _previewInks = new Grid();
        _previewPaper = new Grid { IsHitTestVisible = false };
        _previewPaper.Children.Add(_previewPictures);
        _previewPaper.Children.Add(_previewDimBorder);
        _previewPaper.Children.Add(_previewInks);
        _previewPicturePath = "";
        _previewInk = null;
        _previewOwnLook = null;
        chat.Children.Add(_previewPaper);
        var bubbles = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(28, 0, 28, 24) };
        bubbles.Children.Add(PreviewBubble(false, Strings.T("Try out themes! Select one to preview and apply it \U0001F3A8✨"), "11:30", 0));
        bubbles.Children.Add(PreviewBubble(true, Strings.T("This is what your chats will look like with this theme"), "11:31", 1));
        bubbles.Children.Add(PreviewBubble(false, Strings.T("Selecting a theme replaces your default chat theme"), "11:32", 0));
        bubbles.Children.Add(PreviewBubble(true, Strings.T("Only you see your chat themes"), "11:33", 3));
        chat.Children.Add(bubbles);
        view.Children.Add(chat);
        PaintPreview(animate: false);
        // As it is now, at once; from here on, a colour picked glides over.
        _previewPaper.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        foreach (Border own in _previewOwn)
        {
            own.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        }
        return Layer(view);
    }

    /// <summary>The preview as the settings say; <paramref name="animate"/>
    /// to go over from what it showed.</summary>
    private void PaintPreview(bool animate)
    {
        if (_previewPaper is null || _previewPictures is null || _previewInks is null || _previewDimBorder is null)
        {
            return;
        }
        Color? light = ChosenPaper;

        // The paper's colour; none (the window's own) is the last colour
        // made see-through, so it fades away rather than through another.
        Color now = _previewPaper.Background is SolidColorBrush shown ? shown.Color : default;
        Color paper = light is Color chosen ? Paper(chosen) : Color.FromArgb(0, now.R, now.G, now.B);
        if (paper != now)
        {
            if (now.A == 0 && animate)
            {
                // From none: the new colour fades in, not some other one.
                BrushTransition? glide = _previewPaper.BackgroundTransition;
                _previewPaper.BackgroundTransition = null;
                _previewPaper.Background = new SolidColorBrush(Color.FromArgb(0, paper.R, paper.G, paper.B));
                _previewPaper.BackgroundTransition = glide;
            }
            _previewPaper.Background = new SolidColorBrush(paper);
        }

        // A picture: the new one comes in over the old (both opaque, so
        // never twice over), which goes once it's covered.
        BitmapImage? bitmap = GetCachedWallpaper(_settings.WallpaperImage);
        string path = bitmap is not null ? _settings.WallpaperImage : "";
        if (path != _previewPicturePath)
        {
            _previewPicturePath = path;
            Grid pictures = _previewPictures;
            List<UIElement> old = pictures.Children.ToList();
            Image? picture = bitmap is null ? null : new Image
            {
                Source = bitmap,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            if (!animate)
            {
                pictures.Children.Clear();
                if (picture is not null)
                {
                    pictures.Children.Add(picture);
                }
            }
            else if (picture is not null)
            {
                picture.Opacity = 0;
                pictures.Children.Add(picture);
                FadeTo(picture, 1, () => old.ForEach(gone => pictures.Children.Remove(gone)));
            }
            else
            {
                old.ForEach(gone => FadeTo(gone, 0, () => pictures.Children.Remove(gone)));
            }
        }
        int dim = _settings.WallpaperDim;
        _previewDimBorder.Background = DimBrush(dim);
        _previewDimBorder.Visibility = path.Length > 0 && dim > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The doodles, in the ink the paper takes: once the new ones have
        // drawn, they fade in as the old fade out (faint lines in the same
        // places, so together they stay as faint, never doubled).
        Color? ink = _settings.Doodles ? Ink(light) : null;
        if (ink != _previewInk)
        {
            _previewInk = ink;
            Grid inks = _previewInks;
            List<UIElement> old = inks.Children.ToList();
            CanvasControl? canvas = ink is Color lines ? Doodles(lines, 1) : null;
            if (!animate)
            {
                old.ForEach(gone => ReleaseCanvases(gone));
                inks.Children.Clear();
                if (canvas is not null)
                {
                    inks.Children.Add(canvas);
                }
            }
            else
            {
                bool swapped = false;
                void Swap()
                {
                    if (swapped)
                    {
                        return;
                    }
                    swapped = true;
                    if (canvas is not null)
                    {
                        FadeTo(canvas, 1);
                    }
                    old.ForEach(gone => FadeTo(gone, 0, () =>
                    {
                        inks.Children.Remove(gone);
                        ReleaseCanvases(gone);
                    }));
                }
                if (canvas is null)
                {
                    Swap();
                }
                else
                {
                    canvas.Opacity = 0;
                    inks.Children.Add(canvas);
                    // Drawn: on screen with the next frame. And should it
                    // never draw (no graphics device), swapped all the same.
                    canvas.Draw += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Swap);
                    var late = DispatcherQueue.CreateTimer();
                    late.Interval = TimeSpan.FromMilliseconds(600);
                    late.IsRepeating = false;
                    late.Tick += (_, _) => Swap();
                    late.Start();
                }
            }
        }

        // Our bubbles: their colour glides over; their text, when its colour
        // changes too, crossfades with it.
        static Color? ColourOf(Brush? brush) => (brush as SolidColorBrush)?.Color;
        (Color? Fill, Color? Text, Color? Subtle) own = (ColourOf(MessageItem.OwnBubbleBrush),
            ColourOf(MessageItem.OwnBubbleTextBrush), ColourOf(MessageItem.OwnBubbleSubtleBrush));
        if (_previewOwnLook != own)
        {
            bool restyle = _previewOwnLook is not { } before || before.Text != own.Text || before.Subtle != own.Subtle;
            _previewOwnLook = own;
            foreach (Border bubble in _previewOwn)
            {
                bubble.Background = MessageItem.OwnBubbleBrush;
                if (!restyle || bubble.Child is not Grid holder || bubble.Tag is not (string text, string time, int status))
                {
                    continue;
                }
                Grid inside = PreviewInside(true, text, time, status);
                List<UIElement> old = holder.Children.ToList();
                if (!animate || old.Count == 0)
                {
                    holder.Children.Clear();
                    holder.Children.Add(inside);
                    continue;
                }
                inside.Opacity = 0;
                holder.Children.Add(inside);
                FadeTo(inside, 1);
                old.ForEach(gone => FadeTo(gone, 0, () => holder.Children.Remove(gone)));
            }
        }
    }

    /// <summary>An element's opacity eased to a value, as Fluent crossfades
    /// (durationNormal, curveEasyEase); then what comes after.</summary>
    private static void FadeTo(UIElement element, double to, Action? then = null)
    {
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(element, "Opacity", element.Opacity, to, Motion.Normal, Motion.EasyEase));
        storyboard.Completed += (_, _) =>
        {
            element.Opacity = to;
            storyboard.Stop();
            then?.Invoke();
        };
        storyboard.Begin();
    }

    /// <summary>A bubble of the preview's; ours are kept, to take a new
    /// colour in place.</summary>
    private Border PreviewBubble(bool mine, string text, string time, int status)
    {
        var holder = new Grid();
        var bubble = new Border
        {
            Child = holder,
            Tag = (text, time, status),
            Padding = new Thickness(10, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            MaxWidth = 520,
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        if (mine)
        {
            // Coloured and filled by PaintPreview.
            _previewOwn.Add(bubble);
        }
        else
        {
            bubble.Background = MessageItem.IncomingBubbleBrush;
            holder.Children.Add(PreviewInside(false, text, time, status));
        }
        return bubble;
    }

    private static Grid PreviewInside(bool mine, string text, string time, int status)
    {
        var inside = new Grid { ColumnSpacing = 8 };
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inside.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Foreground = mine ? MessageItem.OwnBubbleTextBrush : Theme.Brush("TextFillColorPrimaryBrush"),
        });
        Brush? subtle = mine ? MessageItem.OwnBubbleSubtleBrush : Theme.Brush("TextFillColorSecondaryBrush");
        var stamp = TickShape.Stamp(time, subtle, status >= 2, status >= 3 ? MessageItem.ReadBrush : subtle, mine);
        stamp.FontSize = 11;
        stamp.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(stamp, 1);
        inside.Children.Add(stamp);
        return inside;
    }

    // --- what the chat theme changes --------------------------------------------

    private Grid? _wallpaper;

    /// <summary>Once, at start: the layer behind the messages, and the box
    /// we type in as the settings say.</summary>
    private void StartChatTheme()
    {
        // From under the chat's header to the bottom, whatever bars come and
        // go in between (they add rows of their own).
        _wallpaper = new Grid { IsHitTestVisible = false };
        Grid.SetRow(_wallpaper, 0);
        Grid.SetRowSpan(_wallpaper, 99);
        ConversationView.Children.Insert(0, _wallpaper);
        ChatHeader.SizeChanged += (_, _) => _wallpaper.Margin = new Thickness(0, ChatHeader.ActualHeight, 0, 0);
        Theme.Changed += ApplyChatTheme;
        Theme.Changed += RefreshChatsPage;
        // The app's colour as set, before the window first shows.
        ApplyAppColour();
        // The Windows accent changed: the app, bubbles and chats in it
        // follow, and the colour pages show it.
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            ApplyAppColour();
            ApplyChatTheme();
            if (ShowsThemePreview || _settingsPageTitle.Text == Strings.T("App color"))
            {
                RefreshSettingsPage();
            }
        });
        ApplyChatTheme();
        ApplyComposerSettings();
        StyleComposerBar();
        BuildEmojiSuggestions();
        BuildLinkCard();
        Composer.TextChanged += (_, _) => ReplaceWithEmoji();
    }

    /// <summary>The message bar as WhatsApp's: a solid bar over the
    /// wallpaper, the paperclip, the emoji button and the text in one rounded
    /// field, and a round send (or microphone) button beside it.</summary>
    private void StyleComposerBar()
    {
        // Fluent: a card floating over the wallpaper, acrylic, rounded, with
        // a shadow; the paperclip, the emoji button, the text, send or the
        // microphone, and a reply being written, all inside it.
        ComposerArea.Background = null;
        ComposerArea.BorderThickness = new Thickness(0);
        ComposerArea.Padding = new Thickness(20, 6, 20, 12);
        // No gap between the rows: with no reply being written its empty row
        // would still take the gap, and push the bar's line below the card's
        // middle. The reply bar keeps its own space under it instead.
        ComposerArea.RowSpacing = 0;
        ReplyBar.Margin = new Thickness(0, 0, 0, 8);
        var field = new Border
        {
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(-6, -4, -6, -4),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Translation = new System.Numerics.Vector3(0, 0, 24),
        };
        var shadow = new ThemeShadow();
        if (_wallpaper is not null)
        {
            shadow.Receivers.Add(_wallpaper);
        }
        field.Shadow = shadow;
        Grid.SetRow(field, 0);
        Grid.SetRowSpan(field, ComposerArea.RowDefinitions.Count);
        Grid.SetColumn(field, 0);
        Grid.SetColumnSpan(field, ComposerArea.ColumnDefinitions.Count);
        ComposerArea.Children.Insert(0, field);
        _composerCard = field;
        // Selecting messages: its bar floats the same way, just as high and in
        // the same place as the message box with one line in it, so the
        // messages above stay where they are as one takes the other's place.
        _selectBar.Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush");
        _selectBar.CornerRadius = new CornerRadius(8);
        _selectBar.BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush");
        _selectBar.BorderThickness = new Thickness(1);
        _selectBar.Margin = new Thickness(14, 2, 14, 8);
        _selectBar.Padding = new Thickness(5, 3, 5, 3);
        foreach (Button button in _selectBar.Children.OfType<Button>())
        {
            button.Width = 34;
            button.Height = 34;
            button.Padding = new Thickness(0);
        }
        _selectBar.Translation = new System.Numerics.Vector3(0, 0, 24);
        var selectShadow = new ThemeShadow();
        if (_wallpaper is not null)
        {
            selectShadow.Receivers.Add(_wallpaper);
        }
        _selectBar.Shadow = selectShadow;
        _recordBar.Background = null;
        foreach (StackPanel tools in ComposerArea.Children.OfType<StackPanel>().Where(panel => Grid.GetColumn(panel) == 0 && Grid.GetRow(panel) == Grid.GetRow(Composer)))
        {
            tools.Margin = new Thickness(0);
            tools.VerticalAlignment = VerticalAlignment.Center;
            // Slimmer buttons, so the bar is one line of text high.
            foreach (Button tool in tools.Children.OfType<Button>())
            {
                tool.Width = 34;
                tool.Height = 34;
            }
        }
        // The text box itself without its own frame: the field is the frame.
        foreach (string key in new[]
        {
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
        })
        {
            Composer.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        Composer.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        Composer.BorderThickness = new Thickness(0);
        Composer.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Composer.MinHeight = 34;
        Composer.Padding = new Thickness(4, 6, 10, 6);
        Composer.VerticalContentAlignment = VerticalAlignment.Center;
        Composer.VerticalAlignment = VerticalAlignment.Center;
        // Send and the microphone: round, as WhatsApp's, in the chat's own
        // colour (its chat theme's), not the app's.
        foreach (Button round in new[] { SendButton, _micButton })
        {
            round.Width = 34;
            round.Height = 34;
            round.Padding = new Thickness(0);
            round.CornerRadius = new CornerRadius(17);
            round.VerticalAlignment = VerticalAlignment.Center;
            InChatColour(round);
        }
        Composer.SelectionHighlightColor = ChatAccent.Selection;
    }

    /// <summary>An accent button in the open chat's colour (its chat
    /// theme's) instead of the app's, at rest, under the pointer and pressed.</summary>
    private static void InChatColour(Button button)
    {
        button.Background = ChatAccent.Fill;
        button.Resources["AccentButtonBackground"] = ChatAccent.Fill;
        button.Resources["AccentButtonBackgroundPointerOver"] = ChatAccent.FillHover;
        button.Resources["AccentButtonBackgroundPressed"] = ChatAccent.FillPressed;
    }

    private (Color? Bubble, Color? Paper, bool Doodles, string WallpaperImage, int WallpaperDim) EffectiveThemeFor(string? chatId)
    {
        if (chatId is not null && _settings.ChatThemes.TryGetValue(chatId, out ChatThemeOverride? custom))
        {
            Color? bubble = custom.Bubble == AccentBubble ? WindowsAccent() : Parse(custom.Bubble);
            return (bubble, Parse(custom.Wallpaper), custom.Doodles, custom.WallpaperImage, custom.WallpaperDim);
        }
        return (ChosenBubble, ChosenPaper, _settings.Doodles, _settings.WallpaperImage, _settings.WallpaperDim);
    }

    /// <summary>Directory inside App.DataDir holding user-picked custom wallpapers so moving/deleting originals does not break them.</summary>
    private static string WallpapersDir => Path.Combine(App.DataDir, "wallpapers");

    private async Task<string?> PickWallpaperImageAsync(string scopeKey)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (string ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" })
        {
            picker.FileTypeFilter.Add(ext);
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return null;
        }
        try
        {
            Directory.CreateDirectory(WallpapersDir);
            string safeScope = new(scopeKey.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
            if (safeScope.Length > 36)
            {
                safeScope = safeScope[..36];
            }
            string ext = Path.GetExtension(file.Name);
            if (string.IsNullOrEmpty(ext))
            {
                ext = ".jpg";
            }
            string dest = Path.Combine(WallpapersDir, $"{safeScope}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{ext}");
            File.Copy(file.Path, dest, overwrite: true);
            return dest;
        }
        catch (Exception error)
        {
            Toast(Strings.F($"Could not load wallpaper image: {error.Message}"), ToastKind.Error);
            return null;
        }
    }

    private readonly Dictionary<string, BitmapImage> _wallpaperBitmaps = new(StringComparer.OrdinalIgnoreCase);
    private Image? _wallpaperImg;
    private Border? _wallpaperDimBorder;
    private CanvasControl? _wallpaperDoodles;
    private Border? _previewDimBorder;
    private (Color? Light, bool Doodles, string ImagePath, int Dim, ElementTheme Theme)? _wallpaperState;

    private BitmapImage? GetCachedWallpaper(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }
        if (_wallpaperBitmaps.TryGetValue(path, out BitmapImage? cached))
        {
            return cached;
        }
        if (_wallpaperBitmaps.Count >= 12)
        {
            _wallpaperBitmaps.Clear();
        }
        var bitmap = new BitmapImage(new Uri(path))
        {
            CreateOptions = BitmapCreateOptions.None,
        };
        _wallpaperBitmaps[path] = bitmap;
        return bitmap;
    }

    private void DeleteManagedWallpaper(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }
        // A chat's theme made from the default one shares its picture: the
        // file stays while another theme still shows it (the caller drops
        // one of them).
        int uses = (Same(_settings.WallpaperImage, path) ? 1 : 0)
            + _settings.ChatThemes.Values.Count(theme => Same(theme.WallpaperImage, path));
        if (uses > 1)
        {
            return;
        }
        _wallpaperBitmaps.Remove(path);
        try
        {
            string full = Path.GetFullPath(path);
            string dir = Path.GetFullPath(WallpapersDir);
            if (full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            {
                File.Delete(full);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup of replaced wallpaper copies.
        }
    }

    private Border WallpaperSwatch(string imagePath, Color? color, double size)
    {
        if (GetCachedWallpaper(imagePath) is BitmapImage bitmap)
        {
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.UniformToFill },
            };
        }
        return Dot(color, size, round: false, wallpaper: true);
    }

    /// <summary>Compact WinUI card for choosing, previewing, dimming, or removing a custom photo wallpaper.</summary>
    private Border BuildCustomWallpaperCard(
        string imagePath,
        int dim,
        Thickness margin,
        Func<Task> onPick,
        Action? onRemove,
        Action<int> onDimChanged)
    {
        BitmapImage? preview = GetCachedWallpaper(imagePath);
        bool hasImage = preview is not null;

        var content = new StackPanel { Spacing = 10 };
        if (!hasImage)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(8),
                Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
                Child = new FontIcon { Glyph = "\uEB9F", FontSize = 18 },
            });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = Strings.T("Custom photo wallpaper"),
                Style = Res<Style>("BodyStrongTextBlockStyle"),
            });
            text.Children.Add(new TextBlock
            {
                Text = Strings.T("Choose an image from your PC"),
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var chevron = new FontIcon
            {
                Glyph = "\uE76C",
                FontSize = 12,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(chevron, 2);
            row.Children.Add(chevron);

            var card = new Border
            {
                Margin = margin,
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = row,
            };
            Cursors.Clickable(card);
            card.Tapped += (_, _) => _ = onPick();
            return card;
        }

        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var thumb = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Background = new ImageBrush { ImageSource = preview, Stretch = Stretch.UniformToFill },
        };
        top.Children.Add(thumb);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        info.Children.Add(new TextBlock
        {
            Text = Strings.T("Custom photo wallpaper"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var dimCaption = new TextBlock
        {
            Text = Strings.F($"Dimming: {Math.Clamp(dim, 0, 70)}%"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        info.Children.Add(dimCaption);
        Grid.SetColumn(info, 1);
        top.Children.Add(info);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var changeBtn = new Button
        {
            Content = Strings.T("Change"),
            Padding = new Thickness(10, 5, 10, 6),
            FontSize = 12,
        };
        changeBtn.Click += (_, _) => _ = onPick();
        btns.Children.Add(changeBtn);
        if (onRemove is not null)
        {
            Button removeBtn = IconButton("\uE74D", Strings.T("Remove image"), onRemove, 14);
            removeBtn.Width = 32;
            removeBtn.Height = 32;
            removeBtn.Padding = new Thickness(0);
            btns.Children.Add(removeBtn);
        }
        Grid.SetColumn(btns, 2);
        top.Children.Add(btns);
        content.Children.Add(top);

        var dimSlider = new Slider
        {
            Minimum = 0,
            Maximum = 70,
            StepFrequency = 5,
            Value = Math.Clamp(dim, 0, 70),
            Margin = new Thickness(0, -2, 0, -6),
        };
        dimSlider.ValueChanged += (_, args) =>
        {
            int next = (int)Math.Round(args.NewValue);
            dimCaption.Text = Strings.F($"Dimming: {next}%");
            onDimChanged(next);
        };
        content.Children.Add(dimSlider);

        return new Border
        {
            Margin = margin,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = content,
        };
    }

    /// <summary>A chat's own theme (from its info or its menus): WhatsApp's
    /// themes, its bubble's colour, its wallpaper (a picture or a colour),
    /// the doodles, and back to the default theme.</summary>
    private void ShowChatThemePage(string chat) => ShowDetailsPage(Strings.T("Chat theme"), body => BuildChatThemeBody(chat, body));

    /// <summary>The page made again where it stands, scrolled where it was,
    /// after a choice that changes more than the picker shows.</summary>
    private void RefreshChatThemePage(string chat)
    {
        if (!_detailsPageOpen || _detailsTitle.Text != Strings.T("Chat theme"))
        {
            return;
        }
        double offset = _detailsScroll.VerticalOffset;
        _detailsBody.Children.Clear();
        BuildChatThemeBody(chat, _detailsBody);
        DispatcherQueue.TryEnqueue(() => _detailsScroll.ChangeView(null, offset, null, true));
    }

    /// <summary>The chat's own theme, made from the default one the first
    /// time something of it is changed.</summary>
    private ChatThemeOverride ChatThemeEntry(string chat, out bool made)
    {
        made = !_settings.ChatThemes.TryGetValue(chat, out ChatThemeOverride? entry);
        if (entry is null)
        {
            entry = new ChatThemeOverride
            {
                Bubble = _settings.ChatBubble,
                Wallpaper = _settings.Wallpaper,
                WallpaperImage = _settings.WallpaperImage,
                WallpaperDim = _settings.WallpaperDim,
                Doodles = _settings.Doodles,
            };
            _settings.ChatThemes[chat] = entry;
        }
        return entry;
    }

    private void BuildChatThemeBody(string chat, StackPanel body)
    {
        bool hasCustom = _settings.ChatThemes.TryGetValue(chat, out ChatThemeOverride? custom);
        string curBubble = hasCustom ? custom!.Bubble : _settings.ChatBubble;
        string curPaper = hasCustom ? custom!.Wallpaper : _settings.Wallpaper;
        string curImage = hasCustom ? custom!.WallpaperImage : _settings.WallpaperImage;
        int curDim = hasCustom ? custom!.WallpaperDim : _settings.WallpaperDim;
        bool curDoodles = hasCustom ? custom!.Doodles : _settings.Doodles;
        bool hasChatImage = hasCustom && custom!.WallpaperImage.Length > 0 && File.Exists(custom.WallpaperImage);
        bool showsImage = curImage.Length > 0 && File.Exists(curImage);

        body.Children.Add(Hint(hasCustom
            ? Strings.T("Custom theme for this chat.")
            : Strings.T("Using your default chat theme.")));

        var grid = new VariableSizedWrapGrid
        {
            Orientation = Orientation.Horizontal,
            MaximumRowsOrColumns = 3,
            ItemWidth = 104,
            ItemHeight = 96,
        };
        foreach (var theme in ChatThemes)
        {
            string bHex = theme.Bubble is uint b ? HexText(b) : "";
            string pHex = theme.Wallpaper is uint p ? HexText(p) : "";
            bool selected = hasCustom && !hasChatImage && curBubble == bHex && curPaper == pHex;
            Color paperCol = theme.Wallpaper is uint wp ? Paper(Hex(wp)) : (Theme.Current == ElementTheme.Light ? Hex(0xF3F3F3) : Hex(0x202020));
            Color bubbleCol = theme.Bubble is uint bb ? Hex(bb) : (Theme.Current == ElementTheme.Light ? Hex(0xD9FDD3) : Hex(0x005C4B));

            var preview = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(8) };
            preview.Children.Add(new Border
            {
                Height = 14,
                Width = 44,
                CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            });
            preview.Children.Add(new Border
            {
                Height = 14,
                Width = 52,
                CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(bubbleCol),
            });
            preview.Children.Add(new TextBlock
            {
                Text = theme.Name,
                Style = Res<Style>("CaptionTextBlockStyle"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var tile = new Border
            {
                Margin = new Thickness(4),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(paperCol),
                BorderBrush = selected ? Res<Brush>("AccentFillColorDefaultBrush") : Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(selected ? 2 : 1),
                Child = preview,
            };
            Cursors.Clickable(tile);
            Lift(tile);
            ToolTipService.SetToolTip(tile, theme.Name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, theme.Name);
            var picked = theme;
            tile.Tapped += (_, _) =>
            {
                if (_settings.ChatThemes.TryGetValue(chat, out ChatThemeOverride? old))
                {
                    DeleteManagedWallpaper(old.WallpaperImage);
                }
                _settings.ChatThemes[chat] = new ChatThemeOverride
                {
                    Bubble = picked.Bubble is uint bu ? HexText(bu) : "",
                    Wallpaper = picked.Wallpaper is uint pu ? HexText(pu) : "",
                    Doodles = picked.Doodles,
                };
                _settings.Save();
                ApplyChatTheme();
                RefreshChatThemePage(chat);
            };
            grid.Children.Add(tile);
        }
        body.Children.Add(grid);

        // The bubble's colour.
        body.Children.Add(PageHeading(Strings.T("Chat color")));
        body.Children.Add(ColourPicker(curBubble, "chat-bubble", BubbleOptions(), BubbleGroups, key =>
        {
            ChatThemeOverride entry = ChatThemeEntry(chat, out bool made);
            entry.Bubble = key;
            _settings.Save();
            ApplyChatTheme();
            // Its first change: the page says the chat has its own theme now.
            if (made)
            {
                RefreshChatThemePage(chat);
            }
        }));

        // The wallpaper: a picture, or a colour.
        body.Children.Add(PageHeading(Strings.T("Wallpaper")));
        body.Children.Add(BuildCustomWallpaperCard(
            imagePath: showsImage ? curImage : "",
            dim: curDim,
            margin: new Thickness(0, 4, 0, 4),
            onPick: async () =>
            {
                if (await PickWallpaperImageAsync(chat) is not string copied)
                {
                    return;
                }
                ChatThemeOverride entry = ChatThemeEntry(chat, out _);
                DeleteManagedWallpaper(entry.WallpaperImage);
                entry.WallpaperImage = copied;
                if (entry.WallpaperDim == 0 && Theme.Current == ElementTheme.Dark)
                {
                    entry.WallpaperDim = 25;
                }
                _settings.Save();
                ApplyChatTheme();
                RefreshChatThemePage(chat);
            },
            onRemove: hasChatImage ? () =>
            {
                if (_settings.ChatThemes.TryGetValue(chat, out ChatThemeOverride? entry))
                {
                    DeleteManagedWallpaper(entry.WallpaperImage);
                    entry.WallpaperImage = "";
                    entry.WallpaperDim = 0;
                    _settings.Save();
                    ApplyChatTheme();
                    RefreshChatThemePage(chat);
                }
            } : null,
            onDimChanged: dim =>
            {
                ChatThemeOverride entry = ChatThemeEntry(chat, out _);
                if (entry.WallpaperDim == dim)
                {
                    return;
                }
                entry.WallpaperDim = dim;
                _settings.Save();
                UpdateWallpaperDimLive(forChat: _open?.Id == chat, dim);
            }));
        body.Children.Add(ColourPicker(showsImage ? "image" : curPaper, "chat-paper",
            [new ColourOption("", Strings.T("No wallpaper"), Strings.T("The window's own background"), null)],
            [new ColourGroup("", WallpaperColors)],
            key =>
            {
                ChatThemeOverride entry = ChatThemeEntry(chat, out bool made);
                bool hadImage = entry.WallpaperImage.Length > 0;
                DeleteManagedWallpaper(entry.WallpaperImage);
                entry.WallpaperImage = "";
                entry.WallpaperDim = 0;
                entry.Wallpaper = key;
                _settings.Save();
                ApplyChatTheme();
                if (made || hadImage)
                {
                    RefreshChatThemePage(chat);
                }
            },
            shown: Paper,
            customHint: Strings.T("Dark mode shows light colors as a deep shade of them.")));

        var doodles = new ToggleSwitch
        {
            Header = Strings.T("WhatsApp doodles"),
            IsOn = curDoodles,
            OnContent = Strings.T("On"),
            OffContent = Strings.T("Off"),
            Margin = new Thickness(0, 8, 0, 0),
        };
        doodles.Toggled += (_, _) =>
        {
            ChatThemeOverride entry = ChatThemeEntry(chat, out bool made);
            entry.Doodles = doodles.IsOn;
            _settings.Save();
            ApplyChatTheme();
            if (made)
            {
                RefreshChatThemePage(chat);
            }
        };
        body.Children.Add(doodles);

        if (hasCustom)
        {
            var reset = new Button
            {
                Content = Strings.T("Reset to default theme"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0),
            };
            reset.Click += (_, _) =>
            {
                if (_settings.ChatThemes.Remove(chat, out ChatThemeOverride? old))
                {
                    DeleteManagedWallpaper(old.WallpaperImage);
                }
                _settings.Save();
                ApplyChatTheme();
                RefreshChatThemePage(chat);
            };
            body.Children.Add(reset);
        }
    }

    /// <summary>The wallpaper, the doodles over it and the bubbles' colours,
    /// for the theme on screen, in the open chat and in the preview.</summary>
    private void ApplyChatTheme()
    {
        (Color? bubble, _, _, _, _) = EffectiveThemeFor(_open?.Id);
        MessageItem.CustomBubble = bubble;
        ApplyChatAccent();
        foreach (MessageItem message in Messages)
        {
            message.ThemeChanged();
        }
        if (_wallpaper is not null)
        {
            PaintWallpaper(_wallpaper);
        }
        if (ShowsThemePreview)
        {
            UpdateSettingsSide();
        }
    }

    private static SolidColorBrush DimBrush(int dim)
    {
        byte alpha = (byte)Math.Clamp((int)Math.Round(dim * 2.55), 0, 220);
        return new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
    }

    /// <summary>Updates the dim overlay opacity in-place while dragging the slider so neither
    /// the chat nor the settings preview flickers or redraws doodles.</summary>
    private void UpdateWallpaperDimLive(bool forChat, int dim)
    {
        if (forChat && _wallpaperDimBorder is not null)
        {
            _wallpaperDimBorder.Background = DimBrush(dim);
            _wallpaperDimBorder.Visibility = dim > 0 && _wallpaperImg?.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (_wallpaperState is { } prev)
            {
                _wallpaperState = prev with { Dim = dim };
            }
        }
        if (ShowsThemePreview && _previewDimBorder is not null)
        {
            _previewDimBorder.Background = DimBrush(dim);
            _previewDimBorder.Visibility = dim > 0 && _previewPicturePath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>The open chat's wallpaper (the preview paints its own).</summary>
    private void PaintWallpaper(Grid layer)
    {
        (_, Color? light, bool doodles, string imagePath, int dim) = EffectiveThemeFor(_open?.Id);
        BitmapImage? bitmap = GetCachedWallpaper(imagePath);
        string activePath = bitmap is not null ? imagePath : "";

        // Chat wallpaper: reuse persistent layers and skip no-op repaints so
        // jumping between chats never blanks or flashes the background.
        var nextState = (light, doodles, activePath, dim, Theme.Current);
        bool doodlesPresent = _wallpaperDoodles is not null && layer.Children.Contains(_wallpaperDoodles);
        if (_wallpaperState == nextState && (!doodles || doodlesPresent))
        {
            return;
        }

        layer.Background = light is Color color ? new SolidColorBrush(Paper(color)) : null;
        ChatPaper.Set(bitmap is null && light is Color plain ? Paper(plain) : null);

        if (_wallpaperImg is null || !layer.Children.Contains(_wallpaperImg))
        {
            _wallpaperImg = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            layer.Children.Insert(0, _wallpaperImg);
        }
        if (_wallpaperDimBorder is null || !layer.Children.Contains(_wallpaperDimBorder))
        {
            _wallpaperDimBorder = new Border
            {
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            layer.Children.Insert(1, _wallpaperDimBorder);
        }

        if (bitmap is not null)
        {
            if (!ReferenceEquals(_wallpaperImg.Source, bitmap))
            {
                _wallpaperImg.Source = bitmap;
            }
            _wallpaperImg.Visibility = Visibility.Visible;
            _wallpaperDimBorder.Background = DimBrush(dim);
            _wallpaperDimBorder.Visibility = dim > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            _wallpaperImg.Visibility = Visibility.Collapsed;
            _wallpaperImg.Source = null;
            _wallpaperDimBorder.Visibility = Visibility.Collapsed;
        }

        bool needNewDoodles = doodles && (!doodlesPresent
            || _wallpaperState is not { } prev
            || !prev.Doodles
            || prev.Light != light
            || prev.Theme != Theme.Current);
        if (!doodles && _wallpaperDoodles is not null)
        {
            _wallpaperDoodles.RemoveFromVisualTree();
            layer.Children.Remove(_wallpaperDoodles);
            _wallpaperDoodles = null;
        }
        else if (needNewDoodles)
        {
            if (_wallpaperDoodles is not null)
            {
                _wallpaperDoodles.RemoveFromVisualTree();
                layer.Children.Remove(_wallpaperDoodles);
            }
            _wallpaperDoodles = Doodles(Ink(light), 1);
            layer.Children.Add(_wallpaperDoodles);
        }
        _wallpaperState = nextState;
    }

    /// <summary>The wallpaper doodle tile (Lucide icons; Assets\Wallpaper\LICENSE.txt).</summary>
    private static string? _doodleSvg;

    private static string DoodleSvg => _doodleSvg ??= File.ReadAllText(AssetPath(Path.Combine("Wallpaper", "doodles.svg")));

    /// <summary>The tile's size, in the window's pixels at scale 1.</summary>
    private const float TileWidth = 374, TileHeight = 666;

    /// <summary>The doodles over a wallpaper: a tile of line drawings in the
    /// ink's colour, repeated across; <paramref name="scale"/> shrinks them
    /// for a small preview.</summary>
    private static CanvasControl Doodles(Color ink, float scale)
    {
        var canvas = new CanvasControl { IsHitTestVisible = false, ClearColor = Microsoft.UI.Colors.Transparent };
        canvas.Draw += (sender, args) =>
        {
            if (DoodleTile(sender, ink, scale) is not Microsoft.Graphics.Canvas.CanvasRenderTarget tile)
            {
                // No drawings: the plain colour stays.
                return;
            }
            float width = TileWidth * scale, height = TileHeight * scale;
            float opacity = ink.A / 255f;
            for (float y = 0; y < sender.ActualHeight; y += height)
            {
                for (float x = 0; x < sender.ActualWidth; x += width)
                {
                    args.DrawingSession.DrawImage(tile, x, y, tile.Bounds, opacity);
                }
            }
        };
        return canvas;
    }

    /// <summary>The doodle tiles drawn, by ink, size and screen density, on
    /// the graphics device every canvas shares: each drawn from the SVG once,
    /// not by every canvas that shows it (the theme page has seven, and each
    /// read and drew 48 KB of SVG on the window's thread as the page came in,
    /// holding it up).</summary>
    private static readonly Dictionary<(byte R, byte G, byte B, float Scale, float Dpi), Microsoft.Graphics.Canvas.CanvasRenderTarget> DoodleTiles = new();
    private static Microsoft.Graphics.Canvas.CanvasDevice? _doodleDevice;

    private static Microsoft.Graphics.Canvas.CanvasRenderTarget? DoodleTile(CanvasControl canvas, Color ink, float scale)
    {
        if (!ReferenceEquals(_doodleDevice, canvas.Device) || DoodleTiles.Count >= 24)
        {
            // A new device (the old one lost), or many inks seen: drawn afresh.
            foreach (Microsoft.Graphics.Canvas.CanvasRenderTarget old in DoodleTiles.Values)
            {
                old.Dispose();
            }
            DoodleTiles.Clear();
            _doodleDevice = canvas.Device;
        }
        var key = (ink.R, ink.G, ink.B, scale, canvas.Dpi);
        if (DoodleTiles.TryGetValue(key, out Microsoft.Graphics.Canvas.CanvasRenderTarget? known))
        {
            return known;
        }
        try
        {
            string svgText = DoodleSvg.Replace("currentColor", $"#{ink.R:X2}{ink.G:X2}{ink.B:X2}");
            using var svg = Microsoft.Graphics.Canvas.Svg.CanvasSvgDocument.LoadFromXml(canvas, svgText);
            var tile = new Microsoft.Graphics.Canvas.CanvasRenderTarget(canvas, TileWidth * scale, TileHeight * scale);
            using (var drawing = tile.CreateDrawingSession())
            {
                drawing.Clear(Microsoft.UI.Colors.Transparent);
                drawing.Transform = Matrix3x2.CreateScale(scale);
                drawing.DrawSvg(svg, new Windows.Foundation.Size(TileWidth, TileHeight));
            }
            DoodleTiles[key] = tile;
            return tile;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // --- the box we type in -----------------------------------------------------

    private void ApplyComposerSettings() => ReconfigureSpellCheck();

    /// <summary>WhatsApp's text emoji: ":)" and a space becomes "🙂 ".</summary>
    private static readonly (string Text, string Emoji)[] TextEmoji =
    [
        (":-)", "\U0001F642"), (":)", "\U0001F642"), (":-(", "\U0001F641"), (":(", "\U0001F641"),
        (":-D", "\U0001F600"), (":D", "\U0001F600"), (";-)", "\U0001F609"), (";)", "\U0001F609"),
        (":-P", "\U0001F61B"), (":P", "\U0001F61B"), (":p", "\U0001F61B"), (":-O", "\U0001F62E"), (":O", "\U0001F62E"),
        (":o", "\U0001F62E"), (":'(", "\U0001F622"), (":*", "\U0001F618"), ("<3", "❤️"), ("</3", "\U0001F494"),
        ("(y)", "\U0001F44D"), ("(n)", "\U0001F44E"), (":|", "\U0001F610"), ("B-)", "\U0001F60E"), ("^_^", "\U0001F60A"),
        ("-_-", "\U0001F611"), (":/", "\U0001F615"), ("xD", "\U0001F606"), ("XD", "\U0001F606"),
    ];

    private bool _replacingEmoji;
    /// <summary>Last auto-replaced emoticon (e.g. ":D" -> "😀 ") so an immediate
    /// Backspace reverts it to plain text, as WhatsApp Desktop does.</summary>
    private (int Start, string Emoji, string Original)? _lastAutoEmoji;
    /// <summary>Reverted emoticon at its offset so re-typing Space right after it
    /// won't convert it back into an emoji again.</summary>
    private (int Start, string Original)? _suppressedAutoEmoji;

    private void ReplaceWithEmoji()
    {
        if (_replacingEmoji)
        {
            return;
        }
        string text = Composer.Text;
        int caret = Composer.SelectionStart;
        if (_lastAutoEmoji is (int prevStart, string prevEmoji, _))
        {
            int prevEnd = prevStart + prevEmoji.Length + 1;
            if (caret != prevEnd || text.Length < prevEnd
                || string.CompareOrdinal(text, prevStart, prevEmoji, 0, prevEmoji.Length) != 0
                || text[prevStart + prevEmoji.Length] != ' ')
            {
                _lastAutoEmoji = null;
            }
        }
        if (_suppressedAutoEmoji is (int supStart, string supOrig)
            && (text.Length < supStart + supOrig.Length
                || string.CompareOrdinal(text, supStart, supOrig, 0, supOrig.Length) != 0))
        {
            _suppressedAutoEmoji = null;
        }
        if (!_settings.ReplaceWithEmoji)
        {
            return;
        }
        // Only just after a space is typed, so ":D" doesn't eat ":Data".
        if (caret < 3 || caret > text.Length || text[caret - 1] != ' ')
        {
            return;
        }
        foreach ((string sequence, string emoji) in TextEmoji)
        {
            int start = caret - 1 - sequence.Length;
            if (start < 0 || string.CompareOrdinal(text, start, sequence, 0, sequence.Length) != 0)
            {
                continue;
            }
            if (_suppressedAutoEmoji is (int sStart, string sOrig) && sStart == start && sOrig == sequence)
            {
                return;
            }
            // A word of its own: at the start, or after a space or a line.
            if (start > 0 && !char.IsWhiteSpace(text[start - 1]))
            {
                continue;
            }
            // "https://" isn't ":/".
            if (sequence == ":/" && start > 0 && char.IsLetter(text[start - 1]))
            {
                continue;
            }
            string preferred = PreferredEmoji(emoji);
            _replacingEmoji = true;
            Composer.Text = text[..start] + preferred + text[(caret - 1)..];
            Composer.SelectionStart = start + preferred.Length + 1;
            _lastAutoEmoji = (start, preferred, sequence);
            _replacingEmoji = false;
            return;
        }
    }

    /// <summary>Reverts the just-converted emoticon (e.g. "😀 " -> ":D ") when
    /// Backspace is pressed immediately after auto-replacement.</summary>
    private bool UndoAutoEmoji()
    {
        if (_lastAutoEmoji is not (int start, string emoji, string original) || Composer.SelectionLength != 0)
        {
            return false;
        }
        bool modified = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)
            || Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)
            || Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (modified)
        {
            return false;
        }
        string text = Composer.Text;
        int expectedCaret = start + emoji.Length + 1;
        if (Composer.SelectionStart != expectedCaret
            || text.Length < expectedCaret
            || string.CompareOrdinal(text, start, emoji, 0, emoji.Length) != 0
            || text[start + emoji.Length] != ' ')
        {
            _lastAutoEmoji = null;
            return false;
        }
        _lastAutoEmoji = null;
        _suppressedAutoEmoji = (start, original);
        _replacingEmoji = true;
        Composer.Text = text[..start] + original + text[(start + emoji.Length)..];
        Composer.SelectionStart = start + original.Length + 1;
        _replacingEmoji = false;
        return true;
    }

    /// <summary>Enter sends (Shift+Enter a new line), or, with Enter is
    /// send off, makes a new line and Ctrl+Enter sends.</summary>
    private void Composer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // The ":" or "@" list open: arrows, Enter, Tab and Escape are its.
        if (EmojiSuggestionKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Back && UndoAutoEmoji())
        {
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Enter)
        {
            bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            bool control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (control || (_settings.EnterSends && !shift))
            {
                e.Handled = true;
                SendComposer();
            }
        }
        else if (e.Key == VirtualKey.Up && Composer.Text.Length == 0 && _editing is null && _open is not null)
        {
            for (int index = Messages.Count - 1; index >= 0; index--)
            {
                if (Messages[index].CanEdit)
                {
                    e.Handled = true;
                    StartEdit(Messages[index]);
                    break;
                }
            }
        }
        else if (e.Key == VirtualKey.Escape && (_replyTo is not null || _editing is not null))
        {
            e.Handled = true;
            CancelReply();
        }
        else
        {
            bool control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            bool alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!control || alt)
            {
                return;
            }
            bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            string? marker = (e.Key, shift) switch
            {
                (VirtualKey.B, false) => "*",
                (VirtualKey.I, false) => "_",
                (VirtualKey.X, true) => "~",
                (VirtualKey.M, true) => "`",
                _ => null,
            };
            if (marker is not null)
            {
                e.Handled = true;
                WrapComposerSelection(marker);
            }
        }
    }

    /// <summary>Wraps (or unwraps, if already wrapped) the composer's selected
    /// text with a WhatsApp formatting marker (*, _, ~, `).</summary>
    private void WrapComposerSelection(string marker)
    {
        string text = Composer.Text ?? "";
        int start = Math.Clamp(Composer.SelectionStart, 0, text.Length);
        int length = Math.Clamp(Composer.SelectionLength, 0, text.Length - start);
        int m = marker.Length;

        if (length == 0)
        {
            Composer.Text = text[..start] + marker + marker + text[start..];
            Composer.SelectionStart = start + m;
            Composer.SelectionLength = 0;
            return;
        }

        string selected = text.Substring(start, length);
        // Unwrap if the marker sits immediately around the selection.
        if (start >= m && start + length + m <= text.Length
            && string.CompareOrdinal(text, start - m, marker, 0, m) == 0
            && string.CompareOrdinal(text, start + length, marker, 0, m) == 0)
        {
            Composer.Text = text[..(start - m)] + selected + text[(start + length + m)..];
            Composer.SelectionStart = start - m;
            Composer.SelectionLength = length;
            return;
        }
        // Unwrap if the user selected including the surrounding markers.
        if (length >= m * 2
            && selected.StartsWith(marker, StringComparison.Ordinal)
            && selected.EndsWith(marker, StringComparison.Ordinal))
        {
            string inner = selected.Substring(m, length - m * 2);
            Composer.Text = text[..start] + inner + text[(start + length)..];
            Composer.SelectionStart = start;
            Composer.SelectionLength = inner.Length;
            return;
        }

        Composer.Text = text[..start] + marker + selected + marker + text[(start + length)..];
        Composer.SelectionStart = start + m;
        Composer.SelectionLength = length;
    }
}
