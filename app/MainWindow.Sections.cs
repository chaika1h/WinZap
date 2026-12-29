using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;

namespace WinZap;

/// <summary>
/// The sidebar and everything beside the chats: calls, status,
/// communities, archived chats, the media gallery, the profile and
/// settings, plus the tray icon and notifications. Built in code; the chat
/// view itself is in MainWindow.xaml.
/// </summary>
public sealed partial class MainWindow
{
    private const string StatusChat = "status@broadcast";

    private readonly Settings _settings = Settings.Load().UseLanguage();
    private readonly bool _settingsUnreadable = Settings.Unreadable;
    private NavigationView _nav = null!;
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private readonly Dictionary<string, NavigationViewItem> _navItems = new();
    /// <summary>Which chats the chat list shows: chats, archived or locked.</summary>
    private string _listMode = "chats";
    private TextBlock _listTitle = null!;
    /// <summary>Every chat the engine knows, in its order.</summary>
    private List<ChatItem> _allChats = new();
    private Tray? _tray;
    private bool _quitting;
    private bool _windowActive = true;
    private string _me = "";

    private List<JsonElement> _groups = new();
    private PersonPicture _meAvatar = null!;
    private TextBlock _meName = null!;

    // Stay usable even if the header could not be built.
    private PersonPicture _headerPicture = new();
    private TextBlock _headerSubtitle = new();
    private Border _infoPanel = null!;
    /// <summary>The message the info panel is about.</summary>
    private MessageItem? _infoFor;

    private static string AssetPath(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", name);

    private void InitSections()
    {
        AppWindow.SetIcon(AssetPath("WinZap.ico"));
        BuildNavigation();
        BuildListWidth();
        BuildInfoPanel();
        BuildHeader();
        BuildDetailsPanel();
        BuildFilterBar();
        BuildSearch();
        BuildMessageMenu();
        BuildScheduledBar();
        BuildTypingBar();
        BuildStart();
        BuildAutoScroll();
        BuildVoice();
        BuildMediaPane();
        BuildAttach();
        TakeDropsOnChats();
        BuildViewer();
        BuildJump();

        ChatList.ContainerContentChanging += ChatList_ContainerContentChanging;
        ChatList.AddHandler(UIElement.ContextRequestedEvent,
            new TypedEventHandler<UIElement, ContextRequestedEventArgs>(ChatList_ContextRequested), true);
        MessageList.AddHandler(UIElement.TappedEvent, new TappedEventHandler(Picture_Tapped), true);
        MessageList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(MessagePressed), true);
        _listTitle = ListTitle;
        _listTitle.Text = Strings.T("Chats");

        // The tray icon, and closing to it.
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        try
        {
            _tray = new Tray(hwnd, Theme.TrayLogo(_trayUnread), ShowFromBackground, ShowTrayMenu, Quit);
        }
        catch (Exception)
        {
            _tray = null;
        }
        try
        {
            _powerWatch = new PowerWatch(hwnd, OnSystemSuspend, OnSystemResume, OnNetworkRecovered, LeaveDraft);
        }
        catch (Exception)
        {
            _powerWatch = null;
        }
        try
        {
            _hotKey = new HotKey(hwnd, ToggleWindowFromHotKey);
            _hotKey.Apply(_settings.GlobalHotKey);
        }
        catch (Exception)
        {
            _hotKey = null;
        }
        StartReminders();
        StartScheduledMessages();
        SyncAutoBackup();
        StartPictureTexts();
        StartUpdates();
        AppWindow.Closing += (_, args) =>
        {
            // Its size and place kept now, while it is still shown.
            SaveWindowPlace();
            if (!_quitting && _settings.CloseToTray && _tray is not null)
            {
                args.Cancel = true;
                CancelPendingTrayReveal();
                HideWindow();
                SyncMovingPictures();
                Engine.SetOnline(false);
            }
        };
        Closed += (_, _) => CleanUp();
        Activated += (_, args) =>
        {
            _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;
            // In front, it isn't minimized, though its presenter may not say
            // so yet as it comes back.
            _away = _windowActive ? WindowHidden : WindowAway;
            SyncMovingPictures();
            SyncPlayingMarks();
            if (_windowActive && AppWindow.IsVisible && !_inBackground)
            {
                WatchPopups();
            }
            else
            {
                _popupTimer?.Stop();
            }
            // Online on WhatsApp only while WinZap is in front and unlocked.
            Engine.SetOnline(_windowActive && AppWindow.IsVisible && !_locked);
            // In Settings the microphone and the camera are on only while that
            // is seen.
            DevicesSeen(_windowActive && AppWindow.IsVisible && !_locked);
            _photoMaker?.Seen(!_away);
            if (!_windowActive && _activePage == "calls")
            {
                CallsSeen();
            }
            if (_windowActive)
            {
                LookForLanguages();
                TellBackupProblem();
                SettingsChanged();
                if (!_locked)
                {
                    ReadOpenChat();
                }
                CheckClockJump();
                if (_engineDisconnected && !_systemSuspended && !_settings.DndMode)
                {
                    Engine.Reconnect(force: false);
                }
                ScheduleComposerFocusRestore();
                TellUpdateNotice();
            }
        };

        Notifier.Invoked += (chat, action, reply) => DispatcherQueue.TryEnqueue(() => NotificationUsed(chat, action, reply));
        Notifier.Removed += ClearNotifyState;
        Notifier.Register(AssetPath("WinZap-256.png"));
        if (AppLockOn)
        {
            // From when it last ran.
            Notifier.ClearMessages();
            _ = HideRemindersAsync();
        }
    }

    // --- navigation ----------------------------------------------------------

    private void BuildNavigation()
    {
        _nav = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.LeftCompact,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsPaneToggleButtonVisible = false,
            IsSettingsVisible = false,
            IsTitleBarAutoPaddingEnabled = false,
            Visibility = Visibility.Collapsed,
            // WhatsApp's sidebar: a little wider, with larger icons.
            CompactPaneLength = 56,
        };
        _nav.Resources["NavigationViewItemOnLeftIconBoxHeight"] = 20.0;
        _nav.Resources["NavigationViewItemOnLeftMinHeight"] = 44.0;
        AddNav(_nav.MenuItems, "chats", Strings.T("Chats"), "");
        AddNav(_nav.MenuItems, "calls", Strings.T("Calls"), "");
        AddNav(_nav.MenuItems, "communities", Strings.T("Communities"), "");
        _nav.MenuItems.Add(new NavigationViewItemSeparator());
        AddNav(_nav.MenuItems, "archived", Strings.T("Archived"), "");
        // Only when a chat is locked, and only after the app lock's password.
        AddNav(_nav.MenuItems, "locked", Strings.T("Locked chats"), "\uE72E");
        _navItems["locked"].Visibility = Visibility.Collapsed;
        AddNav(_nav.FooterMenuItems, "media", Strings.T("Media"), "");
        AddNav(_nav.FooterMenuItems, "profile", Strings.T("Profile and settings"), "");

