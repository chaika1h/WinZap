using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;

namespace WinZap;

public sealed partial class MainWindow : Window
{
    public ObservableCollection<ChatItem> Chats { get; } = new();
    public ObservableCollection<MessageItem> Messages { get; } = new();

    /// <summary>The chat on the right, if any.</summary>
    private ChatItem? _open;
    /// <summary>The message the next one answers, if any.</summary>
    private MessageItem? _replyTo;
    /// <summary>Set while the chat list is rebuilt, so that is not taken for a click.</summary>
    private bool _syncingChats;

    public MainWindow()
    {
        InitializeComponent();
        // The window's own presenter before anything else sets it up
        // (MainWindow.WindowPlace.cs).
        UsePresenter();
        // The theme first: the pages built below take their colours from it.
        StartTheme();
        Veil.Give(Root);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        TitleBarFor(Theme.Current);
        TitleIcon.Child = Logo.Make(22);
        // Registered for handled events too: selectable text in a bubble
        // would otherwise take the right-click for itself.
        MessageList.AddHandler(UIElement.ContextRequestedEvent,
            new TypedEventHandler<UIElement, ContextRequestedEventArgs>(MessageList_ContextRequested), true);
        MessageList.AddHandler(UIElement.DoubleTappedEvent,
            new DoubleTappedEventHandler(MessageList_DoubleTapped), true);
        MessageList.Loaded += (_, _) => WatchMessageScroll();
        // Loaded while the chat was still hidden, the list has no scroller
        // yet: looked for again once it has a size.
        MessageList.SizeChanged += (_, _) => WatchMessageScroll();
        // No sliding of rows by WinUI when a message arrives or a chat moves
        // to the top: it read as the list redrawing. A chat going up is moved
        // by us (MainWindow.ChatRise.cs).
        MessageList.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        ChatList.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        // A link's preview with only its small picture here: the full one,
        // from WhatsApp's servers, for the bubble (or Links row) that asked.
        MessageItem.WantsFullLinkPicture += message =>
        {
            _linkPictureWaiting[(message.Chat, message.Id)] = new WeakReference<MessageItem>(message);
            Engine.GetThumb(message.Chat, message.Id);
        };
        // A poll's vote, a contact's chat, a contact to add (Cards).
        Cards.Voted += (message, options) => Engine.VotePoll(message.Chat, message.Id, options);
        BusinessButtons.Pressed += BusinessButtonPressed;
        ShopPicture.Opened += OpenShopPicture;
        ShopPicture.ByItself = () => _settings.AutoDownloadPhotos;
        Cards.Answered += (message, answer) => Engine.AnswerEvent(message.Chat, message.Id, answer);
        Cards.OpenLink += OpenLinkWhenReady;
        Cards.AddContact += (number, name) => _ = AddContactAsync(number, name);
        // A person rings at once; for a group it is asked first.
        Cards.CallBack += Call;
        // A mentioned name in a message opens that person's chat.
        RichBody.WhatsAppLinkClicked += OpenLinkWhenReady;
        RichBody.MentionClicked += (id, name) =>
        {
            if (id != _me && name != "You")
            {
                OpenChatById(id, name);
            }
        };
        // The day labels follow every change to the list, once per batch.
        // The rows in the list, too, unless the chat before is still shown.
        Messages.CollectionChanged += (_, change) =>
        {
            if (!_rowsHeld)
            {
                FollowingRows.Apply(ShownMessages, Messages, change);
            }
            InvalidateNearRows();
            if (!_daysPending)
            {
                _daysPending = true;
                DispatcherQueue.TryEnqueue(UpdateDays);
            }
        };
        // Esc steps back one thing at a time, as in WhatsApp.
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) => args.Handled = Escape();
        Root.KeyboardAccelerators.Add(escape);
        AddScaleKeys();
        AddChatKeys();
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        // The hand pointer over anything that can be clicked.
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) => UpdatePointer(args.OriginalSource)), true);
        // Menus, flyouts and dialogs float outside the window's own tree:
        // each one gets the same hand over what can be clicked in it.
        // Only while WinZap is in front: popups open only then, and an idle
        // WinZap shouldn't wake four times a second for nothing.
        _popupTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _popupTimer.Tick += (_, _) => WatchPopups();
        // A popup takes the theme as it opens, not up to a tick later:
        // menus and flyouts otherwise open in the theme WinZap started in.
        Root.LayoutUpdated += (_, _) =>
        {
            ThemeOpenPopups();
            WatchPopupsThrottled();
        };
        RestoreWindowPlace();
        StartMemoryTrim();
        InitSections();
        InitComposerFocus();
        LoadingLogo.Child = Logo.Emblem(64);
        StartChatTheme();
        StartSpellCheck();
        // The speakers chosen in Settings, Video and audio.
        _ = LoadSpeakerAsync();
        GifPlayer.AutoDownloadEnabled = _settings.AutoDownloadVideos;
        StartAppLock();
        if (!App.Demo)
        {
            Startup.FollowMove(_settings.StartInTray);
        }
        // The words written in XAML, in the language in use; rows and menus
        // made later get theirs as they come.
        Strings.Translate(Root);
        ChatList.ContainerContentChanging += (_, args) =>
        {
            if (!args.InRecycleQueue)
            {
                TranslateOnce(args.ItemContainer);
            }
        };
        if (Math.Abs(_settings.Scale - 1) > 0.001)
        {
            ApplyScale(_settings.Scale);
        }

        try
        {
            // Events arrive on the engine's thread; the interface has its own.
            Microsoft.UI.Dispatching.DispatcherQueue uiQueue = DispatcherQueue;
            Engine.Start(App.DataDir, json =>
            {
                if (_quitting)
                {
                    return;
                }
                uiQueue.TryEnqueue(() => OnEvent(json));
            });
            // Times the engine writes into messages (an event's) are local.
            Engine.SetUtcOffset((int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes);
            Engine.SetSecurityNotices(_settings.SecurityNotifications);
            Engine.SetVideoCodec(_settings.VideoCodec);
        }
        catch (Exception error)
        {
            ShowLoading(error is DllNotFoundException
                ? Strings.T("winzap_core.dll is missing next to WinZap.exe.")
                : error.Message, busy: false);
        }
    }

    /// <summary>One event from the engine. An error handling it is logged
    /// and shown, never allowed to take the app down.</summary>
    private void OnEvent(JsonElement json)
    {
        if (_quitting)
        {
            return;
        }
        string type = "";
        try
        {
            type = json.GetProperty("type").GetString() ?? "";
            HandleEvent(type, json);
        }
        catch (Exception error)
        {
            CrashLog.Write($"handling the engine event \"{type}\"", error);
            ShowError(Strings.F($"Something went wrong showing \"{type}\": {error.Message} (details in crash.log)"));
        }
    }

    private void HandleEvent(string type, JsonElement json)
    {
        switch (type)
        {
            case "status":
                OnStatus(
                    json.GetProperty("state").GetString() ?? "",
                    json.GetProperty("detail").GetString() ?? "");
                break;
            case "qr":
                CodeToScan(json.GetProperty("size").GetInt32(), json.GetProperty("modules").GetString() ?? "");
                break;
            case "link_code":
                _link?.ShowTyped(json.GetProperty("code").GetString() ?? "", json.GetProperty("seconds").GetInt32());
                break;
            case "link_code_failed":
                _link?.NumberFailed(json.GetProperty("why").GetString() ?? "");
                break;
            case "chats":
                SyncLists(json.GetProperty("lists"));
                SyncAllChats(json.GetProperty("chats"));
                PlacePendingChat();
                LinkChatsLoaded();
                AskCommunitiesOnce();
                RebuildCommunitySoon();
                RefreshTaskbarJumpList();
                break;
            case "messages":
                if (_open is not null && json.GetProperty("chat").GetString() == _open.Id)
                {
                    // The ones already on screen are kept as they are, the new
                    // ones go in where they belong: a reload doesn't redraw.
                    Dictionary<string, MessageItem> shown = new();
                    foreach (MessageItem item in AllChatMessages())
                    {
                        shown.TryAdd(item.Id, item);
                    }
                    var fresh = new List<MessageItem>();
                    foreach (JsonElement message in json.GetProperty("messages").EnumerateArray())
                    {
                        string messageId = message.GetProperty("id").GetString() ?? "";
                        // One shown already (kept from the last visit) takes
                        // what changed meanwhile: ticks, reactions, a star.
                        fresh.Add(shown.TryGetValue(messageId, out MessageItem? kept) && kept.Refresh(message)
                            ? kept
                            : MessageItem.From(message, _open.IsGroup, lazy: true));
                    }
                    // Fewer than were asked for: that is the whole chat, and
                    // WhatsApp's encryption note goes over its first message.
                    bool whole = fresh.Count < _firstPageLimit;
                    _firstPageLimit = Engine.FirstPage;
                    if (whole)
                    {
                        WithEncryptionNotice(fresh, shown);
                    }
                    fresh = GroupPhotoAlbums(fresh);
                    // The newest messages: the list is at the chat's end again.
                    _messagesCame = true;
                    _moreNewer = false;
                    _loadingNewer = false;
                    _newBelow = 0;
                    Reconcile(Messages, fresh);
                    SyncPlayingVoiceItem();
                    MessageItem? firstUnread = MarkFirstUnread(startTimer: _jumpTo is not null);
                    bool goToUnread = _jumpTo is null && firstUnread is not null;
                    ShowRows();
                    SetScrollMode(keepLast: _jumpTo is null && !goToUnread);
                    UpdateDownButton();
                    _moreOlder = !whole;
                    _loadingOlder = false;
                    _phoneHasNone = json.TryGetProperty("start", out JsonElement start) && start.GetBoolean();
                    // Too few to scroll back through: ask the phone right away,
                    // quietly (the chat's start is likely here already: no
                    // banner, and nothing said if the phone has none).
                    if (!_moreOlder && Messages.Count is > 0 and < 30)
                    {
                        DispatcherQueue.TryEnqueue(() => AskPhoneForOlder(quiet: true));
                    }
                    if (_jumpTo is string target)
                    {
                        if (JumpToLoaded(target))
                        {
                            _jumpTo = null;
                            _phoneTimeout?.Stop();
                            _historyBanner.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            // Further back than the newest messages: the
                            // stretch around it, not the whole chat.
                            Engine.GetAround(_open.Id, target);
                        }
                    }
                    else if (goToUnread)
                    {
                        _ = ScrollToUnreadAsync(firstUnread!, _jumpGeneration);
                    }
                    else
                    {
                        ScrollToEnd();
                        SettleNow();
                    }
                }
                break;
            case "message":
                OnMessage(json.GetProperty("message"));
                break;
            case "media":
                MediaArrived(
                    json.GetProperty("chat").GetString() ?? "",
                    json.GetProperty("id").GetString() ?? "",
                    json.GetProperty("path").GetString() ?? "",
                    json.TryGetProperty("thumb_path", out JsonElement thumbPath) ? thumbPath.GetString() ?? "" : "");
                break;
            case "uploading":
                if (FindMessage(json) is MessageItem uploading)
                {
                    uploading.UploadPercent = json.GetProperty("percent").GetInt32();
                }
                break;
            case "downloading":
            {
                string dlChat = json.GetProperty("chat").GetString() ?? "";
                string dlId = json.GetProperty("id").GetString() ?? "";
                int dlPercent = json.GetProperty("percent").GetInt32();
                foreach (MessageItem downloading in AllChatMessages()
                    .Where(item => item.Chat == dlChat && item.Id == dlId)
                    .Concat(ThreadCopies(dlChat, dlId))
                    .Concat(StarredItems(dlChat, dlId))
                    .Concat(KeptChatItems(dlChat, dlId)))
                {
                    downloading.DownloadPercent = dlPercent;
                }
                ViewerDownloading(dlChat, dlId, dlPercent);
                BulkExportDownloading(dlChat, dlId);
                break;
            }
            case "tick":
                if (FindMessage(json) is MessageItem sent)
                {
                    sent.Status = Math.Max(sent.Status, json.GetProperty("status").GetInt32());
                    RefreshMessageInfo(sent);
                }
                foreach (MessageItem copy in ThreadCopies(json.GetProperty("chat").GetString() ?? "", json.GetProperty("id").GetString() ?? ""))
                {
                    copy.Status = Math.Max(copy.Status, json.GetProperty("status").GetInt32());
                }
                break;
            case "going":
            {
                // One of ours couldn't be sent, or goes again.
                string goingChat = json.GetProperty("chat").GetString() ?? "", goingId = json.GetProperty("id").GetString() ?? "";
                bool notSent = json.GetProperty("failed").GetBoolean();
                foreach (MessageItem going in AllChatMessages()
                    .Where(item => item.Chat == goingChat && item.Id == goingId)
                    .Concat(ThreadCopies(goingChat, goingId))
                    .Concat(KeptChatItems(goingChat, goingId)))
                {
                    going.Failed = notSent;
                }
                break;
            }
            case "receipt":
                // Someone got, read or opened one of ours: its info, if shown, again.
                if (_infoFor is MessageItem infoShown
                    && infoShown.Chat == json.GetProperty("chat").GetString()
                    && infoShown.Id == json.GetProperty("id").GetString())
                {
                    RefreshMessageInfo(infoShown);
                }
                break;
            case "group_role":
                string roleChat = json.GetProperty("chat").GetString() ?? "";
                foreach (ChatItem item in _allChats.Where(item => item.Id == roleChat))
                {
                    item.IsAdmin = json.GetProperty("admin").GetBoolean();
                }
                break;
            case "export":
                ExportArrived(json);
                break;
            case "history_requested":
            case "history_arrived":
                PhoneHistoryEvent(type, json);
                break;
            case "pictures_to_read":
                PicturesToRead(json);
                break;
            case "found_media":
                FoundMediaArrived(json);
                break;
            case "day_counts":
                DayCountsArrived(json);
                break;
            case "search_results":
                SearchResultsArrived(json);
                break;
            case "older":
                OlderArrived(json);
                break;
            case "around":
                AroundArrived(json);
                break;
            case "newer":
                NewerArrived(json);
                break;
            case "chat_media":
                ChatMediaArrived(json);
                break;
            case "sync_progress":
            case "contacts":
            case "number_checked":
            case "username_found":
            case "group_created":
            case "starred_messages":
                StartEvent(type, json);
                break;
            case "thread":
                ThreadArrived(json);
                break;
            case "revoked":
            case "edited":
            case "deleted":
            case "kept_in_chat":
            case "starred":
            case "pinned_message":
                MessageActionEvent(type, json);
                break;
            case "reactions":
                ReactionsArrived(json);
                break;
            case "expired":
            {
                // Disappearing messages whose time was up: gone, as on the
                // phone, from the open chat and from one kept in memory.
                string chat = json.GetProperty("chat").GetString() ?? "";
                var ids = json.GetProperty("ids").EnumerateArray().Select(id => id.GetString() ?? "").ToHashSet();
                for (int index = Messages.Count - 1; index >= 0; index--)
                {
                    if (Messages[index].Chat == chat && ids.Contains(Messages[index].Id))
                    {
                        Messages.RemoveAt(index);
                    }
                }
                if (_keptChats.TryGetValue(chat, out KeptChat? kept))
                {
                    kept.Messages.RemoveAll(message => ids.Contains(message.Id));
                }
                ThreadForgets(chat, ids);
                ForgetTranscripts(chat, ids);
                break;
            }
            case "emptied":
            {
                // A chat deleted or cleared, here or on the phone.
                string chat = json.GetProperty("chat").GetString() ?? "";
                HashSet<string> left = json.GetProperty("left").EnumerateArray().Select(id => id.GetString() ?? "").ToHashSet();
                foreach ((string Chat, string Id) key in _transcribing.Keys.Where(k => k.Chat == chat && !left.Contains(k.Id)).ToList())
                {
                    _transcribing.Remove(key);
                }
                foreach ((string Chat, string Id) key in _autoKnown.Where(k => k.Chat == chat && !left.Contains(k.Id)).ToList())
                {
                    _autoKnown.Remove(key);
                }
                foreach ((string Chat, string Id) key in _transcribeWaitingMedia.Keys.Where(k => k.Chat == chat && !left.Contains(k.Id)).ToList())
                {
                    _transcribeWaitingMedia.Remove(key);
                }
                foreach (KeyValuePair<string, MessageItem> pair in _transcribeWaitingWav.Where(p => p.Value.Chat == chat && !left.Contains(p.Value.Id)).ToList())
                {
                    _transcribeWaitingWav.Remove(pair.Key);
                }
                VoiceTranscriber.ForgetChat(chat, left);
                break;
            }
            case "order":
            case "order_picture":
            case "order_failed":
                OrderEvent(type, json);
                break;
            case "link_preview":
                LinkPreviewArrived(json);
                break;
            case "poll_votes":
            {
                string chat = json.GetProperty("chat").GetString() ?? "";
                string id = json.GetProperty("id").GetString() ?? "";
                JsonElement votes = json.GetProperty("votes");
                foreach (MessageItem message in Messages.Where(item => item.Chat == chat && item.Id == id))
                {
                    message.SetVotes(votes);
                }
                break;
            }
            case "thumb":
                ThumbArrived(json.GetProperty("chat").GetString() ?? "", json.GetProperty("id").GetString() ?? "",
                    Convert.FromBase64String(json.GetProperty("thumb").GetString() ?? ""));
                break;
            case "heard":
            {
                string heardChat = json.GetProperty("chat").GetString() ?? "";
                var heardIds = json.GetProperty("ids").EnumerateArray().Select(id => id.GetString() ?? "").ToHashSet();
                // In the chat, in a thread beside it, and in the chat kept to
                // come back to: the message, and what answers it.
                IEnumerable<MessageItem> shown = AllChatMessages().Where(item => item.Chat == heardChat);
                if (heardChat == _threadChat)
                {
                    shown = shown.Concat(_threadItems);
                }
                if (_keptChats.TryGetValue(heardChat, out KeptChat? keptHeard))
                {
                    shown = shown.Concat(keptHeard.Messages);
                }
                foreach (MessageItem message in shown)
                {
                    if (heardIds.Contains(message.Id))
                    {
                        message.Heard = true;
                    }
                    if (heardIds.Contains(message.QuoteId))
                    {
                        message.QuoteOpened();
                    }
                }
                break;
            }
            case "missed_arrived":
                // Messages missed while away came from the phone: the open
                // chat, followed at its end, loads again to show them in place
                // (scrolled back, they are there on the next visit).
                if (_open is not null && !_moreNewer && _jumpTo is null && _stickToEnd
                    && json.GetProperty("chats").EnumerateArray().Any(chat => chat.GetString() == _open.Id))
                {
                    Engine.GetMessages(_open.Id);
                }
                break;
            case "thumb_failed":
                TileThumbFailed(json.GetProperty("chat").GetString() ?? "", json.GetProperty("id").GetString() ?? "");
                break;
            case "sticker_sound":
                StickerSoundArrived(json);
                break;
            case "sticker_sound_failed":
                StickerSoundFailed(json);
                break;
            case "media_failed":
            {
                string failedChat = json.GetProperty("chat").GetString() ?? "";
                string failedId = json.GetProperty("id").GetString() ?? "";
                GifPlayer.ForgetAsked(failedChat, failedId);
                // A picture keeps its preview and says why; files and the viewer say so.
                MediaFailed(failedChat, failedId,
                    json.TryGetProperty("why", out JsonElement why) ? why.GetString() ?? "offline" : "offline");
                if (_panelWaiting.ContainsKey((failedChat, failedId)) || _stickerIds.Contains((failedChat, failedId)))
                {
                    DropSticker(failedChat, failedId);
                }
                break;
            }
            case "error":
                Toast(Strings.Said(json.GetProperty("text").GetString() ?? ""), ToastKind.Error);
                CommunityAskFailed(json.GetProperty("text").GetString() ?? "");
                if (_compacting)
                {
                    // It may have been that; asked for again, it says so again.
                    _compacting = false;
                    SettingsChanged();
                }
                break;
            default:
                OnSectionEvent(type, json);
                break;
        }
    }

    private void OnStatus(string state, string detail)
    {
        switch (state)
        {
            case "connecting":
                LinkOnline(false);
                if (_settings.DndMode)
                {
                    ConnectionText.Text = Strings.T("Do Not Disturb");
                    ConnectionText.Visibility = Visibility.Visible;
                }
                else if (_warming)
                {
                    // The first chats are on their way: the screen stays.
                }
                else if (_linking)
                {
                    LinkingStarts();
                }
                else if (_nav.Visibility == Visibility.Visible)
                {
                    ConnectionText.Text = Strings.T("Connecting…");
                    ConnectionText.Visibility = Visibility.Visible;
                }
                else
                {
                    ShowLoading(detail.Length > 0 ? Strings.Said(detail) + "…" : Strings.T("Connecting to WhatsApp…"), busy: true);
                }
                break;
            case "pairing":
                // The code itself follows in a "qr" event.
                break;
            case "paired":
                LinkMade();
                break;
            case "connected":
                bool wasDisconnected = _engineDisconnected;
                _engineConnected = true;
                _engineDisconnected = false;
                _networkReconnectTimer?.Stop();
                if (_settings.DndMode)
                {
                    if (!StartWarmUp())
                    {
                        Show(ChatView);
                    }
                    UpdateDndUi();
                    UpdateTrayStatus();
                    Engine.Suspend();
                    break;
                }
                LinkOnline(true);
                UpdateTrayStatus();
                if (!_phoneWaiting)
                {
                    // Turned down while offline: the phone can be asked now.
                    _phoneAskedBefore = "";
                }
                // Connected: the title stands alone, as WhatsApp's.
                ConnectionText.Text = "";
                ConnectionText.Visibility = Visibility.Collapsed;
                // Just linked: the chats come from the phone first.
                if (!StartWarmUp())
                {
                    Show(ChatView);
                }
                // Followed at its end, the chat loads again; scrolled back in,
                // it stays where it is read.
                if (wasDisconnected && _open is not null && !_inBackground && !_moreNewer && _jumpTo is null && _stickToEnd)
                {
                    Engine.GetMessages(_open.Id);
                }
                if (_detailsFor is not null && _communityInfoFor is null && !_detailsBuiltComplete)
                {
                    Engine.GetChatDetails(_detailsFor);
                }
                // Pictures asked for before the connection got no answer.
                foreach (ChatItem chat in Chats.Take(40).Where(chat => chat.AvatarPath.Length == 0))
                {
                    Engine.GetAvatar(chat.Id);
                }
                // The sticker panel's list, and its first files fetched,
                // once connected (offline nothing could download).
                PreloadStickers();
                RetryTiles();
                CheckDueScheduledMessages();
                RetryAutoTranscribe();
                break;
            case "disconnected":
                _engineConnected = false;
                _engineDisconnected = true;
                LinkingStarts();
                LinkOnline(false);
                UpdateTrayStatus();
                ConnectionText.Text = _settings.DndMode ? Strings.T("Do Not Disturb") : Strings.T("Reconnecting…");
                ConnectionText.Visibility = Visibility.Visible;
                break;
            case "logged_out":
                _engineConnected = false;
                _engineDisconnected = false;
                LinkOnline(false);
                StopWarmUp();
                ResetSyncProgress();
                ClearAllTyping();
                StopVoice();
                StopNote();
                StopStickerSound();
                StopSoundPreview();
                ClosePip(stop: true);
                CloseViewer();
                DropMediaWindow();
                _pdfReader?.Close();
                ClosePictureView();
                CloseAgenda();
                DropRecordings();
                CloseChat();
                DropKeptChats();
                ClearDetailsCache();
                ClearStripCache();
                ReleasePictures();
                GifPlayer.ForgetAsked();
                MessageItem.ClearVerifiedFileCache();
                ClearAutoTranscribeOnLogout();
                _transcribing.Clear();
                _transcribeWaitingMedia.Clear();
                _transcribeWaitingWav.Clear();
                VoiceTranscriber.StopWorker();
                VoiceTranscriber.ClearCache();
                ClearRemindersOnLogout();
                ClearWordsOnLogout();
                ClearScheduledOnLogout();
                ClearSentPlacesOnLogout();
                ClearAutoBackupOnLogout();
                ClearPendingLinksOnLogout();
                _sendFilesWaiting = null;
                ClearThreadOnLogout();
                ClearDndAndPinsOnLogout();
                DropLock();
                UpdateLockMenu();
                UnlockApp(forLogout: true);
                UpdateTrayStatus();
                StartLinking();
                break;
            case "failed":
                StopWarmUp();
                ResetSyncProgress();
                ShowLoading(Strings.Said(detail), busy: false);
                break;
        }
    }

    private void Show(FrameworkElement view)
    {
        bool loading = view == LoadingView;
        LoadingView.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        LoadingLogout.Visibility = LoadingView.Visibility;
        if (!loading)
        {
            LoadingBar.IsIndeterminate = false;
        }
        PairingView.Visibility = view == PairingView ? Visibility.Visible : Visibility.Collapsed;
        // The chat view lives in the sidebar's content: showing it shows the sidebar.
        _nav.Visibility = view == ChatView ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The start screen: while busy only the moving bar, as
    /// WhatsApp's; with something wrong, what it is.</summary>
    private void ShowLoading(string text, bool busy)
    {
        LoadingText.Text = text;
        LoadingText.Visibility = busy || text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        LoadingBar.IsIndeterminate = busy;
        LoadingBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Show(LoadingView);
    }

    /// The open chat's name or verified badge can change when contacts or business info arrive.
    private void ShowOpenTitle()
    {
        if (_open is not null)
        {
            ChatTitle.Text = HeaderName(_open);
            if (_headerVerified is not null)
            {
                _headerVerified.Visibility = _open.Verified ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void OnMessage(JsonElement json)
    {
        string chatId = json.GetProperty("chat").GetString() ?? "";
        bool fromMe = json.GetProperty("from_me").GetBoolean();
        if (!fromMe && chatId.Length > 0)
        {
            // Their message came: clear only this sender's typing state (leaving
            // anyone else typing in the same group intact).
            bool isGroup = chatId.EndsWith("@g.us", StringComparison.Ordinal);
            string senderId = json.GetProperty("sender").GetString() ?? "";
            ClearTyper(chatId, isGroup && senderId.Length > 0 ? senderId : chatId, arrived: true);
            AutoTranscribeArrived(chatId, json);
        }
        if (_open is null || chatId != _open.Id)
        {
            KeptChatMessage(chatId, json);
            return;
        }
        // An open thread it joins shows it, or that it was sent.
        ThreadHears(json);
        MessageItem message = MessageItem.From(json, _open.IsGroup, lazy: true);
        int known = -1;
        int knownChild = -1;
        for (int index = Messages.Count - 1; index >= 0; index--)
        {
            MessageItem row = Messages[index];
            if (row.Id == message.Id)
            {
                known = index;
                break;
            }
            if (row.IsAlbum)
            {
                for (int c = 1; c < row.AlbumItems.Count; c++)
                {
                    if (row.AlbumItems[c].Id == message.Id)
                    {
                        known = index;
                        knownChild = c;
                        break;
                    }
                }
                if (known >= 0)
                {
                    break;
                }
            }
        }
        if (known >= 0)
        {
            if (knownChild >= 0)
            {
                MessageItem album = Messages[known];
                MessageItem child = album.AlbumItems[knownChild];
                if (child.IsWaiting && !message.IsWaiting)
                {
                    List<MessageItem> updated = album.AlbumItems.ToList();
                    updated[knownChild] = message;
                    album.SetAlbum(updated);
                }
                else if (child.Pending && !message.Pending && !child.Refresh(json))
                {
                    List<MessageItem> updated = album.AlbumItems.ToList();
                    updated[knownChild] = message;
                    album.SetAlbum(updated);
                }
                return;
            }
            // A "waiting for this message" placeholder, and now the message:
            // it takes its place.
            if (Messages[known].IsWaiting && !message.IsWaiting)
            {
                message.ShowSender = Messages[known].ShowSender;
                Messages[known] = message;
            }
            else if (Messages[known].Pending && !message.Pending)
            {
                if (!Messages[known].Refresh(json))
                {
                    message.ShowSender = Messages[known].ShowSender;
                    Messages[known] = message;
                }
            }
            else if (Messages[known].Kind == "call" && message.Kind == "call" && Messages[known].CallDiffers(message))
            {
                message.ShowSender = Messages[known].ShowSender;
                Messages[known] = message;
                UpdateDays();
            }
            return;
        }
        // What it answers counts it.
        ThreadReplyArrived(message);
        if (_moreNewer && message.FromMe)
        {
            // Ours (a photo, a voice message) sent from an older stretch:
            // back to the end, where it is.
            GoToLatest();
        }
        else if (_moreNewer)
        {
            // The chat shows an older stretch: the new one waits below, and
            // the button down to it counts it.
            _newBelow++;
            TrackUnreadMention(message);
            UpdateDownButton();
        }
        else
        {
            SlideRows(() =>
            {
                TakeTypingRoom();
                if (Messages.Count > 0 && Messages[^1] is MessageItem last
                    && CanJoinAlbum(last, last.IsAlbum ? last.AlbumItems[^1] : last, message))
                {
                    last.AppendToAlbum(message);
                    MessageNear(message);
                }
                else
                {
                    Messages.Add(message);
                }
            });
            // At the end as the list stands, too: the flag kept for it could
            // say otherwise while the reader sat at the end all along.
            bool atEnd = _messageScroll is ScrollViewer here && AtEnd(here);
            if (message.FromMe || ((_stickToEnd || atEnd) && !_thumbHeld))
            {
                // Ours, or the reader is at the end: it shows, as WhatsApp's.
                ScrollToEnd();
                FollowNewest();
            }
            else
            {
                // Reading further up: it waits below, counted on the button.
                _newBelow++;
                TrackUnreadMention(message);
                UpdateDownButton();
            }
        }
        if (!message.FromMe && OnScreen(_open.Id))
        {
            // It is in front of the user, so it is not unread.
            Engine.MarkRead(_open.Id);
        }
    }

    private void ChatList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingChats || _selectingChats || ChatList.SelectedItem is not ChatItem chat || chat == _open)
        {
            return;
        }
        OpenConversation(chat);
    }

    private void OpenConversation(ChatItem chat)
    {
        HideMessageInfo();
        HideDetails();
        DropStickerCard();
        // From a notification, say: the chat is what is to be seen.
        CloseViewer();
        _pdfReader?.Close();
        CloseMediaWindow();
        // The chat being left stays in memory, to come back to at once.
        KeepChat();
        bool another = _open != chat;
        if (another)
        {
            CancelMediaTray();
            // Another chat's thread doesn't stay beside this one.
            HideThreadPane();
            HoldRecording();
            StopOurTyping();
            // What was typed stays with the chat being left, as its draft.
            LeaveDraft();
            // Another chat: its own message, its own people to mention.
            _composeMentions.Clear();
            HideEmojiSuggestions();
        }
        _open = chat;
        // Opened from Unread, it stays there while it is read, as in WhatsApp.
        _keptInUnread = _filter == "unread" ? chat : null;
        Notifier.Remove(chat.Id);
        // A community's announcements are read-only for those not running it.
        ComposerArea.Visibility = ComposerVisibilityFor(chat);
        CancelReply(atOnce: true);
        // Its own draft back in the box (or an empty box).
        if (another)
        {
            TakeDraft(chat);
            // The preview of a link written in the chat left goes with it,
            // before this one's messages take their place.
            if (_previewAsked is not null && FirstLink(Composer.Text) != _previewAsked)
            {
                HideLinkCard(atOnce: true);
            }
        }
        ChatTitle.Text = HeaderName(chat);
        UpdateHeader(chat);
        EndSelect();
        HideMediaPane(backToInfo: false);
        _infoLeft = null;
        StopAutoScroll();
        UpdateVoiceMiniBar();
        StopNote();
        StopStickerSound();
        HoldRows();
        Messages.Clear();
        TrimSoon();
        HideReactBar();
        HideFind();
        _pinnedId = "";
        _pinnedBar.Visibility = Visibility.Collapsed;
        _jumpTo = null;
        _jumpGeneration++;
        // Hidden until it sits at its newest message (MainWindow.StickToEnd.cs).
        _messagesCame = false;
        HideUntilAtEnd();
        _moreNewer = false;
        _loadingNewer = false;
        _newBelow = 0;
        ClearUnreadMentions();
        ResetReader();
        // The rows of the chat left, still on screen, don't move for it.
        UpdateTypingBarForOpenChat(animate: false);
        SetScrollMode(keepLast: true);
        UpdateDownButton();
        _phoneAskedBefore = "";
        _phoneHasNone = false;
        PhoneAnswered();
        _loadingOlder = false;
        _moreOlder = false;
        EmptyText.Visibility = Visibility.Collapsed;
        ConversationView.Visibility = Visibility.Visible;
        ApplyNarrowLayout();
        if (another)
        {
            _unreadOnOpen = chat.Unread;
            TakeRecording();
        }
        // Opened lately with no new unread messages: shown as it was left, at once;
        // when there are unread messages, wait for the fresh messages so we open
        // straight at the top of the unread chain without jumping from the bottom.
        bool here = false;
        if (_unreadOnOpen == 0 && TakeKeptChat(chat.Id) is KeptChat kept)
        {
            foreach (MessageItem message in kept.Messages)
            {
                Messages.Add(message);
            }
            _moreOlder = kept.MoreOlder;
            SyncPlayingVoiceItem();
            here = true;
        }
        if (here || ShownMessages.Count == 0)
        {
            // Nothing to wait for, or no chat before it to keep in sight.
            ShowRows();
        }
        if (here)
        {
            ScrollToEnd();
        }
        ApplyCommunityChat(chat);
        UpdateScheduledBanner();
        MarkCommunityRows();
        _firstPageLimit = _unreadOnOpen > 0
            ? Math.Clamp(_unreadOnOpen + 30, Engine.FirstPage, 400)
            : Engine.FirstPage;
        Engine.GetMessages(chat.Id, _firstPageLimit);
        Engine.GetPinnedMessage(chat.Id);
        // Read here, on the phone, and for whoever wrote (blue ticks); engine
        // short-circuits immediately when SQLite already has unread == 0.
        Engine.MarkRead(chat.Id);
        Composer.Focus(FocusState.Programmatic);
        ScheduleComposerFocusRestore();
        // Last: the header and the bars around the list have their size.
        SettleNow();
    }

    /// <summary>How many messages the current chat's initial GetMessages asked for.</summary>
    private int _firstPageLimit = Engine.FirstPage;

    /// <summary>How many of the open chat's messages weren't read when it
    /// opened, until the divider shows over the first of them.</summary>
    private int _unreadOnOpen;

    /// <summary>"3 unread messages" over the first one not read, as WhatsApp
    /// shows it on opening a chat: counted back over others' messages.
    /// Returns the first unread message when found so the list can scroll to it.</summary>
    private MessageItem? MarkFirstUnread(bool startTimer = true)
    {
        if (_unreadOnOpen <= 0)
        {
            return null;
        }
        int left = _unreadOnOpen;
        MessageItem? first = null;
        var foundMentions = new List<MessageItem>();
        for (int index = Messages.Count - 1; index >= 0 && left > 0; index--)
        {
            if (!Messages[index].FromMe && !Messages[index].IsSystem)
            {
                first = Messages[index];
                if (MentionsMe(first))
                {
                    foundMentions.Add(first);
                }
                int count = first.IsAlbum ? Math.Max(1, first.AlbumItems.Count) : 1;
                left -= count;
            }
        }
        for (int i = foundMentions.Count - 1; i >= 0; i--)
        {
            TrackUnreadMention(foundMentions[i]);
        }
        foreach (MessageItem message in Messages)
        {
            message.UnreadAbove = "";
        }
        if (first is not null)
        {
            first.UnreadFading = false;
            first.UnreadAbove = _unreadOnOpen == 1 ? Strings.T("1 unread message") : Strings.F($"{_unreadOnOpen} unread messages");
            if (startTimer)
            {
                _unreadSeen = 0;
                _unreadTimer ??= NewUnreadTimer();
                _unreadTimer.Start();
            }
        }
        _unreadOnOpen = 0;
        UpdateMentionButton();
        return first;
    }

    /// <summary>Seconds the unread pill has been in sight (WinZap the window
    /// in use); it goes once it has been seen this long.</summary>
    private int _unreadSeen;
    private const int UnreadShownFor = 5;
    private DispatcherTimer? _unreadTimer;

    private DispatcherTimer NewUnreadTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            // Counted only while it can be seen: not with WinZap behind
            // other windows or in the tray.
            if (_windowActive && AppWindow.IsVisible && ++_unreadSeen >= UnreadShownFor)
            {
                FadeUnreadPill();
            }
        };
        return timer;
    }

    /// <summary>The unread pill goes (seen long enough, or a message sent).</summary>
    private void FadeUnreadPill()
    {
        _unreadTimer?.Stop();
        List<MessageItem> marked = Messages.Where(message => message.UnreadAbove.Length > 0).ToList();
        foreach (MessageItem message in marked)
        {
            message.UnreadFading = true;
        }
        // One scrolled out of sight has no pill to fade: it simply goes.
        var after = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        after.Tick += (_, _) =>
        {
            after.Stop();
            foreach (MessageItem message in marked)
            {
                message.UnreadAbove = "";
            }
        };
        after.Start();
    }

    private void CloseChat()
    {
        KeepChat();
        HoldRecording();
        CancelMediaTray();
        LeaveDraft();
        StopOurTyping();
        LeaveChatFocus();
        EndSelect();
        HideMessageInfo();
        HideDetails();
        HideThreadPane();
        HideMediaPane(backToInfo: false);
        DropStickerCard();
        // What plays in it, or was to once it came, goes with it.
        StopNote();
        StopStickerSound();
        _infoLeft = null;
        _open = null;
        UpdateScheduledBanner();
        UpdateTypingBarForOpenChat(animate: false);
        ClearUnreadMentions();
        CancelReply(atOnce: true);
        GifPlayer.LetGo();
        Messages.Clear();
        ShowRows();
        TrimSoon();
        ConversationView.Visibility = Visibility.Collapsed;
        EmptyText.Visibility = Visibility.Visible;
        HideDescriptionBanner();
        MarkCommunityRows();
        ApplyNarrowLayout();
    }

    /// <summary>Chat navigation and quick-action keyboard shortcuts:
    /// Ctrl+N (new chat), Ctrl+Tab / Ctrl+Shift+Tab (next / previous chat),
    /// Ctrl+Shift+U (toggle unread), Ctrl+Shift+P (toggle pin), Ctrl+Shift+Enter (schedule message).</summary>
    private void AddChatKeys()
    {
        void Bind(VirtualKey key, VirtualKeyModifiers modifiers, Action run)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
                // Not while a photo, a PDF, a sticker's card or the Media window covers the chat.
                if (_locked || _viewer.Visibility == Visibility.Visible || PdfOpen || _stickerFor is not null || MediaWindowOpen)
                {
                    return;
                }
                args.Handled = true;
                run();
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }

        Bind(VirtualKey.K, VirtualKeyModifiers.Control, () => _ = ShowQuickSwitcherAsync());
        Bind(VirtualKey.N, VirtualKeyModifiers.Control, () =>
        {
            if (ChatView.Visibility == Visibility.Visible)
            {
                ShowNewChat(NewChatButton);
            }
        });
        Bind(VirtualKey.Tab, VirtualKeyModifiers.Control, () => StepChat(+1));
        Bind(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => StepChat(-1));
        for (int nth = 0; nth < 9; nth++)
        {
            int at = nth;
            Bind(VirtualKey.Number1 + at, VirtualKeyModifiers.Control, () => OpenNthChat(at));
            Bind(VirtualKey.NumberPad1 + at, VirtualKeyModifiers.Control, () => OpenNthChat(at));
        }
        Bind(VirtualKey.U, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (_open is { } chat)
            {
                MarkChatRead(chat, chat.IsNew);
            }
        });
        Bind(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (_open is { } chat)
            {
                TogglePinChat(chat);
            }
        });
        Bind(VirtualKey.Enter, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (_open is { } chat)
            {
                _ = ShowScheduleMessageDialogAsync(chat);
            }
        });
    }

    /// <summary>One of the first chats, counted as the list has them on
    /// screen; from another section, as it had them last.</summary>
    private void OpenNthChat(int nth)
    {
        if (ChatView.Visibility == Visibility.Visible && nth < Chats.Count && SearchQuery.Length == 0)
        {
            OpenChatById(Chats[nth].Id, Chats[nth].Name);
        }
    }

    private void StepChat(int delta)
    {
        if (ChatView.Visibility != Visibility.Visible || Chats.Count == 0)
        {
            return;
        }
        int current = _open is null ? -1 : Chats.IndexOf(_open);
        int next = current < 0
            ? (delta > 0 ? 0 : Chats.Count - 1)
            : (current + delta + Chats.Count) % Chats.Count;
        ChatItem target = Chats[next];
        ChatList.SelectedItem = target;
        ChatList.ScrollIntoView(target);
        if (_open != target)
        {
            OpenConversation(target);
        }
    }

    /// <summary>The bubble a media event is about, if it is on screen.</summary>
    private MessageItem? FindMessage(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        string id = json.GetProperty("id").GetString() ?? "";
        return AllChatMessages().FirstOrDefault(message => message.Chat == chat && message.Id == id);
    }

    /// <summary>Row index in Messages for a message or an album containing it.</summary>
    private int IndexOfMessageOrAlbum(MessageItem target)
    {
        int direct = Messages.IndexOf(target);
        if (direct >= 0)
        {
            return direct;
        }
        for (int i = 0; i < Messages.Count; i++)
        {
            if (Messages[i].IsAlbum && Messages[i].AlbumItems.Contains(target))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>A bubble is about to show: a photo or sticker asks for its
    /// picture then, not before, so a long chat does not download them all.</summary>
    private void MessageList_ContainerContentChanging(
        ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            // Its row goes to another message: the bar goes with the pointer.
            if (args.Item is MessageItem leaving && ReferenceEquals(leaving, _hovered))
            {
                SetHovered(null);
            }
            // A playing note's row goes to another message: it stops.
            if (args.Item is MessageItem gone && ReferenceEquals(gone, _noteFor))
            {
                StopNote();
            }
            // So does a sticker's sound.
            if (args.Item is MessageItem silenced && ReferenceEquals(silenced, _soundFor))
            {
                StopStickerSound();
            }
            return;
        }
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        TranslateOnce(args.ItemContainer);
        if (args.Item is not MessageItem message)
        {
            return;
        }
        if (args.ItemContainer is ListViewItem container)
        {
            WireReactionHover(container);
        }
        // Rows are made beyond the screen (MainWindow.StickToEnd.cs):
        // only those near it decode their pictures and fetch their files,
        // and not synchronously while scrubbing the scrollbar thumb.
        if (!_thumbHeld && IsNearScreen(args.ItemIndex))
        {
            MessageNear(message);
        }
        ScrollWatch.Row(began);
    }

    /// <summary>A message on screen or about to be: its picture, preview or
    /// video frame, and what auto-download brings.</summary>
    private void MessageNear(MessageItem message, bool albumChild = false)
    {
        message.LoadVisuals();
        KeepPicture(message);
        // A PDF that is here: its first page drawn sharp on its card.
        if (message.Kind == "document")
        {
            DrawDocPreview(message);
        }
        if (!albumChild && message.IsAlbum)
        {
            for (int i = 1; i < Math.Min(message.AlbumItems.Count, 4); i++)
            {
                MessageItem child = message.AlbumItems[i];
                if (!ReferenceEquals(child, message))
                {
                    MessageNear(child, albumChild: true);
                }
            }
        }
        // A video not auto-downloaded comes when played: until then its
        // preview, from the server when the message came without one.
        if (message.IsVideo && !AutoDownloads(message))
        {
            if (!message.HasPreview && message.MediaPath.Length == 0 && !message.ThumbRequested)
            {
                message.ThumbRequested = true;
                Engine.GetThumb(message.Chat, message.Id);
            }
            return;
        }
        // A sound sticker's sound comes with it (a few kilobytes), so its
        // speaker plays at once when clicked.
        if (message.IsSoundSticker && !message.SoundRequested && message.SoundPath.Length == 0 && AutoDownloads(message))
        {
            message.SoundRequested = true;
            Engine.GetStickerSound(message.Chat, message.Id);
        }
        bool transcribe = WantsTranscript(message);
        if (!transcribe && (message.MediaRequested || message.MediaPath.Length > 0 || !AutoDownloads(message)))
        {
            return;
        }
        // Settings > Chats > Download by themselves says what comes by itself;
        // it comes once the list has settled, not while flicking past.
        DownloadSoon(message);
    }

    private readonly List<MessageItem> _downloadSoon = [];
    private DispatcherTimer? _downloadTimer;

    /// <summary>Downloads wait until the chat stays put for a moment: a
    /// message scrolled or jumped past before then isn't fetched at all.</summary>
    private void DownloadSoon(MessageItem message)
    {
        if (!_downloadSoon.Contains(message))
        {
            _downloadSoon.Add(message);
        }
        if (_downloadTimer is null)
        {
            _downloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _downloadTimer.Tick += (_, _) =>
            {
                _downloadTimer.Stop();
                foreach (MessageItem waiting in _downloadSoon)
                {
                    if (!IsNearScreen(IndexOfMessageOrAlbum(waiting)))
                    {
                        continue;
                    }
                    if (WantsTranscript(waiting))
                    {
                        // Its file comes with it.
                        AutoTranscribe(waiting.Chat, waiting.Id);
                    }
                    if (waiting.MediaRequested || waiting.MediaPath.Length > 0)
                    {
                        continue;
                    }
                    waiting.MediaRequested = true;
                    waiting.IsDownloading = true;
                    Engine.GetMedia(waiting.Chat, waiting.Id, auto: true);
                }
                _downloadSoon.Clear();
            };
        }
        _downloadTimer.Stop();
        _downloadTimer.Start();
    }

    private void Send_Click(object sender, RoutedEventArgs e) => SendComposer();

    private void SendComposer()
    {
        // A new line in the box is "\r": WhatsApp's is "\n".
        string text = Composer.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (_open is null || text.Length == 0 || _locked)
        {
            return;
        }
        // Answering, the unread ones were read: the pill goes, as WhatsApp's.
        FadeUnreadPill();
        // Editing: the new words go as the message's edit, not a new one.
        if (_editing is MessageItem editing)
        {
            if (text != editing.EditableText.Replace("\r\n", "\n").Trim())
            {
                (string edited, List<string> editedMentions) = WithMentions(text);
                Engine.EditMessage(editing.Chat, editing.Id, edited, editedMentions);
            }
            CancelReply();
            return;
        }
        // The bubble appears immediately as pending (clock icon), then flips
        // to its tick once WhatsApp accepts the message.
        // A private reply quotes a message from the group it was in.
        StopOurTyping();
        // Sent from an older stretch of the chat: back to its end, where it goes.
        GoToLatest();
        // "@Name"s picked from the list go as WhatsApp's mentions.
        (text, List<string> mentions) = WithMentions(text);
        Engine.SendText(_open.Id, text, _replyTo?.Id, _replyTo is not null && _replyTo.Chat != _open.Id ? _replyTo.Chat : null, mentions,
            TakeLinkPreview(text));
        Composer.Text = "";
        DropDraft(_open.Id);
        CancelReply();
        ScheduleComposerFocusRestore();
    }

    /// <summary>Right-click (or the menu key, or Shift+F10) on a message.</summary>
    private void MessageList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (args.OriginalSource is not FrameworkElement target)
        {
            return;
        }
        args.Handled = true;
        Point? at = args.TryGetPosition(target, out var point) ? point : null;
        // On the bubble itself: the message's menu. Beside it, on the empty
        // part of its row or below the messages: the chat's.
        if (target.DataContext is MessageItem message && BubblePart(target) is not null)
        {
            ShowMessageMenu(message, target, at);
        }
        else
        {
            ShowChatMenu(target, at);
        }
    }

    /// <summary>A menu opened over a popup (the emoji panel, a dialog): the
    /// in-app acrylic every other menu has (App.xaml) blurs the window's own
    /// content, not the popup it sits over, so this one is solid, in the
    /// colour that acrylic stands in with.</summary>
    private static MenuFlyout OverPopup(MenuFlyout menu)
    {
        var surface = new Style(typeof(MenuFlyoutPresenter));
        if (Res<Style>("DefaultMenuFlyoutPresenterStyle") is Style baseStyle)
        {
            surface.BasedOn = baseStyle;
        }
        surface.Setters.Add(new Setter(Control.BackgroundProperty, Res<Brush>("SolidBackgroundFillColorQuarternaryBrush")));
        menu.MenuFlyoutPresenterStyle = surface;
        return menu;
    }

    private ScrollViewer? _messageScroll;
    private bool _loadingOlder;
    private bool _moreOlder;

    /// <summary>Scrolling near the top of a chat loads the messages before.</summary>
    private void WatchMessageScroll()
    {
        if (_messageScroll is not null)
        {
            return;
        }
        _messageScroll = Descendant<ScrollViewer>(MessageList);
        if (_messageScroll is null)
        {
            return;
        }
        _messageScroll.ViewChanged += (_, args) =>
        {
            RowsMoved();
            // A finger or touchpad moving the chat puts a message's menu away.
            if (_manipulating)
            {
                CloseHeldFlyout();
            }
            // Scrolling the chat puts message info away, as WhatsApp's.
            if (_infoFor is not null && Math.Abs(_messageScroll.VerticalOffset - _infoOpenedAt) > 24)
            {
                HideMessageInfo();
            }
            ReaderViewChanged(_messageScroll, args.IsIntermediate);
            UpdateDownButton();
        };
        WatchReader(_messageScroll);
        FollowPointer();
        // A chat already in the list before its scroller was found (the
        // first one opened): to its end now.
        ExtentChanged();
    }

    private void LoadOlder()
    {
        // Not while a jump settles: older messages put in above would move
        // the message it just went to.
        if (_open is null || _loadingOlder || Messages.Count == 0 || _jumpTo is not null
            || DateTime.UtcNow < _jumpSettleUntil)
        {
            return;
        }
        if (!_moreOlder)
        {
            // Nothing older here: the phone may have more. A short chat is
            // always near its start: the wait shows only once scrolled to it.
            AskPhoneForOlder(quiet: _stickToEnd || _messageScroll?.VerticalOffset > 200);
            return;
        }
        _loadingOlder = true;
        Engine.GetOlder(_open.Id, OldestShownId());
    }

    /// <summary>The oldest message on screen (not the encryption note over it).</summary>
    private string OldestShownId() => Messages.FirstOrDefault(message => !message.IsEncryptionNotice)?.Id ?? "";

    /// <summary>WhatsApp's encryption note first in <paramref name="messages"/>
    /// (the one shown already, if any, so the list keeps it), dated as the
    /// first message: the day over them both, as WhatsApp's.</summary>
    private void WithEncryptionNotice(List<MessageItem> messages, Dictionary<string, MessageItem>? shown = null)
    {
        messages.RemoveAll(message => message.IsEncryptionNotice);
        if (_open is null || messages.Count == 0)
        {
            return;
        }
        long ts = messages[0].Ts;
        string id = "e2e-" + _open.Id;
        MessageItem notice = shown is not null && shown.TryGetValue(id, out MessageItem? kept) && kept.Ts == ts
            ? kept
            : MessageItem.EncryptionNotice(_open.Id, ts);
        messages.Insert(0, notice);
    }

    /// <summary>The note first while the chat's start is shown, else gone.</summary>
    private void PlaceEncryptionNotice()
    {
        bool hasNotice = Messages.Count > 0 && Messages[0].IsEncryptionNotice;
        if (_moreOlder && !hasNotice)
        {
            return;
        }
        var shown = Messages.Where(message => message.IsEncryptionNotice).ToDictionary(message => message.Id);
        var wanted = Messages.Where(message => !message.IsEncryptionNotice).ToList();
        if (!_moreOlder)
        {
            WithEncryptionNotice(wanted, shown);
        }
        Reconcile(Messages, wanted);
    }

    /// <summary>The oldest message the phone was last asked about, so it is
    /// asked once per step back.</summary>
    private string _phoneAskedBefore = "";
    private DispatcherTimer? _phoneTimeout;
    /// <summary>The phone was asked without being looked for (a short chat):
    /// no banner while it is, and nothing said if it has nothing older.</summary>
    private bool _phoneAskQuiet;
    /// <summary>The phone was asked and hasn't answered.</summary>
    private bool _phoneWaiting;
    /// <summary>The chat's very start is here: the phone has nothing older,
    /// and isn't asked.</summary>
    private bool _phoneHasNone;

    private void AskPhoneForOlder() => AskPhoneForOlder(quiet: false);

    private void AskPhoneForOlder(bool quiet)
    {
        string oldest = OldestShownId();
        if (_open is null || oldest.Length == 0 || _phoneHasNone)
        {
            return;
        }
        if (_phoneAskedBefore == oldest)
        {
            // Asked without a word before, and scrolled up to by now.
            if (!quiet && _phoneAskQuiet && _phoneWaiting)
            {
                _phoneAskQuiet = false;
                ShowPhoneWait();
            }
            return;
        }
        _phoneAskedBefore = oldest;
        _phoneAskQuiet = quiet;
        Engine.FetchHistory(_open.Id);
    }

    /// <summary>"history_requested" and "history_arrived".</summary>
    private void PhoneHistoryEvent(string type, JsonElement json)
    {
        if (_open is null)
        {
            return;
        }
        if (type == "history_requested")
        {
            if (json.GetProperty("chat").GetString() != _open.Id)
            {
                return;
            }
            _phoneWaiting = json.GetProperty("asked").GetBoolean();
            if (!_phoneWaiting)
            {
                // The phone can't be asked (offline, nothing to start from):
                // a message looked for isn't here.
                if (_jumpTo is not null)
                {
                    _jumpTo = null;
                    _historyBanner.Visibility = Visibility.Collapsed;
                    NotHere();
                }
                return;
            }
            if (_phoneAskQuiet && _jumpTo is null)
            {
                return;
            }
            ShowPhoneWait();
            return;
        }
        bool answered = json.TryGetProperty("asked", out JsonElement asked) && asked.GetString() == _open.Id;
        if (answered)
        {
            _phoneHasNone = json.GetProperty("start").GetBoolean();
        }
        if (!json.GetProperty("chats").EnumerateArray().Any(chat => chat.GetString() == _open.Id))
        {
            if (answered)
            {
                // The phone has nothing older than what is here.
                PhoneAnswered();
                if (_jumpTo is not null)
                {
                    _jumpTo = null;
                    NotHere();
                }
            }
            return;
        }
        PhoneAnswered();
        _moreOlder = true;
        _loadingOlder = false;
        // Older ones are coming: the note goes back over them when they are in.
        PlaceEncryptionNotice();
        if (_jumpTo is not null)
        {
            // Looking for a message: everything again, with the new ones.
            _historyBanner.Text = Strings.T("Looking for the message on your phone…");
            _historyBanner.Visibility = Visibility.Visible;
            Engine.GetAround(_open.Id, _jumpTo);
            return;
        }
        if (Messages.Count == 0)
        {
            Engine.GetMessages(_open.Id);
        }
        else
        {
            LoadOlder();
        }
    }

    /// <summary>Says that the phone is waited for, for as long as it may take
    /// (it answers in seconds when it is online).</summary>
    private void ShowPhoneWait()
    {
        _historyBanner.Text = Strings.T("Loading older messages from your phone…");
        _historyBanner.Visibility = Visibility.Visible;
        _phoneTimeout ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _phoneTimeout.Tick -= PhoneTimedOut;
        _phoneTimeout.Tick += PhoneTimedOut;
        _phoneTimeout.Stop();
        _phoneTimeout.Start();
    }

    /// <summary>Not waiting for the phone (any more).</summary>
    private void PhoneAnswered()
    {
        _phoneWaiting = false;
        _phoneTimeout?.Stop();
        _historyBanner.Visibility = Visibility.Collapsed;
    }

    private void PhoneTimedOut(object? sender, object args)
    {
        _phoneWaiting = false;
        _phoneTimeout?.Stop();
        if (_jumpTo is not null)
        {
            _jumpTo = null;
            NotHere();
        }
        _historyBanner.Text = Strings.T("Your phone didn't send older messages. It needs to be online; scroll up to try again.");
        _phoneAskedBefore = "";
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(6000);
            _historyBanner.Visibility = Visibility.Collapsed;
        });
    }

    /// <summary>The "older" event: earlier messages go on top, and what is
    /// on screen stays where it is.</summary>
    private void OlderArrived(JsonElement json)
    {
        if (_open is null || json.GetProperty("chat").GetString() != _open.Id)
        {
            return;
        }
        _loadingOlder = false;
        _moreOlder = json.GetProperty("more").GetBoolean();
        var existing = new HashSet<string>(AllChatMessages().Select(message => message.Id));
        var older = json.GetProperty("messages").EnumerateArray()
            .Select(message => MessageItem.From(message, _open.IsGroup, lazy: true))
            .Where(message => existing.Add(message.Id))
            .ToList();
        if (older.Count == 0)
        {
            PlaceEncryptionNotice();
            return;
        }
        older = GroupPhotoAlbums(older);

        // Remember the exact pixel position of the top visible message (and any
        // in-flight smooth wheel momentum) so prepending older history stays
        // pixel-locked and never skips dates.
        MessageItem? anchorItem = null;
        double? anchorTop = null;
        if (MessageList.ItemsPanelRoot is ItemsStackPanel panel && panel.FirstVisibleIndex >= 0)
        {
            int start = Math.Clamp(panel.FirstVisibleIndex, 0, Messages.Count - 1);
            int end = Math.Min(Messages.Count - 1, start + 6);
            for (int i = start; i <= end; i++)
            {
                if (!Messages[i].IsEncryptionNotice
                    && MessageList.ContainerFromItem(Messages[i]) is ListViewItem row
                    && TopOf(row) is double top)
                {
                    anchorItem = Messages[i];
                    anchorTop = top;
                    break;
                }
            }
        }
        double wheelRemaining = _wheelAnimating && _messageScroll is not null
            ? _wheelTarget - _messageScroll.VerticalOffset
            : 0;

        // Over the note, if it shows: it goes back first once they are in.
        int at = Messages.Count > 0 && Messages[0].IsEncryptionNotice ? 1 : 0;
        for (int index = 0; index < older.Count; index++)
        {
            Messages.Insert(at + index, older[index]);
        }
        PlaceEncryptionNotice();
        // Apply day pills and sender runs before layout so row heights don't
        // shift a frame later after the viewport has already anchored.
        UpdateDays();
        MessageList.UpdateLayout();

        if (_messageScroll is ScrollViewer scroll)
        {
            double anchoredOffset = scroll.VerticalOffset;
            if (anchorItem is not null && anchorTop is double beforeTop
                && MessageList.ContainerFromItem(anchorItem) is ListViewItem afterRow
                && TopOf(afterRow) is double afterTop)
            {
                double drift = afterTop - beforeTop;
                if (Math.Abs(drift) > 0.5)
                {
                    anchoredOffset = Math.Clamp(anchoredOffset + drift, 0, scroll.ScrollableHeight);
                    scroll.ChangeView(null, anchoredOffset, null, true);
                }
            }
            if (_wheelAnimating)
            {
                // The wheel's glide goes on as far past the rows it was
                // over, now lower down.
                _wheelCurrent = anchoredOffset;
                _wheelTarget = Math.Clamp(anchoredOffset + wheelRemaining, 0, scroll.ScrollableHeight);
            }
        }
    }

    /// <summary>Makes <paramref name="list"/> hold <paramref name="target"/>,
    /// in its order, by inserting, moving and removing only what differs.</summary>
    private static void Reconcile<T>(System.Collections.ObjectModel.ObservableCollection<T> list, IReadOnlyList<T> target) where T : class
    {
        var wanted = new HashSet<T>(target, ReferenceEqualityComparer.Instance);
        // What isn't wanted any more goes first.
        for (int index = list.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(list[index]))
            {
                list.RemoveAt(index);
            }
        }
        var present = new HashSet<T>(list, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < target.Count; index++)
        {
            T item = target[index];
            if (index < list.Count && ReferenceEquals(list[index], item))
            {
                continue;
            }
            if (present.Contains(item))
            {
                int from = list.IndexOf(item);
                list.Move(from, index);
            }
            else
            {
                list.Insert(index, item);
                present.Add(item);
            }
        }
    }

    private bool _daysPending;

    /// <summary>A day label over each message that starts a new day.</summary>
    private void UpdateDays()
    {
        _daysPending = false;
        DateTime previous = DateTime.MinValue;
        MessageItem? before = null;
        foreach (MessageItem message in Messages)
        {
            DateTime day = DateTimeOffset.FromUnixTimeSeconds(message.Ts).LocalDateTime.Date;
            bool newDay = message.Ts > 0 && day != previous;
            message.Day = newDay ? Format.DayLabel(message.Ts) : "";
            if (message.Ts > 0)
            {
                previous = day;
            }
            // A run: one person's messages in a row, the same day.
            message.FirstInRun = newDay || before is null || before.FromMe != message.FromMe
                || before.SenderId != message.SenderId || before.IsSystem || message.IsSystem;
            if (before is not null)
            {
                before.LastInRun = message.FirstInRun;
            }
            before = message;
            if (message.FirstInRun && message.ShowSender && !message.FromMe && message.SenderId.Length > 0)
            {
                ShowSenderAvatar(message);
            }
            // A voice message shows who recorded it, as WhatsApp does.
            if (message.IsVoice && message.VoiceName.Length == 0)
            {
                if (message.FromMe)
                {
                    message.VoiceId = _me;
                    message.VoiceName = _meName?.Text ?? Strings.T("You");
                    message.VoiceAvatar = _meAvatar?.ProfilePicture;
                }
                else if (message.ShowSender && message.SenderId.Length > 0)
                {
                    message.VoiceId = message.SenderId;
                    message.VoiceName = message.SenderName;
                    ShowSenderAvatar(message);
                }
                else if (_open is not null)
                {
                    message.VoiceId = _open.Id;
                    message.VoiceName = _open.Name;
                    message.VoiceAvatar = _open.Avatar;
                }
            }
        }
        if (before is not null)
        {
            before.LastInRun = true;
        }
    }

    /// <summary>Senders' pictures: null while asked for, then the picture
    /// (or still null when they have none).</summary>
    private readonly Dictionary<string, ImageSource?> _senderAvatars = new();

    private void ShowSenderAvatar(MessageItem message)
    {
        if (_senderAvatars.TryGetValue(message.SenderId, out ImageSource? picture))
        {
            message.SenderAvatar ??= picture;
            return;
        }
        _senderAvatars[message.SenderId] = null;
        Engine.GetAvatar(message.SenderId);
    }

    /// <summary>An "avatar" event for someone whose messages are on screen.</summary>
    private void SenderAvatarArrived(string id, string path, bool changed)
    {
        // Told again each time anyone asks for it: the same one read anew
        // left the circle beside each of their bubbles empty for a moment.
        if (!_senderAvatars.TryGetValue(id, out ImageSource? shown) || (shown is not null && path.Length > 0 && !changed))
        {
            return;
        }
        ImageSource? picture = Pictures.Load(path, 64, anew: changed);
        _senderAvatars[id] = picture;
        UpdateTypingAvatar(id, picture);
        ReactorPictureArrived(id, picture);
        foreach (MessageItem message in Messages)
        {
            if (message.SenderId == id)
            {
                message.SenderAvatar = picture;
            }
            if (picture is not null && message.Repliers.Exists(who => who.Id == id))
            {
                message.ReplierPictured();
            }
        }
    }

    private bool _handShown;
    private readonly WeakReference<object> _lastPointerSource = new(new object());

    /// <summary>Shows the hand while the pointer is over a button, a list
    /// row, or a part of a bubble that does something when clicked.</summary>
    private void UpdatePointer(object source)
    {
        if (_lastPointerSource.TryGetTarget(out object? last) && ReferenceEquals(source, last))
        {
            return;
        }
        _lastPointerSource.SetTarget(source);
        bool hand = IsClickable(source as DependencyObject);
        if (hand != _handShown)
        {
            _handShown = hand;
            Cursors.Set(Root, hand);
        }
    }

    private bool IsClickable(DependencyObject? node) => IsClickable(node, Root);

    /// <summary>Popups already given the pointer handler.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, object> _watchedPopups = new();

    private DispatcherTimer? _popupTimer;
    private long _lastPopupWatch;

    private void WatchPopupsThrottled()
    {
        if (!_windowActive || _inBackground || Root.XamlRoot is null)
        {
            return;
        }
        long now = Environment.TickCount64;
        if (now - _lastPopupWatch < 80)
        {
            return;
        }
        _lastPopupWatch = now;
        WatchPopups();
    }

    private void WatchPopups()
    {
        if (!_windowActive || _inBackground || Root.XamlRoot is null)
        {
            _popupTimer?.Stop();
            return;
        }
        IReadOnlyList<Microsoft.UI.Xaml.Controls.Primitives.Popup> open = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
        if (open.Count == 0)
        {
            _popupTimer?.Stop();
            return;
        }
        if (_popupTimer is not null && !_popupTimer.IsEnabled)
        {
            _popupTimer.Start();
        }
        foreach (Microsoft.UI.Xaml.Controls.Primitives.Popup popup in open)
        {
            WatchPopupForComposerFocus(popup);
            if (popup.Child is UIElement opened)
            {
                ThemePopup(opened);
            }
            if (popup.Child is not UIElement child || _watchedPopups.TryGetValue(child, out _))
            {
                continue;
            }
            Strings.Translate(child);
            _watchedPopups.Add(child, new object());
            bool shown = false;
            child.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
            {
                bool hand = IsClickable(args.OriginalSource as DependencyObject, child);
                if (hand != shown)
                {
                    shown = hand;
                    Cursors.Set(child, hand);
                }
            }), true);
        }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, object> _translated = new();

    /// <summary>A list's row, put into the language in use the first time it
    /// is shown (its template's own words: tooltips, accessible names); a part
    /// of it made later gets its own (LateWords.cs).</summary>
    private void TranslateOnce(DependencyObject row)
    {
        if (Strings.Current != "en" && !_translated.TryGetValue(row, out _))
        {
            _translated.Add(row, new object());
            Strings.TranslateRow(row);
        }
    }

    private bool IsClickable(DependencyObject? node, DependencyObject top)
    {
        for (; node is not null && !ReferenceEquals(node, top); node = VisualTreeHelper.GetParent(node))
        {
            switch (node)
            {
                case TextBox or AutoSuggestBox or RichEditBox or PasswordBox:
                    return false;
                case MenuFlyoutItemBase or ComboBox:
                    return true;
                // Selecting, an album's tile ticks its photo.
                case FrameworkElement { Tag: "album0" or "album1" or "album2" or "album3" }:
                    return true;
                case FrameworkElement { Tag: "sender" or "quote" or "picture" or "stickersound" or "file" or "reactions" or "menu" or "react" or "reply" or "ticks" or "voice" or "voiceseek" or "voicetranscribe" or "security" or "timer" or "voicespeed" or "docview" or "docsave" or "link" or "replies" }:
                    return !_selecting;
                // Buttons, switches, sliders, the sidebar's items; tabs and a
                // calendar's days and picker.
                case Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or ToggleSwitch or Slider or NavigationViewItem
                    or ItemContainer or CalendarViewDayItem or CalendarDatePicker:
                    return true;
                case Microsoft.UI.Xaml.Controls.Primitives.SelectorItem item:
                    // A message is not clicked as a whole, unless selecting.
                    return !ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), MessageList) || _selecting;
                case UIElement element when Cursors.IsMarked(element):
                    return true;
            }
        }
        return false;
    }

    /// <summary>Esc: closes the topmost thing open; false when nothing is.</summary>
    private bool Escape()
    {
        if (_locked)
        {
            return true;
        }
        // Over the chat and all there is beside it, under these.
        if (!_viewerOpen && !PdfOpen && !_pictureViewOpen && MediaWindowBack())
        {
        }
        else if (EscapeMediaTray())
        {
        }
        else if (CloseStickerCard())
        {
        }
        else if (PaneSelectBack())
        {
        }
        else if (_autoScrolling)
        {
            StopAutoScroll();
        }
        else if (PictureViewBack())
        {
        }
        else if (_pdfReader?.Escape() == true)
        {
        }
        else if (EndViewerSelect())
        {
        }
        else if (_viewerReading)
        {
            EndViewerText();
        }
        else if (_viewerOpen)
        {
            CloseViewer();
        }
        else if (_selecting)
        {
            EndSelect();
        }
        else if (_selectingChats)
        {
            EndSelectChats();
        }
        else if (CallsBack())
        {
        }
        else if (_starredPane.Visibility == Visibility.Visible)
        {
            HideStarredPane(backToInfo: true);
        }
        else if (ThreadShown)
        {
            if (!ThreadEscape())
            {
                HideThreadPane();
            }
        }
        else if (_mediaPane.Visibility == Visibility.Visible)
        {
            HideMediaPane(backToInfo: true);
        }
        else if (_findBar.Visibility == Visibility.Visible)
        {
            HideFind();
        }
        else if (_replyTo is not null)
        {
            CancelReply();
        }
        else if (_detailsFor is not null)
        {
            if (!DetailsBack())
            {
                HideDetails();
            }
        }
        else if (_infoFor is not null)
        {
            HideMessageInfo();
        }
        else if (_searchResults.Visibility == Visibility.Visible)
        {
            ClearSearch();
        }
        else if (SettingsBack())
        {
        }
        else if (_open is not null)
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }
        else if (_starredPageOpen)
        {
            CloseStarredPage();
        }
        else if (CommunityPageBack())
        {
        }
        else
        {
            return false;
        }
        ScheduleComposerFocusRestore();
        return true;
    }

    /// <summary>A message to scroll to once the longer history arrives.</summary>
    private string? _jumpTo;

    /// <summary>How many times the phone was asked for older messages while
    /// looking for one; it gives up after <see cref="PhoneRounds"/>.</summary>
    private int _phoneRounds;
    private const int PhoneRounds = 10;

    /// <summary>Which tagged part of a bubble (sender, quote, picture) an
    /// element is in, if any.</summary>
    private static string? BubblePart(object source)
    {
        for (var node = source as DependencyObject; node is not null and not ListViewItem; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { Tag: string tag })
            {
                return tag;
            }
        }
        return null;
    }

    /// <summary>Double-clicking beside a message, in the row's empty space left or
    /// right of the bubble, answers it, as in WhatsApp; in the bubble a double-click
    /// is left to select text.</summary>
    private void MessageList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (BesideBubble(args.OriginalSource) is not MessageItem message
            || _open is null || _selecting || message.IsRevoked || message.IsSystem)
        {
            return;
        }
        StartReply(message);
    }

    /// <summary>The message whose row an element is the bare space of: nothing tagged
    /// on the way up (the bubble and all in it, the day, the hover bar, the avatar)
    /// and no button (a business's, under the bubble).</summary>
    private MessageItem? BesideBubble(object source)
    {
        for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ListViewItem row)
            {
                return MessageList.ItemFromContainer(row) as MessageItem;
            }
            if (node is FrameworkElement { Tag: string } or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
            {
                return null;
            }
        }
        return null;
    }

    private static bool IsAlbumPhoto(MessageItem item) =>
        item.Kind == "image" && !item.IsRevoked && !item.IsViewOnce;

    /// <summary>Whether a photo is one of those that begin with
    /// <paramref name="lead"/>, the newest of which came last.</summary>
    private static bool CanJoinAlbum(MessageItem lead, MessageItem newest, MessageItem next)
    {
        if (!IsAlbumPhoto(lead) || !IsAlbumPhoto(next))
        {
            return false;
        }
        // WhatsApp says which photos are one album; those that came without
        // one (sent from here) are one when they came together.
        if (lead.Album != next.Album)
        {
            return false;
        }
        // An answer: each of its photos says so, or (sent from here) the first.
        if (next.QuoteId.Length > 0 && next.QuoteId != lead.QuoteId)
        {
            return false;
        }
        // Only the lead photo may carry a caption; follow-up photos with their own captions stay separate.
        if (next.Caption.Length > 0)
        {
            return false;
        }
        if (lead.FromMe != next.FromMe || lead.SenderId != next.SenderId)
        {
            return false;
        }
        if (lead.Album.Length > 0)
        {
            return true;
        }
        return Math.Abs(next.Ts - newest.Ts) <= 60
            && DateTimeOffset.FromUnixTimeSeconds(newest.Ts).ToLocalTime().Date
                == DateTimeOffset.FromUnixTimeSeconds(next.Ts).ToLocalTime().Date;
    }

    private static List<MessageItem> GroupPhotoAlbums(List<MessageItem> raw)
    {
        var result = new List<MessageItem>(raw.Count);
        int i = 0;
        while (i < raw.Count)
        {
            MessageItem lead = raw[i];
            int j = i + 1;
            if (IsAlbumPhoto(lead))
            {
                var group = new List<MessageItem> { lead };
                while (j < raw.Count && CanJoinAlbum(lead, group[^1], raw[j]))
                {
                    group.Add(raw[j]);
                    j++;
                }
                if (group.Count >= 2)
                {
                    lead.SetAlbum(group);
                    result.Add(lead);
                    i = j;
                    continue;
                }
            }
            lead.ClearAlbum();
            result.Add(lead);
            i++;
        }
        return result;
    }

    private IEnumerable<MessageItem> AllChatMessages()
    {
        foreach (MessageItem message in Messages)
        {
            if (message.IsAlbum)
            {
                foreach (MessageItem child in message.AlbumItems)
                {
                    yield return child;
                }
            }
            else
            {
                yield return message;
            }
        }
    }

    /// <summary>Scrolls to a message of the open chat and flashes it; loads
    /// the older history first if it is not on screen.</summary>
    private void JumpToMessage(string id)
    {
        _jumpGeneration++;
        if (id.Length == 0 || _open is null || JumpToLoaded(id))
        {
            return;
        }
        // Not in the list: the stretch of the chat around it, as WhatsApp
        // opens a search result; the phone's older history if it isn't here.
        _jumpTo = id;
        _phoneRounds = 0;
        Engine.GetAround(_open.Id, id);
    }

    private void NotHere()
    {
        // The list was out of sight for the way there, and maybe nothing in it
        // yet: the chat as it is, at its end.
        ShowMessages(_hiddenFor);
        if (_open is not null && Messages.Count == 0)
        {
            Engine.GetMessages(_open.Id);
        }
        else if (_hiddenFor == -1 && !_moreNewer)
        {
            GoToLatest();
        }
        Toast(Strings.T("That message isn't on this computer. It may have been deleted, or sent before this computer was linked."), ToastKind.Info);
    }

    private bool JumpToLoaded(string id)
    {
        MessageItem? target = Messages.FirstOrDefault(message =>
            message.Id == id || (message.IsAlbum && message.AlbumItems.Any(child => child.Id == id)));
        if (target is null)
        {
            return false;
        }
        _ = ShowAndFlashAsync(target, ++_jumpGeneration);
        return true;
    }

    /// <summary>Counts jumps, so one overtaken by a newer click gives up
    /// instead of scrolling back to its own message.</summary>
    private int _jumpGeneration;

    /// <summary>Until when the chat holds still after a jump.</summary>
    private DateTime _jumpSettleUntil;

    /// <summary>Points a message out: left where it is when it is fully on
    /// screen already, else brought to the middle of the chat; then its row
    /// is tinted. A message from further away is placed while the list is
    /// hidden, and the list fades in on it, so the travel isn't seen.</summary>
    private async Task ShowAndFlashAsync(MessageItem target, int generation, bool fresh = false)
    {
        _jumpSettleUntil = DateTime.UtcNow.AddSeconds(2);
        bool near = !fresh && MessageList.ContainerFromItem(target) is ListViewItem { ActualHeight: > 0 };
        if (near && FullyVisible((ListViewItem)MessageList.ContainerFromItem(target)))
        {
            // On screen already: only the tint (and the list itself, should
            // its chat still have been opening).
            if (_hiddenFor >= 0)
            {
                ShowMessages(_hiddenFor);
            }
            Flash(target);
            return;
        }
        // Going to a message: the list stays on it, not on the end, and
        // whatever still moved it lets go.
        _stickToEnd = false;
        StopWheelScroll();
        StopAutoScroll();
        StopEndGlide();
        // Moved by the reader on the way there: it is theirs. Put in the
        // middle again regardless, the list was pulled from under the wheel.
        int took = _readerTook;
        bool Taken() => _readerTook != took || _autoScrolling;
        if (!near)
        {
            HideMessages(generation);
        }
        try
        {
            if (!near)
            {
                // Its row isn't made yet: put it on screen first, then
                // centre it below.
                await Task.Delay(16);
                if (generation != _jumpGeneration)
                {
                    return;
                }
                MessageList.ScrollIntoView(target, ScrollIntoViewAlignment.Leading);
                for (int tries = 0; tries < 30; tries++)
                {
                    await Task.Delay(tries == 0 ? 16 : 30);
                    if (generation != _jumpGeneration)
                    {
                        return;
                    }
                    if (MessageList.ContainerFromItem(target) is ListViewItem { ActualHeight: > 0 })
                    {
                        break;
                    }
                }
            }
            // Rows around take their real heights as they appear (pictures,
            // day labels), which moves the message: centre it again until it
            // stays put.
            double? before = null;
            for (int pass = 0; pass < 8; pass++)
            {
                if (generation != _jumpGeneration || MessageList.ContainerFromItem(target) is not ListViewItem shown)
                {
                    return;
                }
                // A touchpad's scroll is only told of as a manipulation, which
                // the glide itself can be too: asked once that has had its time.
                if (pass > 0 && (Taken() || _manipulating))
                {
                    break;
                }
                bool animate = near && pass == 0;
                shown.StartBringIntoView(new BringIntoViewOptions
                {
                    VerticalAlignmentRatio = 0.5,
                    AnimationDesired = animate,
                });
                for (int waited = 0; waited < (animate ? 350 : 40) && !(animate && Taken()); waited += 40)
                {
                    await Task.Delay(40);
                }
                double? top = TopOf(shown);
                if (top is double now && before is double then && Math.Abs(now - then) < 1)
                {
                    break;
                }
                before = top;
            }
        }
        finally
        {
            ShowMessages(generation);
            if (generation == _jumpGeneration)
            {
                Flash(target);
            }
        }
        _jumpSettleUntil = Taken() ? DateTime.UtcNow : DateTime.UtcNow.AddSeconds(1);
    }

    /// <summary>Opens a chat with unread messages right at the top of the unread
    /// chain (with the "N unread messages" divider pill near the top of the
    /// viewport, matching official WhatsApp), revealing the list once positioned.</summary>
    private async Task ScrollToUnreadAsync(MessageItem target, int generation)
    {
        _jumpSettleUntil = DateTime.UtcNow.AddSeconds(2);
        _stickToEnd = false;
        StopSettling();
        HideMessages(generation);
        try
        {
            await Task.Delay(16);
            if (generation != _jumpGeneration)
            {
                return;
            }
            MessageList.ScrollIntoView(target, ScrollIntoViewAlignment.Leading);
            for (int tries = 0; tries < 30; tries++)
            {
                await Task.Delay(tries == 0 ? 16 : 30);
                if (generation != _jumpGeneration)
                {
                    return;
                }
                if (MessageList.ContainerFromItem(target) is ListViewItem { ActualHeight: > 0 })
                {
                    break;
                }
            }
            // Wait for surrounding rows (day headers, unread pill, media) to
            // take their measured heights and keep the first unread row near
            // the top of the viewport.
            double? before = null;
            for (int pass = 0; pass < 8; pass++)
            {
                if (generation != _jumpGeneration || MessageList.ContainerFromItem(target) is not ListViewItem shown)
                {
                    return;
                }
                shown.StartBringIntoView(new BringIntoViewOptions
                {
                    VerticalAlignmentRatio = 0.08,
                    AnimationDesired = false,
                });
                await Task.Delay(40);
                double? top = TopOf(shown);
                if (top is double now && before is double then && Math.Abs(now - then) < 1)
                {
                    break;
                }
                before = top;
            }
        }
        finally
        {
            ShowMessages(generation);
            if (generation == _jumpGeneration)
            {
                LoadNearRows();
                if (_messageScroll is ScrollViewer scroll)
                {
                    _stickToEnd = !_moreNewer && AtEnd(scroll);
                }
                UpdateDownButton();
                if (target.UnreadAbove.Length > 0)
                {
                    _unreadSeen = 0;
                    _unreadTimer ??= NewUnreadTimer();
                    _unreadTimer.Start();
                }
            }
        }
        _jumpSettleUntil = DateTime.UtcNow.AddSeconds(1);
    }

    /// <summary>Where a row's top is in the chat's visible part.</summary>
    private double? TopOf(FrameworkElement row)
    {
        if (_messageScroll is null)
        {
            return null;
        }
        try
        {
            return row.TransformToVisual(_messageScroll).TransformPoint(new Point(0, 0)).Y;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The whole row is inside the chat's visible part.</summary>
    private bool FullyVisible(FrameworkElement row)
    {
        if (_messageScroll is null)
        {
            return false;
        }
        try
        {
            Point top = row.TransformToVisual(_messageScroll).TransformPoint(new Point(0, 0));
            return top.Y >= 0 && top.Y + row.ActualHeight <= _messageScroll.ViewportHeight;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private MessageItem? _flashing;
    private DispatcherTimer? _flashTimer;

    /// <summary>The ring round a message's bubble (Spotlight), held a
    /// moment. It belongs to the message, so it scrolls with it and leaves
    /// no trace on reused rows.</summary>
    private void Flash(MessageItem message)
    {
        if (_flashTimer is null)
        {
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1700) };
            _flashTimer.Tick += (_, _) => EndFlash();
        }
        // Gone to again meanwhile: from the start.
        EndFlash();
        _flashing = message;
        message.Spotlit = true;
        _flashTimer.Start();
    }

    private void EndFlash()
    {
        _flashTimer?.Stop();
        if (_flashing is not null)
        {
            _flashing.Spotlit = false;
            _flashing = null;
        }
    }

    /// <summary>A group member's name tapped: their contact info.</summary>
    private void ShowSenderDetails(MessageItem message)
    {
        if (message.FromMe || message.SenderId.Length == 0)
        {
            return;
        }
        ChatItem person = _allChats.FirstOrDefault(chat => chat.Id == message.SenderId) ?? new ChatItem
        {
            Id = message.SenderId,
            Name = message.SenderName.Length > 0 ? message.SenderName : message.SenderId.Split('@')[0],
            Kind = "person",
        };
        // Their tag in this group, under their number, as WhatsApp's info
        // opened from a group shows it.
        _detailsBack.Clear();
        _memberLabel = (message.SenderId, message.SenderLabel);
        ShowDetails(person, keepBack: true);
    }

    /// <summary>The message being answered or edited, above the text box:
    /// drawn as a bubble's quote is.</summary>
    private QuoteView _replyView = null!;

    /// <summary>Whose colour it has: the author's in a group, else the chat's.</summary>
    private MessageItem? _replyColour;

    private void BuildReplyBar()
    {
        _replyView = new QuoteView(() => true);
        ReplyQuote.Children.Add(_replyView.Root);
        Cursors.Clickable(_replyView.Root);
        // A click shows where it is in the chat (not one answered from another chat).
        _replyView.Root.Tapped += (_, _) =>
        {
            if ((_editing ?? _replyTo) is MessageItem message && message.Chat == _open?.Id)
            {
                JumpToMessage(message.Id);
            }
        };
        ColourReply(null);
        Theme.Changed += () => ColourReply(_replyColour);
    }

    private void ColourReply(MessageItem? message)
    {
        _replyColour = message;
        _replyView.Colour(
            message is { ShowSender: true, FromMe: false, SenderId.Length: > 0 }
                ? Faces.Ink(message.SenderId)
                : ChatAccent.Text,
            Theme.Brush("TextFillColorSecondaryBrush"));
    }

    /// <summary>Answers a message, its author named as <paramref name="author"/>
    /// if not as in its own chat.</summary>
    private void StartReply(MessageItem message, string? author = null)
    {
        _replyTo = message;
        SayReply(_replyView, message, author ?? (message.FromMe ? Strings.T("You") : message.SenderName.Length > 0 ? message.SenderName : _open?.Name ?? ""));
        ColourReply(message);
        OpenReplyBar();
        Composer.Focus(FocusState.Programmatic);
    }

    /// <summary>The message being answered, over a text box: whose it is, its
    /// words, and its picture or the icon of what it is.</summary>
    private static void SayReply(QuoteView view, MessageItem message, string author)
    {
        (string glyph, string line) = message.SummaryLine;
        view.Say(author, line);
        bool pictured = (message.IsPicture || message.IsVideo || message.HasLinkPreview) && !message.IsViewOnce && message.Picture is not null;
        view.Show(pictured, message.Picture, message.IsSticker ? Stretch.Uniform : Stretch.UniformToFill, glyph, message.IsRound, message.IsViewOnce && message.Heard);
    }

    /// <summary>Out over the text box, the chat moving up with it; at once
    /// in a chat only just opening, whose messages aren't shown yet.</summary>
    private void OpenReplyBar() => _replyFold.Open(atOnce: _hiddenFor >= 0);

    /// <summary>Nothing answered or edited any more; <paramref name="atOnce"/>
    /// with the chat left.</summary>
    private void CancelReply(bool atOnce = false)
    {
        _replyTo = null;
        _replyFold.Close(atOnce);
        // Editing ends too: its words leave the box.
        if (_editing is not null)
        {
            _editing = null;
            if (_open is not null && !atOnce)
            {
                // What was being written before is there again.
                TakeDraft(_open);
                return;
            }
            _composeMentions.Clear();
            Composer.Text = "";
        }
    }

    /// <summary>The message being edited, while it is.</summary>
    private MessageItem? _editing;

    /// <summary>Edit, as WhatsApp's: the message's words in the box, under a
    /// bar saying what is edited; Enter (or Send) saves them, Esc (or the
    /// bar's ✕) leaves them as they were.</summary>
    private void StartEdit(MessageItem message)
    {
        CancelReply();
        // What is in the box waits, and is back once this is done with.
        LeaveDraft();
        if (_open is not null)
        {
            _open.Draft = "";
        }
        _editing = message;
        // Its mentions stay mentions: "@Name" goes back as WhatsApp's.
        _composeMentions.Clear();
        foreach ((string id, string name) in message.Mentioned)
        {
            _composeMentions.Add((name, id));
        }
        _replyView.Say(Strings.T("Edit message"), Format.OneLine(message.EditableText));
        _replyView.Show(false, null, Stretch.Uniform, "");
        ColourReply(null);
        OpenReplyBar();
        _composerPlaced = message.EditableText;
        Composer.Text = message.EditableText;
        Composer.SelectionStart = Composer.Text.Length;
        Composer.Focus(FocusState.Programmatic);
    }

    private void CancelReply_Click(object sender, RoutedEventArgs e)
    {
        CancelReply();
        Composer.Focus(FocusState.Programmatic);
    }

    /// <summary>Asks which chats get a copy, then sends it to them.</summary>
    private Task ForwardAsync(MessageItem message) => ForwardAsync(new[] { message });

    /// <summary>Asks which chats, then forwards the messages there, oldest
    /// first. When forwarding a single photo, video, or document, allows adding
    /// or editing the caption.</summary>
    private async Task ForwardAsync(IReadOnlyList<MessageItem> messages)
    {
        TextBox? captionBox = null;
        FrameworkElement? foot = null;
        if (messages.Count == 1 && messages[0].Kind is "image" or "video" or "document")
        {
            captionBox = new TextBox
            {
                PlaceholderText = Strings.T("Add a caption (optional)"),
                Text = messages[0].Caption,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 80,
            };
            foot = messages[0].Picture is ImageSource seen
                ? InfoPieces.Columns(10, (new Border
                {
                    Width = 36,
                    Height = 36,
                    CornerRadius = new CornerRadius(6),
                    Background = new ImageBrush { ImageSource = seen, Stretch = Stretch.UniformToFill },
                }, false), (captionBox, true))
                : captionBox;
            if (foot is Grid line)
            {
                line.Padding = new Thickness(0);
            }
        }
        List<string>? chosen = await PickChatsAsync(
            messages.Count == 1 ? Strings.T("Forward message") : Strings.F($"Forward {messages.Count} messages"),
            count => count > 1 ? Strings.F($"Forward to {count} chats") : Strings.T("Forward"),
            foot: foot);
        if (chosen is null)
        {
            return;
        }
        string? caption = captionBox is not null && captionBox.Text != messages[0].Caption
            ? captionBox.Text
            : null;
        foreach (MessageItem message in messages.OrderBy(item => item.Ts))
        {
            Engine.Forward(message.Chat, message.Id, chosen, caption);
        }
    }

    /// <summary>Asks which chats something goes to (Forward, sending a call
    /// link), or whom to call. Null when it was closed.</summary>
    /// <param name="over">The window it opens in, when it isn't this one.</param>
    private async Task<List<string>?> PickChatsAsync(string title, Func<int, string> act, bool peopleOnly = false, FrameworkElement? foot = null,
        IReadOnlySet<string>? without = null, XamlRoot? over = null)
    {
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = title,
            Hint = Strings.T("Search name or number"),
            Rows = query => EveryoneRows(query, peopleOnly, without),
            Act = act,
            Foot = foot,
        }, over: over);
        return answer?.People.Select(chat => chat.Id).ToList();
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Log out?"),
            Content = Strings.T("This computer will be unlinked from your WhatsApp, and the chats stored here will be removed."),
            PrimaryButtonText = Strings.T("Log out"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            // Keep the lock screen up and app lock on disk until the engine
            // finishes wiping archive.db and session.db (handled in logged_out).
            if (_locked)
            {
                BeginLockedLogout();
            }
            else
            {
                ClosePip(stop: true);
                CloseViewer();
                DropMediaWindow();
                _pdfReader?.Close();
                ClosePictureView();
                CloseAgenda();
            }
            Engine.Logout();
        }
    }

    private readonly HashSet<string> _jumpListChatIds = new();
    private DispatcherTimer? _jumpListTimer;

    private void ScheduleJumpListRefresh()
    {
        if (_locked)
        {
            return;
        }
        if (_jumpListTimer is null)
        {
            _jumpListTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _jumpListTimer.Tick += (_, _) =>
            {
                _jumpListTimer.Stop();
                RefreshTaskbarJumpList();
            };
        }
        _jumpListTimer.Stop();
        _jumpListTimer.Start();
    }

    private void RefreshTaskbarJumpList()
    {
        if (_locked)
        {
            return;
        }
        var pinned = new List<JumpChat>(4);
        var recent = new List<JumpChat>(5);
        _jumpListChatIds.Clear();
        foreach (ChatItem chat in _allChats)
        {
            if (chat.Archived || _lockedIds.Contains(chat.Id) || string.IsNullOrEmpty(chat.Id))
            {
                continue;
            }
            string title = string.IsNullOrWhiteSpace(chat.Name) ? chat.Id : chat.Name;
            if (chat.Pinned)
            {
                if (pinned.Count < 4)
                {
                    pinned.Add(new JumpChat(chat.Id, title, chat.AvatarPath, chat.IsGroup));
                    _jumpListChatIds.Add(chat.Id);
                }
            }
            else if (recent.Count < 5)
            {
                recent.Add(new JumpChat(chat.Id, title, chat.AvatarPath, chat.IsGroup));
                _jumpListChatIds.Add(chat.Id);
            }
            if (pinned.Count >= 4 && recent.Count >= 5)
            {
                break;
            }
        }
        ShowTaskbarJumpList(pinned, recent);
    }

    /// <summary>Locked: the taskbar doesn't say who we write with either.</summary>
    private void ClearTaskbarJumpList()
    {
        _jumpListTimer?.Stop();
        _jumpListChatIds.Clear();
        ShowTaskbarJumpList([], []);
    }

    private static void ShowTaskbarJumpList(List<JumpChat> pinned, List<JumpChat> recent) =>
        Taskbar.UpdateJumpList(
            pinned,
            recent,
            Strings.T("Pinned chats"),
            Strings.T("Recent chats"),
            Strings.T("New chat"),
            dark: !Theme.TaskbarIsLight());
}
