using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// Round video messages play in their own place, as on the phone: a click
/// plays one in its circle, another pauses it (NoteCircle.cs, which draws it).
/// One player moves to whichever is played.
/// </summary>
public sealed partial class MainWindow
{
    private readonly MediaPlayer _notePlayer = new();
    private Seeker _noteSeek = null!;
    private MediaPlayerElement? _noteElement;
    private MessageItem? _noteFor;
    private FrameworkElement? _noteCircle;
    private MediaSource? _noteSource;
    private DispatcherTimer? _noteTimer;
    /// <summary>The ring is being dragged: what plays waits for it.</summary>
    private bool _noteScrubbing;
    /// <summary>How fast round videos play; a voice message has its own.</summary>
    private double _noteRate = 1;
    private (string Chat, string Id)? _noteWhenReady;

    // Frames drawn into a picture, which a round Border cuts as it should
    // (a MediaPlayerElement draws on its own surface, which only takes a
    // square cut): Win2D copies each frame. Without it, the plain player.
    private Image? _noteView;
    private CanvasDevice? _noteDevice;
    private CanvasRenderTarget? _noteFrameTarget;
    private CanvasImageSource? _noteImage;
    private bool _noteFrameQueued;
    private bool _noteFramesFailed;

    private void BuildNotes()
    {
        _noteSeek = new Seeker(_notePlayer);
        _notePlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(ApplyNoteRate);
        // Not of the one before, which another has taken the place of.
        void Over(MediaPlayer player)
        {
            object? over = player.Source;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_noteSource is not null && Equals(_noteSource, over))
                {
                    StopNote();
                }
            });
        }
        _notePlayer.MediaEnded += (player, _) => Over(player);
        _notePlayer.MediaFailed += (player, _) => Over(player);
        _noteTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _noteTimer.Tick += (_, _) => NoteTick();
        HearOutside(_notePlayer, () => _noteFor, () => _noteScrubbing || _noteSeek.Busy, plays =>
        {
            if (plays)
            {
                StartNoteTimer();
            }
            else
            {
                _noteTimer.Stop();
            }
        });
        NoteCircle.Pressed += (message, circle) =>
        {
            if (!_selecting)
            {
                ToggleNote(message, circle);
            }
        };
        NoteCircle.Scrubbed += NoteScrubbed;
        NoteCircle.Stepped += NoteStepped;
    }

    private void ToggleNote(MessageItem message, FrameworkElement circle)
    {
        if (ReferenceEquals(_noteFor, message))
        {
            if (_noteSource is null)
            {
                // Still on its way: not wanted any more.
                StopNote();
            }
            else if (message.VoicePlaying)
            {
                PauseNote();
            }
            else
            {
                PauseOtherSounds();
                StopStickerSound();
                _notePlayer.Play();
                ApplyNoteRate();
                message.VoicePlaying = true;
                StartNoteTimer();
            }
            return;
        }
        StopNote();
        StopVoice();
        StopStickerSound();
        _noteFor = message;
        _noteCircle = circle;
        message.VoiceProgress = 0;
        message.VoiceTime = Format.Duration(0);
        message.VoiceSpeedText = SpeedText(_noteRate);
        bool here = message.MediaPath.Length > 0 && File.Exists(message.MediaPath);
        message.NoteWaiting = !here;
        message.NoteOpen = true;
        if (here)
        {
            PlayNote(message.MediaPath);
            return;
        }
        _noteWhenReady = (message.Chat, message.Id);
        Engine.GetMedia(message.Chat, message.Id);
    }

    private void PauseNote()
    {
        if (_noteFor is { VoicePlaying: true } message)
        {
            _notePlayer.Pause();
            _noteTimer?.Stop();
            message.VoicePlaying = false;
        }
    }

    private void PlayNote(string path)
    {
        if (_noteFor is not MessageItem message || _noteCircle is not FrameworkElement circle)
        {
            return;
        }
        FrameworkElement view = NoteView();
        Detach(view);
        if (!NoteCircle.Screen(circle, view))
        {
            StopNote();
            return;
        }
        _noteSeek.Forget();
        OnSpeaker(_notePlayer);
        MediaSession(_notePlayer, open: true);
        _noteSource = MediaSource.CreateFromUri(new Uri(path));
        _notePlayer.Source = _noteSource;
        _notePlayer.Play();
        Engine.MarkPlayed(message.Chat, message.Id);
        message.NoteWaiting = false;
        message.VoicePlaying = true;
        StartNoteTimer();
    }

    private void StartNoteTimer()
    {
        // Not for a window in the tray: SyncPlayingMarks starts it then.
        if (!_away)
        {
            _noteTimer?.Start();
        }
    }

    private void NoteTick()
    {
        if (_noteFor is not MessageItem message || _away)
        {
            _noteTimer?.Stop();
            return;
        }
        // Dragged, or on its way to a place: the player is still at the last.
        if (_noteScrubbing || _noteSeek.Busy)
        {
            return;
        }
        MediaPlaybackSession session = _notePlayer.PlaybackSession;
        ShowNoteAt(message, session.Position.TotalSeconds, session.Length().TotalSeconds);
    }

    private static void ShowNoteAt(MessageItem message, double at, double total)
    {
        message.VoiceProgress = total > 0 ? Math.Clamp(at / total * 100, 0, 100) : 0;
        string time = Format.Duration((long)at);
        if (message.VoiceTime != time)
        {
            message.VoiceTime = time;
        }
    }

    /// <summary>The ring dragged: the picture follows the hand, silent, and
    /// plays on from where it is let go if it was playing.</summary>
    private void NoteScrubbed(MessageItem message, double fraction, bool done)
    {
        if (!ReferenceEquals(_noteFor, message) || _noteSource is null)
        {
            _noteScrubbing = false;
            return;
        }
        if (!_noteScrubbing)
        {
            _noteScrubbing = true;
            _notePlayer.Pause();
        }
        SeekNote(message, fraction * _notePlayer.PlaybackSession.Length().TotalSeconds);
        if (done)
        {
            _noteScrubbing = false;
            if (message.VoicePlaying)
            {
                _notePlayer.Play();
            }
        }
    }

    private void NoteStepped(MessageItem message, double seconds)
    {
        if (ReferenceEquals(_noteFor, message) && _noteSource is not null && !_noteScrubbing)
        {
            // From where it is shown to be: the player may be on its way there.
            double total = _notePlayer.PlaybackSession.Length().TotalSeconds;
            SeekNote(message, (message.VoiceProgress / 100 * total) + seconds);
        }
    }

    private void SeekNote(MessageItem message, double to)
    {
        double total = _notePlayer.PlaybackSession.Length().TotalSeconds;
        if (total <= 0)
        {
            return;
        }
        // Not the very end, which would close it under the hand.
        to = Math.Clamp(to, 0, Math.Max(0, total - 0.05));
        ShowNoteAt(message, to, total);
        _noteSeek.To(to);
    }

    private void ApplyNoteRate()
    {
        if (_noteSource is not null)
        {
            SmoothRate.Set(_notePlayer, _noteRate, rewind: false);
        }
    }

    /// <summary>What shows the playing video: the drawn frames, or (when
    /// Win2D won't start) the plain player.</summary>
    private FrameworkElement NoteView()
    {
        if (!_noteFramesFailed)
        {
            try
            {
                _noteDevice ??= CanvasDevice.GetSharedDevice();
                if (_noteView is null)
                {
                    _noteView = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
                    _notePlayer.IsVideoFrameServerEnabled = true;
                    _notePlayer.VideoFrameAvailable += (_, _) =>
                    {
                        // Drawn on the window's thread, one frame at a time;
                        // with the window away, only heard.
                        if (!_noteFrameQueued && !_away)
                        {
                            _noteFrameQueued = true;
                            DispatcherQueue.TryEnqueue(DrawNoteFrame);
                        }
                    };
                }
                _noteView.Source = null;
                return _noteView;
            }
            catch (Exception)
            {
                _noteFramesFailed = true;
                _notePlayer.IsVideoFrameServerEnabled = false;
            }
        }
        if (_noteElement is null)
        {
            _noteElement = new MediaPlayerElement
            {
                AreTransportControlsEnabled = false,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 1.06, ScaleY = 1.06 },
            };
            _noteElement.SetMediaPlayer(_notePlayer);
        }
        return _noteElement;
    }

    private void DrawNoteFrame()
    {
        _noteFrameQueued = false;
        if (_quitting || _noteView is null || _noteFor is null || _notePlayer.Source is null)
        {
            return;
        }
        try
        {
            _noteDevice ??= CanvasDevice.GetSharedDevice();
            MediaPlaybackSession session = _notePlayer.PlaybackSession;
            uint width = session.NaturalVideoWidth;
            uint height = session.NaturalVideoHeight;
            if (width == 0 || height == 0)
            {
                return;
            }
            if (_noteFrameTarget is null || _noteFrameTarget.SizeInPixels.Width != width || _noteFrameTarget.SizeInPixels.Height != height)
            {
                _noteFrameTarget?.Dispose();
                _noteFrameTarget = new CanvasRenderTarget(_noteDevice, width, height, 96);
                _noteImage = new CanvasImageSource(_noteDevice, width, height, 96);
                _noteView.Source = _noteImage;
            }
            // The picture is emptied when a note stops: the next one shows
            // in it again (else only its sound plays).
            if (!ReferenceEquals(_noteView.Source, _noteImage))
            {
                _noteView.Source = _noteImage;
            }
            _notePlayer.CopyFrameToVideoSurface(_noteFrameTarget);
            double padX = width * 0.03;
            double padY = height * 0.03;
            var srcRect = new Windows.Foundation.Rect(padX, padY, width - padX * 2.0, height - padY * 2.0);
            var dstRect = new Windows.Foundation.Rect(0, 0, width, height);
            using CanvasDrawingSession session2 = _noteImage!.CreateDrawingSession(Microsoft.UI.Colors.Transparent);
            session2.DrawImage(_noteFrameTarget, dstRect, srcRect);
        }
        catch (Exception error)
        {
            // A frame missed (the device was lost): release and let the next frame recreate.
            _noteFrameTarget?.Dispose();
            _noteFrameTarget = null;
            _noteImage = null;
            if (_noteDevice is not null && _noteDevice.IsDeviceLost(error.HResult))
            {
                try
                {
                    _noteDevice.RaiseDeviceLost();
                }
                catch (Exception)
                {
                }
                _noteDevice = null;
            }
        }
    }

    /// <summary>Stops the one that plays, and its circle is as it was.</summary>
    private void StopNote()
    {
        _noteTimer?.Stop();
        SmoothRate.Stop(_notePlayer);
        _notePlayer.Pause();
        MediaSource? played = _noteSource;
        _noteSource = null;
        _notePlayer.Source = null;
        played?.Dispose();
        _noteSeek.Forget();
        _noteScrubbing = false;
        MediaSession(_notePlayer, open: false);
        if (_noteElement is not null)
        {
            Detach(_noteElement);
        }
        if (_noteView is not null)
        {
            Detach(_noteView);
            _noteView.Source = null;
        }
        _noteFrameTarget?.Dispose();
        _noteFrameTarget = null;
        _noteImage = null;
        if (_noteFor is MessageItem message)
        {
            // Closed first: the ring goes with what it had.
            message.NoteOpen = false;
            message.NoteWaiting = false;
            message.VoicePlaying = false;
            message.VoiceProgress = 0;
            message.VoiceTime = "";
        }
        _noteFor = null;
        _noteCircle = null;
        _noteWhenReady = null;
    }

    private static void Detach(FrameworkElement element)
    {
        if (VisualTreeHelper.GetParent(element) is Panel parent)
        {
            parent.Children.Remove(element);
        }
    }

    private void NoteMediaArrived(string chat, string id, string path)
    {
        if (_noteWhenReady is (string waitingChat, string waitingId) && waitingChat == chat && waitingId == id)
        {
            _noteWhenReady = null;
            if (_away)
            {
                // The window went meanwhile: no voice out of nowhere.
                StopNote();
                return;
            }
            PlayNote(path);
        }
    }

    private void NoteMediaFailed(string chat, string id)
    {
        if (_noteWhenReady is (string waitingChat, string waitingId) && waitingChat == chat && waitingId == id)
        {
            StopNote();
        }
    }
}
