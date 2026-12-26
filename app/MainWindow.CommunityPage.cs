using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// The right of the Communities section while no chat is open there: a
/// community's own page. Its picture and what it is, what can be done with
/// it, its last announcement, and the groups in it we could join, each of
/// which opens where it is to say more and be joined from. In no community,
/// what one is for and a way to make one.
/// </summary>
public sealed partial class MainWindow
{
    private const double CommunityWidth = 520;

    private Grid _communityEmpty = null!;
    private Grid _communityPage = null!;
    private Grid _communityFirst = null!;
    private StackPanel _communityFirstParts = null!;
    private Image _communityGlow = null!;
    private TextBlock _communityPageTitle = null!;
    private Button _communityPageBack = null!;
    private KeptRows _communityPageRows = null!;
    private ScrollViewer _communityPageScroll = null!;

    /// <summary>The community whose page shows, or would with no chat open:
    /// the one looked at last.</summary>
    private string? _communityOpen;
    /// <summary>Its page was asked for: a narrow window, which has room for
    /// one of the two, shows it and not the list.</summary>
    private bool _communityPagePicked;
    /// <summary>The community the page was last filled for, that it waited
    /// then for what the server says of it, and which picture it had.</summary>
    private (string Id, bool Waits, int Picture)? _communityFilled;
    /// <summary>When each was last asked for.</summary>
    private readonly Dictionary<string, long> _communityAskedAt = new();

    private JoinCard? _communityJoin;
    /// <summary>What a group says of itself before it is joined, as asked.</summary>
    private readonly Dictionary<string, JsonElement> _groupPreviews = new();
    /// <summary>The group being joined now.</summary>
    private string? _groupAsked;
    /// <summary>Those whose admins have been asked to let us in.</summary>
    private readonly HashSet<string> _groupsRequested = new();
    /// <summary>Those joined that aren't among our groups yet.</summary>
    private readonly HashSet<string> _groupsJoining = new();

    // --- its frame -------------------------------------------------------------------

    private void BuildCommunitySide()
    {
        _communityGlow = new Image
        {
            Height = InfoGlow.Height,
            Stretch = Stretch.Fill,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        var glow = new Grid { Opacity = GlowStrength, IsHitTestVisible = false, Children = { _communityGlow } };
        Grid.SetRowSpan(glow, 2);

        // In the header once the name itself has been scrolled out of sight.
        _communityPageTitle = InfoPieces.Words("", 14, strong: true);
        _communityPageTitle.Margin = new Thickness(InfoFaceLeft, 0, InfoFaceLeft, 0);
        _communityPageTitle.Opacity = 0;
        _communityPageTitle.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        _communityPageBack = SectionBack(Strings.T("Back"), () => CommunityPageBack());
        _communityPageBack.HorizontalAlignment = HorizontalAlignment.Left;
        _communityPageBack.VerticalAlignment = VerticalAlignment.Center;
        _communityPageBack.Margin = new Thickness(6, 0, 0, 0);
        _communityPageBack.Visibility = Visibility.Collapsed;
        Button more = IconButton("\uE712", Strings.T("More options"), () => { }, 16);
        more.Click += (_, _) => ShowCommunityPageMenu(more);
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.VerticalAlignment = VerticalAlignment.Center;
        more.Margin = new Thickness(0, 0, 8, 0);
        var line = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        var header = new Grid { Height = InfoHeaderHeight, Children = { _communityPageTitle, _communityPageBack, more, line } };

        var body = new StackPanel { Margin = new Thickness(24, 4, 24, 28) };
        _communityPageRows = new KeptRows(body);
        _communityPageScroll = MiddleColumn(body, CommunityWidth);
        _communityPageScroll.ViewChanged += (_, _) =>
        {
            double at = _communityPageScroll.VerticalOffset;
            line.Opacity = at > 1 ? 1 : 0;
            _communityPageTitle.Opacity = at > InfoFace + 34 ? 1 : 0;
        };
        Grid.SetRow(_communityPageScroll, 1);
        _communityPage = new Grid
        {
            Visibility = Visibility.Collapsed,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { glow, header, _communityPageScroll },
        };
        _communityFirst = BuildFirstCommunity(out _communityFirstParts);
        _communityFirst.Visibility = Visibility.Collapsed;
        _communityEmpty = new Grid { Visibility = Visibility.Collapsed, Children = { _communityPage, _communityFirst } };
        ChatColumn.Children.Add(_communityEmpty);
        EmptyText.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateCommunityEmpty());
    }

