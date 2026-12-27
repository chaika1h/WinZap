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
/// Settings' Chats page (typing, photos and files, the GIF search's key), and
/// what it and the chat themes change: the chat's wallpaper and doodles, our
/// bubbles' colour, the box we type in.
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
        (0x741B31, "Maroon"), (0xFCCBD9, "Pink"), (0x333333, "Charcoal"), (0xDADBDB, "Light gray"),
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
        (0xF0F2EE, "Light gray"), (0xF3E9F7, "Lilac"), (0xE6F4F1, "Seafoam"), (0xF7F7F7, "Silver"),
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

    private sealed record ChatLook(string Name, uint? Bubble, uint? Wallpaper, bool Doodles);

    /// <summary>WhatsApp's themes: a bubble and a wallpaper (with or without
    /// doodles) together. The first is WhatsApp's own look, its colours for
    /// each theme (green bubbles, deep green on dark).</summary>
    private static readonly ChatLook[] ChatThemes =
    [
        new(Strings.T("Default"), null, null, false),
        new(Strings.T("Classic"), 0xD9FDD3, 0xF5F1EB, true),
        new(Strings.T("Blue"), 0x2E90FF, 0xFFFFFF, false),
        new(Strings.T("Charcoal"), 0x333333, 0xFFFFFF, false),
        new(Strings.T("Sky"), 0x009DE2, 0xFFFFFF, false),
        new(Strings.T("Iris"), 0x5E47DE, 0xFFFFFF, false),
        new(Strings.T("Green"), 0x1DAA61, 0xF5F1EB, true),
        new(Strings.T("Violet"), 0x5E47DE, 0xFDEEF3, true),
        new(Strings.T("Orchid"), 0xC15BDE, 0xFEEDE6, true),
        new(Strings.T("Coral"), 0xE76E55, 0xFEF4E6, true),
        new(Strings.T("Teal"), 0x008069, 0xF1F3EE, true),
        new(Strings.T("Ocean"), 0x2D6AE8, 0xE8F0FB, true),
        new(Strings.T("Navy"), 0x0B4A7A, 0xEAF1F7, true),
        new(Strings.T("Forest"), 0x3D513A, 0xF0F2EE, true),
        new(Strings.T("Maroon"), 0x741B31, 0xFDEEF3, true),
        new(Strings.T("Brown"), 0x9D6A46, 0xEDE4DA, true),
        new(Strings.T("Mint"), 0x00A884, 0xE6F4F1, true),
        new(Strings.T("Olive"), 0x6EA42F, 0xFFF8D6, true),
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

    // --- Settings' Chats page ---------------------------------------------------

    private void BuildChatsPage(SettingsPage page)
    {
        page.Card("typing",
            page.Switch("enter", () => _settings.EnterSends, on => _settings.EnterSends = on),
            page.Switch("emoji", () => _settings.ReplaceWithEmoji, on => _settings.ReplaceWithEmoji = on),
            page.Switch("spelling", () => _settings.SpellCheck, on =>
            {
                _settings.SpellCheck = on;
                ReconfigureSpellCheck();
            }),
            SpellLanguagesRow(page),
            page.Opens("quick", QuickRepliesList(page), value: () => _settings.QuickReplies.Count > 0 ? _settings.QuickReplies.Count.ToString() : ""));
        page.Card("files",
            page.Segments("quality", new[] { Strings.T("Standard"), "HD" }, () => _settings.HdPhotos ? 1 : 0, which => _settings.HdPhotos = which == 1,
                under: () => _settings.HdPhotos ? Strings.T("Sharper, up to 6 times as large.") : Strings.T("Sends fast and takes up little space.")),
            page.Chips("download",
                (Strings.T("Photos"), () => _settings.AutoDownloadPhotos, on => _settings.AutoDownloadPhotos = on),
                (Strings.T("Audio"), () => _settings.AutoDownloadAudio, on => _settings.AutoDownloadAudio = on),
                (Strings.T("Videos"), () => _settings.AutoDownloadVideos, on =>
                {
                    _settings.AutoDownloadVideos = on;
                    GifPlayer.AutoDownloadEnabled = on;
                }),
                (Strings.T("Documents"), () => _settings.AutoDownloadDocuments, on => _settings.AutoDownloadDocuments = on)));
        FrameworkElement key = GiphyKeyBox(page);
        page.Card("gif", key);
        page.Place("giphy", key);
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
        // Colours that are others in dark.
        Theme.Changed += () =>
        {
            SettingsChanged();
            _chatThemePage?.Ask();
        };
        // The app's colour as set, before the window first shows.
        ApplyAppColour();
        // The Windows accent changed: the app, bubbles and chats in it
        // follow, and the colour pages show it.
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            ApplyAppColour();
            ApplyChatTheme();
            SettingsChanged();
            _chatThemePage?.Ask();
        });
        ApplyChatTheme();
        ReconfigureSpellCheck();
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
        WithoutFrame(Composer);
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
            Toast(Strings.F($"Couldn't load the wallpaper: {error.Message}"), ToastKind.Error);
            return null;
        }
    }

    private readonly Dictionary<string, BitmapImage> _wallpaperBitmaps = new(StringComparer.OrdinalIgnoreCase);
    private Image? _wallpaperImg;
    private Border? _wallpaperDimBorder;
    private CanvasControl? _wallpaperDoodles;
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
        RepaintThread();
        if (_wallpaper is not null)
        {
            PaintWallpaper(_wallpaper);
        }
    }

    private static SolidColorBrush DimBrush(int dim)
    {
        byte alpha = (byte)Math.Clamp((int)Math.Round(dim * 2.55), 0, 220);
        return new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
    }

    /// <summary>Updates the dim overlay opacity in-place while dragging the slider so the
    /// chat doesn't flicker or draw its doodles again.</summary>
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

    /// <summary>The doodles and wallpaper pictures let go of while nobody
    /// looks, drawn again when the window comes back (PaintWallpaper,
    /// PaintPreview): their surfaces are as big as the chat, and the graphics
    /// device they are drawn on, WinZap's own beside WinUI's, lasts as long
    /// as anything of it is held.</summary>
    private void ReleaseDoodles()
    {
        if (_wallpaper is not null)
        {
            ReleaseCanvases(_wallpaper);
        }
        _wallpaperDoodles = null;
        if (_wallpaperImg is not null)
        {
            _wallpaperImg.Source = null;
            _wallpaperImg.Visibility = Visibility.Collapsed;
        }
        _wallpaperBitmaps.Clear();
        _wallpaperState = null;
        ReleasePreviewDoodles();
        foreach (Microsoft.Graphics.Canvas.CanvasRenderTarget tile in DoodleTiles.Values)
        {
            tile.Dispose();
        }
        DoodleTiles.Clear();
        try
        {
            _doodleDevice?.Trim();
        }
        catch (Exception)
        {
            // The device was lost: nothing is kept by it.
        }
        _doodleDevice = null;
    }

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
