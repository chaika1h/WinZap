using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A community's chats and info: Community info (its groups, members and
/// announcements); the community's name in the header of each of its chats,
/// which lists the others to go to; the announcements chat (only the
/// community's admins writing, each a "Community admin"); a community
/// group's info (which community it is in) and the banner with its
/// description.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The community whose info the pane shows, if it shows one.</summary>
    private string? _communityInfoFor;
    /// <summary>Its members are what it was opened for ("View members").</summary>
    private bool _communityInfoToMembers;
    private FrameworkElement? _communityMembers;

    // --- Community info ------------------------------------------------------------------

    /// <summary>Community info in the info pane: the community and, with it,
    /// its announcements, which have none of their own.</summary>
    /// <param name="toMembers">Down at its members.</param>
    /// <param name="keepBack">What is behind it stays so.</param>
    /// <param name="returning">Going back to it: as it was left.</param>
    private void ShowCommunityInfo(string community, bool toMembers = false, bool keepBack = false, InfoSpot? returning = null)
    {
        if (!keepBack && returning is null)
        {
            _detailsBack.Clear();
        }
        _memberLabel = null;
        bool alreadyOpen = _detailsPanel.Visibility == Visibility.Visible && _detailsPanel.Opacity > 0.5;
        _detailsDrillDirection = !alreadyOpen ? 0 : (returning is not null ? -1 : 1);
        _infoReturnAt = returning?.At ?? 0;
        _allMembers = false;
        if (!alreadyOpen)
        {
            _detailsOpenedAt = Environment.TickCount64;
            ShowGlow(null);
        }
        CloseSidePanes(keep: _detailsPanel);
        CancelReveal();
        StopReveal();
        _detailsFor = community;
        _detailsChat = null;
        _detailsPageOpen = false;
        _communityInfoFor = community;
        _communityInfoToMembers = toMembers;
        UpdateDetailsClose();
        _detailsScroll.ChangeView(null, 0, null, true);
        _detailsTitle.Text = Strings.T("Community info");
        _detailsShown = null;
        _detailsBuiltFor = null;
        LetGoOfInfo();
        _infoMedia = null;
        ForgetTiles("strip");
        // As a chat's (MainWindow.DetailsReveal.cs): whole, once what this
        // computer knows of it is in.
        HoldDetails(community);
        _detailsLocalDone = _communityViews.ContainsKey(community);
        BuildCommunityInfo();
        ShowSidePane(_detailsPanel);
        TryRevealDetails();
        Engine.GetCommunity(community);
    }

    /// <summary>The community's page or info came again: the pane, if it shows it.</summary>
    private void CommunityInfoArrived(string community)
    {
        if (_communityInfoFor == community && _detailsFor == community && !_detailsPageOpen)
        {
            double keep = _detailsScroll.VerticalOffset;
            // Whoever is being looked for in it still is.
            PeopleSearch.State? searching = _peopleSearch?.Now;
            BuildCommunityInfo();
            _peopleSearch?.Resume(searching);
            if (keep > 0)
            {
                ScrollInfoTo(keep);
            }
            if (_revealFor == community)
            {
                _detailsLocalDone = true;
                TryRevealDetails();
            }
            else
            {
                DownToMembers();
            }
        }
    }

    private void BuildCommunityInfo()
    {
        if (_communityInfoFor is not string community)
        {
            return;
        }
        LetGoOfInfo();
        _detailsBody.Children.Clear();
        _detailsBody.Spacing = InfoGap;
        bool known = _communityViews.TryGetValue(community, out JsonElement view);
        string name = CommunityName(community);
        bool admin = CommunityAdmin(community);
        string announcement = AnnouncementOf(community);
        ChatItem? news = _allChats.FirstOrDefault(chat => chat.Id == announcement);
        List<JsonElement> ItsOwn(string what) => known && view.TryGetProperty(what, out JsonElement list) ? list.EnumerateArray().ToList() : new();
        List<JsonElement> groups = ItsOwn("groups");

        PlaceFace(community, name, () => TileAvatar(community, InfoFace, square: true));
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        top.Children.Add(FaceButton(Strings.T("View photo"), _ =>
        {
            if (KnownPicture(community) is ImageSource picture)
            {
                ShowFullPicture(community, name, picture);
            }
        }));
        top.Children.Add(InfoName(name, verified: false, pencil: null));
        top.Children.Add(InfoLine(groups.Count > 0 ? Strings.F($"Community · {groups.Count} groups") : Strings.T("Community")));
        top.Children.Add(new InfoAbout(known ? Text(view, "description").Trim() : "").View);

        var tiles = new List<FrameworkElement>();
        if (announcement.Length > 0)
        {
            tiles.Add(announcement == _open?.Id
                ? new InfoTile(FluentIcons.Search, Strings.T("Search"), ShowFindBar).View
                : new InfoTile(FluentIcons.Megaphone, Strings.T("Announcements"), () =>
                {
                    HideDetails();
                    SwitchCommunityChat(announcement, Strings.T("Announcements"));
                }).View);
        }
        // All of them, those we could join too, are on the community's page.
        void AllGroups()
        {
            HideDetails();
            ShowCommunityFromChat(community);
        }
        tiles.Add(new InfoTile(FluentIcons.People, Strings.T("Groups"), AllGroups).View);
        if (CanAddGroups(community))
        {
            InfoTile add = null!;
            add = new InfoTile(FluentIcons.PeopleAdd, Strings.T("Add group"), () => _ = AddCommunityGroupAsync(community, add.View));
            tiles.Add(add.View);
        }
        if (news is not null)
        {
            tiles.Add(MuteTile(news, _muteWatch));
        }
        Grid row = InfoPieces.Tiles(tiles);
        row.Margin = new Thickness(0, 16, 0, 0);
        top.Children.Add(row);
        _detailsBody.Children.Add(top);

        AddOurGroups(community, groups, AllGroups);
        if (announcement.Length > 0)
        {
            _detailsBody.Children.Add(MediaCard(announcement, Strings.T("Announcements")));
        }
        _communityMembers = CommunityMembersCard(community, name, ItsOwn("members"), admin);
        _detailsBody.Children.Add(_communityMembers);

        Border settings = InfoPieces.Card(new Thickness(4, 5, 4, 5));
        var rows = (StackPanel)settings.Child;
        if (announcement.Length > 0)
        {
            rows.Children.Add(InfoPieces.Setting(FluentIcons.Bell, Strings.T("Announcement notifications"),
                _settings.SilentChats.Contains(announcement) ? Strings.T("Silent") : "", () => ShowNotificationsPage(announcement, news?.Muted ?? false), out _));
            rows.Children.Add(InfoPieces.Setting(FluentIcons.Star, Strings.T("Starred announcements"), CountText(StarredOf(announcement)),
                () => ShowStarredPane(announcement, news?.Name ?? name), out _infoStarred));
            _infoStarredOf = announcement;
        }
        // In a community, members don't see each other's numbers.
        rows.Children.Add(InfoPieces.Fact(FluentIcons.PhoneLock, Strings.T("Your phone number"), Strings.T("Hidden from members"),
            Strings.T("This chat has added privacy for your phone number.")));
        _detailsBody.Children.Add(settings);
        _detailsBody.Children.Add(InfoPieces.Card(new Thickness(4, 5, 4, 5),
            InfoPieces.Deed(FluentIcons.Exit, Strings.T("Exit community"), true, () => _ = ExitCommunityAsync(community))));
        // As WhatsApp's last words there: announcements end only with the community.
        _detailsBody.Children.Add(InfoFoot(Strings.T("Messages are end-to-end encrypted. No one outside this chat, not even WhatsApp, can read them."),
            (Strings.T("If you don't want to get announcements, you need to exit the community."), "")));
    }

    /// <summary>"View members": straight to them, under the header, once they
    /// are there.</summary>
    private void DownToMembers()
    {
        if (_communityInfoToMembers && _communityMembers is { } members && _communityInfoFor is string community && _communityViews.ContainsKey(community))
        {
            _communityInfoToMembers = false;
            _detailsBody.UpdateLayout();
            ScrollInfoTo(Math.Max(0, members.ActualOffset.Y - InfoTop));
        }
    }

    /// <summary>The first few of our groups in it, those talked in last
    /// first, and a row to the page with the rest.</summary>
    private void AddOurGroups(string community, List<JsonElement> all, Action open)
    {
        List<(string Id, string Name)> ours = OurCommunityGroups(community);
        if (ours.Count == 0)
        {
            return;
        }
        Border card = InfoPieces.Card(new Thickness(4, 0, 4, 6), InfoPieces.Head(Strings.T("Your groups")));
        var rows = (StackPanel)card.Child;
        foreach ((string id, string name) in ours.Take(GroupsShown))
        {
            JsonElement group = all.FirstOrDefault(candidate => Text(candidate, "id") == id);
            int members = group.ValueKind == JsonValueKind.Object && group.TryGetProperty("members", out JsonElement count) && count.TryGetInt32(out int many) ? many : 0;
            rows.Children.Add(GroupRow(id, name, members > 0 ? Strings.F($"{members} members") : ""));
        }
        var rest = ours.Skip(GroupsShown).ToList();
        // Those of others are counted too: they are where this row goes.
        int more = Math.Max(all.Count(group => !Flag(group, "announcement")) - Math.Min(ours.Count, GroupsShown), rest.Count);
        if (more > 0)
        {
            List<(string Id, string Name)> faces = rest.Concat(all
                    .Where(group => !Flag(group, "announcement") && !Flag(group, "joined") && ours.All(our => our.Id != Text(group, "id")))
                    .Select(group => (Text(group, "id"), Text(group, "name"))))
                .Take(3).ToList();
            rows.Children.Add(InfoPieces.More(
                faces.Select(group => (FrameworkElement)InfoPicture(group.Id, group.Name, true, 24)).ToList(),
                more == 1 ? Strings.T("1 more group") : Strings.F($"{more} more groups"), open));
        }
        _detailsBody.Children.Add(card);
    }

    /// <summary>Its admins; for them, all of its members, a search of those,
    /// and a way to add more.</summary>
    private FrameworkElement CommunityMembersCard(string community, string name, List<JsonElement> members, bool admin)
    {
        List<JsonElement> listed = admin ? members : members.Where(member => Text(member, "role") is "owner" or "admin").ToList();
        var rows = new StackPanel();
        void Fill(string wanted)
        {
            rows.Children.Clear();
            foreach (JsonElement member in listed)
            {
                string memberName = Flag(member, "me") ? Strings.T("You") : Text(member, "name");
                if (wanted.Length == 0 || memberName.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)
                    || Text(member, "detail").Contains(wanted, StringComparison.Ordinal))
                {
                    rows.Children.Add(CommunityMemberRow(member, memberName));
                }
            }
            if (rows.Children.Count == 0)
            {
                TextBlock none = InfoPieces.Words(members.Count == 0 ? Strings.T("Loading…") : Strings.T("No contacts found"), 12.5, second: true);
                none.Margin = new Thickness(10, 0, 10, 8);
                rows.Children.Add(none);
            }
        }
        var tools = new List<UIElement>();
        PeopleSearch? search = null;
        if (listed.Count > MembersShown)
        {
            _peopleSearch = search = new PeopleSearch(Fill);
            tools.Add(search.Tool);
        }
        if (admin)
        {
            tools.Add(InfoPieces.Tool(FluentIcons.PersonAdd, Strings.T("Add"), Strings.T("Add member"), () => ShowInvitePage(community, name, community: true)));
        }
        Border card = InfoPieces.Card(new Thickness(4, 0, 4, 6), InfoPieces.Head(admin ? Strings.T("Community members") : Strings.T("Admins"), tools.ToArray()));
        var inside = (StackPanel)card.Child;
        if (search is not null)
        {
            inside.Children.Add(search.Box);
        }
        inside.Children.Add(rows);
        Fill("");
        return card;
    }

    /// <summary>One of the community's members: their picture and name, their
    /// number or username under it, and their role on the right.</summary>
    private FrameworkElement CommunityMemberRow(JsonElement member, string name)
    {
        string id = Text(member, "id");
        bool me = Flag(member, "me");
        string detail = me ? "" : Text(member, "detail");
        detail = detail.StartsWith('+') ? Phone.Format(detail) : detail;
        string shown = me || Flag(member, "saved") || name.Length == 0 || name.StartsWith('+') ? Phone.Name(name) : "~" + name;
        if (shown.Length == 0)
        {
            (shown, detail) = (detail, "");
        }
        FrameworkElement? role = Text(member, "role") switch
        {
            "owner" => InfoPieces.Tag(Strings.T("Owner")),
            "admin" => InfoPieces.Tag(Strings.T("Admin")),
            _ => null,
        };
        TextBlock? line = detail.Length > 0 && detail != shown ? InfoPieces.Words(detail, 12.5, second: true) : null;
        string person = me ? _me : id;
        Button row = InfoPieces.Row(
            InfoPieces.Person(InfoPicture(person, Text(member, "name"), false, InfoPieces.Face), InfoPieces.Words(shown, 14), line, role), InfoPieces.PersonHeight, () =>
            {
                if (person.Length > 0)
                {
                    ChatItem info = _allChats.FirstOrDefault(chat => chat.Id == person) ?? new ChatItem { Id = person, Name = Text(member, "name"), Kind = "person" };
                    InfoOnTo(() => ShowDetails(info, true));
                }
            });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, shown);
        return row;
    }

    /// <summary>The Communities section, on the community's page.</summary>
    private void ShowCommunityFromChat(string community)
    {
        if (_listMode != "communities")
        {
            // Opened on it, not on the one looked at last and then on it.
            _communityOpen = community;
        }
        Select("communities");
        OpenCommunityPage(community);
    }

    // --- the header's switcher ------------------------------------------------------------

    private Button _communitySwitch = null!;
    private TextBlock _communitySwitchName = null!;
    private RotateTransform _communitySwitchTurn = null!;
    private Grid _headerTile = null!;

    /// <summary>A community's name under the name of its chat: a click lists
    /// its other chats, to go from one to another.</summary>
    private Button BuildCommunitySwitch()
    {
        _communitySwitchName = InfoPieces.Words("", 12.5, second: true);
        FrameworkElement chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 10, Res<Brush>("TextFillColorSecondaryBrush"));
        chevron.RenderTransform = _communitySwitchTurn = new RotateTransform();
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        _communitySwitch = InfoPieces.Quiet(InfoPieces.TwoEnds(5, _communitySwitchName, chevron), 20, Strings.T("The community's other chats"), ShowCommunitySwitcher);
        _communitySwitch.Padding = new Thickness(6, 0, 6, 0);
        // Its words under the name's, the ground it has when pointed at round them.
        _communitySwitch.Margin = new Thickness(-6, 0, 0, 0);
        _communitySwitch.HorizontalAlignment = HorizontalAlignment.Left;
        _communitySwitch.Visibility = Visibility.Collapsed;
        return _communitySwitch;
    }

    /// <summary>The community's chats, right under its name: its page over
    /// them, then its announcements and our groups, the open one lit.</summary>
    private void ShowCommunitySwitcher()
    {
        if (_open is not { } open || CommunityOf(open.Id) is not { Length: > 0 } community)
        {
            return;
        }
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = PanelSurface(10, 6),
        };
        void Then(Action act)
        {
            flyout.Hide();
            act();
        }
        var named = new StackPanel
        {
            Children = { InfoPieces.Words(CommunityName(community), 14, strong: true), InfoPieces.Words(Strings.T("Community page"), 12, second: true) },
        };
        Grid page = InfoPieces.Columns(11, (TileAvatar(community, 34, square: true), false), (named, true),
            (FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, Res<Brush>("TextFillColorSecondaryBrush")), false));
        Button home = InfoPieces.Row(page, 50, () => Then(() => ShowCommunityFromChat(community)));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(home, $"{CommunityName(community)}, {Strings.T("Community page")}");

        var chats = new StackPanel();
        void Add(string id, string name, FrameworkElement picture)
        {
            ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
            bool unread = chat is { IsNew: true };
            TextBlock time = InfoPieces.Words(chat?.Time ?? "", 11.5, second: true);
            if (unread)
            {
                time.Foreground = chat!.TimeBrush;
            }
            var row = new PickRow(id, name, InfoPieces.Columns(11, (picture, false), (InfoPieces.Words(name, 14, strong: unread), true), (time, false), (ChatMarks(chat), false)),
                44, () => Then(() => SwitchCommunityChat(id, name)));
            row.Pick(id == open.Id, still: true);
            chats.Children.Add(row.View);
        }
        if (AnnouncementOf(community) is { Length: > 0 } announcement)
        {
            Add(announcement, Strings.T("Announcements"), AnnouncementTile(community, 28));
        }
        foreach ((string group, string name) in OurCommunityGroups(community))
        {
            Add(group, name, TileAvatar(group, 28, square: false));
        }
        flyout.Content = new StackPanel
        {
            Width = 308,
            Children =
            {
                home,
                new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6), Background = Res<Brush>("DividerStrokeColorDefaultBrush") },
                new ScrollViewer
                {
                    Content = chats,
                    MaxHeight = 312,
                    HorizontalScrollMode = ScrollMode.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                },
            },
        };
        Motion.Turn(_communitySwitchTurn, 180);
        flyout.Closed += (_, _) => Motion.Turn(_communitySwitchTurn, 0);
        flyout.ShowAt(_communitySwitch);
    }

    /// <summary>Another of the community's chats, in the list the open one
    /// is in.</summary>
    private void SwitchCommunityChat(string id, string name)
    {
        if (_listMode == "communities")
        {
            OpenCommunityChat(id, name);
        }
        else if (_open?.Id != id)
        {
            OpenChatById(id, name);
        }
    }

    // --- a community chat ----------------------------------------------------------------

    private Border? _readOnlyBar;
    private Border? _descriptionBanner;
    private TextBlock? _descriptionText;
    private string? _descriptionFor;

    /// <summary>The message box, or (in a community's announcements, for
    /// those not running it) WhatsApp's note that only its admins write there.</summary>
    private Visibility ComposerVisibilityFor(ChatItem? chat)
    {
        if (chat is null)
        {
            return Visibility.Collapsed;
        }
        return ReadOnlyAnnouncements(chat) ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool ReadOnlyAnnouncements(ChatItem chat)
    {
        if (!IsAnnouncement(chat.Id))
        {
            return false;
        }
        return !CommunityAdmin(CommunityOf(chat.Id));
    }

    /// <summary>The name over an open chat: a community's announcements are
    /// called that, with the community's own name under it.</summary>
    private string HeaderName(ChatItem chat) => IsAnnouncement(chat.Id) ? Strings.T("Announcements") : chat.Name;

    /// <summary>What a community's chat shows beyond any group's: which
    /// community it is of, to go to its other chats from; for its
    /// announcements, their icon, and only its admins writing; for its
    /// groups, their description over the messages until dismissed.</summary>
    private void ApplyCommunityChat(ChatItem chat)
    {
        if (!ReferenceEquals(_open, chat))
        {
            return;
        }
        string community = CommunityOf(chat.Id);
        bool inCommunity = community.Length > 0;
        bool announcement = inCommunity && IsAnnouncement(chat.Id);
        // Not while the header says who types there.
        _communitySwitch.Visibility = inCommunity && _headerTyping.Visibility == Visibility.Collapsed ? Visibility.Visible : Visibility.Collapsed;
        if (inCommunity)
        {
            string name = CommunityName(community);
            _communitySwitchName.Text = name.Length > 0 ? name : Strings.T("Community");
            // In the place of the line under the name.
            ResetHeaderSubtitleMotion();
            _headerSubtitle.Text = "";
        }
        ChatTitle.Text = HeaderName(chat);
        if (announcement)
        {
            if (!Equals(_headerTile.Tag, community))
            {
                _headerTile.Children.Clear();
                _headerTile.Children.Add(AnnouncementTile(community, 44));
                _headerTile.Tag = community;
            }
            _headerTile.Visibility = Visibility.Visible;
            _headerPicture.Visibility = Visibility.Collapsed;
        }
        else
        {
            _headerTile.Visibility = Visibility.Collapsed;
            _headerPicture.Visibility = Visibility.Visible;
        }
        // Only its admins write in its announcements.
        bool readOnly = announcement && !CommunityAdmin(community);
        if (!_selecting)
        {
            ComposerArea.Visibility = ComposerVisibilityFor(chat);
        }
        if (readOnly)
        {
            EnsureReadOnlyBar();
        }
        if (_readOnlyBar is not null)
        {
            _readOnlyBar.Visibility = readOnly && !_selecting ? Visibility.Visible : Visibility.Collapsed;
        }
        if (inCommunity && !_communityViews.ContainsKey(community) && _communityAskedFor.Add(community))
        {
            Engine.GetCommunity(community);
        }
        // A group's description, over its messages.
        if (_descriptionFor != chat.Id)
        {
            HideDescriptionBanner();
            if (inCommunity && !announcement && !_settings.DismissedDescriptions.Contains(chat.Id))
            {
                _descriptionFor = chat.Id;
                if (_descriptions.TryGetValue(chat.Id, out string? known))
                {
                    ShowDescription(known);
                }
                else if (_detailsCache.TryGetValue(chat.Id, out JsonDocument? cached))
                {
                    DescriptionFrom(cached.RootElement);
                }
                else if (_descriptionAsked.Add(chat.Id))
                {
                    // Its info (kept, then the server's), once a session.
                    Engine.GetChatDetails(chat.Id);
                }
            }
        }
    }

    private readonly HashSet<string> _communityAskedFor = new();
    private readonly HashSet<string> _descriptionAsked = new();
    /// <summary>Community groups' descriptions, as their info last said.</summary>
    private readonly Dictionary<string, string> _descriptions = new();

    /// <summary>"Only community admins can send messages", the admins in green.</summary>
    private void EnsureReadOnlyBar()
    {
        if (_readOnlyBar is not null)
        {
            return;
        }
        var text = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        text.Inlines.Add(new Run { Text = Strings.T("Only ") });
        var admins = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush") };
        admins.Inlines.Add(new Run { Text = Strings.T("community admins"), FontWeight = FontWeights.SemiBold });
        admins.Click += (_, _) =>
        {
            if (_open is not null && CommunityOf(_open.Id) is { Length: > 0 } community)
            {
                ShowCommunityInfo(community, toMembers: true);
            }
        };
        text.Inlines.Add(admins);
        text.Inlines.Add(new Run { Text = Strings.T(" can send messages") });
        _readOnlyBar = new Border
        {
            Padding = new Thickness(16, 18, 16, 20),
            Child = text,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_readOnlyBar, Grid.GetRow(ComposerArea));
        ConversationView.Children.Add(_readOnlyBar);
    }

    /// <summary>A community group's description, from its info (kept or come).</summary>
    private void DescriptionFrom(JsonElement details)
    {
        string chat = Text(details, "chat");
        string about = Text(details, "about").Trim();
        if (about.Length > 0 && CommunityOf(chat).Length > 0)
        {
            _descriptions[chat] = about;
        }
        if (chat != _descriptionFor || _open?.Id != chat || about.Length == 0)
        {
            return;
        }
        ShowDescription(about);
    }

    private void ShowDescription(string about)
    {
        EnsureDescriptionBanner();
        _descriptionText!.Text = about.Replace("\r", " ").Replace('\n', ' ');
        _descriptionBanner!.Visibility = Visibility.Visible;
    }

    /// <summary>WhatsApp's "Group description" bar: its first line, Read
    /// more (the group's info), and a cross that puts it away for good.</summary>
    private void EnsureDescriptionBanner()
    {
        if (_descriptionBanner is not null)
        {
            return;
        }
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(new TextBlock { Text = Strings.T("Group description"), FontWeight = FontWeights.SemiBold });
        var line = new Grid { ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _descriptionText = new TextBlock
        {
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            MaxWidth = 520,
        };
        line.Children.Add(_descriptionText);
        var more = new HyperlinkButton
        {
            Content = new TextBlock { Text = Strings.T("Read more"), FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        more.Click += (_, _) =>
        {
            if (_open is not null)
            {
                ShowDetails(_open);
            }
        };
        Grid.SetColumn(more, 1);
        line.Children.Add(more);
        texts.Children.Add(line);
        grid.Children.Add(texts);
        Button close = IconButton("", Strings.T("Close"), () =>
        {
            if (_descriptionFor is string chat)
            {
                _settings.DismissedDescriptions.Add(chat);
                _settings.Save();
            }
            HideDescriptionBanner();
        }, 12);
        Grid.SetColumn(close, 1);
        grid.Children.Add(close);
        _descriptionBanner = new Border
        {
            Padding = new Thickness(20, 8, 12, 10),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            Visibility = Visibility.Collapsed,
            Child = grid,
        };
        InsertConversationRow(_descriptionBanner, 1);
    }

    private void HideDescriptionBanner()
    {
        _descriptionFor = null;
        if (_descriptionBanner is not null)
        {
            _descriptionBanner.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>The announcements' menu, as WhatsApp's: Announcement info
    /// first, and Exit community last.</summary>
    private bool ShowAnnouncementMenu(ChatItem chat, FrameworkElement anchor)
    {
        string community = CommunityOf(chat.Id);
        if (community.Length == 0 || !IsAnnouncement(chat.Id))
        {
            return false;
        }
        var menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight);
        menu.Items.Add(MenuItem(Strings.T("Announcement info"), "", () => ShowCommunityInfo(community)));
        menu.Items.Add(MenuItem(Strings.T("Search"), "", ShowFindBar));
        menu.Items.Add(MenuItem(Strings.T("Select messages"), "", () => StartSelect(null)));
        menu.Items.Add(MuteMenu(chat));
        menu.Items.Add(ListMenu(chat));
        menu.Items.Add(MenuItem(Strings.T("Export chat"), "", () => Engine.ExportChat(chat.Id)));
        menu.Items.Add(IconItem(Strings.T("Close chat"), CircleX, () =>
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(ClearChatItem(chat));
        menu.Items.Add(MenuItem(Strings.T("Exit community"), "", () => _ = ExitCommunityAsync(community)));
        menu.ShowAt(anchor);
        return true;
    }
}