    /// <summary>With no chat open: what WinZap starts with, or in the
    /// Communities section what that has in its place.</summary>
    private void UpdateCommunityEmpty() => UpdateCommunityEmpty(_listMode == "communities");

    private void UpdateCommunityEmpty(bool communities)
    {
        if (_communityEmpty is null)
        {
            return;
        }
        bool empty = EmptyText.Visibility == Visibility.Visible;
        bool pageShown = _communityEmpty.Visibility == Visibility.Visible, page = empty && communities;
        _communityEmpty.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
        if (page && !pageShown)
        {
            ShowCommunitySide(come: true);
        }
        if (_startSide is not null)
        {
            bool shown = _startSide.View.Visibility == Visibility.Visible, show = empty && !communities;
            _startSide.View.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ShowWaiting();
            if (show && !shown)
            {
                _waiting.Fold();
                _startSide.Come();
            }
        }
    }

    // --- which of them shows -----------------------------------------------------------

    /// <summary>A community's page on the right, a chat open there closed.</summary>
    private void OpenCommunityPage(string community)
    {
        bool another = community != _communityOpen;
        _communityOpen = community;
        _communityPagePicked = true;
        if (_detailsFor is not null && _detailsFor != community)
        {
            HideDetails();
        }
        if (_open is not null)
        {
            // The page comes in its place (UpdateCommunityEmpty).
            ChatList.SelectedItem = null;
            CloseChat();
        }
        else
        {
            ApplyNarrowLayout();
            if (another)
            {
                ShowCommunitySide(come: true);
            }
        }
        MarkCommunityRows();
    }

    /// <summary>In a narrow window, from a community's page to the list.</summary>
    /// <returns>It was there to go back from.</returns>
    private bool CommunityPageBack()
    {
        if (!_narrow || !_communityPagePicked || _listMode != "communities" || _activePage != "chats" || _open is not null)
        {
            return false;
        }
        _communityPagePicked = false;
        ApplyNarrowLayout();
        MarkCommunityRows();
        return true;
    }

    /// <summary>What the right shows with no chat open, as it is now.</summary>
    /// <param name="come">It is another than was there: from its top, its
    /// parts coming in.</param>
    private void ShowCommunitySide(bool come)
    {
        if (_communityEmpty.Visibility != Visibility.Visible)
        {
            return;
        }
        List<(string Id, string Name)> all = Communities();
        if (all.All(community => community.Id != _communityOpen))
        {
            // Left, or none looked at yet: the one with the newest message.
            _communityOpen = all.Count > 0 ? all[0].Id : null;
            come = true;
        }
        _communityPage.Visibility = _communityOpen is null ? Visibility.Collapsed : Visibility.Visible;
        bool first = _communityOpen is null && _communitiesKnown;
        come |= first && _communityFirst.Visibility != Visibility.Visible;
        _communityFirst.Visibility = first ? Visibility.Visible : Visibility.Collapsed;
        if (_communityOpen is { } open)
        {
            FillCommunityPage(open, come);
            if (come)
            {
                AskCommunity(open);
            }
        }
        else if (come && first)
        {
            RiseIn(_communityFirstParts.Children.OfType<FrameworkElement>());
        }
        MarkCommunityRows();
    }

