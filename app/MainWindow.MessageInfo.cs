using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A message's info: a box that comes out of the message, with the message in
/// it (MainWindow.InfoBubble.cs) and who got it, read it, played or opened it.
/// In a group, how many have read it and a bar of it, and each kind of them
/// under a tab of its own; with one person, the steps it went through. It is
/// opened with all of that there, and as somebody reads the message meanwhile
/// only their row moves.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The column beside the chat that the side panes share.</summary>
    private void BuildInfoPanel()
    {
        _infoPanel = new Border
        {
            Width = 0,
            Visibility = Visibility.Collapsed,
        };
        ChatView.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_infoPanel, ChatView.ColumnDefinitions.Count - 1);
        ChatView.Children.Add(_infoPanel);
    }

    // --- opening and closing --------------------------------------------------------

    /// <summary>What it says is in the archive, and here in a few milliseconds;
    /// a group's members may have to be asked for first. Later than this, the
    /// box opens without waiting.</summary>
    private const int InfoLateMs = 250;

    private Flyout? _infoFlyout;
    private InfoCard? _infoCard;
    private FrameworkElement? _infoAnchor;
    private DispatcherTimer? _infoLate;
    /// <summary>Where the chat was scrolled when message info opened.</summary>
    private double _infoOpenedAt;

    /// <summary>Message info, by the message: from its time and ticks, or
    /// from its menu.</summary>
    private void ShowMessageInfo(MessageItem message, FrameworkElement? anchor = null)
    {
        // Another's is on its way out still as this one is asked for.
        _infoFlyout?.Hide();
        _infoFlyout = null;
        _infoCard = null;
        LetGoOfInfoVoice();
        _infoFor = message;
        // Beside the bubble, whatever in it was clicked: the message is seen
        // next to what is said of it.
        _infoAnchor = (MessageList.ContainerFromItem(message) is DependencyObject row ? FindTagged(row, "bubble") : null) ?? anchor;
        _infoOpenedAt = _messageScroll?.VerticalOffset ?? 0;
        if (_infoLate is null)
        {
            _infoLate = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(InfoLateMs) };
            _infoLate.Tick += (_, _) => OpenMessageInfo(null);
        }
        _infoLate.Stop();
        _infoLate.Start();
        Engine.GetMessageInfo(message.Chat, message.Id);
    }

    /// <summary>The "message_info" event.</summary>
    private void ShowMessageInfo(JsonElement json)
    {
        if (_infoFor is null || json.GetProperty("chat").GetString() != _infoFor.Chat
            || json.GetProperty("id").GetString() != _infoFor.Id)
        {
            return;
        }
        if (_infoCard is null)
        {
            OpenMessageInfo(json);
        }
        else
        {
            _infoCard.Take(json);
        }
    }

    private void OpenMessageInfo(JsonElement? json)
    {
        _infoLate?.Stop();
        if (_infoFor is not MessageItem message)
        {
            return;
        }
        var card = new InfoCard(this, message);
        _infoCard = card;
        if (json is JsonElement told)
        {
            card.Take(told);
        }
        else
        {
            card.Wait();
        }
        // Not see-through: a bubble behind it showed as a stain in it.
        Style surface = PanelSurface(12, 0);
        surface.Setters.Add(new Setter(Control.BackgroundProperty, Theme.Brush("SolidBackgroundFillColorQuarternaryBrush")));
        // Its own motion, not the flyout's.
        var flyout = new Flyout
        {
            Content = card.View,
            Placement = FlyoutPlacementMode.LeftEdgeAlignedBottom,
            FlyoutPresenterStyle = surface,
            AreOpenCloseAnimationsEnabled = false,
        };
        FrameworkElement at = _infoAnchor is { IsLoaded: true } anchor ? anchor : MessageList;
        bool leaving = false;
        flyout.Opened += (_, _) =>
        {
            if (FindAncestor<FlyoutPresenter>(card.View) is FlyoutPresenter frame)
            {
                Point from = Motion.Toward(frame, at);
                Motion.GrowOut(frame, from);
                card.Enter(from.X > 0.5 ? 1 : -1);
            }
        };
        flyout.Closing += (_, args) =>
        {
            message.InfoShown = false;
            if (ReferenceEquals(_infoCard, card))
            {
                _infoFor = null;
            }
            if (leaving || !Motion.Enabled || FindAncestor<FlyoutPresenter>(card.View) is not FlyoutPresenter frame)
            {
                return;
            }
            // Back towards the message first, then gone.
            args.Cancel = true;
            leaving = true;
            card.View.IsHitTestVisible = false;
            Motion.ShrinkBack(frame, flyout.Hide);
        };
        flyout.Closed += (_, _) =>
        {
            message.InfoShown = false;
            if (ReferenceEquals(_infoFlyout, flyout))
            {
                _infoFlyout = null;
                _infoCard = null;
                _infoFor = null;
                _infoAnchor = null;
                LetGoOfInfoVoice();
            }
        };
        _infoFlyout = flyout;
        message.InfoShown = true;
        flyout.ShowAt(at);
    }

    /// <summary>The element tagged <paramref name="tag"/> inside <paramref name="root"/>.</summary>
    internal static FrameworkElement? FindTagged(DependencyObject root, string tag)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element && element.Tag as string == tag)
            {
                return element;
            }
            if (FindTagged(child, tag) is FrameworkElement deeper)
            {
                return deeper;
            }
        }
        return null;
    }

    /// <summary>A tick moved on the message the info is of: ask again.</summary>
    private void RefreshMessageInfo(MessageItem message)
    {
        if (_infoFor is not null
            && _infoFor.Chat == message.Chat && _infoFor.Id == message.Id)
        {
            Engine.GetMessageInfo(message.Chat, message.Id);
        }
    }

    private void HideMessageInfo()
    {
        _infoFor = null;
        _infoLate?.Stop();
        _infoFlyout?.Hide();
        ScheduleComposerFocusRestore();
    }

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0),
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Style = Res<Style>("CaptionTextBlockStyle"),
    };

    // --- its colours ------------------------------------------------------------------

    private static Windows.UI.Color Shade(byte alpha, byte grey) => Windows.UI.Color.FromArgb(alpha, grey, grey, grey);

    /// <summary>Behind the message: a shade deeper than the box, of no colour
    /// of its own, so that a bubble of any stands out on it.</summary>
    private static readonly SolidColorBrush InfoBand = Theme.Paired(Shade(0x0B, 0), Shade(0x3D, 0));
    /// <summary>Delivered, in the bar; and those it hasn't reached.</summary>
    private static readonly SolidColorBrush InfoGot = Theme.Paired(Shade(0xFF, 0x8C), Shade(0xFF, 0x9C));
    private static readonly SolidColorBrush InfoLeft = Theme.Paired(Shade(0x1F, 0), Shade(0x29, 0xFF));
    /// <summary>On the blue of what was read.</summary>
    private static readonly SolidColorBrush InfoOnBlue = Theme.Paired(Shade(0xFF, 0xFF), Shade(0xFF, 0x1F));

    // --- what is in it ------------------------------------------------------------------

    /// <summary>Somebody, by how far the message got with them.</summary>
    /// <param name="Part">One of <see cref="InfoCard.Parts"/>.</param>
    /// <param name="At">When, in seconds; 0 when that isn't known.</param>
    private sealed record InfoPerson(string Id, string Name, string Part, long At);

    private sealed class InfoCard
    {
        /// <summary>How far a message gets, the furthest first: the order of
        /// the tabs and of the bar.</summary>
        internal static readonly string[] Parts = ["played", "read", "got", "left"];

        /// <summary>As wide as four tabs need in Turkish, each with a number
        /// of two digits.</summary>
        private const double Wide = 400;
        private const double Side = 20, RowHigh = 46, ListHigh = 330, BarHigh = 5, BarGap = 2;
        /// <summary>From this many on, there is a box to find someone with.</summary>
        private const int ManyPeople = 20;
        /// <summary>How many rows rise in as it opens.</summary>
        private const int Risers = 9;

        private readonly MainWindow _window;
        private readonly MessageItem _message;
        /// <summary>A voice message of ours, or one to be opened once: it is
        /// played, or opened, after it is read.</summary>
        private readonly bool _voice, _once;
        private readonly FrameworkElement _preview;
        private readonly Grid _body = new();
        private bool _entering = true;

        // A group's.
        private StackPanel? _group;
        private TextBlock _sum = null!, _last = null!;
        private readonly Dictionary<string, Border> _bar = new();
        private ListTabs _tabs = null!;
        private TextBox _box = null!;
        private Border _field = null!;
        private RowList _list = null!;
        private List<InfoPerson> _people = [];
        private string _part = "";
        /// <summary>It is the one that was asked for: it stays.</summary>
        private bool _picked;
        /// <summary>The rows made, by whose they are; and who came to a list
        /// just now, to be seen coming.</summary>
        private readonly Dictionary<string, Grid> _made = new();
        private readonly HashSet<string> _came = [];
        /// <summary>The motion of those that go from the list on screen.</summary>
        private Storyboard? _leaving;

        // One person's.
        private List<Step>? _steps;
        private TextBlock? _note;

        public Grid View { get; }

        public InfoCard(MainWindow window, MessageItem message)
        {
            _window = window;
            _message = message;
            _voice = message.IsVoice && message.FileName == "Voice message";
            _once = message.IsViewOnce && message.FromMe;

            TextBlock title = InfoPieces.Words(Strings.T("Message info"), 15.5, strong: true);
            AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
            Button close = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.Dismiss, 14, Theme.Brush("TextFillColorPrimaryBrush")),
                34, Strings.T("Close message info"), window.HideMessageInfo);
            close.Width = 34;
            Grid head = InfoPieces.TwoEnds(8, title, close);
            head.Height = 50;
            head.Padding = new Thickness(Side, 0, 8, 0);

            // The message itself, as the chat shows it: a voice message whole,
            // to be played; any other small, its picture not so high that
            // nothing is left for the rest.
            _preview = message.IsVoice ? window.InfoVoice(message) : InfoBubble(message, tallest: 200);
            _preview.Margin = new Thickness(0);
            var band = new Border
            {
                Background = InfoBand,
                Child = new ScrollViewer
                {
                    Content = new Border { Padding = new Thickness(16, 14, 16, 14), Child = _preview },
                    MaxHeight = 300,
                    HorizontalScrollMode = ScrollMode.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
            };

            View = new Grid { Width = Wide, Children = { head, band, _body } };
            for (int row = 0; row < 3; row++)
            {
                View.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow((FrameworkElement)View.Children[row], row);
            }
        }

        /// <summary>Who got it isn't known yet.</summary>
        public void Wait()
        {
            TextBlock waiting = InfoPieces.Words(Strings.T("Loading…"), 13.5, second: true);
            waiting.HorizontalAlignment = HorizontalAlignment.Center;
            waiting.Margin = new Thickness(Side, 24, Side, 26);
            Put(waiting);
        }

        private void Put(FrameworkElement what)
        {
            bool instead = _body.Children.Count > 0 && _body.IsLoaded;
            _body.Children.Clear();
            _body.Children.Add(what);
            if (instead)
            {
                Motion.TakePlace(what);
            }
        }

        /// <summary>The box has just opened: the message comes over from the
        /// side it is on, the bar fills, the steps come one after another (the
        /// rows rise as they are made).</summary>
        /// <param name="side">1, the message is on its right; -1, on its left.</param>
        public void Enter(int side)
        {
            Motion.SlideAlong(_preview, side * 56);
            if (_group is not null)
            {
                FillBar(from: 0);
            }
            for (int index = 0; index < (_steps?.Count ?? 0); index++)
            {
                _steps![index].Enter(index);
            }
            View.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _entering = false);
        }

        /// <summary>What the engine says of it, the first time or once more as
        /// somebody got further with it.</summary>
        public void Take(JsonElement json)
        {
            List<JsonElement> people = json.GetProperty("people").EnumerateArray().ToList();
            if (!json.GetProperty("is_group").GetBoolean())
            {
                TakeSteps(people.Count > 0 ? people[0] : null);
                return;
            }
            List<InfoPerson> now = people.Select(PersonOf).ToList();
            bool alone = now.Count == 0;
            if (_message.Status >= 2)
            {
                // Everybody it was sent to has it: a member nothing is known
                // of joined later, or wasn't recorded.
                now.RemoveAll(person => person.Part == "left");
            }
            if (now.Count > 0)
            {
                TakePeople(now);
                return;
            }
            // Nobody to list: a group with nobody else in it, or a message
            // from before it was kept who got it.
            EndLeaving();
            _group = null;
            var words = new StackPanel { Padding = new Thickness(Side, 14, Side, 18), Spacing = 2 };
            words.Children.Add(InfoPieces.Words(alone ? Strings.T("Nobody else is in this group")
                : _message.Status >= 3 ? AllOf("read") : Strings.T("Delivered to everyone"), 14.5, strong: true));
            if (!alone)
            {
                words.Children.Add(Note(Strings.T("There's no record of who got this message: it arrived before WinZap started keeping one.")));
            }
            Put(words);
        }

        // --- a group -------------------------------------------------------------------

        private InfoPerson PersonOf(JsonElement person)
        {
            long At(string field) => person.TryGetProperty(field, out JsonElement at) ? at.GetInt64() : 0;
            int status = person.GetProperty("status").GetInt32();
            string id = person.GetProperty("id").GetString() ?? "", name = Strings.Us(person.GetProperty("name").GetString() ?? id);
            // Each once, where they got furthest, as WhatsApp lists them: who
            // played it isn't among those who read it too.
            return (_voice || _once) && At("played_at") > 0 ? new InfoPerson(id, name, "played", At("played_at"))
                : status >= 3 ? new InfoPerson(id, name, "read", At("read_at"))
                : status == 2 ? new InfoPerson(id, name, "got", At("delivered_at"))
                : new InfoPerson(id, name, "left", 0);
        }

        private int CountOf(string part) => _people.Count(person => person.Part == part);

        /// <summary>The furthest a message like this gets.</summary>
        private string Furthest => _voice || _once ? "played" : "read";

        private string AllOf(string part) => part == "played"
            ? Strings.T(_once ? "Opened by everyone" : "Played by everyone") : Strings.T("Read by everyone");

        private string TabName(string part) => part switch
        {
            "played" => Strings.T(_once ? "Opened by" : "Played by"),
            "read" => Strings.T("Read by"),
            "got" => Strings.T("Delivered to"),
            _ => Strings.T("Waiting"),
        };

        private void TakePeople(List<InfoPerson> now)
        {
            Dictionary<string, string> before = _people.ToDictionary(person => person.Id, person => person.Part);
            bool first = _group is null;
            // Those in the list on screen that go to another.
            var gone = new List<Grid>();
            foreach (InfoPerson person in now)
            {
                if (before.TryGetValue(person.Id, out string? was) && was != person.Part)
                {
                    _came.Add(person.Id);
                    if (was == _part && _made.TryGetValue(person.Id, out Grid? row) && row.IsLoaded)
                    {
                        gone.Add(row);
                    }
                }
            }
            _people = now;
            if (first)
            {
                BuildGroup();
                Put(_group!);
            }
            Sum(first);
            FillBar(from: null);
            if (_leaving is not null)
            {
                // Rows are on their way out: the lists as they are by then
                // come after.
                return;
            }
            if (gone.Count == 0 || !Motion.Enabled)
            {
                ShowLists();
                return;
            }
            // Out of this one first, the rows under them closing up.
            var leaving = new Storyboard();
            foreach (Grid row in gone)
            {
                leaving.Children.Add(Motion.Tween(row, "Height", RowHigh, 0, Motion.Normal, Motion.EasyEase, layout: true));
                leaving.Children.Add(Motion.Tween(row, "Opacity", 1, 0, Motion.Fast, Motion.EasyEase));
            }
            leaving.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_leaving, leaving))
                {
                    return;
                }
                EndLeaving();
                if (View.IsLoaded)
                {
                    ShowLists();
                }
            };
            _leaving = leaving;
            leaving.Begin();
        }

        /// <summary>Rows on their way out are gone, or, stopped on the way, as
        /// they were: what is listed next says which.</summary>
        private void EndLeaving()
        {
            Storyboard? leaving = _leaving;
            _leaving = null;
            leaving?.Stop();
        }

        private void BuildGroup()
        {
            _sum = InfoPieces.Words("", 14.5, strong: true);
            _sum.RenderTransform = new TranslateTransform();
            AutomationProperties.SetLiveSetting(_sum, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            _last = InfoPieces.Words("", 12.5, second: true);
            Grid line = InfoPieces.TwoEnds(8, _sum, _last);
            line.Margin = new Thickness(Side, 14, Side, 0);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Height = BarHigh, Margin = new Thickness(Side, 10, Side, 6) };
            foreach (string part in Parts)
            {
                bar.Children.Add(_bar[part] = new Border
                {
                    Width = 0,
                    CornerRadius = new CornerRadius(BarHigh / 2),
                    Background = part switch { "got" => InfoGot, "left" => InfoLeft, _ => MessageItem.ReadBrush },
                    // Read but not played yet: the same blue, paler. (The
                    // accent beside it could be a blue too.)
                    Opacity = part == "read" && Furthest == "played" ? 0.42 : 1,
                });
            }

            _tabs = new ListTabs(PickPart, Strings.T("More"), ShowMoreParts, tight: true, exact: true) { Lined = true };
            _box = new TextBox { PlaceholderText = Strings.T("Search people") };
            AutomationProperties.SetName(_box, Strings.T("Search people"));
            _box.TextChanged += (_, _) =>
            {
                ShowPeople();
                _list.ToTop();
            };
            _field = PanelSearch.Field(_box);
            _field.Margin = new Thickness(16, 10, 16, 2);
            _list = new RowList(marks: false, bare: true);
            _list.View.MaxHeight = ListHigh;
            _list.View.Padding = new Thickness(0, 4, 0, 10);
            _group = new StackPanel { Children = { line, bar, _tabs.View, _field, _list.View } };
        }

        /// <summary>"6 / 8 read it", and when the last of them did.</summary>
        private void Sum(bool still)
        {
            int far = CountOf(Furthest), all = _people.Count;
            string told = far == all ? AllOf(Furthest)
                : far == 0 ? Strings.T(Furthest == "read" ? "Nobody has read it yet" : _once ? "Nobody has opened it yet" : "Nobody has played it yet")
                : Furthest == "read" ? Strings.F($"Read by {far} of {all}")
                : _once ? Strings.F($"Opened by {far} of {all}") : Strings.F($"Played by {far} of {all}");
            long last = _people.Where(person => person.Part == Furthest).Select(person => person.At).DefaultIfEmpty(0).Max();
            _last.Text = last > 0 ? Strings.F($"Last: {When(last)}") : "";
            if (_sum.Text == told)
            {
                return;
            }
            _sum.Text = told;
            if (!still)
            {
                Motion.SlideUp(_sum, 5);
            }
        }

        /// <summary>The time alone today, with its day before that.</summary>
        private static string When(long at) =>
            DayCalendar.LocalDay(at) == DateTime.Today ? Format.Clock(at) : $"{Format.DayLabel(at)} {Format.Clock(at)}";

        /// <summary>Each kind's part of the bar, as wide as they are many.</summary>
        /// <param name="from">How wide they are at first; null, as they are.</param>
        private void FillBar(double? from)
        {
            List<string> there = Parts.Where(part => CountOf(part) > 0).ToList();
            double room = Wide - (2 * Side) - (BarGap * (there.Count - 1));
            // However few, they are seen.
            const double Least = 5;
            double spare = room - (Least * there.Count);
            foreach (string part in Parts)
            {
                Border piece = _bar[part];
                int count = CountOf(part);
                double wide = count > 0 ? Least + (spare * count / _people.Count) : 0, was = from ?? piece.Width;
                piece.Margin = new Thickness(0, 0, count > 0 && part != there[^1] ? BarGap : 0, 0);
                piece.Width = wide;
                if (Motion.Enabled && piece.IsLoaded && Math.Abs(was - wide) > 0.5)
                {
                    var growing = new Storyboard();
                    growing.Children.Add(Motion.Tween(piece, "Width", was, wide, Motion.Slower, Motion.DecelerateMax, layout: true, after: from is null ? 0 : 90));
                    Motion.Play(piece, growing);
                }
            }
        }

        /// <summary>The people as they are now. Until a list is asked for it is
        /// of those who got furthest: as the first of them reads it, that is
        /// what one waits to see.</summary>
        private void ShowLists()
        {
            string was = _part;
            if (!_picked && _box.Text.Length == 0)
            {
                _part = Parts.First(part => CountOf(part) > 0);
            }
            ShowTabs();
            ShowPeople();
            if (was.Length > 0 && was != _part)
            {
                _list.ToTop();
                Motion.Turn(_list.View, Array.IndexOf(Parts, _part) > Array.IndexOf(Parts, was) ? 1 : -1);
            }
        }

        /// <summary>The kinds there are, those with nobody in them left out.
        /// Once everyone is of the furthest there is nothing to pick, and the
        /// words over them say what they did.</summary>
        private void ShowTabs()
        {
            List<string> there = Parts.Where(part => CountOf(part) > 0).ToList();
            if (!there.Contains(_part))
            {
                _part = there[0];
            }
            bool pick = there.Count > 1 || there[0] != Furthest;
            FrameworkElement view = _tabs.View;
            if (pick)
            {
                _tabs.Show(there.Select(part => (part, TabName(part), CountOf(part))), _part, moreAlways: false);
                Motion.Cancel(view);
                view.Visibility = Visibility.Visible;
            }
            else if (view.Visibility == Visibility.Visible)
            {
                if (!view.IsLoaded || !Motion.Enabled)
                {
                    view.Visibility = Visibility.Collapsed;
                }
                else
                {
                    // Up to nothing, what is under them with it.
                    Motion.FoldAway(view);
                }
            }
        }

        private void PickPart(string part)
        {
            _picked = true;
            if (part == _part)
            {
                _list.ToTop();
                return;
            }
            int way = Array.IndexOf(Parts, part) > Array.IndexOf(Parts, _part) ? 1 : -1;
            _part = part;
            EndLeaving();
            _came.Clear();
            ShowTabs();
            ShowPeople();
            _list.ToTop();
            Motion.Turn(_list.View, way);
        }

        private void ShowMoreParts(FrameworkElement anchor)
        {
            MenuFlyout menu = OverPopup(WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight));
            foreach (string part in Parts.Where(part => CountOf(part) > 0))
            {
                var item = new MenuFlyoutItem
                {
                    Text = $"{TabName(part)} ({CountOf(part)})",
                    Icon = part == _part ? new FontIcon { Glyph = "\uE73E" } : null,
                };
                item.Click += (_, _) => PickPart(part);
                menu.Items.Add(item);
            }
            menu.ShowAt(anchor);
        }

        private void ShowPeople()
        {
            bool many = _people.Count > ManyPeople;
            _field.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
            string query = many ? _box.Text.Trim() : "";
            var rows = new List<ListRow>();
            int order = 0;
            IEnumerable<InfoPerson> found = _people.Where(person => person.Part == _part && Found(query, person.Id, person.Name));
            if (_part == "left")
            {
                // Nothing has a time there: by name, under no day.
                rows.AddRange(found.OrderBy(person => person.Name, NameOrder).Select(person => RowOf(person, order++)));
            }
            else
            {
                foreach (IGrouping<string, InfoPerson> day in found.OrderByDescending(person => person.At).ThenBy(person => person.Name, NameOrder)
                    .GroupBy(person => person.At > 0 ? Format.DayLabel(person.At) : ""))
                {
                    if (day.Key.Length > 0)
                    {
                        rows.Add(new ListRow("day " + day.Key, "", () => DayOf(day.Key), name: day.Key));
                    }
                    rows.AddRange(day.Select(person => RowOf(person, order++)));
                }
            }
            if (rows.Count == 0 && query.Length > 0)
            {
                rows.Add(new ListRow("nobody", query, () =>
                {
                    TextBlock none = InfoPieces.Words(Strings.F($"“{query}” isn't here"), 13.5, second: true);
                    none.HorizontalAlignment = HorizontalAlignment.Center;
                    none.Margin = new Thickness(Side, 20, Side, 20);
                    return none;
                }));
            }
            _list.Show(rows);
        }

        private static TextBlock DayOf(string day)
        {
            TextBlock heading = InfoPieces.Words(day, 12.5, second: true, strong: true);
            heading.Margin = new Thickness(Side, 8, Side, 4);
            AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            return heading;
        }

        private ListRow RowOf(InfoPerson person, int order)
        {
            string when = person.At > 0 ? Format.Clock(person.At) : person.Part == "left" ? "" : "—";
            return new ListRow(person.Id, person.Name + "\n" + when, () =>
            {
                Grid inside = InfoPieces.Columns(12, (_window.Picture(person.Id, person.Name, false, 32), false),
                    (InfoPieces.Words(person.Name, 14), true), (InfoPieces.Words(when, 12.5, second: true), false));
                inside.Padding = new Thickness(Side, 0, Side, 0);
                inside.Height = RowHigh;
                var row = new Grid { Height = RowHigh, Children = { inside } };
                _made[person.Id] = row;
                if (_came.Remove(person.Id) && Motion.Enabled)
                {
                    Come(row);
                }
                else if (_entering && order < Risers)
                {
                    Motion.Rise(row, order + 3);
                }
                return row;
            }, name: when.Length > 0 ? $"{person.Name}, {when}" : person.Name);
        }

        /// <summary>Somebody who got here just now: room is made for their row,
        /// and it is lit for a moment.</summary>
        private static void Come(Grid row)
        {
            var lit = new Border
            {
                Margin = new Thickness(8, 1, 8, 1),
                CornerRadius = new CornerRadius(8),
                Background = AccentTint.Found,
                Opacity = 0,
                IsHitTestVisible = false,
            };
            row.Children.Insert(0, lit);
            var coming = new Storyboard();
            coming.Children.Add(Motion.Tween(row, "Height", 0, RowHigh, Motion.Slow, Motion.DecelerateMid, layout: true));
            coming.Children.Add(Motion.Tween(row, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMin));
            coming.Children.Add(Motion.Tween(lit, "Opacity", 1, 0, 900, Motion.EasyEase, after: 700));
            Motion.Play(row, coming);
        }

        // --- one person -------------------------------------------------------------------

        private void TakeSteps(JsonElement? person)
        {
            long At(string field) => person is JsonElement one && one.TryGetProperty(field, out JsonElement at) ? at.GetInt64() : 0;
            // By its ticks too: those of a message that came with the phone's
            // history are known, but not when each came.
            int status = Math.Max(_message.Status, person?.GetProperty("status").GetInt32() ?? 0);
            long played = At("played_at"), read = At("read_at"), got = At("delivered_at");
            bool isPlayed = played > 0 || ((_voice || _once) && _message.Heard);
            bool isRead = isPlayed || read > 0 || status >= 3, isGot = isRead || got > 0 || status >= 2;
            var now = new List<(string Glyph, string Name, string NotYet, bool Done, long At, bool Blue)>
            {
                (TickShape.Sent, Strings.T("Sent"), Strings.T("Not sent yet"), isGot || status >= 1, _message.Ts, false),
                (TickShape.Delivered, Strings.T("Delivered"), Strings.T("Not delivered yet"), isGot, got, false),
                (TickShape.Delivered, _voice ? Strings.T("Seen") : Strings.T("Read"), Strings.T("Not read yet"), isRead, read, true),
            };
            if (_voice)
            {
                now.Add((KindGlyphs.Voice, Strings.T("Played"), Strings.T("Not played yet"), isPlayed, played, true));
            }
            else if (_once)
            {
                now.Add((KindGlyphs.ViewOnce, Strings.T("Opened"), Strings.T("Not opened yet"), isPlayed, played, true));
            }
            if (_steps is null)
            {
                _steps = now.Select((step, index) => new Step(step.Glyph, step.Name, step.Blue, first: index == 0)).ToList();
                _note = Note("");
                _note.Margin = new Thickness(0, 6, 0, 0);
                var column = new StackPanel { Padding = new Thickness(Side, 12, Side, 16) };
                foreach (Step step in _steps)
                {
                    column.Children.Add(step.View);
                }
                column.Children.Add(_note);
                Put(column);
            }
            for (int index = 0; index < now.Count; index++)
            {
                (_, _, string notYet, bool done, long at, _) = now[index];
                _steps[index].Set(done, !done ? notYet : at > 0 ? $"{Format.DayLabel(at)}, {Format.Clock(at)}" : "—");
            }
            // Done, but who knows when.
            bool unknown = now.Exists(step => step.Done && step.At == 0);
            _note!.Text = unknown ? Strings.T("The times aren't known: they came before WinZap started keeping them.") : "";
            _note.Visibility = unknown ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>One of the steps a message goes through: its sign in a
        /// disc, filled once it is there, with a line down to it from the one
        /// before.</summary>
        private sealed class Step
        {
            private const double High = 52, Disc = 32;

            private readonly Border _on;
            private readonly Border? _run;
            private readonly ScaleTransform _reach = new() { ScaleY = 0 }, _size = new() { ScaleX = 1, ScaleY = 1 };
            private readonly Grid _disc;
            private readonly TextBlock _name, _when;
            private readonly FrameworkElement _signOff;
            private readonly string _called;
            private bool? _done;

            public Grid View { get; }

            public Step(string glyph, string name, bool blue, bool first)
            {
                _called = name;
                _signOff = FluentIcons.MakeKind(glyph, 16, Theme.Brush("TextFillColorSecondaryBrush"));
                _on = new Border
                {
                    CornerRadius = new CornerRadius(Disc / 2),
                    Background = blue ? MessageItem.ReadBrush : InfoLeft,
                    Child = FluentIcons.MakeKind(glyph, 16, blue ? InfoOnBlue : Theme.Brush("TextFillColorPrimaryBrush")),
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) },
                };
                _disc = new Grid
                {
                    Width = Disc,
                    Height = Disc,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransform = _size,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    Children =
                    {
                        new Border { CornerRadius = new CornerRadius(Disc / 2), BorderThickness = new Thickness(1.5), BorderBrush = InfoLeft, Child = _signOff },
                        _on,
                    },
                };
                _name = InfoPieces.Words(name, 14);
                _when = InfoPieces.Words("", 12.5, second: true);
                View = InfoPieces.Columns(14, (_disc, false), (_name, true), (_when, false));
                View.Padding = new Thickness(0);
                View.Height = High;
                if (!first)
                {
                    // Between the two discs, half of it over this row.
                    _run = new Border { Background = blue ? MessageItem.ReadBrush : InfoGot, RenderTransform = _reach };
                    var wire = new Grid
                    {
                        Width = 2,
                        Height = High - Disc - 2,
                        Margin = new Thickness((Disc / 2) - 1, -((High - Disc) / 2) + 1, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Children = { new Border { Background = InfoLeft }, _run },
                    };
                    View.Children.Add(wire);
                }
            }

            /// <summary>There or not yet; and when it got there.</summary>
            public void Set(bool done, string when)
            {
                _when.Text = when;
                AutomationProperties.SetName(View, $"{_called}, {when}");
                if (_done == done)
                {
                    return;
                }
                bool seen = _done is not null && View.IsLoaded;
                _done = done;
                _on.Opacity = done ? 1 : 0;
                _signOff.Opacity = done ? 0 : 1;
                _name.Foreground = Theme.Brush(done ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                _reach.ScaleY = done ? 1 : 0;
                if (seen && done)
                {
                    Reach(0);
                }
            }

            /// <summary>In its turn as the box opens: the line comes down to it,
            /// then its disc.</summary>
            public void Enter(int order)
            {
                if (!Motion.Enabled)
                {
                    return;
                }
                int after = order * 130;
                var coming = new Storyboard();
                coming.Children.Add(Motion.Tween(_size, "ScaleX", 0.5, 1, Motion.Slow, Motion.DecelerateMax, after: after));
                coming.Children.Add(Motion.Tween(_size, "ScaleY", 0.5, 1, Motion.Slow, Motion.DecelerateMax, after: after));
                coming.Children.Add(Motion.Tween(_disc, "Opacity", 0, 1, Motion.Fast, Motion.DecelerateMin, after: after));
                Motion.Play(_disc, coming);
                if (_done == true)
                {
                    Reach(Math.Max(0, after - 90));
                }
            }

            private void Reach(int after)
            {
                if (_run is null || !Motion.Enabled)
                {
                    return;
                }
                var reaching = new Storyboard();
                reaching.Children.Add(Motion.Tween(_reach, "ScaleY", 0, 1, Motion.Normal, Motion.EasyEase, after: after));
                Motion.Play(_run, reaching);
            }
        }
    }
}
