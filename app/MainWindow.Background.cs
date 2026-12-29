using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// WinZap out of sight (in the tray, or minimized for a minute) only has to
/// bring notifications and keep read and unread in step with the phone, as
/// WhatsApp's own app does in efficiency mode. The engine stays connected
/// for that; the window lets go of everything only the eye needs (the open
/// chat's messages and pictures, the chats kept in memory, decoded profile
/// pictures, GIFs), Windows runs WinZap in efficiency mode, and the memory
/// it no longer uses goes back to Windows. Shown again, it opens the chat
/// that was open, at its end.
/// </summary>
public sealed partial class MainWindow
{
    private volatile bool _inBackground;
    private DispatcherTimer? _backgroundTimer;
    /// <summary>The chat open when WinZap went to the background, and the
    /// message being answered in it.</summary>
    private ChatItem? _backgroundChat;
    private MessageItem? _backgroundReply;
    private MessageItem? _backgroundEdit;
    private string _backgroundEdited = "";

    private static readonly TimeSpan HiddenBeforeBackground = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinimizedBeforeBackground = TimeSpan.FromSeconds(60);

    private void WatchBackground()
    {
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidVisibilityChange || args.DidPresenterChange)
            {
                BackgroundSoon();
            }
        };
    }

    private bool WindowHidden => _quitting || AppWindow is null || !AppWindow.IsVisible;

    private bool WindowAway => WindowHidden
        || Overlapped is { State: OverlappedPresenterState.Minimized };

    /// <summary>The window went away or came back.</summary>
    private void BackgroundSoon()
    {
        if (_quitting)
        {
            _backgroundTimer?.Stop();
            return;
        }
        _away = WindowAway;
        _photoMaker?.Seen(!_away);
        if (!_away)
        {
            _backgroundTimer?.Stop();
            LeaveBackground();
            SyncMovingPictures();
            SyncPlayingMarks();
            TakeRecording();
            return;
        }
        if (WindowHidden)
        {
            HoldRecording();
        }
        SyncMovingPictures();
        SyncPlayingMarks();
        if (_inBackground || !_settings.BackgroundEfficiency)
        {
            return;
        }
        if (_backgroundTimer is null)
        {
            _backgroundTimer = new DispatcherTimer();
            _backgroundTimer.Tick += (_, _) =>
            {
                _backgroundTimer.Stop();
                if (_quitting || !WindowAway || _inBackground)
                {
                    return;
                }
                if (SomethingPlays())
                {
                    // A voice message or active call with the window away: later.
                    _backgroundTimer.Start();
                    return;
                }
                EnterBackground();
            };
        }
        _backgroundTimer.Interval = WindowHidden ? HiddenBeforeBackground : MinimizedBeforeBackground;
        _backgroundTimer.Stop();
        _backgroundTimer.Start();
    }

    /// <summary>In the tray or minimized, as last told (<see cref="BackgroundSoon"/>).</summary>
    private bool _away;

    /// <summary>Whether what moves by itself has anyone to move for: WinZap
    /// in front, not merely open.</summary>
    private bool InFront => _windowActive && !_away && !WindowHidden && !_inBackground;

    /// <summary>GIFs and the sticker or GIF on its card move only while they
    /// are seen: out of sight they kept decoding and drawing, and kept the
    /// processor busy.</summary>
    private void SyncMovingPictures()
    {
        bool front = InFront;
        GifPlayer.SetPaused(!front || ChatCovered || ChatView.Visibility != Visibility.Visible);
        SetCardGifPaused(!front);
        if (front)
        {
            ReplayCardSticker();
        }
    }

    /// <summary>A voice message, a video note or a video goes on sounding
    /// with the window away; its line, ring and picture, drawn for every
    /// frame of a window nobody sees, wait for the window.</summary>
    private void SyncPlayingMarks()
    {
        if (_away)
        {
            StopVoiceFrames();
            _noteTimer?.Stop();
            return;
        }
        if (_voiceFor is { VoicePlaying: true } && _voicePlayer.Source is not null && !_voiceFramesOn)
        {
            StartVoiceFrames();
        }
        if (_noteFor is { VoicePlaying: true })
        {
            _noteTimer?.Start();
        }
        if (_viewerOpen)
        {
            StartVideoFrames();
        }
    }

    private bool SomethingPlays() =>
        _callWindow is { Ended: false }
        // What is about to be sent, or is open over the chat, waits with its chat.
        || _sendScreen is not null
        || _viewerOpen
        || PdfOpen
        || MediaWindowOpen
        || (_recordingActive && !_recordPaused)
        || new[] { _voicePlayer, _notePlayer, _player }.Any(player =>
            player.Source is not null && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);

    private void EnterBackground()
    {
        _inBackground = true;
        NoteMemory("going out of sight");
        Engine.SetBackground(true);
        SyncMovingPictures();
        _popupTimer?.Stop();
        // The open chat lets go of its messages; it opens again when the
        // window comes back.
        if (_open is not null)
        {
            _backgroundChat = _open;
            _backgroundReply = _replyTo;
            _backgroundEdit = _editing;
            _backgroundEdited = Composer.Text;
            CloseChat();
        }
        // CloseChat and AppWindow.Changed schedule a trim 20 s out; we do the
        // deep trim right below, so don't wake the process up again for a second.
        _trimTimer?.Stop();
        DropStickerCard();
        DropThread();
        DropKeptChats();
        ClearDetailsCache();
        ClearStripCache();
        ReleasePictures();
        ReleaseGifs();
        DropRows();
        ReleaseDoodles();
        _noteDevice = null;
        DisposeStickerPlayer();
        DisposeRecordPreviewPlayer();
        DisposeTonePlayer();
        VoiceTranscriber.SetBackground(true);
        Efficiency.Set(true);
        // Once the clean-up has settled: collected, and handed back.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_inBackground)
            {
                return;
            }
            Trim(deep: true);
        });
    }

    private void LeaveBackground()
    {
        if (!_inBackground)
        {
            return;
        }
        _inBackground = false;
        VoiceTranscriber.SetBackground(false);
        Efficiency.Set(false);
        Engine.SetBackground(false);
        SyncMovingPictures();
        if (_windowActive)
        {
            WatchPopups();
        }
        if (_wallpaper is not null)
        {
            PaintWallpaper(_wallpaper);
        }
        PaintPreview(animate: false);
        ChatItem? chat = _backgroundChat;
        MessageItem? reply = _backgroundReply;
        MessageItem? edit = _backgroundEdit;
        _backgroundChat = null;
        _backgroundReply = null;
        _backgroundEdit = null;
        // A notification may have opened another chat meanwhile.
        if (chat is not null && _open is null)
        {
            OpenConversation(chat);
            if (edit is not null && edit.Chat == chat.Id)
            {
                StartEdit(edit);
                // As far as it had got.
                _composerPlaced = _backgroundEdited;
                Composer.Text = _backgroundEdited;
                Composer.SelectionStart = Composer.Text.Length;
            }
            else if (reply is not null && reply.Chat == chat.Id)
            {
                StartReply(reply);
            }
        }
    }

    /// <summary>The chats kept in memory to come back to (MainWindow.ChatCache.cs).</summary>
    private void DropKeptChats()
    {
        _keptChats.Clear();
        _keptOrder.Clear();
    }

    /// <summary>Every decoded bubble picture and profile picture let go;
    /// each is decoded again where it is shown next.</summary>
    private void ReleasePictures()
    {
        foreach (MessageItem message in _pictured)
        {
            message.UnloadVisuals();
        }
        _pictured.Clear();
        _picturedAt.Clear();
        _hiResCache.Clear();
        _hiResOrder.Clear();
        _pictureCache.Clear();
        _pictureOrder.Clear();
        _stickerPictures.Clear();
        _stickerPictureOrder.Clear();
        _senderAvatars.Clear();
        ClearTypingAvatars();
        InfoGlow.Clear();
        ClearDocPreviews();
    }
}
