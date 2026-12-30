using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// Calls, between the engine and their window: one made from a chat, the
/// Calls page or contact info; one ringing here (with its ringtone); the
/// state of the one under way ("call_state" events) shown in its window,
/// and the window's buttons sent back. One call at a time.
/// </summary>
public sealed partial class MainWindow
{
    private CallWindow? _callWindow;
    private MediaPlayer? _tonePlayer;
    private string _tonePlaying = "";

    /// <summary>Whether a chat can be called: a person (not us), or a group
    /// (not a community's announcements, where only admins write, nor one
    /// with nobody in it but us: WhatsApp shows no call button there).</summary>
    private bool Callable(string chat, string kind) => kind switch
    {
        "person" => !IsSelf(chat) && chat.EndsWith("@s.whatsapp.net", StringComparison.Ordinal),
        "group" => chat.EndsWith("@g.us", StringComparison.Ordinal) && !MessageItem.AnnouncementChats.Contains(chat)
            && !(_groupOthers.TryGetValue(chat, out int others) && others == 0),
        _ => false,
    };

    /// <summary>How many besides us are in each group, as the engine last
    /// said ("chat_info"). A group not yet heard of counts as callable.</summary>
    private readonly Dictionary<string, int> _groupOthers = new();

    /// <summary>Calls a person, or a group, by voice.</summary>
    private void Call(string chat)
    {
        if (chat.EndsWith("@g.us", StringComparison.Ordinal))
        {
            StartGroupCall(chat);
        }
        else
        {
            StartVoiceCall(chat);
        }
    }

    /// <summary>Calls a person, by voice.</summary>
    private void StartVoiceCall(string peer) => StartPersonCall(peer, video: false);

    /// <summary>Calls a person, or a group, with video, our camera on.</summary>
    private void VideoCall(string chat)
    {
        if (!_settings.VideoCodec)
        {
            _ = WithVideoCodecAsync(() => VideoCall(chat));
            return;
        }
        if (chat.EndsWith("@g.us", StringComparison.Ordinal))
        {
            StartGroupCall(chat, video: true);
        }
        else
        {
            StartPersonCall(chat, video: true);
        }
    }

