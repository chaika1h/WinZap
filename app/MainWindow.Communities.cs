using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace WinZap;

/// <summary>
/// The Communities section, as WhatsApp's: on the left, New community and
/// each community with its announcements and the groups we are in (See
/// all); a community's own page (its announcements, our groups, Add group,
/// and the groups we can join, with how many are in each); New community.
/// The chats open on the right as anywhere else; with none open, WhatsApp's
/// "Create communities" stands there. A group we can join opens a card first
/// (when it was made, who is in it, its description) to join it from.
/// </summary>
public sealed partial class MainWindow
{

    private Grid _communityPane = null!;
    private Grid _communityListPage = null!;
    private KeptRows _communityListRows = null!;
    private Grid _communityPage = null!;
    private KeptRows _communityPageRows = null!;
    private TextBlock _communityPageTitle = null!;
    private ScrollViewer _communityPageScroll = null!;
    private Grid _newCommunityPage = null!;
    private Grid _newCommunityForm = null!;
    private Grid _communityEmpty = null!;

    /// <summary>The community whose page is on the left, if one is.</summary>
    private string? _communityOpen;
    /// <summary>Each community's page and info as last sent (the "community" event).</summary>
    private readonly Dictionary<string, JsonElement> _communityViews = new();
    private bool _communitiesAsked;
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

    /// <summary>The communities we are in: (id, name).</summary>
    private List<(string Id, string Name)> Communities() => _groups
        .Where(group => Flag(group, "is_community"))
        .Select(group => (Text(group, "id"), Text(group, "name")))
        .ToList();

    /// <summary>A community's name, from our groups or its kept page.</summary>
    private string CommunityName(string community)
    {
        string name = _groups.Where(group => Text(group, "id") == community).Select(group => Text(group, "name")).FirstOrDefault() ?? "";
        if (name.Length == 0 && _communityViews.TryGetValue(community, out JsonElement view))
        {
            name = Text(view, "name");
        }
        return name;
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
        .OrderByDescending(group => _allChats.FirstOrDefault(chat => chat.Id == group.Item1)?.LastTs ?? 0)
        .ToList();

    /// <summary>We own or run the community, as its info last said.</summary>
    private bool CommunityAdmin(string community) =>
        _communityViews.TryGetValue(community, out JsonElement view) && Flag(view, "admin");

    // --- the section ------------------------------------------------------------------

    /// <summary>Built once, beside the chat list it takes the place of.</summary>
    private void BuildCommunitiesPane()
    {
        _communityPane = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetColumn(_communityPane, Grid.GetColumn(ChatListPane));
        ChatView.Children.Add(_communityPane);

        // The list of communities.
        _communityListPage = new Grid();
        _communityListPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _communityListPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // The title where every section has it (as the Chats list's).
        Grid header = SectionHeader();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(SectionTitle(Strings.T("Communities")));
        Button add = IconButton("", Strings.T("New community"), ShowNewCommunity, 18);
        add.Width = 40;
        add.Height = 40;
        add.Padding = new Thickness(0);
        Grid.SetColumn(add, 1);
        header.Children.Add(add);
        _communityListPage.Children.Add(header);
        var listBody = new StackPanel { Padding = new Thickness(0, 0, 0, 16) };
        _communityListRows = new KeptRows(listBody);
        var listScroll = new ScrollViewer { Content = listBody };
        Grid.SetRow(listScroll, 1);
        _communityListPage.Children.Add(listScroll);
        _communityPane.Children.Add(_communityListPage);

        // A community's page.
        _communityPage = new Grid { Visibility = Visibility.Collapsed };
        _communityPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _communityPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid pageHeader = SectionHeader(back: true);
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageHeader.Children.Add(SectionBack(Strings.T("Back"), CloseCommunityPage));
        _communityPageTitle = SectionTitle();
        Grid.SetColumn(_communityPageTitle, 1);
        pageHeader.Children.Add(_communityPageTitle);
        Button more = IconButton("", Strings.T("More options"), () => { }, 16);
        more.Click += (_, _) => ShowCommunityPageMenu(more);
        Grid.SetColumn(more, 2);
        pageHeader.Children.Add(more);
        _communityPage.Children.Add(pageHeader);
        var pageBody = new StackPanel { Padding = new Thickness(0, 0, 0, 16) };
        _communityPageRows = new KeptRows(pageBody);
        _communityPageScroll = new ScrollViewer { Content = pageBody };
        Grid.SetRow(_communityPageScroll, 1);
        _communityPage.Children.Add(_communityPageScroll);
        _communityPane.Children.Add(_communityPage);

        _newCommunityPage = BuildNewCommunityIntro();
        _communityPane.Children.Add(_newCommunityPage);
        _newCommunityForm = BuildNewCommunityForm();
        _communityPane.Children.Add(_newCommunityForm);

        BuildCommunityEmpty();
    }

    /// <summary>The section shown, or left for another; <paramref name="animate"/>
    /// when it takes the chat list's place (from another section, the whole
    /// page comes in already): it rises in as every section shown does.</summary>
    private void SetCommunitiesMode(bool on, bool animate = false)
    {
        ChatListPane.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _communityPane.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            // Opened afresh: the list, not a page left open.
            ShowCommunityPagePart(_communityListPage);
            _communityOpen = null;
            RebuildCommunityList();
        }
        UpdateCommunityEmpty(on);
        if (animate)
        {
            Motion.TakePlace(on ? _communityPane : ChatListPane);
        }
    }

