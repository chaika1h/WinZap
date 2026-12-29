using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// The Calls section: on the left the calls, by day, under a row of the
/// favourites and tabs (all, missed, groups), and a box that finds a call, a
/// person or whose a number is; New call in their place. On the right the
/// calls' start or a call's info (MainWindow.CallInfo.cs).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A call as the Calls list keeps it. People: the others in a
    /// few people's call without a group, else nobody.</summary>
    private sealed record CallRecord(string Id, string Peer, string Name, bool FromMe, long Ts, long Duration, bool Video, string Result, (string Id, string Name)[] People)
    {
        /// <summary>One that rang until the caller gave up: not one we
        /// declined, nor one the phone's log doesn't say.</summary>
        public bool Missed => !FromMe && Result is "missed" or "cancelled";

        public bool Declined => !FromMe && Result == "rejected";

        /// <summary>Theirs, and nobody here took it: what is shown in red.</summary>
        public bool Untaken => Missed || Declined;

        public string Kind => FromMe ? "outgoing" : Missed ? "missed" : "incoming";

        /// <summary>With the same people as another.</summary>
        public bool SamePeople(CallRecord other) =>
            People.Length > 0 || other.People.Length > 0
                ? People.Select(one => one.Id).ToHashSet().SetEquals(other.People.Select(one => one.Id))
                : Peer == other.Peer;
    }

    private List<CallRecord> _callRecords = [];
    private Grid _callsListPart = null!;
    private Grid _newCallPart = null!;
    private RowList _callsRows = null!;
    private RowList _newCallRows = null!;
    private TextBox _callsSearch = null!;
    private TextBox _newCallSearch = null!;
    private NumberAsk _callsNumber = null!;
    private NumberAsk _newCallNumber = null!;
    private ListTabs _callsTabs = null!;
    private const string MissedTab = "missed", GroupsTab = "groups";
    /// <summary>The tab picked; empty for all the calls.</summary>
    private string _callsTab = "";
    /// <summary>The calls as the list has them, a row's together, by the
    /// key of their row.</summary>
    private Dictionary<string, List<CallRecord>> _callGroups = new();
    /// <summary>Whose faces are in the favourites' row.</summary>
    private List<string> _callFavourites = [];

    // --- the page ---------------------------------------------------------------

    private FrameworkElement BuildCallsPage()
    {
        var layout = new Grid();
        layout.ColumnDefinitions.Add(ListColumn());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _callsListPart = BuildCallsListPart();
        _newCallPart = BuildNewCallPart();
        _newCallPart.Visibility = Visibility.Collapsed;
        layout.Children.Add(new Grid { Children = { _callsListPart, _newCallPart } });

        _callsStart = BuildCallsStart();
        _callInfo = BuildCallInfo();
        _callInfo.Visibility = Visibility.Collapsed;
        FrameworkElement layer = Layer(new Grid { Children = { _callsStart, _callInfo } });
        Grid.SetColumn(layer, 1);
        layout.Children.Add(layer);
        AddListGrip(layout);
        ShowCallsTabs();
        return layout;
    }

    /// <summary>A page of the left column: its header, its search field,
    /// what is between that and its rows, and the rows.</summary>
    private static Grid CallsPart(Grid header, TextBox search, FrameworkElement? tabs, RowList rows)
    {
        Border field = PanelSearch.Field(search);
        field.Margin = new Thickness(16, 0, 16, tabs is null ? 8 : 2);
        ListView list = rows.View;
        // As the chat list: its rows as far in, and lit as round.
        list.Padding = new Thickness(4, 0, 4, 16);
        list.Resources["ListViewItemCornerRadius"] = new CornerRadius(8);
        var part = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { header, field, list },
        };
        Grid.SetRow(field, 1);
        Grid.SetRow(list, 3);
        if (tabs is not null)
        {
            Grid.SetRow(tabs, 2);
            part.Children.Add(tabs);
        }
        return part;
    }

    private Grid BuildCallsListPart()
    {
        Grid header = SectionHeader();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(SectionTitle(Strings.T("Calls")));
        Button add = SectionAdd(Strings.T("New call"), ShowNewCall);
        Grid.SetColumn(add, 1);
        header.Children.Add(add);

        _callsNumber = NewNumberAsk(RebuildCallsList);
        _callsSearch = CallSearchBox(_callsNumber, () =>
        {
            RebuildCallsList();
            _callsRows.ToTop();
        });
        _callsTabs = new ListTabs(PickCallsTab, Strings.T("More"), MoreCallsTabs);
        _callsRows = new RowList(marks: true, bare: true);
        bool heard = false;
        _callsRows.View.Loaded += (_, _) =>
        {
            if (!heard && Descendant<ScrollViewer>(_callsRows.View) is ScrollViewer scroll)
            {
                heard = true;
                scroll.ViewChanged += (_, _) => _callsTabs.Lined = scroll.VerticalOffset > 1;
            }
        };
        return CallsPart(header, _callsSearch, _callsTabs.View, _callsRows);
    }

    /// <summary>The box over the calls and over New call: a name, or a
    /// number, which WhatsApp is asked about.</summary>
    private TextBox CallSearchBox(NumberAsk number, Action changed)
    {
        var box = new TextBox { PlaceholderText = Strings.T("Name or number") };
        AutomationProperties.SetName(box, Strings.T("Search name or number"));
        box.TextChanged += (_, _) =>
        {
            string text = box.Text.Trim();
            number.Type(Phone.Typed(text) ? text : "", tell: false);
            changed();
        };
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && box.Text.Length > 0)
            {
                box.Text = "";
                args.Handled = true;
            }
            else if (args.Key == Windows.System.VirtualKey.Enter && number.Is == NumberIs.Found && Callable(number.Id, "person"))
            {
                StartVoiceCall(number.Id);
                args.Handled = true;
            }
        };
        return box;
    }

    private (string Key, string Name, int Count)[] CallsTabs() =>
    [
        ("", Strings.T("All"), 0),
        (MissedTab, Strings.T("Missed"), MissedAnew()),
        (GroupsTab, Strings.T("Groups"), 0),
    ];

    /// <summary>How many called and weren't answered since the calls were
    /// last looked at.</summary>
    private int MissedAnew() => UnreturnedCalls().Count(theirs => theirs[0].Ts > _settings.CallsSeenAt);

    private void ShowCallsTabs()
    {
        _callsTabs?.Show(CallsTabs(), _callsTab, moreAlways: false);
        ShowCallsBadge();
    }

    /// <summary>The same number on the sidebar, until Calls is opened.</summary>
    private void ShowCallsBadge() => SetBadge("calls", _activePage == "calls" ? 0 : MissedAnew());

    private void PickCallsTab(string tab)
    {
        if (tab == _callsTab)
        {
            return;
        }
        _callsTab = tab;
        if (tab == MissedTab)
        {
            CallsSeen();
        }
        ShowCallsTabs();
        RebuildCallsList();
        _callsRows.ToTop();
        Motion.FadeIn(_callsRows.View, 0.35);
    }

    /// <summary>The calls were looked at: the number beside Missed is of
    /// those that come after. Not at once, or it would never be seen itself:
    /// as they are left, or as those missed are asked for.</summary>
    private void CallsSeen()
    {
        if (SeenCalls().FirstOrDefault() is CallRecord last && last.Ts > _settings.CallsSeenAt)
        {
            _settings.CallsSeenAt = last.Ts;
            _settings.Save();
            ShowCallsTabs();
        }
    }

    /// <summary>All the tabs, when not all fit in a narrow column.</summary>
    private void MoreCallsTabs(FrameworkElement at)
    {
        MenuFlyout menu = WindowMenu();
        foreach ((string key, string name, _) in CallsTabs())
        {
            var item = new RadioMenuFlyoutItem { Text = name, GroupName = "calls", IsChecked = key == _callsTab };
            item.Click += (_, _) => PickCallsTab(key);
            menu.Items.Add(item);
        }
        menu.ShowAt(at);
    }

    /// <summary>The voice and video call marks: Windows' own, outlined, as
    /// its menus draw them (Segoe Fluent Icons), everywhere a call is.</summary>
    private const string VoiceCallGlyph = "\uE717";
    private const string VideoCallGlyph = "\uE714";

    /// <summary>A call mark, the size asked.</summary>
    private static FontIcon CallGlyph(string glyph, double size, Brush? ink)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (ink is not null)
        {
            icon.Foreground = ink;
        }
        return icon;
    }

    /// <summary>A round, borderless button with a mark (a call's, say).</summary>
    private static Button MarkButton(FrameworkElement mark, string tip, Action click)
    {
        var button = new Button
        {
            Content = mark,
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A person's picture, or a group's tinted icon.</summary>
    private FrameworkElement CallAvatar(string peer, string name, double size)
    {
        if (peer.EndsWith("@g.us", StringComparison.Ordinal))
        {
            return TileAvatar(peer, size, square: false);
        }
        PersonPicture picture = Faces.Make(peer, name, size);
        WhenPicture(peer, source => picture.ProfilePicture = source);
        return picture;
    }

    /// <summary>The name a call shows: its chat's, else the one it came with, else the number.</summary>
    private string CallName(string peer, string given)
    {
        string name = _allChats.FirstOrDefault(chat => chat.Id == peer)?.Name ?? "";
        if (name.Length == 0)
        {
            name = given;
        }
        return name.Length > 0 ? name : Phone.Format(peer);
    }

    /// <summary>Whose call it was: the person or group, or a few people by
    /// first name ("Ada, Deniz and Ali").</summary>
    private string CallTitle(CallRecord call)
    {
        string First(int at) => FirstName(CallName(call.People[at].Id, call.People[at].Name));
        return call.People.Length switch
        {
            0 => CallName(call.Peer, call.Name),
            1 => First(0),
            2 => Strings.F($"{First(0)} and {First(1)}"),
            3 => Strings.F($"{First(0)}, {First(1)} and {First(2)}"),
            _ => Strings.F($"{First(0)}, {First(1)} and {call.People.Length - 2} others"),
        };
    }

    /// <summary>A few people's pictures in the place of one: two at opposite
    /// corners, or three, one over the other two.</summary>
    private FrameworkElement PeopleAvatar((string Id, string Name)[] people, double size)
    {
        bool two = people.Length == 2;
        double part = Math.Round(size * (two ? 0.58 : 0.5));
        double far = size - part;
        (double X, double Y)[] places = two
            ? new[] { (0.0, 0.0), (far, far) }
            : new[] { (far / 2, 1.0), (0.0, far - 1), (far, far - 1) };
        var all = new Grid { Width = size, Height = size };
        foreach (((string id, string name), (double x, double y)) in people.Zip(places))
        {
            FrameworkElement one = CallAvatar(id, CallName(id, name), part);
            one.HorizontalAlignment = HorizontalAlignment.Left;
            one.VerticalAlignment = VerticalAlignment.Top;
            one.Margin = new Thickness(x, y, 0, 0);
            all.Children.Add(one);
        }
        return all;
    }

    /// <summary>The buttons to call somebody, or a group.</summary>
    /// <param name="hovering">There while the pointer is on the row: not
    /// where the Tab key stops.</param>
    private StackPanel CallTools(string peer, bool hovering = false)
    {
        Button Tool(string icon, string tip, Action click)
        {
            Button tool = InfoPieces.Tool(icon, tip, click, width: 32, height: 32, size: 18);
            tool.IsTabStop = !hovering;
            return tool;
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Tool(FluentIcons.Video, Strings.T("Video call"), () => VideoCall(peer)),
                Tool(FluentIcons.Call, Strings.T("Voice call"), () => Call(peer)),
            },
        };
    }

    // --- the list -----------------------------------------------------------------

    /// <summary>The "calls" event: the history, newest first, and when we
    /// wrote to those whose calls were missed.</summary>
    private void CallsArrived(JsonElement json)
    {
        foreach (JsonProperty written in json.GetProperty("written").EnumerateObject())
        {
            NoteWrote(written.Name, written.Value.GetInt64());
        }
        _callRecords = json.GetProperty("calls").EnumerateArray()
            .Select(call => new CallRecord(
                call.GetProperty("id").GetString() ?? "",
                call.GetProperty("peer").GetString() ?? "",
                call.GetProperty("name").GetString() ?? "",
                call.GetProperty("from_me").GetBoolean(),
                call.GetProperty("ts").GetInt64(),
                call.GetProperty("duration").GetInt64(),
                call.GetProperty("video").GetBoolean(),
                call.GetProperty("result").GetString() ?? "",
                call.GetProperty("people").EnumerateArray()
                    .Select(one => (one.GetProperty("id").GetString() ?? "", one.GetProperty("name").GetString() ?? ""))
                    .ToArray()))
            .Where(call => call.Peer.Length > 0)
            .ToList();
        ShowCallsTabs();
        RebuildCallsList();
        ShowUnreturned();
        ShowWaiting();
        // The info open: its calls as they are now.
        if (_callInfoOf is not null)
        {
            FillCallLines();
        }
    }

    /// <summary>The calls that may be seen: not those with a locked chat.</summary>
    private IEnumerable<CallRecord> SeenCalls() => _callRecords.Where(call => !HiddenChat(call.Peer));

    /// <summary>How far back a call missed is still told of (the engine's
    /// MISSED_KEPT is the same).</summary>
    private static readonly TimeSpan MissedKept = TimeSpan.FromDays(7);

    /// <summary>When we last wrote in a chat, as far as that is known here:
    /// from the engine with the calls, and from the chats as they change.</summary>
    private readonly Dictionary<string, long> _wroteAt = new();

    private void NoteWrote(string chat, long ts)
    {
        if (ts > _wroteAt.GetValueOrDefault(chat))
        {
            _wroteAt[chat] = ts;
        }
    }

    /// <summary>The chats came: whose last message is ours was written to.
    /// Kept, as their answer is the chat's last message then.</summary>
    private void NoteWrote()
    {
        foreach (ChatItem chat in _allChats)
        {
            if (chat.LastFromMe)
            {
                NoteWrote(chat.Id, chat.LastTs);
            }
        }
    }

    /// <summary>Whom a call was with: one chat, or a few people.</summary>
    private static string CallWith(CallRecord call) =>
        call.People.Length > 0 ? string.Join(' ', call.People.Select(one => one.Id).Order(StringComparer.Ordinal)) : call.Peer;

    /// <summary>Theirs needn't be returned: not told of any more, until they
    /// call again. The list of calls has them all the same.</summary>
    /// <param name="last">The last of them.</param>
    private void LetGoOfCalls(CallRecord last)
    {
        // Those told of no more by their age needn't be known.
        long since = DateTimeOffset.UtcNow.Subtract(MissedKept).ToUnixTimeSeconds();
        foreach (string old in _settings.CallsLetGo.Where(one => one.Value < since).Select(one => one.Key).ToList())
        {
            _settings.CallsLetGo.Remove(old);
        }
        _settings.CallsLetGo[CallWith(last)] = last.Ts;
        _settings.Save();
        ShowCallsTabs();
    }

    /// <summary>Who called lately and wasn't answered since: not called
    /// back, not talked with, not written to, nor let go of. Each with the
    /// calls missed.</summary>
    private List<List<CallRecord>> UnreturnedCalls()
    {
        long since = DateTimeOffset.UtcNow.Subtract(MissedKept).ToUnixTimeSeconds();
        var over = new HashSet<string>();
        var missed = new Dictionary<string, List<CallRecord>>();
        foreach (CallRecord call in SeenCalls().TakeWhile(call => call.Ts >= since))
        {
            string who = CallWith(call);
            if (over.Contains(who))
            {
                continue;
            }
            // A few people's call is under one of them: writing to that one
            // answers nobody else.
            if (!call.Missed || call.Ts <= _settings.CallsLetGo.GetValueOrDefault(who)
                || (call.People.Length == 0 && _wroteAt.GetValueOrDefault(call.Peer) > call.Ts))
            {
                over.Add(who);
                continue;
            }
            if (!missed.TryGetValue(who, out List<CallRecord>? theirs))
            {
                missed[who] = theirs = [];
            }
            theirs.Add(call);
        }
        return missed.Values.OrderByDescending(theirs => theirs[0].Ts).ToList();
    }

    /// <summary>Calls one after another with the same person on the same
    /// day, whoever called: a row for the voice ones and one for the video
    /// ones. Those missed have their own, for the red to stand out.</summary>
    private static List<List<CallRecord>> GroupCalls(IEnumerable<CallRecord> calls)
    {
        var groups = new List<List<CallRecord>>();
        CallRecord? last = null;
        // Where the rows of the calls one after another begin.
        int run = 0;
        foreach (CallRecord call in calls)
        {
            if (last is null || !last.SamePeople(call) || Day(last.Ts) != Day(call.Ts))
            {
                run = groups.Count;
            }
            last = call;
            List<CallRecord>? alike = groups.Skip(run)
                .FirstOrDefault(group => group[0].Video == call.Video && group[0].Missed == call.Missed);
            if (alike is not null)
            {
                alike.Add(call);
            }
            else
            {
                groups.Add([call]);
            }
        }
        return groups;
    }

    private static DateTime Day(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.Date;

    /// <summary>A row's key: its first call's, which stays the same as
    /// newer ones join it.</summary>
    private static string RowKey(List<CallRecord> group) => group[^1].Id;

    /// <summary>The day a heading is for: a name for the last week's, then
    /// the date.</summary>
    private static string CallDay(long seconds)
    {
        DateTime day = Day(seconds), today = DateTime.Today;
        return (today - day).TotalDays < 7 ? Format.DayLabel(seconds) : day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy");
    }

    /// <summary>How many rows of calls there are at most, and people a
    /// search puts over them.</summary>
    private const int CallsShown = 500, PeopleShown = 5;

    /// <summary>The list as the calls, the tab and the search box have it
    /// now; the rows that would look the same stay the ones they are.</summary>
    private void RebuildCallsList()
    {
        if (_callsRows is null)
        {
            return;
        }
        var rows = new List<ListRow>();
        string query = _callsSearch.Text.Trim();
        _callsTabs.View.Visibility = query.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (query.Length == 0)
        {
            ListCalls(rows);
        }
        else
        {
            FindCalls(rows, query);
        }
        _callsRows.Show(rows);
        PaintCallRows();
    }

    /// <summary>The calls of the tab picked, by day; over all of them, the
    /// favourites.</summary>
    private void ListCalls(List<ListRow> rows)
    {
        if (_callsTab.Length == 0)
        {
            FavouritesRow(rows);
        }
        List<List<CallRecord>> groups = GroupCalls(SeenCalls().Where(call => _callsTab switch
        {
            MissedTab => call.Missed,
            GroupsTab => call.People.Length > 0 || IsGroupId(call.Peer),
            _ => true,
        })).Take(CallsShown).ToList();
        KeepGroups(groups);
        if (groups.Count == 0)
        {
            rows.Add(NothingRow(Strings.T(_callsTab switch
            {
                MissedTab => "No missed calls",
                GroupsTab => "No group calls",
                _ => "No recent calls",
            })));
        }
        DateTime day = default;
        foreach (List<CallRecord> group in groups)
        {
            if (Day(group[0].Ts) != day)
            {
                day = Day(group[0].Ts);
                rows.Add(FoundHeading(CallDay(group[0].Ts)));
            }
            rows.Add(RecentRow(group, Format.Clock(group[0].Ts)));
        }
    }

    /// <summary>What a query finds: whose number it is, people to call, and
    /// calls.</summary>
    private void FindCalls(List<ListRow> rows, string query)
    {
        NumberRow(rows, query, _callsNumber);
        List<PersonRow> people = PeopleToCall(query).Where(person => person.Id != _callsNumber.Id).Take(PeopleShown).ToList();
        if (people.Count > 0)
        {
            rows.Add(FoundHeading("Contacts"));
            rows.AddRange(people.Select(person => CalleeRow("person " + person.Id, person, () => ShowCallInfo(CallWith(person.Id, person.Name), "person " + person.Id))));
        }
        List<List<CallRecord>> groups = GroupCalls(SeenCalls().Where(call => call.People.Length > 0
            ? call.People.Any(one => PersonMatches(one.Id, CallName(one.Id, one.Name), query))
            : PersonMatches(call.Peer, CallName(call.Peer, call.Name), query))).Take(CallsShown).ToList();
        KeepGroups(groups);
        if (groups.Count > 0)
        {
            rows.Add(FoundHeading("Calls"));
            rows.AddRange(groups.Select(group => RecentRow(group, Format.ListTime(group[0].Ts))));
        }
        if (rows.Count == 0)
        {
            rows.Add(NothingRow(Strings.F($"“{query}” wasn't found")));
        }
    }

    private void KeepGroups(List<List<CallRecord>> groups) =>
        _callGroups = groups.DistinctBy(RowKey).ToDictionary(RowKey);

    private static ListRow NothingRow(string words) => new("nothing", words, () =>
    {
        TextBlock line = InfoPieces.Words(words, 14, second: true);
        line.Margin = new Thickness(16, 40, 16, 0);
        line.TextAlignment = TextAlignment.Center;
        line.TextWrapping = TextWrapping.Wrap;
        return line;
    }, name: words);

    /// <summary>The number typed: what is known of it so far, or who it is.</summary>
    private void NumberRow(List<ListRow> rows, string query, NumberAsk number)
    {
        if (!Phone.Typed(query))
        {
            return;
        }
        rows.Add(new ListRow("number", NumberLook(number), () =>
        {
            FrameworkElement answer = NumberAnswer(number, act => act());
            answer.Margin = new Thickness(12, 8, 12, 4);
            return answer;
        }, live: true));
    }

    /// <summary>How many faces fit side by side.</summary>
    private const int FavouritesShown = 5;

    /// <summary>The favourites, those called most first: a row of faces.</summary>
    private void FavouritesRow(List<ListRow> rows)
    {
        List<ChatItem> favourites = _allChats
            .Where(chat => chat.Favorite && chat.Kind == "person" && !IsSelf(chat.Id) && !HiddenChat(chat.Id))
            .OrderByDescending(chat => _callRecords.Count(call => call.Peer == chat.Id))
            .ThenBy(chat => chat.Name, NameOrder)
            .Take(FavouritesShown)
            .ToList();
        _callFavourites = favourites.Select(chat => chat.Id).ToList();
        if (favourites.Count == 0)
        {
            return;
        }
        rows.Add(FoundHeading("Favorites"));
        rows.Add(new ListRow("favourites", string.Join('\n', favourites.Select(chat => chat.Id + chat.Name)), () =>
        {
            var faces = new Grid { Padding = new Thickness(6, 0, 6, 4) };
            for (int column = 0; column < FavouritesShown; column++)
            {
                faces.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int column = 0; column < favourites.Count; column++)
            {
                Button face = FavouriteFace(favourites[column].Id, favourites[column].Name);
                Grid.SetColumn(face, column);
                faces.Children.Add(face);
            }
            return faces;
        }, live: true));
    }

    private Button FavouriteFace(string id, string name)
    {
        FrameworkElement picture = CallAvatar(id, name, 44);
        picture.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock words = InfoPieces.Words(FirstName(name), 12);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        Button face = PanelTab.Quiet(new StackPanel { Spacing = 5, Children = { picture, words } }, 78, 8);
        face.Padding = new Thickness(3, 0, 3, 0);
        face.HorizontalAlignment = HorizontalAlignment.Stretch;
        face.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTipService.SetToolTip(face, name);
        AutomationProperties.SetName(face, name);
        face.Click += (_, _) => ShowCallInfo(CallWith(id, name), null);
        return face;
    }

    /// <summary>Somebody's picture is another now: the rows with it are
    /// drawn again.</summary>
    private void CallPictureChanged(string id)
    {
        bool Shows(ListRow row) => row.Key.EndsWith(id, StringComparison.Ordinal)
            || (row.Key == "favourites" && _callFavourites.Contains(id))
            || (row.Key == "number" && (_callsNumber.Id == id || _newCallNumber.Id == id))
            || (_callGroups.TryGetValue(row.Key, out List<CallRecord>? group) && (group[0].Peer == id || group[0].People.Any(one => one.Id == id)));
        _callsRows.Redraw(Shows);
        _newCallRows.Redraw(Shows);
        ShowUnreturned();
        ShowWaiting();
    }

    /// <summary>A row of calls: the face, the name, and which way they went,
    /// how, and how long they were (or how many). That line is red when the
    /// last of theirs wasn't taken, whatever became of those before it.</summary>
    /// <param name="time">Under a day's heading the hour, else the day.</param>
    private ListRow RecentRow(List<CallRecord> group, string time)
    {
        CallRecord first = group[0];
        string key = RowKey(group), name = CallTitle(first), line = CallsLine(group);
        bool several = first.People.Length > 0;
        bool untaken = group.Find(call => !call.FromMe)?.Untaken == true;
        bool made = group.Any(call => call.FromMe), taken = group.Any(call => !call.FromMe);
        bool verified = !several && IsVerifiedChat(first.Peer);
        string look = string.Join('\n', name, line, time, untaken, taken, made, verified, string.Join(' ', first.People.Select(one => one.Id)));
        return new ListRow(key, look, () =>
        {
            Brush? ink = untaken ? InfoPieces.Danger : Res<Brush>("TextFillColorSecondaryBrush");
            var under = new List<(FrameworkElement, bool)>();
            if (taken)
            {
                under.Add((FluentIcons.MakeSmall(FluentIcons.Small.In, 13, ink), false));
            }
            if (made)
            {
                under.Add((FluentIcons.MakeSmall(FluentIcons.Small.Out, 13, Res<Brush>("TextFillColorSecondaryBrush")), false));
            }
            TextBlock words = InfoPieces.Words(line, 12.5);
            words.Foreground = ink;
            under.Add((words, true));
            Grid below = InfoPieces.Columns(5, under.ToArray());
            below.Padding = new Thickness(0);
            FrameworkElement when = InfoPieces.Words(time, 12, second: true);
            bool callable = !several && (Callable(first.Peer, "person") || Callable(first.Peer, "group"));
            return CallLine(several ? PeopleAvatar(first.People, CallFace) : CallAvatar(first.Peer, name, CallFace),
                NameWithBadge(InfoPieces.Words(name, 14.5), verified), below, when, callable ? () => CallTools(first.Peer, hovering: true) : null);
        }, () => ShowCallInfo(first, key), $"{name}, {line}, {time}");
    }

    /// <summary>"Outgoing · video · 20 sec", "Outgoing · voice · 3 calls",
    /// "Missed voice call".</summary>
    private static string CallsLine(List<CallRecord> group)
    {
        CallRecord first = group[0];
        if (first.Missed)
        {
            return (first.Video, group.Count) switch
            {
                (true, 1) => Strings.T("Missed video call"),
                (false, 1) => Strings.T("Missed voice call"),
                (true, _) => Strings.F($"{group.Count} missed video calls"),
                _ => Strings.F($"{group.Count} missed voice calls"),
            };
        }
        bool made = group.Any(call => call.FromMe), taken = group.Any(call => !call.FromMe);
        string way = Strings.T(made && taken ? "Incoming and outgoing" : made ? "Outgoing" : "Incoming");
        string kind = Strings.T(first.Video ? "video" : "voice", "call");
        string more = group.Count > 1 ? Strings.F($"{group.Count} calls") : Strings.Within(CallOutcome(first));
        return more.Length > 0 ? $"{way} · {kind} · {more}" : $"{way} · {kind}";
    }

    /// <summary>How long a call was; for one not taken, what came of it (a
    /// missed group call has the group's length: not ours, so not told).</summary>
    private static string CallOutcome(CallRecord call) => call.Result switch
    {
        _ when call.Missed => "",
        _ when call.Duration > 0 => Format.CallLength(call.Duration),
        "answered" or "other" => "",
        "rejected" => Strings.T("Declined", "call"),
        _ when call.FromMe => Strings.T("Unanswered"),
        _ => "",
    };

    /// <summary>The size of the faces in the calls' lists, and how high their rows are.</summary>
    private const double CallFace = 42, CallRowHeight = 60;

    /// <summary>A row of the calls' lists: a face, a name with a line under
    /// it, and at its end something, in the place of which the buttons come
    /// while the pointer rests on the row.</summary>
    private static Grid CallLine(FrameworkElement face, FrameworkElement name, FrameworkElement? under, FrameworkElement end, Func<FrameworkElement>? tools)
    {
        Grid row = InfoPieces.Person(face, name, under, end);
        row.Padding = new Thickness(16, 0, 16, 0);
        row.Height = CallRowHeight;
        if (tools is not null)
        {
            RowTools.Give(row, end, tools);
        }
        return row;
    }

    // --- New call ---------------------------------------------------------------

    private Grid BuildNewCallPart()
    {
        Grid header = SectionHeader(back: true);
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(SectionBack(Strings.T("Back"), CloseNewCall));
        TextBlock title = SectionTitle(Strings.T("New call"));
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        _newCallNumber = NewNumberAsk(RebuildNewCall);
        _newCallSearch = CallSearchBox(_newCallNumber, () =>
        {
            RebuildNewCall();
            _newCallRows.ToTop();
        });
        _newCallRows = new RowList(marks: false, bare: true);
        return CallsPart(header, _newCallSearch, null, _newCallRows);
    }

    private void ShowNewCall()
    {
        _newCallSearch.Text = "";
        Engine.GetContacts();
        _callsListPart.Visibility = Visibility.Collapsed;
        _newCallPart.Visibility = Visibility.Visible;
        RebuildNewCall();
        _newCallRows.ToTop();
        Motion.DrillIn(_newCallPart);
        _newCallSearch.Focus(FocusState.Programmatic);
    }

    private void CloseNewCall()
    {
        CloseCallPages();
        Motion.DrillIn(_callsListPart, back: true);
    }

    /// <summary>Back to the list of the calls, from New call.</summary>
    private void CloseCallPages()
    {
        _newCallPart.Visibility = Visibility.Collapsed;
        _newCallNumber.Forget();
        _callsListPart.Visibility = Visibility.Visible;
    }

    /// <summary>Esc in the Calls section: back from New call, or from a
    /// call's info.</summary>
    /// <returns>There was something to go back from.</returns>
    private bool CallsBack()
    {
        if (_pages["calls"].Visibility != Visibility.Visible)
        {
            return false;
        }
        if (_newCallPart.Visibility == Visibility.Visible)
        {
            CloseNewCall();
            return true;
        }
        if (_callInfoOf is not null)
        {
            ShowCallsStart();
            return true;
        }
        return false;
    }

    /// <summary>The chats or the address book are others now: names, who is
    /// a favourite, who was written to, which chats are locked. Looked at
    /// while the section is open; it looks itself when it is opened.</summary>
    private void CallsPeopleChanged()
    {
        if (!_pages.TryGetValue("calls", out FrameworkElement? page) || page.Visibility != Visibility.Visible)
        {
            return;
        }
        // Locked since, it isn't told of.
        if (_callInfoOf is { People.Length: 0 } of && HiddenChat(of.Peer))
        {
            ShowCallsStart();
        }
        ShowCallsTabs();
        ShowUnreturned();
        RebuildCallsList();
        RebuildNewCall();
    }

    /// <summary>Everybody who can be called: those with a chat, the newest
    /// first, then the address book by name.</summary>
    private IEnumerable<PersonRow> PeopleToCall(string query) => _allChats
        .Where(chat => chat.Kind == "person")
        .OrderByDescending(chat => chat.LastTs)
        .Select(chat => new PersonRow(chat.Id, chat.Name, Verified: chat.Verified))
        .Concat(_contacts.OrderBy(contact => contact.Name, NameOrder).Select(contact => new PersonRow(contact.Id, contact.Name)))
        .Where(person => Callable(person.Id, "person") && !HiddenChat(person.Id) && (query.Length == 0 || PersonMatches(person.Id, person.Name, query)))
        .DistinctBy(person => person.Id);

    /// <summary>A call by link, then everybody under their letters; or those
    /// a query finds, and whose a number is.</summary>
    private void RebuildNewCall()
    {
        // Filled each time it is opened.
        if (_newCallPart?.Visibility != Visibility.Visible)
        {
            return;
        }
        var rows = new List<ListRow>();
        string query = _newCallSearch.Text.Trim();
        if (query.Length == 0)
        {
            rows.Add(new ListRow("link", "", () =>
            {
                FrameworkElement icon = FluentIcons.Make(FluentIcons.Link, 20, Res<Brush>("AccentTextFillColorPrimaryBrush"));
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                var tile = new Grid
                {
                    Width = CallFace,
                    Height = CallFace,
                    CornerRadius = new CornerRadius(CallFace / 2),
                    Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
                    Children = { icon },
                };
                return CallLine(tile, InfoPieces.Words(Strings.T("Open a call by link"), 14.5), null,
                    FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, Res<Brush>("TextFillColorSecondaryBrush")), null);
            }, ShowCallLinkDialog, Strings.T("Open a call by link")));
        }
        NumberRow(rows, query, _newCallNumber);
        IEnumerable<PersonRow> people = PeopleToCall(query).Where(person => person.Id != _newCallNumber.Id);
        foreach (PersonRow person in query.Length == 0 ? ByLetter(people) : people)
        {
            rows.Add(person.Heading ? FoundHeading(person.Name) : CalleeRow(person.Id, person, () => StartVoiceCall(person.Id)));
        }
        if (rows.Count == 0)
        {
            rows.Add(NothingRow(Strings.F($"“{query}” wasn't found")));
        }
        _newCallRows.Show(rows);
    }

    /// <summary>Somebody to call: their face, their name and the two buttons.</summary>
    private ListRow CalleeRow(string key, PersonRow person, Action click) => new(key, $"{person.Name}\n{person.Verified}",
        () => CallLine(CallAvatar(person.Id, person.Name, CallFace), NameWithBadge(InfoPieces.Words(person.Name, 14.5), person.Verified), null,
            CallTools(person.Id), null),
        click, person.Name);
}