    private void StartPersonCall(string peer, bool video)
    {
        if (!peer.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) || IsSelf(peer))
        {
            return;
        }
        if (_callWindow is { Ended: false } open)
        {
            open.Open(activate: true);
            Toast(Strings.T("You're already in a call."));
            return;
        }
        if (!_online)
        {
            Toast(Strings.T("Not connected. Try again once WinZap is online."), ToastKind.Error);
            return;
        }
        CallWindow window = OpenCallWindow(peer, "", CallName(peer, ""), incoming: false, video);
        Engine.StartCall(peer, video, _settings.Microphone, _settings.Speaker);
        window.BeginCamera();
    }

    /// <summary>The group whose call waits for its members (to know whom it
    /// rings), whether the user picks whom (Select people), and whether it
    /// was asked for with video.</summary>
    private string? _groupCallAsked;
    private bool _groupCallPick;
    private bool _groupCallVideo;

    /// <summary>Calls a group. Its members are asked for first:
    /// with nobody else in it, WhatsApp's notice; else, once asked, everyone
    /// rings (or, past a call's size or when <paramref name="pick"/>, those
    /// picked). One other person is called as from their own chat.</summary>
    private void StartGroupCall(string group, bool pick = false, bool video = false)
    {
        if (!group.EndsWith("@g.us", StringComparison.Ordinal))
        {
            return;
        }
        if (_callWindow is { Ended: false } open)
        {
            open.Open(activate: true);
            Toast(Strings.T("You're already in a call."));
            return;
        }
        if (!_online)
        {
            Toast(Strings.T("Not connected. Try again once WinZap is online."), ToastKind.Error);
            return;
        }
        _groupCallAsked = group;
        _groupCallPick = pick;
        _groupCallVideo = video;
        int turn = ++_groupCallTurn;
        Engine.MentionMembers(group);
        // The members never came (the group's details couldn't be read): said.
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            if (turn == _groupCallTurn && _groupCallAsked == group)
            {
                _groupCallAsked = null;
                Toast(Strings.T("Couldn't connect the call"), ToastKind.Error);
            }
        };
        wait.Start();
    }

    private int _groupCallTurn;

    /// <summary>A group's members came (the "@" list's event): the call
    /// waiting for them goes on. False when none was waiting.</summary>
    private bool GroupCallMembersArrived(string chat, List<(string Id, string Name, string Number)> members)
    {
        if (_groupCallAsked != chat)
        {
            return false;
        }
        _groupCallAsked = null;
        if (_locked)
        {
            return true;
        }
        _ = GroupCallAsync(chat, members, _groupCallPick, _groupCallVideo);
        return true;
    }

    /// <summary>The most people besides us in a call.</summary>
    private const int CallMostOthers = 31;

    private async Task GroupCallAsync(string group, List<(string Id, string Name, string Number)> members, bool pick, bool video)
    {
        if (_locked)
        {
            return;
        }
        if (members.Count == 0)
        {
            Toast(Strings.T("Couldn't start the call. Choose someone else to call."));
            return;
        }
        string name = CallName(group, "");
        var chosen = new List<string>();
        if (pick || members.Count > CallMostOthers)
        {
            (List<string> picked, video) = await PickCallMembersAsync(name, members, video);
            if (picked.Count == 0)
            {
                return;
            }
            chosen = picked;
        }
        else
        {
            var ask = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = Theme.Current,
                Title = Strings.F($"Call {name}?"),
                Content = members.Count == 1 ? null : Strings.F($"{members.Count} people in the group will be called."),
                PrimaryButtonText = video ? Strings.T("Video call") : Strings.T("Voice call"),
                CloseButtonText = Strings.T("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await HeadedDialog.AskAsync(ask) != ContentDialogResult.Primary)
            {
                return;
            }
        }
        // Video may have been picked only now.
        if (_locked || (video && !await VideoCodecOnAsync()) || _callWindow is { Ended: false })
        {
            return;
        }
        // With one other person in it, it is them that WhatsApp calls, as from
        // their own chat: there it is kept, and there voice can become video.
        if (members.Count == 1 && members[0].Id.EndsWith("@s.whatsapp.net", StringComparison.Ordinal))
        {
            StartPersonCall(members[0].Id, video);
            return;
        }
        CallWindow window = OpenCallWindow(group, "", name, incoming: false, video, group: true);
        Engine.StartGroupCall(group, chosen, video, _settings.Microphone, _settings.Speaker);
        window.BeginCamera();
    }

    /// <summary>A group past a call's size: whom to call, as WhatsApp asks;
    /// nobody when it is given up. And with video or not: what was asked for
    /// is the first button, the other beside it.</summary>
    private async Task<(List<string> Chosen, bool Video)> PickCallMembersAsync(string group, List<(string Id, string Name, string Number)> members, bool video)
    {
        List<PersonRow> everyone = members.Select(member => new PersonRow(member.Id, member.Name, Verified: IsVerifiedChat(member.Id))).ToList();
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = Strings.F($"Call {group}?"),
            Told = count => count == 0
                ? Strings.F($"Choose up to {CallMostOthers} people to call.")
                : Strings.F($"{count} of {CallMostOthers} selected"),
            Hint = Strings.T("Search name or number"),
            Rows = query => query.Length == 0
                ? ByLetter(everyone).ToList()
                : everyone.Where(member => Found(query, member.Id, member.Name)).ToList(),
            Act = _ => video ? Strings.T("Video call") : Strings.T("Voice call"),
            Other = video ? Strings.T("Voice call") : Strings.T("Video call"),
            Most = CallMostOthers,
            Tray = false,
        });
        return answer is null
            ? (new List<string>(), video)
            : (answer.People.Select(member => member.Id).ToList(), answer.Other ? !video : video);
    }

    /// <summary>"Add", or how many.</summary>
    private static string AddWords(int count) => count > 1 ? Strings.F($"Add {count} people") : Strings.T("Add");

    /// <summary>What a call's button does in WinZap's own window waits while
    /// that is locked: the lock's page comes, and it is done once it is
    /// open. False when it isn't locked.</summary>
    private bool OnceUnlocked(Action then)
    {
        if (!_locked)
        {
            return false;
        }
        _whenUnlocked = then;
        ShowFromBackground();
        return true;
    }

    /// <summary>Add people, from a call's window: the people picked ring, and
    /// a person's call goes on as a group's. They are picked in that window:
    /// it is over all the others, and hid the dialog in WinZap's own.</summary>
    private async Task AddToCallAsync()
    {
        if (HeadedDialog.AnyOpen)
        {
            // There, and only one can be open.
            ShowFromBackground();
            await HeadedDialog.NoneOpenAsync();
        }
        // Over, or locked, meanwhile.
        if (_locked || _callWindow is not { Ended: false } window)
        {
            return;
        }
        List<string>? people = await PickChatsAsync(Strings.T("Add to call"), AddWords, peopleOnly: true, without: window.InIt.ToHashSet(), over: window.Content.XamlRoot);
        // Not into another call than the one they were picked for.
        if (people is { Count: > 0 } && ReferenceEquals(_callWindow, window) && !window.Ended)
        {
            Engine.InviteToCall(people);
        }
    }

    private CallWindow OpenCallWindow(string peer, string id, string name, bool incoming, bool video, bool group = false, string caller = "", bool silenced = false, bool hideIdentity = false)
    {
        if (_callWindow is { Ended: true } previous)
        {
            previous.Dismiss();
        }
        if (!incoming || !silenced)
        {
            PauseOtherSounds();
        }
        var window = new CallWindow(peer, id, name, hideIdentity ? null : KnownPicture(peer), incoming, video, AppWindow.Id,
            group, hideIdentity ? "" : caller, hideIdentity ? (_, _) => { } : WhenPicture, _meAvatar.ProfilePicture, _me, silenced)
        {
            MicId = _settings.Microphone,
            SpeakerId = _settings.Speaker,
            CameraId = _settings.Camera,
        };
        if (!hideIdentity)
        {
            // A photo may be waited for longer than the call lasts.
            var its = new WeakReference<CallWindow>(window);
            WhenPicture(peer, photo =>
            {
                if (its.TryGetTarget(out CallWindow? open))
                {
                    open.SetPicture(photo);
                    open.SetLight(PictureFile(peer));
                }
            });
        }
        window.Accepted += () =>
        {
            PauseOtherSounds();
            StopTone();
            window.SetState("connecting", 0, window.AcceptMuted);
            Engine.AcceptCall(window.Id, _settings.Microphone, _settings.Speaker, window.AcceptMuted, window.AcceptCamera);
            window.BeginCamera();
        };
        window.Declined += () =>
        {
            StopTone();
            Engine.DeclineCall(window.Id);
            window.Dismiss();
        };
        window.Silenced += StopTone;
        window.HungUp += () =>
        {
            StopTone();
            Engine.EndCall();
            // Said at once; the engine's word (and the call's length) follows.
            window.End("ended", "");
        };
        window.MuteChanged += Engine.MuteCall;
        window.CameraChanged += Engine.CallCamera;
        window.ShareChanged += Engine.CallScreen;
        window.VideoAnswered += Engine.AnswerVideo;
        window.ReactionPicked += Engine.CallReaction;
        window.HandRaisedChanged += Engine.CallRaiseHand;
        window.AdmitPressed += Engine.CallAdmit;
        window.DenyPressed += Engine.CallDeny;
        window.ApprovalChanged += Engine.CallApproval;
        window.AddPeoplePressed += () =>
        {
            if (!OnceUnlocked(() => _ = AddToCallAsync()))
            {
                _ = AddToCallAsync();
            }
        };
        window.RingPressed += Engine.RingAgain;
        window.CallAgainPressed += () =>
        {
            window.Close();
            if (!OnceUnlocked(CallAgain))
            {
                CallAgain();
            }
        };
        void CallAgain()
        {
            if (HiddenChat(peer))
            {
                // The new window says who it is. Their list comes with it:
                // leaving that is what shuts Locked chats again.
                ShowFromBackground();
                _ = OpenLockedAsync(() =>
                {
                    Select("locked");
                    ShowPage("locked");
                    CallAgain();
                });
                return;
            }
            if (peer.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                JoinCallLink(peer, video ? "video" : "audio", approval: false);
            }
            else if (video)
            {
                VideoCall(peer);
            }
            else if (peer.Contains('@'))
            {
                Call(peer);
            }
        }
        window.ChatPressed += () =>
        {
            if (!OnceUnlocked(OpenItsChat))
            {
                OpenItsChat();
            }
        };
        void OpenItsChat()
        {
            ShowFromBackground();
            // A call link's call has no chat of its own.
            if (peer.Contains('@'))
            {
                Select("chats");
                OpenChatById(peer, name);
            }
        }
        window.DevicePicked += (kind, device) =>
        {
            // As if picked in Settings: kept for the next call too.
            switch (kind)
            {
                case "mic":
                    _settings.Microphone = device;
                    break;
                case "speaker":
                    _settings.Speaker = device;
                    _ = LoadSpeakerAsync();
                    break;
                default:
                    _settings.Camera = device;
                    break;
            }
            _settings.Save();
            if (kind != "camera")
            {
                Engine.SetCallDevices(_settings.Microphone, _settings.Speaker);
            }
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_callWindow, window))
            {
                _callWindow = null;
                StopTone();
                PauseAfterCall();
            }
        };
        _callWindow = window;
        LeaveCameraToCall();
        _videoCodecTold = "";
        window.Open(activate: !incoming);
        if (incoming && !silenced)
        {
            PlayTone("ring");
        }
        return window;
    }

    /// <summary>The "call_incoming" event: a call rings here.</summary>
    private void CallIncomingArrived(JsonElement json)
    {
        // Busy, or not to be disturbed: the phone rings on, and it shows as
        // missed. Locked, it rings here too, as WhatsApp's does: its window
        // has nothing of the chats in it.
        if (_callWindow is { Ended: false } || _settings.DndMode)
        {
            return;
        }
        string id = json.GetProperty("id").GetString() ?? "";
        string peer = json.GetProperty("peer").GetString() ?? "";
        bool hideIdentity = HiddenChat(peer);
        string name = hideIdentity ? "WinZap" : CallName(peer, json.GetProperty("name").GetString() ?? "");
        bool group = json.TryGetProperty("group", out JsonElement isGroup) && isGroup.GetBoolean();
        string caller = hideIdentity ? "" : (json.TryGetProperty("caller", out JsonElement by) ? by.GetString() ?? "" : "");
        bool silenced = json.TryGetProperty("silenced", out JsonElement isSilenced) && isSilenced.GetBoolean();
        // A few people's call (not a group's) goes by who called.
        if (!hideIdentity && group && !peer.EndsWith("@g.us", StringComparison.Ordinal))
        {
            name = Strings.F($"{name} and others");
        }
        OpenCallWindow(peer, id, name, incoming: true, video: json.GetProperty("video").GetBoolean(), group, caller, silenced, hideIdentity);
    }

    /// <summary>The "call_state" event: how the call goes, or how it ended.</summary>
    private void CallStateArrived(JsonElement json)
    {
        string peer = json.GetProperty("peer").GetString() ?? "";
        string id = json.GetProperty("id").GetString() ?? "";
        string state = json.GetProperty("state").GetString() ?? "";
        CallWindow? window = _callWindow;
        // The call's window: by who (a call made has no id at first), or by
        // its id (one the engine could no longer find says only that).
        if (window is null || window.Ended || (window.Peer != peer && (id.Length == 0 || id != window.Id)))
        {
            return;
        }
        // A ringing call here that ended is only ours if it is the one ringing.
        if (window.Ringing && id != window.Id)
        {
            return;
        }
        // Nor is another call of theirs, that rang without a window, for the
        // one we already have: never let a mismatched id overwrite our call.
        if (id.Length > 0 && window.Id.Length > 0 && id != window.Id)
        {
            return;
        }
        if (id.Length > 0 && window.Id.Length == 0
            && !json.GetProperty("from_me").GetBoolean())
        {
            return;
        }
        if (id.Length > 0)
        {
            window.Id = id;
        }
        if (state == "ended")
        {
            StopTone();
            string reason = json.GetProperty("reason").GetString() ?? "";
            window.End(reason, json.GetProperty("detail").GetString() ?? "");
            if (reason is "declined" or "unanswered" or "failed" or "lost" or "ended")
            {
                PlayTone("ended");
            }
            PauseAfterCall();
            return;
        }
        bool handRaised = json.TryGetProperty("hand_raised", out JsonElement hr) && hr.GetBoolean();
        bool group = json.TryGetProperty("group", out JsonElement grp) && grp.GetBoolean();
        bool link = json.TryGetProperty("link", out JsonElement lnk) && lnk.GetBoolean();
        window.SetState(state, json.GetProperty("answered").GetInt64(), json.GetProperty("muted").GetBoolean(), handRaised, group, link);
        window.SetTheirMute(json.TryGetProperty("they_muted", out JsonElement silent) && silent.GetBoolean());
        window.SetTheirShare(json.TryGetProperty("they_share", out JsonElement screen) && screen.GetBoolean());
        window.SetVideo(json.TryGetProperty("picture", out JsonElement picture) ? picture.GetUInt32() : 0);
        string asks = json.TryGetProperty("asks", out JsonElement asking) ? asking.GetString() ?? "" : "";
        _callHasVideo = json.GetProperty("video").GetBoolean();
        window.SetVideoCall(_callHasVideo, asks);
        TellOfVideoCodec();
        window.SetWeak(asks == "ours" ? "asked" : json.TryGetProperty("weak", out JsonElement weak) ? weak.GetString() ?? "" : "");
        if (json.TryGetProperty("participants", out JsonElement people))
        {
            window.SetPeople(people.EnumerateArray()
                .Select(person =>
                {
                    string pid = person.GetProperty("id").GetString() ?? "";
                    bool raised = person.TryGetProperty("hand_raised", out JsonElement phr) && phr.GetBoolean();
                    return new CallWindow.Person(
                        pid,
                        CallName(pid, person.GetProperty("name").GetString() ?? ""),
                        person.GetProperty("state").GetString() ?? "",
                        raised,
                        person.TryGetProperty("muted", out JsonElement off) && off.GetBoolean(),
                        person.TryGetProperty("picture", out JsonElement theirs) ? theirs.GetUInt32() : 0,
                        person.TryGetProperty("shares", out JsonElement shares) && shares.GetBoolean());
                })
                .ToList());
        }
        if (state == "ringing")
        {
            PlayTone("ringback");
        }
        else if (state is "connecting" or "active")
        {
            StopTone();
        }
    }

    private void CallLevelsArrived(JsonElement json)
    {
        if (_callWindow is not { Ended: false } window)
        {
            return;
        }
        int mic = json.TryGetProperty("mic", out JsonElement m) ? m.GetInt32() : 0;
        int speaker = json.TryGetProperty("speaker", out JsonElement s) ? s.GetInt32() : 0;
        window.SetLevels(mic, speaker);
    }

    private void CallSpeakingArrived(JsonElement json)
    {
        if (_callWindow is { Ended: false } window)
        {
            window.SetSpeaking(json.GetProperty("us").GetBoolean(),
                json.GetProperty("people").EnumerateArray().Select(who => who.GetString() ?? "").ToHashSet());
        }
    }

    private void CallReactionArrived(JsonElement json)
    {
        if (_callWindow is not { Ended: false } window)
        {
            return;
        }
        string participant = json.TryGetProperty("participant", out JsonElement p) ? p.GetString() ?? "" : "";
        string name = json.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
        string emoji = json.TryGetProperty("emoji", out JsonElement e) ? e.GetString() ?? "" : "";
        bool removed = json.TryGetProperty("removed", out JsonElement r) && r.GetBoolean();
        window.ShowReaction(participant, participant.Length > 0 ? CallName(participant, name) : Strings.Us(name), emoji, removed);
    }

    private void CallHandRaisedArrived(JsonElement json)
    {
        if (_callWindow is not { Ended: false } window)
        {
            return;
        }
        string participant = json.TryGetProperty("participant", out JsonElement p) ? p.GetString() ?? "" : "";
        string name = json.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
        bool raised = json.TryGetProperty("raised", out JsonElement r) && r.GetBoolean();
        if (raised && participant.Length > 0)
        {
            string who = CallName(participant, name);
            window.Notice(Strings.F($"{who} raised their hand"), lasting: false);
        }
    }

    private void CallWaitingRoomArrived(JsonElement json)
    {
        if (_callWindow is not { Ended: false } window)
        {
            return;
        }
        bool enabled = json.TryGetProperty("enabled", out JsonElement en) && en.GetBoolean();
        bool isAdmin = json.TryGetProperty("is_admin", out JsonElement adm) && adm.GetBoolean();
        var users = new List<CallWindow.WaitingPerson>();
        if (json.TryGetProperty("users", out JsonElement list))
        {
            foreach (JsonElement u in list.EnumerateArray())
            {
                string uid = u.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? "" : "";
                string jid = u.TryGetProperty("jid", out JsonElement jidEl) ? jidEl.GetString() ?? "" : uid;
                string name = u.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : "";
                string state = u.TryGetProperty("state", out JsonElement stateEl) ? stateEl.GetString() ?? "" : "";
                users.Add(new CallWindow.WaitingPerson(uid, jid, CallName(uid, name), state));
            }
        }
        window.SetWaitingRoom(enabled, isAdmin, users);
    }

    /// <summary>The "call_notice" event: something to tell during the call.</summary>
    private void CallNoticeArrived(JsonElement json)
    {
        if (_callWindow is not { Ended: false } window)
        {
            return;
        }
        switch (json.GetProperty("notice").GetString())
        {
            case "mic_silent":
                window.Notice(Strings.T("Your microphone isn't picking anything up. Check that WinZap is allowed to use it in Windows' privacy settings (Microphone), and which microphone is selected in Settings."));
                break;
            case "mic_gone":
                // The engine went on with Windows' own choice.
                window.MicId = "";
                window.Notice(Strings.T("Your microphone was disconnected. The call goes on with Windows' default one."), lasting: false);
                break;
            case "mic_lost":
                // Picked in the menu, also the same one again, it is opened.
                window.MicId = "";
                window.Notice(Strings.T("Your microphone was disconnected and there is no other. Connect one and choose it in this window to be heard."));
                break;
            case "speaker_lost":
                window.SpeakerId = "";
                window.Notice(Strings.T("Your headphones or speakers were disconnected and there are no others. Connect some and choose them in this window to hear the call."));
                break;
            case "speaker_gone":
                window.SpeakerId = "";
                window.Notice(Strings.T("Your headphones or speakers were disconnected. The call goes on with Windows' default ones."), lasting: false);
                break;
            case "audio_silent":
                window.Notice(Strings.T("The other side's audio is arriving but can't be played. Calling again may help."), lasting: false);
                break;
            case "audio_stalled":
                window.Notice(Strings.T("Poor connection — waiting for audio…"), lasting: false);
                break;
            case "waiting_room_failed":
                window.Notice(Strings.T("Couldn't stay in the call waiting room."), lasting: true);
                break;
            case "camera_failed":
                window.CameraFailed(Strings.T("Your camera's video couldn't be sent."));
                break;
            case "screen_failed":
                window.ShareFailed(Strings.T("Your screen's video couldn't be sent."));
                break;
            case "video_declined":
                window.NoVideo(Strings.T("They'd rather stay on voice."));
                break;
            case "video_unanswered":
                window.NoVideo(Strings.T("No answer to your video request."));
                break;
            case "video_withdrawn":
                window.NoVideo(Strings.T("Their video request has ended. You can send one with the camera button."));
                break;
            case "video_failed":
                window.NoVideo(Strings.T("Couldn't switch to video."));
                break;
            case "video_off":
                window.NoVideo(Strings.T("This call has voice only: OpenH264 is turned off in Settings › Video and audio."));
                break;
            case "video_over":
                window.NoVideo(Strings.T("The video has ended; the call continues with voice."));
                break;
        }
    }

    // --- tones ----------------------------------------------------------------------

    private int _toneGen;
    private int _tonePlayingGen;
    private bool _toneUsedFile;

    /// <summary>A call's tones: Windows' own ringtone (chosen in Settings, with
    /// synthesized fallback if missing or unreadable) for incoming ring, and
    /// synthesized ringback and hang-up tones.</summary>
    private void PlayTone(string tone)
    {
        if (_tonePlaying == tone && tone != "ended")
        {
            return;
        }
        _tonePlaying = tone;
        int gen = ++_toneGen;
        _toneUsedFile = false;
        try
        {
            string? asset = null;
            if (tone == "ring")
            {
                (bool silent, string? path) = Sounds.ResolveRingtone(_settings.Ringtone);
                if (silent)
                {
                    StopTone();
                    return;
                }
                asset = path;
            }
            EnsureTonePlayer();
            _tonePlayer!.Pause();
            _tonePlayer.Source = null;
            OnSpeaker(_tonePlayer);
            if (asset is not null && File.Exists(asset))
            {
                _toneUsedFile = true;
                Volatile.Write(ref _tonePlayingGen, gen);
                _tonePlayer.IsLoopingEnabled = tone != "ended";
                _tonePlayer.Source = MediaSource.CreateFromUri(new Uri(asset));
                _tonePlayer.Play();
                return;
            }
            PlaySynthesizedTone(tone, gen);
        }
        catch (Exception)
        {
            // No tone, then.
        }
    }

    private void EnsureTonePlayer()
    {
        if (_tonePlayer is not null)
        {
            return;
        }
        _tonePlayer = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Communications };
        _tonePlayer.CommandManager.IsEnabled = false;
        _tonePlayer.MediaFailed += (_, _) =>
        {
            int failedGen = Volatile.Read(ref _tonePlayingGen);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_toneGen == failedGen && _toneUsedFile && _tonePlaying.Length > 0)
                {
                    _toneUsedFile = false;
                    PlaySynthesizedTone(_tonePlaying, failedGen);
                }
            });
        };
    }

    private async void PlaySynthesizedTone(string tone, int gen)
    {
        try
        {
            byte[] wave = Tones.Make(tone);
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(wave.AsBuffer());
            stream.Seek(0);
            // Another tone (or none) was asked for meanwhile.
            if (_toneGen != gen || _tonePlayer is null)
            {
                return;
            }
            OnSpeaker(_tonePlayer);
            Volatile.Write(ref _tonePlayingGen, gen);
            _tonePlayer.IsLoopingEnabled = tone != "ended";
            _tonePlayer.Source = MediaSource.CreateFromStream(stream, "audio/wav");
            _tonePlayer.Play();
        }
        catch (Exception)
        {
            // No tone, then.
        }
    }

    private void StopTone()
    {
        _toneGen++;
        _tonePlaying = "";
        _toneUsedFile = false;
        try
        {
            _tonePlayer?.Pause();
            if (_tonePlayer is not null)
            {
                _tonePlayer.Source = null;
            }
        }
        catch (Exception)
        {
            // Already stopped.
        }
    }

    private void DisposeTonePlayer()
    {
        if (_tonePlaying.Length > 0 || _tonePlayer is null)
        {
            return;
        }
        try
        {
            _tonePlayer.Pause();
            _tonePlayer.Source = null;
            _tonePlayer.Dispose();
        }
        catch (Exception)
        {
        }
        _tonePlayer = null;
    }
}

