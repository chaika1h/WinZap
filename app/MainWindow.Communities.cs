using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// The Communities section: on the left each community and under it, as a
/// tree that folds away, its announcements and the groups we are in, with a
/// box that finds either. A click on one of those opens its chat on the
/// right, as anywhere else; one on a community, its own page there
/// (MainWindow.CommunityPage.cs).
/// </summary>
public sealed partial class MainWindow
{
    private Grid _communityPane = null!;
    private TextBox _communitySearch = null!;
    private KeptRows _communityListRows = null!;
    private readonly Dictionary<string, CommunityBranch> _communityBranches = new();
    /// <summary>Those whose groups are all listed, not only the first few.</summary>
    private readonly HashSet<string> _communitiesWhole = new();
    /// <summary>The group joined last: until something is written in it, it
    /// is the first of its community's.</summary>
    private string? _groupJoined;
    /// <summary>One made here a moment ago, until it comes with our groups.</summary>
    private (string Id, string Name)? _communityMade;

    /// <summary>Each community's page and info as last sent (the "community" event).</summary>
    private readonly Dictionary<string, JsonElement> _communityViews = new();
    private bool _communitiesAsked;
    /// <summary>The groups we are in have come: that there is no community
    /// among them can be said.</summary>
    private bool _communitiesKnown;
    private DispatcherTimer? _communityRebuild;