    /// <summary>Only one of the pane's pages shows at a time.</summary>
    private void ShowCommunityPagePart(Grid page)
    {
        foreach (Grid part in new[] { _communityListPage, _communityPage, _newCommunityPage, _newCommunityForm })
        {
            part.Visibility = ReferenceEquals(part, page) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>From one of the pane's pages to another: in from the side
    /// it is going to, as Settings' pages (Fluent 2's drill in: a short
    /// slide under a fade, once the page has been laid out). It came 35% of
    /// the pane's width over a fixed ease, begun as the page was still being
    /// built, so most of it was spent unseen.</summary>
    private void SlideCommunityPage(Grid to, bool forward)
    {
        ShowCommunityPagePart(to);
        Motion.DrillIn(to, back: !forward);
    }

    /// <summary>"Create communities" where no chat is open, as WhatsApp's.</summary>
    private void BuildCommunityEmpty()
    {
        _communityEmpty = new Grid { Visibility = Visibility.Collapsed };
        _communityEmpty.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _communityEmpty.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var middle = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 520,
            Padding = new Thickness(24, 0, 24, 0),
        };
        middle.Children.Add(FluentIcons.MakeFilled(FluentIcons.Filled.Community, 84, Res<Brush>("TextFillColorTertiaryBrush")));
        middle.Children.Add(new TextBlock
        {
            Text = Strings.T("Create communities"),
            FontSize = 30,
            FontWeight = FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        middle.Children.Add(new TextBlock
        {
            Text = Strings.T("Bring members together in topic-based groups and easily send them admin announcements."),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        _communityEmpty.Children.Add(middle);
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 28),
        };
        footer.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = Res<Brush>("TextFillColorSecondaryBrush") });
        footer.Children.Add(new TextBlock
        {
            Text = Strings.T("Your personal messages in communities are end-to-end encrypted"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        Grid.SetRow(footer, 1);
        _communityEmpty.Children.Add(footer);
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
        _communityEmpty.Visibility = empty && communities ? Visibility.Visible : Visibility.Collapsed;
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

    // --- events -----------------------------------------------------------------------

    /// <summary>The "communities" event: every group we are in, with its community.</summary>
    private void CommunitiesArrived(JsonElement json)
    {
        _groups = json.GetProperty("groups").EnumerateArray().ToList();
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
        if (_communityOpen == id && _communityPage.Visibility == Visibility.Visible)
        {
            FillCommunityPage(id);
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
                if (_listMode != "communities")
                {
                    return;
                }
                RebuildCommunityList();
                if (_communityOpen is string open && _communityPage.Visibility == Visibility.Visible)
                {
                    FillCommunityPage(open);
                }
            };
        }
        _communityRebuild.Stop();
        _communityRebuild.Start();
    }

    // --- rows ---------------------------------------------------------------------------

    /// <summary>A row of the pane: lit under the pointer, and while its chat is open.</summary>
    private Grid CommunityRowHolder(FrameworkElement content, Action click, string? chat = null)
    {
        var holder = new Grid
        {
            Margin = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        holder.Children.Add(content);
        bool Lit() => chat is not null && _open?.Id == chat;
        void Paint(bool hover) => holder.Background = Lit()
            ? Res<Brush>("SubtleFillColorTertiaryBrush")
            : hover ? Res<Brush>("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Paint(false);
        holder.PointerEntered += (_, _) => Paint(true);
        holder.PointerExited += (_, _) => Paint(false);
        holder.Tapped += (_, _) => click();
        Cursors.Clickable(holder);
        if (chat is not null)
        {
            holder.Tag = (Action<bool>)Paint;
        }
        return holder;
    }

    /// <summary>The open chat changed: its rows lit, the others not.</summary>
    private void MarkCommunityRows()
    {
        foreach (FrameworkElement row in _communityListRows.Made.Concat(_communityPageRows.Made))
        {
            (row.Tag as Action<bool>)?.Invoke(false);
        }
    }

    /// <summary>A picture beside a title and a line, as the chat list's rows.</summary>
    private static Grid RowLayout(FrameworkElement picture, FrameworkElement title, FrameworkElement? right, FrameworkElement? line, double minHeight = 72)
    {
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(12, 8, 12, 8), MinHeight = minHeight };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        picture.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(picture);
        var texts = new Grid { VerticalAlignment = VerticalAlignment.Center, RowSpacing = 2, ColumnSpacing = 8 };
        texts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        texts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        texts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        texts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        texts.Children.Add(title);
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            texts.Children.Add(right);
        }
        if (line is not null)
        {
            Grid.SetRow(line, 1);
            Grid.SetColumnSpan(line, 2);
            texts.Children.Add(line);
        }
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        return grid;
    }

    private static TextBlock RowTitle(string text, bool strong = false) => new()
    {
        Text = text,
        FontSize = 16,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        MaxLines = 1,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>A chat's row (its announcements, or a group of ours): its
    /// newest message under its name, its time and unread count beside.</summary>
    private Grid CommunityChatRow(string id, string name, FrameworkElement picture, bool pinned = false)
    {
        ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
        bool unread = (chat?.Unread ?? 0) > 0;
        var time = new TextBlock
        {
            Text = chat?.Time ?? "",
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = unread ? Res<Brush>("AccentTextFillColorPrimaryBrush") : Res<Brush>("TextFillColorSecondaryBrush"),
        };
        var line = new Grid { ColumnSpacing = 6 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var preview = new TextBlock
        {
            FontSize = 14,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        if (chat is not null)
        {
            if (!string.IsNullOrEmpty(chat.Typing))
            {
                preview.Text = chat.Typing;
                preview.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
            }
            else
            {
                var font = Res<FontFamily>("WinZapIcons");
                if (chat.LastTickText.Length > 0)
                {
                    preview.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = chat.LastTickText, FontFamily = font, Foreground = chat.LastTickBrush });
                }
                preview.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = chat.LastWriterText });
                if (chat.LastGlyph.Length > 0)
                {
                    preview.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = chat.LastGlyph, FontFamily = font });
                }
                preview.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = chat.LastText });
            }
        }
        line.Children.Add(preview);
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (pinned)
        {
            marks.Children.Add(new FontIcon
            {
                Glyph = KindGlyphs.Pin,
                FontFamily = Res<FontFamily>("WinZapIcons"),
                FontSize = 14,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        if (chat is { Muted: true })
        {
            marks.Children.Add(new FontIcon
            {
                Glyph = KindGlyphs.Muted,
                FontFamily = Res<FontFamily>("WinZapIcons"),
                FontSize = 14,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        if (unread)
        {
            // WhatsApp's "@": an unread message mentions us.
            if (chat!.Mentioned)
            {
                marks.Children.Add(new InfoBadge
                {
                    IconSource = new FontIconSource
                    {
                        Glyph = "@",
                        FontFamily = new FontFamily("Segoe UI"),
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    },
                });
            }
            marks.Children.Add(new InfoBadge { Value = (int)chat.Unread });
        }
        Grid.SetColumn(marks, 1);
        line.Children.Add(marks);
        return CommunityRowHolder(RowLayout(picture, RowTitle(name, unread), time, line),
            () => OpenCommunityChat(id, name), id);
    }

    /// <summary>A round icon in the accent and its words: Add group.</summary>
    private Grid ActionRow(string shape, string text, Action click, double size = 48)
    {
        Border tile = IconTile(shape, Res<Brush>("AccentFillColorDefaultBrush")!, Res<Brush>("TextOnAccentFillColorPrimaryBrush")!, size, square: false);
        var title = RowTitle(text);
        title.VerticalAlignment = VerticalAlignment.Center;
        return CommunityRowHolder(RowLayout(tile, title, null, null, minHeight: 64), click);
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        FontSize = 14,
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Margin = new Thickness(24, 14, 16, 6),
    };

    /// <summary>A line of text in the accent, lit under the pointer: See all.</summary>
    private Grid LinkRow(string text, Action click, double indent = 80)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 15,
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            Margin = new Thickness(indent, 14, 12, 14),
        };
        return CommunityRowHolder(label, click);
    }

    // --- the list of communities ---------------------------------------------------------

    /// <summary>The communities and the newest of their chats, as they are
    /// now: only the rows that changed are made again.</summary>
    private void RebuildCommunityList() => _communityListRows.Show(CommunityListRows().ToList());

    private IEnumerable<ListRow> CommunityListRows()
    {
        // New community, as WhatsApp's first row.
        yield return new ListRow("new", "", () =>
        {
            Border tile = IconTile(FluentIcons.Filled.Community, Res<Brush>("AccentFillColorDefaultBrush")!, Res<Brush>("TextOnAccentFillColorPrimaryBrush")!, 48, square: true, scale: 0.66);
            var words = RowTitle(Strings.T("New community"));
            words.VerticalAlignment = VerticalAlignment.Center;
            return CommunityRowHolder(RowLayout(tile, words, null, null), ShowNewCommunity);
        });
        // The communities, the one with the newest message first.
        IEnumerable<(string Id, string Name)> communities = Communities()
            .OrderByDescending(community => _groups
                .Where(group => Text(group, "community") == community.Id)
                .Select(group => _allChats.FirstOrDefault(chat => chat.Id == Text(group, "id"))?.LastTs ?? 0)
                .DefaultIfEmpty(0)
                .Max());
        bool first = true;
        foreach ((string id, string name) in communities)
        {
            if (!first)
            {
                yield return new ListRow("over " + id, "", () => new Border
                {
                    Height = 1,
                    Margin = new Thickness(20, 6, 20, 6),
                    Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
                });
            }
            first = false;
            yield return new ListRow(id, $"{name}\n{PictureStamp(id)}", () =>
            {
                var title = RowTitle(name, strong: true);
                title.VerticalAlignment = VerticalAlignment.Center;
                return CommunityRowHolder(
                    RowLayout(TileAvatar(id, 48, square: true), title, null, null),
                    () => OpenCommunityPage(id));
            });
            string announcement = AnnouncementOf(id);
            if (announcement.Length > 0)
            {
                yield return AnnouncementRow(id, announcement, pinned: false);
            }
            foreach ((string group, string groupName) in OurCommunityGroups(id).Take(3))
            {
                yield return OurGroupRow(group, groupName);
            }
            yield return new ListRow("all " + id, "", () => LinkRow(Strings.T("See all"), () => OpenCommunityPage(id)));
        }
    }

    private ListRow AnnouncementRow(string community, string id, bool pinned) => new(id, ChatRowLook(id, "", pinned),
        () => CommunityChatRow(id, Strings.T("Announcements"), AnnouncementTile(community, 48), pinned));

    private ListRow OurGroupRow(string id, string name) => new(id, ChatRowLook(id, name),
        () => CommunityChatRow(id, name, TileAvatar(id, 48, square: false)));

    /// <summary>All that <see cref="CommunityChatRow"/> shows of a chat.</summary>
    private string ChatRowLook(string id, string name, bool pinned = false)
    {
        ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
        return string.Join('\n', name, pinned, PictureStamp(id), chat?.Time, chat?.Unread, chat?.Typing, chat?.LastTickText,
            chat?.LastStatus, chat?.LastWriterText, chat?.LastGlyph, chat?.LastText, chat?.Muted, chat?.Mentioned);
    }

    /// <summary>How many times somebody's picture became another since the
    /// app began: a row that shows it is another one then.</summary>
    private readonly Dictionary<string, int> _pictureChanges = new();

    private int PictureStamp(string id) => _pictureChanges.GetValueOrDefault(id);

    // --- a community's page -------------------------------------------------------------

    private void OpenCommunityPage(string community)
    {
        _communityOpen = community;
        _communityPageTitle.Text = CommunityName(community);
        FillCommunityPage(community);
        _communityPageScroll.ChangeView(null, 0, null, true);
        SlideCommunityPage(_communityPage, forward: true);
        Engine.GetCommunity(community);
    }

    private void CloseCommunityPage()
    {
        _communityOpen = null;
        RebuildCommunityList();
        SlideCommunityPage(_communityListPage, forward: false);
    }

    /// <summary>The community whose page waits for its groups to join.</summary>
    private string? _communityPageLoading;

    /// <summary>A community's page as it is now: only the rows that changed
    /// are made again, so it stays where it is scrolled to.</summary>
    private void FillCommunityPage(string community)
    {
        string name = CommunityName(community);
        if (name.Length > 0)
        {
            _communityPageTitle.Text = name;
        }
        var rows = new List<ListRow>();
        string announcement = AnnouncementOf(community);
        if (announcement.Length > 0)
        {
            rows.Add(AnnouncementRow(community, announcement, pinned: true));
        }
        rows.Add(new ListRow("ours", "", () => SectionLabel(Strings.T("Groups you're in"))));
        rows.Add(new ListRow("add", community, () => ActionRow(FluentIcons.Filled.PeopleAdd, Strings.T("Add group"),
            () => _ = AddCommunityGroupAsync(community, _communityPageTitle))));
        HashSet<string> ours = new();
        foreach ((string group, string groupName) in OurCommunityGroups(community))
        {
            ours.Add(group);
            rows.Add(OurGroupRow(group, groupName));
        }
        // The groups we can join, the biggest first, as the server listed them.
        bool wasLoading = _communityPageLoading == community;
        _communityPageLoading = null;
        int others = rows.Count;
        if (_communityViews.TryGetValue(community, out JsonElement view) && view.TryGetProperty("groups", out JsonElement groups))
        {
            List<JsonElement> joinable = groups.EnumerateArray()
                .Where(group => !Flag(group, "joined") && !Flag(group, "announcement") && !ours.Contains(Text(group, "id")))
                .ToList();
            if (joinable.Count > 0)
            {
                rows.Add(new ListRow("others", "", () => SectionLabel(Strings.T("Groups you can join"))));
                const int First = 10;
                foreach (JsonElement group in joinable.Take(First))
                {
                    string id = Text(group, "id");
                    rows.Add(new ListRow("join " + id, $"{group.GetRawText()}\n{PictureStamp(id)}", () => JoinableRow(community, group)));
                }
                if (joinable.Count > First)
                {
                    int more = joinable.Count - First;
                    // As WhatsApp's: every one of them in a panel over the
                    // chat area, with a search box.
                    rows.Add(new ListRow("more", string.Join(' ', joinable.Select(group => Text(group, "id"))),
                        () => LinkRow(Strings.F($"See all ({more} more)"), () => ShowJoinablePanel(community, joinable), indent: 0).WithCentredText()));
                }
            }
        }
        else
        {
            _communityPageLoading = community;
            rows.Add(new ListRow("ring", "", () => new ProgressRing
            {
                IsActive = true,
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 24, 0, 0),
            }));
        }
        _communityPageRows.Show(rows);
        if (wasLoading)
        {
            // In place of the ring that waited for them: they rise in.
            foreach (FrameworkElement row in _communityPageRows.Made.Skip(others).ToList())
            {
                Motion.SlideUp(row, distance: 8, milliseconds: Motion.Normal);
            }
        }
    }

    /// <summary>A group we can join: its picture, name and how many are in it.</summary>
    private Grid JoinableRow(string community, JsonElement group)
    {
        string id = Text(group, "id");
        string name = Text(group, "name");
        uint members = group.TryGetProperty("members", out JsonElement count) ? count.GetUInt32() : 0;
        var line = new TextBlock
        {
            Text = members > 0 ? Strings.F($"{members} members") : "",
            FontSize = 14,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        return CommunityRowHolder(
            RowLayout(TileAvatar(id, 48, square: false), RowTitle(name), null, line),
            () => ShowJoinCard(community, id, name, members));
    }

    private void ShowCommunityPageMenu(FrameworkElement anchor)
    {
        if (_communityOpen is not string community)
        {
            return;
        }
        var menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight);
        menu.Items.Add(MenuItem(Strings.T("Community info"), "", () => ShowCommunityInfo(community)));
        menu.Items.Add(MenuItem(Strings.T("View members"), "", () => ShowCommunityInfo(community, toMembers: true)));
        menu.Items.Add(MenuItem(Strings.T("Exit community"), "", () => _ = ExitCommunityAsync(community)));
        menu.ShowAt(anchor);
    }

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
        ChatList.SelectedItem = null;
        OpenConversation(chat);
        MarkCommunityRows();
    }

    // --- Add group, Exit community ------------------------------------------------------

    /// <summary>Add group: for its admins, a new group or groups they run;
    /// for members (where the community lets them), a new group.</summary>
    private async Task AddCommunityGroupAsync(string community, FrameworkElement anchor)
    {
        bool admin = CommunityAdmin(community);
        bool members = _communityViews.TryGetValue(community, out JsonElement view) && Flag(view, "member_groups");
        if (!admin && !members)
        {
            Toast(Strings.T("Only community admins can add groups"), ToastKind.Info);
            return;
        }
        if (!admin)
        {
            await CreateCommunityGroupAsync(community);
            return;
        }
        var menu = WindowMenu(FlyoutPlacementMode.Bottom);
        menu.Items.Add(MenuItem(Strings.T("Create new group"), "", () => _ = CreateCommunityGroupAsync(community)));
        menu.Items.Add(MenuItem(Strings.T("Add existing groups"), "", () => _ = LinkCommunityGroupsAsync(community)));
        menu.ShowAt(anchor);
    }

    private async Task CreateCommunityGroupAsync(string community)
    {
        var name = new TextBox { PlaceholderText = Strings.T("Group name"), MaxLength = 100 };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("New group"),
            Content = name,
            PrimaryButtonText = Strings.T("Create"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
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
            Title = Strings.T("Add existing groups"),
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
        if (_open is not null && (CommunityOf(_open.Id) == community || _open.Id == community))
        {
            CloseChat();
        }
        if (_communityOpen == community)
        {
            CloseCommunityPage();
        }
        if (_detailsFor == community)
        {
            HideDetails();
        }
        _communityViews.Remove(community);
        Toast(name.Length > 0 ? Strings.F($"You exited {name}") : Strings.T("You exited the community"), ToastKind.Info);
    }

    // --- joining a group ------------------------------------------------------------------

    private ContentDialog? _joinDialog;
    private string? _joinFor;
    private TextBlock? _joinCreated;
    private StackPanel? _joinFaces;
    private Grid? _joinAbout;

    /// <summary>A group we can join, as WhatsApp's card shows it, in a WinUI
    /// dialog (the window dimmed behind it): its picture and name, when it
    /// was made, a few of its members, its description; Cancel and Join group.</summary>
    private async void ShowJoinCard(string community, string group, string name, uint members)
    {
        CloseJoinCard();
        _joinFor = group;
        var content = new StackPanel { Spacing = 10, Width = 340 };
        var picture = TileAvatar(group, 104, square: false);
        picture.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(picture);
        content.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        });
        _joinCreated = new TextBlock
        {
            Text = "",
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontSize = 13,
        };
        content.Children.Add(_joinCreated);
        _joinFaces = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
        if (members > 0)
        {
            _joinFaces.Children.Add(MoreChip(members));
        }
        content.Children.Add(_joinFaces);
        _joinAbout = new Grid();
        _joinAbout.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
        content.Children.Add(_joinAbout);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Content = content,
            PrimaryButtonText = Strings.T("Join group"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        _joinDialog = dialog;
        Engine.CommunityGroupPreview(community, group);
        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // Another dialog is up: this one waits for another click.
            result = ContentDialogResult.None;
        }
        if (ReferenceEquals(_joinDialog, dialog))
        {
            _joinDialog = null;
            _joinFor = null;
        }
        if (result == ContentDialogResult.Primary)
        {
            Engine.JoinCommunityGroup(community, group);
        }
    }

