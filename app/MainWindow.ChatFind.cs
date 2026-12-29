using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// "Search messages", beside the chat: a box with the filters in it (since
/// when, whose, and one thing alone: an IBAN, a place, a star), the kinds of
/// messages under it, and what was found, month by month, each with who wrote
/// it, the words around the match and its picture; photos and videos alone are
/// a wall of them, and a number or an address stands by itself, to be copied.
/// With nothing searched for there are those things, what was searched for
/// last, and a calendar to go to a day by.
/// The arrow keys and Enter go through what was found, the chat with them.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The pane's margins; what a list's own rows add to its padding.</summary>
    private const double FindSide = 20, FindListSide = 4;
    /// <summary>Between the photos on the wall, three in a row.</summary>
    private const double FindGap = 4;
    /// <summary>A picture at the end of a message's row.</summary>
    private const double FindTile = 44;
    /// <summary>With more people than this to choose from, they are searched.</summary>
    private const int FindPeopleShown = 8;
    /// <summary>How many searches are kept for a chat, and for how many chats.</summary>
    private const int FindWordsKept = 4, FindChatsKept = 60;

    private static readonly (string Kind, string Name)[] FindKinds =
        [("", "All"), ("media", "Media"), ("document", "Documents"), ("link", "Links"), ("audio", "Audio")];

    private static readonly (int Days, string Name)[] FindTimes =
        [(0, "Always"), (7, "Last 7 days"), (30, "Last 30 days"), (365, "Last year")];

    /// <summary>What can be searched for by itself.</summary>
    private static readonly (string Only, string Name, string Icon)[] FindThings =
    [
        ("starred", "Starred", FluentIcons.Star),
        ("iban", "IBAN", FluentIcons.Bank),
        ("location", "Location", FluentIcons.Location),
        ("email", "E-mail", FluentIcons.Mail),
        (FindMentions, "Mentions you", FluentIcons.Mention),
    ];

    /// <summary>The one of them that only a group has.</summary>
    private const string FindMentions = "mentions";

    /// <summary>A message found.</summary>
    /// <param name="Spoken">What a voice message or a round video says, when
    /// that is known; null for the others.</param>
    /// <param name="Match">It was found by that, not by its words.</param>
    /// <param name="InPhoto">It was found by what is written in the photo: that is its text.</param>
    /// <param name="Things">The IBANs or e-mail addresses in it, when those were searched for.</param>
    /// <param name="Rest">What else it says then.</param>
    private sealed record FindHit(
        string Id, long Ts, bool Mine, string Sender, string Who, string Text, string? Spoken, bool Match,
        string Kind, int Status, long Duration, string FileName, long FileSize, bool InPhoto, string[] Things, string Rest)
    {
        public bool Pictured => Kind is "image" or "video" or "ptv";
    }

    private Border _findBar = null!;
    private TextBox _findBox = null!;
    private PanelStrip _findStrip = null!;
    private Button _findFilter = null!;
    private Border _findDot = null!;
    private FlowRow _findChips = null!;
    private Grid _findBody = null!;
    private ScrollViewer _findStart = null!;
    private readonly List<(string Only, Chip Chip)> _findThings = new();
    private StackPanel _findWords = null!;
    private DayCalendar _findCalendar = null!;
    private Button _findOldest = null!;
    private TextBlock _findOldestDay = null!;
    /// <summary>That row, and the line over it.</summary>
    private StackPanel _findOldestPart = null!;
    private Grid _findFound = null!;
    private TextBlock _findCount = null!;
    private StackPanel _findSteps = null!;
    private Button _findNewer = null!, _findOlder = null!;
    private RowList _findRows = null!, _findWall = null!;
    private StackPanel _findNone = null!;
    private TextBlock _findNoneWords = null!;
    private StackPanel _findNoneFilters = null!;
    private DispatcherTimer _findTimer = null!;

    private string _findKind = "";
    /// <summary>One of <see cref="FindThings"/>, or "".</summary>
    private string _findOnly = "";
    private string _findSender = "";
    private string _findSenderName = "";
    private int _findDays;
    /// <summary>When those days began, as last asked; 0 for always.</summary>
    private long _findFrom;
    /// <summary>The query the results are for.</summary>
    private string _findQuery = "";
    /// <summary>The open chat's matches, newest first.</summary>
    private List<string> _findHits = [];
    private List<FindHit> _findList = [];
    private int _findIndex = -1;
    /// <summary>Asked for, and not closed since: it may still be sliding out.</summary>
    private bool _findOpen;
    /// <summary>A photo on the wall, as wide as the pane has room for.</summary>
    private double _findPhoto;
    /// <summary>They are pictures alone, on the wall.</summary>
    private bool _findOnWall;
    /// <summary>The next results come in as another page, not as what is typed.</summary>
    private bool _findEnters;
    /// <summary>The ring round the photo last gone to.</summary>
    private Border? _findRing;

    // --- the pane ---------------------------------------------------------------------

    private void BuildFindBar()
    {
        StackPanel header = PaneHeader(new TextBlock { Text = Strings.T("Search messages") }, Strings.T("Close search (Esc)"), HideFind);

        _findPictures = new FoundPictures(this, "find");
        _findBox = new TextBox { PlaceholderText = Strings.T("Search this chat") };
        AutomationProperties.SetName(_findBox, Strings.T("Search this chat"));
        _findTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchRestMs) };
        _findTimer.Tick += (_, _) => RunFind();
        _findBox.TextChanged += (_, _) =>
        {
            // Not for what was set from here, and searched for already.
            _findTimer.Stop();
            if (_findBox.Text.Trim() != _findQuery)
            {
                _findTimer.Start();
            }
        };
        _findBox.PreviewKeyDown += FindKey;

        _findFilter = InfoPieces.Tool(FluentIcons.Filter, Strings.T("Filter"), ShowFindFilter, width: 32, height: 28, size: 18);
        _findDot = new Border
        {
            Width = 7,
            Height = 7,
            Margin = new Thickness(0, 4, 4, 0),
            CornerRadius = new CornerRadius(3.5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        var edge = new Border { Width = 1, Height = 18, Margin = new Thickness(3, 0, 3, 0), Background = Theme.Brush("DividerStrokeColorDefaultBrush") };
        var last = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 3, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { edge, new Grid { Height = 28, VerticalAlignment = VerticalAlignment.Center, Children = { _findFilter, _findDot } } },
        };
        Border field = PanelSearch.Field(_findBox, last);
        field.Margin = new Thickness(FindSide, 4, FindSide, 0);

        _findStrip = new PanelStrip(40, 0, FindKinds.Select((kind, index) =>
            new PanelTab(Strings.T(kind.Name), 0, () => PickFindKind(index), words: Strings.T(kind.Name), size: 13.5)));
        // They fit; with Windows' text made larger they are scrolled.
        var strip = new ScrollViewer
        {
            Content = _findStrip.View,
            Margin = new Thickness(FindSide - 12, 6, FindSide - 12, 0),
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        var line = new Border { Height = 1, Background = Theme.Brush("DividerStrokeColorDefaultBrush") };

        _findChips = new FlowRow
        {
            Gap = 6,
            LineGap = 6,
            Margin = new Thickness(FindSide, 12, FindSide, 0),
            Visibility = Visibility.Collapsed,
        };
        // One comes from the page under it, over what that turns into.
        Canvas.SetZIndex(_findChips, 1);
        _findBody = new Grid { Children = { FindStart(), FindFound(), FindNone() } };

        var layout = new Grid();
        FrameworkElement[] parts = [header, field, strip, line, _findChips, _findBody];
        for (int row = 0; row < parts.Length; row++)
        {
            layout.RowDefinitions.Add(new RowDefinition { Height = row == parts.Length - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetRow(parts[row], row);
            layout.Children.Add(parts[row]);
        }
        _findBar = SidePane(layout);
        // Gone from sight, however it went: what it had goes too, not while
        // it is still sliding out.
        _findBar.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (_findBar.Visibility == Visibility.Collapsed && !_findOpen)
            {
                EmptyFind();
            }
        });
        // Over the chat of a small window it is narrower.
        _findBar.SizeChanged += (_, _) =>
        {
            if (_findOnWall && _findHits.Count > 0 && _findPhoto != FindPhotoSide())
            {
                ListFound();
            }
        };
    }

    /// <summary>With nothing searched for: what can be by itself, the last
    /// searches, the calendar, and the chat's beginning; all of it scrolls,
    /// should the window be low.</summary>
    private ScrollViewer FindStart()
    {
        FlowRow things = FindThingsRow(_findThings, PickFindThing);
        things.Margin = new Thickness(FindSide, 0, FindSide, 18);
        _findWords = new StackPanel();
        _findCalendar = new DayCalendar(times => AskDayCounts(times), GoToDay)
        {
            View = { Margin = new Thickness(FindSide, 0, FindSide, 0) },
        };
        _findOldestDay = InfoPieces.Words("", 12, second: true);
        Grid oldest = InfoPieces.Columns(12,
            (FluentIcons.Make(FluentIcons.ArrowUp, 17, Theme.Brush("AccentTextFillColorPrimaryBrush")), false),
            (InfoPieces.Words(Strings.T("Go to the first message"), 14), true),
            (_findOldestDay, false));
        _findOldest = InfoPieces.Row(oldest, 44, () => Engine.MessageAt(_open?.Id ?? "", 0));
        AutomationProperties.SetName(_findOldest, Strings.T("Go to the first message"));
        _findOldest.Margin = new Thickness(FindSide - 10, 0, FindSide - 10, 0);
        Border line = InfoPieces.Line();
        line.Margin = new Thickness(FindSide, 8, FindSide, 8);
        _findOldestPart = new StackPanel { Children = { line, _findOldest } };
        _findStart = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Padding = new Thickness(0, 14, 0, 14),
                Children = { things, _findWords, FindHeading(Strings.T("Go to a date")), _findCalendar.View, _findOldestPart },
            },
        };
        return _findStart;
    }

    private static TextBlock FindHeading(string text)
    {
        TextBlock heading = InfoPieces.Words(text, 12.5, second: true, strong: true);
        heading.Margin = new Thickness(FindSide, 0, FindSide, 4);
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return heading;
    }

    /// <summary>What was found: how many, the two arrows, and the list or
    /// the wall.</summary>
    private Grid FindFound()
    {
        _findCount = InfoPieces.Words("", 12.5, second: true);
        AutomationProperties.SetLiveSetting(_findCount, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Brush? ink = Theme.Brush("TextFillColorPrimaryBrush");
        _findNewer = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.ChevronUp, 15, ink), 28, Strings.T("Newer (Shift+Enter)"), () => StepFind(-1));
        _findOlder = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 15, ink), 28, Strings.T("Older (Enter)"), () => StepFind(+1));
        _findNewer.Width = _findOlder.Width = 32;
        _findSteps = new StackPanel { Orientation = Orientation.Horizontal, Children = { _findNewer, _findOlder } };
        Grid head = InfoPieces.TwoEnds(8, _findCount, _findSteps);
        head.Height = 40;
        head.Padding = new Thickness(FindSide, 0, FindSide - 8, 0);
        _findRows = new RowList(marks: true);
        _findWall = new RowList(marks: false);
        _findRows.View.Padding = new Thickness(FindListSide, 0, FindListSide, 12);
        _findWall.View.Padding = new Thickness(FindListSide, 0, FindListSide, 12);
        // A row of photos isn't lit under the pointer: each of them is clicked.
        foreach (string state in new[] { "ListViewItemBackgroundPointerOver", "ListViewItemBackgroundPressed" })
        {
            _findWall.View.Resources[state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        _findWall.View.Visibility = Visibility.Collapsed;
        var lists = new Grid { Children = { _findRows.View, _findWall.View } };
        _findFound = new Grid { Visibility = Visibility.Collapsed, Children = { head, lists } };
        _findFound.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _findFound.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(lists, 1);
        return _findFound;
    }

    private StackPanel FindNone()
    {
        _findNoneWords = InfoPieces.Words("", 14.5, strong: true);
        _findNoneWords.TextWrapping = TextWrapping.Wrap;
        _findNoneWords.TextAlignment = TextAlignment.Center;
        _findNoneWords.HorizontalAlignment = HorizontalAlignment.Center;
        var clear = new Button { Content = Strings.T("Clear filters"), HorizontalAlignment = HorizontalAlignment.Center };
        clear.Click += (_, _) => FilterFind(() =>
        {
            _findSender = _findSenderName = _findOnly = "";
            _findDays = 0;
        });
        _findNoneFilters = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { clear } };
        FrameworkElement magnifier = FluentIcons.Make(FluentIcons.Search, 28, Theme.Brush("TextFillColorSecondaryBrush"));
        magnifier.Margin = new Thickness(0, 0, 0, 6);
        magnifier.HorizontalAlignment = HorizontalAlignment.Center;
        _findNone = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(40, 90, 40, 0),
            Visibility = Visibility.Collapsed,
            Children = { magnifier, _findNoneWords, _findNoneFilters },
        };
        return _findNone;
    }

    /// <summary>One of the three in the pane's body.</summary>
    /// <param name="enter">It comes in as another page does.</param>
    private void ShowFindPart(FrameworkElement part, bool enter)
    {
        foreach (UIElement other in _findBody.Children)
        {
            other.Visibility = ReferenceEquals(other, part) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (enter)
        {
            Motion.TakePlace(part);
        }
    }

    // --- opening and closing ------------------------------------------------------------

    /// <summary>Ctrl+F, or the header's search button.</summary>
    private void ShowFindBar()
    {
        if (_locked)
        {
            return;
        }
        if (MediaWindowOpen)
        {
            // Ctrl+F: what is over the chat has a search of its own.
            _mwSearch.Focus(FocusState.Programmatic);
            return;
        }
        if (_open is null)
        {
            return;
        }
        CloseSidePanes(keep: _findBar);
        if (!_findOpen)
        {
            _findOpen = true;
            BeginFind();
            _findStart.ChangeView(null, 0, null, true);
            ShowFindPart(_findStart, enter: false);
            ShowSidePane(_findBar);
        }
        _findBox.Focus(FocusState.Programmatic);
        _findBox.SelectAll();
    }

    /// <summary>Nothing searched for yet: what the pane starts with, for the
    /// chat that is open.</summary>
    private void BeginFind()
    {
        EmptyFind();
        ShowFindThings(_findThings);
        FillFindWords();
        _findCalendar.Start(DateTime.Today);
    }

    /// <summary>A chat found in all of them opened, with the words it was
    /// found by searched for in it.</summary>
    private void FindInChat(string chat, string name, string words, string kind)
    {
        OpenFoundChat(chat, name);
        // After the chat has opened (opening closes what is beside it).
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_open?.Id != chat)
            {
                return;
            }
            bool there = _findOpen;
            ShowFindBar();
            if (there)
            {
                BeginFind();
            }
            int index = Math.Max(0, Array.FindIndex(FindKinds, known => known.Kind == kind));
            _findKind = FindKinds[index].Kind;
            _findStrip.Mark(index);
            _findBox.Text = words;
            RunFind();
            _findBox.Select(words.Length, 0);
        });
    }

    private void HideFind()
    {
        _findOpen = false;
        _findTimer.Stop();
        Motion.SlideOut(_findBar);
        ScheduleComposerFocusRestore();
    }

    /// <summary>As it first opens: nothing searched for, nothing kept.</summary>
    private void EmptyFind()
    {
        _findTimer.Stop();
        _findQuery = "";
        _findBox.Text = "";
        _findKind = _findSender = _findSenderName = _findOnly = "";
        _findDays = 0;
        _findHits = [];
        _findList = [];
        _findIndex = -1;
        _findEnters = false;
        _findOnWall = false;
        _findFrom = 0;
        // Of this chat, until the next one's is known.
        _findOldestPart.Visibility = Visibility.Collapsed;
        _findOldestDay.Text = "";
        NoFindRing();
        _findStrip.Mark(0);
        FillFindChips();
        _findRows.Show(Array.Empty<ListRow>());
        _findWall.Show(Array.Empty<ListRow>());
        _findPictures.Clear();
    }

    private void FindKey(object sender, KeyRoutedEventArgs args)
    {
        switch (args.Key)
        {
            // Enter goes to the next older match, as in a find bar.
            case VirtualKey.Enter:
                args.Handled = true;
                if (_findBox.Text.Trim() != _findQuery)
                {
                    RunFind();
                    break;
                }
                bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                StepFind(shift ? -1 : +1);
                break;
            case VirtualKey.Down:
                args.Handled = true;
                StepFind(+1);
                break;
            case VirtualKey.Up:
                args.Handled = true;
                StepFind(-1);
                break;
        }
    }

    // --- searching ----------------------------------------------------------------------

    private void PickFindKind(int index)
    {
        if (_findKind == FindKinds[index].Kind)
        {
            return;
        }
        _findStrip.Mark(index);
        FilterFind(() => _findKind = FindKinds[index].Kind);
    }

    /// <summary>Another filter: what it leaves comes in as another page.</summary>
    private void FilterFind(Action change)
    {
        change();
        FillFindChips();
        _findEnters = true;
        RunFind();
    }

    private void RunFind()
    {
        _findTimer.Stop();
        string query = _findBox.Text.Trim();
        _findQuery = query;
        if (_open is null)
        {
            return;
        }
        if (FindsNothing)
        {
            _findHits = [];
            _findIndex = -1;
            _findFrom = 0;
            ShowFindThings(_findThings);
            FillFindWords();
            ShowFindPart(_findStart, _findStart.Visibility != Visibility.Visible);
            _findEnters = false;
            return;
        }
        _findFrom = _findDays > 0 ? DateTimeOffset.UtcNow.AddDays(-_findDays).ToUnixTimeSeconds() : 0;
        // What was found before stays until this is: nothing blinks at each letter.
        Engine.Search(query, _open.Id, 500,
            kind: _findKind,
            sender: _findSender,
            fromTs: _findFrom > 0 ? _findFrom : null,
            only: _findOnly);
    }

    /// <summary>No words, and no filter either.</summary>
    private bool FindsNothing => _findQuery.Length == 0 && _findKind.Length == 0 && !FindFiltered;

    private bool FindFiltered => _findSender.Length > 0 || _findDays > 0 || _findOnly.Length > 0;

    /// <summary>The matches, newest first.</summary>
    private void ShowFindResults(string query, List<JsonElement> found)
    {
        if (_open is not ChatItem chat || FindsNothing)
        {
            return;
        }
        // Its row may stay as it is, among what is found now too.
        NoFindRing();
        _findList = found.Select(hit => HitOf(hit, chat.Id, chat.Name)).ToList();
        bool enter = _findEnters;
        _findEnters = false;
        _findHits = _findList.Select(hit => hit.Id).ToList();
        _findIndex = -1;
        _findPictures.KeepOnly(_findHits.Select(id => (chat.Id, id)));
        // What stands in a photo is not to be seen on the wall.
        _findOnWall = _findKind == "media" && query.Length == 0 && _findOnly is "" or "starred";
        if (_findList.Count == 0)
        {
            _findNoneWords.Text = query.Length > 0 ? Strings.F($"“{query}” wasn't found") : Strings.T("Nothing here");
            _findNoneFilters.Visibility = FindFiltered ? Visibility.Visible : Visibility.Collapsed;
            ShowFindPart(_findNone, enter: _findNone.Visibility != Visibility.Visible);
            return;
        }
        _findRows.Marked = null;
        ListFound().ToTop();
        CountFind();
        ShowFindPart(_findFound, enter || _findFound.Visibility != Visibility.Visible);
    }

    /// <summary>What was found, month by month, in the list or on the wall.</summary>
    private RowList ListFound()
    {
        _findPhoto = FindPhotoSide();
        var rows = new List<ListRow>();
        // A mention of us is what was searched for, when there are no words.
        string sought = _findQuery.Length == 0 && _findOnly == FindMentions ? "@" + OwnName() : _findQuery;
        foreach (IGrouping<string, FindHit> month in _findList.GroupBy(hit => DayCalendar.LocalDay(hit.Ts).ToString(Strings.Dates("MMMM yyyy"))))
        {
            rows.Add(new ListRow("month " + month.Key, "", () => FindMonth(month.Key), name: month.Key));
            rows.AddRange(_findOnWall
                ? month.Chunk(3).Select(FindPhotoRow)
                : month.Select(hit => FindRow(hit, sought)));
        }
        RowList shown = _findOnWall ? _findWall : _findRows;
        _findWall.View.Visibility = _findOnWall ? Visibility.Visible : Visibility.Collapsed;
        _findRows.View.Visibility = _findOnWall ? Visibility.Collapsed : Visibility.Visible;
        shown.Show(rows);
        return shown;
    }

    /// <summary>However little room there is, a photo has some: a window made
    /// very narrow leaves the pane less than its own margins.</summary>
    private double FindPhotoSide() => Math.Max(48, Math.Floor((_findBar.Width - 1 - (2 * FindSide) - (2 * FindGap)) / 3));

    private void NoFindRing()
    {
        if (_findRing is not null)
        {
            _findRing.Opacity = 0;
        }
        _findRing = null;
    }

    /// <param name="name">The chat's: who wrote it, when that isn't said.</param>
    private static FindHit HitOf(JsonElement json, string chat, string name)
    {
        string Said(string name) => json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        long Number(string name) => json.TryGetProperty(name, out JsonElement value) && value.TryGetInt64(out long number) ? number : 0;
        string id = Said("id"), kind = Said("kind"), sender = Said("sender"), who = Said("sender_name");
        bool mine = Flag(json, "from_me"), match = Flag(json, "spoken");
        return new FindHit(
            id, Number("ts"), mine,
            sender.Length > 0 ? sender : chat,
            mine ? Strings.T("You") : who.Length > 0 ? Strings.Us(who) : name,
            Said("text"),
            kind is "audio" or "ptv" ? VoiceTranscriber.GetCached(chat, id) : null,
            match, kind, (int)Number("status"), Number("duration"), Said("file_name"), Number("file_size"), Flag(json, "in_photo"),
            json.TryGetProperty("things", out JsonElement things) && things.ValueKind == JsonValueKind.Array
                ? things.EnumerateArray().Select(thing => thing.GetString() ?? "").ToArray() : Array.Empty<string>(),
            Said("rest"));
    }

    /// <summary>"7 messages", or "2 / 7" of them; and whether there is one
    /// before it and after.</summary>
    private void CountFind()
    {
        int all = _findHits.Count;
        _findCount.Text = _findOnWall ? all >= 500 ? Strings.T("500+ photos and videos") : Strings.F($"{all} photos and videos")
            : _findIndex >= 0 ? Strings.F($"{_findIndex + 1} / {all} messages")
            : all switch
            {
                1 => Strings.T("1 message"),
                >= 500 => Strings.T("500+ messages"),
                _ => Strings.F($"{all} messages"),
            };
        // Photos are looked over and clicked: only a list is gone through.
        _findSteps.Visibility = !_findOnWall && all > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach ((Button step, bool can) in new[] { (_findNewer, _findIndex > 0), (_findOlder, _findIndex < all - 1) })
        {
            step.IsEnabled = can;
            step.Opacity = can ? 1 : 0.35;
        }
    }

    /// <summary>+1 goes to the older match, -1 to the newer.</summary>
    private void StepFind(int step)
    {
        if (_findHits.Count == 0 || _findOnWall)
        {
            return;
        }
        string id = _findHits[Math.Clamp(_findIndex + step, 0, _findHits.Count - 1)];
        GoToFound(id);
        _findRows.See(id);
    }

    private void GoToFound(string id)
    {
        _findIndex = _findHits.IndexOf(id);
        _findRows.Marked = _findOnWall ? null : id;
        CountFind();
        RememberFind(_findQuery);
        JumpToMessage(id);
    }

    // --- a message found -----------------------------------------------------------------

    private static FrameworkElement FindMonth(string name)
    {
        TextBlock heading = InfoPieces.Words(name, 12.5, second: true, strong: true);
        heading.Margin = new Thickness(0, 12, 0, 6);
        return heading;
    }

    private ListRow FindRow(FindHit hit, string query)
    {
        string when = FindDay(hit.Ts);
        return new ListRow(hit.Id, string.Join('\n', query, when, hit.Who, hit.Text, hit.Spoken, hit.Match, hit.InPhoto, hit.Status, hit.Kind, hit.Duration, hit.FileSize,
                string.Join(' ', hit.Things), hit.Rest),
            () => MakeFindRow(hit, when, query), () => GoToFound(hit.Id),
            $"{hit.Who}, {when}, {(hit.Things.Length > 0 ? string.Join(", ", hit.Things) : hit.Match ? hit.Spoken : hit.Text)}");
    }

    /// <summary>The time today, else the day; the month and year are over it.</summary>
    private static string FindDay(long ts)
    {
        DateTime day = DayCalendar.LocalDay(ts);
        return day == DateTime.Today ? Format.Clock(ts)
            : day == DateTime.Today.AddDays(-1) ? Strings.T("Yesterday")
            : day.ToString(Strings.Dates("d MMM"));
    }

    private Grid MakeFindRow(FindHit hit, string when, string query)
    {
        PersonPicture face = Picture(hit.Mine ? _me : hit.Sender, hit.Who, false, 36);
        face.VerticalAlignment = VerticalAlignment.Top;
        TextBlock name = InfoPieces.Words(hit.Who, 13.5, strong: true);
        TextBlock time = InfoPieces.Words(when, 12, second: true);
        string? link = LinkPattern().Match(hit.Text) is { Success: true } address ? address.Value : null;
        var words = new StackPanel { Spacing = 1, Children = { InfoPieces.TwoEnds(8, name, time) } };
        if (hit.Things.Length > 0)
        {
            words.Children.Add(FoundThings(hit, query));
        }
        else
        {
            foreach (FrameworkElement line in FoundLines(hit, link, query))
            {
                words.Children.Add(line);
            }
        }
        var row = new Grid { Padding = new Thickness(0, 9, 0, 10), ColumnSpacing = 12, Children = { face, words } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        if (FindTileOf(_findPictures, _open?.Id ?? "", hit, link, FindTile) is FrameworkElement tile)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tile.VerticalAlignment = VerticalAlignment.Top;
            tile.Margin = hit.Kind == "document" ? new Thickness(6, 2, 4, 0) : new Thickness(0, 2, 0, 0);
            Grid.SetColumn(tile, 2);
            row.Children.Add(tile);
        }
        return row;
    }

    /// <summary>What it says, and a line under that: a document's size, a
    /// link's site, a place's address.</summary>
    private static List<FrameworkElement> FoundLines(FindHit hit, string? link, string query)
    {
        string under = hit.Kind == "document" ? DocumentOf(hit).DocDetail : link is not null ? LinkHost(link) : "";
        // Its name first, unless it was found by the address.
        if (hit.Kind == "location" && hit.Text.Split('\n', 2) is [string place, string address] && (query.Length == 0 || TextMatches(place, query).Count > 0))
        {
            (hit, under) = (hit with { Text = place }, address.ReplaceLineEndings(", "));
        }
        var said = new TextBlock
        {
            FontSize = 13.5,
            LineHeight = 19,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        AddFoundWords(said, hit, query);
        MarkFound(said);
        var lines = new List<FrameworkElement> { said };
        if (under.Length > 0)
        {
            lines.Add(InfoPieces.Words(under, 12, second: true));
        }
        return lines;
    }

    /// <summary>The numbers or addresses in it, each with a button that copies
    /// it, and what else it says under them.</summary>
    private static Grid FoundThings(FindHit hit, string query)
    {
        var lines = new Grid { ColumnSpacing = 4 };
        lines.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lines.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Put(FrameworkElement element, int column, int across = 1)
        {
            Grid.SetRow(element, lines.RowDefinitions.Count - 1);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, across);
            lines.Children.Add(element);
        }
        // One alone has the whole line, its button at the end of the next.
        bool alone = hit.Things.Length == 1 && (hit.Rest.Length > 0 || hit.InPhoto);
        foreach (string thing in hit.Things)
        {
            lines.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock shown = InfoPieces.Words(InGroups(thing), 13.5, strong: true);
            shown.LineHeight = 19;
            shown.TextWrapping = TextWrapping.Wrap;
            Typography.SetNumeralAlignment(shown, FontNumeralAlignment.Tabular);
            // Bold as it is: only the ground is behind what was searched for.
            MarkFound(shown, TextMatches(shown.Text, query));
            Put(shown, 0, alone ? 2 : 1);
            if (!alone)
            {
                Put(CopyThing(thing), 1);
            }
        }
        if (hit.Rest.Length > 0 || hit.InPhoto)
        {
            lines.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock rest = InfoPieces.Words("", 12, second: true);
            if (hit.InPhoto)
            {
                rest.Inlines.Add(new Run { Text = KindGlyphs.Photo, FontFamily = Res<FontFamily>("WinZapIcons") });
            }
            AddHighlighted(rest, hit.Rest.Length > 0 ? Snippet(hit.Rest, query) : Strings.T("Photo"), query);
            MarkFound(rest);
            Put(rest, 0, alone ? 1 : 2);
            if (alone)
            {
                Put(CopyThing(hit.Things[0]), 1);
            }
        }
        return lines;
    }

    /// <summary>An IBAN as it is read, four by four; an address as it is.</summary>
    private static string InGroups(string thing) =>
        thing.Contains('@') ? thing : string.Join(' ', thing.Chunk(4).Select(four => new string(four)));

    /// <summary>Copies it in one piece, as a bank's page takes it; a tick says
    /// so for a moment.</summary>
    private static Button CopyThing(string thing)
    {
        FrameworkElement Icon() => FluentIcons.Make(FluentIcons.Copy, 17, Theme.Brush("TextFillColorSecondaryBrush"));
        var place = new Border { Child = Icon() };
        var after = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        Button copy = InfoPieces.Quiet(place, 26, Strings.T("Copy"), () => { });
        copy.Width = 30;
        // No taller than the line it is on.
        copy.Margin = new Thickness(0, -4, -6, -4);
        copy.Click += (_, _) =>
        {
            Ui.CopyText(thing);
            FrameworkElement tick = FluentIcons.Make(FluentIcons.Tick, 17, Theme.Brush("AccentTextFillColorPrimaryBrush"));
            place.Child = tick;
            Motion.Draw(tick, 17);
            AutomationProperties.SetName(copy, Strings.T("Copied"));
            after.Stop();
            after.Start();
        };
        after.Tick += (_, _) =>
        {
            after.Stop();
            FrameworkElement again = Icon();
            place.Child = again;
            Motion.FadeIn(again);
            AutomationProperties.SetName(copy, Strings.T("Copy"));
        };
        return copy;
    }

    private static MessageItem DocumentOf(FindHit hit) => new() { Kind = "document", FileName = hit.FileName, FileSize = hit.FileSize };

    private static string LinkHost(string link) =>
        Uri.TryCreate(link.Contains("://", StringComparison.Ordinal) ? link : "https://" + link, UriKind.Absolute, out Uri? uri)
            ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host
            : "";

    /// <summary>What it says, from a little before the match, with every
    /// match picked out; what a voice message says after its microphone and
    /// length.</summary>
    private static void AddFoundWords(TextBlock block, FindHit hit, string query)
    {
        Brush? dim = Theme.Brush("TextFillColorSecondaryBrush");
        FontFamily icons = Res<FontFamily>("WinZapIcons")!;
        if (hit.Mine && hit.Status > 0)
        {
            // Our own message: its tick, as in the chat list, the space after
            // it the icon's own.
            block.Inlines.Add(new Run
            {
                Text = hit.Status >= 2 ? KindGlyphs.ListDelivered : KindGlyphs.ListSent,
                FontFamily = icons,
                Foreground = hit.Status >= 3 ? MessageItem.ReadBrush : dim,
            });
        }
        if (hit.Kind is "audio" or "ptv")
        {
            block.Inlines.Add(new Run { Text = hit.Kind == "ptv" ? KindGlyphs.Video : KindGlyphs.Voice, FontFamily = icons, Foreground = dim });
            if (hit.Duration > 0)
            {
                block.Inlines.Add(new Run { Text = Format.Duration(hit.Duration), Foreground = dim });
            }
            string spoken = (hit.Spoken ?? "").ReplaceLineEndings(" ");
            if (spoken.Length > 0)
            {
                List<(int Start, int Length)> matches = hit.Match ? SpokenSearch.Matches(spoken, query) : [];
                int start = SnippetStart(spoken, matches.Count > 0 ? matches[0].Start : 0);
                block.Inlines.Add(new Run { Text = (hit.Duration > 0 ? "  " : "") + (start > 0 ? "…" : "") });
                AddPickedOut(block, spoken[start..], matches.Select(match => (match.Start - start, match.Length)));
            }
            else if (hit.Duration <= 0)
            {
                block.Inlines.Add(new Run { Text = Strings.T(hit.Kind == "ptv" ? "Video message" : "Voice message") });
            }
        }
        else
        {
            // With no words of its own it comes with its kind's name.
            string text = hit.Text switch
            {
                "image" when hit.Kind == "image" => Strings.T("Photo"),
                "video" when hit.Kind == "video" => Strings.T("Video"),
                "document" when hit.Kind == "document" => Strings.T("Document"),
                "\U0001F4CD Location" when hit.Kind == "location" => Strings.T(hit.Duration == 1 ? "Live location" : "Location"),
                _ => hit.Text,
            };
            if (hit.InPhoto)
            {
                // Not what was written under it.
                block.Inlines.Add(new Run { Text = KindGlyphs.Photo, FontFamily = icons, Foreground = dim });
            }
            AddHighlighted(block, Snippet(text, query), query);
        }
    }

    /// <summary>The matches, in bold already, get the accent behind them.</summary>
    private static void MarkFound(TextBlock block)
    {
        var bold = new List<(int Start, int Length)>();
        int at = 0;
        foreach (Inline inline in block.Inlines)
        {
            if (inline is not Run run)
            {
                continue;
            }
            if (run.FontWeight.Weight == Microsoft.UI.Text.FontWeights.SemiBold.Weight)
            {
                bold.Add((at, run.Text.Length));
            }
            at += run.Text.Length;
        }
        MarkFound(block, bold);
    }

    private static void MarkFound(TextBlock block, List<(int Start, int Length)> matches)
    {
        if (matches.Count == 0)
        {
            return;
        }
        var marker = new TextHighlighter { Background = AccentTint.Found, Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush") };
        foreach ((int start, int length) in matches)
        {
            marker.Ranges.Add(new TextRange { StartIndex = start, Length = length });
        }
        block.TextHighlighters.Add(marker);
    }

    // --- its picture ------------------------------------------------------------------------

    private FoundPictures _findPictures = null!;

    /// <summary>At the end of its row: a photo or a video's frame, a
    /// document's page, a link's preview, a place's map; nothing for words
    /// alone.</summary>
    private static FrameworkElement? FindTileOf(FoundPictures pictures, string chat, FindHit hit, string? link, double side)
    {
        if (hit.Kind == "document")
        {
            return DocPage.Make(DocumentOf(hit));
        }
        bool place = hit.Kind == "location";
        if (!hit.Pictured && !place && link is null)
        {
            return null;
        }
        bool round = hit.Kind == "ptv";
        Image image = pictures.Make(chat, hit.Id, side, round);
        var inside = new Grid { Children = { image } };
        if (!hit.Pictured)
        {
            // Under the preview, which not every link has, nor every place.
            FrameworkElement chain = FluentIcons.Make(place ? FluentIcons.Location : FluentIcons.Link, 18, Theme.Brush("TextFillColorSecondaryBrush"));
            chain.HorizontalAlignment = HorizontalAlignment.Center;
            chain.VerticalAlignment = VerticalAlignment.Center;
            inside.Children.Insert(0, chain);
        }
        if (hit.Kind == "video")
        {
            inside.Children.Add(new Border
            {
                Tag = EmptyTile.Play,
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA6, 0, 0, 0)),
                Child = GalleryPiece.Play(8),
            });
        }
        return new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(round ? side / 2 : 6),
            Background = MediaGallery.Under,
            Child = inside,
        };
    }

    // --- the wall ----------------------------------------------------------------------------

    private ListRow FindPhotoRow(FindHit[] three) =>
        new("photos " + three[0].Id, _findPhoto + "\n" + string.Join('\n', three.Select(hit => hit.Id)), () =>
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = FindGap, Margin = new Thickness(0, 0, 0, FindGap) };
            foreach (FindHit hit in three)
            {
                row.Children.Add(FindPhotoTile(hit));
            }
            return row;
        }, live: true);

    private Button FindPhotoTile(FindHit hit)
    {
        bool round = hit.Kind == "ptv";
        var corner = new CornerRadius(round ? _findPhoto / 2 : 6);
        var ring = new Border { CornerRadius = corner, BorderThickness = new Thickness(3), BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"), Opacity = 0, IsHitTestVisible = false };
        if (_findIndex >= 0 && _findHits[_findIndex] == hit.Id)
        {
            ring.Opacity = 1;
            _findRing = ring;
        }
        var inside = new Grid { Children = { _findPictures.Make(_open?.Id ?? "", hit.Id, _findPhoto, round) } };
        if (hit.Kind is "video" or "ptv")
        {
            Border length = InfoMedia.Length((int)hit.Duration);
            if (round)
            {
                length.HorizontalAlignment = HorizontalAlignment.Center;
            }
            inside.Children.Add(length);
        }
        Button tile = PanelTab.Quiet(new Grid
        {
            Children = { new Border { CornerRadius = corner, Background = MediaGallery.Under, Child = inside }, ring },
        }, _findPhoto, 6);
        tile.Width = _findPhoto;
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        tile.VerticalContentAlignment = VerticalAlignment.Stretch;
        string said = $"{hit.Who} · {FindDay(hit.Ts)}";
        ToolTipService.SetToolTip(tile, said);
        AutomationProperties.SetName(tile, $"{Strings.T(hit.Kind == "image" ? "Photo" : "Video")}, {said}");
        tile.Click += (_, _) =>
        {
            NoFindRing();
            _findRing = ring;
            ring.Opacity = 1;
            GoToFound(hit.Id);
        };
        return tile;
    }

    // --- the filters --------------------------------------------------------------------------

    /// <summary>Each filter set, to be taken away with a click; and the mark
    /// on the button they are set with.</summary>
    private void FillFindChips()
    {
        _findDot.Visibility = FindFiltered ? Visibility.Visible : Visibility.Collapsed;
        var chips = new List<(string Key, Button View)>();
        if (_findOnly.Length > 0)
        {
            (string only, string name, string icon) = FindThings.First(thing => thing.Only == _findOnly);
            FrameworkElement sign = FluentIcons.Make(icon, 16, Theme.Brush("AccentTextFillColorPrimaryBrush"));
            sign.Margin = new Thickness(4, 0, 0, 0);
            chips.Add(("only " + only, FindChip(sign, Strings.T(name), DropFindThing)));
        }
        if (_findSender.Length > 0)
        {
            chips.Add(("who " + _findSender, FindChip(
                Picture(_findSender == "me" ? _me : _findSender, _findSenderName, false, 20), _findSenderName,
                () => FilterFind(() => _findSender = _findSenderName = ""))));
        }
        if (_findDays > 0)
        {
            FrameworkElement calendar = FluentIcons.Make(FluentIcons.Calendar, 15, Theme.Brush("TextFillColorSecondaryBrush"));
            calendar.Margin = new Thickness(4, 0, 0, 0);
            chips.Add(("when " + _findDays, FindChip(calendar, Strings.T(FindTimes.First(time => time.Days == _findDays).Name), () => FilterFind(() => _findDays = 0))));
        }
        var before = _findChips.Children.OfType<Button>().Select(chip => chip.Tag as string).ToHashSet();
        _findChips.Children.Clear();
        foreach ((string key, Button chip) in chips)
        {
            chip.Tag = key;
            _findChips.Children.Add(chip);
            if (!before.Contains(key))
            {
                Motion.SlideUp(chip, distance: 6);
            }
        }
        _findChips.Visibility = FindFiltered ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What can be searched for by itself, one beside the other.</summary>
    private static FlowRow FindThingsRow(List<(string Only, Chip Chip)> into, Action<string> pick)
    {
        var row = new FlowRow { Gap = 6, LineGap = 6 };
        foreach ((string only, string name, string icon) in FindThings)
        {
            var chip = new Chip(Strings.T(name), icon, () => pick(only));
            into.Add((only, chip));
            row.Children.Add(chip.View);
        }
        return row;
    }

    /// <summary>Those the open chat has, with the one picked marked.</summary>
    private void ShowFindThings(List<(string Only, Chip Chip)> things, bool still = true)
    {
        foreach ((string only, Chip chip) in things)
        {
            chip.View.Visibility = only != FindMentions || _open?.IsGroup == true ? Visibility.Visible : Visibility.Collapsed;
            chip.View.Opacity = 1;
            chip.Set(only == _findOnly, still);
        }
    }

    /// <summary>Picked in the pane itself: it goes up among the filters set,
    /// and leaves its place empty until the page it was on is gone.</summary>
    private void PickFindThing(string only)
    {
        FrameworkElement from = _findThings.First(thing => thing.Only == only).Chip.View;
        Windows.Foundation.Point place = Motion.PlaceOf(from);
        FilterFind(() => _findOnly = only);
        from.Opacity = 0;
        // Words can go with it.
        _findBox.Focus(FocusState.Programmatic);
        Motion.FlyFrom(_findChips.Children.OfType<Button>().First(), place);
    }

    /// <summary>Taken away: back to where it was, when there is nothing else
    /// to search for.</summary>
    private void DropFindThing()
    {
        string only = _findOnly;
        Windows.Foundation.Point place = Motion.PlaceOf(_findChips.Children.OfType<Button>().First());
        FilterFind(() => _findOnly = "");
        _findBox.Focus(FocusState.Programmatic);
        if (_findStart.Visibility == Visibility.Visible)
        {
            Motion.FlyFrom(_findThings.First(thing => thing.Only == only).Chip.View, place);
        }
    }

    private Button FindChip(FrameworkElement icon, string name, Action drop)
    {
        TextBlock words = InfoPieces.Words(name, 12.5);
        words.MaxWidth = 170;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { icon, words, FluentIcons.MakeSmall(FluentIcons.Small.Dismiss, 9, Theme.Brush("TextFillColorSecondaryBrush")) },
        };
        Button chip = InfoPieces.Quiet(content, 28, Strings.T("Remove this filter"), drop);
        chip.Padding = new Thickness(4, 0, 10, 0);
        chip.CornerRadius = new CornerRadius(14);
        chip.Background = AccentTint.Found;
        AutomationProperties.SetName(chip, $"{name}, {Strings.T("Remove this filter")}");
        return chip;
    }

    /// <summary>Since when, for what alone, and whose: what is picked is
    /// searched for at once.</summary>
    private void ShowFindFilter()
    {
        if (_open is not ChatItem chat)
        {
            return;
        }
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, FlyoutPresenterStyle = PanelSurface(8, 0) };
        var content = new StackPanel { Width = 300 };

        TextBlock when = InfoPieces.Words(Strings.T("When"), 12.5, second: true, strong: true);
        when.Margin = new Thickness(16, 14, 16, 8);
        content.Children.Add(when);
        var times = new Grid { ColumnSpacing = 6, RowSpacing = 6, Margin = new Thickness(16, 0, 16, 12) };
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        times.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        times.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var marks = new List<Action>();
        for (int at = 0; at < FindTimes.Length; at++)
        {
            (int days, string name) = FindTimes[at];
            var ground = new Border { CornerRadius = new CornerRadius(6), Background = Theme.Brush("SubtleFillColorSecondaryBrush") };
            var picked = new Border { CornerRadius = new CornerRadius(6), Background = Theme.Brush("AccentFillColorDefaultBrush"), OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) } };
            TextBlock words = InfoPieces.Words(Strings.T(name), 13);
            words.HorizontalAlignment = HorizontalAlignment.Center;
            Button pill = InfoPieces.Row(new Grid { Children = { ground, picked, words } }, 32, () =>
            {
                FilterFind(() => _findDays = days);
                marks.ForEach(mark => mark());
            });
            AutomationProperties.SetName(pill, words.Text);
            void Mark()
            {
                bool on = _findDays == days;
                picked.Opacity = on ? 1 : 0;
                words.Foreground = Theme.Brush(on ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
                AutomationProperties.SetItemStatus(pill, on ? Strings.T("Selected") : "");
            }
            Mark();
            marks.Add(Mark);
            Grid.SetColumn(pill, at % 2);
            Grid.SetRow(pill, at / 2);
            times.Children.Add(pill);
        }
        content.Children.Add(times);
        content.Children.Add(new Border { Height = 1, Background = Theme.Brush("DividerStrokeColorDefaultBrush") });
        TextBlock alone = InfoPieces.Words(Strings.T("Only"), 12.5, second: true, strong: true);
        alone.Margin = new Thickness(16, 12, 16, 8);
        content.Children.Add(alone);
        var things = new List<(string Only, Chip Chip)>();
        FlowRow thing = FindThingsRow(things, only =>
        {
            // The one picked already, once more: it is taken away.
            FilterFind(() => _findOnly = _findOnly == only ? "" : only);
            ShowFindThings(things, still: false);
        });
        thing.Margin = new Thickness(16, 0, 16, 14);
        ShowFindThings(things);
        content.Children.Add(thing);
        content.Children.Add(new Border { Height = 1, Background = Theme.Brush("DividerStrokeColorDefaultBrush") });
        TextBlock whose = InfoPieces.Words(Strings.T("From"), 12.5, second: true, strong: true);
        whose.Margin = new Thickness(16, 12, 16, 4);
        content.Children.Add(whose);

        object faces = OwnListFaces();
        flyout.Closed += (_, _) => LetGoOfListFaces(faces);
        const string Anyone = "anyone";
        string now = _findSender.Length == 0 ? Anyone : _findSender == "me" ? _me : _findSender;
        var list = new PeopleList(ShowListFace, many: false, chosen: new[] { new PersonRow(now, "") });
        list.Clicked += row =>
        {
            flyout.Hide();
            FilterFind(() => (_findSender, _findSenderName) = row.Id == Anyone ? ("", "") : (row.Id == _me ? "me" : row.Id, row.Name));
        };
        List<PersonRow> People(string query)
        {
            IEnumerable<PersonRow> others = IsSelf(chat.Id) ? Array.Empty<PersonRow>()
                : !chat.IsGroup ? new[] { new PersonRow(chat.Id, chat.Name, Verified: chat.Verified) }
                : _mentionMembers.TryGetValue(chat.Id, out List<(string Id, string Name, string Number)>? members)
                    ? members.Where(member => member.Id != _me).Select(member => new PersonRow(member.Id, member.Name.Length > 0 ? member.Name : member.Number))
                    : AllChatMessages().Where(message => !message.FromMe && message.SenderId.Length > 0)
                        .DistinctBy(message => message.SenderId)
                        .Select(message => new PersonRow(message.SenderId, message.SenderTitle.Length > 0 ? message.SenderTitle : Phone.Format(message.SenderId)));
            return new[] { new PersonRow(Anyone, Strings.T("Anyone"), Icon: FluentIcons.People), new PersonRow(_me, Strings.T("You")) }
                .Concat(others.OrderBy(person => person.Name, NameOrder))
                // Ourselves by our name too.
                .Where(person => Found(query, person.Id, person.Name) || (person.Id == _me && Found(query, _me, OwnName())))
                .ToList();
        }
        var search = new TextBox { PlaceholderText = Strings.T("Search name or number") };
        AutomationProperties.SetName(search, search.PlaceholderText);
        Border field = PanelSearch.Field(search);
        field.Margin = new Thickness(16, 4, 16, 6);
        content.Children.Add(field);
        content.Children.Add(list.View);
        void Fill()
        {
            List<PersonRow> people = People("");
            bool many = people.Count > FindPeopleShown;
            field.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
            // As high as they need, up to four and a half: more to scroll to.
            list.View.Height = Math.Min(people.Count, 4.5) * 52 + 10;
            string query = many ? search.Text.Trim() : "";
            list.Show(query.Length > 0 ? People(query) : people, ready: query.Length > 0);
        }
        search.TextChanged += (_, _) => Fill();
        search.PreviewKeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                case VirtualKey.Down:
                    list.Step(+1);
                    args.Handled = true;
                    break;
                case VirtualKey.Up:
                    list.Step(-1);
                    args.Handled = true;
                    break;
                case VirtualKey.Enter:
                    args.Handled = list.PickLit();
                    break;
            }
        };
        Fill();
        if (chat.IsGroup && !_mentionMembers.ContainsKey(chat.Id))
        {
            Action arrived = Fill;
            _membersArrived = arrived;
            flyout.Closed += (_, _) =>
            {
                if (ReferenceEquals(_membersArrived, arrived))
                {
                    _membersArrived = null;
                }
            };
            if (_mentionAsked.Add(chat.Id))
            {
                Engine.MentionMembers(chat.Id);
            }
        }
        flyout.Content = content;
        flyout.ShowAt(_findFilter);
    }

    // --- the last searches ------------------------------------------------------------------

    /// <summary>Searched for in this chat and gone to: first among its last.</summary>
    private void RememberFind(string query)
    {
        if (query.Length < 2 || _open is not { Locked: false } chat)
        {
            return;
        }
        Dictionary<string, List<string>> kept = _settings.FindWords;
        List<string> words = kept.GetValueOrDefault(chat.Id) ?? new List<string>();
        if (words.Count > 0 && words[0] == query)
        {
            return;
        }
        words.RemoveAll(word => word.Equals(query, StringComparison.CurrentCultureIgnoreCase));
        words.Insert(0, query);
        if (words.Count > FindWordsKept)
        {
            words.RemoveRange(FindWordsKept, words.Count - FindWordsKept);
        }
        // The chat last searched in is last: the first is the one to go.
        kept.Remove(chat.Id);
        kept[chat.Id] = words;
        if (kept.Count > FindChatsKept)
        {
            kept.Remove(kept.Keys.First());
        }
        _settings.Save();
    }

    /// <summary>The chat is deleted: what was searched for in it goes too.</summary>
    private void ForgetFind(string chat)
    {
        if (_settings.FindWords.Remove(chat))
        {
            _settings.Save();
        }
    }

    private void FillFindWords()
    {
        _findWords.Children.Clear();
        if (_open is not { Locked: false } chat || _settings.FindWords.GetValueOrDefault(chat.Id) is not { Count: > 0 } words)
        {
            return;
        }
        Button clear = InfoPieces.Small(InfoPieces.Words(Strings.T("Clear"), 12.5), () =>
        {
            _settings.FindWords.Remove(chat.Id);
            _settings.Save();
            FillFindWords();
        });
        ((TextBlock)clear.Content).Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
        TextBlock heading = InfoPieces.Words(Strings.T("Recent searches"), 12.5, second: true, strong: true);
        Grid head = InfoPieces.TwoEnds(8, heading, clear);
        head.Margin = new Thickness(FindSide, -4, FindSide - 10, 2);
        _findWords.Children.Add(head);
        foreach (string word in words)
        {
            Grid line = InfoPieces.Columns(12,
                (FluentIcons.Make(FluentIcons.History, 17, Theme.Brush("TextFillColorSecondaryBrush")), false),
                (InfoPieces.Words(word, 14), true));
            Button row = InfoPieces.Row(line, 38, () =>
            {
                _findBox.Text = word;
                _findBox.SelectionStart = word.Length;
                _findBox.Focus(FocusState.Programmatic);
                _findEnters = true;
                RunFind();
            });
            row.Margin = new Thickness(FindSide - 10, 0, FindSide - 10, 0);
            AutomationProperties.SetName(row, word);
            _findWords.Children.Add(row);
        }
        _findWords.Children.Add(new Border { Height = 16 });
    }

    // --- going to a day ------------------------------------------------------------------------

    /// <summary>The calendar under a day's label in the chat, while it is open.</summary>
    private DayCalendar? _jumpCalendar;

    private void AskDayCounts(long[] times)
    {
        if (_open is ChatItem chat)
        {
            Engine.GetDayCounts(chat.Id, times);
        }
    }

    private void GoToDay(DateTime day)
    {
        if (_open is ChatItem chat)
        {
            Engine.MessageAt(chat.Id, DayCalendar.StartOf(day));
        }
    }

    /// <summary>The "day_counts" event.</summary>
    private void DayCountsArrived(JsonElement json)
    {
        if (_open?.Id != json.GetProperty("chat").GetString())
        {
            return;
        }
        long from = json.GetProperty("from").GetInt64(), first = json.GetProperty("first").GetInt64();
        int[] counts = json.GetProperty("counts").EnumerateArray().Select(count => count.GetInt32()).ToArray();
        _jumpCalendar?.Arrived(from, counts, first);
        if (!_findOpen)
        {
            return;
        }
        _findCalendar.Arrived(from, counts, first);
        _findOldestPart.Visibility = first > 0 ? Visibility.Visible : Visibility.Collapsed;
        _findOldestDay.Text = first > 0 ? DayCalendar.LocalDay(first).ToString(Strings.Dates("d MMMM yyyy")) : "";
    }

    /// <summary>The calendar, from a day's label in the chat.</summary>
    private void ShowDateJumpFlyout(FrameworkElement anchor, long referenceTs)
    {
        if (_open is null)
        {
            return;
        }
        var flyout = new Flyout { FlyoutPresenterStyle = PanelSurface(8, 0) };
        var calendar = new DayCalendar(times => AskDayCounts(times), day =>
        {
            flyout.Hide();
            GoToDay(day);
        })
        {
            View = { Width = 320, Margin = new Thickness(18, 10, 18, 8) },
        };
        _jumpCalendar = calendar;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_jumpCalendar, calendar))
            {
                _jumpCalendar = null;
            }
        };
        calendar.Start(referenceTs > 0 ? DayCalendar.LocalDay(referenceTs) : DateTime.Today);
        flyout.Content = calendar.View;
        flyout.ShowAt(anchor);
    }
}
