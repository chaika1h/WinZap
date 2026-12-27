using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Settings' Appearance page: light or dark, WinZap's colour, and what chats
/// look like (a theme, or its parts one by one), under a small chat that shows
/// each change as it is made. A chat's own theme, on its page beside the chat,
/// is made of the same pieces.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The preview is as high as this, less in a low window.</summary>
    private const double PreviewHigh = 188, PreviewLow = 128;

    private void BuildLookPage(SettingsPage page)
    {
        page.Stays = LookPreview(page);

        // Its card is called what its one setting is.
        page.Place("theme", page.Card("theme", WindowThemes(page)));

        TextBlock said = SettingsPage.Foot("");
        page.Follow(() => said.Text = _settings.AppColour switch
        {
            AppColourAccent => Strings.T("Changes with the color you choose in Windows."),
            AppColourChat => Strings.T("Follows the color of your bubble."),
            _ => Strings.T("Buttons, switches and selections have it. A chat with a theme of its own keeps its own color."),
        });
        StackPanel colours = ColourPalette(page,
            new NamedColour[]
            {
                new("", Strings.T("WinZap's green"), () => Accent.WhatsApp.Fill(Theme.Current)),
                new(AppColourAccent, Strings.T("Windows' color"), () => WindowsPalette().Fill(Theme.Current)),
                new(AppColourChat, Strings.T("From the chat theme"), () => (PaletteForBubble(_settings.ChatBubble) ?? Accent.WhatsApp).Fill(Theme.Current)),
            },
            BoldColours, SoftColours, () => _settings.AppColour, key =>
            {
                _settings.AppColour = key;
                ApplyAppColour(animate: true);
            });
        colours.Margin = new Thickness(16, 4, 16, 6);
        page.Place("colour", page.Card("colour", colours, said));

        FrameworkElement themes = ChatThemeTiles(page, across: 4, first: 8, IsChosen, SetChatTheme);
        page.Card("chattheme",
            themes,
            page.Opens("bubble", BubblePalette(page, () => _settings.ChatBubble, key =>
            {
                _settings.ChatBubble = key;
                ChatThemeShown();
            }), mark: NowDot(page, () => ChosenBubble, round: true)),
            page.Opens("paper", PaperChoices(page,
                () => new Papers(_settings.Wallpaper, _settings.WallpaperImage, _settings.WallpaperDim),
                paper =>
                {
                    if (paper.Picture != _settings.WallpaperImage)
                    {
                        DeleteManagedWallpaper(_settings.WallpaperImage);
                    }
                    (_settings.Wallpaper, _settings.WallpaperImage, _settings.WallpaperDim) = (paper.Colour, paper.Picture, paper.Dim);
                    ChatThemeShown();
                },
                dim =>
                {
                    _settings.WallpaperDim = dim;
                    _settings.Save();
                    UpdateWallpaperDimLive(forChat: _open is null || !_settings.ChatThemes.ContainsKey(_open.Id), dim);
                    PaintPreview(animate: false);
                }, "default"), mark: NowDot(page, () => ChosenPaper is Color light ? Paper(light) : null, round: false)),
            page.Switch("doodles", () => _settings.Doodles, on =>
            {
                _settings.Doodles = on;
                ChatThemeShown();
            }));
        page.Place("chattheme", themes);
    }

    // --- light, dark, or as Windows ----------------------------------------------------

    private Grid WindowThemes(SettingsPage page)
    {
        var row = new Grid { ColumnSpacing = 10, Margin = new Thickness(16, 4, 16, 8) };
        foreach ((string key, string name) in new[] { ("system", Strings.T("As Windows")), ("light", Strings.T("Light")), ("dark", Strings.T("Dark")) })
        {
            FrameworkElement picture;
            if (key == "system")
            {
                // Its right half in the dark.
                FrameworkElement dark = SmallWindow(dark: true);
                var half = new Grid { Children = { dark } };
                half.SizeChanged += (_, args) => half.Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(args.NewSize.Width / 2, 0, args.NewSize.Width / 2, args.NewSize.Height),
                };
                picture = new Grid { Children = { SmallWindow(dark: false), half } };
            }
            else
            {
                picture = SmallWindow(key == "dark");
            }
            Button tile = LookTile(page, name, picture, 74, () => (_settings.Theme is "light" or "dark" ? _settings.Theme : "system") == key, () =>
            {
                _settings.Theme = key;
                page.Changed();
                _ = SwitchThemeAsync(WantedTheme(), animate: true);
            });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(tile, row.Children.Count);
            row.Children.Add(tile);
        }
        return row;
    }

    /// <summary>WinZap's window drawn small, in one of the themes whatever is
    /// on: the list, and a few bubbles.</summary>
    private static Border SmallWindow(bool dark)
    {
        static SolidColorBrush Ink(uint rgb) => new(Hex(rgb));
        Border Bar(double from, double wide, double top, uint rgb) => new()
        {
            Height = 11,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(from, top, 0, 0),
            Width = wide,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Ink(rgb),
        };
        uint theirs = dark ? 0x3A3A3Au : 0xFFFFFFu, ours = dark ? 0x1F6B4Cu : 0xBDEBC9u;
        var chat = new Grid { Children = { Bar(10, 54, 16, theirs), Bar(56, 42, 33, ours), Bar(10, 36, 50, theirs) } };
        Grid.SetColumn(chat, 1);
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0x80, 0x80, 0x80)),
            Background = Ink(dark ? 0x272727u : 0xF3F3F3u),
            Child = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(28, GridUnitType.Star) },
                    new ColumnDefinition { Width = new GridLength(72, GridUnitType.Star) },
                },
                Children = { new Border { CornerRadius = new CornerRadius(5, 0, 0, 5), Background = Ink(dark ? 0x1C1C1Cu : 0xE6E6E6u) }, chat },
            },
        };
    }

    /// <summary>A small picture of how something looks, its name under it;
    /// ringed when it is the one.</summary>
    private static Button LookTile(SettingsPage page, string name, FrameworkElement picture, double high, Func<bool> chosen, Action choose)
    {
        picture.Height = high;
        TextBlock words = InfoPieces.Words(name, 12.5);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        words.Margin = new Thickness(4, 5, 4, 6);
        var ring = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(2),
            BorderBrush = Res<Brush>("AccentFillColorDefaultBrush"),
            IsHitTestVisible = false,
            Opacity = 0,
        };
        var inside = new StackPanel { Margin = new Thickness(5, 5, 5, 0), Children = { picture, words } };
        Button tile = InfoPieces.Quiet(new Grid { Children = { inside, ring } }, double.NaN, null, choose);
        tile.CornerRadius = new CornerRadius(9);
        tile.HorizontalAlignment = HorizontalAlignment.Stretch;
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        page.Follow(() =>
        {
            bool on = chosen();
            ring.Opacity = on ? 1 : 0;
            words.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            AutomationProperties.SetName(tile, on ? $"{name}, {Strings.T("Selected")}" : name);
        });
        // As it is from the start, not fading up as the page comes in.
        tile.Loaded += (_, _) => ring.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        return tile;
    }

    // --- the chat theme, and its parts ---------------------------------------------------

    /// <summary>The theme in use: its bubble and wallpaper. Not its doodles:
    /// those switch on and off by themselves, the theme staying chosen (as
    /// WhatsApp's), and choosing a theme brings its own.</summary>
    private bool IsChosen(ChatLook theme) =>
        _settings.WallpaperImage.Length == 0
        && _settings.ChatBubble == (theme.Bubble is uint bubble ? HexText(bubble) : "")
        && _settings.Wallpaper == (theme.Wallpaper is uint paper ? HexText(paper) : "");

    /// <summary>A theme chosen: its bubble, its wallpaper, and whether it has
    /// the pattern.</summary>
    private void SetChatTheme(ChatLook theme)
    {
        _settings.ChatBubble = theme.Bubble is uint bubble ? HexText(bubble) : "";
        _settings.Wallpaper = theme.Wallpaper is uint paper ? HexText(paper) : "";
        DeleteManagedWallpaper(_settings.WallpaperImage);
        _settings.WallpaperImage = "";
        _settings.WallpaperDim = 0;
        _settings.Doodles = theme.Doodles;
        ChatThemeShown();
    }

    /// <summary>The default chat theme changed: kept, and shown in the chat
    /// that has it.</summary>
    private void ChatThemeShown()
    {
        _settings.Save();
        ApplyChatTheme();
        FollowChatTheme();
    }

    /// <summary>The themes as small chats: the first few, and the rest when
    /// asked for (or when one of those is chosen).</summary>
    private FrameworkElement ChatThemeTiles(SettingsPage page, int across, int first,
        Func<ChatLook, bool> chosen, Action<ChatLook> choose)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 4, Margin = new Thickness(12, 4, 12, 4) };
        for (int column = 0; column < across; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        void Add(int index)
        {
            var theme = ChatThemes[index];
            Border theirs = Bar(HorizontalAlignment.Left, 12), ours = Bar(HorizontalAlignment.Right, 31);
            theirs.Background = MessageItem.IncomingBubbleBrush;
            theirs.BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush");
            theirs.BorderThickness = new Thickness(1);
            ours.Background = theme.Bubble is uint bubble ? new SolidColorBrush(Hex(bubble)) : MessageItem.WhatsAppOwnBrush;
            var paper = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0x80, 0x80, 0x80)),
                Child = new Grid { Children = { theirs, ours } },
            };
            // A wallpaper is another shade in dark.
            page.Follow(() => paper.Background = theme.Wallpaper is uint light ? new SolidColorBrush(Paper(Hex(light))) : Res<Brush>("LayerFillColorDefaultBrush"));
            Button tile = LookTile(page, theme.Name, paper, 58, () => chosen(theme), () =>
            {
                choose(theme);
                page.Changed();
            });
            while (grid.RowDefinitions.Count <= index / across)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            Grid.SetRow(tile, index / across);
            Grid.SetColumn(tile, index % across);
            grid.Children.Add(tile);
        }
        static Border Bar(HorizontalAlignment side, double top) => new()
        {
            Width = 46,
            Height = 13,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, top, 10, 0),
        };
        int shown = Array.FindIndex(ChatThemes, theme => chosen(theme)) >= first ? ChatThemes.Length : first;
        for (int index = 0; index < shown; index++)
        {
            Add(index);
        }
        var parts = new StackPanel { Children = { grid } };
        if (shown < ChatThemes.Length)
        {
            Button more = null!;
            more = SettingsPage.More(Strings.F($"{ChatThemes.Length - shown} more themes"), () =>
            {
                parts.Children.Remove(more);
                for (int index = shown; index < ChatThemes.Length; index++)
                {
                    Add(index);
                }
                Motion.FadeIn(grid.Children.Skip(shown).OfType<FrameworkElement>().ToList());
            });
            parts.Children.Add(more);
        }
        return parts;
    }

    /// <summary>The colour a part has now, at the end of its row.</summary>
    /// <param name="round">A bubble's; a wallpaper's is square.</param>
    private static Border NowDot(SettingsPage page, Func<Color?> now, bool round)
    {
        var dot = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(round ? 11 : 5),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("ControlStrokeColorDefaultBrush"),
        };
        page.Follow(() => dot.Background = now() is Color colour ? new SolidColorBrush(colour)
            : round ? MessageItem.WhatsAppOwnBrush : Res<Brush>("LayerFillColorDefaultBrush"));
        return dot;
    }

    private StackPanel BubblePalette(SettingsPage page, Func<string> now, Action<string> choose)
    {
        StackPanel palette = ColourPalette(page,
            new NamedColour[]
            {
                new("", Strings.T("Default"), () => ((SolidColorBrush)MessageItem.WhatsAppOwnBrush).Color),
                new(AccentBubble, Strings.T("Windows' color"), WindowsAccent),
            },
            BoldColours, SoftColours, now, choose);
        palette.Margin = new Thickness(16, 4, 16, 12);
        return palette;
    }

    /// <summary>What is behind the messages: a colour, or a picture and how
    /// much darker it is made.</summary>
    private readonly record struct Papers(string Colour, string Picture, int Dim)
    {
        public bool HasPicture => Picture.Length > 0 && File.Exists(Picture);
    }

    /// <param name="dimmed">Told of each step while it is made darker.</param>
    /// <param name="scope">Whose it is, for the name of the picture's copy.</param>
    private StackPanel PaperChoices(SettingsPage page, Func<Papers> now, Action<Papers> choose, Action<int> dimmed, string scope)
    {
        async void OwnPicture()
        {
            if (await PickWallpaperImageAsync(scope) is string copied)
            {
                Papers before = now();
                // Light on dark is hard to read: it starts darker there.
                choose(before with { Picture = copied, Dim = before.Dim == 0 && Theme.Current == ElementTheme.Dark ? 25 : before.Dim });
                page.Changed();
            }
        }
        StackPanel palette = ColourPalette(page,
            new NamedColour[] { new("", Strings.T("None"), () => Theme.Current == ElementTheme.Light ? Hex(0xF3F3F3) : Hex(0x202020)) },
            WallpaperColors, Array.Empty<(uint, string)>(), () => now().HasPicture ? "picture" : now().Colour, key =>
            {
                choose(new Papers(key, "", 0));
            }, looks: Paper, first: SettingsPage.Word(Strings.T("My own picture…"), OwnPicture));
        palette.Margin = new Thickness(16, 4, 16, 12);

        var small = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush") };
        page.Follow(() => small.Background = GetCachedWallpaper(now().Picture) is BitmapImage picture
            ? new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill } : null);
        var slider = new Slider { Minimum = 0, Maximum = 70, StepFrequency = 5, Width = 130, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -6, 0, -6), IsThumbToolTipEnabled = false };
        AutomationProperties.SetName(slider, Strings.T("Darker"));
        TextBlock value = InfoPieces.Words("", 13);
        value.Width = 40;
        value.TextAlignment = TextAlignment.Right;
        slider.ValueChanged += (_, args) =>
        {
            int dim = (int)Math.Round(args.NewValue);
            value.Text = Strings.F($"{dim}%");
            if (dim != now().Dim)
            {
                dimmed(dim);
            }
        };
        page.Follow(() =>
        {
            slider.Value = Math.Clamp(now().Dim, 0, 70);
            value.Text = Strings.F($"{Math.Clamp(now().Dim, 0, 70)}%");
        });
        Button away = InfoPieces.Tool(FluentIcons.Delete, Strings.T("Remove the picture"), () =>
        {
            choose(now() with { Picture = "", Dim = 0 });
            page.Changed();
        }, width: 32, height: 32, size: 17);
        FrameworkElement picture = page.Only("paper", () => now().HasPicture,
            new SettingRow(Strings.T("Darker"), "", SettingsPage.Side(8, slider, value, away), small).View);
        return new StackPanel { Children = { picture, palette } };
    }

    // --- a chat's own theme ----------------------------------------------------------------

    /// <summary>The page of a chat's own theme, while it is open.</summary>
    private SettingsPage? _chatThemePage;

    /// <summary>A chat's own theme (from its info or its menus): a theme, its
    /// parts, and back to the one all chats have.</summary>
    private void ShowChatThemePage(string chat) => ShowDetailsPage(Strings.T("Chat theme"), body => BuildChatThemeBody(chat, body));

    /// <summary>The chat's own theme, made from the default one the first
    /// time something of it is changed.</summary>
    private ChatThemeOverride ChatThemeEntry(string chat)
    {
        if (!_settings.ChatThemes.TryGetValue(chat, out ChatThemeOverride? entry))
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
        SettingsPage page = _chatThemePage = new SettingsPage(SettingsIndex.Look, () => _settings.Save());
        ChatThemeOverride? Own() => _settings.ChatThemes.GetValueOrDefault(chat);
        void Change(Action<ChatThemeOverride> change)
        {
            change(ChatThemeEntry(chat));
            _settings.Save();
            ApplyChatTheme();
        }

        page.Card("chattheme",
            ChatThemeTiles(page, across: 3, first: 6,
                theme => Own() is { } own && !new Papers("", own.WallpaperImage, 0).HasPicture
                    && Same(own.Bubble, theme.Bubble is uint bubble ? HexText(bubble) : "")
                    && Same(own.Wallpaper, theme.Wallpaper is uint paper ? HexText(paper) : ""),
                theme => Change(own =>
                {
                    DeleteManagedWallpaper(own.WallpaperImage);
                    own.Bubble = theme.Bubble is uint bubble ? HexText(bubble) : "";
                    own.Wallpaper = theme.Wallpaper is uint paper ? HexText(paper) : "";
                    own.WallpaperImage = "";
                    own.WallpaperDim = 0;
                    own.Doodles = theme.Doodles;
                })),
            page.Opens("bubble", BubblePalette(page, () => Own()?.Bubble ?? _settings.ChatBubble, key => Change(own => own.Bubble = key)),
                mark: NowDot(page, () => EffectiveThemeFor(chat).Bubble, round: true)),
            page.Opens("paper", PaperChoices(page,
                () => Own() is { } own
                    ? new Papers(own.Wallpaper, own.WallpaperImage, own.WallpaperDim)
                    : new Papers(_settings.Wallpaper, _settings.WallpaperImage, _settings.WallpaperDim),
                paper => Change(own =>
                {
                    if (paper.Picture != own.WallpaperImage)
                    {
                        DeleteManagedWallpaper(own.WallpaperImage);
                    }
                    (own.Wallpaper, own.WallpaperImage, own.WallpaperDim) = (paper.Colour, paper.Picture, paper.Dim);
                }),
                dim =>
                {
                    ChatThemeEntry(chat).WallpaperDim = dim;
                    _settings.Save();
                    UpdateWallpaperDimLive(forChat: _open?.Id == chat, dim);
                }, chat), mark: NowDot(page, () => EffectiveThemeFor(chat).Paper is Color light ? Paper(light) : null, round: false)),
            page.Switch("doodles", () => Own()?.Doodles ?? _settings.Doodles, on => Change(own => own.Doodles = on)));

        TextBlock said = SettingsPage.Foot("");
        page.Follow(() => said.Text = Own() is null ? Strings.T("This chat looks as all of them do.") : Strings.T("This chat has a theme of its own."));
        Button reset = SettingsPage.Word(Strings.T("Back to the theme of all chats"), () =>
        {
            if (Own() is { } own)
            {
                // Before it is dropped: all chats may have the same picture.
                DeleteManagedWallpaper(own.WallpaperImage);
                _settings.ChatThemes.Remove(chat);
            }
            ApplyChatTheme();
            page.Changed();
        });
        reset.Margin = new Thickness(16, 2, 16, 4);
        page.Body.Children.Add(new StackPanel { Children = { said, page.Only("chattheme", () => Own() is not null, reset) } });
        body.Children.Add(page.Body);
    }

    // --- the small chat over the page --------------------------------------------------------

    /// <summary>The preview's parts a theme changes, each changed in place as
    /// a colour is picked: the paper's colour glides over, a new picture
    /// fades in over the old, new doodles fade in as the old fade out, and
    /// our bubble takes its new colour. (It was built afresh under the old
    /// one, and the two, see-through, showed the doodles and bubbles twice
    /// over while the old one faded away.)</summary>
    private Grid? _previewPaper, _previewPictures, _previewInks;
    private Border? _previewDim, _previewOwn;
    private readonly SolidColorBrush _previewText = new(), _previewSubtle = new();
    private string _previewPicturePath = "";
    private Color? _previewInk;

    private Border LookPreview(SettingsPage page)
    {
        // The paper: its colour, and over it a picture, the picture's dim
        // and the doodles, each in a layer of its own.
        _previewPictures = new Grid();
        _previewDim = new Border { Visibility = Visibility.Collapsed };
        _previewInks = new Grid();
        _previewPaper = new Grid { IsHitTestVisible = false, Children = { _previewPictures, _previewDim, _previewInks } };
        _previewPicturePath = "";
        _previewInk = null;
        Brush? ink = Res<Brush>("TextFillColorPrimaryBrush"), ink2 = Res<Brush>("TextFillColorSecondaryBrush");
        _previewOwn = Bubble(Strings.T("It is, I'll send it in a moment"), new TimeOnly(18, 41).ToString("t"), _previewText, _previewSubtle, mine: true);
        var bubbles = new StackPanel
        {
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(22, 0, 22, 0),
            Children =
            {
                Bubble(Strings.T("Is the route for tomorrow ready?"), new TimeOnly(18, 40).ToString("t"), ink, ink2, mine: false),
                _previewOwn,
                Bubble(Strings.T("Great, see you in the morning"), new TimeOnly(18, 42).ToString("t"), ink, ink2, mine: false),
            },
        };
        PaintPreview(animate: false);
        // As it is now, at once; from here on, a colour picked glides over.
        _previewPaper.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        _previewOwn.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        page.Follow(() => PaintPreview(animate: true));
        page.WhenLeft(() =>
        {
            _previewPaper = _previewPictures = _previewInks = null;
            _previewDim = _previewOwn = null;
        });
        var preview = new Border
        {
            Height = PreviewHigh,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Child = new Grid { CornerRadius = new CornerRadius(7), Children = { _previewPaper, bubbles } },
        };
        AutomationProperties.SetName(preview, Strings.T("Preview"));
        // In a low window the settings under it need the room more.
        void Fit(object sender, SizeChangedEventArgs args) => preview.Height = args.NewSize.Height < 620 ? PreviewLow : PreviewHigh;
        preview.Height = _settingsLayout.ActualHeight is > 0 and < 620 ? PreviewLow : PreviewHigh;
        _settingsLayout.SizeChanged += Fit;
        page.WhenLeft(() => _settingsLayout.SizeChanged -= Fit);
        return preview;

        static Border Bubble(string text, string time, Brush? ink, Brush? subtle, bool mine)
        {
            TextBlock stamp = TickShape.Stamp(time, subtle, twice: true, MessageItem.ReadBrush, mine);
            stamp.FontSize = 11;
            stamp.VerticalAlignment = VerticalAlignment.Bottom;
            Grid inside = InfoPieces.TwoEnds(10, new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = ink }, stamp);
            return new Border
            {
                Child = inside,
                Padding = new Thickness(11, 6, 9, 7),
                CornerRadius = new CornerRadius(8),
                MaxWidth = 320,
                HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Background = mine ? null : MessageItem.IncomingBubbleBrush,
            };
        }
    }

    /// <summary>The preview as the settings say; <paramref name="animate"/>
    /// to go over from what it showed.</summary>
    private void PaintPreview(bool animate)
    {
        if (_previewPaper is null || _previewPictures is null || _previewInks is null || _previewDim is null || _previewOwn is null)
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
            Image? picture = bitmap is null ? null : new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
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
        _previewDim.Background = DimBrush(dim);
        _previewDim.Visibility = path.Length > 0 && dim > 0 ? Visibility.Visible : Visibility.Collapsed;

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
                    Later(600, Swap);
                }
            }
        }

        // Our bubble, in the default theme's colour: the open chat's own, if
        // it has one, isn't what is chosen here.
        (Color fill, Color text, Color subtle) = MessageItem.OwnColours(ChosenBubble);
        if ((_previewOwn.Background as SolidColorBrush)?.Color != fill)
        {
            _previewOwn.Background = new SolidColorBrush(fill);
        }
        _previewText.Color = text;
        _previewSubtle.Color = subtle;
    }

    /// <summary>The preview's doodles and wallpaper picture let go while out
    /// of sight; drawn again when the window comes back (PaintPreview).</summary>
    private void ReleasePreviewDoodles()
    {
        if (_previewInks is not null)
        {
            ReleaseCanvases(_previewInks);
            _previewInks.Children.Clear();
            _previewInk = null;
        }
        if (_previewPictures is not null)
        {
            foreach (Image picture in _previewPictures.Children.OfType<Image>())
            {
                picture.Source = null;
            }
            _previewPictures.Children.Clear();
            _previewPicturePath = "";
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
}