    private void CloseJoinCard()
    {
        _joinDialog?.Hide();
        _joinDialog = null;
        _joinFor = null;
    }

    /// <summary>"+298": the members not pictured, as WhatsApp's chip.</summary>
    private static Border MoreChip(uint count) => new()
    {
        Height = 32,
        MinWidth = 32,
        Padding = new Thickness(8, 0, 8, 0),
        CornerRadius = new CornerRadius(16),
        Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
        Child = new TextBlock
        {
            Text = "+" + count,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        },
    };

    /// <summary>The "community_group_preview" event: the card filled in.</summary>
    private void CommunityGroupPreviewArrived(JsonElement json)
    {
        if (_joinFor != Text(json, "group") || _joinCreated is null || _joinFaces is null || _joinAbout is null)
        {
            return;
        }
        _joinAbout.Children.Clear();
        if (Text(json, "error").Length > 0)
        {
            _joinAbout.Children.Add(Hint(Strings.T("Couldn't load the group")));
            return;
        }
        long created = json.GetProperty("created").GetInt64();
        if (created > 0)
        {
            string day = DateTimeOffset.FromUnixTimeSeconds(created).LocalDateTime.ToString("d");
            _joinCreated.Text = Strings.F($"Created {day}");
        }
        uint size = json.GetProperty("size").GetUInt32();
        List<string> faces = json.GetProperty("faces").EnumerateArray().Select(face => face.GetString() ?? "").Where(face => face.Length > 0).ToList();
        _joinFaces.Children.Clear();
        int index = 0;
        foreach (string face in faces)
        {
            PersonPicture picture = Faces.Make(face, _allChats.FirstOrDefault(chat => chat.Id == face)?.Name ?? "", 32);
            picture.Margin = new Thickness(index == 0 ? 0 : -8, 0, 0, 0);
            WhenPicture(face, source => picture.ProfilePicture = source);
            _joinFaces.Children.Add(picture);
            index++;
        }
        if (size > (uint)faces.Count)
        {
            Border chip = MoreChip(size - (uint)faces.Count);
            chip.Margin = new Thickness(faces.Count > 0 ? -6 : 0, 0, 0, 0);
            _joinFaces.Children.Add(chip);
        }
        string about = Text(json, "description").Trim();
        if (about.Length == 0)
        {
            return;
        }
        // Its first lines and Read more; read, the whole of it in a box of its own.
        var text = new TextBlock
        {
            Text = about,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
        };
        var more = new HyperlinkButton
        {
            Content = new TextBlock { Text = Strings.T("Read more"), FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(0),
            Visibility = Visibility.Collapsed,
        };
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(text);
        stack.Children.Add(more);
        text.IsTextTrimmedChanged += (_, _) =>
        {
            if (text.MaxLines > 0)
            {
                more.Visibility = text.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        more.Click += (_, _) =>
        {
            stack.Children.Clear();
            text.MaxLines = 0;
            text.TextTrimming = TextTrimming.None;
            stack.Children.Add(new Border
            {
                Padding = new Thickness(14, 10, 14, 10),
                CornerRadius = new CornerRadius(6),
                Background = Res<Brush>("CardBackgroundFillColorSecondaryBrush"),
                Child = new ScrollViewer { MaxHeight = 150, Content = text },
            });
        };
        _joinAbout.Children.Add(stack);
    }

    /// <summary>The "community_group_joined" event: in it, its chat opens
    /// (or the request waits for an admin).</summary>
    private void CommunityGroupJoinedArrived(JsonElement json)
    {
        string community = Text(json, "community");
        string group = Text(json, "group");
        CloseJoinCard();
        if (Flag(json, "pending"))
        {
            Toast(Strings.T("Your request to join was sent to the group's admins."), ToastKind.Info);
            return;
        }
        string name = _communityViews.TryGetValue(community, out JsonElement view) && view.TryGetProperty("groups", out JsonElement groups)
            ? groups.EnumerateArray().Where(candidate => Text(candidate, "id") == group).Select(candidate => Text(candidate, "name")).FirstOrDefault() ?? ""
            : "";
        OpenCommunityChat(group, name.Length > 0 ? name : group.Split('@')[0]);
        Engine.GetCommunity(community);
    }

    // --- New community -------------------------------------------------------------------

    private TextBox _newCommunityName = null!;
    private TextBox _newCommunityAbout = null!;
    private Button _newCommunityCreate = null!;
    private string? _newCommunityPending;

    private Grid NewCommunityShell(out StackPanel body, Action back)
    {
        var page = new Grid { Visibility = Visibility.Collapsed };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid header = SectionHeader(back: true);
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(SectionBack(Strings.T("Back"), back));
        TextBlock title = SectionTitle(Strings.T("New community"));
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        page.Children.Add(header);
        body = new StackPanel { Spacing = 14, Padding = new Thickness(24, 16, 24, 24) };
        return page;
    }

    /// <summary>WhatsApp's first page: what a community is, and Get started.</summary>
    private Grid BuildNewCommunityIntro()
    {
        Grid page = NewCommunityShell(out StackPanel body, () =>
        {
            RebuildCommunityList();
            SlideCommunityPage(_communityListPage, forward: false);
        });
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.VerticalAlignment = VerticalAlignment.Center;
        body.Children.Add(NewCommunityArt());
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Create a new community"),
            FontSize = 22,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
        });
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Bring together a neighbourhood, school or more. Create topic-based groups for members, and easily send them admin announcements."),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        var examples = new HyperlinkButton
        {
            Content = new TextBlock { Text = Strings.T("See example communities"), FontWeight = FontWeights.SemiBold },
            HorizontalAlignment = HorizontalAlignment.Center,
            NavigateUri = new Uri("https://www.whatsapp.com/communities"),
        };
        body.Children.Add(examples);
        var scroll = new ScrollViewer { Content = body };
        layout.Children.Add(scroll);
        var start = new Button
        {
            Content = new TextBlock { Text = Strings.T("Get started"), FontWeight = FontWeights.SemiBold },
            Style = Res<Style>("AccentButtonStyle"),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(26, 9, 26, 9),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 28),
        };
        start.Click += (_, _) =>
        {
            _newCommunityName.Text = "";
            _newCommunityAbout.Text = Strings.T("Hi everyone! This community is for members to chat in topic-based groups and get important announcements.");
            SlideCommunityPage(_newCommunityForm, forward: true);
            _newCommunityName.Focus(FocusState.Programmatic);
        };
        Grid.SetRow(start, 1);
        layout.Children.Add(start);
        Grid.SetRow(layout, 1);
        page.Children.Add(layout);
        return page;
    }

