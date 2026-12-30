using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;

namespace WinZap;

/// <summary>
/// The chat-info pane: who a person or group is, their photos, mute and
/// archive, and a group's members. Its top (the picture, what it does as the
/// pane is scrolled) is in MainWindow.InfoHead.cs, its cards' rows and tiles
/// in InfoPieces.cs, its media card in MainWindow.InfoMedia.cs.
/// </summary>
public sealed partial class MainWindow
{
    private Border _detailsPanel = null!;
    private StackPanel _detailsBody = null!;
    private TextBlock _detailsTitle = null!;
    /// <summary>The chat the pane shows, if open.</summary>
    private string? _detailsFor;
    /// <summary>Pictures in the pane waiting for an "avatar" event.</summary>
    private readonly Dictionary<string, List<PersonPicture>> _detailsPictures = new();

    private Button _detailsClose = null!;

    private void ToggleDetails()
    {
        if (_detailsFor is not null)
        {
            HideDetails();
        }
        else if (_open is not null && IsAnnouncement(_open.Id) && CommunityOf(_open.Id) is { Length: > 0 } community)
        {
            ShowCommunityInfo(community);
        }
        else if (_open is not null)
        {
            ShowDetails(_open);
        }
    }

    /// <summary>Somewhere the pane was: whose info, scrolled how far, and
    /// with all of a group's members listed or only the first.</summary>
    private sealed record InfoSpot(ChatItem? Chat, string? Community, double At, bool AllMembers, (string Id, string Label)? Tag);

    /// <summary>Where the pane was before what it shows now: Esc goes back.</summary>
    private readonly Stack<InfoSpot> _detailsBack = new();
    private ScrollViewer _detailsScroll = null!;
    /// <summary>How far down to be once the info going back to is there.</summary>
    private double _infoReturnAt;
    /// <summary>As far down as the info being built will be scrolled.</summary>
    private double _infoBuiltDownTo;
    /// <summary>A group's members are all listed, not only the first few.</summary>
    private bool _allMembers;

    /// <summary>Where the pane is now.</summary>
    private InfoSpot? InfoSpotNow() =>
        _detailsFor is null ? null
        : _communityInfoFor is string community ? new(null, community, _detailsScroll.VerticalOffset, false, null)
        : _detailsChat is ChatItem chat ? new(chat, null, _detailsScroll.VerticalOffset, _allMembers, _memberLabel)
        : null;

    /// <summary>From one info on to another (a group's member, the community
    /// a group is in), with the way back.</summary>
    private void InfoOnTo(Action show)
    {
        if (InfoSpotNow() is { } here)
        {
            _detailsBack.Push(here);
        }
        show();
    }

    private void InfoBackTo(InfoSpot spot)
    {
        if (spot.Community is string community)
        {
            ShowCommunityInfo(community, returning: spot);
        }
        else if (spot.Chat is ChatItem chat)
        {
            _memberLabel = spot.Tag;
            ShowDetails(chat, true, spot);
        }
    }

    /// <summary>Where the info was left for a pane of its own (its media, its
    /// starred messages), and what was behind it.</summary>
    private (InfoSpot Spot, InfoSpot[] Behind)? _infoLeft;

    private void LeaveInfo() => _infoLeft = InfoSpotNow() is { } here ? (here, _detailsBack.Reverse().ToArray()) : null;

    /// <summary>Back from such a pane, to where it was opened.</summary>
    /// <param name="chat">Whose pane it was, had it been opened from elsewhere.</param>
    private bool ReturnToInfo(string chat)
    {
        if (_infoLeft is { } left)
        {
            _infoLeft = null;
            _detailsBack.Clear();
            foreach (InfoSpot spot in left.Behind)
            {
                _detailsBack.Push(spot);
            }
            InfoBackTo(left.Spot);
            return true;
        }
        if (_allChats.FirstOrDefault(candidate => candidate.Id == chat) is ChatItem item)
        {
            ShowDetails(item);
            return true;
        }
        return false;
    }

    private void ShowDetails(ChatItem chat) => ShowDetails(chat, false);

    /// <param name="keepBack">What is behind it stays so.</param>
    /// <param name="returning">Going back to it: as it was left.</param>
    private void ShowDetails(ChatItem chat, bool keepBack, InfoSpot? returning = null)
    {
        // A community's announcements have no info of their own: Community
        // info, as WhatsApp's.
        if (IsAnnouncement(chat.Id) && CommunityOf(chat.Id) is { Length: > 0 } announcing)
        {
            ShowCommunityInfo(announcing);
            return;
        }
        if (!keepBack)
        {
            _detailsBack.Clear();
            _memberLabel = null;
        }
        _communityInfoFor = null;
        bool alreadyOpen = _detailsPanel.Visibility == Visibility.Visible && _detailsPanel.Opacity > 0.5;
        _detailsDrillDirection = !alreadyOpen ? 0 : (returning is not null ? -1 : 1);
        _infoReturnAt = returning?.At ?? 0;
        _allMembers = returning?.AllMembers ?? false;
        if (!alreadyOpen)
        {
            _detailsOpenedAt = Environment.TickCount64;
            ShowGlow(null);
        }
        CloseSidePanes(keep: _detailsPanel);
        _detailsFor = chat.Id;
        _detailsChat = chat;
        _detailsPageOpen = false;
        UpdateDetailsClose();
        // Someone else's info starts at its top.
        _detailsScroll.ChangeView(null, 0, null, true);
        _detailsTitle.Text = chat.Kind switch
        {
            "group" => Strings.T("Group info"),
            _ => Strings.T("Contact info"),
        };
        LetGoOfInfo();
        _detailsBody.Children.Clear();
        _detailsShown = null;
        _detailsBuiltFor = null;
        // Opened afresh: its media asked for again (kept only between the
        // builds of one opening).
        _infoMedia = null;
        ForgetTiles("strip");
        // Shown before this session: all of it is here (its groups in
        // common, abouts and media kept with it), so it shows at once, in
        // one piece; the server's answer replaces it only if something changed.
        bool known = _detailsCache.TryGetValue(chat.Id, out JsonDocument? cached);
        if (known)
        {
            CancelReveal();
            TouchDetailsCache(chat.Id);
            ShowDetails(cached!.RootElement, fromCache: true);
        }
        else
        {
            // Built from what the chat list knows (its media asked for), and
            // hidden until the engine has sent all it knows of the chat
            // (MainWindow.DetailsReveal.cs): no part of it comes in later.
            HoldDetails(chat.Id);
            using JsonDocument placeholder = DetailsFromList(chat);
            ShowDetails(placeholder.RootElement);
        }
        // Already open (a member's info, or back to the group's): only its
        // content changes, sliding into place; else the pane slides in.
        ShowSidePane(_detailsPanel);
        if (known)
        {
            RevealDetails();
        }
        Engine.GetChatDetails(chat.Id);
    }