/// <summary>
/// Built-in call and notification tones, drawn in memory as 44.1 kHz 16-bit
/// mono WAV: a warm acoustic chime for notifications and hang-ups, a gentle
/// bell arpeggio ringtone fallback, and the standard 425 Hz ITU-T ringback.
/// </summary>
internal static class Tones
{
    private const int Rate = 44_100;

    public static byte[] Make(string tone)
    {
        double[] samples = tone switch
        {
            "ring" => Ring(),
            "ringback" => Ringback(),
            "notify" => Notify(),
            _ => Ended(),
        };
        return Wav(samples);
    }

    private static double[] Notify()
    {
        var mix = new double[(int)(0.48 * Rate)];
        AddChime(mix, at: 0.00, length: 0.24, freq: 783.99, decay: 13.0, volume: 0.26);
        AddChime(mix, at: 0.085, length: 0.38, freq: 1046.50, decay: 8.5, volume: 0.30);
        return mix;
    }

    private static double[] Ring()
    {
        var mix = new double[(int)(3.0 * Rate)];
        foreach (double start in new[] { 0.0, 0.68 })
        {
            AddChime(mix, at: start + 0.00, length: 0.24, freq: 783.99, decay: 10.5, volume: 0.28);
            AddChime(mix, at: start + 0.13, length: 0.24, freq: 987.77, decay: 10.5, volume: 0.28);
            AddChime(mix, at: start + 0.26, length: 0.42, freq: 1174.66, decay: 7.0, volume: 0.32);
        }
        return mix;
    }