    /// <summary>A community, and the groups that come together in it, each as
    /// one without a picture looks everywhere.</summary>
    private static FrameworkElement NewCommunityArt()
    {
        const double whole = 88, one = 60;
        Border Group(string colour, HorizontalAlignment side)
        {
            Border group = IconTile(FluentIcons.Filled.People, Faces.Ground(colour), Faces.Ink(colour), one, square: false);
            group.HorizontalAlignment = side;
            group.VerticalAlignment = VerticalAlignment.Center;
            return group;
        }
        Border community = IconTile(FluentIcons.Filled.Community, Res<Brush>("AccentFillColorDefaultBrush")!,
            Res<Brush>("TextOnAccentFillColorPrimaryBrush")!, whole, square: true, scale: 0.58);
        community.HorizontalAlignment = HorizontalAlignment.Center;
        return new Grid
        {
            Width = whole + (one * 1.75),
            Height = whole,
            Margin = new Thickness(0, 12, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Group("a", HorizontalAlignment.Left), Group("e", HorizontalAlignment.Right), community },
        };
    }

    /// <summary>Its name and description, then Create community.</summary>
    private Grid BuildNewCommunityForm()
    {
        Grid page = NewCommunityShell(out StackPanel body, () => SlideCommunityPage(_newCommunityPage, forward: false));
        Border icon = IconTile(FluentIcons.Filled.Community, new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x3B, 0x4A, 0x54)), new SolidColorBrush(Microsoft.UI.Colors.White), 104, square: true, scale: 0.58);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(icon);
        _newCommunityName = new TextBox
        {
            Header = Strings.T("Community name"),
            PlaceholderText = Strings.T("Community name"),
            MaxLength = 100,
        };
        _newCommunityAbout = new TextBox
        {
            Header = Strings.T("Community description"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 110,
            MaxLength = 2048,
        };
        body.Children.Add(_newCommunityName);
        body.Children.Add(_newCommunityAbout);
        _newCommunityCreate = new Button
        {
            Content = new TextBlock { Text = Strings.T("Create community"), FontWeight = FontWeights.SemiBold },
            Style = Res<Style>("AccentButtonStyle"),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(26, 9, 26, 9),
            HorizontalAlignment = HorizontalAlignment.Center,
            IsEnabled = false,
            Margin = new Thickness(0, 8, 0, 0),
        };
        _newCommunityName.TextChanged += (_, _) => _newCommunityCreate.IsEnabled = _newCommunityPending is null && _newCommunityName.Text.Trim().Length > 0;
        _newCommunityCreate.Click += (_, _) =>
        {
            string name = _newCommunityName.Text.Trim();
            if (name.Length == 0)
            {
                return;
            }
            _newCommunityPending = name;
            _newCommunityCreate.IsEnabled = false;
            _newCommunityCreate.Content = new ProgressRing { IsActive = true, Width = 18, Height = 18 };
            Engine.CreateCommunity(name, _newCommunityAbout.Text.Trim());
        };
        body.Children.Add(_newCommunityCreate);
        var scroll = new ScrollViewer { Content = body };
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        return page;
    }

    private void ShowNewCommunity()
    {
        if (_listMode != "communities")
        {
            // The section rises in, already on this page (not sliding in
            // as well inside it).
            Select("communities");
            ShowCommunityPagePart(_newCommunityPage);
            return;
        }
        SlideCommunityPage(_newCommunityPage, forward: true);
    }

    private void ResetNewCommunityButton()
    {
        _newCommunityPending = null;
        _newCommunityCreate.Content = new TextBlock { Text = Strings.T("Create community"), FontWeight = FontWeights.SemiBold };
        _newCommunityCreate.IsEnabled = _newCommunityName.Text.Trim().Length > 0;
    }

    /// <summary>The "community_created" event: its page opens.</summary>
    private void CommunityCreatedArrived(JsonElement json)
    {
        string community = Text(json, "community");
        string name = _newCommunityPending ?? "";
        ResetNewCommunityButton();
        if (_listMode != "communities")
        {
            return;
        }
        _communityOpen = community;
        _communityPageTitle.Text = name;
        FillCommunityPage(community);
        SlideCommunityPage(_communityPage, forward: true);
        Engine.GetCommunity(community);
        Toast(Strings.F($"{name} created"), ToastKind.Info);
    }

    /// <summary>An error while a community was being made: the button again.</summary>
    private void CommunityCreateFailed()
    {
        if (_newCommunityPending is not null)
        {
            ResetNewCommunityButton();
        }
    }
}