    /// <summary>A chat's info as the engine's first answer has it (the same
    /// fields), from the chat list: name, number or "Group", muted, archived.</summary>
    private static JsonDocument DetailsFromList(ChatItem chat)
    {
        string kind = chat.Kind == "group" ? "group" : "person";
        var json = new System.Text.Json.Nodes.JsonObject
        {
            ["chat"] = chat.Id,
            ["kind"] = kind,
            ["name"] = chat.Name,
            ["subtitle"] = kind switch
            {
                "group" => "Group",
                // Only phone-number ids carry a phone number; private ids (@lid,
                // @hosted.lid) show none, as WhatsApp's.
                _ when chat.Id.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) => "+" + chat.Id.Split('@')[0],
                _ => "",
            },
            ["about"] = "",
            ["username"] = "",
            ["created_by"] = "",
            ["created_at"] = 0,
            ["members"] = new System.Text.Json.Nodes.JsonArray(),
            ["media_count"] = 0,
            ["muted"] = chat.Muted,
            ["archived"] = chat.Archived,
            ["verified"] = chat.Verified,
            ["complete"] = false,
            ["ephemeral"] = 0,
            ["announce"] = false,
            ["locked"] = false,
            ["admin_add"] = false,
            ["approval"] = false,
        };
        return JsonDocument.Parse(json.ToJsonString());
    }

    /// <summary>The info on screen was built from a complete answer.</summary>
    private bool _detailsBuiltComplete;

    /// <summary>Each chat's last complete info, LRU-bounded and disposed on eviction.</summary>
    private const int DetailsCacheLimit = 24;
    private readonly Dictionary<string, JsonDocument> _detailsCache = new();
    private readonly LinkedList<string> _detailsCacheOrder = new();
    /// <summary>The info on screen, as text, to leave it be when it comes again unchanged.</summary>
    private string? _detailsShown;
    private string? _detailsBuiltFor;

    private void TouchDetailsCache(string chat)
    {
        _detailsCacheOrder.Remove(chat);
        _detailsCacheOrder.AddLast(chat);
    }

    private void CacheDetails(string chat, JsonDocument doc)
    {
        if (_detailsCache.TryGetValue(chat, out JsonDocument? previous) && !ReferenceEquals(previous, doc))
        {
            previous.Dispose();
        }
        _detailsCache[chat] = doc;
        TouchDetailsCache(chat);
        while (_detailsCacheOrder.Count > DetailsCacheLimit && _detailsCacheOrder.First is LinkedListNode<string> oldest)
        {
            _detailsCacheOrder.RemoveFirst();
            if (_detailsCache.Remove(oldest.Value, out JsonDocument? evicted))
            {
                evicted.Dispose();
            }
        }
    }

    private void ClearDetailsCache()
    {
        foreach (JsonDocument doc in _detailsCache.Values)
        {
            doc.Dispose();
        }
        _detailsCache.Clear();
        _detailsCacheOrder.Clear();
        _detailsShown = null;
    }

    /// <summary>A member's tag in the group whose member list their info was
    /// opened from: shown under their name there, as WhatsApp does.</summary>
    private (string Id, string Label)? _memberLabel;

    /// <summary>Back to what this was opened from.</summary>
    private bool DetailsBack()
    {
        if (_detailsFor is null)
        {
            return false;
        }
        if (_detailsPageOpen)
        {
            // From a page of the info (notifications, disappearing) to it.
            CloseDetailsPage();
            return true;
        }
        if (_detailsBack.Count == 0)
        {
            return false;
        }
        InfoBackTo(_detailsBack.Pop());
        return true;
    }

    private void HideDetails()
    {
        CancelReveal();
        StopReveal();
        _detailsDrillDirection = 0;
        _detailsBack.Clear();
        _memberLabel = null;
        _detailsPageOpen = false;
        _detailsFor = null;
        _communityInfoFor = null;
        // Opened again, it is asked for again: it may be another by then.
        _infoFaceFor = null;
        LetGoOfInfo();
        _infoMedia = null;
        ForgetTiles("strip");
        if (_detailsPanel is not null)
        {
            Motion.SlideOut(_detailsPanel);
        }
        ScheduleComposerFocusRestore();
    }

    /// <summary>What still comes for the info that was on screen (pictures,
    /// abouts, more of its members) has nowhere to go any more.</summary>
    private void LetGoOfInfo()
    {
        ForgetInfoPictures();
        _memberAbouts.Clear();
        _membersFill = null;
        _personAbout = null;
        _commonGroups = null;
        _infoStarred = null;
        _infoSwatch = null;
        _peopleSearch = null;
        _muteWatch.On(null, null);
    }

    private void ShowDetails(JsonElement json, bool fromCache = false)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        if (_detailsFor != chat)
        {
            return;
        }
        bool complete = json.TryGetProperty("complete", out JsonElement done) && done.GetBoolean();
        if (!complete && _detailsCache.ContainsKey(chat) && _detailsShown is not null)
        {
            // The archive's first answer is older than what is on screen.
            return;
        }
        string raw = json.GetRawText();
        if (raw == _detailsShown)
        {
            // The same again: no rebuild, so nothing flickers or scrolls back.
            return;
        }
        _detailsShown = raw;
        _detailsBuiltComplete = complete;
        // The same chat built again (its info changed): stay where it was.
        double keepAt = chat == _detailsBuiltFor ? _detailsScroll.VerticalOffset : 0;
        PeopleSearch.State? searching = chat == _detailsBuiltFor ? _peopleSearch?.Now : null;
        _detailsBuiltFor = chat;
        if (complete && !fromCache)
        {
            CacheDetails(chat, JsonDocument.Parse(raw));
        }
        if (_detailsPageOpen)
        {
            // One of its pages is on screen (a timer's, from a notice): the
            // info is built when Back returns to it, not over the page.
            _detailsShown = null;
            _detailsBuiltFor = null;
            return;
        }
        LetGoOfInfo();
        _detailsBody.Children.Clear();
        _detailsBody.Spacing = InfoGap;
        _infoBuiltDownTo = Math.Max(keepAt, _infoReturnAt);
        _infoBuilding = true;
        if (chat == _me)
        {
            // Our own info (from a group's list): as WhatsApp shows it.
            BuildOwnInfo(json);
        }
        else
        {
            BuildInfo(chat, json, complete);
        }
        _peopleSearch?.Resume(searching);
        RefillAbouts(chat);
        _infoBuilding = false;
        if (keepAt > 0)
        {
            ScrollInfoTo(keepAt);
        }
    }

    /// <summary>The info is being built, maybe again: what is known of it
    /// goes in with it. Only what comes later comes in on its own.</summary>
    private bool _infoBuilding;

    /// <summary>A group's info on screen has no members in it yet.</summary>
    private bool _infoNoMembers;

    /// <summary>At once, over what was just built.</summary>
    private void ScrollInfoTo(double at)
    {
        _detailsBody.UpdateLayout();
        _detailsScroll.ChangeView(null, at, null, true);
    }

    /// <summary>Between two cards.</summary>
    private const double InfoGap = 10;

    /// <summary>The number beside "Starred messages", and whose it is.</summary>
    private TextBlock? _infoStarred;
    private string _infoStarredOf = "";

    /// <summary>A person's or a group's info.</summary>
    private void BuildInfo(string chat, JsonElement json, bool complete)
    {
        bool group = json.GetProperty("kind").GetString() == "group";
        string name = json.GetProperty("name").GetString() ?? "";
        ChatItem? item = _allChats.FirstOrDefault(candidate => candidate.Id == chat);
        // Whether we are an admin, and what members may change.
        List<JsonElement> members = json.GetProperty("members").EnumerateArray().ToList();
        _infoNoMembers = group && members.Count == 0;
        bool iAmAdmin = members.Any(member => Flag(member, "me") && Flag(member, "admin"));
        bool canEdit = group && complete && members.Count > 0 && (iAmAdmin || !Flag(json, "locked"));

        // Who: the picture (drawn over its place here), the name, and the
        // number or how many there are.
        PersonPicture picture = PlacePicture(chat, name, group);
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        top.Children.Add(FaceButton(canEdit ? Strings.T("Change group icon") : Strings.T("View photo"), at =>
        {
            if (canEdit)
            {
                ShowGroupPictureMenu(chat, name, at, picture.ProfilePicture);
            }
            else
            {
                ShowFullPicture(chat, name, picture.ProfilePicture);
            }
        }));
        JsonElement? business = json.TryGetProperty("business", out JsonElement found) && found.ValueKind == JsonValueKind.Object ? found : null;
        bool verified = Flag(json, "verified") || (business is JsonElement sure && Flag(sure, "verified"));
        top.Children.Add(InfoName(name, verified, canEdit
            // Admins (or everyone, as the group allows) rename it here.
            ? InfoPieces.Tool(FluentIcons.Edit, Strings.T("Change group name"), () => _ = EditGroupTextAsync(chat, "name", name), 32, 32, 16, second: true)
            : null));
        string subtitle = json.GetProperty("subtitle").GetString() ?? "";
        if (group)
        {
            top.Children.Add(InfoLine(members.Count > 0 ? Strings.F($"Group · {members.Count} members") : Strings.Engine(subtitle)));
            if (Text(json, "community") is { Length: > 0 } community && Text(json, "community_name") is { Length: > 0 } communityName)
            {
                top.Children.Add(CommunityChip(community, communityName));
            }
        }
        else
        {
            AddPersonLines(top, chat, name, subtitle, Text(json, "username"), business);
        }
        string about = Text(json, "about").Trim();
        if (about.Length == 0 && canEdit)
        {
            Button add = InfoPieces.Small(InfoPieces.Words(Strings.T("Add group description"), 13, second: true), () => _ = EditGroupTextAsync(chat, "description", ""));
            add.HorizontalAlignment = HorizontalAlignment.Center;
            add.Margin = new Thickness(0, 6, 0, 0);
            top.Children.Add(add);
        }
        else if (group || (business is null && !verified))
        {
            // Business accounts describe themselves in the business card below
            // rather than carrying a personal About line under their category.
            var words = new InfoAbout(about, canEdit
                ? InfoPieces.Tool(FluentIcons.Edit, Strings.T("Change group description"), () => _ = EditGroupTextAsync(chat, "description", about), 30, 26, 15, second: true)
                : null);
            top.Children.Add(words.View);
            if (!group)
            {
                // A person's comes on its own, later ("abouts").
                _personAbout = words;
            }
        }
        top.Children.Add(InfoTiles(chat, name, group, item));
        _detailsBody.Children.Add(top);

        // A business's card: that it is one, what it says of itself, its
        // websites, email and address, as WhatsApp's contact info shows.
        if (business is JsonElement profile)
        {
            _detailsBody.Children.Add(BusinessCard(profile, verified));
        }
        _detailsBody.Children.Add(MediaCard(chat, name));
        if (json.GetProperty("media_count").GetInt32() > 0)
        {
            _infoMedia?.Expect();
        }
        if (group)
        {
            _detailsBody.Children.Add(MembersCard(chat, name, members, iAmAdmin, Flag(json, "admin_add") || !complete, item));
        }
        else
        {
            // The groups we share, when they arrive.
            _commonGroups = new Border { Visibility = Visibility.Collapsed };
            _detailsBody.Children.Add(_commonGroups);
            if (_commonCache.TryGetValue(chat, out JsonElement known))
            {
                FillCommonGroups(known);
            }
        }
        _detailsBody.Children.Add(SettingsCard(chat, name, json, item, group && iAmAdmin));
        // With someone never messaged, only blocking them.
        _detailsBody.Children.Add(ActionsCard(item ?? new ChatItem
        {
            Id = chat,
            Name = name,
            Kind = group ? "group" : "person",
            IsGroup = group,
            Blocked = _blocked.Any(person => person.Id == chat),
        }, item is not null, json.GetProperty("archived").GetBoolean(), Flag(json, "saved")));
        _detailsBody.Children.Add(InfoFoot(Strings.T("Messages are end-to-end encrypted. No one outside this chat, not even WhatsApp, can read them."),
            group ? CreatedText(json) : null));
    }

    // --- under the picture ---------------------------------------------------------

    /// <summary>The name, large, the badge of a verified business after it,
    /// and what changes it.</summary>
    private static FrameworkElement InfoName(string name, bool verified, Button? pencil)
    {
        var text = new TextBlock
        {
            Text = name,
            FontFamily = Res<FontFamily>("DisplayFontFamily"),
            FontSize = 22,
            LineHeight = 28,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(text, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        // As much on its left as the button takes on its right: the name
        // itself is in the middle.
        double side = pencil is null ? 0 : pencil.Width + 2;
        var row = new Grid { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(side, 12, 0, 0), ColumnSpacing = 2 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        var after = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (verified)
        {
            FrameworkElement badge = VerifiedBadge(18);
            badge.Margin = new Thickness(4, 0, 0, 0);
            after.Children.Add(badge);
        }
        if (pencil is not null)
        {
            after.Children.Add(pencil);
        }
        Grid.SetColumn(after, 1);
        row.Children.Add(after);
        return row;
    }

    private static TextBlock InfoLine(string text) => new()
    {
        Text = text,
        FontSize = 13.5,
        LineHeight = 19,
        Margin = new Thickness(0, 2, 0, 0),
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
    };

    /// <summary>A person's number (to copy), what kind of business they are,
    /// their username, and their tag in the group their info was opened from.</summary>
    private void AddPersonLines(StackPanel top, string chat, string name, string number, string username, JsonElement? business)
    {
        if (number.Length > 0)
        {
            string shown = Phone.Format(number);
            TextBlock line = InfoLine(shown);
            line.Margin = new Thickness(0);
            line.VerticalAlignment = VerticalAlignment.Center;
            Button copy = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.Copy, 14, Res<Brush>("TextFillColorSecondaryBrush")), 26, Strings.T("Copy number"), () =>
            {
                CopyText(shown);
                Toast(Strings.T("Number copied"));
            });
            copy.Width = 28;
            top.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Height = 26,
                Spacing = 2,
                // The number itself in the middle.
                Margin = new Thickness(30, 0, 0, 0),
                Children = { line, copy },
            });
        }
        // A business: its category under its number ("Other"), as WhatsApp's.
        if (business is JsonElement shop && Text(shop, "category") is { Length: > 0 } category)
        {
            top.Children.Add(InfoLine(Strings.BusinessCategory(category)));
        }
        // Not again under the name when it is the name (one known only by it).
        if (username.Length > 0 && name != "@" + username)
        {
            top.Children.Add(InfoLine("@" + username));
        }
        if (_memberLabel is { } tag && tag.Id == chat && tag.Label.Length > 0)
        {
            top.Children.Add(TagPill(tag.Id, tag.Label));
        }
    }

    /// <summary>A member's tag as their bubbles show it: a pill in their colour.</summary>
    private static Border TagPill(string id, string label) => new()
    {
        Padding = new Thickness(10, 2, 10, 3),
        CornerRadius = new CornerRadius(11),
        Background = Faces.Tint(id),
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 6, 0, 0),
        Child = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            Foreground = Faces.Ink(id),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 280,
        },
    };

    /// <summary>The community a group is in; clicked, its info.</summary>
    private FrameworkElement CommunityChip(string community, string name)
    {
        TextBlock words = InfoPieces.Words(Strings.F($"In the {name} community"), 13);
        words.MaxWidth = 280;
        var chip = new Button
        {
            Height = 30,
            Padding = new Thickness(6, 0, 8, 0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 9, 0, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    TileAvatar(community, 20, square: true),
                    words,
                    FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 12, Res<Brush>("TextFillColorSecondaryBrush")),
                },
            },
        };
        chip.Click += (_, _) => InfoOnTo(() => ShowCommunityInfo(community, keepBack: true));
        return Cursors.Hand(chip);
    }

    /// <summary>What is done most: a call, the chat's search (or, when it
    /// isn't the chat that is open, the chat itself), and its quiet.</summary>
    private Grid InfoTiles(string chat, string name, bool group, ChatItem? item)
    {
        var tiles = new List<FrameworkElement>();
        void Calls()
        {
            if (Callable(chat, group ? "group" : "person"))
            {
                tiles.Add(new InfoTile(FluentIcons.Call, Strings.T("Voice"), () => Call(chat)).View);
                tiles.Add(new InfoTile(FluentIcons.Video, Strings.T("Video", "call"), () => VideoCall(chat)).View);
            }
        }
        if (group)
        {
            Calls();
        }
        tiles.Add(chat == _open?.Id
            ? new InfoTile(FluentIcons.Search, Strings.T("Search"), ShowFindBar).View
            : new InfoTile(FluentIcons.Chat, Strings.T("Message"), () =>
            {
                HideDetails();
                OpenChatById(chat, name);
            }).View);
        if (!group)
        {
            Calls();
        }
        if (item is not null)
        {
            tiles.Add(MuteTile(item, _muteWatch));
        }
        Grid row = InfoPieces.Tiles(tiles);
        row.Margin = new Thickness(0, 16, 0, 0);
        return row;
    }

    /// <summary>The chat whose quiet a pane shows, followed while it does:
    /// it can be muted from elsewhere, and from the phone.</summary>
    private sealed class MuteWatch
    {
        private (ChatItem Chat, System.ComponentModel.PropertyChangedEventHandler Heard)? _watched;

        /// <param name="chat">Followed in place of the last one; none, nobody.</param>
        public void On(ChatItem? chat, Action? changed)
        {
            if (_watched is { } before)
            {
                before.Chat.PropertyChanged -= before.Heard;
                _watched = null;
            }
            if (chat is null || changed is null)
            {
                return;
            }
            void Heard(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName is null or "" or nameof(ChatItem.Muted))
                {
                    changed();
                }
            }
            chat.PropertyChanged += Heard;
            _watched = (chat, Heard);
        }
    }

    private readonly MuteWatch _muteWatch = new();

    /// <summary>Mutes the chat (for how long, WhatsApp's dialog asks), or
    /// lets it be heard again.</summary>
    /// <param name="watch">The pane's it is in.</param>
    private Button MuteTile(ChatItem chat, MuteWatch watch)
    {
        var tile = new InfoTile(FluentIcons.Bell, Strings.T("Mute"), () =>
        {
            if (chat.Muted)
            {
                Engine.MuteChat(chat.Id, false);
            }
            else
            {
                _ = MuteDialogAsync(chat.Id);
            }
        }, chat.Id == _open?.Id ? ChatAccent.Text : Res<Brush>("AccentTextFillColorPrimaryBrush"));
        void Show(bool still) => tile.Set(chat.Muted, chat.Muted ? FluentIcons.BellOff : FluentIcons.Bell,
            chat.Muted ? Strings.T("Muted", "chat") : Strings.T("Mute"), still);
        Show(still: true);
        watch.On(chat, () => Show(still: false));
        return tile.View;
    }

    // --- cards ------------------------------------------------------------------

    /// <summary>What the chat is set to, each its own page, and for a group's
    /// admins what members may do, who asks to join, and the link to join by.</summary>
    private FrameworkElement SettingsCard(string chat, string name, JsonElement json, ChatItem? item, bool admin)
    {
        bool muted = json.GetProperty("muted").GetBoolean();
        uint seconds = json.TryGetProperty("ephemeral", out JsonElement timer) ? timer.GetUInt32() : 0;
        _ephemeral[chat] = seconds;
        // A change since (here, or by anyone) wins over a kept older info.
        if (_ephemeralChanged.TryGetValue(chat, out uint changed))
        {
            seconds = changed;
        }
        Border card = InfoPieces.Card(new Thickness(4, 5, 4, 5),
            InfoPieces.Setting(FluentIcons.Bell, Strings.T("Notifications"), _settings.SilentChats.Contains(chat) ? Strings.T("Silent") : "",
                () => ShowNotificationsPage(chat, item?.Muted ?? muted), out _),
            InfoPieces.Setting(FluentIcons.Timer, Strings.T("Disappearing messages"), DisappearingText(seconds),
                () => ShowDisappearingPage(chat), out _disappearingValue));
        var rows = (StackPanel)card.Child;
        if (item is not null)
        {
            (string theme, FrameworkElement swatch) = InfoTheme(chat);
            rows.Children.Add(InfoPieces.Setting(FluentIcons.Color, Strings.T("Chat theme"), theme, () => ShowChatThemePage(chat), out _, swatch));
        }
        rows.Children.Add(InfoPieces.Setting(FluentIcons.Star, Strings.T("Starred messages"), CountText(StarredOf(chat)), () => ShowStarredPane(chat, name), out _infoStarred));
        _infoStarredOf = chat;
        if (HasSecurityCode(chat))
        {
            rows.Children.Add(InfoPieces.Setting(FluentIcons.Lock, Strings.T("Security code"), "", () => ShowSecurityCode(chat, name), out _));
        }
        if (admin)
        {
            bool locked = Flag(json, "locked"), announce = Flag(json, "announce"), adminAdd = Flag(json, "admin_add"),
                approval = Flag(json, "approval"), reports = Flag(json, "allow_admin_reports");
            rows.Children.Add(InfoPieces.Line());
            rows.Children.Add(InfoPieces.Setting(FluentIcons.PeopleSettings, Strings.T("Group permissions"), "",
                () => ShowGroupSettingsPage(chat, locked, announce, adminAdd, approval, reports), out _));
            rows.Children.Add(InfoPieces.Setting(FluentIcons.PersonClock, Strings.T("Pending requests"), "", () => ShowJoinRequestsPage(chat), out _));
            rows.Children.Add(InfoPieces.Setting(FluentIcons.Link, Strings.T("Invite to group via link"), "", () => ShowInvitePage(chat, name), out _));
        }
        return card;
    }

    /// <summary>A chat's theme, for its row: the name of the one picked for
    /// it, and what it looks like, small: its paper, and a bubble of each
    /// side's.</summary>
    private (string Name, FrameworkElement Swatch) InfoTheme(string chat)
    {
        bool own = _settings.ChatThemes.TryGetValue(chat, out ChatThemeOverride? custom);
        string name = !own ? Strings.T("Default")
            : custom!.WallpaperImage.Length > 0 ? Strings.T("Custom")
            : ChatThemes.FirstOrDefault(theme => custom.Bubble == (theme.Bubble is uint bubble ? HexText(bubble) : "")
                && custom.Wallpaper == (theme.Wallpaper is uint paper ? HexText(paper) : ""))?.Name ?? Strings.T("Custom");
        Border bubble = Bar(14, null, HorizontalAlignment.Right, VerticalAlignment.Bottom);
        static Border Bar(double width, Brush? fill, HorizontalAlignment side, VerticalAlignment end) => new()
        {
            Width = width,
            Height = 5,
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(2.5),
            HorizontalAlignment = side,
            VerticalAlignment = end,
            Background = fill,
        };
        var swatch = new Border
        {
            Width = 30,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Child = new Grid
            {
                Children =
                {
                    Bar(12, Res<Brush>("ControlStrongFillColorDisabledBrush"), HorizontalAlignment.Left, VerticalAlignment.Top),
                    bubble,
                },
            },
        };
        // Both colours are the chat's own, one for each of the app's themes.
        void Paint()
        {
            swatch.Background = new SolidColorBrush(Paper(EffectiveThemeFor(chat).Paper ?? Hex(0xF5F1EB)));
            Accent.Palette colours = PaletteForBubble(own ? custom!.Bubble : _settings.ChatBubble) ?? Accent.WhatsApp;
            bubble.Background = new SolidColorBrush(colours.Fill(Theme.Current));
        }
        Paint();
        _infoSwatch = Paint;
        return (name, swatch);
    }

    /// <summary>Paints the chat theme's row again.</summary>
    private Action? _infoSwatch;

    /// <summary>The app went light or dark with the pane open: what is
    /// painted for one of them, not by a brush that follows, is painted
    /// again.</summary>
    private void InfoThemeChanged()
    {
        if (_detailsFor is null || _detailsPageOpen)
        {
            return;
        }
        _infoSwatch?.Invoke();
        if (_infoFaceFor is string shown)
        {
            GlowOf(shown);
        }
    }

    /// <summary>What can be done with the chat: what it keeps, two in a row,
    /// then what ends it. With someone never messaged, only blocking them.</summary>
    private FrameworkElement ActionsCard(ChatItem chat, bool hasChat, bool archived, bool saved)
    {
        Border card = InfoPieces.Card(new Thickness(4, 5, 4, 5));
        var rows = (StackPanel)card.Child;
        if (hasChat)
        {
            rows.Children.Add(InfoPieces.Pairs(new[]
            {
                InfoPieces.Deed(FluentIcons.Export, Strings.T("Export"), false, () => Engine.ExportChat(chat.Id)),
                InfoPieces.Deed(archived ? FluentIcons.Unarchive : FluentIcons.Archive, archived ? Strings.T("Unarchive") : Strings.T("Archive"), false, () =>
                {
                    Engine.ArchiveChat(chat.Id, !archived);
                    HideDetails();
                }),
                InfoPieces.Deed(FluentIcons.Broom, Strings.T("Clear"), false, () => _ = ClearChatAsync(chat)),
                InfoPieces.Deed(FluentIcons.Report, Strings.T("Report"), false, () => _ = ReportAsync(chat)),
            }));
            rows.Children.Add(InfoPieces.Line());
        }
        var last = new List<FrameworkElement>
        {
            chat.IsGroup
                ? InfoPieces.Deed(FluentIcons.Exit, Strings.T("Exit group"), true, () => _ = LeaveGroupAsync(chat))
                : InfoPieces.Deed(FluentIcons.Block, chat.Blocked ? Strings.T("Unblock") : Strings.T("Block"), false, () => _ = BlockAsync(chat)),
        };
        if (saved)
        {
            last.Add(InfoPieces.Deed(FluentIcons.PersonDelete, Strings.T("Delete contact"), true, () => _ = DeleteContactAsync(chat)));
        }
        if (hasChat)
        {
            last.Add(InfoPieces.Deed(FluentIcons.Delete, Strings.T("Delete chat"), true, () => _ = DeleteChatAsync(chat)));
        }
        rows.Children.Add(InfoPieces.Pairs(last));
        return card;
    }

    /// <summary>The last words: that it is encrypted (in full when pointed
    /// at), and what else there is to say.</summary>
    private static FrameworkElement InfoFoot(string encryption, (string Text, string Tip)? more)
    {
        Brush? ink = Res<Brush>("TextFillColorSecondaryBrush");
        var locked = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { FluentIcons.MakeSmall(FluentIcons.Small.Lock, 13, ink), InfoPieces.Words(Strings.T("End-to-end encrypted", "chat"), 12.5, second: true) },
        };
        ToolTipService.SetToolTip(locked, encryption);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(locked, encryption);
        var foot = new StackPanel { Spacing = 5, Margin = new Thickness(0, 6, 0, 0), Children = { locked } };
        if (more is { } said)
        {
            TextBlock line = InfoPieces.Words(said.Text, 12.5, second: true);
            line.TextWrapping = TextWrapping.Wrap;
            line.TextAlignment = TextAlignment.Center;
            line.HorizontalAlignment = HorizontalAlignment.Center;
            if (said.Tip.Length > 0)
            {
                ToolTipService.SetToolTip(line, said.Tip);
            }
            foot.Children.Add(line);
        }
        return foot;
    }

    /// <summary>Who made a group, and the day; the hour too, pointed at.</summary>
    private static (string Text, string Tip)? CreatedText(JsonElement json)
    {
        string by = Phone.Name(Text(json, "created_by"));
        long at = json.GetProperty("created_at").GetInt64();
        if (at <= 0)
        {
            return by.Length == 0 ? null : (by == "You" ? Strings.T("Created by you") : Strings.F($"Created by {by}"), "");
        }
        DateTime when = DateTimeOffset.FromUnixTimeSeconds(at).LocalDateTime;
        string day = when.ToString(Strings.Dates("d MMMM yyyy"));
        return (by == "You" ? Strings.F($"Created by you on {day}")
            : by.Length > 0 ? Strings.F($"Created by {by} on {day}")
            : Strings.F($"Created {day}"), when.ToString("f"));
    }

    private void RefillAbouts(string chat)
    {
        if (_aboutsCache.TryGetValue(chat, out Dictionary<string, string>? known))
        {
            FillAbouts(known);
        }
    }

    /// <summary>The place of the groups we share with a person; not seen
    /// while there are none.</summary>
    private Border? _commonGroups;

    /// <summary>Where abouts go when they come: under the person's name, and
    /// in each member's line, by the number part of their id.</summary>
    private InfoAbout? _personAbout;
    private readonly Dictionary<string, MemberLine> _memberAbouts = new();
    private readonly Dictionary<string, Dictionary<string, string>> _aboutsCache = new();

    /// <summary>The "abouts" event.</summary>
    private void AboutsArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        var abouts = json.GetProperty("abouts").EnumerateObject()
            .ToDictionary(pair => pair.Name, pair => pair.Value.GetString() ?? "");
        // Kept: the pane is built again when other details come. The
        // engine's kept ones come first, then the server's: merged.
        if (_aboutsCache.TryGetValue(chat, out Dictionary<string, string>? known))
        {
            foreach ((string key, string text) in abouts)
            {
                known[key] = text;
            }
            abouts = known;
        }
        _aboutsCache[chat] = abouts;
        if (chat == _detailsFor)
        {
            FillAbouts(abouts);
        }
        if (chat == _revealFor)
        {
            TryRevealDetails();
        }
    }

    private void FillAbouts(Dictionary<string, string> abouts)
    {
        if (_personAbout is { } person && _detailsFor is string chat
            && abouts.TryGetValue(chat.Split('@')[0], out string? own) && own.Trim().Length > 0)
        {
            string about = own.Trim();
            if (!_infoBuilding && _revealFor is null && person.View.Visibility == Visibility.Collapsed)
            {
                // Late: the tiles and cards make room for it.
                Motion.Reflow(person.View, () => person.Text = about, () => new[] { person.View });
            }
            else
            {
                person.Text = about;
            }
        }
        foreach ((string key, MemberLine line) in _memberAbouts)
        {
            if (abouts.TryGetValue(key, out string? text) && text.Trim().Length > 0)
            {
                line.About = text.Trim();
            }
        }
    }

    /// <summary>A row that does something when clicked, lit under the pointer.</summary>
    private static FrameworkElement ClickableRow(FrameworkElement row, Action click)
    {
        var holder = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(4) };
        holder.Children.Add(row);
        holder.PointerEntered += (_, _) => holder.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
        holder.PointerExited += (_, _) => holder.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Cursors.Clickable(holder);
        holder.Tapped += (_, _) => click();
        return holder;
    }

    private static Brush? DangerBrush => Theme.Brush("SystemFillColorCriticalBrush");

    /// <summary>The "common_groups" event: the groups shared with the person
    /// whose info is open.</summary>
    private void CommonGroupsArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        // Kept: the pane is built again when the rest of the details come.
        JsonElement groups = json.GetProperty("groups").Clone();
        _commonCache[chat] = groups;
        if (chat == _detailsFor)
        {
            FillCommonGroups(groups);
        }
        TryRevealDetails();
    }

    private readonly Dictionary<string, JsonElement> _commonCache = new();

    /// <summary>What the groups card on screen was filled with: the same
    /// list again (the server's answer after the kept one) leaves it be.</summary>
    private (Border Place, string Raw)? _commonFilled;

    private void FillCommonGroups(JsonElement list)
    {
        if (_commonGroups is null)
        {
            return;
        }
        string raw = list.GetRawText();
        if (_commonFilled is (Border place, string shown) && ReferenceEquals(place, _commonGroups) && shown == raw)
        {
            return;
        }
        _commonFilled = (_commonGroups, raw);
        List<JsonElement> groups = list.EnumerateArray().ToList();
        Border? card = groups.Count == 0 ? null : ListCard(
            groups.Count == 1 ? Strings.T("1 group in common") : Strings.F($"{groups.Count} groups in common"),
            groups, GroupsShown,
            group =>
            {
                string members = string.Join(", ", group.GetProperty("members").EnumerateArray()
                    .Select(member => Strings.Us(Phone.Name(member.GetString() ?? ""))));
                return GroupRow(Text(group, "id"), Text(group, "name"), members);
            },
            group => InfoPicture(Text(group, "id"), Text(group, "name"), true, 24),
            rest => rest == 1 ? Strings.T("1 more group") : Strings.F($"{rest} more groups"));
        Border at = _commonGroups;
        void Put()
        {
            at.Child = card;
            at.Visibility = card is null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (!_infoBuilding && _revealFor is null && card is not null && at.Visibility == Visibility.Collapsed)
        {
            // Late, from the server: what is under it makes room.
            Motion.Reflow(at, Put, () => new[] { at });
        }
        else
        {
            Put();
        }
    }

    /// <summary>How many groups a card lists before the rest are asked for.</summary>
    private const int GroupsShown = 3;

    /// <summary>A card of the first few of a list, and a row for the rest of
    /// them, which come in its place.</summary>
    private static Border ListCard(string title, List<JsonElement> all, int first, Func<JsonElement, FrameworkElement> row,
        Func<JsonElement, FrameworkElement> face, Func<int, string> more)
    {
        Border card = InfoPieces.Card(new Thickness(4, 0, 4, 6), InfoPieces.Head(title));
        var rows = (StackPanel)card.Child;
        // One more takes no more room than saying so.
        int shown = all.Count <= first + 1 ? all.Count : first;
        foreach (JsonElement item in all.Take(shown))
        {
            rows.Children.Add(row(item));
        }
        if (shown < all.Count)
        {
            Button rest = null!;
            rest = InfoPieces.More(all.Skip(shown).Take(3).Select(face).ToList(), more(all.Count - shown), () =>
            {
                List<FrameworkElement> others = all.Skip(shown).Select(row).ToList();
                Motion.Reflow(card, () =>
                {
                    rows.Children.Remove(rest);
                    foreach (FrameworkElement other in others)
                    {
                        rows.Children.Add(other);
                    }
                }, () => others);
            });
            rows.Children.Add(rest);
        }
        return card;
    }

    /// <summary>A group in a card: its chat opens when clicked.</summary>
    private FrameworkElement GroupRow(string id, string name, string line)
    {
        TextBlock? under = line.Length > 0 ? InfoPieces.Words(line, 12.5, second: true) : null;
        Button row = InfoPieces.Row(InfoPieces.Person(InfoPicture(id, name, true, InfoPieces.Face), InfoPieces.Words(name, 14), under, null), InfoPieces.PersonHeight, () =>
        {
            HideDetails();
            OpenChatById(id, name);
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, name);
        if (line.Length > 0)
        {
            ToolTipService.SetToolTip(row, line);
        }
        return row;
    }

    // --- members ----------------------------------------------------------------

    /// <summary>A group's members: us first, then admins, then everyone by
    /// name; a search of them, and adding more.</summary>
    private FrameworkElement MembersCard(string chat, string name, List<JsonElement> members, bool iAmAdmin, bool adminAdd, ChatItem? item)
    {
        var rows = new StackPanel();
        // Kept apart from the info's document, which may be let go (a newer
        // answer, or the cache full) while rows are still made.
        List<JsonElement> listed = members.Count > MembersShown ? members.Select(member => member.Clone()).ToList() : members;
        var tools = new List<UIElement>();
        PeopleSearch? search = null;
        if (members.Count > MembersShown)
        {
            _peopleSearch = search = new PeopleSearch(wanted => FillMemberRows(rows, listed, chat, name, iAmAdmin, wanted));
            tools.Add(search.Tool);
        }
        // As WhatsApp has it: who may add people sees so.
        ChatItem? group = item ?? (_open?.Id == chat ? _open : null);
        if (members.Count > 0 && group is not null && (iAmAdmin || !adminAdd))
        {
            tools.Add(InfoPieces.Tool(FluentIcons.PersonAdd, Strings.T("Add"), Strings.T("Add member"), () => _ = AddMembersAsync(group)));
        }
        Border card = InfoPieces.Card(new Thickness(4, 0, 4, 6),
            InfoPieces.Head(members.Count > 0 ? Strings.F($"{members.Count} members") : Strings.T("Members"), tools.ToArray()));
        var inside = (StackPanel)card.Child;
        if (search is not null)
        {
            inside.Children.Add(search.Box);
        }
        inside.Children.Add(rows);
        if (members.Count == 0)
        {
            TextBlock waiting = InfoPieces.Words(Strings.T("Loading…"), 12.5, second: true);
            waiting.Margin = new Thickness(10, 0, 10, 8);
            rows.Children.Add(waiting);
        }
        else
        {
            AskProfileOnce();
            FillMemberRows(rows, listed, chat, name, iAmAdmin, "");
        }
        return card;
    }

    /// <summary>How many of a group's members its info lists at first, then
    /// the rest when asked for: a big group's every row (each with its
    /// picture, asked for) made at once held the pane blank until done.</summary>
    private const int MembersShown = 5;

    /// <summary>Rows made at a time once the first are showing, each batch
    /// when the window is free, so the pane stays responsive.</summary>
    private const int MembersBatch = 25;

    /// <summary>The search of the people listed in the info on screen.</summary>
    private PeopleSearch? _peopleSearch;

    /// <summary>The members list being filled; a newer fill (a search, the
    /// info again) stops an older one.</summary>
    private object? _membersFill;

    /// <summary>A group's member rows: the first few, and one row for the
    /// rest; with a search, those it matches. Rows past the first come in
    /// batches as the window is free.</summary>
    private void FillMemberRows(StackPanel rows, List<JsonElement> members, string group, string groupName, bool iAmAdmin, string wanted)
    {
        var fill = new object();
        _membersFill = fill;
        rows.Children.Clear();
        List<JsonElement> matching = wanted.Length == 0
            ? members
            : members.Where(member => MemberMatches(member, wanted)).ToList();
        if (wanted.Length > 0 && matching.Count == 0)
        {
            TextBlock none = InfoPieces.Words(Strings.T("No contacts found"), 12.5, second: true);
            none.Margin = new Thickness(10, 0, 10, 8);
            rows.Children.Add(none);
            return;
        }
        // All of them were listed and the pane was down among them: as many
        // at once as it takes to be there again.
        int first = wanted.Length > 0 ? MembersBatch
            : _allMembers ? Math.Max(MembersBatch, (int)((_infoBuiltDownTo + _detailsScroll.ViewportHeight) / InfoPieces.PersonHeight))
            : matching.Count == MembersShown + 1 ? matching.Count
            : MembersShown;
        int shown = Math.Min(matching.Count, first);
        for (int i = 0; i < shown; i++)
        {
            rows.Children.Add(MemberRow(matching[i], group, groupName, iAmAdmin));
        }
        void More(int from)
        {
            int next = from;
            void Batch()
            {
                if (_membersFill != fill)
                {
                    return;
                }
                int end = Math.Min(matching.Count, next + MembersBatch);
                for (; next < end; next++)
                {
                    rows.Children.Add(MemberRow(matching[next], group, groupName, iAmAdmin));
                }
                if (next < matching.Count)
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Batch);
                }
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Batch);
        }
        if (shown >= matching.Count)
        {
            return;
        }
        if (wanted.Length > 0 || _allMembers)
        {
            // Every one, a batch at a time.
            More(shown);
            return;
        }
        int rest = matching.Count - shown;
        Button others = null!;
        others = InfoPieces.More(
            matching.Skip(shown).Take(3).Select(member => (FrameworkElement)InfoPicture(Text(member, "id"), Text(member, "name"), false, 24)).ToList(),
            Strings.F($"{rest} more people"), () =>
            {
                _allMembers = true;
                // Those that can be seen at once, together; the rest after.
                int now = Math.Min(matching.Count, shown + MembersBatch);
                List<FrameworkElement> next = matching.GetRange(shown, now - shown).Select(member => MemberRow(member, group, groupName, iAmAdmin)).ToList();
                Motion.Reflow(rows, () =>
                {
                    rows.Children.Remove(others);
                    foreach (FrameworkElement row in next)
                    {
                        rows.Children.Add(row);
                    }
                }, () => next);
                if (now < matching.Count)
                {
                    More(now);
                }
            });
        rows.Children.Add(others);
    }

    /// <summary>Whether a member's name or number has the text searched.</summary>
    private static bool MemberMatches(JsonElement member, string wanted)
    {
        string name = member.TryGetProperty("name", out JsonElement named) ? Strings.Us(named.GetString() ?? "") : "";
        if (NameHas(name, wanted))
        {
            return true;
        }
        string digits = new(wanted.Where(char.IsDigit).ToArray());
        string number = member.TryGetProperty("number", out JsonElement n) ? n.GetString() ?? "" : "";
        return digits.Length > 0 && digits.Length == wanted.Count(c => !char.IsWhiteSpace(c) && c != '+' && c != '-')
            && number.Contains(digits, StringComparison.Ordinal);
    }

    private FrameworkElement MemberRow(JsonElement member, string group, string groupName, bool iAmAdmin)
    {
        string id = member.GetProperty("id").GetString() ?? "";
        string jid = member.TryGetProperty("jid", out JsonElement wire) ? wire.GetString() ?? id : id;
        bool admin = member.GetProperty("admin").GetBoolean();
        bool me = member.GetProperty("me").GetBoolean();
        string name = me ? Strings.T("You") : member.GetProperty("name").GetString() ?? id;
        bool saved = member.TryGetProperty("saved", out JsonElement s) && s.GetBoolean();
        string number = member.TryGetProperty("number", out JsonElement n) ? Phone.Format(n.GetString() ?? "") : "";
        // Someone not in our contacts: the name they chose, after a "~", and
        // their number on the right, as WhatsApp lists them.
        string shown = me || saved ? name : name.StartsWith('+') ? Phone.Name(name) : "~" + name;
        string person = me ? _me : id;
        string label = Text(member, "label").Trim();
        // Under the name, on one line: their tag in the group, and what they
        // say about themselves, which comes later, with everyone's ("abouts").
        string key = person.Split('@')[0];
        var line = new MemberLine(label, me ? OwnLabelButton(group, groupName, label) : null);
        // Made after everyone's came (a big group's later rows): its own at once.
        line.About = me ? OwnAbout()
            : _aboutsCache.TryGetValue(group, out Dictionary<string, string>? abouts) && abouts.TryGetValue(key, out string? kept) ? kept.Trim()
            : "";
        _memberAbouts[key] = line;
        // On the right: that they are an admin, and the number of someone
        // not saved.
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        if (admin)
        {
            Border tag = InfoPieces.Tag(Strings.T("Admin"));
            tag.HorizontalAlignment = HorizontalAlignment.Right;
            words.Children.Add(tag);
        }
        if (!me && !saved && number.Length > 0 && shown != number)
        {
            TextBlock digits = InfoPieces.Words(number, 12, second: true);
            digits.HorizontalAlignment = HorizontalAlignment.Right;
            words.Children.Add(digits);
        }
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { words } };
        Grid inside = InfoPieces.Person(InfoPicture(person, name, false, InfoPieces.Face), InfoPieces.Words(shown, 14), line.View, end);
        // Their contact info (ours too), with a way back (Esc) and to their chat.
        Button row = InfoPieces.Row(inside, InfoPieces.PersonHeight, () =>
        {
            if (person.Length == 0)
            {
                return;
            }
            ChatItem info = _allChats.FirstOrDefault(chat => chat.Id == person)
                ?? new ChatItem { Id = person, Name = name, Kind = "person" };
            InfoOnTo(() =>
            {
                _memberLabel = (person, label);
                ShowDetails(info, true);
            });
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, admin ? $"{shown}, {Strings.T("Admin")}" : shown);
        if (!me)
        {
            // Message them; for admins, make admin, dismiss, remove.
            AddMemberMenu(row, end, group, groupName, id, jid, shown, admin, iAmAdmin);
        }
        return row;
    }

    /// <summary>The line under a member's name: their tag, and their about
    /// once it is known. Ours has a button for the tag.</summary>
    private sealed class MemberLine
    {
        private readonly TextBlock _words;
        private readonly string _tag;
        private readonly bool _button;

        public FrameworkElement View { get; }

        public MemberLine(string tag, Button? own)
        {
            _tag = tag;
            _button = own is not null;
            _words = InfoPieces.Words("", 12.5, second: true);
            if (own is null)
            {
                View = _words;
            }
            else
            {
                var both = new Grid();
                both.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                both.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_words, 1);
                both.Children.Add(own);
                both.Children.Add(_words);
                View = both;
            }
            About = "";
        }

        public string About
        {
            set
            {
                string text = _button ? (value.Length > 0 ? " · " + value : "")
                    : string.Join(" · ", new[] { _tag, value }.Where(part => part.Length > 0));
                _words.Text = text;
                _words.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                ToolTipService.SetToolTip(_words, text.Length > 0 && !_button ? text : null);
            }
        }
    }

    /// <summary>A tap that landed on a button inside <paramref name="row"/>:
    /// the button's, not the row's.</summary>
    private static bool FromButton(object source, UIElement row)
    {
        for (var node = source as DependencyObject; node is not null && !ReferenceEquals(node, row); node = VisualTreeHelper.GetParent(node))
        {
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>An element taken out of whatever holds it, to be placed
    /// again; false when it can't be (then a new one is made instead). Both
    /// the parent it was given and the one it is drawn in are asked: the
    /// first isn't always told.</summary>
    private static bool TryDetach(FrameworkElement element)
    {
        try
        {
            foreach (DependencyObject? holder in new[] { element.Parent, VisualTreeHelper.GetParent(element) })
            {
                switch (holder)
                {
                    case Panel panel:
                        panel.Children.Remove(element);
                        break;
                    case Border border when ReferenceEquals(border.Child, element):
                        border.Child = null;
                        break;
                    case ContentControl control when ReferenceEquals(control.Content, element):
                        control.Content = null;
                        break;
                }
            }
            return element.Parent is null && VisualTreeHelper.GetParent(element) is null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>A person's or group's picture, filled in when it arrives.</summary>
    private PersonPicture Picture(string id, string name, bool isGroup, double size)
    {
        bool own = id.Length > 0 && id == _me;
        if (own && _meName.Text.Length > 0)
        {
            // "You" is what we are called beside it: its letters are ours.
            name = _meName.Text;
        }
        ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
        // Decoded already this session: shown at once, no letters first.
        // (The chat list's own may not be decoded yet, if its row is off
        // screen: the file is decoded here instead, before it shows.)
        string known = PictureFile(id);
        // One the list has on screen is there at once, like the open chat's.
        ImageSource? listed = chat?.Avatar is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } drawn
            && ChatList.ContainerFromItem(chat) is not null ? drawn : null;
        ImageSource? source = (size >= 80 ? _hiResCache.GetValueOrDefault(id) : null)
            ?? _pictureCache.GetValueOrDefault(id)
            ?? (own ? _meAvatar.ProfilePicture : null)
            ?? (id == _open?.Id && _open?.Avatar is ImageSource openAvatar ? openAvatar : null)
            ?? listed
            ?? (known.Length > 0 && File.Exists(known) ? null : chat?.Avatar);
        bool hasDisk = source is null && known.Length > 0 && File.Exists(known);
        bool knownEmpty = source is null && !hasDisk && _noPicture.Contains(id);
        bool pending = source is null && !knownEmpty && id.Length > 0;
        PersonPicture picture = Faces.Make(id, name, size, source, isGroup);
        if (pending)
        {
            Faces.Wait(picture);
        }
        if (name.Length > 0)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picture, name);
        }
        if (source is not null && size >= 80 && _hiResCache.ContainsKey(id))
        {
            picture.Tag = "hires";
        }
        if (hasDisk)
        {
            // A picture on disk, not decoded yet: unseen until it is, then
            // there, rather than the letters first.
            picture.Opacity = 0;
            _ = ShowWhenReadyAsync(picture, id, known, isGroup);
            return picture;
        }
        if (pending)
        {
            if (!_detailsPictures.TryGetValue(id, out List<PersonPicture>? waiting))
            {
                _detailsPictures[id] = waiting = new List<PersonPicture>();
                Engine.GetAvatar(id);
            }
            waiting.Add(picture);
            _ = ShowNoneSoonAsync(picture, isGroup);
        }
        return picture;
    }

    /// <summary>Those in the info pane that wait for their picture. The list
    /// of all that wait is shared with the search results, the starred
    /// messages and other places, which go on waiting when the pane's go.</summary>
    private readonly HashSet<PersonPicture> _infoPictures = new();

    /// <summary><see cref="Picture"/> in the info pane.</summary>
    private PersonPicture InfoPicture(string id, string name, bool isGroup, double size)
    {
        PersonPicture picture = Picture(id, name, isGroup, size);
        if (Faces.Waits(picture))
        {
            _infoPictures.Add(picture);
        }
        return picture;
    }

    private void ForgetInfoPictures()
    {
        if (_infoPictures.Count == 0)
        {
            return;
        }
        foreach ((string id, List<PersonPicture> waiting) in _detailsPictures.ToList())
        {
            if (waiting.RemoveAll(_infoPictures.Contains) > 0 && waiting.Count == 0)
            {
                _detailsPictures.Remove(id);
            }
        }
        _infoPictures.Clear();
    }

    private async Task ShowWhenReadyAsync(PersonPicture picture, string id, string path, bool group)
    {
        ImageSource? ready = await Pictures.LoadReadyAsync(path, 224);
        if (ready is not null)
        {
            CachePicture(id, ready);
        }
        // The sharp one may have come first: it stays, and is seen already.
        if (picture.Tag is "hires")
        {
            return;
        }
        if (ready is not null)
        {
            Faces.Fill(picture, ready);
        }
        else if (Faces.Waits(picture))
        {
            Faces.ShowNone(picture, group);
        }
        Appear(picture);
    }

    /// <summary>Those fading in just now: a sharper one that comes meanwhile
    /// waits for that, or they would begin again.</summary>
    private readonly HashSet<PersonPicture> _appearing = [];

    /// <summary>One that was unseen until its picture was read.</summary>
    private void Appear(PersonPicture picture)
    {
        picture.Opacity = 1;
        _appearing.Add(picture);
        FadeIn(picture);
        Later(Motion.Fast + 40, () => _appearing.Remove(picture));
    }

    /// <summary>Shows somebody's initials (or a group's icon) once a photo had
    /// a moment to come and didn't.</summary>
    private static async Task ShowNoneSoonAsync(PersonPicture picture, bool group)
    {
        await Task.Delay(350);
        if (Faces.Waits(picture))
        {
            Faces.ShowNone(picture, group);
        }
    }

    /// <summary>When the picture last shown of somebody was written: its file
    /// keeps its name as they change it.</summary>
    private readonly Dictionary<string, DateTime> _pictureWritten = new();
    private static readonly DateTime Started = DateTime.UtcNow;

    /// <summary>Whether a picture that came is another than before, not the
    /// one that was here already.</summary>
    private bool PictureChanged(string id, string path)
    {
        if (path.Length == 0 || !File.Exists(path))
        {
            return false;
        }
        DateTime written = File.GetLastWriteTimeUtc(path);
        bool changed = written > _pictureWritten.GetValueOrDefault(id, Started);
        _pictureWritten[id] = written;
        return changed;
    }

    /// <summary>What was decoded of somebody's picture is not theirs any more.</summary>
    private void DropPicture(string id)
    {
        _pictureCache.Remove(id);
        _hiResCache.Remove(id);
        _hiResOrder.Remove(id);
    }

    /// <summary>A picture arrived: fill it in wherever the pane waits for it,
    /// and, where it is <paramref name="changed"/>, at the pane's top.</summary>
    private async void DetailsAvatar(string id, string path, bool changed)
    {
        if (path.Length == 0)
        {
            _noPicture.Add(id);
            KeepPictureFile(id, "");
            DropPicture(id);
            FaceGone(id);
            if (_detailsPictures.Remove(id, out List<PersonPicture>? emptyWaiting))
            {
                foreach (PersonPicture picture in emptyWaiting.Where(Faces.Waits))
                {
                    Faces.ShowNone(picture, id.EndsWith("@g.us", StringComparison.Ordinal));
                }
            }
            return;
        }
        _noPicture.Remove(id);
        KeepPictureFile(id, path);
        bool waiting = _detailsPictures.TryGetValue(id, out List<PersonPicture>? pictures);
        bool kept = _pictureCache.ContainsKey(id);
        PersonPicture? top = null;
        if (changed)
        {
            DropPicture(id);
            top = FaceChanged(id);
        }
        if (!waiting && !kept && top is null)
        {
            return;
        }
        // Decoded once (before it is shown), kept for the session, shared by
        // every picture of them.
        ImageSource? source = await Pictures.LoadReadyAsync(path, 224);
        if (source is null)
        {
            return;
        }
        CachePicture(id, source);
        foreach (PersonPicture picture in pictures?.Where(picture => picture.Tag is not "hires") ?? [])
        {
            // The large one fades in over what it showed (letters' circle,
            // or the picture as it was); small ones go straight in.
            CrossfadePicture(picture, source, path, () => picture.Tag is not "hires");
        }
        if (top is not null && ReferenceEquals(top, FaceOf(id)))
        {
            if (pictures?.Contains(top) != true)
            {
                CrossfadePicture(top, source, path, () => top.Tag is not "hires");
            }
            WantHiRes(id, top);
        }
    }

    /// <summary>Pictures decoded lately, small and full size, by id.</summary>
    private readonly Dictionary<string, ImageSource> _pictureCache = new();
    private readonly Queue<string> _pictureOrder = new();
    /// <summary>Contacts confirmed by the engine to have no profile picture this session.</summary>
    private readonly HashSet<string> _noPicture = new();

    /// <summary>How many profile pictures (224 pixels each) stay decoded: a
    /// large group's members, kept for the whole session, held tens of MB.</summary>
    private const int PicturesCached = 64;

    private void CachePicture(string id, ImageSource source)
    {
        _noPicture.Remove(id);
        if (!_pictureCache.ContainsKey(id))
        {
            _pictureOrder.Enqueue(id);
        }
        _pictureCache[id] = source;
        while (_pictureCache.Count > PicturesCached && _pictureOrder.TryDequeue(out string? oldest))
        {
            _pictureCache.Remove(oldest);
        }
    }
    private readonly Dictionary<string, ImageSource> _hiResCache = new();

    /// <summary>A picture appearing where there was none: from nothing, on
    /// Fluent 2's decelerating curve (it started at 40%, a jump, then a fade).</summary>
    private static void FadeIn(UIElement element)
    {
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(Motion.Tween(element, "Opacity", 0, 1, Motion.Fast, Motion.DecelerateMid));
        storyboard.Begin();
    }

    // --- the settings-card look ------------------------------------------------

    /// <summary>A card's content; <see cref="Wrap"/> gives it its border.</summary>
    private static StackPanel Card() => new() { Spacing = 6 };

    private static SolidColorBrush? _verifiedBlueBrush;
    private static SolidColorBrush? _verifiedWhiteBrush;

    /// <summary>The blue badge of a verified business.</summary>
    internal static FrameworkElement VerifiedBadge(double size = 16)
    {
        _verifiedBlueBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 123, 252));
        _verifiedWhiteBrush ??= new SolidColorBrush(Microsoft.UI.Colors.White);
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = ShapeOf(FluentIcons.Filled.Verified),
            Fill = _verifiedBlueBrush,
        });
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = ShapeOf(FluentIcons.Filled.VerifiedTick),
            Fill = _verifiedWhiteBrush,
        });
        var badge = new Viewbox
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas,
        };
        string label = Strings.T("Official business account");
        ToolTipService.SetToolTip(badge, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(badge, label);
        return badge;
    }

    private bool IsVerifiedChat(string id) =>
        !string.IsNullOrEmpty(id) && _allChats.Any(chat => chat.Id == id && chat.Verified);

    /// <summary>Wraps a name <see cref="TextBlock"/> with WhatsApp's blue
    /// verified badge when verified; returns <paramref name="text"/> directly
    /// otherwise so normal rows add zero layout overhead.</summary>
    private static FrameworkElement NameWithBadge(TextBlock text, bool verified, double size = 14)
    {
        if (!verified)
        {
            return text;
        }
        var row = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = text.VerticalAlignment,
            ColumnSpacing = 5,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        FrameworkElement badge = VerifiedBadge(size);
        Grid.SetColumn(badge, 1);
        row.Children.Add(badge);
        return row;
    }

    private static Border Wrap(StackPanel content) => new()
    {
        Padding = new Thickness(16, 12, 16, 12),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
        Child = content,
    };

    private static TextBlock CardLabel(string text) => new()
    {
        Text = text,
        Style = Res<Style>("BodyStrongTextBlockStyle"),
        Margin = new Thickness(0, 0, 0, 4),
    };

    /// <summary>An icon, a label, and on the right a value or a control.</summary>
    private static FrameworkElement CardRow(string glyph, string label, string? value, FrameworkElement? control = null)
    {
        var row = new Grid { ColumnSpacing = 12, MinHeight = 36 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        FrameworkElement? right = control ?? (value is null ? null : new TextBlock
        {
            Text = value,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            row.Children.Add(right);
        }
        return row;
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Style = Res<Style>("CaptionTextBlockStyle"),
    };
}
