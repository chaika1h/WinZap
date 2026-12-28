using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// The Media window (Media, at the foot of the sidebar): the photos and
/// videos, documents and links of every chat in one place, over the dimmed
/// window. A gallery (MediaGallery) under one bar: its tabs, the kinds of the
/// tab to keep to, the search (by who sent it, their chat, what was said with
/// it), the order, picking and closing.
///
/// It is a layer of the main window, under the viewer, the PDF reader and the
/// dialogs: each opens over it, and it is there as it was when they close. In
/// a popup it lay over them, so it had to go for each and be opened again.
///
/// It is made afresh each time it opens, on Media, and all of it goes when
/// it closes (its pictures with it).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>All of it: what dims the window, and the frame over that.
    /// Null while there is none.</summary>
    private Grid? _mwLayer;
    private Border _mwShade = null!;
    private Border _mwFrame = null!;
    private Grid _mwContent = null!;
    private MediaGallery? _mwGallery;
    private Grid? _mwBar;
    private PanelStrip _mwStrip = null!;
    /// <summary>The kinds' place: beside the tabs, or under them in a narrow window.</summary>
    private Grid _mwKinds = null!;
    private Border? _mwKindsLine;
    private TextBox _mwSearch = null!;
    private TextBlock? _mwOrderWord;
    private DispatcherQueueTimer? _mwSearchTimer;
    /// <summary>How its bar is laid out: in two rows, and with the order's name.</summary>
    private (bool Narrow, bool Wide) _mwLaid;

    private string _mwTab = "media";
    /// <summary>Only this kind of the tab's: "photo", "pdf"; empty, all.</summary>
    private string _mwKind = "";
    private string _mwOrder = "newest";
    private string _mwQuery = "";
    /// <summary>How many have come: where the next page starts.</summary>
    private int _mwShown;
    /// <summary>Where the page being waited for starts: some may be deleted
    /// before it comes.</summary>
    private int _mwAsked;
    private bool _mwMore;
    private bool _mwLoading;
    /// <summary>How what is asked for now is to come in.</summary>
    private GalleryEntrance _mwEntrance;

    /// <summary>It is there, also under the viewer or a PDF opened from it;
    /// not once it is on its way out.</summary>
    private bool MediaWindowOpen { get; set; }

    private const int MediaWindowPage = 60;
    private static readonly string[] MediaTabs = { "media", "docs", "links" };

    // --- opening and closing ----------------------------------------------------------

    /// <summary>From the sidebar: the window, made afresh, on Media, newest first.</summary>
    private void ShowMediaWindow()
    {
        DropMediaWindow();
        _mwTab = "media";
        _mwKind = "";
        _mwOrder = "newest";
        _mwQuery = "";
        BuildMediaWindow();
        MediaWindowOpen = true;
        BringMediaWindowIn();
        RestartMediaWindow(GalleryEntrance.Open);
    }

    /// <summary>Closed, however: it shrinks a little as it fades, then goes.</summary>
    private void CloseMediaWindow()
    {
        if (!MediaWindowOpen || _mwLayer is not Grid layer)
        {
            return;
        }
        MediaWindowOpen = false;
        // Nothing more is opened from it meanwhile.
        layer.IsHitTestVisible = false;
        // The keyboard to the sidebar, where this was opened, or the message box.
        (_nav.SelectedItem as Control)?.Focus(FocusState.Pointer);
        ScheduleComposerFocusRestore();
        if (!Motion.Enabled || layer.Opacity == 0 || _mwFrame.RenderTransform is not ScaleTransform zoom)
        {
            DropMediaWindow();
            return;
        }
        // Its own values are where it ends: they are held once this has run.
        _mwFrame.Opacity = 0;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleX", 1, 0.97, Motion.Faster, Motion.EasyEase));
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleY", 1, 0.97, Motion.Faster, Motion.EasyEase));
        storyboard.Children.Add(Motion.Tween(_mwFrame, "Opacity", 1, 0, Motion.Faster, Motion.EasyEase));
        Motion.Play(_mwFrame, storyboard);
        Motion.Fade(_mwShade, 0, Veil.Goes, Motion.EasyEase, () =>
        {
            // Not one opened since.
            if (ReferenceEquals(_mwLayer, layer))
            {
                DropMediaWindow();
            }
        });
    }

    /// <summary>All of it goes, at once: its tiles, their pictures, what was
    /// picked.</summary>
    private void DropMediaWindow()
    {
        MediaWindowOpen = false;
        if (_mwLayer is not Grid layer)
        {
            return;
        }
        _mwLayer = null;
        _mwSearchTimer?.Stop();
        _mwGallery?.Clear();
        _mwGallery = null;
        Motion.Cancel(_mwFrame);
        Motion.Cancel(_mwShade);
        Motion.Cancel(layer);
        Root.Children.Remove(layer);
        _mwMore = false;
        _mwLoading = false;
    }

    /// <summary>The window grows a little into place as it fades in, and what
    /// is behind it darkens.</summary>
    private void BringMediaWindowIn()
    {
        if (!Motion.Enabled)
        {
            return;
        }
        var zoom = (ScaleTransform)_mwFrame.RenderTransform;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleX", 0.95, 1, Motion.Slow, Motion.DecelerateMax));
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleY", 0.95, 1, Motion.Slow, Motion.DecelerateMax));
        storyboard.Children.Add(Motion.Tween(_mwFrame, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMin));
        Motion.Play(_mwFrame, storyboard);
        var darken = new Storyboard();
        darken.Children.Add(Motion.Tween(_mwShade, "Opacity", 0, 1, Veil.Comes, Motion.EasyEase));
        Motion.Play(_mwShade, darken);
    }

    /// <summary>The keyboard goes to it: as it opens, and when what was over
    /// it closes. Without a frame round its first tab, as if that had been
    /// gone to.</summary>
    private void FocusMediaWindow() =>
        (FocusManager.FindFirstFocusableElement(_mwContent) as Control)?.Focus(FocusState.Pointer);

    /// <summary>What lay over the window closed: the keyboard goes back to the
    /// Media window under it, or to the chat's message box.</summary>
    private void FocusBehind()
    {
        if (MediaWindowOpen)
        {
            FocusMediaWindow();
        }
        else
        {
            ScheduleComposerFocusRestore();
        }
    }

    /// <summary>Esc: ends the picking first; false when it isn't open.</summary>
    private bool MediaWindowBack()
    {
        if (!MediaWindowOpen)
        {
            return false;
        }
        if (_mwGallery is { Selecting: true } gallery)
        {
            gallery.Select(false);
        }
        else
        {
            CloseMediaWindow();
        }
        return true;
    }

    // --- building ------------------------------------------------------------------

    /// <summary>Most of the window, in its middle.</summary>
    private (double Width, double Height) MediaWindowSize() => (
        Math.Clamp(Root.ActualWidth * 0.78, Math.Min(600, Root.ActualWidth - 24), 1280),
        Math.Clamp(Root.ActualHeight * 0.84, Math.Min(420, Root.ActualHeight - 24), 1000));

    private void BuildMediaWindow()
    {
        (double width, double height) = MediaWindowSize();
        _mwContent = new Grid { Width = width, Height = height, RequestedTheme = Theme.Current };
        _mwContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _mwContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _mwContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _mwBar = null;
        LayMediaWindowBar(width);

        _mwGallery = new MediaGallery(this, everywhere: true, width, side: 20, MediaPeriod, MediaDay);
        Grid.SetRow(_mwGallery.View, 2);
        _mwContent.Children.Add(_mwGallery.View);
        _mwContent.Loaded += (_, _) => FocusMediaWindow();

        _mwFrame = FloatingCard(_mwContent, 10);
        _mwFrame.Background = Theme.Brush("AcrylicInAppFillColorDefaultBrush");
        _mwFrame.BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush");
        _mwFrame.Padding = new Thickness(0);
        _mwFrame.HorizontalAlignment = HorizontalAlignment.Center;
        _mwFrame.VerticalAlignment = VerticalAlignment.Center;
        _mwFrame.RenderTransform = new ScaleTransform();
        _mwFrame.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        _mwShade = new Border { Background = Theme.Brush("SmokeFillColorDefaultBrush") };
        _mwShade.Tapped += (_, _) => CloseMediaWindow();
        _mwLayer = new Grid
        {
            // Tab stays in it.
            TabFocusNavigation = KeyboardNavigationMode.Cycle,
            Children = { _mwShade, _mwFrame },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_mwLayer, Strings.T("Media"));
        Grid.SetRowSpan(_mwLayer, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(_mwLayer, Math.Max(1, Root.ColumnDefinitions.Count));
        // Under the viewer and the PDF reader, and the video in its small window.
        Canvas.SetZIndex(_mwLayer, 90);
        Grid layer = _mwLayer;
        layer.SizeChanged += (_, _) =>
        {
            if (ReferenceEquals(_mwLayer, layer))
            {
                FitMediaWindow();
            }
        };
        Root.Children.Add(_mwLayer);
    }

    /// <summary>The main window has another size: so has this.</summary>
    private void FitMediaWindow()
    {
        if (Root.ActualWidth < 100 || Root.ActualHeight < 100)
        {
            // Minimized.
            return;
        }
        (double width, double height) = MediaWindowSize();
        if (width == _mwContent.Width && height == _mwContent.Height)
        {
            return;
        }
        (_mwContent.Width, _mwContent.Height) = (width, height);
        LayMediaWindowBar(width);
    }

    /// <summary>Its bar, for this width; made anew only when it is to be laid
    /// out another way, with what is picked and searched in it.</summary>
    private void LayMediaWindowBar(double width)
    {
        // In a narrow one the kinds have a row of their own.
        (bool Narrow, bool Wide) lay = (width < 860, width >= 1000);
        if (_mwBar is not null)
        {
            if (lay == _mwLaid)
            {
                return;
            }
            _mwSearchTimer?.Stop();
            _mwContent.Children.Remove(_mwBar);
            _mwContent.Children.Remove(_mwKinds);
        }
        _mwLaid = lay;
        _mwKinds = new Grid { VerticalAlignment = VerticalAlignment.Center };
        _mwBar = BuildMediaWindowBar(lay.Narrow, lay.Wide);
        _mwContent.Children.Add(_mwBar);
        if (lay.Narrow)
        {
            _mwKinds.Margin = new Thickness(19, 0, 19, 8);
            Grid.SetRow(_mwKinds, 1);
            _mwContent.Children.Add(_mwKinds);
        }
        ShowMediaKinds(entrance: null);
    }

    /// <summary>The tabs and the kinds; then, at the right, the search, the
    /// order, Select and Close.</summary>
    /// <param name="narrow">The kinds are under it, not in it.</param>
    /// <param name="wide">The order says which it is, beside its icon.</param>
    private Grid BuildMediaWindowBar(bool narrow, bool wide)
    {
        var bar = new Grid { Height = 60, Padding = new Thickness(7, 0, 10, 0) };
        foreach (GridLength column in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = column });
        }
        _mwStrip = new PanelStrip(44, 0, MediaTabs.Select((tab, index) =>
            new PanelTab(MediaTabName(tab), 0, () => PickMediaWindowTab(index), words: MediaTabName(tab), size: 15)));
        _mwStrip.Mark(Array.IndexOf(MediaTabs, _mwTab));
        _mwStrip.View.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_mwStrip.View);
        _mwKindsLine = null;
        if (!narrow)
        {
            _mwKindsLine = new Border { Width = 1, Height = 26, Background = PanelSearch.Line };
            var beside = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Margin = new Thickness(12, 0, 0, 0),
                Children = { _mwKindsLine, _mwKinds },
            };
            Grid.SetColumn(beside, 1);
            bar.Children.Add(beside);
        }

        _mwSearch = new TextBox { Text = _mwQuery };
        Border field = PanelSearch.Field(_mwSearch);
        field.Height = 34;
        field.HorizontalAlignment = HorizontalAlignment.Right;
        _mwSearch.MinHeight = 32;
        // As wide as it likes to be, or as there is room.
        var room = new Grid { Margin = new Thickness(14, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { field } };
        room.SizeChanged += (_, args) => field.Width = Math.Clamp(args.NewSize.Width, 0, 262);
        Grid.SetColumn(room, 2);
        bar.Children.Add(room);
        _mwSearchTimer = DispatcherQueue.CreateTimer();
        _mwSearchTimer.Interval = TimeSpan.FromMilliseconds(250);
        _mwSearchTimer.IsRepeating = false;
        _mwSearchTimer.Tick += (_, _) => SearchMediaWindow();
        _mwSearch.TextChanged += (_, _) =>
        {
            _mwSearchTimer?.Stop();
            if (_mwSearch.Text.Trim().Length == 0)
            {
                // Emptied: all of it back at once.
                SearchMediaWindow();
            }
            else
            {
                _mwSearchTimer?.Start();
            }
        };

        Button order;
        if (wide)
        {
            var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(8, 0, 10, 0) };
            face.Children.Add(PanelIcons.Make(PanelIcons.Sort, 19, 1.6, out Microsoft.UI.Xaml.Shapes.Path line));
            line.Stroke = Theme.Brush("TextFillColorPrimaryBrush");
            _mwOrderWord = new TextBlock { Text = MediaOrderName(_mwOrder), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
            face.Children.Add(_mwOrderWord);
            order = PanelTab.Quiet(face, 36, 6);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(order, Strings.T("Sort"));
        }
        else
        {
            _mwOrderWord = null;
            order = GalleryBar.Tool(PanelIcons.Sort, Strings.T("Sort"), () => { });
        }
        order.Flyout = MediaOrderMenu();
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                order,
                GalleryBar.Tool(PanelIcons.Pick, Strings.T("Select"), () => _mwGallery?.Select(!_mwGallery.Selecting)),
                GalleryBar.Tool(PanelIcons.Cross, Strings.T("Close"), CloseMediaWindow),
            },
        };
        Grid.SetColumn(tools, 3);
        bar.Children.Add(tools);
        return bar;
    }

    private static string MediaTabName(string tab) => tab switch
    {
        "docs" => Strings.T("Docs"),
        "links" => Strings.T("Links"),
        _ => Strings.T("Media"),
    };

    private void PickMediaWindowTab(int index)
    {
        string tab = MediaTabs[index];
        if (tab == _mwTab)
        {
            return;
        }
        GalleryEntrance entrance = index > Array.IndexOf(MediaTabs, _mwTab) ? GalleryEntrance.FromRight : GalleryEntrance.FromLeft;
        _mwStrip.Mark(index);
        _mwTab = tab;
        _mwKind = "";
        // Only documents have sizes to go by.
        if (_mwOrder == "largest" && tab != "docs")
        {
            SetMediaOrder("newest");
        }
        ShowMediaKinds(entrance);
        RestartMediaWindow(entrance);
    }

    // --- the kinds -------------------------------------------------------------------

    /// <summary>The tab's kinds, each a word in a rounded box: one is kept
    /// to until it is clicked again.</summary>
    /// <param name="entrance">The side they come in from; none, they are there.</param>
    private void ShowMediaKinds(GalleryEntrance? entrance)
    {
        (string Kind, string Name)[] kinds = _mwTab switch
        {
            "docs" => new[] { ("pdf", "PDF"), ("word", "Word"), ("excel", "Excel") },
            "links" => Array.Empty<(string, string)>(),
            _ => new[] { ("photo", Strings.T("Photo")), ("video", Strings.T("Video")) },
        };
        _mwSearch.PlaceholderText = _mwTab switch
        {
            "docs" => Strings.T("Document, person or chat"),
            "links" => Strings.T("Link, person or chat"),
            _ => Strings.T("Person, chat or caption"),
        };
        _mwKinds.Children.Clear();
        _mwKinds.Visibility = kinds.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_mwKindsLine is not null)
        {
            _mwKindsLine.Visibility = _mwKinds.Visibility;
        }
        if (kinds.Length == 0)
        {
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var marks = new List<Action>();
        foreach ((string kind, string name) in kinds)
        {
            var word = new TextBlock { Text = name, FontSize = 12.5, Margin = new Thickness(12, 0, 12, 1), VerticalAlignment = VerticalAlignment.Center };
            Button chip = PanelTab.Quiet(word, 26, 13);
            var picked = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
                BorderBrush = PanelSearch.Line,
                BorderThickness = new Thickness(1),
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            };
            void Mark()
            {
                bool on = _mwKind == kind;
                picked.Opacity = on ? 1 : 0;
                word.Foreground = Theme.Brush(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(chip, on ? Strings.T("On") : "");
            }
            Mark();
            marks.Add(Mark);
            chip.Click += (_, _) =>
            {
                _mwKind = _mwKind == kind ? "" : kind;
                marks.ForEach(mark => mark());
                RestartMediaWindow(GalleryEntrance.Again);
            };
            row.Children.Add(new Grid
            {
                Height = 26,
                Children = { new Border { CornerRadius = new CornerRadius(13), Background = PanelSearch.Ground }, picked, chip },
            });
        }
        _mwKinds.Children.Add(row);
        if (entrance is { } from && Motion.Enabled)
        {
            Motion.DrillIn(row, back: from == GalleryEntrance.FromLeft);
        }
    }

    // --- the order -------------------------------------------------------------------

    private static string MediaOrderName(string order) => order switch
    {
        "oldest" => Strings.T("Oldest"),
        "largest" => Strings.T("Largest"),
        _ => Strings.T("Newest"),
    };

    private void SetMediaOrder(string order)
    {
        _mwOrder = order;
        if (_mwOrderWord is not null)
        {
            _mwOrderWord.Text = MediaOrderName(order);
            if (Motion.Enabled)
            {
                Motion.SlideUp(_mwOrderWord, 6);
            }
        }
    }

    /// <summary>The orders, the one it is in marked with the accent bar a
    /// list's picked row has.</summary>
    private MenuFlyout MediaOrderMenu()
    {
        MenuFlyout menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight);
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (string order in _mwTab == "docs" ? new[] { "newest", "oldest", "largest" } : new[] { "newest", "oldest" })
            {
                var item = new MenuFlyoutItem { Text = MediaOrderName(order), MinWidth = 180 };
                if (order == _mwOrder)
                {
                    item.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
                    item.Loaded += (_, _) => MarkMenuItem(item);
                }
                item.Click += (_, _) =>
                {
                    if (order != _mwOrder)
                    {
                        SetMediaOrder(order);
                        RestartMediaWindow(GalleryEntrance.Again);
                    }
                };
                menu.Items.Add(item);
            }
        };
        return menu;
    }

    /// <summary>The accent bar at a menu item's left edge.</summary>
    private static void MarkMenuItem(MenuFlyoutItem item)
    {
        if (Descendant<Grid>(item) is not { } inside || inside.Children.Any(child => child is Border { Tag: "mark" }))
        {
            return;
        }
        var bar = new Border
        {
            Tag = "mark",
            Width = 3,
            Height = 16,
            Margin = new Thickness(-inside.Padding.Left, 0, 0, 0),
            CornerRadius = new CornerRadius(1.5),
            Background = ChatAccent.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetColumnSpan(bar, Math.Max(1, inside.ColumnDefinitions.Count));
        inside.Children.Add(bar);
    }

    // --- loading -------------------------------------------------------------------

    private void SearchMediaWindow()
    {
        string query = _mwSearch.Text.Trim();
        if (MediaWindowOpen && query != _mwQuery)
        {
            _mwQuery = query;
            RestartMediaWindow(GalleryEntrance.Again);
        }
    }

    /// <summary>The tab from its start, for the kind, order and search now.</summary>
    private void RestartMediaWindow(GalleryEntrance entrance)
    {
        _mwGallery?.Select(false);
        // Searched on top of a tab still on its way: that comes in as it was to.
        _mwEntrance = entrance == GalleryEntrance.Again && _mwLoading && _mwShown == 0 ? _mwEntrance : entrance;
        _mwShown = 0;
        _mwAsked = 0;
        _mwMore = false;
        _mwLoading = true;
        _mwGallery?.Wait(leave: entrance is GalleryEntrance.FromLeft or GalleryEntrance.FromRight);
        Engine.GetAllMedia(_mwTab, _mwKind, 0, MediaWindowPage, _mwOrder, _mwQuery, _lockedOpen);
    }

    /// <summary>Near the end (or with too few to scroll): the next page.</summary>
    private void MoreMediaWindow()
    {
        if (_mwMore && !_mwLoading)
        {
            _mwLoading = true;
            _mwAsked = _mwShown;
            Engine.GetAllMedia(_mwTab, _mwKind, _mwAsked, MediaWindowPage, _mwOrder, _mwQuery, _lockedOpen);
        }
    }

    /// <summary>The "all_media" event: a page for the tab shown.</summary>
    private void AllMediaArrived(JsonElement json)
    {
        if (_mwGallery is null || !_mwLoading
            || json.GetProperty("tab").GetString() != _mwTab
            || json.GetProperty("kind").GetString() != _mwKind
            || json.GetProperty("order").GetString() != _mwOrder
            || json.GetProperty("query").GetString() != _mwQuery
            || json.GetProperty("skip").GetInt32() != _mwAsked)
        {
            return;
        }
        List<JsonElement> page = json.GetProperty("items").EnumerateArray().ToList();
        List<GalleryItem> items = page
            .Select(item => GalleryItemOf(item, _mwTab, item.GetProperty("chat_name").GetString() ?? "", everywhere: true))
            .OfType<GalleryItem>().ToList();
        bool first = _mwAsked == 0;
        _mwLoading = false;
        _mwMore = json.GetProperty("more").GetBoolean();
        _mwShown += page.Count;
        if (first)
        {
            _mwGallery.Show(_mwTab, items, _mwEntrance, NothingInMediaWindow(),
                single: _mwOrder == "largest" ? Strings.T("From largest to smallest") : "");
        }
        else
        {
            _mwGallery.Add(items);
        }
    }

    private string NothingInMediaWindow() =>
        _mwQuery.Length > 0 || _mwKind.Length > 0 ? Strings.T("Nothing matches this")
        : _mwTab switch
        {
            "docs" => Strings.T("No documents yet."),
            "links" => Strings.T("No links yet."),
            _ => Strings.T("No photos or videos yet."),
        };

    // --- when they are from ---------------------------------------------------------

    /// <summary>The heading over a stretch of them, as WhatsApp's: today,
    /// yesterday, the week before that, then each month, with its dates.</summary>
    private static (string Title, string Dates) MediaPeriod(long ts)
    {
        DateTime day = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.Date;
        DateTime today = DateTime.Today;
        if (day >= today)
        {
            return (Strings.T("Today"), today.ToString(Strings.Dates("d MMMM")));
        }
        if (day == today.AddDays(-1))
        {
            return (Strings.T("Yesterday"), day.ToString(Strings.Dates("d MMMM")));
        }
        if (day >= today.AddDays(-7))
        {
            return (Strings.T("Last week"), DayRange(today.AddDays(-7), today.AddDays(-2)));
        }
        var first = new DateTime(day.Year, day.Month, 1);
        DateTime last = first.AddMonths(1).AddDays(-1);
        // This month's days before last week end where last week starts.
        if (last >= today.AddDays(-7))
        {
            last = today.AddDays(-8);
        }
        return (day.Year == today.Year ? day.ToString("MMMM") : day.ToString(Strings.Dates("MMMM yyyy")), DayRange(first, last));
    }

    /// <summary>"10–15 November", or across two months; the year is in the
    /// heading, when it isn't this one.</summary>
    private static string DayRange(DateTime from, DateTime to) =>
        from.Month != to.Month ? $"{from.ToString(Strings.Dates("d MMMM"))} – {to.ToString(Strings.Dates("d MMMM"))}"
        : from.Day == to.Day ? to.ToString(Strings.Dates("d MMMM"))
        : $"{from.ToString(Strings.Dates("d MMMM")).Split(' ')[0]}–{to.ToString(Strings.Dates("d MMMM"))}";

    /// <summary>Beside the scroll bar while it is scrolled: "22 December".</summary>
    private static string MediaDay(long ts)
    {
        DateTime day = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.Date;
        DateTime today = DateTime.Today;
        return day >= today ? Strings.T("Today")
            : day == today.AddDays(-1) ? Strings.T("Yesterday")
            : day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy");
    }
}
