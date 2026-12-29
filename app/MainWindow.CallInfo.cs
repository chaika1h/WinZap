using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// The right side of the Calls section: its start (a new call, a link, a
/// scheduled one, and who called and wasn't called back), and a call's info:
/// whose it was, large, on the light of their picture, what can be done, and
/// every call there was with them, by day.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How wide what is in the middle of the empty side gets, on
    /// the calls' start, a call's info and the chats' start alike.</summary>
    private const double StartWidth = 440;

    private Grid _callsStart = null!;
    private StartSide _callsSide = null!;
    private WaitCard _unreturned = null!;
    private Grid _callInfo = null!;
    private Image _callGlow = null!;
    private StackPanel _callInfoBody = null!;
    private ScrollViewer _callInfoScroll = null!;
    /// <summary>A call with those whose info shows, or none.</summary>
    private CallRecord? _callInfoOf;
    private TextBlock? _callSum;
    private KeptRows? _callLines;
    private Border? _callLinesCard;
    /// <summary>How many calls the info lists before the rest is asked for,
    /// and how many it does now.</summary>
    private const int CallLinesFirst = 40;
    private int _callLinesShown = CallLinesFirst;
    /// <summary>The key of the row whose info shows.</summary>
    private string? _callInfoRow;

    // --- the start ----------------------------------------------------------------

    private Grid BuildCallsStart()
    {
        InfoTile? schedule = null;
        schedule = new InfoTile(FluentIcons.CalendarPhone, Strings.T("Schedule call"),
            () => ShowScheduleNote(schedule!.View, Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom));
        _unreturned = new WaitCard(Strings.T("Not called back"));
        _callsSide = new StartSide(_unreturned.View,
            new InfoTile(FluentIcons.CallAdd, Strings.T("New call"), ShowNewCall),
            new InfoTile(FluentIcons.Link, Strings.T("Call link"), ShowCallLinkDialog),
            schedule);
        return new Grid { Children = { _callsSide.View } };
    }

    /// <summary>What the empty side shows, in its middle: our emblem, what
    /// can be started, and under that what waits.</summary>
    private sealed class StartSide
    {
        private readonly FrameworkElement[] _parts;
        private readonly StackPanel _column;

        public ScrollViewer View { get; }

        public StartSide(FrameworkElement under, params InfoTile[] tiles)
        {
            foreach (InfoTile tile in tiles)
            {
                tile.View.Height = 72;
            }
            FrameworkElement[] buttons = tiles.Select(tile => (FrameworkElement)tile.View).ToArray();
            _parts = buttons.Append(under).ToArray();
            FrameworkElement emblem = Logo.Emblem(64);
            emblem.HorizontalAlignment = HorizontalAlignment.Center;
            emblem.Margin = new Thickness(0, 0, 0, 10);
            _column = new StackPanel
            {
                Spacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { emblem, InfoPieces.Tiles(buttons), under },
            };
            _column.Margin = new Thickness(24, 24, 24, 40);
            View = MiddleColumn(_column, StartWidth);
        }

        /// <summary>The side is empty again: they come one after another.</summary>
        public void Come() => RiseIn(_parts);

        /// <summary>Something of what waits goes: it fades, and then the rest
        /// closes up and glides to the middle, which is elsewhere now.</summary>
        /// <param name="gone">Takes it away.</param>
        public void Drop(FrameworkElement what, Action gone)
        {
            what.IsHitTestVisible = false;
            Motion.Fade(what, 0, Motion.Fast, Motion.EasyEase, () =>
            {
                double from = _column.ActualOffset.Y;
                Motion.Reflow(what, gone);
                View.UpdateLayout();
                Motion.GlideFrom(_column, from - _column.ActualOffset.Y);
                // The card is shown again when something else waits.
                what.Opacity = 1;
                what.IsHitTestVisible = true;
            });
        }
    }

    private static void RiseIn(IEnumerable<FrameworkElement> parts)
    {
        int order = 0;
        foreach (FrameworkElement part in parts)
        {
            Motion.Rise(part, order++);
        }
    }

    /// <summary>The start's card: the last who called and weren't called
    /// back.</summary>
    private void ShowUnreturned()
    {
        const int most = 4;
        List<ListRow> missed = UnreturnedCalls().Select(calls => MissedWaits(calls, _callsSide, _unreturned, () => ShowCallInfo(calls[0], null))).ToList();
        _unreturned?.Show(missed.Take(most).ToList(), missed);
    }

    /// <summary>Calls of somebody's that weren't answered since: who, how
    /// many and when, and the buttons to call them back, or to be told of
    /// them no more.</summary>
    private ListRow MissedWaits(List<CallRecord> calls, StartSide side, WaitCard card, Action click)
    {
        CallRecord last = calls[0];
        bool several = last.People.Length > 0;
        // Of one kind they are told of as that; else by the last of them.
        List<CallRecord> alike = calls.TakeWhile(call => call.Video == last.Video).ToList();
        string name = CallTitle(last);
        string line = $"{CallsLine(alike)} · {(Day(last.Ts) == DateTime.Today ? Format.Clock(last.Ts) : CallDay(last.Ts))}";
        bool callable = !several && (Callable(last.Peer, "person") || Callable(last.Peer, "group"));
        return new ListRow("missed " + last.Id, $"{name}\n{line}\n{callable}\n{PictureStamp(last.Peer)}", () =>
        {
            Button row = null!;
            StackPanel tools = callable ? CallTools(last.Peer) : new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            tools.Children.Add(InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Remove from the list"), () =>
            {
                LetGoOfCalls(last);
                // With the last of them its card goes.
                side.Drop(card.One ? card.View : row, () =>
                {
                    ShowUnreturned();
                    ShowWaiting();
                });
            }, width: 32, height: 32, size: 14, second: true));
            row = WaitRow(several ? PeopleAvatar(last.People, InfoPieces.Face) : CallAvatar(last.Peer, name, InfoPieces.Face),
                name, line, tools, click);
            return row;
        }, name: name);
    }

    /// <summary>A row of a card of what waits: a face, a name, what it is,
    /// and the buttons for it, or that a click goes there.</summary>
    private static Button WaitRow(FrameworkElement face, string name, string line, FrameworkElement? tools, Action click)
    {
        Grid row = InfoPieces.Person(face, InfoPieces.Words(name, 14), InfoPieces.Words(line, 12.5, second: true),
            tools ?? FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, Res<Brush>("TextFillColorSecondaryBrush")));
        Button button = InfoPieces.Row(row, 54, click);
        AutomationProperties.SetName(button, $"{name}, {line}");
        return button;
    }

    /// <summary>A card of what waits to be gone back to, with how many that
    /// is: a few of them, and the rest when asked for. Not there when nothing
    /// does.</summary>
    private sealed class WaitCard
    {
        private readonly TextBlock _count = InfoPieces.Words("", 12.5, second: true);
        private readonly KeptRows _rows;
        private readonly ListRow _more;
        private List<ListRow> _few = new(), _all = new();
        private bool _whole;

        public Border View { get; }

        /// <summary>Nothing but one thing waits.</summary>
        public bool One => _all.Count == 1;

        public WaitCard(string title)
        {
            var rows = new StackPanel();
            _rows = new KeptRows(rows);
            _count.Margin = new Thickness(0, 0, 6, 0);
            _more = new ListRow("more", "", () =>
            {
                Button more = InfoPieces.Small(InfoPieces.Words(Strings.T("Show more"), 13, second: true), () =>
                {
                    _whole = true;
                    Motion.FadeIn(Fill());
                });
                more.HorizontalAlignment = HorizontalAlignment.Center;
                return more;
            });
            View = InfoPieces.Card(new Thickness(4, 2, 4, 5), InfoPieces.Head(title, _count), rows);
            View.Visibility = Visibility.Collapsed;
        }

        /// <param name="few">Those listed until the rest is asked for.</param>
        public void Show(List<ListRow> few, List<ListRow> all)
        {
            (_few, _all) = (few, all);
            Fill();
            _count.Text = all.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            View.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The few again: the side it is on was left meanwhile.</summary>
        public void Fold()
        {
            if (_whole)
            {
                _whole = false;
                Fill();
            }
        }

        /// <returns>The rows that weren't there before.</returns>
        private List<FrameworkElement> Fill() =>
            _rows.Show(_whole || _few.Count == _all.Count ? _all : _few.Append(_more));
    }

    // --- a call's info ------------------------------------------------------------

    private Grid BuildCallInfo()
    {
        _callGlow = new Image
        {
            Height = InfoGlow.Height,
            Stretch = Stretch.Fill,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        var glow = new Grid { Opacity = GlowStrength, IsHitTestVisible = false, Children = { _callGlow } };
        Grid.SetRowSpan(glow, 2);

        TextBlock title = InfoPieces.Words(Strings.T("Call info"), 14, strong: true);
        title.Margin = new Thickness(InfoFaceLeft, 0, 14, 0);
        Button close = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Close"), ShowCallsStart, width: 36, height: 36);
        close.Margin = new Thickness(8, 0, 0, 0);
        close.HorizontalAlignment = HorizontalAlignment.Left;
        close.VerticalAlignment = VerticalAlignment.Center;
        var line = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        var header = new Grid { Height = InfoHeaderHeight, Children = { title, close, line } };

        _callInfoBody = new StackPanel { Margin = new Thickness(24, 8, 24, 24) };
        _callInfoScroll = MiddleColumn(_callInfoBody, StartWidth);
        _callInfoScroll.ViewChanged += (_, _) => line.Opacity = _callInfoScroll.VerticalOffset > 1 ? 1 : 0;
        Grid.SetRow(_callInfoScroll, 1);
        return new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { glow, header, _callInfoScroll },
        };
    }

    private void ShowCallsStart()
    {
        _callInfoOf = null;
        _callInfoRow = null;
        _callMuteWatch.On(null, null);
        _callInfo.Visibility = Visibility.Collapsed;
        _callsStart.Visibility = Visibility.Visible;
        _unreturned.Fold();
        _callsSide.Come();
        PaintCallRows();
    }

    private void PaintCallRows() => _callsRows.Marked = _callInfoRow;

    /// <summary>Somebody, as the info knows them by a call: their last one,
    /// or none that ever was.</summary>
    private CallRecord CallWith(string id, string name) =>
        _callRecords.Find(call => call.People.Length == 0 && call.Peer == id) ?? new CallRecord("", id, name, false, 0, 0, false, "", []);

    /// <param name="of">A call with them.</param>
    /// <param name="row">The row it was opened from, lit while it shows.</param>
    private void ShowCallInfo(CallRecord of, string? row)
    {
        bool shown = _callInfo.Visibility == Visibility.Visible, same = _callInfoOf?.SamePeople(of) == true;
        _callInfoRow = row;
        PaintCallRows();
        if (shown && same)
        {
            return;
        }
        _callInfoOf = of;
        _callLinesShown = CallLinesFirst;
        _callMuteWatch.On(null, null);
        FillCallInfo(of);
        _callInfoScroll.ChangeView(null, 0, null, disableAnimation: true);
        _callsStart.Visibility = Visibility.Collapsed;
        _callInfo.Visibility = Visibility.Visible;
        if (!shown)
        {
            Motion.FadeIn(_callInfo, 0.35);
        }
        RiseIn(_callInfoBody.Children.OfType<FrameworkElement>());
    }

    private void FillCallInfo(CallRecord of)
    {
        _callInfoBody.Children.Clear();
        string peer = of.Peer, name = CallTitle(of);
        bool several = of.People.Length > 0, group = IsGroupId(peer);

        FrameworkElement face;
        if (several)
        {
            face = PeopleAvatar(of.People, InfoFace);
        }
        else
        {
            PersonPicture picture = Picture(peer, name, group, InfoFace);
            WantHiRes(peer, picture);
            face = picture;
        }
        face.HorizontalAlignment = HorizontalAlignment.Center;
        // Held: the picture has its own way of coming, once it is read.
        _callInfoBody.Children.Add(new Grid { Children = { face } });
        LightCallInfo(several ? of.People[0].Id : peer);

        FrameworkElement named = NameWithBadge(InfoPieces.Words(name, 22, strong: true), !several && IsVerifiedChat(peer), 18);
        named.HorizontalAlignment = HorizontalAlignment.Center;
        var words = new StackPanel { Spacing = 1, Margin = new Thickness(0, 12, 0, 0), Children = { named } };
        // A private id (@lid) is no number: none shows.
        string under = several ? Strings.T("Group call") : group ? Strings.T("Group")
            : peer.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) ? Phone.Format(peer) : "";
        // Without one its line is there all the same: what is below stays
        // where it is from one person to the next.
        TextBlock line = InfoPieces.Words(under.Length > 0 && under != name ? under : " ", 13.5, second: true);
        line.HorizontalAlignment = HorizontalAlignment.Center;
        words.Children.Add(line);
        _callInfoBody.Children.Add(words);

        // A few people's call has nobody to write to or call as one: each of
        // them does, below.
        if (!several)
        {
            Grid tiles = CallInfoTiles(peer, name, group);
            tiles.Margin = new Thickness(0, 18, 0, 0);
            _callInfoBody.Children.Add(tiles);
        }
        else
        {
            var people = new StackPanel();
            foreach ((string id, string given) in of.People)
            {
                string one = CallName(id, given);
                Grid row = InfoPieces.Person(CallAvatar(id, one, InfoPieces.Face), NameWithBadge(InfoPieces.Words(one, 14), IsVerifiedChat(id)), null,
                    Callable(id, "person") ? CallTools(id) : null);
                Button person = InfoPieces.Row(row, InfoPieces.PersonHeight, () => ShowCallInfo(CallWith(id, one), null));
                AutomationProperties.SetName(person, one);
                people.Children.Add(person);
            }
            Border card = InfoPieces.Card(new Thickness(4, 2, 4, 5), InfoPieces.Head(Strings.T("Participants")), people);
            card.Margin = new Thickness(0, 18, 0, 0);
            _callInfoBody.Children.Add(card);
        }

        _callSum = InfoPieces.Words("", 12.5, second: true);
        _callSum.Margin = new Thickness(0, 0, 6, 0);
        var lines = new StackPanel();
        _callLines = new KeptRows(lines);
        _callLinesCard = InfoPieces.Card(new Thickness(4, 2, 4, 8), InfoPieces.Head(Strings.T("Calls"), _callSum), lines);
        _callLinesCard.Margin = new Thickness(0, 12, 0, 0);
        _callInfoBody.Children.Add(_callLinesCard);
        FillCallLines();
    }

    private Grid CallInfoTiles(string peer, string name, bool group)
    {
        var tiles = new List<FrameworkElement>
        {
            new InfoTile(FluentIcons.Chat, Strings.T("Message"), () => OpenChatById(peer, name)).View,
        };
        if (Callable(peer, group ? "group" : "person"))
        {
            tiles.Add(new InfoTile(FluentIcons.Call, Strings.T("Voice"), () => Call(peer)).View);
            tiles.Add(new InfoTile(FluentIcons.Video, Strings.T("Video", "call"), () => VideoCall(peer)).View);
        }
        if (_allChats.FirstOrDefault(chat => chat.Id == peer) is ChatItem item)
        {
            tiles.Add(MuteTile(item, _callMuteWatch));
        }
        return InfoPieces.Tiles(tiles);
    }

    private readonly MuteWatch _callMuteWatch = new();

    /// <summary>The last light asked for: one made meanwhile for an earlier
    /// picture is not shown.</summary>
    private int _callGlowAsked;

    private async void LightCallInfo(string id)
    {
        int asked = ++_callGlowAsked;
        ImageSource light = await LightOf(id);
        if (asked == _callGlowAsked)
        {
            _callGlow.Source = light;
        }
    }

    /// <summary>All the calls with those the info is about, newest first,
    /// by day; and how many there were lately, at the card's head.</summary>
    private void FillCallLines()
    {
        if (_callInfoOf is not { } of || _callLines is null || _callLinesCard is null || _callSum is null)
        {
            return;
        }
        List<CallRecord> calls = _callRecords.Where(call => call.SamePeople(of)).ToList();
        _callLinesCard.Visibility = calls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _callSum.Text = CallsSum(calls);
        var rows = new List<ListRow>();
        DateTime day = default;
        foreach (CallRecord call in calls.Take(_callLinesShown))
        {
            if (Day(call.Ts) != day)
            {
                day = Day(call.Ts);
                string words = CallDay(call.Ts);
                rows.Add(new ListRow("day " + words, "", () =>
                {
                    TextBlock heading = InfoPieces.Words(words, 12.5, second: true, strong: true);
                    heading.Margin = new Thickness(10, 8, 10, 2);
                    return heading;
                }));
            }
            rows.Add(CallInfoLine(call));
        }
        if (calls.Count > _callLinesShown)
        {
            rows.Add(new ListRow("more", "", () =>
            {
                Button more = InfoPieces.Small(InfoPieces.Words(Strings.T("Show more"), 13, second: true), () =>
                {
                    _callLinesShown += 4 * CallLinesFirst;
                    FillCallLines();
                });
                more.HorizontalAlignment = HorizontalAlignment.Center;
                return more;
            }));
        }
        _callLines.Show(rows);
    }

    /// <summary>"3 calls this month · 8 min".</summary>
    private static string CallsSum(List<CallRecord> calls)
    {
        DateTime today = DateTime.Today;
        List<CallRecord> month = calls.TakeWhile(call => Day(call.Ts) is var day && day.Year == today.Year && day.Month == today.Month).ToList();
        if (month.Count == 0)
        {
            return calls.Count == 1 ? Strings.T("1 call") : Strings.F($"{calls.Count} calls");
        }
        string many = month.Count == 1 ? Strings.T("1 call this month") : Strings.F($"{month.Count} calls this month");
        string length = Format.CallLength(month.Where(call => !call.Missed).Sum(call => call.Duration));
        return length.Length > 0 ? $"{many} · {length}" : many;
    }

    /// <summary>One call: which way it went and how, how long it was or what
    /// came of it, and when.</summary>
    private static ListRow CallInfoLine(CallRecord call)
    {
        string what = Strings.T((call.Kind, call.Video) switch
        {
            ("outgoing", true) => "Outgoing video call",
            ("outgoing", false) => "Outgoing voice call",
            ("missed", true) => "Missed video call",
            ("missed", false) => "Missed voice call",
            (_, true) => "Incoming video call",
            _ => "Incoming voice call",
        });
        string outcome = CallOutcome(call), time = Format.Clock(call.Ts);
        return new ListRow(call.Id, $"{what}\n{outcome}\n{call.Untaken}", () =>
        {
            Brush? ink = call.Untaken ? InfoPieces.Danger : Res<Brush>("TextFillColorPrimaryBrush");
            TextBlock words = InfoPieces.Words(what, 14);
            words.Foreground = ink;
            FrameworkElement arrow = FluentIcons.MakeSmall(call.FromMe ? FluentIcons.Small.Out : FluentIcons.Small.In, 15,
                call.Untaken ? ink : Res<Brush>("TextFillColorSecondaryBrush"));
            TextBlock when = InfoPieces.Words(outcome.Length > 0 ? $"{outcome} · {time}" : time, 12.5, second: true);
            Grid row = InfoPieces.Columns(12, (arrow, false), (words, true), (when, false));
            row.Height = 36;
            return row;
        });
    }
}