internal static class CommunityRowExtensions
{
    /// <summary>The row's words in the middle, as WhatsApp's See all (N more).</summary>
    public static Grid WithCentredText(this Grid row)
    {
        if (row.Children.FirstOrDefault() is TextBlock text)
        {
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.Margin = new Thickness(0, 14, 0, 14);
        }
        return row;
    }
}

public sealed partial class MainWindow
{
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

public sealed partial class MainWindow
{
    private Flyout? _communityFlyout;

    /// <summary>A WinUI flyout by <paramref name="anchor"/>, the window
    /// dimmed behind it and gone at a click anywhere else: a title, a search
    /// box when asked for, and what <paramref name="fill"/> puts in (again,
    /// with the words searched for, as they are typed). Its list scrolls
    /// up and down only.</summary>
    private void ShowCommunityPanel(string title, bool search, Action<StackPanel, string> fill,
        FrameworkElement anchor, FlyoutPlacementMode placement)
    {
        CloseCommunityPanel();
        double room = Math.Max(320, (Content.XamlRoot?.Size.Height ?? 800) - 120);
        var flyout = new Flyout
        {
            Placement = placement,
            LightDismissOverlayMode = LightDismissOverlayMode.On,
        };
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 420.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 420.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, room));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        // The presenter's own scrolling off: the list below scrolls, down only.
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        flyout.FlyoutPresenterStyle = style;

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(new TextBlock
        {
            Text = title,
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            FontSize = 16,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(20, 16, 20, 10),
        });
        var body = new StackPanel { Padding = new Thickness(0, 0, 0, 8) };
        double used = 52;
        if (search)
        {
            var box = new AutoSuggestBox
            {
                PlaceholderText = Strings.T("Search"),
                QueryIcon = new SymbolIcon(Symbol.Find),
                Margin = new Thickness(16, 0, 16, 10),
            };
            box.TextChanged += (_, _) =>
            {
                body.Children.Clear();
                fill(body, box.Text.Trim());
            };
            Grid.SetRow(box, 1);
            content.Children.Add(box);
            used += 52;
            flyout.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        }
        fill(body, "");
        var scroll = new ScrollViewer
        {
            Content = body,
            MaxHeight = room - used,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Grid.SetRow(scroll, 2);
        content.Children.Add(scroll);
        flyout.Content = content;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_communityFlyout, flyout))
            {
                _communityFlyout = null;
            }
        };
        _communityFlyout = flyout;
        flyout.ShowAt(anchor);
    }

    private void CloseCommunityPanel()
    {
        _communityFlyout?.Hide();
        _communityFlyout = null;
    }

    /// <summary>Every group of the community we can join, to search through:
    /// WhatsApp's "Groups you can join" panel.</summary>
    private void ShowJoinablePanel(string community, List<JsonElement> joinable)
    {
        // By the community's page, its top level with the page's, as WhatsApp's.
        ShowCommunityPanel(Strings.T("Groups you can join"), search: true, anchor: _communityPage,
            placement: FlyoutPlacementMode.RightEdgeAlignedTop, fill: (panel, wanted) =>
        {
            foreach (JsonElement group in joinable)
            {
                if (wanted.Length > 0 && !Text(group, "name").Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
                {
                    continue;
                }
                Grid row = JoinableRow(community, group);
                row.Tapped += (_, _) => CloseCommunityPanel();
                panel.Children.Add(row);
            }
            if (panel.Children.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Strings.T("No groups found"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 24, 0, 0),
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                });
            }
        });
    }
}