    /// <summary>An icon on a ground: a rounded square (a community) or a circle.</summary>
    /// <param name="shape">One of FluentIcons.Filled.</param>
    private static Border IconTile(string shape, Brush ground, Brush ink, double size, bool square, double scale = 0.56) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(square ? size * 0.24 : size / 2),
        Background = ground,
        Child = FluentIcons.MakeFilled(shape, size * scale, ink),
    };

    /// <summary>A community's (a rounded square) or a group's picture when it
    /// has one, else its icon on its own colour (Faces.cs).</summary>
    private FrameworkElement TileAvatar(string id, double size, bool square)
    {
        Border tile = IconTile(square ? FluentIcons.Filled.Community : FluentIcons.Filled.People,
            Faces.Ground(id), Faces.Ink(id), size, square, square ? 0.58 : 0.56);
        var photo = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = tile.CornerRadius,
            Visibility = Visibility.Collapsed,
        };
        var holder = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        holder.Children.Add(tile);
        holder.Children.Add(photo);
        if (id.Length > 0)
        {
            bool building = true;
            WhenPicture(id, source =>
            {
                // Over the tile, which stays under it until the picture has
                // drawn (taken away at once, it left a blank moment); one
                // that comes later fades in rather than popping in.
                var brush = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill };
                photo.Background = brush;
                photo.Visibility = Visibility.Visible;
                // A file that can't be drawn leaves the icon where it is.
                bool broken = false;
                brush.ImageFailed += (_, _) => broken = true;
                void Drawn() => tile.Visibility = broken ? Visibility.Visible : Visibility.Collapsed;
                if (building)
                {
                    brush.ImageOpened += (_, _) => Drawn();
                    var late = DispatcherQueue.CreateTimer();
                    late.Interval = TimeSpan.FromMilliseconds(400);
                    late.IsRepeating = false;
                    late.Tick += (_, _) => Drawn();
                    late.Start();
                    return;
                }
                var fade = new Storyboard();
                fade.Children.Add(Motion.Tween(photo, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMid));
                fade.Completed += (_, _) =>
                {
                    fade.Stop();
                    Drawn();
                };
                fade.Begin();
            });
            building = false;
        }
        return holder;
    }

    /// <summary>A community's announcements: a megaphone on its colour.</summary>
    private static FrameworkElement AnnouncementTile(string community, double size) =>
        IconTile(FluentIcons.Filled.Megaphone, Faces.Ground(community), Faces.Ink(community), size, square: true, scale: 0.52);

    // --- pictures ------------------------------------------------------------------

    private readonly Dictionary<string, List<Action<ImageSource>>> _communityPictureWaits = new();
    private readonly HashSet<string> _communityPictureAsked = new();

    private ImageSource? KnownPicture(string id)
    {
        if (_pictureCache.TryGetValue(id, out ImageSource? cached))
        {
            return cached;
        }
        ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
        if (chat?.Avatar is ImageSource avatar)
        {
            return avatar;
        }
        string file = chat?.AvatarPath is { Length: > 0 } its ? its : _pictureFiles.GetValueOrDefault(id, "");
        // One written again since the app began: not what Windows has of the
        // file as it was before.
        ImageSource? read = Pictures.Load(file, 224, anew: PictureStamp(id) > 0);
        if (read is not null)
        {
            // Read once: each row that asked read it from the disk again,
            // blank until it had.
            CachePicture(id, read);
        }
        return read;
    }

    /// <summary>Calls <paramref name="set"/> with the picture, now if it is
    /// here, else once it comes (asked for once).</summary>
    private void WhenPicture(string id, Action<ImageSource> set)
    {
        if (KnownPicture(id) is ImageSource known)
        {
            set(known);
            return;
        }
        if (!_communityPictureWaits.TryGetValue(id, out List<Action<ImageSource>>? waiting))
        {
            _communityPictureWaits[id] = waiting = new List<Action<ImageSource>>();
        }
        waiting.Add(set);
        if (_communityPictureAsked.Add(id))
        {
            Engine.GetAvatar(id);
        }
    }

    /// <summary>Somebody's picture came, or that there is none.</summary>
    /// <param name="changed">It is another than was shown, or was taken away:
    /// the rows with it are made again.</param>
    private void CommunityPictureArrived(string id, string path, bool changed)
    {
        // Answered: whoever wants it when it is no longer kept decoded asks
        // again. (Asked for once only, a row made later had the icon for good.)
        _communityPictureAsked.Remove(id);
        _communityPictureWaits.Remove(id, out List<Action<ImageSource>>? waiting);
        if (path.Length > 0)
        {
            KeepPictureFile(id, path);
        }
        if (changed)
        {
            _pictureChanges[id] = PictureStamp(id) + 1;
            RebuildCommunitySoon();
            CallPictureChanged(id);
        }
        // With none, nobody waits for it (and is kept by that) any more.
        if (path.Length == 0 || waiting is null || KnownPicture(id) is not ImageSource source)
        {
            return;
        }
        foreach (Action<ImageSource> set in waiting)
        {
            set(source);
        }
    }

    // --- what is known of communities --------------------------------------------

    private static string Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Flag(JsonElement json, string name) =>
        json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    /// <summary>The communities we are in: (id, name), the one with the
    /// newest message first.</summary>
    private List<(string Id, string Name)> Communities()
    {
        List<(string Id, string Name)> all = _groups
            .Where(group => Flag(group, "is_community"))
            .Select(group => (Id: Text(group, "id"), Name: Text(group, "name")))
            .OrderByDescending(community => _groups
                .Where(group => Text(group, "community") == community.Id)
                .Select(group => _allChats.FirstOrDefault(chat => chat.Id == Text(group, "id"))?.LastTs ?? 0)
                .DefaultIfEmpty(0)
                .Max())
            .ToList();
        if (_communityMade is { } made)
        {
            all.Insert(0, made);
        }
        return all;
    }

    /// <summary>A community's name, from our groups or its kept page.</summary>
    private string CommunityName(string community)
    {
        string name = _groups.Where(group => Text(group, "id") == community).Select(group => Text(group, "name")).FirstOrDefault() ?? "";
        if (name.Length == 0 && _communityViews.TryGetValue(community, out JsonElement view))
        {
            name = Text(view, "name");
        }
        return name.Length == 0 && _communityMade is { } made && made.Id == community ? made.Name : name;
    }

    /// <summary>The community a group of ours belongs to, or "".</summary>
    private string CommunityOf(string chat) =>
        _groups.Where(group => Text(group, "id") == chat).Select(group => Text(group, "community")).FirstOrDefault() ?? "";

    /// <summary>Which community each group is in, ours or not (left, say), as
    /// the engine knows from the history and the communities' own lists.</summary>
    private readonly Dictionary<string, (string Community, string Name)> _communityLinks = new();

    /// <summary>The community a group is (or was) in, with its name, for
    /// showing it as WhatsApp does; ("", "") when none is known.</summary>
    private (string Community, string Name) CommunityLink(string chat)
    {
        string community = CommunityOf(chat);
        if (community.Length > 0)
        {
            string name = CommunityName(community);
            if (name.Length > 0)
            {
                return (community, name);
            }
        }
        return _communityLinks.TryGetValue(chat, out (string Community, string Name) link) ? link : ("", "");
    }

    /// <summary>Whether the chat is a community's announcements.</summary>
    private bool IsAnnouncement(string chat) =>
        _groups.Any(group => Text(group, "id") == chat && Flag(group, "announcement"));

    /// <summary>The community's announcements group, if we know it.</summary>
    private string AnnouncementOf(string community)
    {
        string id = _groups.Where(group => Text(group, "community") == community && Flag(group, "announcement"))
            .Select(group => Text(group, "id")).FirstOrDefault() ?? "";
        if (id.Length == 0 && _communityViews.TryGetValue(community, out JsonElement view))
        {
            id = Text(view, "announcement");
        }
        return id;
    }

    /// <summary>Our groups in the community (not its announcements), newest first.</summary>
    private List<(string Id, string Name)> OurCommunityGroups(string community) => _groups
        .Where(group => Text(group, "community") == community && !Flag(group, "announcement"))
        .Select(group => (Text(group, "id"), Text(group, "name")))
        .OrderByDescending(group => _allChats.FirstOrDefault(chat => chat.Id == group.Item1)?.LastTs is long last and > 0 ? last
            : group.Item1 == _groupJoined ? long.MaxValue : 0)
        .ToList();

    /// <summary>We own or run the community, as its info last said.</summary>
    private bool CommunityAdmin(string community) =>
        _communityViews.TryGetValue(community, out JsonElement view) && Flag(view, "admin");

    /// <summary>We can add groups to it: one of its admins, or any member
    /// where the community lets them.</summary>
    private bool CanAddGroups(string community) =>
        _communityViews.TryGetValue(community, out JsonElement view) && (Flag(view, "admin") || Flag(view, "member_groups"));

    /// <summary>"3 groups".</summary>
    private static string GroupsCount(int groups) => groups switch
    {
        0 => Strings.T("No groups yet"),
        1 => Strings.T("1 group"),
        _ => Strings.F($"{groups} groups"),
    };

    // --- the section ------------------------------------------------------------------

    /// <summary>Built once, beside the chat list it takes the place of.</summary>
    private void BuildCommunitiesPane()
    {
        Grid header = SectionHeader();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(SectionTitle(Strings.T("Communities")));
        Button add = SectionAdd(Strings.T("New community"), ShowNewCommunity);
        Grid.SetColumn(add, 1);
        header.Children.Add(add);

        _communitySearch = new TextBox { PlaceholderText = Strings.T("Search communities and groups") };
        AutomationProperties.SetName(_communitySearch, _communitySearch.PlaceholderText);
        _communitySearch.TextChanged += (_, _) => RebuildCommunityList();
        _communitySearch.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && _communitySearch.Text.Length > 0)
            {
                _communitySearch.Text = "";
                args.Handled = true;
            }
            else if (args.Key == Windows.System.VirtualKey.Enter && _communitySearch.Text.Trim().Length > 0)
            {
                OpenFoundCommunity();
                args.Handled = true;
            }
        };
        Border field = PanelSearch.Field(_communitySearch);
        field.Margin = new Thickness(16, 0, 16, 8);

        var rows = new StackPanel { Padding = new Thickness(0, 2, 0, 16) };
        _communityListRows = new KeptRows(rows);
        var scroll = new ScrollViewer
        {
            Content = rows,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(field, 1);
        Grid.SetRow(scroll, 2);
        _communityPane = new Grid
        {
            Visibility = Visibility.Collapsed,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { header, field, scroll },
        };
        Grid.SetColumn(_communityPane, Grid.GetColumn(ChatListPane));
        ChatView.Children.Add(_communityPane);

        BuildCommunitySide();
    }

    /// <summary>The section shown, or left for another; <paramref name="animate"/>
    /// when it takes the chat list's place (from another section, the whole
    /// page comes in already): it rises in as every section shown does.</summary>
    private void SetCommunitiesMode(bool on, bool animate = false)
    {
        ChatListPane.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _communityPane.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _communityPagePicked = false;
        if (on)
        {
            _communitySearch.Text = "";
            RebuildCommunityList();
        }
        UpdateCommunityEmpty(on);
        if (animate)
        {
            Motion.TakePlace(on ? _communityPane : ChatListPane);
        }
    }

    // --- events -----------------------------------------------------------------------

    /// <summary>The "communities" event: every group we are in, with its community.</summary>
    private void CommunitiesArrived(JsonElement json)
    {
        _groups = json.GetProperty("groups").EnumerateArray().ToList();
        _communitiesKnown = true;
        if (_communityMade is { } made && _groups.Any(group => Text(group, "id") == made.Id))
        {
            _communityMade = null;
        }
        _groupsJoining.RemoveWhere(id => CommunityOf(id).Length > 0);
        if (json.TryGetProperty("links", out JsonElement links))
        {
            _communityLinks.Clear();
            foreach (JsonElement link in links.EnumerateArray())
            {
                string name = Text(link, "name");
                // A name that is only the community's number says nothing.
                if (name.Length > 0 && !name.StartsWith('+') && !name.All(char.IsDigit))
                {
                    _communityLinks[Text(link, "chat")] = (Text(link, "community"), name);
                }
            }
        }
        MessageItem.AnnouncementChats = _groups
            .Where(group => Flag(group, "announcement"))
            .Select(group => Text(group, "id"))
            .ToHashSet();
        MessageItem.CommunityChats = _groups
            .Where(group => Text(group, "community").Length > 0)
            .Select(group => Text(group, "id"))
            .Concat(_communityLinks.Keys)
            .ToHashSet();
        RebuildCommunitySoon();
        if (_open is not null)
        {
            ApplyCommunityChat(_open);
        }
    }

    /// <summary>The chats are listed once, then the communities from them.</summary>
    private void AskCommunitiesOnce()
    {
        if (!_communitiesAsked)
        {
            _communitiesAsked = true;
            Engine.GetCommunities();
            // And the calls: their section has its list the first time it is
            // opened too, rather than getting it as it comes in.
            Engine.GetCalls();
        }
    }

    /// <summary>The "community" event: a community's page and info.</summary>
    private void CommunityArrived(JsonElement json)
    {
        JsonElement view = json.GetProperty("community");
        string id = Text(view, "community");
        _communityViews[id] = view;
        RebuildCommunitySoon();
        if (_communityOpen == id)
        {
            ShowCommunitySide(come: false);
        }
        CommunityInfoArrived(id);
        if (_open is not null && (CommunityOf(_open.Id) == id))
        {
            ApplyCommunityChat(_open);
        }
    }

    /// <summary>The list and the page again, a moment after a burst of
    /// changes (new messages, the groups listed again), not at each.</summary>
    private void RebuildCommunitySoon()
    {
        if (_listMode != "communities")
        {
            return;
        }
        if (_communityRebuild is null)
        {
            _communityRebuild = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _communityRebuild.Tick += (_, _) =>
            {
                _communityRebuild.Stop();
                if (_listMode == "communities")
                {
                    RebuildCommunityList();
                    ShowCommunitySide(come: false);
                }
            };
        }
        _communityRebuild.Stop();
        _communityRebuild.Start();
    }

    // --- the list ---------------------------------------------------------------------

    /// <summary>What shows on the right, as the list's rows are known by.</summary>
    private string CommunityShown() =>
        _open is { } open ? open.Id
        : _communityOpen is { } page && (!_narrow || _communityPagePicked) ? page
        : "";

    /// <summary>The row of what shows on the right is lit, the others not. A
    /// community's own stands for a chat open in it that isn't listed: it is
    /// folded away, or the chat is among "3 more groups".</summary>
    private void MarkCommunityRows()
    {
        string shown = CommunityShown();
        foreach ((string id, CommunityBranch branch) in _communityBranches)
        {
            bool listed = false;
            foreach (FrameworkElement made in branch.Kids.Made)
            {
                if (PickRow.Of(made) is { } row)
                {
                    row.Pick(row.Key == shown);
                    listed |= branch.IsOpen && row.Key == shown;
                }
            }
            branch.Row.Pick(shown == id || (!listed && _open is not null && CommunityOf(shown) == id));
        }
    }

    /// <summary>The communities and the newest of their chats, as they are
    /// now: only the rows that changed are made again.</summary>
    private void RebuildCommunityList()
    {
        string wanted = _communitySearch.Text.Trim();
        bool Fits(string name) => name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase);
        List<(string Id, string Name)> all = Communities();
        var rows = new List<ListRow>();
        foreach ((string id, string name) in all)
        {
            List<(string Id, string Name)> groups = OurCommunityGroups(id);
            // One found by its name has all of its own under it.
            bool itself = Fits(name);
            List<(string Id, string Name)> shown = itself ? groups : groups.Where(group => Fits(group.Name)).ToList();
            if (!itself && shown.Count == 0)
            {
                continue;
            }
            CommunityBranch branch = FillBranch(id, name, groups, shown, announcements: itself, searching: wanted.Length > 0);
            rows.Add(new ListRow(id, "", () => branch.View));
        }
        foreach (string gone in _communityBranches.Keys.Where(id => all.All(community => community.Id != id)).ToList())
        {
            _communityBranches.Remove(gone);
        }
        if (rows.Count == 0 && _communitiesKnown)
        {
            rows.Add(all.Count == 0
                ? NothingThere("none", Strings.T("You have no communities yet"), Strings.T("One shows here too once you join a group of it."))
                : NothingThere("not found", "", Strings.T("No community or group by that name")));
        }
        _communityListRows.Show(rows);
        MarkCommunityRows();
    }

    private static ListRow NothingThere(string key, string title, string line) => new(key, "", () =>
    {
        var words = new StackPanel { Spacing = 6, Margin = new Thickness(32, 88, 32, 0) };
        foreach (TextBlock text in new[] { InfoPieces.Words(title, 14.5, strong: true), InfoPieces.Words(line, 13, second: true) })
        {
            text.TextWrapping = TextWrapping.Wrap;
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            if (text.Text.Length > 0)
            {
                words.Children.Add(text);
            }
        }
        return words;
    });

    /// <summary>A community's part of the list as it is now.</summary>
    /// <param name="groups">All of ours in it.</param>
    /// <param name="shown">Those of them to list.</param>
    private CommunityBranch FillBranch(string id, string name, List<(string Id, string Name)> groups, List<(string Id, string Name)> shown,
        bool announcements, bool searching)
    {
        const int few = 3;
        bool made = !_communityBranches.TryGetValue(id, out CommunityBranch? branch);
        if (branch is null)
        {
            _communityBranches[id] = branch = new CommunityBranch(id, () => OpenCommunityPage(id), () => FlipCommunity(id));
        }
        string news = AnnouncementOf(id);
        bool open = searching || !_settings.FoldedCommunities.Contains(id);
        List<ChatItem> unread = open ? new() : groups.Select(group => group.Id).Append(news)
            .Select(chat => _allChats.FirstOrDefault(candidate => candidate.Id == chat))
            .OfType<ChatItem>().Where(chat => chat.IsNew).ToList();
        branch.Say(name, GroupsCount(groups.Count), unread, flips: !searching);
        branch.Picture(PictureStamp(id), () => TileAvatar(id, 40, square: true));

        bool whole = searching || shown.Count <= few + 1 || _communitiesWhole.Contains(id);
        var kids = new List<ListRow>();
        if (announcements && news.Length > 0)
        {
            kids.Add(CommunityChatRow(news, Strings.T("Announcements"), () => AnnouncementTile(id, CommunityBranch.KidFace)));
        }
        kids.AddRange(shown.Take(whole ? int.MaxValue : few)
            .Select(group => CommunityChatRow(group.Id, group.Name, () => TileAvatar(group.Id, CommunityBranch.KidFace, square: false))));
        int rest = whole ? 0 : shown.Count - few;
        branch.Lines(kids.Count, more: rest > 0);
        if (rest > 0)
        {
            kids.Add(new ListRow("more", $"{rest}", () => CommunityBranch.More(rest, () => WholeCommunity(id))));
        }
        // The group just joined comes in where it is; what else changed is
        // only as it is now.
        bool joined = _groupJoined is not null && !made && kids.Any(kid => kid.Key == _groupJoined) && branch.Kids.Made.All(kid => PickRow.Of(kid)?.Key != _groupJoined);
        if (joined && branch.Kids.Made.FirstOrDefault() is { } first)
        {
            Motion.Reflow(first, () => branch.Kids.Show(kids), () => branch.Kids.Made.Where(kid => PickRow.Of(kid)?.Key == _groupJoined).ToList());
        }
        else
        {
            branch.Kids.Show(kids);
        }
        branch.Open(open && kids.Count > 0, atOnce: made || searching);
        return branch;
    }

    /// <summary>All of its groups in the place of "3 more groups".</summary>
    private void WholeCommunity(string id)
    {
        if (!_communitiesWhole.Add(id) || !_communityBranches.TryGetValue(id, out CommunityBranch? branch) || branch.Kids.Made.FirstOrDefault() is not { } first)
        {
            return;
        }
        var were = branch.Kids.Made.ToHashSet();
        Motion.Reflow(first, RebuildCommunityList, () => branch.Kids.Made.Where(kid => !were.Contains(kid)).ToList());
    }

    /// <summary>Folded away, or out again; it stays so from one start to the next.</summary>
    private void FlipCommunity(string id)
    {
        if (!_settings.FoldedCommunities.Remove(id))
        {
            _settings.FoldedCommunities.Add(id);
        }
        _settings.Save();
        RebuildCommunityList();
    }

    /// <summary>Enter in the search box: the first chat found, or the
    /// community when it is the one found.</summary>
    private void OpenFoundCommunity()
    {
        string wanted = _communitySearch.Text.Trim();
        foreach ((string id, string name) in Communities())
        {
            if (name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
            {
                OpenCommunityPage(id);
                return;
            }
            (string group, string called) = OurCommunityGroups(id).FirstOrDefault(one => one.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase));
            if (group is not null)
            {
                OpenCommunityChat(group, called);
                return;
            }
        }
    }

    /// <summary>A chat of a community's: its newest message under its name,
    /// its time and how many weren't read at the end.</summary>
    private ListRow CommunityChatRow(string id, string name, Func<FrameworkElement> picture)
    {
        ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
        string look = string.Join('\n', name, PictureStamp(id), chat?.Time, chat?.Unread, chat?.MarkedUnread, chat?.Typing, chat?.LastTickText,
            chat?.LastStatus, chat?.LastWriterText, chat?.LastGlyph, chat?.LastText, chat?.Muted, chat?.Mentioned);
        return new ListRow(id, look, () =>
        {
            bool unread = chat is { IsNew: true };
            TextBlock time = InfoPieces.Words(chat?.Time ?? "", 11.5, second: true);
            if (unread)
            {
                time.Foreground = chat!.TimeBrush;
            }
            TextBlock line = InfoPieces.Words("", 12.5, second: true);
            if (chat is { Typing.Length: > 0 })
            {
                line.Text = chat.Typing;
                line.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
            }
            else if (chat is { LastTs: > 0 })
            {
                SayLast(line, chat, writer: true);
            }
            else if (id == _groupJoined)
            {
                line.Text = Strings.T("You joined the group");
            }
            Grid under = InfoPieces.TwoEnds(8, line, ChatMarks(chat));
            under.Height = 18;
            var words = new StackPanel { Children = { InfoPieces.TwoEnds(8, InfoPieces.Words(name, 14, strong: unread), time), under } };
            var row = new PickRow(id, name, InfoPieces.Columns(11, (picture(), false), (words, true)), CommunityBranch.KidHeight, () => OpenCommunityChat(id, name));
            row.View.Margin = new Thickness(CommunityBranch.KidLeft, 0, 8, 0);
            row.Pick(CommunityShown() == id, still: true);
            row.View.ContextRequested += (_, args) => CommunityChatMenu(id, row.View, args);
            return row.View;
        }, name: name);
    }

    /// <summary>A right-click on one of them: the menu it has in Chats.</summary>
    private void CommunityChatMenu(string id, FrameworkElement row, ContextRequestedEventArgs args)
    {
        if (_allChats.FirstOrDefault(chat => chat.Id == id) is not { } chat)
        {
            return;
        }
        args.Handled = true;
        MenuFlyout menu = ChatListMenu(chat);
        if (args.TryGetPosition(row, out Windows.Foundation.Point point))
        {
            menu.ShowAt(row, point);
        }
        else
        {
            menu.ShowAt(row);
        }
    }

    /// <summary>A chat's newest message in a line: our ticks, its writer, its
    /// kind's icon and its words.</summary>
    private static void SayLast(TextBlock line, ChatItem chat, bool writer)
    {
        FontFamily? icons = Res<FontFamily>("WinZapIcons");
        void Add(string text, Brush? ink = null, bool icon = false)
        {
            if (text.Length == 0)
            {
                return;
            }
            var run = new Microsoft.UI.Xaml.Documents.Run { Text = text };
            if (icon)
            {
                run.FontFamily = icons;
            }
            if (ink is not null)
            {
                run.Foreground = ink;
            }
            line.Inlines.Add(run);
        }
        if (writer)
        {
            Add(chat.LastTickText, chat.LastTickBrush, icon: true);
            Add(chat.LastWriterText);
        }
        Add(chat.LastGlyph, icon: true);
        Add(chat.LastText);
    }

    /// <summary>What a chat is marked with at the end of its line: muted,
    /// mentioning us, and how many weren't read.</summary>
    private static StackPanel ChatMarks(ChatItem? chat)
    {
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (chat is { Muted: true })
        {
            marks.Children.Add(new FontIcon
            {
                Glyph = KindGlyphs.Muted,
                FontFamily = Res<FontFamily>("WinZapIcons"),
                FontSize = 13,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        if (chat is { Mentioned: true, Unread: > 0 })
        {
            marks.Children.Add(new InfoBadge
            {
                Background = chat.BadgeFill,
                IconSource = new FontIconSource
                {
                    Glyph = "@",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                },
            });
        }
        if (chat is { IsNew: true })
        {
            marks.Children.Add(new InfoBadge { Value = chat.BadgeValue, Background = chat.BadgeFill, VerticalAlignment = VerticalAlignment.Center });
        }
        return marks;
    }

    /// <summary>A community in the list: its own row, and what is under it,
    /// tied to it by the lines of a tree, in a fold.</summary>
    private sealed class CommunityBranch
    {
        /// <summary>A chat's row, how far in it is, and its picture.</summary>
        public const double KidHeight = 50, KidLeft = 50, KidFace = 34;
        private const double MoreHeight = 36;
        /// <summary>Under the middle of the community's picture.</summary>
        private const double Trunk = 38;

        private readonly TextBlock _name = InfoPieces.Words("", 15, strong: true);
        private readonly TextBlock _sum = InfoPieces.Words("", 12.5, second: true);
        private readonly InfoBadge _badge = new() { Visibility = Visibility.Collapsed };
        private readonly Grid _face = new();
        private readonly Button _flip;
        private readonly Button _button;
        private readonly RotateTransform _turn = new() { Angle = -90 };
        private readonly Fold _fold;
        private readonly Path _lines = new()
        {
            Stroke = Theme.Brush("TextFillColorDisabledBrush"),
            StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        private int _pictured = -1;
        private (int, bool) _drawn;

        public CommunityBranch(string id, Action open, Action flip)
        {
            Grid content = InfoPieces.Columns(12, (_face, false), (new StackPanel { Children = { _name, _sum } }, true), (_badge, false));
            content.Padding = new Thickness(10, 0, 44, 0);
            Row = new PickRow(id, "", content, 56, open);
            _button = Row.View.Children.OfType<Button>().First();
            Row.View.Margin = new Thickness(8, 0, 8, 0);
            FrameworkElement chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14, Theme.Brush("TextFillColorSecondaryBrush"));
            chevron.RenderTransform = _turn;
            chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            _flip = InfoPieces.Quiet(chevron, 30, null, flip);
            _flip.Width = 30;
            _flip.HorizontalAlignment = HorizontalAlignment.Right;
            _flip.Margin = new Thickness(0, 0, 8, 0);
            Row.View.Children.Add(_flip);
            var kids = new StackPanel();
            Kids = new KeptRows(kids);
            _fold = new Fold(new Grid { Children = { _lines, kids } });
            View = new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { Row.View, _fold.Room } };
            Named(open: false);
        }

        public StackPanel View { get; }

        public PickRow Row { get; }

        public KeptRows Kids { get; }

        public bool IsOpen => _fold.IsOpen;

        /// <param name="unread">Its chats with something new, while they are
        /// folded away.</param>
        /// <param name="flips">It can be folded away: not while it is searched in.</param>
        public void Say(string name, string sum, List<ChatItem> unread, bool flips)
        {
            _name.Text = name;
            _sum.Text = sum;
            AutomationProperties.SetName(_button, name);
            if (unread.Count > 0)
            {
                // A dot, when all that is new is what was marked unread by
                // hand; grey, when all of it is in muted chats.
                int many = unread.Sum(chat => chat.Unread);
                _badge.Value = many > 0 ? many : -1;
                _badge.Background = (unread.Find(chat => !chat.Muted) ?? unread[0]).BadgeFill;
            }
            _badge.Visibility = unread.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _flip.Visibility = flips ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <param name="stamp">Which picture it is: made again only for another.</param>
        public void Picture(int stamp, Func<FrameworkElement> make)
        {
            if (_pictured != stamp)
            {
                _pictured = stamp;
                _face.Children.Clear();
                _face.Children.Add(make());
            }
        }

        public void Open(bool open, bool atOnce)
        {
            if (open != _fold.IsOpen)
            {
                if (atOnce)
                {
                    _turn.Angle = open ? 0 : -90;
                }
                else
                {
                    Motion.Turn(_turn, open ? 0 : -90);
                }
                Named(open);
            }
            if (open)
            {
                _fold.Open(atOnce);
            }
            else
            {
                _fold.Close(atOnce);
            }
        }

        private void Named(bool open)
        {
            string does = open ? Strings.T("Hide its groups") : Strings.T("Show its groups");
            ToolTipService.SetToolTip(_flip, does);
            AutomationProperties.SetName(_flip, does);
        }

        /// <summary>Down from the community's picture, and to each of its
        /// rows round a corner. All one line, so that nothing of it is drawn
        /// twice where they meet.</summary>
        public void Lines(int kids, bool more)
        {
            if (_drawn == (kids, more))
            {
                return;
            }
            _drawn = (kids, more);
            const double radius = 9;
            var lines = new PathGeometry();
            void Draw(double fromY, params PathSegment[] segments)
            {
                var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(Trunk, fromY), IsClosed = false, IsFilled = false };
                foreach (PathSegment segment in segments)
                {
                    figure.Segments.Add(segment);
                }
                lines.Figures.Add(figure);
            }
            var middles = Enumerable.Range(0, kids).Select(kid => (kid * KidHeight) + (KidHeight / 2)).ToList();
            if (more)
            {
                middles.Add((kids * KidHeight) + (MoreHeight / 2));
            }
            foreach (double middle in middles)
            {
                Draw(middle - radius,
                    new ArcSegment
                    {
                        Point = new Windows.Foundation.Point(Trunk + radius, middle),
                        Size = new Windows.Foundation.Size(radius, radius),
                        SweepDirection = SweepDirection.Counterclockwise,
                    },
                    new LineSegment { Point = new Windows.Foundation.Point(KidLeft, middle) });
            }
            if (middles.Count > 0)
            {
                Draw(0, new LineSegment { Point = new Windows.Foundation.Point(Trunk, middles[^1] - radius) });
            }
            _lines.Data = lines;
        }

        /// <summary>"3 more groups", in the accent.</summary>
        public static FrameworkElement More(int rest, Action click)
        {
            TextBlock words = InfoPieces.Words(rest == 1 ? Strings.T("1 more group") : Strings.F($"{rest} more groups"), 13);
            words.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
            Button more = InfoPieces.Quiet(words, 30, null, click);
            more.Padding = new Thickness(10, 0, 10, 0);
            more.Margin = new Thickness(KidLeft, 3, 8, 3);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            return more;
        }
    }

    /// <summary>How many times somebody's picture became another since the
    /// app began: a row that shows it is another one then.</summary>
    private readonly Dictionary<string, int> _pictureChanges = new();

    private int PictureStamp(string id) => _pictureChanges.GetValueOrDefault(id);

    /// <summary>Opens one of a community's chats on the right, the pane
    /// staying as it is.</summary>
    private void OpenCommunityChat(string id, string name)
    {
        ChatItem chat = _allChats.FirstOrDefault(candidate => candidate.Id == id) ?? new ChatItem
        {
            Id = id,
            Name = name,
            IsGroup = true,
            Kind = "group",
        };
        if (_open?.Id == id)
        {
            return;
        }
        _communityPagePicked = false;
        ChatList.SelectedItem = null;
        OpenConversation(chat);
        MarkCommunityRows();
    }

    // --- Add group, Exit community ------------------------------------------------------

    /// <summary>Add group: for its admins, a new group or groups they run;
    /// for members (where the community lets them), a new group.</summary>
    private async Task AddCommunityGroupAsync(string community, FrameworkElement anchor)
    {
        if (!CanAddGroups(community))
        {
            Toast(Strings.T("Only community admins can add groups"), ToastKind.Info);
            return;
        }
        if (!CommunityAdmin(community))
        {
            await CreateCommunityGroupAsync(community);
            return;
        }
        var menu = WindowMenu(FlyoutPlacementMode.Bottom);
        menu.Items.Add(MenuItem(Strings.T("Create new group"), "\uE710", () => _ = CreateCommunityGroupAsync(community)));
        menu.Items.Add(MenuItem(Strings.T("Add from my groups"), "\uE8F4", () => _ = LinkCommunityGroupsAsync(community)));
        menu.ShowAt(anchor);
    }

    private async Task CreateCommunityGroupAsync(string community)
    {
        var name = new TextBox { PlaceholderText = Strings.T("Group name"), MaxLength = 100 };
        ContentDialog dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("New group"), new StackPanel { Children = { PlainField(name) } });
        dialog.PrimaryButtonText = Strings.T("Create");
        dialog.CloseButtonText = Strings.T("Cancel");
        dialog.DefaultButton = ContentDialogButton.Primary;
        dialog.IsPrimaryButtonEnabled = false;
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.CreateCommunityGroup(community, name.Text.Trim());
        }
    }

    /// <summary>Groups of ours on their own, picked to join the community.</summary>
    private async Task LinkCommunityGroupsAsync(string community)
    {
        List<PersonRow> groups = _groups
            .Where(group => Text(group, "community").Length == 0 && !Flag(group, "is_community"))
            .Select(group => new PersonRow(Text(group, "id"), Text(group, "name"), Group: true))
            .OrderBy(group => group.Name, NameOrder)
            .ToList();
        if (groups.Count == 0)
        {
            Toast(Strings.T("You have no groups to add"), ToastKind.Info);
            return;
        }
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = Strings.T("Add from my groups"),
            About = new PersonRow(community, CommunityName(community), Group: true),
            Under = CommunityName(community),
            Hint = Strings.T("Search groups"),
            Rows = query => groups.Where(group => Found(query, group.Id, group.Name)).ToList(),
            Act = count => count > 1 ? Strings.F($"Add {count} groups") : Strings.T("Add"),
        });
        if (answer is not null)
        {
            Engine.LinkCommunityGroups(community, answer.People.Select(group => group.Id).ToList());
        }
    }

    private async Task ExitCommunityAsync(string community)
    {
        string name = CommunityName(community);
        int groups = OurCommunityGroups(community).Count;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Exit {name}?"),
            Content = new TextBlock
            {
                Text = groups > 0
                    ? Strings.F($"You'll exit the community and the {groups} groups you're in. Only community admins will be told.")
                    : Strings.T("You'll exit the community. Only community admins will be told."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Exit community"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Engine.ExitCommunity(community);
        }
    }

    private void CommunityLeftArrived(JsonElement json)
    {
        string community = json.GetProperty("community").GetString() ?? "";
        string name = CommunityName(community);
        bool chatOfIt = _open is not null && (CommunityOf(_open.Id) == community || _open.Id == community);
        // Gone from here at once, not when our groups are listed again.
        _groups.RemoveAll(group => Text(group, "id") == community || Text(group, "community") == community);
        _communityViews.Remove(community);
        if (_communityMade?.Id == community)
        {
            _communityMade = null;
        }
        if (chatOfIt)
        {
            CloseChat();
        }
        if (_detailsFor == community)
        {
            HideDetails();
        }
        if (_listMode == "communities")
        {
            RebuildCommunityList();
            if (_communityOpen == community)
            {
                _communityPagePicked = false;
                ApplyNarrowLayout();
                ShowCommunitySide(come: true);
            }
        }
        Toast(name.Length > 0 ? Strings.F($"You exited {name}") : Strings.T("You exited the community"), ToastKind.Info);
    }

    // --- used elsewhere too -----------------------------------------------------------

    /// <summary>WhatsApp's "Mute notifications" dialog: for 8 hours, a week
    /// or always (8 hours chosen). True once the chat is muted.</summary>
    private async Task<bool> MuteDialogAsync(string chat)
    {
        (string Label, int? Hours)[] lengths =
        [
            (MuteLength("8 hours"), 8),
            (MuteLength("1 week"), 24 * 7),
            (MuteLength("Always"), null),
        ];
        var choices = new RadioButtons { SelectedIndex = 0 };
        foreach ((string label, _) in lengths)
        {
            choices.Items.Add(label);
        }
        var body = new StackPanel { Spacing = 16, MaxWidth = 460 };
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("No one in this chat will see that you muted it. You'll still be notified if you're mentioned."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        body.Children.Add(choices);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Mute this chat's notifications"),
            Content = body,
            PrimaryButtonText = Strings.T("Mute"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return false;
        }
        Engine.MuteFor(chat, lengths[Math.Max(0, choices.SelectedIndex)].Hours);
        return true;
    }

    /// <summary>A mute length as WhatsApp's dialog writes it: "8 Saat", "Her
    /// Zaman" in Turkish (its menus keep "8 saat").</summary>
    private static string MuteLength(string english)
    {
        string text = Strings.T(english);
        return Strings.Current == "tr" ? new System.Globalization.CultureInfo("tr-TR").TextInfo.ToTitleCase(text) : text;
    }

    /// <summary>A mute switch, as WhatsApp's: turned on, the dialog asks for
    /// how long (and Cancel turns it back off); turned off, unmuted.</summary>
    private ToggleSwitch MuteSwitch(string chat, bool muted, Action<bool>? changed = null)
    {
        var mute = new ToggleSwitch { IsOn = muted, OnContent = "", OffContent = "", MinWidth = 0 };
        bool settingBack = false;
        mute.Toggled += async (_, _) =>
        {
            if (settingBack)
            {
                return;
            }
            if (!mute.IsOn)
            {
                Engine.MuteChat(chat, false);
                changed?.Invoke(false);
                return;
            }
            if (await MuteDialogAsync(chat))
            {
                changed?.Invoke(true);
                return;
            }
            settingBack = true;
            mute.IsOn = false;
            settingBack = false;
        };
        return mute;
    }

    /// <summary>A community's group as WhatsApp's search shows it: the
    /// community's rounded square, the group's circle over its corner.</summary>
    private FrameworkElement StackedAvatar(string community, string group)
    {
        var holder = new Grid { Width = 48, Height = 48 };
        FrameworkElement back = TileAvatar(community, 30, square: true);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.VerticalAlignment = VerticalAlignment.Top;
        holder.Children.Add(back);
        FrameworkElement front = TileAvatar(group, 32, square: false);
        front.HorizontalAlignment = HorizontalAlignment.Center;
        front.VerticalAlignment = VerticalAlignment.Center;
        holder.Children.Add(new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            // A ring of the pane's colour, cutting the square behind it.
            Background = Res<Brush>("SolidBackgroundFillColorBaseBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = front,
        });
        return holder;
    }
}
