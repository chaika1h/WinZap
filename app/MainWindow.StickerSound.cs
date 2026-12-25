using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// Sound stickers, as WhatsApp plays them: silent until their mark is
/// clicked, then the sound plays once while the sticker plays along;
/// clicking again stops it. The sound is fetched beside the sticker, so a
/// click plays it at once. One player for all of them.
/// </summary>
public sealed partial class MainWindow
{
    private MediaPlayer? _stickerPlayer;
    private MessageItem? _soundFor;
    private (string Chat, string Id)? _soundWhenReady;
    /// <summary>The sound currently on the player, and whether it is still opening.</summary>
    private MediaSource? _soundActive;
    private MediaSource? _soundOpening;

    private MediaPlayer StickerPlayer()
    {
        if (_stickerPlayer is null)
        {
            // A sticker's few seconds aren't media to show in Windows'
            // volume flyout or to pause from the keyboard.
            _stickerPlayer = new MediaPlayer { AutoPlay = false };
            _stickerPlayer.CommandManager.IsEnabled = false;
            _stickerPlayer.MediaOpened += (player, _) =>
            {
                object? opened = player.Source;
                DispatcherQueue.TryEnqueue(() => StickerSoundOpened(opened));
            };
            _stickerPlayer.MediaEnded += (player, _) =>
            {
                object? ended = player.Source;
                DispatcherQueue.TryEnqueue(() => StickerSoundEnded(ended));
            };
            _stickerPlayer.MediaFailed += (player, _) =>
            {
                object? failed = player.Source;
                DispatcherQueue.TryEnqueue(() => StickerSoundPlaybackFailed(failed));
            };
        }
        return _stickerPlayer;
    }

    /// <summary>The speaker on a sound sticker was clicked.</summary>
    private void ToggleStickerSound(MessageItem message)
    {
        if (ReferenceEquals(_soundFor, message))
        {
            StopStickerSound();
            return;
        }
        StopStickerSound();
        PauseOtherSounds();
        _soundFor = message;
        message.SoundPlaying = true;
        UpdateCardSpeaker();
        if (message.SoundPath.Length > 0 && File.Exists(message.SoundPath))
        {
            PlayStickerSound(message.SoundPath);
            return;
        }
        // Not here yet (or not fetched when it came on screen): asked for,
        // and played when it comes, unless it was stopped meanwhile.
        _soundWhenReady = (message.Chat, message.Id);
        message.SoundRequested = true;
        Engine.GetStickerSound(message.Chat, message.Id);
    }

    /// <summary>The sound is opened first and started once it is ready,
    /// with the sticker from its first frame, here and on the sticker card,
    /// so the two keep in step (started on the click, the picture ran ahead
    /// of a sound still opening or downloading).</summary>
    private void PlayStickerSound(string path)
    {
        MediaPlayer player = StickerPlayer();
        OnSpeaker(player);
        MediaSource? previous = _soundActive;
        MediaSource next = MediaSource.CreateFromUri(new Uri(path));
        _soundActive = next;
        _soundOpening = next;
        player.Source = next;
        previous?.Dispose();
    }

    private void StickerSoundOpened(object? opened)
    {
        // Use Equals (not ReferenceEquals) because CsWinRT may project
        // player.Source (IMediaPlaybackSource) as a distinct RCW for the same COM object.
        if (opened is null || !Equals(_soundOpening, opened)
            || _soundFor is not MessageItem message || _stickerPlayer is not MediaPlayer player)
        {
            return;
        }
        _soundOpening = null;
        message.SoundStarted(player.PlaybackSession.NaturalDuration);
        UpdateCardSpeaker();
        if (ReferenceEquals(_stickerFor, message))
        {
            _stickerAnim?.Restart();
        }
        player.Play();
    }

    private void StickerSoundEnded(object? ended)
    {
        if (_soundActive is not null && ended is not null && Equals(_soundActive, ended))
        {
            StopStickerSound();
        }
    }

    private void StickerSoundPlaybackFailed(object? failed)
    {
        if (_soundFor is not null && _soundActive is not null && failed is not null && Equals(_soundActive, failed))
        {
            StopStickerSound();
            Toast(Strings.T("Couldn't play this sticker's sound"), ToastKind.Error);
        }
    }

    /// <summary>A voice message or video note playing pauses, as a second
    /// sound over it would only muddle both.</summary>
    private void PauseOtherSounds()
    {
        PauseVoiceIfPlaying();
        PauseNote();
        StopSoundPreview();
    }

    private void StopStickerSound()
    {
        _soundWhenReady = null;
        _soundOpening = null;
        MediaSource? previous = _soundActive;
        _soundActive = null;
        if (_stickerPlayer is not null)
        {
            _stickerPlayer.Pause();
            _stickerPlayer.Source = null;
        }
        previous?.Dispose();
        if (_soundFor is MessageItem message)
        {
            message.SoundPlaying = false;
        }
        _soundFor = null;
        UpdateCardSpeaker();
    }

    private void DisposeStickerPlayer()
    {
        StopStickerSound();
        _stickerPlayer?.Dispose();
        _stickerPlayer = null;
    }

    /// <summary>A sticker's sound came: kept on its message (in the open
    /// chat and one kept in memory), and played if it was clicked.</summary>
    private void StickerSoundArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        string id = json.GetProperty("id").GetString() ?? "";
        string path = json.GetProperty("path").GetString() ?? "";
        foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id))
        {
            message.SoundPath = path;
        }
        if (_soundWhenReady is (string waitingChat, string waitingId) && waitingChat == chat && waitingId == id)
        {
            _soundWhenReady = null;
            if (_away)
            {
                // The window went meanwhile: no sound out of nowhere.
                StopStickerSound();
            }
            else if (_soundFor is not null)
            {
                if (path.Length > 0 && File.Exists(path))
                {
                    PlayStickerSound(path);
                }
                else
                {
                    StopStickerSound();
                    Toast(Strings.T("Couldn't play this sticker's sound"), ToastKind.Error);
                }
            }
        }
    }

    /// <summary>A sticker's sound couldn't be had: said only when it was
    /// clicked (one fetched as it came on screen just isn't there yet).</summary>
    private void StickerSoundFailed(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        string id = json.GetProperty("id").GetString() ?? "";
        if (_soundWhenReady is (string waitingChat, string waitingId) && waitingChat == chat && waitingId == id)
        {
            StopStickerSound();
            Toast(Strings.T("Couldn't play this sticker's sound"), ToastKind.Error);
        }
    }
}