    /// <summary>What the server says of it now, unless it was asked a moment
    /// ago: its page comes back each time a chat of it is closed.</summary>
    private void AskCommunity(string community)
    {
        long now = Environment.TickCount64;
        if (!_communityAskedAt.TryGetValue(community, out long last) || now - last > 60_000 || !_communityViews.ContainsKey(community))
        {
            _communityAskedAt[community] = now;
            Engine.GetCommunity(community);
        }
    }

    // --- what is on it -----------------------------------------------------------------

    private void FillCommunityPage(string community, bool come)
    {
        bool known = _communityViews.TryGetValue(community, out JsonElement view);
        string name = CommunityName(community);
        List<JsonElement> groups = known && view.TryGetProperty("groups", out JsonElement listed) ? listed.EnumerateArray().ToList() : new();
        string announcement = AnnouncementOf(community);
        ChatItem? news = _allChats.FirstOrDefault(chat => chat.Id == announcement);
        HashSet<string> ours = OurCommunityGroups(community).Select(group => group.Id).ToHashSet();
        List<JsonElement> joinable = groups
            .Where(group => !Flag(group, "joined") && !Flag(group, "announcement")
                && Text(group, "id") is var id && !ours.Contains(id) && !_groupsJoining.Contains(id))
            .OrderByDescending(MembersOf)
            .ToList();
        bool adds = CanAddGroups(community), admin = CommunityAdmin(community);

        // Whose page it is, is in each row's key: another community's are
        // all made for it.
        var rows = new List<ListRow>
        {
            new("face " + community, $"{PictureStamp(community)}", () => CommunityFace(community)),
        };
        // Everybody in it is in its announcements.
        uint members = groups.Where(group => Flag(group, "announcement")).Select(MembersOf).FirstOrDefault();
        string sum = members > 1 ? Strings.F($"Community · {members} members") : Strings.T("Community");
        rows.Add(new ListRow("name " + community, $"{name}\n{sum}", () =>
        {
            TextBlock called = InfoPieces.Words(name, 22, strong: true), what = InfoPieces.Words(sum, 13.5, second: true);
            called.HorizontalAlignment = what.HorizontalAlignment = HorizontalAlignment.Center;
            return new StackPanel { Spacing = 1, Margin = new Thickness(0, 12, 0, 0), Children = { called, what } };
        }));
        string about = known ? Text(view, "description").Trim() : "";
        if (about.Length > 0)
        {
            rows.Add(new ListRow("about " + community, about, () => new InfoAbout(about).View));
        }
        int unread = news?.Unread ?? 0;
        rows.Add(new ListRow("tiles " + community, $"{announcement}\n{unread}\n{news?.Muted}\n{adds}\n{admin}",
            () => CommunityTiles(community, announcement, unread, news?.BadgeFill, adds, admin)));
        if (news is { LastTs: > 0 } && news.LastKind is not ("system" or "waiting" or "revoked"))
        {
            rows.Add(new ListRow("news " + community,
                string.Join('\n', news.Time, news.LastSender, news.LastWriter, news.LastGlyph, news.LastText, PictureStamp(news.LastSender)),
                () => LastNews(news)));
        }
        if (!known)
        {
            rows.Add(new ListRow("ring " + community, "", () => new ProgressRing { IsActive = true, Width = 24, Height = 24, Margin = new Thickness(0, 28, 0, 0) }));
        }
        else if (joinable.Count > 0)
        {
            if (_communityJoin?.Community != community)
            {
                _communityJoin = new JoinCard(this, community);
            }
            JoinCard card = _communityJoin;
            card.Show(joinable);
            rows.Add(new ListRow("join " + community, "", () => card.View));
        }
        else if (ours.Count == 0 && adds)
        {
            rows.Add(new ListRow("empty " + community, $"{admin}", () => NoGroupsYet(community, admin)));
        }

        _communityPageTitle.Text = name;
        List<FrameworkElement> fresh = _communityPageRows.Show(rows);
        if (come)
        {
            _communityPageScroll.ChangeView(null, 0, null, disableAnimation: true);
            RiseIn(_communityPageRows.Made);
        }
        else if (_communityFilled is { Waits: true } before && before.Id == community && known)
        {
            // In place of the ring that waited for them.
            foreach (FrameworkElement row in fresh)
            {
                Motion.SlideUp(row, distance: 8, milliseconds: Motion.Normal);
            }
        }
        int picture = PictureStamp(community);
        if (come || _communityFilled?.Id != community || _communityFilled?.Picture != picture)
        {
            LightCommunity(community);
        }
        _communityFilled = (community, !known, picture);
    }