    private static double[] Ringback()
    {
        var mix = new double[(int)(5.0 * Rate)];
        AddSteady(mix, at: 0.0, length: 1.0, freq: 425.0, fade: 0.025, volume: 0.22);
        return mix;
    }

    private static double[] Ended()
    {
        var mix = new double[(int)(0.44 * Rate)];
        AddChime(mix, at: 0.00, length: 0.20, freq: 659.25, decay: 14.0, volume: 0.13);
        AddChime(mix, at: 0.10, length: 0.32, freq: 493.88, decay: 10.0, volume: 0.14);
        return mix;
    }

    /// <summary>An acoustic chime with soft attack and warm decaying overtones.</summary>
    private static void AddChime(double[] mix, double at, double length, double freq, double decay, double volume)
    {
        int start = (int)(at * Rate);
        int count = Math.Min((int)(length * Rate), mix.Length - start);
        for (int index = 0; index < count; index++)
        {
            double t = index / (double)Rate;
            double attack = Math.Min(1.0, t / 0.005);
            double tail = Math.Min(1.0, (length - t) / 0.020);
            double env = attack * tail * Math.Exp(-t * decay);
            double fundamental = Math.Sin(2.0 * Math.PI * freq * t);
            double second = Math.Sin(2.0 * Math.PI * freq * 2.0 * t) * Math.Exp(-t * decay * 0.8);
            double third = Math.Sin(2.0 * Math.PI * freq * 3.0 * t) * Math.Exp(-t * decay * 1.6);
            mix[start + index] += ((0.78 * fundamental) + (0.17 * second) + (0.05 * third)) * env * volume;
        }
    }

    /// <summary>A steady pure tone with raised-cosine fade-in and fade-out.</summary>
    private static void AddSteady(double[] mix, double at, double length, double freq, double fade, double volume)
    {
        int start = (int)(at * Rate);
        int count = Math.Min((int)(length * Rate), mix.Length - start);
        for (int index = 0; index < count; index++)
        {
            double t = index / (double)Rate;
            double left = length - t;
            double env = t < fade ? 0.5 * (1.0 - Math.Cos(Math.PI * t / fade))
                : left < fade ? 0.5 * (1.0 - Math.Cos(Math.PI * left / fade))
                : 1.0;
            mix[start + index] += Math.Sin(2.0 * Math.PI * freq * t) * env * volume;
        }
    }

    private static byte[] Wav(double[] samples)
    {
        int data = samples.Length * 2;
        using var stream = new MemoryStream(44 + data);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data);
        foreach (double sample in samples)
        {
            writer.Write((short)(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue));
        }
        writer.Flush();
        return stream.ToArray();
    }
}