        // The chat view moves from the window into the sidebar's content.
        var pages = new Grid();
        Root.Children.Remove(ChatView);
        ChatView.Visibility = Visibility.Visible;
        pages.Children.Add(ChatView);
        _pages["chats"] = ChatView;
        foreach ((string key, FrameworkElement page) in new (string, FrameworkElement)[]
        {
            ("calls", BuildCallsPage()),
            ("profile", BuildProfilePage()),
        })
        {
            page.Visibility = Visibility.Collapsed;
            pages.Children.Add(page);
            _pages[key] = page;
        }
        _nav.Content = pages;
        BuildCommunitiesPane();
        Grid.SetRow(_nav, 2);
        Root.Children.Add(_nav);
        _nav.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem { Tag: string key })
            {
                ShowPage(key);
            }
        };
        // Media is a window over the section open, as WhatsApp's: it
        // doesn't become the section.
        _navItems["media"].SelectsOnInvoked = false;
        _navItems["locked"].SelectsOnInvoked = false;
        _nav.ItemInvoked += (sender, args) =>
        {
            if (args.InvokedItemContainer is NavigationViewItem { Tag: "media" })
            {
                ShowMediaWindow();
            }
            else if (args.InvokedItemContainer is NavigationViewItem { Tag: "locked" })
            {
                _ = OpenLockedAsync(null);
            }
        };
        _nav.SelectedItem = _navItems["chats"];
    }

    private void AddNav(IList<object> items, string key, string text, string glyph)
    {
        var item = new NavigationViewItem
        {
            Content = text,
            Tag = key,
            Icon = new FontIcon { Glyph = glyph },
        };
        ToolTipService.SetToolTip(item, text);
        items.Add(item);
        _navItems[key] = item;
    }

    private Storyboard? _navFade;

    /// <summary>Something lies over the whole window: the chat isn't seen.</summary>
    private bool ChatCovered => _locked || _viewerOpen || PdfOpen || _pictureViewOpen;

    /// <summary>Hides the main NavigationView behind full-window Mica overlays
    /// (Media Viewer, Profile Picture Viewer, App Lock) via Opacity=0 so real
    /// Windows 11 Mica shines cleanly through without triggering ListView unloads
    /// or letting underlying text bleed through.</summary>
    private void SyncMicaOverlayBackdrop(int fadeMs = 0)
    {
        SyncMovingPictures();
        if (_nav is not null)
        {
            bool covered = ChatCovered;
            double from = _nav.Opacity;
            double target = covered ? 0 : 1;
            _nav.IsHitTestVisible = !covered;
            _navFade?.Stop();
            _navFade = null;
            _nav.Opacity = target;
            if (fadeMs > 0 && !_locked && Math.Abs(from - target) > 0.01)
            {
                var sb = new Storyboard();
                var anim = new DoubleAnimation
                {
                    From = from,
                    To = target,
                    Duration = TimeSpan.FromMilliseconds(fadeMs),
                    EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 },
                    FillBehavior = FillBehavior.Stop,
                };
                Storyboard.SetTarget(anim, _nav);
                Storyboard.SetTargetProperty(anim, "Opacity");
                sb.Children.Add(anim);
                sb.Completed += (_, _) =>
                {
                    if (ReferenceEquals(_navFade, sb))
                    {
                        _navFade = null;
                    }
                };
                _navFade = sb;
                if (covered)
                {
                    // With what covers it, which waits for its layout.
                    Motion.BeginAfterLayout(_nav, sb, () => ReferenceEquals(_navFade, sb));
                }
                else
                {
                    sb.Begin();
                }
            }
        }
        if (_mwLayer is not null && MediaWindowOpen && _mwLayer.IsHitTestVisible == ChatCovered)
        {
            // The Media window goes and comes with the chat it is over; quicker
            // on the way back, or the chat was seen through it.
            _mwLayer.IsHitTestVisible = !ChatCovered;
            if (fadeMs > 0 && Motion.Enabled && !_locked)
            {
                if (ChatCovered)
                {
                    // Begun once what covers it is laid out, as the chat's is.
                    Motion.Fade(_mwLayer, 0, fadeMs, Motion.DecelerateMin, () => { });
                }
                else
                {
                    Motion.Fade(_mwLayer, 1, fadeMs / 2, Motion.DecelerateMin);
                }
            }
            else
            {
                Motion.Cancel(_mwLayer);
                _mwLayer.Opacity = ChatCovered ? 0 : 1;
            }
        }
        // The pages from before there are chats: WinZap can start locked, and
        // the lock's page has no ground of its own to cover them with.
        foreach (FrameworkElement early in new FrameworkElement[] { LoadingView, LoadingLogout, PairingView })
        {
            early.Opacity = _locked ? 0 : 1;
            early.IsHitTestVisible = !_locked;
        }
        if (_locked)
        {
            if (_viewer is { Visibility: Visibility.Visible })
            {
                Motion.Cancel(_viewer);
                _player.Pause();
                _viewer.Opacity = 0;
                _viewer.IsHitTestVisible = false;
            }
            if (_pictureView is { Visibility: Visibility.Visible })
            {
                Motion.Cancel(_pictureView);
                _pictureView.Opacity = 0;
                _pictureView.IsHitTestVisible = false;
            }
            if (_pipCard is { Visibility: Visibility.Visible })
            {
                _player.Pause();
                _pipCard.Opacity = 0;
                _pipCard.IsHitTestVisible = false;
            }
        }
        else
        {
            if (_viewer is { Visibility: Visibility.Visible } && _viewerOpen)
            {
                _viewer.Opacity = 1;
                _viewer.IsHitTestVisible = true;
            }
            if (_pictureView is { Visibility: Visibility.Visible } && _pictureViewOpen)
            {
                _pictureView.Opacity = 1;
                _pictureView.IsHitTestVisible = true;
            }
            if (_pipCard is { Visibility: Visibility.Visible } && _pipActive)
            {
                _pipCard.Opacity = 1;
                _pipCard.IsHitTestVisible = true;
            }
        }
    }

    private string _activePage = "";

    private void ShowPage(string key)
    {
        // Another section (or list) picked: Starred messages gives the
        // list its place back; not when it is opening one of its messages.
        if (_starredPageOpen && !_starredKeepPage)
        {
            CloseStarredPage();
        }
        string page = key is "archived" or "locked" or "communities" ? "chats" : key;
        bool pageChanged = _activePage.Length > 0 && _activePage != page;
        if (pageChanged && _activePage == "profile")
        {
            LeaveSettings();
        }
        if (pageChanged && _activePage == "calls")
        {
            CallsSeen();
        }
        _activePage = page;
        ShowCallsBadge();
        foreach ((string name, FrameworkElement element) in _pages)
        {
            bool show = name == page;
            element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && pageChanged)
            {
                Motion.TakePlace(element);
            }
        }
        SyncMovingPictures();
        // Left, for whatever it is, Locked chats needs the password again:
        // until then nothing of them is seen anywhere.
        if (key != "locked" && _lockedOpen)
        {
            _lockedOpen = false;
            if (page != "chats" && _listMode == "locked")
            {
                // The chats behind another section are the ordinary ones.
                TurnList("chats");
            }
        }
        switch (key)
        {
            case "chats":
            case "archived":
            case "locked":
                bool listBack = _listMode == "communities";
                if (listBack)
                {
                    SetCommunitiesMode(false, animate: !pageChanged);
                }
                if (_listMode != key)
                {
                    TurnList(key);
                    if (!pageChanged && !listBack)
                    {
                        // The archive in the chats' place, or back: as any
                        // other section comes.
                        Motion.TakePlace(ChatListPane);
                    }
                }
                break;
            case "calls":
                // Opened afresh: the list, not New call left open.
                CloseCallPages();
                CallsPeopleChanged();
                Engine.GetCalls();
                // Those without a chat are found by its search too.
                Engine.GetContacts();
                break;
            case "communities":
                if (_listMode != "communities")
                {
                    KeepListPlace();
                    _listMode = "communities";
                    // Another section's chat closes: a community's page is
                    // there in its place.
                    ChatList.SelectedItem = null;
                    CloseChat();
                    SetCommunitiesMode(true, animate: !pageChanged);
                }
                Engine.GetCommunities();
                break;
            case "profile":
                EnterSettings(from: pageChanged);
                break;
        }
        if (page == "chats" && _open is not null)
        {
            ScheduleComposerFocusRestore();
        }
    }

    /// <summary>Another list of chats in the place of the one there: the
    /// archive, the locked ones, or the ordinary ones again.</summary>
    private void TurnList(string key)
    {
        if (_listMode != "communities")
        {
            KeepListPlace();
        }
        _listMode = key;
        _listTitle.Text = Strings.T(key switch
        {
            "archived" => "Archived",
            "locked" => "Locked chats",
            _ => "Chats",
        });
        CloseChat();
        // The filters belong to the Chats list.
        ShowListTabs();
        ApplyChatFilter(another: true);
        PlaceList(_listPlaces.GetValueOrDefault(key));
    }

    private void Select(string key)
    {
        if (_navItems.TryGetValue(key, out NavigationViewItem? item) && !ReferenceEquals(_nav.SelectedItem, item))
        {
            _nav.SelectedItem = item;
        }
    }

    // --- the chat list's filters -----------------------------------------------

    private bool InListMode(ChatItem chat) => _listMode switch
    {
        "archived" => chat.Archived && !chat.Locked,
        "locked" => chat.Locked && _lockedOpen,
        _ => !chat.Archived && !chat.Locked && PassesFilter(chat),
    };

    /// <summary>Takes the engine's chat list; rows keep their identity, so
    /// their pictures and the open chat survive.</summary>
    private void SyncAllChats(JsonElement json)
    {
        Dictionary<string, ChatItem> known = _allChats.ToDictionary(chat => chat.Id);
        var latest = new List<ChatItem>();
        foreach (JsonElement element in json.EnumerateArray())
        {
            ChatItem fresh = ChatItem.From(element);
            if (known.TryGetValue(fresh.Id, out ChatItem? existing))
            {
                NoteWritten(existing, fresh.LastTs, existing.LastTs);
                existing.Update(fresh);
                latest.Add(existing);
            }
            else
            {
                NoteWritten(fresh, fresh.LastTs, 0);
                fresh.LoadAvatar();
                latest.Add(fresh);
            }
        }
        _allChats = latest;
        ApplyLocalPins();
        ShowLockedEntry();
        ShowDrafts();
        NoteWrote();
        ShowWaiting();
        NumberNamesChanged();
        CallsPeopleChanged();
        OrderChats();
        UpdateBadges();
        ShowOpenTitle();
    }

    /// <summary>The chats of the section and filter chosen, in order; false
    /// when they already are (see OrderChats and ApplyChatFilter,
    /// MainWindow.ChatRise.cs).</summary>
    /// <param name="another">Another list than the one there.</param>
    private bool FillChats(bool another = false)
    {
        ShowListTabs();
        List<ChatItem> shown = _allChats
            .Where(InListMode)
            .OrderByDescending(chat => chat.ServerPinned ? 2 : chat.LocalPinned ? 1 : 0)
            .ThenByDescending(chat => chat.LocalPinned ? _settings.LocalPins.GetValueOrDefault(chat.Id) : 0)
            .ToList();
        if (shown.Count == Chats.Count && shown.Zip(Chats).All(pair => ReferenceEquals(pair.First, pair.Second)))
        {
            // The first one pinned may have been the first already.
            PlaceHeadings();
            UpdateEmptyList();
            return false;
        }
        _syncingChats = true;
        // Moved, added and removed in place, not refilled: refilling redraws
        // the whole list (and loses the scroll) every time a chat moves up.
        // At its top the list stays there, a chat put first showing; further
        // down, what is in view stays in view.
        if (ChatList.ItemsPanelRoot is ItemsStackPanel panel)
        {
            panel.ItemsUpdatingScrollMode = another || AtListTop || Environment.TickCount64 < _toTopUntil
                ? ItemsUpdatingScrollMode.KeepScrollOffset
                : ItemsUpdatingScrollMode.KeepItemsInView;
        }
        int pointedAt = QuickIndex;
        ListOrder.Apply(Chats, shown, keep: ChatList.SelectedItem as ChatItem);
        if (pointedAt >= 0 && AtListTop && QuickIndex != pointedAt)
        {
            // The row moves away from under the pointer, which may stay still:
            // its buttons don't go along. (Further down the list, the rows in
            // view stay where they are.)
            DropQuick();
        }
        PlaceHeadings();
        if (!_selectingChats)
        {
            object? selected = _open is not null && Chats.Contains(_open) ? _open : null;
            if (!ReferenceEquals(ChatList.SelectedItem, selected))
            {
                ChatList.SelectedItem = selected;
            }
        }
        _syncingChats = false;
        UpdateEmptyList();
        return true;
    }

    /// <summary>The tray's logo has its unread dot.</summary>
    private bool _trayUnread;

    /// <summary>Unread counts on the sidebar, in the tray tooltip, and as the
    /// tray logo's dot (which, as the taskbar's badge, can be turned off).</summary>
    private void UpdateBadges()
    {
        // A locked chat's messages are counted nowhere, as WhatsApp's.
        int chats = _allChats.Count(chat => !chat.Archived && !chat.Locked && !chat.Muted
            && (chat.Unread > 0 || chat.MarkedUnread));
        int archived = _allChats.Count(chat => chat.Archived && !chat.Locked && (chat.Unread > 0 || chat.MarkedUnread));
        SetBadge("chats", chats);
        SetBadge("archived", archived);
        ShowCallsBadge();
        UpdateTrayStatus(chats);
        Taskbar.SetBadge(WinRT.Interop.WindowNative.GetWindowHandle(this), _locked || _settings.NotificationBadge == "never" ? 0 : chats);
    }

    private void SetBadge(string key, int count)
    {
        if (_navItems.TryGetValue(key, out NavigationViewItem? item))
        {
            // Told with every change to any chat: its badge is made once.
            if (count <= 0)
            {
                item.InfoBadge = null;
            }
            else if (item.InfoBadge is InfoBadge shown)
            {
                shown.Value = count;
            }
            else
            {
                item.InfoBadge = new InfoBadge { Value = count };
            }
        }
    }

    /// <summary>Opens a chat from elsewhere (a call, a community, a
    /// notification), switching to the list that holds it.</summary>
    private void OpenChatById(string id, string name = "")
    {
        ChatItem? chat = _allChats.FirstOrDefault(candidate => candidate.Id == id);
        if (chat is { Locked: true } && !_lockedOpen)
        {
            // The app lock's password first, as WhatsApp asks for its code.
            _ = OpenLockedAsync(() => OpenChatById(id, name));
            return;
        }
        string list = chat is null ? "chats" : chat.Locked ? "locked" : chat.Archived ? "archived" : "chats";
        Select(list);
        ShowPage(list);
        if (chat is not null && Chats.Contains(chat))
        {
            ChatList.SelectedItem = chat;
            ChatList.ScrollIntoView(chat);
            return;
        }
        // A group from a community with no messages yet, say.
        ChatList.SelectedItem = null;
        OpenConversation(chat ?? new ChatItem
        {
            Id = id,
            Name = name.Length > 0 ? name : id.Split('@')[0],
            IsGroup = id.EndsWith("@g.us", StringComparison.Ordinal),
            Kind = id.EndsWith("@g.us", StringComparison.Ordinal) ? "group" : "person",
        });
    }

    private void ChatList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // A row to show another chat, or none: not with the last one's tint.
        if (args.ItemContainer is not ListViewItem row)
        {
            return;
        }
        if (_plates.Count > 0)
        {
            LiftPlates(row);
        }
        if (_quick is { } quick && ReferenceEquals(quick.Content, row.ContentTemplateRoot))
        {
            DropQuick();
        }
        if (!args.InRecycleQueue && args.Item is ChatItem chat)
        {
            DressRow(row, chat);
        }
    }

    private void ChatList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        // Asked for on one of its parts, or by the keyboard on the row itself.
        ChatItem? on = (args.OriginalSource as FrameworkElement)?.DataContext as ChatItem;
        if (on is null && RowAround(args.OriginalSource as DependencyObject) is ListViewItem row)
        {
            on = ChatList.ItemFromContainer(row) as ChatItem;
        }
        if (on is not ChatItem chat)
        {
            return;
        }
        args.Handled = true;
        DropQuick();
        MenuFlyout menu = ChatListMenu(chat);
        var target = (FrameworkElement)args.OriginalSource;
        if (args.TryGetPosition(target, out Point point))
        {
            menu.ShowAt(target, point);
        }
        else
        {
            menu.ShowAt(target);
        }
    }

    /// <summary>A click on a message with media opens it (see MediaMessageTapped).</summary>
    private void Picture_Tapped(object sender, TappedRoutedEventArgs args)
    {
        if ((args.OriginalSource as FrameworkElement)?.DataContext is not MessageItem message)
        {
            return;
        }
        if (_selecting)
        {
            return;
        }
        // A click that put a message's menu away does only that.
        if (ReferenceEquals(sender, MessageList) && PressOnlyClosedMenu(message, BubblePart(args.OriginalSource)))
        {
            return;
        }
        // In a chat, a group member's name opens their info, and a quote
        // goes to the message it answers.
        if (ReferenceEquals(sender, MessageList))
        {
            switch (BubblePart(args.OriginalSource))
            {
                case "day":
                    if (Tagged(args.OriginalSource, "day") is FrameworkElement dayPill)
                    {
                        ShowDateJumpFlyout(dayPill, message.Ts);
                    }
                    return;
                case "sender":
                    ShowSenderDetails(message);
                    return;
                case "quote":
                    JumpToMessage(message.QuoteId);
                    return;
                case "voice":
                    ToggleVoice(message);
                    return;
                case "stickersound":
                    ToggleStickerSound(message);
                    return;
                case "voiceseek":
                    // The waveform handles its own presses and drags (Waveform.Scrubbed).
                    return;
                case "security":
                    if (message.IsEncryptionNotice)
                    {
                        ShowEncryptionInfo(message.Chat);
                    }
                    else
                    {
                        ShowSecurityNotice(message);
                    }
                    return;
                case "timer":
                    ChangeTimerFromNotice(message.Chat);
                    return;
                case "voicespeed":
                    CycleVoiceSpeed(message);
                    return;
                case "voicetranscribe":
                    TranscribeVoice(message);
                    return;
                case "link":
                    if (message.LinkUri is Uri link)
                    {
                        // A WhatsApp link (a group's invite, a number's chat) opens here.
                        if (OpensInWinZap(link))
                        {
                            OpenLinkWhenReady(link.OriginalString);
                        }
                        else
                        {
                            ExternalLinks.Open(link);
                        }
                    }
                    return;
                case "docview":
                    MediaMessageTapped(message, Messages, _open?.Name ?? "");
                    return;
                case "docsave":
                    WithMedia(message, path => SaveMediaAsAsync(message, path));
                    return;
                case "ticks":
                    if (message.HasReceipts && message.Chat != StatusChat && Tagged(args.OriginalSource, "ticks") is FrameworkElement ticks)
                    {
                        if (message.Pending)
                        {
                            ShowMessageMenu(message, ticks, null);
                        }
                        else
                        {
                            ShowMessageInfo(message, ticks);
                        }
                    }
                    return;
                case "reactions":
                    if (ReactionChip(args.OriginalSource) is FrameworkElement chip)
                    {
                        // At what they stand in: they are made again as they
                        // change, under the list that is open.
                        ShowReactionDetails(message, VisualTreeHelper.GetParent(chip) as FrameworkElement ?? chip);
                    }
                    return;
                case "replies":
                    ShowThread(message);
                    return;
                case "menu":
                    if (Tagged(args.OriginalSource, "menu") is FrameworkElement chevron)
                    {
                        ShowMessageMenu(message, chevron, null);
                    }
                    return;
                case "reply":
                    StartReply(message);
                    return;
                // Between the bar's buttons.
                case "bar":
                    return;
                // The bar itself widens into the quick reactions (HoverBar.cs).
                case "react":
                    return;
            }
        }
        // A sticker: its card, as WhatsApp opens one; from the sticker, not
        // the bare row beside it, where a double click answers it as beside
        // any bubble (the first click of it had opened the card).
        if (message.IsSticker && !message.IsRevoked && BesideBubble(args.OriginalSource) is null)
        {
            ShowStickerCard(message);
            return;
        }
        // Only the picture, an album tile, or the file row opens it, not the rest of the bubble.
        string? part = BubblePart(args.OriginalSource);
        if (part is "album0" or "album1" or "album2" or "album3" && message.IsAlbum)
        {
            int idx = part[5] - '0';
            if (idx >= 0 && idx < message.AlbumItems.Count)
            {
                MediaMessageTapped(message.AlbumItems[idx], AllChatMessages(), _open?.Name ?? "");
            }
            return;
        }
        if (message.Kind is "text" or "sticker" || part is not ("picture" or "file"))
        {
            return;
        }
        // A GIF: on the sticker's card, playing large and looped, not in
        // the video player.
        if (message.IsGif && part == "picture" && !message.IsRevoked)
        {
            ShowStickerCard(message);
            return;
        }
        // A round video plays in its circle, not in the viewer.
        if (message.IsRound && Tagged(args.OriginalSource, "picture") is FrameworkElement circle)
        {
            ToggleNote(message, circle);
            return;
        }
        MediaMessageTapped(message, AllChatMessages(), _open?.Name ?? "");
    }

    /// <summary>A file in its own app; one that can run code (a program, a
    /// script, a shortcut) only once the user says they trust it.</summary>
    private async Task OpenFile(string path)
    {
        if (!await TrustedToOpenAsync(path))
        {
            return;
        }
        try
        {
            await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception ex)
        {
            CrashLog.Write($"opening a file ({Path.GetExtension(path)})", ex);
            Toast(Strings.T("Couldn't open this file. It may have been moved or deleted."), ToastKind.Error);
        }
    }

    /// <summary>As WhatsApp warns of them: a file that can run programs is
    /// opened only when the user says so (the safer button is the default).</summary>
    private async Task<bool> TrustedToOpenAsync(string path)
    {
        if (!ExternalLinks.IsRunnable(path))
        {
            return true;
        }
        if (Content?.XamlRoot is null)
        {
            return false;
        }
        var ask = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Open this file?"),
            Content = new TextBlock
            {
                Text = Strings.F($"{Path.GetFileName(path)} can run programs on this PC. Only open it if you trust the sender."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Open"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await HeadedDialog.AskAsync(ask) == ContentDialogResult.Primary;
    }

    // --- events from the engine ------------------------------------------------

    private void OnSectionEvent(string type, JsonElement json)
    {
        switch (type)
        {
            case "me":
                _me = Phone.Own = json.GetProperty("id").GetString() ?? "";
                // Our name at once (a call link's organizer), before the
                // profile is ever opened.
                if (_meName is not null && _meName.Text.Length == 0
                    && json.TryGetProperty("name", out JsonElement myName) && myName.GetString() is { Length: > 0 } named)
                {
                    _meName.Text = named;
                }
                break;
            case "avatar":
                OnAvatar(json.GetProperty("id").GetString() ?? "", json.GetProperty("path").GetString() ?? "");
                break;
            case "calls":
                CallsArrived(json);
                break;
            case "call_incoming":
                CallIncomingArrived(json);
                break;
            case "call_state":
                CallStateArrived(json);
                break;
            case "call_notice":
                CallNoticeArrived(json);
                break;
            case "call_levels":
                CallLevelsArrived(json);
                break;
            case "call_speaking":
                CallSpeakingArrived(json);
                break;
            case "call_reaction":
                CallReactionArrived(json);
                break;
            case "call_hand_raised":
                CallHandRaisedArrived(json);
                break;
            case "call_waiting_room":
                CallWaitingRoomArrived(json);
                break;
            case "call_link":
                CallLinkArrived(json);
                break;
            case "join_requests":
                JoinRequestsArrived(json);
                break;
            case "communities":
                CommunitiesArrived(json);
                break;
            case "community":
                CommunityArrived(json);
                break;
            case "community_group_preview":
                CommunityGroupPreviewArrived(json);
                break;
            case "community_group_joined":
                CommunityGroupJoinedArrived(json);
                break;
            case "community_created":
                CommunityCreatedArrived(json);
                break;
            case "community_left":
                CommunityLeftArrived(json);
                break;
            case "all_media":
                AllMediaArrived(json);
                break;
            case "profile":
                ShowProfile(json);
                OwnProfileChanged();
                break;
            case "emoji":
                EmojiArrived(json);
                break;
            case "kept":
                KeptArrived(json);
                break;
            case "sticker_info":
                StickerInfoArrived(json);
                break;
            case "video_codec":
                VideoCodecArrived(json);
                break;
            case "notice":
                Toast(Strings.Said(json.GetProperty("text").GetString() ?? ""), ToastKind.Success);
                break;
            case "invite_link":
                InviteLinkArrived(json);
                break;
            case "member_labels":
                if (_open?.Id == json.GetProperty("chat").GetString())
                {
                    // Tags changed in the open group: its bubbles follow.
                    var labels = json.GetProperty("labels").EnumerateObject()
                        .ToDictionary(pair => pair.Name, pair => pair.Value.GetString() ?? "");
                    foreach (MessageItem message in Messages)
                    {
                        if (message.SenderId.Length > 0)
                        {
                            message.SenderLabel = labels.GetValueOrDefault(message.SenderId, "");
                        }
                    }
                }
                break;
            case "abouts":
                AboutsArrived(json);
                break;
            case "common_groups":
                CommonGroupsArrived(json);
                break;
            case "typing":
                OnTyping(json);
                break;
            case "disappearing":
                DisappearingArrived(json);
                break;
            case "message_at":
                MessageAtArrived(json);
                break;
            case "map":
                _placing?.MapArrived(json);
                break;
            case "place_address":
                _placing?.AddressArrived(json);
                break;
            case "place" when !_locked:
                Cards.OpenPlace(json.GetProperty("url").GetString() ?? "", json.GetProperty("at").GetString() ?? "");
                break;
            case "mention_members":
                MentionMembersArrived(json);
                break;
            case "voice_audio":
                VoiceAudioArrived(json.GetProperty("path").GetString() ?? "", json.GetProperty("wav").GetString() ?? "");
                break;
            case "full_picture":
                FullPictureArrived(json.GetProperty("id").GetString() ?? "", json.GetProperty("path").GetString() ?? "");
                break;
            case "security_code":
                _codeWindow?.Take(json);
                break;
            case "security_code_changed":
                _codeWindow?.Changed(json.GetProperty("chat").GetString() ?? "");
                break;
            case "privacy" or "blocked_people" or "privacy_list" or "profile_saved":
                SettingsEvent(type, json);
                break;
            case "storage_stats":
                StorageStatsArrived(json);
                break;
            case "backup_result":
                BackupResultArrived(json);
                break;
            case "notify":
                OnNotify(json);
                break;
            case "elsewhere":
                OnElsewhere(json);
                break;
            case "message_info":
                ShowMessageInfo(json);
                break;
            case "chat_details":
                DescriptionFrom(json.GetProperty("details"));
                ShowDetails(json.GetProperty("details"));
                TryRevealDetails();
                break;
            case "details_ready":
                DetailsReadyArrived(json);
                break;
            case "invite_info":
                InviteInfoArrived(json);
                break;
            case "chat_resolved":
                ChatResolvedArrived(json);
                break;
            case "group_joined":
                GroupJoinedArrived(json);
                break;
            case "chat_info":
                // How many are in a group besides us: none, no call button.
                if (json.TryGetProperty("others", out JsonElement others) && json.GetProperty("chat").GetString() is string group
                    && group.EndsWith("@g.us", StringComparison.Ordinal))
                {
                    _groupOthers[group] = others.GetInt32();
                    if (_open?.Id == group)
                    {
                        ShowHeaderCalls(_open);
                    }
                }
                // A community's announcements keep "Announcements" under its name.
                if (_open is not null && _open.Id == json.GetProperty("chat").GetString() && !IsAnnouncement(_open.Id))
                {
                    string info = json.GetProperty("subtitle").GetString() ?? "";
                    // A person's number stays off the header, as in WhatsApp.
                    string shown = _open?.Kind == "person" && PhoneOnlyPattern().IsMatch(info) ? "" : Strings.Engine(Strings.Us(info));
                    SetSubtitle(shown);
                }
                break;
            case "presence":
                OnPresence(json);
                break;
        }
    }

    [GeneratedRegex(@"^[+\d\s()\-]*$")]
    private static partial Regex PhoneOnlyPattern();

    private void OnAvatar(string id, string path)
    {
        // Taken away: there was one, as far as was known till now.
        bool gone = path.Length == 0 && (_pictureCache.ContainsKey(id)
            || _pictureFiles.GetValueOrDefault(id) is { Length: > 0 }
            || _allChats.Any(chat => chat.Id == id && chat.AvatarPath.Length > 0));
        bool changed = PictureChanged(id, path);
        foreach (ChatItem chat in _allChats.Where(chat => chat.Id == id))
        {
            chat.SetAvatar(path, changed);
        }
        foreach (ChatItem chat in _allChats.Where(chat => chat.Community == id))
        {
            chat.SetCommunityAvatar(path, changed);
        }
        if (id == _me)
        {
            SettingsAvatar(path, changed);
        }
        if (_open?.Id == id)
        {
            UpdateHeaderPicture(_open);
        }
        DetailsAvatar(id, path, changed);
        CommunityPictureArrived(id, path, changed || gone);
        ViewerAvatar(id, path);
        SenderAvatarArrived(id, path, changed);
        ListFaceArrived(id, path);
        if (_jumpListChatIds.Contains(id))
        {
            ScheduleJumpListRefresh();
        }
    }

    // --- notifications ---------------------------------------------------------

    /// <summary>Whether the chat is in front of the user right now.</summary>
    private bool OnScreen(string chat) =>
        !_locked && _windowActive && AppWindow.IsVisible && _open?.Id == chat && ChatView.Visibility == Visibility.Visible;

    /// <summary>When each chat last popped up and sounded, and last notified at all.</summary>
    private readonly Dictionary<string, DateTime> _lastAlert = new();
    private readonly Dictionary<string, DateTime> _lastNotified = new();
    private DateTime _lastSound;

    /// <summary>A chat this long without a new message has gone still: its
    /// next one pops up and sounds again.</summary>
    private static readonly TimeSpan BurstQuiet = TimeSpan.FromSeconds(30);

    /// <summary>A chat that never goes still pops up again after this long.</summary>
    private static readonly TimeSpan BurstRemind = TimeSpan.FromMinutes(2);

    /// <summary>The sound plays at most once in this long, whatever the chat.</summary>
    private static readonly TimeSpan SoundGap = TimeSpan.FromSeconds(3);

    /// <summary>How long a media notification waits for the crisp file to finish
    /// downloading before popping up as text-only (quietly upgraded later).</summary>
    private static readonly TimeSpan NotifyMediaWait = TimeSpan.FromMilliseconds(1500);

    private sealed record ActiveToast(
        string Chat,
        string MessageId,
        string Title,
        string Line,
        string Quote,
        int Unread,
        string Avatar,
        string Kind,
        long Generation);

    private long _notifyGen;
    private readonly Dictionary<string, long> _notifyChatGen = new();
    private readonly Dictionary<(string Chat, string Id), (string Path, string ThumbPath)> _notifyMediaReady = new();
    private readonly Queue<(string Chat, string Id)> _notifyMediaOrder = new();
    private readonly Dictionary<(string Chat, string Id), TaskCompletionSource<(string Path, string ThumbPath)?>> _notifyMediaWaiters = new();
    private readonly Dictionary<string, ActiveToast> _notifyUpgradePending = new();

    private bool CanAutoDownloadForNotify(string kind, long fileSize) => kind switch
    {
        "image" => _settings.AutoDownloadPhotos,
        "sticker" => true,
        "video" or "ptv" or "gif" => _settings.AutoDownloadVideos && fileSize <= AutoDownloadLimit,
        _ => false,
    };

    private void ClearNotifyState(string chat)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => ClearNotifyState(chat));
            return;
        }
        _notifyChatGen[chat] = ++_notifyGen;
        _notifyUpgradePending.Remove(chat);
    }

    private void NotifyMediaArrived(string chat, string id, string path, string thumbPath)
    {
        if (path.Length == 0 && thumbPath.Length == 0)
        {
            return;
        }
        (string, string) key = (chat, id);
        if (!_notifyMediaReady.ContainsKey(key))
        {
            _notifyMediaOrder.Enqueue(key);
        }
        _notifyMediaReady[key] = (path, thumbPath);
        while (_notifyMediaReady.Count > 32 && _notifyMediaOrder.TryDequeue(out (string, string) oldest))
        {
            _notifyMediaReady.Remove(oldest);
        }
        if (_notifyMediaWaiters.Remove(key, out TaskCompletionSource<(string Path, string ThumbPath)?>? waiter))
        {
            waiter.TrySetResult((path, thumbPath));
        }
        if (_notifyUpgradePending.TryGetValue(chat, out ActiveToast? pending) && pending.MessageId == id)
        {
            _notifyUpgradePending.Remove(chat);
            _ = UpgradeNotificationWithMediaAsync(pending, path, thumbPath);
        }
    }

    private void NotifyMediaFailed(string chat, string id)
    {
        (string, string) key = (chat, id);
        if (_notifyMediaWaiters.Remove(key, out TaskCompletionSource<(string Path, string ThumbPath)?>? waiter))
        {
            waiter.TrySetResult(null);
        }
        if (_notifyUpgradePending.TryGetValue(chat, out ActiveToast? pending) && pending.MessageId == id)
        {
            _notifyUpgradePending.Remove(chat);
        }
    }

    private async Task UpgradeNotificationWithMediaAsync(ActiveToast toast, string path, string thumbPath)
    {
        string inlineImage = await Notifier.PrepareInlineImageAsync(toast.Chat, toast.MessageId, toast.Kind, path, thumbPath);
        if (inlineImage.Length == 0
            || _quitting
            || _locked
            || OnScreen(toast.Chat)
            || _notifyChatGen.GetValueOrDefault(toast.Chat) != toast.Generation)
        {
            return;
        }
        Notifier.Show(toast.Chat, toast.Title, toast.Line, toast.Unread, toast.Avatar, silent: true, quiet: true, inlineImage: inlineImage, quote: toast.Quote, hideActions: _lockedIds.Contains(toast.Chat));
    }

    /// <param name="held">It already waited (see <see cref="HoldNotificationAsync"/>).</param>
    private void OnNotify(JsonElement json, bool held = false)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        string id = json.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? "" : "";
        string kind = json.TryGetProperty("kind", out JsonElement kindEl) ? kindEl.GetString() ?? "" : "";
        long fileSize = json.TryGetProperty("file_size", out JsonElement sizeEl) && sizeEl.ValueKind == JsonValueKind.Number
            ? sizeEl.GetInt64()
            : 0;
        string mediaPath = json.TryGetProperty("media_path", out JsonElement mediaEl) ? mediaEl.GetString() ?? "" : "";
        bool group = chat.EndsWith("@g.us", StringComparison.Ordinal);
        string reaction = json.TryGetProperty("reaction", out JsonElement reacted) ? reacted.GetString() ?? "" : "";
        // People's messages and groups' each as set (Settings, Notifications);
        // reactions to ours only when asked for.
        bool wanted = group ? _settings.GroupNotifications : _settings.Notifications;
        if (reaction.Length > 0)
        {
            wanted &= group ? _settings.GroupReactionNotifications : _settings.ReactionNotifications;
        }
        // No notifications while WinZap is locked, in Do Not Disturb, or globally muted from the tray.
        if (!wanted || _settings.MuteAllNotifications || _settings.DndMode || _locked || OnScreen(chat))
        {
            return;
        }
        bool locked = _lockedIds.Contains(chat);
        bool banner = _settings.NotificationBanner switch
        {
            "never" => false,
            "open" => AppWindow.IsVisible,
            _ => true,
        };
        bool wantsMedia = banner && _settings.NotificationPreview && !locked && reaction.Length == 0
            && id.Length > 0 && CanAutoDownloadForNotify(kind, fileSize);
        // Kick off auto-download immediately (even before HoldNotificationAsync)
        // so the crisp file is often ready with zero extra wait.
        if (wantsMedia
            && (mediaPath.Length == 0 || !File.Exists(mediaPath))
            && !_notifyMediaReady.ContainsKey((chat, id)))
        {
            Engine.GetMedia(chat, id, auto: true);
        }
        // It waits a moment, in case the phone has the chat open.
        if (!held && _settings.QuietWhilePhoneInUse)
        {
            _ = HoldNotificationAsync(json.Clone(), chat);
            return;
        }
        string title = json.GetProperty("title").GetString() ?? "";
        string sender = json.GetProperty("sender").GetString() ?? "";
        string text = Strings.Line(reaction.Length > 0 ? AboutKind(json) : kind, json.GetProperty("text").GetString() ?? "");
        if (reaction.Length > 0)
        {
            text = text.Length > 0 ? Strings.F($"Reacted {reaction} to \"{text}\"") : Strings.F($"Reacted {reaction} to your message");
        }
        string line = sender.Length > 0 ? $"{sender}: {text}" : text;
        string quote = reaction.Length == 0 ? ReplyToMeLine(json) : "";
        // A locked chat's notification says nothing of it, as WhatsApp's.
        if (!_settings.NotificationPreview || locked)
        {
            title = "WinZap";
            line = reaction.Length > 0 ? Strings.T("New reaction") : Strings.T("New message");
            quote = "";
        }
        int unread = json.GetProperty("unread").GetInt32();
        string avatar = _settings.NotificationPreview && !locked
            ? NotificationPicture(chat, title, group, json.GetProperty("avatar").GetString() ?? "")
            : "";
        long gen = ++_notifyGen;
        _notifyChatGen[chat] = gen;
        _notifyUpgradePending.Remove(chat);

        if (!wantsMedia)
        {
            EmitNotification(chat, title, line, quote, unread, avatar, group, banner, inlineImage: "");
            return;
        }
        _ = PostMediaNotificationAsync(chat, id, kind, mediaPath, title, line, quote, unread, avatar, group, gen);
    }

    /// <summary>A chat's picture in a notification: its own, else the
    /// placeholder it has in the list, so all notifications line up.</summary>
    private static string NotificationPicture(string chat, string name, bool group, string avatar) =>
        avatar.Length > 0 && File.Exists(avatar)
            ? avatar
            : Taskbar.PlaceholderPicture(chat, name, group, dark: !Theme.TaskbarIsLight());

    /// <summary>What our message was that a notification is about (one replied
    /// or reacted to).</summary>
    private static string AboutKind(JsonElement json) =>
        json.TryGetProperty("about_kind", out JsonElement kind) ? kind.GetString() ?? "" : "";

    /// <summary>A reply to one of ours says so above it, with what ours
    /// said, as its bubble shows the quote; empty for anything else.</summary>
    private static string ReplyToMeLine(JsonElement json)
    {
        if (!json.TryGetProperty("reply_to_me", out JsonElement quoted) || quoted.ValueKind != JsonValueKind.String)
        {
            return "";
        }
        string said = Strings.Line(AboutKind(json), quoted.GetString() ?? "").ReplaceLineEndings(" ").Trim();
        if (said.Length == 0)
        {
            return "↩ " + Strings.T("Reply to your message");
        }
        // One line, so the reply under it keeps its room.
        const int Room = 48;
        if (said.Length > Room)
        {
            // Not through the middle of an emoji.
            int cut = char.IsHighSurrogate(said[Room - 1]) ? Room - 1 : Room;
            said = said[..cut].TrimEnd() + "…";
        }
        return "↩ " + Strings.F($"Your message: \"{said}\"");
    }

    private async Task PostMediaNotificationAsync(
        string chat,
        string id,
        string kind,
        string mediaPath,
        string title,
        string line,
        string quote,
        int unread,
        string avatar,
        bool group,
        long gen)
    {
        int readsBefore = _readElsewhere.GetValueOrDefault(chat);
        string resolvedPath = "";
        string resolvedThumb = "";
        bool timedOut = false;

        if (mediaPath.Length > 0 && File.Exists(mediaPath))
        {
            resolvedPath = mediaPath;
        }
        else if (_notifyMediaReady.TryGetValue((chat, id), out (string Path, string ThumbPath) ready))
        {
            resolvedPath = ready.Path;
            resolvedThumb = ready.ThumbPath;
        }
        else
        {
            (string, string) key = (chat, id);
            if (!_notifyMediaWaiters.TryGetValue(key, out TaskCompletionSource<(string Path, string ThumbPath)?>? waiter))
            {
                waiter = new TaskCompletionSource<(string Path, string ThumbPath)?>(TaskCreationOptions.RunContinuationsAsynchronously);
                _notifyMediaWaiters[key] = waiter;
            }
            Task completed = await Task.WhenAny(waiter.Task, Task.Delay(NotifyMediaWait));
            if (completed == waiter.Task)
            {
                if (waiter.Task.Result is (string path, string thumbPath))
                {
                    resolvedPath = path;
                    resolvedThumb = thumbPath;
                }
            }
            else if (_notifyMediaReady.TryGetValue(key, out (string Path, string ThumbPath) arrived))
            {
                _notifyMediaWaiters.Remove(key);
                resolvedPath = arrived.Path;
                resolvedThumb = arrived.ThumbPath;
            }
            else
            {
                _notifyMediaWaiters.Remove(key);
                timedOut = true;
            }
        }

        if (_quitting || _locked || OnScreen(chat)
            || _notifyChatGen.GetValueOrDefault(chat) != gen
            || _readElsewhere.GetValueOrDefault(chat) != readsBefore)
        {
            return;
        }

        string inlineImage = "";
        if (resolvedPath.Length > 0 || resolvedThumb.Length > 0)
        {
            inlineImage = await Notifier.PrepareInlineImageAsync(chat, id, kind, resolvedPath, resolvedThumb);
            if (_quitting || _locked || OnScreen(chat)
                || _notifyChatGen.GetValueOrDefault(chat) != gen
                || _readElsewhere.GetValueOrDefault(chat) != readsBefore)
            {
                return;
            }
        }

        EmitNotification(chat, title, line, quote, unread, avatar, group, banner: true, inlineImage: inlineImage);
        if (timedOut && inlineImage.Length == 0)
        {
            _notifyUpgradePending[chat] = new ActiveToast(chat, id, title, line, quote, unread, avatar, kind, gen);
        }
    }

    private void EmitNotification(
        string chat,
        string title,
        string line,
        string quote,
        int unread,
        string avatar,
        bool group,
        bool banner,
        string inlineImage)
    {
        // The phone in use: into the notification centre, without a banner or sound.
        bool phone = PhoneInUse;
        // A burst in one chat (a group talking fast): its first message pops
        // up and sounds; the next ones, while it goes on, only bring its
        // notification up to date, quietly. It pops up again once the chat
        // has been still a while, or as a reminder every few minutes if it
        // never stops; and after it was read, at once.
        DateTime now = DateTime.UtcNow;
        bool going = _lastNotified.TryGetValue(chat, out DateTime previous) && now - previous < BurstQuiet;
        bool remind = !_lastAlert.TryGetValue(chat, out DateTime alerted) || now - alerted >= BurstRemind;
        bool burst = unread > 1 && going && !remind;
        _lastNotified[chat] = now;
        if (!burst && !phone)
        {
            _lastAlert[chat] = now;
        }
        if (banner)
        {
            // Its sound is played below (Windows' Media or WinZap's tone): the toast's own stays off.
            if (phone)
            {
                Notifier.Note("quiet: the phone is in use");
            }
            Notifier.Show(chat, title, line, unread, avatar, silent: true, quiet: burst || phone, inlineImage: inlineImage, quote: quote, hideActions: _lockedIds.Contains(chat));
        }
        else
        {
            Notifier.Note($"no banner: set to \"{_settings.NotificationBanner}\"");
        }
        string sound = group ? _settings.GroupSound : _settings.MessageSound;
        // Nor do several chats at once sound over each other.
        if (!burst && !phone && now - _lastSound >= SoundGap
            && _settings.NotificationSound && sound != "none" && !_settings.SilentChats.Contains(chat) && !QuietHours())
        {
            _lastSound = now;
            PlayNotificationSound(sound, group);
        }
    }

    private void NotificationUsed(string chat, string action, string? reply)
    {
        if (action == "reminder")
        {
            OpenReminderMessage(chat, reply ?? "");
            return;
        }
        if (_locked)
        {
            // One from before it was locked. An answer isn't sent by whoever
            // is at the PC now: it waits in the box for the one who unlocks.
            ShowFromBackground();
            if (action != "mark_read")
            {
                _whenUnlocked = () =>
                {
                    OpenChatById(chat);
                    if (reply is { Length: > 0 } && !HiddenChat(chat))
                    {
                        InsertIntoComposer(reply);
                    }
                };
            }
            return;
        }
        if (HiddenChat(chat))
        {
            // Locked chats cannot be replied to or marked read without unlocking Locked chats.
            if (action == "mark_read")
            {
                return;
            }
            ShowFromBackground();
            OpenChatById(chat);
            return;
        }
        if (action == "mark_read")
        {
            Engine.MarkRead(chat);
            Notifier.Remove(chat);
            return;
        }
        if (reply is not null)
        {
            // Answered from the notification: as on the phone, that reads it.
            Engine.SendText(chat, reply);
            Engine.MarkRead(chat);
            Notifier.Remove(chat);
            return;
        }
        ShowFromBackground();
        OpenChatById(chat);
    }

    /// <summary>The window came to the front: the open chat is read now.</summary>
    private void ReadOpenChat()
    {
        if (_locked || _open is null || ChatView.Visibility != Visibility.Visible)
        {
            return;
        }
        Notifier.Remove(_open.Id);
        // Always notify the engine (which checks SQLite's true unread state)
        // so focusing right after a message arrives cannot race a debounced
        // chat-list update where _open.Unread is still 0.
        Engine.MarkRead(_open.Id);
    }

    // --- the open chat's header ----------------------------------------------------

    /// <summary>The picture, the name with a line under it, and a menu, as in
    /// WhatsApp. Built around the name from MainWindow.xaml.</summary>
    private void BuildHeader()
    {
        // Named in MainWindow.xaml: ChatTitle.Parent does not lead to it.
        Border header = ChatHeader;
        header.Child = null;
        header.Padding = new Thickness(16, 8, 8, 8);
        _headerPicture = new PersonPicture { Width = 44, Height = 44 };
        _headerSubtitle = new TextBlock
        {
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontSize = 13,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            RenderTransform = new TranslateTransform(),
        };
        _headerTyping = new TextBlock
        {
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontSize = 13,
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            Visibility = Visibility.Collapsed,
        };
        // An empty line takes no room, so the name stays in the middle; a
        // status that comes later animates smoothly into place.
        _headerSubtitle.MaxHeight = 0;
        _headerSubtitle.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            _headerSubtitle.MaxHeight = _headerSubtitle.Text.Length == 0 ? 0 : double.PositiveInfinity;
        });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform() };
        _headerNames = names;
        _headerVerified = VerifiedBadge(16);
        _headerVerified.Visibility = Visibility.Collapsed;
        Cursors.Clickable(_headerVerified);
        _headerVerified.Tapped += (_, _) => ToggleDetails();
        var titleRow = new Grid { HorizontalAlignment = HorizontalAlignment.Left, ColumnSpacing = 6 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(ChatTitle);
        Grid.SetColumn(_headerVerified, 1);
        titleRow.Children.Add(_headerVerified);
        names.Children.Add(titleRow);
        // In a community's chat, which one it is, in the line's place.
        names.Children.Add(BuildCommunitySwitch());
        names.Children.Add(_headerSubtitle);
        names.Children.Add(_headerTyping);
        var more = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 16 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            AllowFocusOnInteraction = false,
        };
        var find = new Button
        {
            Content = new FontIcon { Glyph = "\uE721", FontSize = 16 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(find, Strings.T("Search this chat (Ctrl+F)"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(find, Strings.T("Search this chat"));
        find.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control });
        find.Click += (_, _) => ShowFindBar();
        ToolTipService.SetToolTip(more, Strings.T("More"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, Strings.T("More options"));
        more.Click += (_, _) =>
        {
            if (_open is null)
            {
                return;
            }
            ShowChatMenu(_open, more);
        };
        // A person's chat: video and voice calls; a group's: one
        // camera button with its menu, as WhatsApp's.
        _headerCalls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _headerVideo = MarkButton(CallGlyph(VideoCallGlyph, 18, Res<Brush>("TextFillColorPrimaryBrush")), Strings.T("Video call"), () =>
        {
            if (_open is not null)
            {
                VideoCall(_open.Id);
            }
        });
        _headerCalls.Children.Add(_headerVideo);
        _headerVoice = MarkButton(CallGlyph(VoiceCallGlyph, 18, Res<Brush>("TextFillColorPrimaryBrush")), Strings.T("Voice call"), () =>
        {
            if (_open is not null)
            {
                StartVoiceCall(_open.Id);
            }
        });
        _headerCalls.Children.Add(_headerVoice);
        _headerGroupCall = GroupCallButton();
        _headerCalls.Children.Add(_headerGroupCall);
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_headerPicture);
        // A community's announcements: its rounded-square icon in the picture's place.
        _headerTile = new Grid { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        Cursors.Clickable(_headerTile);
        _headerTile.Tapped += (_, _) => ToggleDetails();
        grid.Children.Add(_headerTile);
        Grid.SetColumn(names, 1);
        grid.Children.Add(names);
        Grid.SetColumn(_headerCalls, 2);
        grid.Children.Add(_headerCalls);
        Grid.SetColumn(find, 3);
        grid.Children.Add(find);
        Grid.SetColumn(more, 4);
        grid.Children.Add(more);
        // A narrow window shows the chat alone: its way back to the list
        // (MainWindow.Narrow.cs).
        _chatBack = SectionBack(Strings.T("Back to chats"), BackToChatList);
        _chatBack.VerticalAlignment = VerticalAlignment.Center;
        _chatBack.Visibility = Visibility.Collapsed;
        var outer = new Grid { ColumnSpacing = 4 };
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.Children.Add(_chatBack);
        Grid.SetColumn(grid, 1);
        outer.Children.Add(grid);
        header.Child = outer;
    }

    private FrameworkElement? _headerVerified;

    private void UpdateHeader(ChatItem chat)
    {
        UpdateHeaderPicture(chat);
        if (_headerVerified is not null)
        {
            _headerVerified.Visibility = chat.Verified ? Visibility.Visible : Visibility.Collapsed;
        }
        // Another chat: its own typing, if any.
        // Typing shows under the messages at the chat's end; further up, in
        // the place of the line under the name (MainWindow.TypingRoom.cs).
        bool self = IsSelf(chat.Id);
        ShowHeaderCalls(chat);
        _headerTyping.Visibility = Visibility.Collapsed;
        _headerSubtitle.Visibility = Visibility.Visible;
        // The last chat's hint, if still going, ends here.
        ResetHeaderSubtitleMotion();
        _headerSubtitle.Text = chat.Kind switch
        {
            "group" => "",
            // Our own chat: as WhatsApp, no hint and no presence.
            _ when self => Strings.T("Message yourself"),
            // Until their presence arrives: nothing (no number).
            _ => "",
        };
        if (chat.Kind is "person" or "group" && !self)
        {
            ShowContactHint(chat.Kind == "group");
        }
        if (!self)
        {
            Engine.GetChatInfo(chat.Id);
        }
        if (!chat.AvatarRequested)
        {
            chat.AvatarRequested = true;
            Engine.GetAvatar(chat.Id);
        }
    }

    private void UpdateHeaderPicture(ChatItem chat)
    {
        Faces.Show(_headerPicture, chat.Id, chat.Name, chat.Avatar, chat.IsGroup);
        if (chat.Name.Length > 0)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_headerPicture, chat.Name);
        }
    }

    /// <summary>"online", or when they were last seen.</summary>
    private TextBlock _headerTyping = new();

    // --- profile and settings ----------------------------------------------------

    private ToggleSwitch Toggle(string text, bool on, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Header = text, IsOn = on };
        toggle.Toggled += (_, _) =>
        {
            changed(toggle.IsOn);
            _settings.Save();
        };
        return toggle;
    }

    private void ShowProfile(JsonElement json)
    {
        string id = json.GetProperty("id").GetString() ?? "";
        if (id.Length > 0)
        {
            _me = Phone.Own = id;
        }
        _meName.Text = json.GetProperty("name").GetString() ?? "";
        _mePhone = id.Length > 0 ? Phone.Format(id) : "";
        _meUsername = json.TryGetProperty("username", out JsonElement handle) ? handle.GetString() ?? "" : _meUsername;
        string about = json.GetProperty("about").GetString() ?? "";
        string emoji = json.TryGetProperty("about_emoji", out JsonElement e) ? e.GetString() ?? "" : "";
        long until = json.TryGetProperty("about_until", out JsonElement u) ? u.GetInt64() : 0;
        // The first answer has only the name; the about follows it.
        if (about.Length > 0 || emoji.Length > 0 || _aboutLoaded)
        {
            _aboutLoaded = true;
            _aboutText = about;
            _aboutEmoji = emoji;
            _aboutUntil = until;
        }
        _meAvatar.DisplayName = _meName.Text;
        Faces.SetId(_meAvatar, _me);
        SettingsChanged();
        if (_me.Length > 0)
        {
            WantHiRes(_me, _meAvatar);
        }
    }

    // --- building blocks -----------------------------------------------------------

    /// <summary>The right-hand layer, like the open chat's.</summary>
    private static FrameworkElement Layer(FrameworkElement content) => new Border
    {
        Background = Res<Brush>("LayerFillColorDefaultBrush"),
        BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1, 1, 0, 0),
        CornerRadius = new CornerRadius(8, 0, 0, 0),
        Child = content,
    };

    /// <summary>A list row: picture, name, a line under it, a time on the
    /// right, and an optional icon.</summary>
    private static FrameworkElement Row(string name, string line, string time, ImageSource? picture,
        bool isGroup, string tag, Brush? lineBrush, string? glyph)
    {
        var grid = new Grid { Padding = new Thickness(0, 8, 0, 8), ColumnSpacing = 12, Tag = tag };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Faces.Make(tag, name, 40, picture, isGroup));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var second = new TextBlock
        {
            Text = line,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = lineBrush ?? Res<Brush>("TextFillColorSecondaryBrush"),
        };
        text.Children.Add(second);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        right.Children.Add(new TextBlock
        {
            Text = time,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        if (glyph is not null)
        {
            right.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right });
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    private string _afterHint = "";
    private int _subtitleGen;

    /// <summary>The line under the name; while the hint shows, kept for
    /// when it goes, then swapped in with a Fluent cross-slide.</summary>
    private void SetSubtitle(string text)
    {
        // A community's chat has its community there, or who types in it.
        if (_communitySwitch.Visibility == Visibility.Visible
            || (_headerTyping.Visibility == Visibility.Visible && _open is ChatItem chat && CommunityOf(chat.Id).Length > 0))
        {
            return;
        }
        if (_hintTimer?.IsEnabled == true)
        {
            if (text.Length > 0)
            {
                _afterHint = text;
            }
            return;
        }
        string current = _headerSubtitle.Text;
        if (text == current)
        {
            return;
        }
        if (text.Length == 0)
        {
            HintAway();
        }
        else if (current.Length == 0)
        {
            RevealSubtitle(text);
        }
        else
        {
            SwapSubtitle(text);
        }
    }

    private void ResetHeaderSubtitleMotion()
    {
        _subtitleGen++;
        _hintTimer?.Stop();
        _hintStory?.Stop();
        _hintStory = null;
        _afterHint = "";
        _headerSubtitle.Opacity = 1;
        if (_headerSubtitle.RenderTransform is TranslateTransform subMove)
        {
            subMove.Y = 0;
        }
        if (_headerNames?.RenderTransform is TranslateTransform namesMove)
        {
            namesMove.Y = 0;
        }
    }

    private StackPanel? _headerNames;
    /// <summary>The header's call buttons, shown for a person's chat.</summary>
    private StackPanel _headerCalls = null!;
    private Button _headerVideo = null!;
    private Button _headerVoice = null!;
    private Button _headerGroupCall = null!;

    /// <summary>The header's call buttons for a chat: a person's two, a
    /// group's one with its menu, none where there's nobody to call.</summary>
    private void ShowHeaderCalls(ChatItem chat)
    {
        bool group = chat.Kind == "group";
        _headerCalls.Visibility = Callable(chat.Id, chat.Kind) ? Visibility.Visible : Visibility.Collapsed;
        _headerVideo.Visibility = group ? Visibility.Collapsed : Visibility.Visible;
        _headerVoice.Visibility = group ? Visibility.Collapsed : Visibility.Visible;
        _headerGroupCall.Visibility = group ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A group's call button, as WhatsApp's: the camera and a ▾;
    /// its menu Voice call and Video call, then Select people (whom it
    /// rings), Send call link (to this group) and Schedule call.</summary>
    private Button GroupCallButton()
    {
        Brush? ink = Res<Brush>("TextFillColorPrimaryBrush");
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        face.Children.Add(CallGlyph(VideoCallGlyph, 18, ink));
        face.Children.Add(ShapeIcon(CaretShape, 10, ink));
        var button = new Button
        {
            Content = face,
            Height = 40,
            Padding = new Thickness(10, 0, 6, 0),
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, Strings.T("Call"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Strings.T("Call"));
        var menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        void Add(string glyph, string text, Action<string> act)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) =>
            {
                if (_open is { Kind: "group" } open)
                {
                    act(open.Id);
                }
            };
            menu.Items.Add(item);
        }
        Add("\uE717", Strings.T("Voice call"), group => StartGroupCall(group));
        Add("\uE714", Strings.T("Video call"), VideoCall);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("\uE716", Strings.T("Select people"), group => StartGroupCall(group, pick: true));
        Add("\uE71B", Strings.T("Send call link"), group => ShowCallLinkDialogFor(group));
        Add("\uE787", Strings.T("Schedule call"), _ => ShowScheduleNote(button, Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight));
        button.Flyout = menu;
        return button;
    }
    /// <summary>The hint on show: "click here for contact info" or "for group info".</summary>
    private string _hintText = "";
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _hintStory;
    private DispatcherTimer? _hintTimer;

    /// <summary>As WhatsApp, on opening a chat: "click here for contact
    /// info" (or group info) under the name at once, a few seconds, then it
    /// cross-fades to online/last seen/members or glides cleanly away.</summary>
    private void ShowContactHint(bool group)
    {
        ResetHeaderSubtitleMotion();
        // A community's chat has its community there, and that stays.
        if (group && _open is not null && CommunityOf(_open.Id).Length > 0)
        {
            return;
        }
        _hintText = group ? Strings.T("click here for group info") : Strings.T("click here for contact info");
        _headerSubtitle.Text = _hintText;
        int gen = _subtitleGen;
        _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer?.Stop();
            if (gen != _subtitleGen)
            {
                return;
            }
            if (_afterHint.Length > 0)
            {
                string next = _afterHint;
                _afterHint = "";
                SwapSubtitle(next);
                return;
            }
            if (_headerSubtitle.Text == _hintText)
            {
                HintAway();
            }
        };
        _hintTimer.Start();
    }

    /// <summary>Smooth Fluent vertical cross-slide when replacing one subtitle
    /// with another (e.g. group info hint to member names, or online to last seen and back).</summary>
    private void SwapSubtitle(string next)
    {
        _hintStory?.Stop();
        int gen = ++_subtitleGen;
        if (_headerSubtitle.RenderTransform is not TranslateTransform subMove)
        {
            _headerSubtitle.Text = next;
            return;
        }
        var outStory = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var fadeOut = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = _headerSubtitle.Opacity,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(110),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn },
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fadeOut, _headerSubtitle);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fadeOut, "Opacity");
        var slideOut = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = subMove.Y,
            To = -4,
            Duration = TimeSpan.FromMilliseconds(110),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn },
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(slideOut, subMove);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(slideOut, "Y");
        _headerSubtitle.Opacity = 0;
        subMove.Y = -4;
        outStory.Children.Add(fadeOut);
        outStory.Children.Add(slideOut);
        outStory.Completed += (_, _) =>
        {
            if (gen != _subtitleGen)
            {
                return;
            }
            _headerSubtitle.Text = next;
            _headerSubtitle.Opacity = 1;
            subMove.Y = 0;
            var inStory = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            var fadeIn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(190),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
                FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fadeIn, _headerSubtitle);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fadeIn, "Opacity");
            var slideIn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = 6,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(190),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
                FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(slideIn, subMove);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(slideIn, "Y");
            inStory.Children.Add(fadeIn);
            inStory.Children.Add(slideIn);
            _hintStory = inStory;
            inStory.Begin();
        };
        _hintStory = outStory;
        outStory.Begin();
    }

    /// <summary>Smooth synchronized reveal when a subtitle (like "online")
    /// arrives after the chat title was already centered with no subtitle.</summary>
    private void RevealSubtitle(string text)
    {
        _hintStory?.Stop();
        _subtitleGen++;
        _headerSubtitle.Text = text;
        _headerSubtitle.Opacity = 1;
        if (_headerSubtitle.RenderTransform is not TranslateTransform subMove
            || _headerNames?.RenderTransform is not TranslateTransform namesMove)
        {
            return;
        }
        subMove.Y = 0;
        namesMove.Y = 0;
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var liftNames = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 8,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(liftNames, namesMove);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(liftNames, "Y");
        var fadeIn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fadeIn, _headerSubtitle);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fadeIn, "Opacity");
        var slideSub = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 5,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(slideSub, subMove);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(slideSub, "Y");
        story.Children.Add(liftNames);
        story.Children.Add(fadeIn);
        story.Children.Add(slideSub);
        _hintStory = story;
        story.Begin();
    }

    /// <summary>The hint fades softly downward as the name glides smoothly to
    /// the vertical middle with zero layout jump.</summary>
    private void HintAway()
    {
        if (_headerNames?.RenderTransform is not TranslateTransform glide
            || _headerSubtitle.RenderTransform is not TranslateTransform subMove
            || _headerSubtitle.ActualHeight <= 0)
        {
            _headerSubtitle.Text = "";
            return;
        }
        _hintStory?.Stop();
        int gen = ++_subtitleGen;
        double shift = _headerSubtitle.ActualHeight / 2;
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var down = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0,
            To = shift,
            Duration = TimeSpan.FromMilliseconds(250),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(down, glide);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(down, "Y");
        var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = _headerSubtitle.Opacity,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, _headerSubtitle);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
        var subDrop = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = subMove.Y,
            To = 3,
            Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(subDrop, subMove);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(subDrop, "Y");
        story.Children.Add(down);
        story.Children.Add(fade);
        story.Children.Add(subDrop);
        story.Completed += (_, _) =>
        {
            if (gen != _subtitleGen)
            {
                return;
            }
            // The line collapses and the name is laid out at the exact pixel
            // where the glide landed; transform and opacity reset cleanly.
            _headerSubtitle.Text = "";
            story.Stop();
            glide.Y = 0;
            subMove.Y = 0;
            _headerSubtitle.Opacity = 1;
            _hintStory = null;
        };
        _hintStory = story;
        story.Begin();
    }
}