    private static uint MembersOf(JsonElement group) =>
        group.TryGetProperty("members", out JsonElement count) && count.TryGetUInt32(out uint many) ? many : 0;

    private FrameworkElement CommunityFace(string community)
    {
        FrameworkElement face = TileAvatar(community, InfoFace, square: true);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        // Held: the picture has its own way of coming, once it is read.
        var held = new Grid { HorizontalAlignment = HorizontalAlignment.Center, Children = { face } };
        if (KnownPicture(community) is null)
        {
            WhenPicture(community, _ => LightCommunity(community));
        }
        Cursors.Clickable(held);
        held.Tapped += (_, _) =>
        {
            if (KnownPicture(community) is ImageSource picture)
            {
                ShowFullPicture(community, CommunityName(community), picture);
            }
        };
        return held;
    }

    /// <summary>The page's light, from the community's picture or colour.</summary>
    private async void LightCommunity(string community)
    {
        ImageSource light = await LightOf(community);
        if (community == _communityOpen)
        {
            _communityGlow.Source = light;
        }
    }

    private Grid CommunityTiles(string community, string announcement, int unread, Brush? badge, bool adds, bool admin)
    {
        var tiles = new List<FrameworkElement>();
        InfoTile Tile(string icon, string text, Action click)
        {
            var tile = new InfoTile(icon, text, click);
            tile.View.Height = 72;
            return tile;
        }
        if (announcement.Length > 0)
        {
            var place = new Grid
            {
                Children = { Tile(FluentIcons.Megaphone, Strings.T("Announcements"), () => OpenCommunityChat(announcement, Strings.T("Announcements"))).View },
            };
            if (unread > 0)
            {
                place.Children.Add(new InfoBadge
                {
                    Value = unread,
                    Background = badge,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 8, 8, 0),
                    IsHitTestVisible = false,
                });
            }
            tiles.Add(place);
        }
        if (adds)
        {
            InfoTile add = null!;
            add = Tile(FluentIcons.PeopleAdd, Strings.T("Add group"), () => _ = AddCommunityGroupAsync(community, add.View));
            tiles.Add(add.View);
        }
        if (admin)
        {
            tiles.Add(Tile(FluentIcons.PersonAdd, Strings.T("Invite members"), () =>
            {
                ShowCommunityInfo(community);
                ShowInvitePage(community, CommunityName(community), community: true);
            }).View);
        }
        tiles.Add(Tile(FluentIcons.Info, Strings.T("Info"), () =>
        {
            if (_detailsFor == community)
            {
                HideDetails();
            }
            else
            {
                ShowCommunityInfo(community);
            }
        }).View);
        Grid row = InfoPieces.Tiles(tiles);
        row.Margin = new Thickness(0, 20, 0, 0);
        return row;
    }

    private void ShowCommunityPageMenu(FrameworkElement anchor)
    {
        if (_communityOpen is not string community)
        {
            return;
        }
        var menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight);
        menu.Items.Add(MenuItem(Strings.T("Community info"), "\uE946", () => ShowCommunityInfo(community)));
        menu.Items.Add(MenuItem(Strings.T("View members"), "\uE716", () => ShowCommunityInfo(community, toMembers: true)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem(Strings.T("Exit community"), "\uE89B", () => _ = ExitCommunityAsync(community)));
        menu.ShowAt(anchor);
    }

    /// <summary>The newest announcement: who wrote it, when, and its first
    /// lines; the rest of them behind it.</summary>
    private Border LastNews(ChatItem news)
    {
        string who = news.LastFromMe ? Strings.T("You") : CallName(news.LastSender, news.LastWriter);
        FrameworkElement face = CallAvatar(news.LastFromMe ? _me : news.LastSender, who, 40);
        face.VerticalAlignment = VerticalAlignment.Top;
        TextBlock text = InfoPieces.Words("", 14, second: true);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = 20;
        text.MaxLines = 3;
        SayLast(text, news, writer: false);
        var words = new StackPanel { Spacing = 1, Children = { InfoPieces.Words(who, 14.5), text } };
        Grid.SetColumn(words, 1);
        var row = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(10, 8, 10, 10),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Children = { face, words },
        };
        Button open = InfoPieces.Row(row, double.NaN, () => OpenCommunityChat(news.Id, Strings.T("Announcements")));
        AutomationProperties.SetName(open, $"{who}: {news.LastText}");
        TextBlock when = InfoPieces.Words(news.Time, 12.5, second: true);
        when.Margin = new Thickness(0, 0, 6, 0);
        Border card = InfoPieces.Card(new Thickness(4, 2, 4, 5), InfoPieces.Head(Strings.T("Last announcement"), when), open);
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    /// <summary>A community just made: the ways to put groups in it.</summary>
    private Border NoGroupsYet(string community, bool admin)
    {
        TextBlock words = InfoPieces.Words(Strings.T("The community is ready, with only its announcements in it so far. Add your first group."), 13.5, second: true);
        words.TextWrapping = TextWrapping.Wrap;
        words.LineHeight = 20;
        var fresh = new Button { Content = Strings.T("Create new group"), Style = Res<Style>("AccentButtonStyle") };
        fresh.Click += (_, _) => _ = CreateCommunityGroupAsync(community);
        var ways = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (admin)
        {
            var mine = new Button { Content = Strings.T("Add from my groups") };
            mine.Click += (_, _) => _ = LinkCommunityGroupsAsync(community);
            ways.Children.Add(mine);
        }
        ways.Children.Add(fresh);
        Border card = InfoPieces.Card(new Thickness(4, 2, 4, 5), InfoPieces.Head(Strings.T("Groups")),
            new StackPanel { Spacing = 12, Margin = new Thickness(14, 2, 14, 11), Children = { words, ways } });
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    // --- joining a group ---------------------------------------------------------------

    /// <summary>The groups of a community that we could join: the biggest
    /// first, a few of them and then the rest, a box to find one in many.</summary>
    private sealed class JoinCard
    {
        private const int First = 5;

        private readonly MainWindow _app;
        private readonly TextBlock _count = InfoPieces.Words("", 12.5, second: true);
        private readonly TextBox _search = new() { PlaceholderText = Strings.T("Search groups") };
        private readonly Border _field;
        private readonly KeptRows _rows;
        private readonly Dictionary<string, JoinRow> _made = new();
        private List<JsonElement> _groups = new();
        private bool _whole;

        public string Community { get; }

        public Border View { get; }

        public JoinCard(MainWindow app, string community)
        {
            _app = app;
            Community = community;
            _count.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetName(_search, _search.PlaceholderText);
            _search.TextChanged += (_, _) => Fill();
            _search.PreviewKeyDown += (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Escape && _search.Text.Length > 0)
                {
                    _search.Text = "";
                    args.Handled = true;
                }
            };
            _field = PanelSearch.Field(_search);
            _field.Margin = new Thickness(10, 0, 10, 8);
            var rows = new StackPanel();
            _rows = new KeptRows(rows);
            View = InfoPieces.Card(new Thickness(4, 2, 4, 5), InfoPieces.Head(Strings.T("Groups you can join"), _count), _field, rows);
            View.Margin = new Thickness(0, 14, 0, 0);
        }

        public void Show(List<JsonElement> groups)
        {
            _groups = groups;
            foreach (string gone in _made.Keys.Except(groups.Select(group => Text(group, "id"))).ToList())
            {
                _made.Remove(gone);
            }
            _count.Text = groups.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            // Kept while it is written in, though they became fewer.
            _field.Visibility = groups.Count > First + 1 || _search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        }

        /// <returns>The rows that weren't there before.</returns>
        private List<FrameworkElement> Fill()
        {
            string wanted = _search.Text.Trim();
            List<JsonElement> fit = _groups.Where(group => Text(group, "name").Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).ToList();
            bool whole = _whole || wanted.Length > 0 || fit.Count <= First + 1;
            List<ListRow> rows = fit.Take(whole ? int.MaxValue : First).Select(Row).ToList();
            if (!whole)
            {
                int rest = fit.Count - First;
                rows.Add(new ListRow("more", $"{rest}", () =>
                {
                    TextBlock words = InfoPieces.Words(Strings.F($"{rest} more groups"), 13);
                    words.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
                    Button more = InfoPieces.Quiet(words, 32, null, () =>
                    {
                        _whole = true;
                        Motion.FadeIn(Fill());
                    });
                    more.Padding = new Thickness(10, 0, 10, 0);
                    more.Margin = new Thickness(0, 2, 0, 0);
                    more.HorizontalAlignment = HorizontalAlignment.Left;
                    return more;
                }));
            }
            if (fit.Count == 0)
            {
                rows.Add(new ListRow("none", "", () =>
                {
                    TextBlock none = InfoPieces.Words(Strings.T("No groups found"), 13.5, second: true);
                    none.Margin = new Thickness(10, 4, 10, 10);
                    return none;
                }));
            }
            return _rows.Show(rows);
        }

        private ListRow Row(JsonElement group)
        {
            string id = Text(group, "id"), name = Text(group, "name");
            uint members = MembersOf(group);
            return new ListRow(id, $"{name}\n{members}\n{_app.PictureStamp(id)}", () =>
            {
                JoinRow? before = _made.GetValueOrDefault(id);
                var row = new JoinRow(_app, Community, id, name, members, opens: Opens);
                _made[id] = row;
                if (before is { IsOpen: true })
                {
                    row.OpenAtOnce();
                }
                else if (before is { Waits: true })
                {
                    // Clicked, and its answer is still to come: to this one.
                    row.Wait();
                }
                return row.View;
            }, name: name);
        }

        /// <summary>One at a time is open.</summary>
        private void Opens(JoinRow row)
        {
            foreach (JoinRow other in _made.Values)
            {
                if (!ReferenceEquals(other, row))
                {
                    other.Close();
                }
            }
        }

        /// <summary>What a group says of itself has come.</summary>
        public void Told(string group, JsonElement preview)
        {
            if (_made.TryGetValue(group, out JoinRow? row))
            {
                row.Told(preview);
            }
        }

        /// <summary>One is being joined, or no longer is.</summary>
        public void Say()
        {
            foreach (JoinRow row in _made.Values)
            {
                row.Say();
            }
        }
    }

    /// <summary>A group we could join: its picture, name and how many are in
    /// it; and in its fold what it is about, a few of those in it, since when
    /// it is there, and the button to join it.</summary>
    private sealed class JoinRow
    {
        private const double FaceSize = 40;

        private readonly MainWindow _app;
        private readonly string _community, _id;
        private readonly Action<JoinRow> _opens;
        private readonly Border _ground;
        private readonly Border _asked = InfoPieces.Tag(Strings.T("Request sent"));
        private readonly RotateTransform _turn = new();
        private readonly FrameworkElement _chevron;
        private readonly ProgressRing _ring = new() { IsActive = false, Width = 14, Height = 14, MinWidth = 0, MinHeight = 0 };
        private readonly StackPanel _inside = new() { Spacing = 12, Margin = new Thickness(FaceSize + 22, 2, 12, 14) };
        private readonly Fold _fold;
        private Button? _join;
        private TextBlock? _waits;
        private bool _told, _waiting;

        public Grid View { get; }

        public bool IsOpen => _fold.IsOpen;

        /// <summary>It was clicked, and opens once there is something in it.</summary>
        public bool Waits => _waiting;

        public JoinRow(MainWindow app, string community, string id, string name, uint members, Action<JoinRow> opens)
        {
            _app = app;
            _community = community;
            _id = id;
            _opens = opens;
            _chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14, Theme.Brush("TextFillColorSecondaryBrush"));
            _chevron.RenderTransform = _turn;
            _chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            _asked.VerticalAlignment = VerticalAlignment.Center;
            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { _asked, new Grid { Width = 16, Children = { _chevron, _ring } } },
            };
            Grid content = InfoPieces.Person(app.TileAvatar(id, FaceSize, square: false), InfoPieces.Words(name, 14.5),
                members > 0 ? InfoPieces.Words(members == 1 ? Strings.T("1 member") : Strings.F($"{members} members"), 13, second: true) : null, right);
            Button head = InfoPieces.Row(content, 56, Flip);
            AutomationProperties.SetName(head, name);
            _fold = new Fold(_inside);
            _ground = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
                IsHitTestVisible = false,
            };
            View = new Grid { Children = { _ground, new StackPanel { Children = { head, _fold.Room } } } };
            Say();
        }

        private void Flip()
        {
            if (_fold.IsOpen || _waiting)
            {
                Close();
                return;
            }
            _opens(this);
            if (!_told && _app._groupPreviews.TryGetValue(_id, out JsonElement known))
            {
                Fill(known);
            }
            if (_told)
            {
                Open(atOnce: false);
                return;
            }
            // Opened once there is something in it: as high as it will be.
            Wait();
            Engine.CommunityGroupPreview(_community, _id);
        }

        public void Wait()
        {
            _waiting = true;
            _ring.IsActive = true;
            _chevron.Visibility = Visibility.Collapsed;
        }

        /// <summary>Made anew while it was open, for something else on it.</summary>
        public void OpenAtOnce()
        {
            if (_app._groupPreviews.TryGetValue(_id, out JsonElement known))
            {
                Fill(known);
                Open(atOnce: true);
            }
        }

        private void Open(bool atOnce)
        {
            _ground.Opacity = 1;
            if (atOnce)
            {
                _turn.Angle = 180;
            }
            else
            {
                Motion.Turn(_turn, 180);
            }
            _fold.Open(atOnce);
        }

        public void Close()
        {
            Waited();
            if (_fold.IsOpen)
            {
                _ground.Opacity = 0;
                Motion.Turn(_turn, 0);
                _fold.Close();
            }
        }

        private void Waited()
        {
            _waiting = false;
            _ring.IsActive = false;
            _chevron.Visibility = Visibility.Visible;
        }

        public void Told(JsonElement preview)
        {
            if (!_waiting)
            {
                return;
            }
            Waited();
            Fill(preview);
            Open(atOnce: false);
        }

        private void Fill(JsonElement preview)
        {
            _inside.Children.Clear();
            bool failed = Text(preview, "error").Length > 0;
            // Asked again the next time.
            _told = !failed;
            string about = failed ? Strings.T("Couldn't load the group") : Text(preview, "description").Trim();
            if (about.Length > 0)
            {
                var words = new InfoAbout(about, start: true);
                words.Settle(View.ActualWidth - _inside.Margin.Left - _inside.Margin.Right);
                _inside.Children.Add(words.View);
            }

            _join = new Button { Style = Res<Style>("AccentButtonStyle"), MinWidth = 108, VerticalAlignment = VerticalAlignment.Center };
            _join.Click += (_, _) => _app.JoinGroup(_community, _id);
            _waits = InfoPieces.Words(Strings.T("Its admins will answer"), 12.5, second: true);
            // One beside the other: with no faces, the month begins where the
            // words over it do.
            var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
            Grid foot = InfoPieces.TwoEnds(12, who, new Grid { Children = { _join, _waits } });
            if (!failed)
            {
                List<FrameworkElement> faces = preview.GetProperty("faces").EnumerateArray()
                    .Select(face => face.GetString() ?? "")
                    .Where(face => face.Length > 0)
                    .Select(face => _app.CallAvatar(face, _app.CallName(face, ""), 24))
                    .ToList();
                if (faces.Count > 0)
                {
                    who.Children.Add(InfoPieces.Few(faces, 24));
                }
                long created = preview.GetProperty("created").GetInt64();
                if (created > 0)
                {
                    string month = Format.InMonth(created);
                    who.Children.Add(InfoPieces.Words(Strings.F($"Created in {month}"), 12.5, second: true));
                }
            }
            _inside.Children.Add(foot);
            Say();
        }

        /// <summary>How it stands with joining it.</summary>
        public void Say()
        {
            bool asked = _app._groupsRequested.Contains(_id), joining = _app._groupAsked == _id;
            _asked.Visibility = asked ? Visibility.Visible : Visibility.Collapsed;
            if (_join is not null && _waits is not null)
            {
                _join.Visibility = asked ? Visibility.Collapsed : Visibility.Visible;
                _waits.Visibility = asked ? Visibility.Visible : Visibility.Collapsed;
                _join.Content = joining ? Strings.T("Joining…") : Strings.T("Join group");
                _join.IsEnabled = _app._groupAsked is null;
            }
        }
    }

    private void JoinGroup(string community, string group)
    {
        if (_groupAsked is not null)
        {
            return;
        }
        _groupAsked = group;
        _communityJoin?.Say();
        Engine.JoinCommunityGroup(community, group);
    }

    /// <summary>The "community_group_preview" event: the group opens where it is.</summary>
    private void CommunityGroupPreviewArrived(JsonElement json)
    {
        string group = Text(json, "group");
        if (Text(json, "error").Length == 0)
        {
            _groupPreviews[group] = json;
        }
        _communityJoin?.Told(group, json);
    }

    /// <summary>The "community_group_joined" event: in it, its chat opens
    /// (or the request waits for an admin).</summary>
    private void CommunityGroupJoinedArrived(JsonElement json)
    {
        string community = Text(json, "community");
        string group = Text(json, "group");
        bool ours = _groupAsked == group;
        if (ours)
        {
            _groupAsked = null;
        }
        if (Flag(json, "pending"))
        {
            _groupsRequested.Add(group);
            _communityJoin?.Say();
            if (_activePage != "chats" || _listMode != "communities")
            {
                Toast(Strings.T("Your request to join was sent to the group's admins."), ToastKind.Info);
            }
            return;
        }
        _groupsRequested.Remove(group);
        _groupsJoining.Add(group);
        _groupJoined = group;
        _communityJoin?.Say();
        Engine.GetCommunity(community);
        // Not over whatever else was turned to meanwhile.
        if (ours && _activePage == "chats" && _listMode == "communities" && _open is null)
        {
            string name = _communityViews.TryGetValue(community, out JsonElement view) && view.TryGetProperty("groups", out JsonElement groups)
                ? groups.EnumerateArray().Where(candidate => Text(candidate, "id") == group).Select(candidate => Text(candidate, "name")).FirstOrDefault() ?? ""
                : "";
            OpenCommunityChat(group, name.Length > 0 ? name : group.Split('@')[0]);
        }
    }

    /// <summary>The engine couldn't do something: if that was joining a group
    /// or making a community, it can be asked for again.</summary>
    /// <param name="why">What it says of it.</param>
    private void CommunityAskFailed(string why)
    {
        const string offline = "Not connected to WhatsApp";
        if (_groupAsked is not null && (why == offline || why.StartsWith("Couldn't join the group", StringComparison.Ordinal)))
        {
            _groupAsked = null;
            _communityJoin?.Say();
        }
        if (_newCommunity?.Asked is not null && (why == offline || why.StartsWith("Couldn't create the community", StringComparison.Ordinal)))
        {
            _newCommunity.Failed(Strings.T(why == offline ? offline : "Couldn't create the community"));
        }
    }
}
