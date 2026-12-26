using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace WinZap;

/// <summary>
/// The picker above the message box: emoji, GIFs and stickers, one at a time,
/// with Emoji · GIF · Stickers along the bottom.
/// Each has its search box, a strip of tabs under it (PanelStrip) and what
/// it lists, in the same places. Emoji: the categories, marked as the grid
/// under its headings scrolls (every row the same height, so a tab lands
/// exactly on its heading); arrows and Enter work from the search. GIFs: a
/// search through GIPHY (trending when empty) in three columns; without a
/// key, the chats' own GIFs. Stickers: the shelves (Recent, Favourites,
/// Received), and making one, five to a row; the star, or a right click, for
/// favourites.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>How wide what a tab lists is, and the room at each side of
    /// it: its scroll bar is in the right one, so that its last column ends
    /// where the search box does.</summary>
    private const double PickerWidth = 420, PickerSide = 9;
    private const double PickerHeight = 434;
    /// <summary>One emoji row's height, headings included.</summary>
    private const double EmojiRowHeight = 40;
    private const int EmojiColumns = 10;
    private const double EmojiCell = PickerWidth / EmojiColumns;
    private const int RecentLimit = 30;

    private Flyout? _panel;
    private Grid _panelBody = null!;
    private Border _panelFoot = null!;
    private PanelStrip _panelTabs = null!;
    private TextBox? _emojiTarget;
    /// <summary>Each tab once opened, and the part of it under its strip.</summary>
    private readonly (Grid Page, Grid Area)?[] _panelPages = new (Grid, Grid)?[3];
    private int _panelTab;
    private bool _panelOpen;
    private long _stickersAskedAt;

    // --- the shell ---------------------------------------------------------------------

    private Button EmojiButton()
    {
        var button = new Button
        {
            Content = StickerIcon(17, Res<Brush>("TextFillColorPrimaryBrush")),
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            AllowFocusOnInteraction = false,
        };
        ToolTipService.SetToolTip(button, Strings.T("Emoji, GIFs and stickers"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Strings.T("Emoji, GIFs and stickers"));
        button.Click += (_, _) => OpenPanel(button);
        return button;
    }

    private void OpenPanel(FrameworkElement anchor)
    {
        if (_open is null)
        {
            return;
        }
        _panel ??= BuildPanel();
        _emojiTarget = null;
        _panelFoot.Visibility = Visibility.Visible;
        _panelOpen = true;
        ShowPanelTab(_panelTab);
        _panel.ShowAt(anchor);
        if (_emojiGroups.Count == 0)
        {
            Engine.GetEmoji();
        }
    }

    /// <summary>Opens the emoji picker (emoji tab only) inserting into <paramref name="target"/>
    /// instead of the main chat composer (used by the media send-preview caption box).</summary>
    private void OpenEmojiPickerFor(FrameworkElement anchor, TextBox target)
    {
        _panel ??= BuildPanel();
        _emojiTarget = target;
        _panelFoot.Visibility = Visibility.Collapsed;
        _panelOpen = true;
        ShowPanelTab(0);
        _panel.ShowAt(anchor);
        if (_emojiGroups.Count == 0)
        {
            Engine.GetEmoji();
        }
    }

    private Flyout BuildPanel()
    {
        var layout = new Grid { Width = PickerWidth + PickerSide * 2, Height = PickerHeight };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _panelBody = new Grid();
        layout.Children.Add(_panelBody);

        // Emoji · GIF · Stickers, a third of the width each, on a ground of
        // their own.
        double third = PickerWidth / 3;
        _panelTabs = new PanelStrip(48, 3, new[]
        {
            new PanelTab(Strings.T("Emoji"), third, () => ShowPanelTab(0), PanelIcons.Smile, Strings.T("Emoji")),
            new PanelTab(Strings.T("GIF"), third, () => ShowPanelTab(1), PanelIcons.Gif, Strings.T("GIF")),
            new PanelTab(Strings.T("Stickers"), third, () => ShowPanelTab(2), PanelIcons.Sticker, Strings.T("Stickers")),
        });
        _panelTabs.View.Margin = new Thickness(PickerSide, 0, PickerSide, 0);
        _panelFoot = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = PanelSearch.Line,
            Background = PanelSearch.Foot,
            CornerRadius = new CornerRadius(0, 0, 11, 11),
            Child = _panelTabs.View,
        };
        Grid.SetRow(_panelFoot, 1);
        layout.Children.Add(_panelFoot);

        var flyout = new Flyout
        {
            Content = layout,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft,
            FlyoutPresenterStyle = PanelSurface(12, 0),
        };
        // Made once and kept, its surface would stay in the theme of its
        // first opening (a light box under dark emoji after switching to
        // dark): the theme on screen before it shows, and again once shown.
        flyout.Opening += (_, _) => ThemeFlyoutSurface(layout);
        flyout.Opened += (_, _) =>
        {
            ThemeFlyoutSurface(layout);
            _panelOpen = true;
            // Typing goes straight to the active tab's search box.
            if (_panelTab == 0 && _emojiSearch is not null)
            {
                _emojiSearch.Focus(FocusState.Programmatic);
            }
            else if (_panelTab == 1 && _gifSearch is not null)
            {
                _gifSearch.Focus(FocusState.Programmatic);
            }
            else if (_panelTab == 2 && _stickerSearch is not null)
            {
                _stickerSearch.Focus(FocusState.Programmatic);
            }
        };
        flyout.Closed += (_, _) =>
        {
            _panelOpen = false;
            TextBox returnFocus = _emojiTarget ?? Composer;
            _emojiTarget = null;
            LeaveSticker();
            returnFocus.Focus(FocusState.Programmatic);
            StopPanelSearches();
            // Moving GIFs hold every frame: let go while the picker is shut.
            ReleaseGifs();
            ReleaseWebStickerPictures();
        };
        return flyout;
    }

    /// <summary>The panel is shut: what was typed last isn't searched for
    /// now, but when it is opened again (its box still says it).</summary>
    private void StopPanelSearches()
    {
        if (_gifSearchTimer is { IsEnabled: true })
        {
            _gifSearchTimer.Stop();
            _gifQuery = _gifSearch.Text.Trim();
        }
        _stickerSearchTimer?.Stop();
        if (_webSearchTimer is { IsEnabled: true })
        {
            _webSearchTimer.Stop();
            _webQuery = "";
        }
    }

    /// <summary>The surface the panel, and what opens over it, is on.</summary>
    internal static Style PanelSurface(double radius, double padding)
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 800.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 800.0));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(padding)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(radius)));
        return style;
    }

    /// <summary>A tab: its search box, its strip under it, and what it
    /// lists, the three in the same place on every one of them.</summary>
    private static (Grid Page, Grid Area) PanelPage(TextBox search, PanelStrip strip, params UIElement[] listed)
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Border field = PanelSearch.Field(search);
        field.Margin = new Thickness(PickerSide, 10, PickerSide, 0);
        page.Children.Add(field);
        strip.View.Margin = new Thickness(PickerSide, 4, PickerSide, 0);
        Grid.SetRow(strip.View, 1);
        page.Children.Add(strip.View);
        var area = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foreach (UIElement part in listed)
        {
            area.Children.Add(part);
        }
        Grid.SetRow(area, 2);
        page.Children.Add(area);
        return (page, area);
    }

    /// <summary>How tall the strip under a tab's search box is.</summary>
    private const double StripHeight = 40;

    private void EnsurePanelTab(int tab)
    {
        if (_panelPages[tab] is not null)
        {
            return;
        }
        (Grid Page, Grid Area) made = tab switch
        {
            0 => BuildEmojiView(),
            1 => BuildGifView(),
            _ => BuildStickerView(),
        };
        made.Page.Visibility = Visibility.Collapsed;
        _panelPages[tab] = made;
        _panelBody.Children.Add(made.Page);
    }

    private void ShowPanelTab(int tab)
    {
        if (_panelTab == 2 && tab != 2)
        {
            LeaveSticker();
        }
        int last = _panelTab;
        _panelTab = tab;
        EnsurePanelTab(tab);
        for (int index = 0; index < _panelPages.Length; index++)
        {
            if (_panelPages[index] is { } page)
            {
                page.Page.Visibility = index == tab ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        _panelTabs.Mark(tab);
        // To another tab with the panel open: what it lists comes in from the
        // side it is on, under a search box that stays where it was.
        if (tab != last && _panelBody.IsLoaded && Motion.Enabled && _panelPages[tab] is { } shown)
        {
            Motion.DrillIn(shown.Area, back: tab < last);
        }
        switch (tab)
        {
            case 0:
                _emojiSelected = _emojiSearch.Text.Trim().Length > 0 ? 0 : -1;
                FillEmoji(toTop: true);
                _emojiSearch.Focus(FocusState.Programmatic);
                break;
            case 1:
                ShowGifs();
                _gifSearch.Focus(FocusState.Programmatic);
                break;
            case 2:
                // What is known shows at once; the list is freshened behind it
                // when not loaded yet or after a short interval.
                FillStickers();
                _stickerSearch.Focus(FocusState.Programmatic);
                long now = Environment.TickCount64;
                if (!_stickersLoaded || now - _stickersAskedAt >= 10_000)
                {
                    _stickersAskedAt = now;
                    Engine.GetKept("sticker");
                }
                break;
        }
    }

    /// <summary>Where a picker tab says nothing is here: a short centred line.</summary>
    private static TextBlock PickerHint() => new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(36, 84, 36, 0),
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Visibility = Visibility.Collapsed,
    };

    // --- emoji -------------------------------------------------------------------------

    /// <summary>The category tabs: Recent, then each emoji group.</summary>
    private static readonly (string Icon, string Group)[] EmojiCategories =
    [
        (PanelIcons.Clock, "Recent"),
        (PanelIcons.Smile, "Smileys & emotion"),
        (PanelIcons.Person, "People & body"),
        (PanelIcons.Paw, "Animals & nature"),
        (PanelIcons.Food, "Food & drink"),
        (PanelIcons.Ball, "Activities"),
        (PanelIcons.Car, "Travel & places"),
        (PanelIcons.Bulb, "Objects"),
        (PanelIcons.Symbols, "Symbols"),
        (PanelIcons.Flag, "Flags"),
    ];

    /// <summary>WhatsApp's first row before any emoji is used.</summary>
    private static readonly string[] OftenUsed =
        ["😂", "❤️", "👍", "🙏", "😭", "😍", "😊", "🥰", "😘", "😅", "🤣", "😁", "🔥", "😢", "😮", "🎉", "👏", "🙂"];

    /// <summary>A row of the grid: a heading (a group's by its English key,
    /// or a search's in words of its own, <paramref name="Said"/>), or emoji,
    /// the first of them at <paramref name="First"/> in the whole list.</summary>
    private sealed partial record EmojiLine(string? Heading, int First, string[] Emoji, string? Said = null);

    /// <summary>How much of a heading's row is over the grid's top edge when
    /// the row is at the top: as tall as a row of emoji (which is what puts
    /// each row at its number times the height), it would leave a gap there.</summary>
    private const double EmojiTrim = 8;

    private TextBox _emojiSearch = null!;
    private ListView _emojiList = null!;
    private ScrollViewer? _emojiScroll;
    /// <summary>A jump to the top asked for while the picker was shut.</summary>
    private bool _emojiToTop;
    private TextBlock _emojiHint = null!;
    private PanelStrip _emojiStrip = null!;
    private List<EmojiLine> _emojiRows = new();
    private List<string> _emojiFlat = new();
    /// <summary>The emoji with a ring round it, which Enter puts in: the
    /// search's first, or where the arrows went; -1, none.</summary>
    private int _emojiSelected = -1;
    /// <summary>The words the grid shows what was found for.</summary>
    private string _emojiQuery = "";
    /// <summary>Until when the grid is on its way to a category picked.</summary>
    private long _emojiGoing;
    /// <summary>Every emoji, by group, with its name; empty until the engine sends them.</summary>
    private List<(string Name, List<(string Emoji, string Name)> Emoji)> _emojiGroups = new();
    private Dictionary<string, string> _emojiNames = new();
    private Dictionary<string, string[]> _emojiTones = new();
    private Dictionary<string, string> _emojiBase = new();

    private string PreferredEmoji(string emoji)
    {
        string baseEmoji = _emojiBase.GetValueOrDefault(emoji, emoji);
        return _settings.EmojiSkinTones.TryGetValue(baseEmoji, out string? saved) && saved.Length > 0 ? saved : emoji;
    }

    /// <summary>An emoji's name, in the language in use where Unicode has it.</summary>
    private string? EmojiName(string emoji)
    {
        string baseEmoji = _emojiBase.GetValueOrDefault(emoji, emoji);
        return LocalEmojiName(baseEmoji) ?? _emojiNames.GetValueOrDefault(baseEmoji);
    }

    private (Grid Page, Grid Area) BuildEmojiView()
    {
        _emojiSearch = new TextBox { PlaceholderText = Strings.T("Search emoji") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_emojiSearch, Strings.T("Search emoji"));
        // The column the arrows go up and down in, and the emoji they left it at.
        int column = 0, columnOf = -1;
        _emojiSearch.TextChanged += (_, _) =>
        {
            // Told a moment after: emptied by a category tab, it is shown
            // already.
            string query = _emojiSearch.Text.Trim();
            if (query != _emojiQuery)
            {
                columnOf = -1;
                _emojiSelected = query.Length > 0 ? 0 : -1;
                FillEmoji(toTop: true);
            }
        };
        // From the search: arrows move through the grid (down first, when no
        // emoji is marked), Enter puts the marked one in. Left and right are
        // the words' own until the cursor is after them, and left until the
        // mark has moved.
        static bool Down(VirtualKey key) =>
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        _emojiSearch.PreviewKeyDown += (_, args) =>
        {
            bool alone = !Down(VirtualKey.Shift) && !Down(VirtualKey.Control) && !Down(VirtualKey.Menu);
            bool after = _emojiSearch.SelectionLength == 0 && _emojiSearch.SelectionStart >= _emojiSearch.Text.Length;
            bool moves = alone && _emojiFlat.Count > 0 && args.Key switch
            {
                VirtualKey.Left => _emojiSelected > 0 && after,
                VirtualKey.Right => _emojiSelected >= 0 && after,
                VirtualKey.Up => _emojiSelected >= 0,
                VirtualKey.Down => true,
                _ => false,
            };
            if (moves)
            {
                args.Handled = true;
                int next = _emojiSelected;
                if (next < 0)
                {
                    next = FirstEmojiInView();
                    columnOf = -1;
                }
                else if (args.Key is VirtualKey.Left or VirtualKey.Right)
                {
                    next += args.Key == VirtualKey.Left ? -1 : 1;
                }
                else
                {
                    // The one it set out in, past shorter rows too.
                    if (columnOf != next)
                    {
                        column = ColumnOfEmoji(next);
                    }
                    next = columnOf = EmojiBeside(next, args.Key == VirtualKey.Up ? -1 : 1, column);
                }
                if (next >= 0 && next < _emojiFlat.Count && next != _emojiSelected)
                {
                    _emojiSelected = next;
                    RefreshEmojiCells();
                    KeepEmojiInView();
                }
            }
            else if (args.Key == VirtualKey.Enter && _emojiSelected >= 0 && _emojiSelected < _emojiFlat.Count)
            {
                args.Handled = true;
                InsertEmoji(_emojiFlat[_emojiSelected]);
            }
        };

        // Rows filled as they come on screen, at once: with ListView's
        // scrolling placeholders on (its default), a row realized by a jump to
        // a category shows as an empty placeholder for a frame before its
        // emoji, which flickers the grid on every category tab.
        _emojiList = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = false,
            ShowsScrollingPlaceholders = false,
            AllowFocusOnInteraction = false,
            Padding = new Thickness(PickerSide, 0, 0, 10),
            Margin = new Thickness(0, -EmojiTrim, 0, 0),
            ItemTemplate = Xaml.Load<DataTemplate>(
                "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></DataTemplate>"),
        };
        // Every row exactly one height: a jump to a heading is just its
        // index times the row. A click on one leaves the typing to the search.
        var item = new Style(typeof(ListViewItem));
        item.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        item.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        item.Setters.Add(new Setter(FrameworkElement.HeightProperty, EmojiRowHeight));
        item.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        item.Setters.Add(new Setter(FrameworkElement.AllowFocusOnInteractionProperty, false));
        item.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        item.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        _emojiList.ItemContainerStyle = item;
        _emojiList.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        _emojiList.Loaded += (_, _) =>
        {
            if (_emojiScroll is null && Descendant<ScrollViewer>(_emojiList) is ScrollViewer scroll)
            {
                _emojiScroll = scroll;
                scroll.ViewChanged += (_, args) =>
                {
                    // On its way to a category picked, which is marked
                    // already: not each one it passes.
                    if (Environment.TickCount64 < _emojiGoing)
                    {
                        if (!args.IsIntermediate)
                        {
                            _emojiGoing = 0;
                        }
                        return;
                    }
                    MarkVisibleGroup();
                };
            }
            // The grid is filled from the top just before the picker opens,
            // when a shut list drops the jump: made now, as it comes on
            // screen, or it opens where it was left with Recent marked.
            if (_emojiToTop)
            {
                _emojiToTop = false;
                _emojiScroll?.ChangeView(null, 0, null, true);
            }
        };
        _emojiList.ContainerContentChanging += EmojiRowChanging;
        // What is over the top edge (see EmojiTrim) is cut off, not drawn
        // over the strip.
        var window = new Grid { Children = { _emojiList } };
        window.SizeChanged += (_, args) =>
            window.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
        _emojiHint = PickerHint();

        // The categories over the grid, across its whole width, the one on
        // screen marked.
        _emojiStrip = new PanelStrip(StripHeight, 0, EmojiCategories.Select(category =>
            new PanelTab(Strings.T(category.Group), EmojiCell, () => GoToEmojiGroup(category.Group), category.Icon)));
        _emojiStrip.Mark(0);
        return PanelPage(_emojiSearch, _emojiStrip, window, _emojiHint);
    }

    /// <summary>The "emoji" event: every emoji, by group, with skin-tone variants.</summary>
    private void EmojiArrived(JsonElement json)
    {
        _emojiTones = new Dictionary<string, string[]>();
        _emojiBase = new Dictionary<string, string>();
        _emojiGroups = json.GetProperty("groups").EnumerateArray()
            .Select(group => (
                group.GetProperty("name").GetString() ?? "",
                group.GetProperty("emoji").EnumerateArray()
                    .Select(pair =>
                    {
                        string glyph = pair[0].GetString() ?? "";
                        string name = pair[1].GetString() ?? "";
                        if (glyph.Length > 0 && pair.GetArrayLength() > 3 && pair[3].ValueKind == JsonValueKind.Array)
                        {
                            string[] tones = pair[3].EnumerateArray()
                                .Select(t => t.GetString() ?? "")
                                .Where(t => t.Length > 0)
                                .ToArray();
                            if (tones.Length > 1)
                            {
                                _emojiTones[glyph] = tones;
                                foreach (string variant in tones)
                                {
                                    _emojiBase[variant] = glyph;
                                }
                            }
                        }
                        return (glyph, name);
                    })
                    .Where(pair => pair.Item1.Length > 0)
                    .ToList()))
            .ToList();
        _emojiNames = new Dictionary<string, string>();
        foreach ((string emoji, string name) in _emojiGroups.SelectMany(group => group.Emoji))
        {
            _emojiNames.TryAdd(emoji, name);
        }
        // With their shortcodes, in order, for the ":smile" suggestions.
        _emojiCodes = json.GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("emoji").EnumerateArray())
            .Select(entry => (
                entry[0].GetString() ?? "",
                (entry[1].GetString() ?? "").ToLowerInvariant(),
                entry.GetArrayLength() > 2 ? (entry[2].GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries) : []))
            .Where(entry => entry.Item1.Length > 0)
            .ToList();
        EmojiListed();
        if (_emojiList is not null)
        {
            FillEmoji(toTop: false);
        }
    }

    /// <summary>The rows: Recent, then each group; or, while searching,
    /// every emoji the words find, best first.</summary>
    private void FillEmoji(bool toTop)
    {
        if (_emojiList is null)
        {
            return;
        }
        var rows = new List<EmojiLine>();
        var flat = new List<string>();
        void Add(string heading, IEnumerable<string> emoji, string? said = null)
        {
            rows.Add(new EmojiLine(heading, flat.Count, [], said));
            foreach (string[] chunk in emoji.Chunk(EmojiColumns))
            {
                rows.Add(new EmojiLine(null, flat.Count, chunk));
                flat.AddRange(chunk);
            }
        }
        string query = _emojiSearch.Text.Trim();
        _emojiQuery = query;
        if (query.Length > 0)
        {
            List<string> found = EmojisFor(query).Select(emoji => PreferredEmoji(emoji.Emoji)).ToList();
            if (found.Count > 0)
            {
                Add("", found, found.Count == 1 ? Strings.T("1 result") : Strings.F($"{found.Count} results"));
            }
        }
        else
        {
            Add("Recent", _settings.RecentEmoji.Count > 0 ? _settings.RecentEmoji : OftenUsed);
            foreach ((string name, List<(string Emoji, string Name)> emoji) in _emojiGroups)
            {
                Add(name, emoji.Select(pair => PreferredEmoji(pair.Emoji)));
            }
        }
        _emojiRows = rows;
        _emojiFlat = flat;
        _emojiSelected = Math.Min(_emojiSelected, flat.Count - 1);
        _emojiList.ItemsSource = rows;
        _emojiHint.Text = Strings.T("Nothing matches");
        _emojiHint.Visibility = query.Length > 0 && flat.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (toTop)
        {
            _emojiGoing = 0;
            _emojiToTop = !_emojiList.IsLoaded;
            _emojiScroll?.ChangeView(null, 0, null, true);
            _emojiStrip.Mark(query.Length > 0 ? -1 : 0);
        }
    }

    /// <summary>A category tab: the search emptied, and its heading brought
    /// to the top.</summary>
    private void GoToEmojiGroup(string group)
    {
        _emojiSelected = -1;
        if (_emojiSearch.Text.Length > 0)
        {
            _emojiSearch.Text = "";
            FillEmoji(toTop: true);
            // The rows it goes through are there first.
            _emojiList.UpdateLayout();
        }
        else
        {
            RefreshEmojiCells();
        }
        int row = _emojiRows.FindIndex(line => line.Heading == group);
        if (row < 0)
        {
            // No such heading (no emoji yet): the first group's.
            row = _emojiRows.FindIndex(line => line.Heading is not null and not "Recent");
        }
        if (row < 0)
        {
            return;
        }
        _emojiStrip.Mark(Array.FindIndex(EmojiCategories, category => category.Group == _emojiRows[row].Heading));
        _emojiGoing = Environment.TickCount64 + 900;
        _emojiScroll?.ChangeView(null, row * EmojiRowHeight, null, disableAnimation: !Motion.Enabled);
    }

    /// <summary>The first emoji of the first whole row in view.</summary>
    private int FirstEmojiInView()
    {
        double top = (_emojiScroll?.VerticalOffset ?? 0) + EmojiTrim;
        for (int row = Math.Max(0, (int)Math.Ceiling((top - 1) / EmojiRowHeight)); row < _emojiRows.Count; row++)
        {
            if (_emojiRows[row].Heading is null)
            {
                return _emojiRows[row].First;
            }
        }
        return 0;
    }

    private int RowOfEmoji(int at) =>
        _emojiRows.FindIndex(line => line.Heading is null && at >= line.First && at < line.First + line.Emoji.Length);

    private int ColumnOfEmoji(int at) => RowOfEmoji(at) is >= 0 and int row ? at - _emojiRows[row].First : 0;

    /// <summary>The emoji in this column of the row over or under one, past
    /// a heading: the row's last, when it is shorter; itself at either end.</summary>
    private int EmojiBeside(int at, int way, int column)
    {
        for (int row = RowOfEmoji(at) + way; row >= 0 && row < _emojiRows.Count; row += way)
        {
            if (_emojiRows[row] is { Heading: null } line)
            {
                return line.First + Math.Min(column, line.Emoji.Length - 1);
            }
        }
        return at;
    }

    /// <summary>The marked emoji kept on screen as the arrows move it.</summary>
    private void KeepEmojiInView()
    {
        if (_emojiScroll is null)
        {
            return;
        }
        int row = RowOfEmoji(_emojiSelected);
        if (row < 0)
        {
            return;
        }
        double top = row * EmojiRowHeight;
        double bottom = top + EmojiRowHeight;
        double shown = _emojiScroll.ViewportHeight;
        double now = _emojiScroll.VerticalOffset;
        if (top < now + EmojiTrim)
        {
            // Under its heading, when it is the first of its group.
            double to = row > 0 && _emojiRows[row - 1].Heading is not null ? top - EmojiRowHeight : top - EmojiTrim;
            _emojiScroll.ChangeView(null, Math.Max(0, to), null, true);
        }
        else if (bottom > now + shown)
        {
            _emojiScroll.ChangeView(null, bottom - shown, null, true);
        }
    }

    /// <summary>The category of the heading at the top of the grid, marked.</summary>
    private void MarkVisibleGroup()
    {
        if (_emojiScroll is null || _emojiQuery.Length > 0 || _emojiRows.Count == 0)
        {
            return;
        }
        // One whose heading has all but got there is there.
        int top = Math.Clamp((int)Math.Floor(_emojiScroll.VerticalOffset / EmojiRowHeight + 0.5), 0, _emojiRows.Count - 1);
        for (int index = top; index >= 0; index--)
        {
            if (_emojiRows[index].Heading is string heading)
            {
                int at = Array.FindIndex(EmojiCategories, category => category.Group == heading);
                if (at >= 0)
                {
                    _emojiStrip.Mark(at);
                }
                return;
            }
        }
    }

    /// <summary>A row coming on screen: its heading, or its emoji, in the
    /// row's cells (kept and reused as the grid scrolls).</summary>
    private void EmojiRowChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not EmojiLine row || args.ItemContainer.ContentTemplateRoot is not Grid cells)
        {
            return;
        }
        if (cells.Children.Count == 0)
        {
            cells.Children.Add(new TextBlock
            {
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4, 0, 0, 5),
            });
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            for (int index = 0; index < EmojiColumns; index++)
            {
                line.Children.Add(MakeEmojiCell());
            }
            cells.Children.Add(line);
        }
        var title = (TextBlock)cells.Children[0];
        var emojiLine = (StackPanel)cells.Children[1];
        title.Text = row.Said ?? (row.Heading is string heading ? Strings.T(heading) : "");
        title.Visibility = row.Heading is null ? Visibility.Collapsed : Visibility.Visible;
        emojiLine.Visibility = row.Heading is null ? Visibility.Visible : Visibility.Collapsed;
        FillEmojiCells(emojiLine, row);
    }

    /// <summary>One emoji's cell: a soft ground, the ring of the marked one,
    /// the corner that says it comes in skin tones, and the emoji, which
    /// springs a little larger when pointed at.</summary>
    private Grid MakeEmojiCell()
    {
        var hover = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Opacity = 0,
        };
        var ring = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            BorderBrush = ChatAccent.Fill,
            Opacity = 0,
        };
        var corner = new Microsoft.UI.Xaml.Shapes.Polygon
        {
            Points = new PointCollection { new(6, 0), new(6, 6), new(0, 6) },
            Fill = Res<Brush>("TextFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 3, 3),
            Opacity = 0,
        };
        var glyph = new TextBlock
        {
            FontFamily = Res<FontFamily>("EmojiFontFamily") ?? new FontFamily("Segoe UI Emoji"),
            FontSize = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        var cell = new Grid
        {
            Width = EmojiCell,
            Height = EmojiRowHeight,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { hover, ring, corner, glyph },
        };
        string[]? Tones() => cell.Tag is (int, string emoji) && _emojiTones.TryGetValue(_emojiBase.GetValueOrDefault(emoji, emoji), out string[]? tones) ? tones : null;
        void Leave()
        {
            hover.Opacity = 0;
            corner.Opacity = 0;
            Motion.Spring(glyph, 1);
        }
        void Enter()
        {
            hover.Opacity = 1;
            corner.Opacity = Tones() is null ? 0 : 1;
            Motion.Spring(glyph, 1.2);
            ToolTipService.SetToolTip(cell, cell.Tag is (int, string pointed) ? EmojiName(pointed) : null);
        }
        cell.PointerEntered += (_, _) => Enter();
        cell.PointerMoved += (_, _) =>
        {
            // Another emoji came into it, under the pointer.
            if (hover.Opacity == 0)
            {
                Enter();
            }
        };
        cell.PointerExited += (_, _) => Leave();
        cell.PointerCanceled += (_, _) => Leave();
        cell.PointerPressed += (_, _) => Motion.Spring(glyph, 0.94);
        cell.PointerReleased += (_, _) => Motion.Spring(glyph, hover.Opacity > 0 ? 1.2 : 1);
        cell.Tapped += (_, _) =>
        {
            if (cell.Tag is (int at, string emoji))
            {
                // The ring, when there is one, goes along.
                if (_emojiSelected >= 0)
                {
                    _emojiSelected = at;
                    RefreshEmojiCells();
                }
                InsertEmoji(emoji);
            }
        };
        cell.RightTapped += (_, args) =>
        {
            if (cell.Tag is (int, string emoji) && Tones() is { Length: > 1 } tones)
            {
                args.Handled = true;
                ShowSkinToneFlyout(cell, _emojiBase.GetValueOrDefault(emoji, emoji), tones);
            }
        };
        Cursors.Hand(cell);
        return cell;
    }

    private void FillEmojiCells(StackPanel line, EmojiLine row)
    {
        for (int index = 0; index < line.Children.Count; index++)
        {
            var cell = (Grid)line.Children[index];
            bool used = row.Heading is null && index < row.Emoji.Length;
            object? shows = used ? (row.First + index, row.Emoji[index]) : null;
            var glyph = (TextBlock)cell.Children[3];
            if (!Equals(cell.Tag, shows))
            {
                // Another one's: not pointed at, whatever the last one was.
                cell.Tag = shows;
                glyph.Text = used ? row.Emoji[index] : "";
                cell.Children[0].Opacity = 0;
                cell.Children[2].Opacity = 0;
                Motion.Cancel(glyph);
                var scale = (ScaleTransform)glyph.RenderTransform;
                scale.ScaleX = scale.ScaleY = 1;
                ToolTipService.SetToolTip(cell, null);
            }
            cell.Children[1].Opacity = used && row.First + index == _emojiSelected ? 1 : 0;
            cell.Visibility = used ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>The marked emoji moved: the rows on screen drawn again.</summary>
    private void RefreshEmojiCells()
    {
        if (_emojiList.ItemsPanelRoot is not Panel panel)
        {
            return;
        }
        foreach (UIElement child in panel.Children)
        {
            if (child is ListViewItem { Content: EmojiLine row, ContentTemplateRoot: Grid { Children.Count: 2 } cells })
            {
                FillEmojiCells((StackPanel)cells.Children[1], row);
            }
        }
    }

    /// <summary>An emoji in each of its skin tones, the one in use ringed.</summary>
    private void ShowSkinToneFlyout(FrameworkElement anchor, string baseEmoji, string[] tones)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var flyout = new Flyout
        {
            Content = row,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top,
            FlyoutPresenterStyle = PanelSurface(10, 4),
        };
        string inUse = PreferredEmoji(baseEmoji);
        foreach (string variant in tones)
        {
            string picked = variant;
            var face = new Grid
            {
                Width = 40,
                Height = 40,
                Children =
                {
                    new Border
                    {
                        CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(2),
                        BorderBrush = ChatAccent.Fill,
                        Opacity = picked == inUse ? 1 : 0,
                    },
                    new TextBlock
                    {
                        Text = picked,
                        FontSize = 24,
                        FontFamily = Res<FontFamily>("EmojiFontFamily") ?? new FontFamily("Segoe UI Emoji"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            };
            Button button = PanelTab.Quiet(face, 40, 7);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, picked);
            button.Click += (_, _) =>
            {
                flyout.Hide();
                if (picked == baseEmoji)
                {
                    _settings.EmojiSkinTones.Remove(baseEmoji);
                }
                else
                {
                    _settings.EmojiSkinTones[baseEmoji] = picked;
                }
                _settings.Save();
                InsertEmoji(picked);
                FillEmoji(toTop: false);
            };
            row.Children.Add(button);
        }
        flyout.Opened += (_, _) => ThemeFlyoutSurface(row);
        flyout.ShowAt(anchor);
    }

    /// <summary>Into the message box where the cursor is; kept among the
    /// recent ones. The picker stays open for more.</summary>
    private void InsertEmoji(string emoji)
    {
        TextBox box = _emojiTarget ?? Composer;
        int at = Math.Clamp(box.SelectionStart, 0, box.Text.Length);
        int length = Math.Clamp(box.SelectionLength, 0, box.Text.Length - at);
        box.Text = box.Text.Remove(at, length).Insert(at, emoji);
        box.SelectionStart = at + emoji.Length;
        box.SelectionLength = 0;
        _settings.RecentEmoji.Remove(emoji);
        _settings.RecentEmoji.Insert(0, emoji);
        if (_settings.RecentEmoji.Count > RecentLimit)
        {
            _settings.RecentEmoji.RemoveRange(RecentLimit, _settings.RecentEmoji.Count - RecentLimit);
        }
        _settings.Save();
    }

    // --- GIFs --------------------------------------------------------------------------

    private TextBox _gifSearch = null!;
    private ScrollViewer _gifScroll = null!;
    private Grid _gifColumns = null!;
    private TextBlock _gifHint = null!;
    private StackPanel _gifKeyAsk = null!;
    private TextBlock _gifKeyWhy = null!;
    private ProgressRing _gifRing = null!;
    private DispatcherTimer? _gifSearchTimer;
    private string _gifQuery = "";
    private int _gifOffset;
    private bool _gifLoading;
    private bool _gifMore;
    private int _gifGeneration;
    private const double GifGap = 6;
    private const double GifWidth = (PickerWidth - GifGap * 2) / 3;

    /// <summary>The GIF tab's strip: GIPHY's trending, and the GIFs in the chats.</summary>
    private enum GifShelf { Trending, Chats }
    private GifShelf _gifShelf;
    private PanelStrip _gifStrip = null!;
    /// <summary>Searches made with a click, at the strip's other end.</summary>
    private readonly List<(Button Chip, TextBlock Said)> _gifChips = new();
    private StackPanel _gifChipRow = null!;
    /// <summary>The line round a picture that is pointed at: light, inside
    /// its edge, on any picture and in either theme.</summary>
    private static readonly SolidColorBrush PictureEdge = new(Windows.UI.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));

    private (Grid Page, Grid Area) BuildGifView()
    {
        _gifSearch = new TextBox { PlaceholderText = Strings.T("Search GIFs via GIPHY") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_gifSearch, Strings.T("Search GIFs via GIPHY"));
        _gifSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _gifSearchTimer.Tick += (_, _) => SearchGifs(_gifSearch.Text.Trim());
        _gifSearch.TextChanged += (_, _) =>
        {
            _gifSearchTimer.Stop();
            // Put there by a click on the strip (shown already), or typed
            // back as it was.
            if (_gifSearch.Text.Trim() != _gifQuery)
            {
                _gifSearchTimer.Start();
            }
        };
        _gifSearch.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                SearchGifs(_gifSearch.Text.Trim());
            }
        };

        // GIPHY's trending (the search's own shelf), then the GIFs in the
        // chats, the one opened first without a key.
        _gifShelf = _settings.GiphyKey.Length > 0 ? GifShelf.Trending : GifShelf.Chats;
        PanelTab Shelf(string name, GifShelf shelf) => new(name, 0, () =>
        {
            _gifShelf = shelf;
            _gifSearch.Text = "";
            SearchGifs("");
        }, words: name);
        _gifChipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (string word in new[] { Strings.T("clapping"), Strings.T("laughing"), Strings.T("yes"), Strings.T("no") })
        {
            var said = new TextBlock { Text = word, FontSize = 12.5 };
            Button chip = PanelTab.Quiet(said, 26, 13);
            chip.Padding = new Thickness(9, 0, 9, 1);
            chip.BorderThickness = new Thickness(1);
            chip.Resources["ButtonBorderBrushPointerOver"] = PanelSearch.Edge;
            chip.Resources["ButtonBorderBrushPressed"] = PanelSearch.Edge;
            chip.Click += (_, _) =>
            {
                // The one searched for already: no longer.
                string asked = _gifQuery == word ? "" : word;
                _gifSearch.Text = asked;
                SearchGifs(asked);
            };
            _gifChips.Add((chip, said));
            _gifChipRow.Children.Add(chip);
        }
        _gifStrip = new PanelStrip(StripHeight, 0, new[]
        {
            Shelf(Strings.T("Trending"), GifShelf.Trending),
            Shelf(Strings.T("From chats"), GifShelf.Chats),
        }, _gifChipRow);

        _gifKeyAsk = GiphyKeyAsk();
        _gifKeyAsk.VerticalAlignment = VerticalAlignment.Top;
        _gifKeyAsk.Margin = new Thickness(PickerSide, 6, PickerSide, 0);

        // Three columns; each GIF goes under the shortest, in its own shape.
        _gifColumns = new Grid
        {
            Width = PickerWidth,
            Margin = new Thickness(PickerSide, 6, PickerSide, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            ColumnSpacing = GifGap,
        };
        for (int column = 0; column < 3; column++)
        {
            _gifColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var stack = new StackPanel { Spacing = GifGap };
            Grid.SetColumn(stack, column);
            _gifColumns.Children.Add(stack);
        }
        _gifScroll = new ScrollViewer { Content = _gifColumns, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _gifScroll.ViewChanged += (_, _) =>
        {
            if (_gifMore && !_gifLoading && _gifScroll.VerticalOffset > _gifScroll.ScrollableHeight - 300)
            {
                _ = LoadGiphyAsync(_gifGeneration, append: true);
            }
        };
        _gifHint = PickerHint();
        _gifRing = new ProgressRing { Width = 28, Height = 28, IsActive = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 84, 0, 0) };
        return PanelPage(_gifSearch, _gifStrip, _gifKeyAsk, _gifScroll, _gifHint, _gifRing);
    }

    /// <summary>What GIPHY is asked for; nothing, the strip's shelf.</summary>
    private void SearchGifs(string words)
    {
        _gifSearchTimer?.Stop();
        _gifQuery = words;
        ShowGifs();
    }

    /// <summary>The clicked search picked out while it is what is shown.
    /// Without a key there is nothing to search with, and no chips.</summary>
    private void MarkGifChips()
    {
        _gifChipRow.Visibility = _settings.GiphyKey.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach ((Button chip, TextBlock said) in _gifChips)
        {
            bool on = said.Text == _gifQuery;
            chip.Background = on ? Res<Brush>("SubtleFillColorSecondaryBrush") : PanelSearch.Ground;
            chip.BorderBrush = on ? PanelSearch.Edge : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            said.Foreground = Res<Brush>(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        }
    }

    /// <summary>GIPHY asks each app for a key of its own: where to make one,
    /// and a box for it. The chats' own GIFs are on their own shelf meanwhile.</summary>
    private StackPanel GiphyKeyAsk()
    {
        var panel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        _gifKeyWhy = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        panel.Children.Add(_gifKeyWhy);
        panel.Children.Add(new HyperlinkButton { Content = "developers.giphy.com", NavigateUri = new Uri("https://developers.giphy.com/dashboard/?create=true"), Padding = new Thickness(0) });
        var box = new TextBox { PlaceholderText = Strings.T("GIPHY API key") };
        box.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                UseGiphyKey(box.Text);
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (box.Text.Trim().Length > 0 && box.Text.Trim() != _settings.GiphyKey)
            {
                UseGiphyKey(box.Text);
            }
        };
        panel.Children.Add(box);
        return panel;
    }

    /// <summary>The key asked for, in the GIFs' place (which would lie over
    /// it, and take its clicks), or the GIFs.</summary>
    private void AskGiphyKey(bool ask, bool rejected = false)
    {
        _gifKeyWhy.Text = rejected
            ? Strings.T("This GIPHY API key was rejected. Create a free key at developers.giphy.com and paste it here.")
            : Strings.T("GIF search needs a GIPHY API key. Create a free key at developers.giphy.com and paste it here. It is saved in your settings.");
        _gifKeyAsk.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
        _gifScroll.Visibility = ask ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UseGiphyKey(string key)
    {
        _settings.GiphyKey = key.Trim();
        _settings.Save();
        if (_settings.GiphyKey.Length > 0)
        {
            _gifShelf = GifShelf.Trending;
        }
        ShowGifs();
        StickerSearchKeyChanged();
    }

    /// <summary>GIF search got (or lost) its key: sticker search asks GIPHY, or not.</summary>
    private void StickerSearchKeyChanged()
    {
        if (_stickerSearch is not null)
        {
            _webQuery = "";
        }
    }

    /// <summary>The key in Settings: hidden until it is asked to be seen, and
    /// where to get one.</summary>
    private FrameworkElement GiphyKeyBox(SettingsPage page)
    {
        var box = new PasswordBox
        {
            Password = _settings.GiphyKey,
            PlaceholderText = Strings.T("GIPHY key"),
            PasswordRevealMode = PasswordRevealMode.Hidden,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Strings.T("GIPHY key"));
        void Keep()
        {
            string key = box.Password.Trim();
            if (key != _settings.GiphyKey)
            {
                _settings.GiphyKey = key;
                _settings.Save();
                StickerSearchKeyChanged();
            }
        }
        box.LostFocus += (_, _) => Keep();
        page.WhenLeft(Keep);
        var holder = new Grid();
        void Show(bool seen)
        {
            box.PasswordRevealMode = seen ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
            holder.Children.Clear();
            holder.Children.Add(InfoPieces.Tool(seen ? FluentIcons.EyeOff : FluentIcons.Eye, Strings.T(seen ? "Hide the key" : "Show the key"), () => Show(!seen), width: 32, height: 32, size: 17, second: true));
        }
        Show(false);
        TextBlock says = SettingsPage.Foot("");
        says.Margin = new Thickness(0, 8, 0, 0);
        says.Inlines.Clear();
        string[] around = Strings.T("Needed to search for GIFs. {0} gives one for free.").Split("{0}");
        var link = new Microsoft.UI.Xaml.Documents.Hyperlink { NavigateUri = new Uri("https://developers.giphy.com/dashboard/?create=true"), UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.None, Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush") };
        link.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "developers.giphy.com" });
        says.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = around[0] });
        says.Inlines.Add(link);
        says.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = around.Length > 1 ? around[1] : "" });
        return new StackPanel { Margin = new Thickness(16, 2, 16, 9), Children = { InfoPieces.TwoEnds(6, box, holder), says } };
    }

    /// <summary>GIPHY's trending or what was searched (without a key, where
    /// to get one), or the chats' own GIFs, by the strip's shelf.</summary>
    private void ShowGifs()
    {
        int generation = ++_gifGeneration;
        ClearGifs();
        _gifOffset = 0;
        _gifMore = false;
        _gifLoading = false;
        _gifRing.IsActive = false;
        _gifScroll.ChangeView(null, 0, null, true);
        _gifHint.Visibility = Visibility.Collapsed;
        bool haveKey = _settings.GiphyKey.Length > 0;
        bool searching = _gifQuery.Length > 0;
        _gifStrip.Mark(searching ? -1 : (int)_gifShelf);
        MarkGifChips();
        // A search is always GIPHY's: the chats' GIFs only on their shelf.
        bool chats = !searching && _gifShelf == GifShelf.Chats;
        AskGiphyKey(!chats && !haveKey);
        if (chats)
        {
            Engine.GetKept("gif");
        }
        else if (haveKey)
        {
            _ = LoadGiphyAsync(generation, append: false);
        }
    }

    private void ClearGifs()
    {
        foreach (StackPanel column in _gifColumns.Children.OfType<StackPanel>())
        {
            foreach (Image image in column.Children.OfType<Grid>().SelectMany(tile => tile.Children.OfType<Image>()))
            {
                image.Source = null;
            }
            column.Children.Clear();
        }
    }

    /// <summary>Moving GIFs hold every frame: let go while the picker is shut.</summary>
    private void ReleaseGifs()
    {
        if (_gifColumns is not null)
        {
            // None on their way come after it either.
            _gifGeneration++;
            _gifLoading = false;
            _gifRing.IsActive = false;
            ClearGifs();
        }
    }

    private void GifHint(string text)
    {
        _gifHint.Text = text;
        _gifHint.Visibility = Visibility.Visible;
    }

    /// <summary>A GIF tile, in its own shape (kept between half and nearly
    /// one and a half times as tall as wide), under the shortest column;
    /// pointed at, its picture comes a little closer inside a light edge.</summary>
    private Grid AddGifTile(ImageSource? picture, double ratio, string? tip, Action send)
    {
        var tile = new Grid
        {
            Height = Math.Min(GifWidth * Math.Clamp(ratio, 0.5, 1.4), 150),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
        };
        var image = new Image
        {
            Source = picture,
            Stretch = Stretch.UniformToFill,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        var edge = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            BorderBrush = PictureEdge,
            Opacity = 0,
        };
        tile.Children.Add(image);
        tile.Children.Add(edge);
        tile.PointerEntered += (_, _) =>
        {
            edge.Opacity = 1;
            Motion.Scale(image, 1.05, still: false);
        };
        void Leave()
        {
            edge.Opacity = 0;
            Motion.Scale(image, 1, still: false);
        }
        tile.PointerExited += (_, _) => Leave();
        tile.PointerCanceled += (_, _) => Leave();
        if (tip is { Length: > 0 })
        {
            ToolTipService.SetToolTip(tile, tip);
        }
        Cursors.Hand(tile);
        tile.Tapped += (_, _) => send();
        StackPanel shortest = _gifColumns.Children.OfType<StackPanel>()
            .OrderBy(column => column.Children.OfType<FrameworkElement>().Sum(child => child.Height + GifGap))
            .First();
        shortest.Children.Add(tile);
        return tile;
    }

    /// <summary>A page of GIPHY's GIFs; more as the grid is scrolled down.</summary>
    private async Task LoadGiphyAsync(int generation, bool append)
    {
        _gifLoading = true;
        _gifRing.IsActive = !append;
        try
        {
            string key = Uri.EscapeDataString(_settings.GiphyKey);
            string language = Uri.EscapeDataString(Strings.Current);
            string url = _gifQuery.Length == 0
                ? $"https://api.giphy.com/v1/gifs/trending?api_key={key}&limit=30&offset={_gifOffset}"
                : $"https://api.giphy.com/v1/gifs/search?api_key={key}&limit=30&offset={_gifOffset}&lang={language}&q={Uri.EscapeDataString(_gifQuery)}";
            using HttpResponseMessage response = await Web.GetAsync(url);
            if (generation != _gifGeneration)
            {
                return;
            }
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                // Rejected: asked for again.
                AskGiphyKey(ask: true, rejected: true);
                return;
            }
            response.EnsureSuccessStatusCode();
            using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (generation != _gifGeneration)
            {
                return;
            }
            var found = json.RootElement.GetProperty("data").EnumerateArray().ToList();
            _gifOffset += found.Count;
            _gifMore = found.Count == 30;
            foreach (JsonElement gif in found)
            {
                AddGiphyTile(gif);
            }
            if (_gifOffset == 0)
            {
                GifHint(_gifQuery.Length > 0 ? Strings.T("No GIFs found.") : Strings.T("Search for a GIF or browse trending results."));
            }
        }
        catch (Exception error)
        {
            if (generation == _gifGeneration && !append)
            {
                GifHint(Strings.F($"GIPHY couldn't be reached: {error.Message}"));
            }
        }
        finally
        {
            // Else a newer search is loading, or the panel is shut.
            if (generation == _gifGeneration)
            {
                _gifLoading = false;
                _gifRing.IsActive = false;
            }
        }
    }

    private void AddGiphyTile(JsonElement gif)
    {
        if (!gif.TryGetProperty("images", out JsonElement images))
        {
            return;
        }
        // The small moving preview for the picker; the MP4 and its first
        // frame for sending.
        JsonElement small = images.TryGetProperty("fixed_width_small", out JsonElement s) ? s
            : images.TryGetProperty("fixed_height_small", out JsonElement hs) ? hs
            : images.GetProperty("fixed_height");
        string preview = small.TryGetProperty("url", out JsonElement u) ? u.GetString() ?? "" : "";
        double width = double.TryParse(small.GetProperty("width").GetString(), out double w) ? w : 100;
        double height = double.TryParse(small.GetProperty("height").GetString(), out double h) ? h : 100;
        JsonElement full = images.TryGetProperty("original", out JsonElement o) ? o : small;
        string mp4 = full.TryGetProperty("mp4", out JsonElement m) ? m.GetString() ?? "" : "";
        if (mp4.Length == 0 && images.TryGetProperty("fixed_height", out JsonElement fixedHeight) && fixedHeight.TryGetProperty("mp4", out JsonElement m2))
        {
            mp4 = m2.GetString() ?? "";
        }
        string still = images.TryGetProperty("original_still", out JsonElement st) && st.TryGetProperty("url", out JsonElement su) ? su.GetString() ?? "" : "";
        string title = gif.TryGetProperty("title", out JsonElement t) ? t.GetString() ?? "" : "";
        if (preview.Length == 0 || mp4.Length == 0)
        {
            return;
        }
        int fullWidth = int.TryParse(full.TryGetProperty("width", out JsonElement fw) ? fw.GetString() : null, out int fwv) ? fwv : (int)width;
        int fullHeight = int.TryParse(full.TryGetProperty("height", out JsonElement fh) ? fh.GetString() : null, out int fhv) ? fhv : (int)height;
        AddGifTile(new BitmapImage(new Uri(preview)), height / Math.Max(1, width), title,
            () => _ = SendGiphyAsync(mp4, still, fullWidth, fullHeight));
    }

    /// <summary>A GIPHY GIF sent as WhatsApp sends GIFs: its MP4, playing
    /// silently on a loop, with its first frame as the preview.</summary>
    private async Task SendGiphyAsync(string mp4, string still, int width, int height)
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        string? reply = ReplyId();
        _panel?.Hide();
        Toast(Strings.T("Sending GIF…"), ToastKind.Info);
        try
        {
            Directory.CreateDirectory(App.Outbox);
            string path = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".mp4");
            byte[] video = await Web.GetByteArrayAsync(mp4);
            await File.WriteAllBytesAsync(path, video);
            string thumb = "";
            if (still.Length > 0)
            {
                try
                {
                    byte[] frame = await Web.GetByteArrayAsync(still);
                    using var input = new InMemoryRandomAccessStream();
                    await input.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(frame));
                    input.Seek(0);
                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
                    (uint thumbWidth, uint thumbHeight) = Fit(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, ThumbSide);
                    using var small = new InMemoryRandomAccessStream();
                    await Encode(decoder, small, thumbWidth, thumbHeight, 0.6);
                    var bytes = new byte[small.Size];
                    small.Seek(0);
                    await small.AsStreamForRead().ReadExactlyAsync(bytes);
                    thumb = Convert.ToBase64String(bytes);
                }
                catch (Exception)
                {
                    // No preview: it is sent all the same.
                }
            }
            Engine.SendMedia(new JsonObject
            {
                ["cmd"] = "send_media",
                ["chat"] = chat.Id,
                ["kind"] = "video",
                ["path"] = path,
                ["mimetype"] = "video/mp4",
                ["width"] = width,
                ["height"] = height,
                ["thumb"] = thumb,
                ["gif"] = true,
                ["reply_to"] = reply,
            });
            if (reply is not null && _open?.Id == chat.Id && ReplyId() == reply)
            {
                CancelReply();
            }
        }
        catch (Exception error)
        {
            Toast(Strings.F($"The GIF couldn't be sent: {error.Message}"), ToastKind.Error);
        }
    }

    /// <summary>The chats' own GIFs, from a "kept" event (shown while there
    /// is no GIPHY key).</summary>
    private void ChatGifsArrived(JsonElement items)
    {
        if (_panelPages[1] is null || !_panelOpen || _gifQuery.Length > 0 || _gifShelf != GifShelf.Chats)
        {
            return;
        }
        ClearGifs();
        int count = 0;
        foreach (JsonElement item in items.EnumerateArray())
        {
            string chat = item.GetProperty("chat").GetString() ?? "";
            string id = item.GetProperty("id").GetString() ?? "";
            byte[] thumb = Convert.FromBase64String(item.GetProperty("thumb").GetString() ?? "");
            AddGifTile(thumb.Length > 0 ? Pictures.FromBytes(thumb) : null, 0.75, null, () => SendKept(chat, id));
            count++;
        }
        if (count == 0)
        {
            GifHint(Strings.T("GIFs from your chats appear here."));
        }
    }

    private void SendKept(string fromChat, string fromId)
    {
        if (_open is null)
        {
            return;
        }
        Engine.SendAgain(_open.Id, fromChat, fromId, ReplyId());
        CancelReply();
        _panel?.Hide();
    }

    /// <summary>The "kept" event: the stickers or GIFs in the chats.</summary>
    private void KeptArrived(JsonElement json)
    {
        if (json.GetProperty("kind").GetString() != "gif")
        {
            StickersArrived(json.GetProperty("items"));
            return;
        }
        if (_panel is null)
        {
            return;
        }
        ChatGifsArrived(json.GetProperty("items"));
    }

    // --- stickers ----------------------------------------------------------------------

    /// <summary>The shelves along the top: Recent (sent), Favourites and
    /// Received.</summary>
    private enum Shelf { Recent, Favourites, Received }

    /// <summary>A sticker for the panel: where it is (a chat's message, or
    /// "stickers" for one the phone knows by its file alone: its recent
    /// ones and its favourites), and when it was last sent by us (Used) and
    /// to us (Got), each shelf's order.</summary>
    private sealed partial record StickerItem(string Chat, string Id, string Path, string ThumbPath, string Hash, bool Favorite, string Emojis, string Label, bool Sent, bool Received, long Used, long Got, bool Sound = false);

    private const int StickerColumns = 5;
    private const double StickerGap = 5;
    private const double StickerCell = (PickerWidth - StickerGap * (StickerColumns - 1)) / StickerColumns;

    private TextBox _stickerSearch = null!;
    private DispatcherTimer? _stickerSearchTimer;
    private GridView _stickerGrid = null!;
    private TextBlock _stickerHint = null!;
    private PanelStrip _stickerStrip = null!;
    private Shelf _shelf = Shelf.Recent;
    private List<StickerItem> _stickers = new();
    private readonly HashSet<(string, string)> _stickerIds = new();
    /// <summary>The favourites, by their files' hashes: what a tile's star
    /// goes by, so that one made a favourite changes that star alone and the
    /// grid stays where it is.</summary>
    private readonly HashSet<string> _stickerFavourites = new();
    private bool _stickersLoaded;
    /// <summary>Sticker tiles waiting for their file, by (chat, id).</summary>
    private readonly Dictionary<(string, string), (Image Image, Border Placeholder)> _panelWaiting = new();
    /// <summary>Stickers whose file couldn't be had or shown: left out, as
    /// sending one again sends a sticker phones can't open (and some crash on).</summary>
    private readonly HashSet<(string, string)> _deadStickers = new();
    private readonly HashSet<(string, string)> _stickerRetried = new();
    /// <summary>Stickers whose picture has shown: only these can be sent.</summary>
    private readonly HashSet<(string, string)> _shownStickers = new();
    /// <summary>Sticker files known by (chat, id): updated in place as files
    /// arrive so the grid never has to tear down its tiles.</summary>
    private readonly Dictionary<(string, string), string> _stickerFiles = new();
    /// <summary>Small static WebP thumbnails by (chat, id), preferred over full
    /// 512×512 (often animated) sticker files for instant grid rendering.</summary>
    private readonly Dictionary<(string, string), string> _stickerThumbs = new();
    /// <summary>Paths whose cached BitmapImage has already fired ImageOpened.</summary>
    private readonly HashSet<string> _stickerOpened = new();
    /// <summary>Single animated sticker preview currently playing under the cursor.</summary>
    private StickerAnimation? _hoverStickerAnim;
    private Image? _hoverStickerImage;
    private string? _hoverStickerStaticPath;

    private (Grid Page, Grid Area) BuildStickerView()
    {
        // Past the user's own, WhatsApp's sticker store and GIPHY's are
        // searched.
        _stickerSearch = new TextBox { PlaceholderText = Strings.T("Search stickers") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stickerSearch, Strings.T("Search stickers"));
        _stickerSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _stickerSearchTimer.Tick += (_, _) =>
        {
            _stickerSearchTimer.Stop();
            FillStickers();
        };
        _stickerSearch.TextChanged += (_, _) =>
        {
            _stickerSearchTimer.Stop();
            if (_stickerSearch.Text.Length == 0)
            {
                FillStickers();
            }
            else
            {
                _stickerSearchTimer.Start();
            }
        };

        // The shelves, and making one at the strip's other end.
        PanelTab On(string name, Shelf shelf) => new(name, 0, () =>
        {
            _stickerSearchTimer.Stop();
            _shelf = shelf;
            _stickerSearch.Text = "";
            FillStickers();
        }, words: name);
        var make = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        make.Children.Add(PanelIcons.Make(PanelIcons.Plus, 17, 1.8, out Microsoft.UI.Xaml.Shapes.Path plus));
        plus.Stroke = Res<Brush>("TextFillColorPrimaryBrush");
        make.Children.Add(new TextBlock { Text = Strings.T("Create"), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        Button create = PanelTab.Quiet(make, 30, 6);
        create.Padding = new Thickness(7, 0, 10, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(create, Strings.T("Create a sticker"));
        create.Click += (_, _) => ShowStickerMakers(create);
        _stickerStrip = new PanelStrip(StripHeight, 0, new[]
        {
            On(Strings.T("Recent"), Shelf.Recent),
            On(Strings.T("Favourites"), Shelf.Favourites),
            On(Strings.T("Received"), Shelf.Received),
        }, create);
        _stickerStrip.Mark(0);

        // No ListView scrolling placeholders, as on the emoji grid: each tile
        // has its own soft one while its picture loads.
        _stickerGrid = new GridView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            ShowsScrollingPlaceholders = false,
            Padding = new Thickness(PickerSide, 6, 0, 10 - StickerGap),
            ItemsPanel = Xaml.Load<ItemsPanelTemplate>(
                "<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
                FormattableString.Invariant($"<ItemsWrapGrid Orientation=\"Horizontal\" MaximumRowsOrColumns=\"{StickerColumns}\" ItemWidth=\"{StickerCell + StickerGap}\" ItemHeight=\"{StickerCell + StickerGap}\" />") +
                "</ItemsPanelTemplate>"),
        };
        // A tile per sticker (see StickerTile): the soft ground it loads on,
        // its picture, as large as the tile and rounded at the corners (which
        // softens a photo's and leaves a cut-out's alone), and the star that
        // makes it a favourite.
        _stickerGrid.ItemTemplate = Xaml.Load<DataTemplate>(
            "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            FormattableString.Invariant($"<Grid Width=\"{StickerCell}\" Height=\"{StickerCell}\" Background=\"Transparent\">") +
            "<Border CornerRadius=\"8\" Background=\"{ThemeResource SubtleFillColorSecondaryBrush}\" />" +
            "<Border CornerRadius=\"8\" RenderTransformOrigin=\"0.5,0.5\">" +
            "<Border.RenderTransform><ScaleTransform ScaleX=\"1\" ScaleY=\"1\" /></Border.RenderTransform>" +
            "<Image Stretch=\"Uniform\" /></Border>" +
            "<Button Width=\"26\" Height=\"26\" MinWidth=\"0\" MinHeight=\"0\" Padding=\"0\" Margin=\"0,3,3,0\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" " +
            "CornerRadius=\"6\" BorderThickness=\"0\" Background=\"#A6000000\" Opacity=\"0\" IsHitTestVisible=\"False\" AllowFocusOnInteraction=\"False\" /></Grid>" +
            "</DataTemplate>");
        _stickerGrid.ContainerContentChanging += StickerContainerChanging;
        var item = new Style(typeof(GridViewItem));
        item.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        item.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, StickerGap, StickerGap)));
        item.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        item.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        item.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        _stickerGrid.ItemContainerStyle = item;
        _stickerGrid.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        _stickerGrid.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is not StickerItem sticker || !_shownStickers.Contains((sticker.Chat, sticker.Id)))
            {
                return;
            }
            // One found on WhatsApp's sticker store or GIPHY: sent its own way.
            if (_webStickerSends.TryGetValue((sticker.Chat, sticker.Id), out Action? send))
            {
                send();
            }
            else
            {
                SendKept(sticker.Chat, sticker.Id);
            }
        };
        _stickerHint = PickerHint();
        return PanelPage(_stickerSearch, _stickerStrip, _stickerGrid, _stickerHint);
    }

    /// <summary>What a sticker can be made from, under the strip's Create.</summary>
    private void ShowStickerMakers(FrameworkElement anchor)
    {
        var rows = new StackPanel { Width = 262 };
        var flyout = new Flyout
        {
            Content = rows,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = PanelSurface(10, 4),
        };
        void Add(string icon, string title, string what, Action make)
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = title, FontSize = 14 });
            words.Children.Add(new TextBlock
            {
                Text = what,
                FontSize = 12,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var face = new Grid { ColumnSpacing = 12 };
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            face.Children.Add(PanelIcons.Make(icon, 20, 1.6, out Microsoft.UI.Xaml.Shapes.Path line));
            line.Stroke = Res<Brush>("TextFillColorPrimaryBrush");
            Grid.SetColumn(words, 1);
            face.Children.Add(words);
            Button row = PanelTab.Quiet(face, 52, 6);
            row.Padding = new Thickness(10, 0, 10, 0);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
            row.Click += (_, _) =>
            {
                flyout.Hide();
                _panel?.Hide();
                make();
            };
            rows.Children.Add(row);
        }
        Add(PanelIcons.Photo, Strings.T("From a photo"), Strings.T("Crop it, or fit all of it in"), () => _ = OpenStickerMakerAsync(StickerPickerKind.Photo));
        Add(PanelIcons.Video, Strings.T("From a video or GIF"), Strings.T("Moving, with its sound if you like"), () => _ = OpenStickerMakerAsync(StickerPickerKind.Animated));
        Add(PanelIcons.Clipboard, Strings.T("From clipboard"), Strings.T("The picture you copied"), () => _ = OpenStickerMakerFromClipboardAsync());
        flyout.Opened += (_, _) => ThemeFlyoutSurface(rows);
        flyout.ShowAt(anchor);
    }

    private string StickerDisplayPath(StickerItem sticker)
    {
        (string, string) key = (sticker.Chat, sticker.Id);
        if (_stickerThumbs.TryGetValue(key, out string? thumb))
        {
            if (thumb.Length > 0)
            {
                return thumb;
            }
        }
        else if (sticker.ThumbPath.Length > 0)
        {
            return sticker.ThumbPath;
        }
        if (_stickerFiles.TryGetValue(key, out string? file) && file.Length > 0)
        {
            return file;
        }
        return sticker.Path;
    }

    private void StickersArrived(JsonElement items)
    {
        _stickersLoaded = true;
        _stickersAskedAt = Environment.TickCount64;
        _stickers = items.EnumerateArray().Select(item => new StickerItem(
            item.GetProperty("chat").GetString() ?? "",
            item.GetProperty("id").GetString() ?? "",
            item.GetProperty("path").GetString() ?? "",
            item.TryGetProperty("thumb_path", out JsonElement thumbPath) ? thumbPath.GetString() ?? "" : "",
            item.TryGetProperty("hash", out JsonElement hash) ? hash.GetString() ?? "" : "",
            item.TryGetProperty("favorite", out JsonElement favorite) && favorite.GetBoolean(),
            item.TryGetProperty("emojis", out JsonElement emojis) ? emojis.GetString() ?? "" : "",
            item.TryGetProperty("label", out JsonElement label) ? label.GetString() ?? "" : "",
            !item.TryGetProperty("sent", out JsonElement sent) || sent.GetBoolean(),
            !item.TryGetProperty("received", out JsonElement received) || received.GetBoolean(),
            item.TryGetProperty("used", out JsonElement used) ? used.GetInt64() : 0,
            item.TryGetProperty("got", out JsonElement got) ? got.GetInt64() : 0,
            item.TryGetProperty("sound", out JsonElement sound) && sound.GetBoolean())).ToList();
        _stickerFavourites.Clear();
        _stickerFavourites.UnionWith(_stickers.Where(sticker => sticker.Favorite && sticker.Hash.Length > 0).Select(sticker => sticker.Hash));
        _stickerIds.Clear();
        foreach (StickerItem sticker in _stickers)
        {
            (string, string) key = (sticker.Chat, sticker.Id);
            _stickerIds.Add(key);
            if (sticker.Path.Length > 0)
            {
                _stickerFiles[key] = sticker.Path;
            }
            if (sticker.ThumbPath.Length > 0)
            {
                _stickerThumbs[key] = sticker.ThumbPath;
            }
            string displayPath = StickerDisplayPath(sticker);
            if (displayPath.Length > 0
                && _panelWaiting.Remove(key, out var waiting)
                && waiting.Image.Tag is StickerItem shown && shown.Chat == sticker.Chat && shown.Id == sticker.Id)
            {
                ShowStickerImage(waiting.Image, waiting.Placeholder, sticker, displayPath);
            }
        }
        WarmStickerPictures();
        // Only fill the grid while the Stickers tab is actually open on screen.
        if (_panelOpen && _panelTab == 2 && _stickerGrid is not null)
        {
            FillStickers();
        }
    }

    /// <summary>Pre-creates BitmapImage entries for the first visible screen of
    /// Recent and Favourites so opening the sticker panel paints immediately.</summary>
    private void WarmStickerPictures()
    {
        IEnumerable<StickerItem> top = _stickers
            .Where(s => s.Sent && !_deadStickers.Contains((s.Chat, s.Id)))
            .OrderByDescending(s => s.Used)
            .Take(25)
            .Concat(_stickers.Where(s => s.Favorite && !_deadStickers.Contains((s.Chat, s.Id))).Take(25));
        var warmed = new HashSet<string>();
        foreach (StickerItem sticker in top)
        {
            string displayPath = StickerDisplayPath(sticker);
            if (displayPath.Length > 0 && warmed.Add(displayPath) && !_stickerPictures.ContainsKey(displayPath))
            {
                try
                {
                    _ = StickerPicture(displayPath);
                }
                catch (Exception)
                {
                    // Handled cleanly if opened in a tile.
                }
            }
        }
    }

    private bool _stickersPreloaded;

    /// <summary>The stickers asked for once WinZap is connected: the engine
    /// fetches the first files of each shelf then, so the panel opens on
    /// pictures at once, and each opening after only freshens them.</summary>
    private void PreloadStickers()
    {
        if (_stickersPreloaded)
        {
            return;
        }
        _stickersPreloaded = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            // Short pause so the first chat list frame paints first.
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            if (!_stickersLoaded)
            {
                _stickersAskedAt = Environment.TickCount64;
                Engine.GetKept("sticker");
            }
        });
    }

    private static bool SameStickerOrder(IList<StickerItem> shown, IList<StickerItem> next)
    {
        if (shown.Count != next.Count)
        {
            return false;
        }
        for (int index = 0; index < shown.Count; index++)
        {
            StickerItem a = shown[index];
            StickerItem b = next[index];
            if (a.Chat != b.Chat || a.Id != b.Id || a.Label != b.Label || a.Sound != b.Sound)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The shelf's stickers, or what the search finds in all of
    /// them (by emoji, its name, or the sticker's description).</summary>
    private void FillStickers()
    {
        if (_stickerGrid is null)
        {
            return;
        }
        StopHoverStickerAnim();
        string query = _stickerSearch.Text.Trim();
        _stickerStrip.Mark(query.Length > 0 ? -1 : (int)_shelf);
        IEnumerable<StickerItem> shown = _stickers.Where(sticker => !_deadStickers.Contains((sticker.Chat, sticker.Id)));
        if (query.Length > 0)
        {
            shown = shown.Where(sticker => sticker.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || sticker.Emojis.Contains(query, StringComparison.Ordinal)
                || (sticker.Emojis.Length > 0
                    && sticker.Emojis.EnumerateRunes().Any(rune => (EmojiName(rune.ToString()) ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))));
        }
        else
        {
            // Recent by when we (or the phone) last sent each, Received by
            // when each last came, as WhatsApp orders them.
            shown = _shelf switch
            {
                Shelf.Favourites => shown.Where(sticker => sticker.Favorite),
                Shelf.Received => shown.Where(sticker => sticker.Received).OrderByDescending(sticker => sticker.Got),
                _ => shown.Where(sticker => sticker.Sent).OrderByDescending(sticker => sticker.Used),
            };
        }
        List<StickerItem> list = shown.ToList();
        // Searching: WhatsApp's sticker store's and GIPHY's after the user's
        // own, once they answer.
        WebStickersFor(query);
        if (query.Length > 0)
        {
            list.AddRange(_webStickers.Where(sticker => !_deadStickers.Contains((sticker.Chat, sticker.Id))));
        }
        // The same stickers in the same order (even if paths arrived in the
        // background): leave the grid's containers alone, no teardown or flash.
        if (_stickerGrid.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<StickerItem> tiles
            || !SameStickerOrder(tiles, list))
        {
            // The one pointed at goes from under the pointer with the rest.
            LeaveSticker();
            tiles = new System.Collections.ObjectModel.ObservableCollection<StickerItem>(list);
            _stickerGrid.ItemsSource = tiles;
        }
        _stickerHint.Text = query.Length > 0 ? (_webSearching ? Strings.T("Searching…") : Strings.T("No stickers match your search."))
            : !_stickersLoaded ? Strings.T("Loading your stickers…")
            : _shelf switch
            {
                Shelf.Favourites => Strings.T("Right-click any sticker to add it to your favourites. They stay in sync with your phone."),
                Shelf.Received => Strings.T("Stickers people send you appear here."),
                _ => Strings.T("Stickers you send appear here."),
            };
        _stickerHint.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A sticker made a favourite, or not one any more, here or on
    /// its card: the panel reads its stickers again the next time it opens.</summary>
    private void SetStickerFavourite(string hash, bool on)
    {
        if (on)
        {
            _stickerFavourites.Add(hash);
        }
        else
        {
            _stickerFavourites.Remove(hash);
        }
        Engine.SetFavoriteSticker(hash, on);
        _stickersAskedAt = 0;
    }

    private void ToggleStickerFavorite(StickerItem sticker)
    {
        bool on = !IsFavourite(sticker);
        SetStickerFavourite(sticker.Hash, on);
        int at = _stickers.FindIndex(known => known.Chat == sticker.Chat && known.Id == sticker.Id);
        if (at >= 0)
        {
            _stickers[at] = _stickers[at] with { Favorite = on };
        }
        // Off its shelf, the others where they are.
        if (!on && _shelf == Shelf.Favourites && _stickerSearch.Text.Trim().Length == 0
            && _stickerGrid.ItemsSource is System.Collections.ObjectModel.ObservableCollection<StickerItem> tiles
            && tiles.FirstOrDefault(shown => shown.Chat == sticker.Chat && shown.Id == sticker.Id) is { } gone)
        {
            LeaveSticker();
            tiles.Remove(gone);
        }
        FillStickers();
    }

    private bool IsFavourite(StickerItem sticker) => _stickerFavourites.Contains(sticker.Hash);

    private void StartHoverStickerAnim(Image image, StickerItem sticker)
    {
        StopHoverStickerAnim();
        if (IsWebSticker(sticker))
        {
            // A preview from the web: GIPHY's moves already, WhatsApp's is still.
            return;
        }
        (string, string) key = (sticker.Chat, sticker.Id);
        string fullPath = _stickerFiles.TryGetValue(key, out string? saved) && saved.Length > 0 ? saved : sticker.Path;
        if (fullPath.Length == 0 || !StickerAnimation.IsAnimated(fullPath))
        {
            return;
        }
        int side = (int)Math.Ceiling(StickerCell * Math.Clamp(MessageItem.PixelsPerPoint, 1, 3));
        _hoverStickerImage = image;
        _hoverStickerStaticPath = StickerDisplayPath(sticker);
        _hoverStickerAnim = new StickerAnimation(fullPath, side, source =>
        {
            if (ReferenceEquals(_hoverStickerImage, image))
            {
                image.Source = source;
            }
        });
        _hoverStickerAnim.Play();
    }

    /// <summary>Puts the tile pointed at back as it was.</summary>
    private Action? _leaveSticker;

    /// <summary>The stickers go from under the pointer, which the tile it was
    /// over isn't told: else it stays as pointed at, its sound's mark moving,
    /// until the pointer comes by it again.</summary>
    private void LeaveSticker()
    {
        _leaveSticker?.Invoke();
        StopHoverStickerAnim();
    }

    private void StopHoverStickerAnim()
    {
        StickerAnimation? anim = _hoverStickerAnim;
        Image? image = _hoverStickerImage;
        string? staticPath = _hoverStickerStaticPath;
        _hoverStickerAnim = null;
        _hoverStickerImage = null;
        _hoverStickerStaticPath = null;
        anim?.Release();
        if (image is not null && image.Tag is StickerItem && !string.IsNullOrEmpty(staticPath))
        {
            try
            {
                image.Source = StickerPicture(staticPath);
            }
            catch (Exception)
            {
                // Ignore if recycled or evicted.
            }
        }
    }

    /// <summary>One tile's parts, found once and kept with it (tiles are
    /// reused as the grid scrolls).</summary>
    private sealed class StickerTile
    {
        public required Border Placeholder { get; init; }
        public required Border Frame { get; init; }
        public required Image Image { get; init; }
        public required Button Star { get; init; }
        public required Microsoft.UI.Xaml.Shapes.Path StarLine { get; init; }
        /// <summary>Made for the first sound sticker the tile shows.</summary>
        public SoundMark? Sound { get; set; }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Grid, StickerTile> _stickerTiles = new();

    private static readonly SolidColorBrush StarOutline = new(Microsoft.UI.Colors.White);

    /// <summary>The star in a tile's corner, only while the tile is pointed
    /// at: an outline, or for a favourite filled in the chat's colour (as it
    /// is on dark: the star always lies on it).</summary>
    private void ShowStar(StickerTile tile, StickerItem sticker, bool hovered)
    {
        // One from the web isn't the user's: nothing to make a favourite of
        // until it's sent.
        bool shown = hovered && !IsWebSticker(sticker);
        tile.Star.Opacity = shown ? 1 : 0;
        tile.Star.IsHitTestVisible = shown;
        if (!shown)
        {
            return;
        }
        bool favourite = IsFavourite(sticker);
        Brush ink = favourite ? new SolidColorBrush(ChatAccent.Palette.Fill(ElementTheme.Dark)) : StarOutline;
        tile.StarLine.Stroke = ink;
        tile.StarLine.Fill = favourite ? ink : null;
        string what = favourite ? Strings.T("Remove from favourites") : Strings.T("Add to favourites");
        ToolTipService.SetToolTip(tile.Star, what);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile.Star, what);
    }

    private void ShowStickerImage(Image image, Border placeholder, StickerItem sticker, string displayPath)
    {
        try
        {
            placeholder.Opacity = _stickerOpened.Contains(displayPath) ? 0 : 1;
            image.Source = StickerPicture(displayPath);
            if (_stickerOpened.Contains(displayPath))
            {
                _shownStickers.Add((sticker.Chat, sticker.Id));
            }
        }
        catch (Exception)
        {
            DropSticker(sticker.Chat, sticker.Id);
        }
    }

    /// <summary>A sticker tile comes on screen (its picture, from those
    /// decoded lately or its file; asked for when not downloaded yet) or
    /// goes (its picture let go).</summary>
    private void StickerContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not Grid root)
        {
            return;
        }
        if (!_stickerTiles.TryGetValue(root, out StickerTile? tile))
        {
            if (args.InRecycleQueue
                || root.Children is not [Border ground, Border { Child: Image picture } frame, Button star, ..])
            {
                return;
            }
            tile = WireStickerTile(root, ground, frame, picture, star);
            _stickerTiles.Add(root, tile);
        }
        (Image image, Border placeholder) = (tile.Image, tile.Placeholder);
        Motion.Scale(tile.Frame, 1, still: true);
        tile.Star.Opacity = 0;
        tile.Star.IsHitTestVisible = false;
        tile.Sound?.Play(false);
        if (args.InRecycleQueue)
        {
            if (ReferenceEquals(_hoverStickerImage, image))
            {
                StopHoverStickerAnim();
            }
            image.Source = null;
            image.Tag = null;
            placeholder.Opacity = 0;
            return;
        }
        if (args.Item is not StickerItem sticker)
        {
            return;
        }
        image.Tag = sticker;
        if (sticker.Sound && tile.Sound is null)
        {
            tile.Sound = new SoundMark(20);
            tile.Sound.View.HorizontalAlignment = HorizontalAlignment.Left;
            tile.Sound.View.VerticalAlignment = VerticalAlignment.Top;
            tile.Sound.View.Margin = new Thickness(4, 4, 0, 0);
            root.Children.Add(tile.Sound.View);
        }
        if (tile.Sound is { } mark)
        {
            mark.View.Visibility = sticker.Sound ? Visibility.Visible : Visibility.Collapsed;
        }
        ToolTipService.SetToolTip(root, sticker.Label.Length > 0 ? sticker.Label : null);
        (string, string) key = (sticker.Chat, sticker.Id);
        string displayPath = StickerDisplayPath(sticker);
        if (displayPath.Length > 0)
        {
            ShowStickerImage(image, placeholder, sticker, displayPath);
        }
        else
        {
            // Not downloaded yet: show soft placeholder, fetch in the fast sticker lane.
            image.Source = null;
            placeholder.Opacity = 1;
            _panelWaiting[key] = (image, placeholder);
            Engine.GetMedia(sticker.Chat, sticker.Id, auto: true);
        }
    }

    private StickerTile WireStickerTile(Grid root, Border placeholder, Border frame, Image image, Button starButton)
    {
        starButton.Content = PanelIcons.Make(PanelIcons.Star, 16, 1.8, out Microsoft.UI.Xaml.Shapes.Path starLine);
        starButton.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) };
        // Dark whatever is behind it, pointed at too.
        starButton.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD0, 0, 0, 0));
        starButton.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0, 0, 0));
        Cursors.Hand(starButton);
        var tile = new StickerTile { Placeholder = placeholder, Frame = frame, Image = image, Star = starButton, StarLine = starLine };
        Action? gone = null;
        gone = () => Leave(still: true);
        root.PointerEntered += (_, _) =>
        {
            _leaveSticker = gone;
            Motion.Scale(frame, 1.06, still: false);
            if (image.Tag is StickerItem hovered)
            {
                ShowStar(tile, hovered, hovered: true);
                if (hovered.Sound)
                {
                    tile.Sound?.Play(Motion.Enabled);
                }
                StartHoverStickerAnim(image, hovered);
            }
        };
        void Leave(bool still)
        {
            if (ReferenceEquals(_leaveSticker, gone))
            {
                _leaveSticker = null;
            }
            Motion.Scale(frame, 1, still);
            tile.Sound?.Play(false);
            if (ReferenceEquals(_hoverStickerImage, image))
            {
                StopHoverStickerAnim();
            }
            if (image.Tag is StickerItem left)
            {
                ShowStar(tile, left, hovered: false);
            }
        }
        root.PointerExited += (_, _) => Leave(still: false);
        root.PointerCanceled += (_, _) => Leave(still: false);
        starButton.Click += (_, _) =>
        {
            if (image.Tag is StickerItem sticker)
            {
                ToggleStickerFavorite(sticker);
                // Still there, and pointed at still.
                if (ReferenceEquals(image.Tag, sticker))
                {
                    ShowStar(tile, sticker, hovered: true);
                }
            }
        };
        image.ImageOpened += (_, _) =>
        {
            placeholder.Opacity = 0;
            string openedKey = StickerUriKey((image.Source as BitmapImage)?.UriSource);
            if (openedKey.Length > 0)
            {
                _stickerOpened.Add(openedKey);
            }
            if (image.Tag is StickerItem shown)
            {
                _shownStickers.Add((shown.Chat, shown.Id));
            }
        };
        image.ImageFailed += (_, _) =>
        {
            if (image.Tag is StickerItem broken)
            {
                (string, string) key = (broken.Chat, broken.Id);
                string failedPath = StickerUriKey((image.Source as BitmapImage)?.UriSource);
                if (failedPath.Length > 0 && _stickerPictures.Remove(failedPath, out var stale))
                {
                    _stickerPictureOrder.Remove(stale.Node);
                    _stickerOpened.Remove(failedPath);
                }
                // Web/store/GIPHY stickers aren't archived in the engine: drop the broken tile
                // instead of falling through to local-file fallbacks or Engine.GetMedia.
                if (IsWebSticker(broken))
                {
                    DropSticker(broken.Chat, broken.Id);
                    return;
                }
                // If the thumbnail file was missing/corrupt, fall back to the full sticker file first.
                if (failedPath.Length > 0
                    && ((_stickerThumbs.TryGetValue(key, out string? savedThumb) && savedThumb == failedPath)
                        || broken.ThumbPath == failedPath))
                {
                    _stickerThumbs[key] = "";
                }
                string fullPath = _stickerFiles.TryGetValue(key, out string? savedFile) ? savedFile : broken.Path;
                if (fullPath.Length > 0 && fullPath != failedPath)
                {
                    ShowStickerImage(image, placeholder, broken, fullPath);
                    return;
                }
                // Otherwise re-download at most once this session, else drop the sticker.
                _stickerFiles.Remove(key);
                if (_stickerRetried.Add(key))
                {
                    placeholder.Opacity = 1;
                    _panelWaiting[key] = (image, placeholder);
                    Engine.GetMedia(broken.Chat, broken.Id, auto: true);
                }
                else
                {
                    DropSticker(broken.Chat, broken.Id);
                }
            }
        };
        // Right-click: favourite or not.
        root.ContextRequested += (_, args) =>
        {
            if (image.Tag is not StickerItem sticker || IsWebSticker(sticker))
            {
                return;
            }
            args.Handled = true;
            var menu = OverPopup(WindowMenu());
            bool favourite = IsFavourite(sticker);
            menu.Items.Add(MenuItem(favourite ? Strings.T("Remove from favourites") : Strings.T("Add to favourites"), favourite ? "\uE8D9" : "\uE734", () => ToggleStickerFavorite(sticker)));
            menu.ShowAt(root);
        };
        return tile;
    }

    private static string StickerUriKey(Uri? uri) =>
        uri is null ? "" : uri.IsFile ? uri.LocalPath : uri.AbsoluteUri;

    /// <summary>Sticker pictures decoded lately (LRU), by file: the panel shows
    /// them again at once, without reading and decoding the file.</summary>
    private readonly Dictionary<string, (BitmapImage Image, LinkedListNode<string> Node)> _stickerPictures = new();
    private readonly LinkedList<string> _stickerPictureOrder = new();
    private const int StickerPicturesKept = 240;

    /// <summary>Evicts web/GIPHY sticker previews from the LRU cache when the
    /// picker closes so animated GIF frames don't stay pinned in memory.</summary>
    private void ReleaseWebStickerPictures()
    {
        var webKeys = _stickerPictures.Keys
            .Where(path => path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (string key in webKeys)
        {
            if (_stickerPictures.Remove(key, out var entry))
            {
                _stickerPictureOrder.Remove(entry.Node);
                _stickerOpened.Remove(key);
            }
        }
    }

    private BitmapImage StickerPicture(string path)
    {
        if (_stickerPictures.TryGetValue(path, out (BitmapImage Image, LinkedListNode<string> Node) kept))
        {
            _stickerPictureOrder.Remove(kept.Node);
            _stickerPictureOrder.AddLast(kept.Node);
            return kept.Image;
        }
        var bitmap = new BitmapImage
        {
            DecodePixelWidth = (int)Math.Ceiling(StickerCell * Math.Clamp(MessageItem.PixelsPerPoint, 1, 3)),
            UriSource = new Uri(path),
        };
        bitmap.ImageOpened += (_, _) => _stickerOpened.Add(path);
        LinkedListNode<string> node = _stickerPictureOrder.AddLast(path);
        _stickerPictures[path] = (bitmap, node);
        while (_stickerPictures.Count > StickerPicturesKept && _stickerPictureOrder.First is LinkedListNode<string> oldest)
        {
            _stickerPictures.Remove(oldest.Value);
            _stickerOpened.Remove(oldest.Value);
            _stickerPictureOrder.RemoveFirst();
        }
        return bitmap;
    }

    /// <summary>A sticker the picker waited for has arrived.</summary>
    private void PanelMediaArrived(string chat, string id, string path, string thumbPath = "")
    {
        (string, string) key = (chat, id);
        if (path.Length > 0 && _stickerIds.Contains(key))
        {
            _stickerFiles[key] = path;
        }
        if (thumbPath.Length > 0 && _stickerIds.Contains(key))
        {
            _stickerThumbs[key] = thumbPath;
        }
        string displayPath = thumbPath.Length > 0 ? thumbPath : path;
        // The tile may show another sticker since (tiles are reused).
        if (_panelWaiting.Remove(key, out var waiting) && displayPath.Length > 0
            && waiting.Image.Tag is StickerItem sticker && sticker.Chat == chat && sticker.Id == id)
        {
            ShowStickerImage(waiting.Image, waiting.Placeholder, sticker, displayPath);
        }
    }

    /// <summary>A sticker that can't be shown: out of the picker for good
    /// this session.</summary>
    private void DropSticker(string chat, string id)
    {
        (string, string) key = (chat, id);
        _deadStickers.Add(key);
        _shownStickers.Remove(key);
        _panelWaiting.Remove(key);
        if (_stickerGrid?.ItemsSource is System.Collections.ObjectModel.ObservableCollection<StickerItem> tiles)
        {
            foreach (StickerItem sticker in tiles.Where(sticker => sticker.Chat == chat && sticker.Id == id).ToList())
            {
                tiles.Remove(sticker);
            }
        }
    }
}
