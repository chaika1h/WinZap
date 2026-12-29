using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Capture;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage;

namespace WinZap;

/// <summary>
/// Voice messages: played in their bubble (and seamlessly across chats via a
/// floating mini-player bar), and recorded from the microphone button with a
/// live amplitude waveform, pause-and-listen preview, and View-Once toggle.
/// </summary>
public sealed partial class MainWindow
{
    private readonly MediaPlayer _voicePlayer = new();
    /// <summary>The speed voice messages play at, kept from one to the next
    /// as WhatsApp does: 1×, 1.5× or 2×.</summary>
    private double _voiceRate = 1;
    private MessageItem? _voiceFor;
    private string _voiceChatName = "";
    /// <summary>A voice message waiting for its download to play.</summary>
    private (string Chat, string Id)? _voiceWhenReady;

    // Cross-chat mini-player bar.
    private Border _voiceMiniBar = null!;
    private PathIcon _voiceMiniPlayGlyph = null!;
    private TextBlock _voiceMiniTitle = null!;
    private ProgressBar _voiceMiniProgress = null!;
    private TextBlock _voiceMiniTime = null!;
    private Button _voiceMiniSpeed = null!;

    // Recording controls.
    private Button _micButton = null!;
    private Grid _recordBar = null!;
    private TextBlock _recordTime = null!;
    private Border _recordDot = null!;
    private RecordWave _recordWave = null!;
    private Storyboard? _recordPulse;
    private Button _recordPreviewBtn = null!;
    private PathIcon _recordPreviewGlyph = null!;
    private PathIcon _recordPauseGlyph = null!;
    private ToggleButton _recordViewOnce = null!;
    private MediaCapture? _capture;
    private MediaPlayer? _recordPreviewPlayer;
    private bool _recordPreviewPlaying;
    private bool _recordPaused;
    private bool _recordingActive;
    /// <summary>The microphone is being opened: for a recording, or to go on
    /// with one.</summary>
    private bool _recordStarting;
    private readonly List<string> _recordSegments = [];
    private string _recordCurrentSegment = "";
    private string _recordPath = "";
    private string _recordPreviewPath = "";
    private DateTime _recordStarted;
    private TimeSpan _recordPausedFor;
    private DateTime? _recordPausedAt;
    private DispatcherTimer? _recordTimer;
    private readonly List<FrameworkElement> _hiddenWhileRecording = [];

    private void BuildVoice()
    {
        _voicePlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(VoiceEnded);
        _voicePlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(VoiceOpened);
        HearOutside(_voicePlayer, () => _voiceFor, () => _voiceScrubbing || _voiceDecoding is not null, plays =>
        {
            if (plays)
            {
                StartVoiceFrames();
            }
            else
            {
                StopVoiceFrames();
            }
            UpdateVoiceMiniBar();
        });
        Waveform.Scrubbed += VoiceScrubbed;
        BuildNotes();
        _voicePlayer.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_voiceFor is not null)
            {
                _voiceFor.VoiceTime = Strings.T("Can't play this");
            }
            StopVoice(keepTime: true);
        });

        // Cross-chat floating voice mini-player docked below the chat header.
        _voiceMiniPlayGlyph = FluentIcons.Sign(FluentIcons.Pause, 16);
        var miniPlay = new Button
        {
            Content = _voiceMiniPlayGlyph,
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(miniPlay, Strings.T("Play or pause"));
        miniPlay.Click += (_, _) =>
        {
            if (_voiceFor is not null)
            {
                ToggleVoice(_voiceFor);
            }
        };

        _voiceMiniTitle = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        _voiceMiniProgress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 3, Margin = new Thickness(0, 3, 0, 0) };
        var miniCenter = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        miniCenter.Children.Add(_voiceMiniTitle);
        miniCenter.Children.Add(_voiceMiniProgress);
        Cursors.Clickable(miniCenter);
        miniCenter.Tapped += (_, _) =>
        {
            if (_voiceFor is MessageItem playing)
            {
                string targetChat = playing.Chat;
                string targetId = playing.Id;
                if (_open?.Id != targetChat)
                {
                    OpenChatById(targetChat, _voiceChatName);
                }
                if (targetId.Length > 0)
                {
                    JumpToMessage(targetId);
                }
            }
        };

        _voiceMiniTime = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 36,
            TextAlignment = TextAlignment.Right,
        };

        _voiceMiniSpeed = new Button
        {
            Content = SpeedText(_voiceRate),
            Padding = new Thickness(8, 2, 8, 2),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(12),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(_voiceMiniSpeed, Strings.T("Playback speed"));
        _voiceMiniSpeed.Click += (_, _) =>
        {
            if (_voiceFor is not null)
            {
                CycleVoiceSpeed(_voiceFor);
            }
        };

        var miniClose = new Button
        {
            Content = FluentIcons.Sign(FluentIcons.Dismiss, 16),
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(miniClose, Strings.T("Stop"));
        miniClose.Click += (_, _) => StopVoice();

        var miniGrid = new Grid { ColumnSpacing = 10 };
        miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        miniGrid.Children.Add(miniPlay);
        Grid.SetColumn(miniCenter, 1);
        miniGrid.Children.Add(miniCenter);
        Grid.SetColumn(_voiceMiniTime, 2);
        miniGrid.Children.Add(_voiceMiniTime);
        Grid.SetColumn(_voiceMiniSpeed, 3);
        miniGrid.Children.Add(_voiceMiniSpeed);
        Grid.SetColumn(miniClose, 4);
        miniGrid.Children.Add(miniClose);

        _voiceMiniBar = new Border
        {
            Padding = new Thickness(16, 6, 12, 6),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            Visibility = Visibility.Collapsed,
            Child = miniGrid,
        };
        InsertConversationRow(_voiceMiniBar, 1);

        // The microphone, where the send button is while there is nothing to send.
        _micButton = new Button
        {
            Content = FluentIcons.Sign(FluentIcons.Mic, 20),
            VerticalAlignment = VerticalAlignment.Bottom,
            Style = Res<Style>("AccentButtonStyle"),
            AllowFocusOnInteraction = false,
        };
        ToolTipService.SetToolTip(_micButton, Strings.T("Record a voice message"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_micButton, Strings.T("Record a voice message"));
        _micButton.Click += (_, _) => _ = StartRecordingAsync();
        // The one it changes places with.
        SendButton.Content = FluentIcons.Sign(FluentIcons.Send, 20);
        Grid.SetRow(_micButton, Grid.GetRow(SendButton));
        Grid.SetColumn(_micButton, Grid.GetColumn(SendButton));
        ComposerArea.Children.Add(_micButton);
        Composer.TextChanged += (_, _) =>
        {
            ShowMicOrSend();
            OurTyping();
        };
        ShowMicOrSend();

        // While recording: discard, red dot, time, live waveform / preview play, view-once (1), pause/resume, send.
        _recordBar = new Grid
        {
            ColumnSpacing = 8,
            Visibility = Visibility.Collapsed,
            Background = Res<Brush>("LayerFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorBaseBrush"),
        };
        for (int column = 0; column < 8; column++)
        {
            _recordBar.ColumnDefinitions.Add(new ColumnDefinition { Width = column == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }
        AddBarButton(_recordBar, 0, FluentIcons.Delete, Strings.T("Discard"), () => _ = StopRecordingAsync(send: false));

        _recordDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_recordDot, 1);
        _recordBar.Children.Add(_recordDot);

        _recordTime = new TextBlock
        {
            Text = "0:00",
            VerticalAlignment = VerticalAlignment.Center,
            Style = Res<Style>("BodyTextBlockStyle"),
            MinWidth = 38,
        };
        // Every digit as wide: the time doesn't shake as it runs.
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_recordTime, FontNumeralAlignment.Tabular);
        Grid.SetColumn(_recordTime, 2);
        _recordBar.Children.Add(_recordTime);

        // The bars, the view-once switch and send: in the chat's own colour,
        // as the composer's send and microphone are.
        _recordWave = new RecordWave(ChatAccent.Fill);
        _recordWave.View.Margin = new Thickness(4, 0, 4, 0);
        Grid.SetColumn(_recordWave.View, 3);
        _recordBar.Children.Add(_recordWave.View);

        // Listen preview button (appears when recording is paused).
        _recordPreviewGlyph = FluentIcons.Sign(FluentIcons.Play);
        _recordPreviewBtn = new Button
        {
            Content = _recordPreviewGlyph,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(_recordPreviewBtn, Strings.T("Listen before sending"));
        _recordPreviewBtn.Click += (_, _) => ToggleRecordPreview();
        Grid.SetColumn(_recordPreviewBtn, 4);
        _recordBar.Children.Add(_recordPreviewBtn);

        // View-once (1) toggle button.
        _recordViewOnce = new ToggleButton
        {
            Content = new TextBlock { Text = "1", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _recordViewOnce.Resources["ToggleButtonBackgroundChecked"] = ChatAccent.Fill;
        _recordViewOnce.Resources["ToggleButtonBackgroundCheckedPointerOver"] = ChatAccent.FillHover;
        _recordViewOnce.Resources["ToggleButtonBackgroundCheckedPressed"] = ChatAccent.FillPressed;
        ToolTipService.SetToolTip(_recordViewOnce, Strings.T("View once"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_recordViewOnce, Strings.T("View once"));
        Grid.SetColumn(_recordViewOnce, 5);
        _recordBar.Children.Add(_recordViewOnce);

        var pause = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _recordPauseGlyph = FluentIcons.Sign(FluentIcons.Pause);
        pause.Content = _recordPauseGlyph;
        ToolTipService.SetToolTip(pause, Strings.T("Pause or resume"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pause, Strings.T("Pause or resume recording"));
        pause.Click += (_, _) => _ = TogglePauseRecordingAsync();
        Grid.SetColumn(pause, 6);
        _recordBar.Children.Add(pause);

        var send = new Button
        {
            Content = FluentIcons.Sign(FluentIcons.Send),
            Style = Res<Style>("AccentButtonStyle"),
            // Round, as the composer's own send.
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(17),
            VerticalAlignment = VerticalAlignment.Center,
        };
        InChatColour(send);
        ToolTipService.SetToolTip(send, Strings.T("Send"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(send, Strings.T("Send the voice message"));
        send.Click += (_, _) => _ = StopRecordingAsync(send: true);
        Grid.SetColumn(send, 7);
        _recordBar.Children.Add(send);

        Grid.SetRow(_recordBar, Grid.GetRow(Composer));
        Grid.SetColumnSpan(_recordBar, Math.Max(1, ComposerArea.ColumnDefinitions.Count));
        ComposerArea.Children.Add(_recordBar);
    }

    private void ShowMicOrSend()
    {
        bool empty = Composer.Text.Trim().Length == 0;
        Button shown = empty ? _micButton : SendButton;
        bool swapped = shown.Visibility == Visibility.Collapsed;
        _micButton.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SendButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        // The two are the same circle: only the sign in it changes.
        if (swapped && shown.Content is FrameworkElement sign)
        {
            Motion.PopIn(sign);
        }
    }

    // --- playing & cross-chat mini-player -------------------------------------

    /// <summary>Updates the cross-chat voice mini-player whenever the open chat
    /// or voice playback state changes.</summary>
    private void UpdateVoiceMiniBar()
    {
        if (_voiceMiniBar is null)
        {
            return;
        }
        bool show = _voiceFor is not null && _open is not null && _open.Id != _voiceFor.Chat;
        if (!show)
        {
            Motion.Leave(_voiceMiniBar, distance: -6);
        }
        else if (_voiceMiniBar.Visibility == Visibility.Collapsed || Motion.Leaving(_voiceMiniBar))
        {
            // From under the chat's header, which it hangs from.
            _voiceMiniBar.Visibility = Visibility.Visible;
            Motion.SlideUp(_voiceMiniBar, distance: -8);
        }
        if (_voiceFor is MessageItem playing)
        {
            Motion.Glyph(_voiceMiniPlayGlyph, playing.VoicePlaying ? FluentIcons.Pause : FluentIcons.Play);
            string who = playing.FromMe ? Strings.T("You") : (playing.SenderName.Length > 0 ? playing.SenderName : _voiceChatName);
            _voiceMiniTitle.Text = _voiceChatName.Length > 0 && who != _voiceChatName ? $"{who} · {_voiceChatName}" : who;
            _voiceMiniProgress.Value = playing.VoiceProgress;
            _voiceMiniTime.Text = playing.VoiceTime.Length > 0 ? playing.VoiceTime : Format.Duration(playing.Duration);
            _voiceMiniSpeed.Content = SpeedText(_voiceRate);
        }
    }

    /// <summary>When returning to the chat whose voice message is still playing,
    /// re-binds live playback state to the visible bubble item. One played in
    /// an open thread stays that one's.</summary>
    private void SyncPlayingVoiceItem()
    {
        if (_voiceFor is null || _open?.Id != _voiceFor.Chat || (ThreadShown && _threadItems.Contains(_voiceFor)))
        {
            UpdateVoiceMiniBar();
            return;
        }
        MessageItem? match = Messages.FirstOrDefault(m => m.Chat == _voiceFor.Chat && m.Id == _voiceFor.Id);
        if (match is not null && !ReferenceEquals(match, _voiceFor))
        {
            match.VoiceActive = _voiceFor.VoiceActive;
            match.VoicePlaying = _voiceFor.VoicePlaying;
            match.VoiceProgress = _voiceFor.VoiceProgress;
            match.VoiceTime = _voiceFor.VoiceTime;
            match.VoiceSpeedText = _voiceFor.VoiceSpeedText;
            _voiceFor = match;
        }
        UpdateVoiceMiniBar();
    }

    /// <summary>Paused or played with the keyboard's button, a headset's or
    /// Windows' own: the player does so by itself, and the bubble follows it.</summary>
    /// <param name="busy">It stops and goes on for a moment, for something done here.</param>
    private void HearOutside(MediaPlayer player, Func<MessageItem?> of, Func<bool> busy, Action<bool> changed)
    {
        async void Follow()
        {
            // It says so of our own too, on its way from one to the other.
            await Task.Delay(200);
            if (busy() || player.Source is null || of() is not MessageItem message)
            {
                return;
            }
            bool? plays = player.PlaybackSession.PlaybackState switch
            {
                MediaPlaybackState.Playing => true,
                MediaPlaybackState.Paused => false,
                _ => null,
            };
            if (plays is bool now && now != message.VoicePlaying)
            {
                message.VoicePlaying = now;
                changed(now);
            }
        }
        player.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(Follow);
    }

    /// <summary>The play button in a voice message's bubble.</summary>
    private void ToggleVoice(MessageItem message)
    {
        if (ReferenceEquals(_voiceFor, message) && _voiceDecoding is not null)
        {
            StopVoice(keepTime: true);
            return;
        }
        if (ReferenceEquals(_voiceFor, message) && _voicePlayer.Source is not null)
        {
            if (message.VoicePlaying)
            {
                _voicePlayer.Pause();
                message.VoicePlaying = false;
                StopVoiceFrames();
            }
            else
            {
                PauseNote();
                StopStickerSound();
                _voicePlayer.Play();
                ApplyVoiceRate();
                message.VoicePlaying = true;
                StartVoiceFrames();
            }
            UpdateVoiceMiniBar();
            return;
        }
        StopVoice();
        StopNote();
        StopStickerSound();
        _voiceFor = message;
        _voiceChatName = _allChats.FirstOrDefault(c => c.Id == message.Chat)?.Name ?? _open?.Name ?? "";
        if (message.MediaPath.Length > 0 && File.Exists(message.MediaPath))
        {
            PlayVoice(message, message.MediaPath);
            return;
        }
        message.VoiceTime = Strings.T("Downloading…");
        _voiceWhenReady = (message.Chat, message.Id);
        Engine.GetMedia(message.Chat, message.Id);
        UpdateVoiceMiniBar();
    }

    private string? _voiceDecoding;
    /// <summary>What the player has open: its file is let go of with it.</summary>
    private MediaSource? _voiceSource;

    private void PlayVoice(MessageItem message, string path)
    {
        _voiceFor = message;
        // "Played" to who sent it; the engine skips our own, except in the
        // chat with ourselves.
        Engine.MarkPlayed(message.Chat, message.Id);
        message.Heard = true;
        if (!path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            string wav = Path.ChangeExtension(path, ".play.wav");
            if (File.Exists(wav))
            {
                path = wav;
            }
            else
            {
                _voiceDecoding = path;
                message.VoicePlaying = true;
                message.VoiceActive = true;
                message.VoiceSpeedText = SpeedText(_voiceRate);
                Engine.VoiceAudio(path);
                UpdateVoiceMiniBar();
                return;
            }
        }
        StartVoicePlayer(message, path);
    }

    private readonly Dictionary<(string Chat, string Id), MessageItem> _transcribeWaitingMedia = new();
    private readonly Dictionary<string, MessageItem> _transcribeWaitingWav = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those being written out because somebody asked, each with the
    /// bubble it was asked at last: a chat let go of and opened again has
    /// others for the same messages.</summary>
    private readonly Dictionary<(string Chat, string Id), MessageItem> _transcribing = new();

    /// <summary>What came of it, in the bubble that waits for it; false when
    /// nothing does any more (logged out meanwhile).</summary>
    private bool Transcribed(MessageItem message, string text, bool words)
    {
        if (!_transcribing.Remove((message.Chat, message.Id), out MessageItem? asked))
        {
            return false;
        }
        if (words)
        {
            ShowAutoTranscript(message.Chat, message.Id, text);
        }
        if (asked.VoiceTranscribing)
        {
            asked.CompleteVoiceTranscript(text, animateWords: words);
        }
        return true;
    }

    /// <summary>Messages that are gone: what they said isn't kept, nor when it
    /// is only being written out now.</summary>
    private void ForgetTranscripts(string chat, IReadOnlyCollection<string> ids)
    {
        foreach (string id in ids)
        {
            _transcribing.Remove((chat, id));
            _autoKnown.Remove((chat, id));
        }
        VoiceTranscriber.Forget(chat, ids);
    }

    private void TranscribeStatus(MessageItem message, string status)
    {
        if (_transcribing.TryGetValue((message.Chat, message.Id), out MessageItem? asked))
        {
            asked.UpdateVoiceTranscriptStatus(status);
        }
    }

    private void VoiceAudioArrived(string path, string wav)
    {
        AutoTranscribeWav(path, wav);
        if (_transcribeWaitingWav.Remove(path, out MessageItem? transcribeMsg))
        {
            if (wav.Length > 0 && File.Exists(wav))
            {
                _ = TranscribeWavAsync(transcribeMsg, wav);
            }
            else
            {
                Transcribed(transcribeMsg, Strings.T("Couldn't decode audio."), words: false);
            }
        }
        if (_voiceDecoding != path || _voiceFor is not MessageItem message)
        {
            return;
        }
        _voiceDecoding = null;
        StartVoicePlayer(message, wav.Length > 0 && File.Exists(wav) ? wav : path);
    }

    private void StartVoicePlayer(MessageItem message, string path)
    {
        string who = message.FromMe ? Strings.T("You") : (message.SenderName.Length > 0 ? message.SenderName : _voiceChatName);
        string artist = _voiceChatName.Length > 0 && who != _voiceChatName ? $"{who} · {_voiceChatName}" : who;
        MediaSession(_voicePlayer, open: true, title: Strings.T("Voice message"), artist: artist);
        OnSpeaker(_voicePlayer);
        MediaSource? previous = _voiceSource;
        _voiceSource = MediaSource.CreateFromUri(new Uri(path));
        _voicePlayer.Source = _voiceSource;
        previous?.Dispose();
        _voicePlayer.Play();
        ApplyVoiceRate();
        message.VoicePlaying = true;
        message.VoiceSpeedText = SpeedText(_voiceRate);
        message.VoiceActive = true;
        StartVoiceFrames();
        UpdateVoiceMiniBar();
    }

    private void VoiceOpened()
    {
        ApplyVoiceRate();
        if (_voiceFor is MessageItem message && message.VoiceProgress > 0)
        {
            MediaPlaybackSession session = _voicePlayer.PlaybackSession;
            session.Position = session.Length() * (message.VoiceProgress / 100);
        }
    }

    /// <summary>The voice message to the chosen speed: faded across the
    /// change, from where it was heard, so the speed button doesn't pop or
    /// skip a moment (SmoothRate).</summary>
    private void ApplyVoiceRate() => SmoothRate.Set(_voicePlayer, _voiceRate, rewind: true);

    // --- frame sync ------------------------------------------------------------

    private bool _voiceFramesOn;
    private long _voiceShownSecond = -1;
    private double _voiceRawPos = -1;
    private double _voiceAnchorPos;
    private double _voiceSmoothPos;
    private long _voiceAnchorTicks;

    private void ResetVoiceClock()
    {
        _voiceRawPos = -1;
        _voiceAnchorPos = 0;
        _voiceSmoothPos = 0;
        _voiceAnchorTicks = 0;
    }

    private void StartVoiceFrames()
    {
        ResetVoiceClock();
        // Not for a window in the tray: SyncPlayingMarks starts them then.
        if (!_voiceFramesOn && !_away)
        {
            _voiceFramesOn = true;
            CompositionTarget.Rendering += VoiceFrame;
        }
    }

    private void StopVoiceFrames()
    {
        ResetVoiceClock();
        if (_voiceFramesOn)
        {
            _voiceFramesOn = false;
            CompositionTarget.Rendering -= VoiceFrame;
        }
    }

    private void VoiceFrame(object? sender, object args)
    {
        if (_voiceFor is not MessageItem message || !message.VoicePlaying || _voiceScrubbing)
        {
            return;
        }
        MediaPlaybackSession session = _voicePlayer.PlaybackSession;
        double total = session.Length().TotalSeconds;
        if (total <= 0)
        {
            return;
        }
        double raw = session.Position.TotalSeconds;
        long now = Stopwatch.GetTimestamp();
        if (_voiceAnchorTicks == 0 || Math.Abs(raw - _voiceRawPos) > 0.0005)
        {
            // Keep playhead monotonic across tiny Media Foundation jitter,
            // while immediately honoring larger seeks/restarts.
            bool smallLag = _voiceAnchorTicks != 0 && raw < _voiceSmoothPos && (_voiceSmoothPos - raw) < 0.35;
            _voiceRawPos = raw;
            _voiceAnchorPos = smallLag ? _voiceSmoothPos : raw;
            _voiceAnchorTicks = now;
        }
        double elapsed = (double)(now - _voiceAnchorTicks) / Stopwatch.Frequency;
        double at = Math.Clamp(_voiceAnchorPos + Math.Min(elapsed, 0.30) * _voiceRate, 0, total);
        _voiceSmoothPos = at;

        double pct = Math.Clamp(at / total * 100, 0, 100);
        message.VoiceProgress = pct;
        if (_voiceMiniBar.Visibility == Visibility.Visible)
        {
            _voiceMiniProgress.Value = pct;
        }
        long second = (long)at;
        if (second != _voiceShownSecond)
        {
            _voiceShownSecond = second;
            string formatted = Format.Duration(second);
            message.VoiceTime = formatted;
            if (_voiceMiniBar.Visibility == Visibility.Visible)
            {
                _voiceMiniTime.Text = formatted;
            }
        }
    }

    private void VoiceEnded()
    {
        MessageItem? ended = _voiceFor;
        StopVoice();
        if (ended is null || _open?.Id != ended.Chat)
        {
            return;
        }
        int at = Messages.IndexOf(ended);
        if (at >= 0 && at + 1 < Messages.Count && Messages[at + 1] is { IsVoice: true } next && !next.IsRevoked)
        {
            ToggleVoice(next);
        }
    }

    private void StopVoice(bool keepTime = false)
    {
        StopVoiceFrames();
        SmoothRate.Stop(_voicePlayer);
        _voicePlayer.Pause();
        _voicePlayer.Source = null;
        _voiceSource?.Dispose();
        _voiceSource = null;
        MediaSession(_voicePlayer, open: false);
        if (_voiceFor is MessageItem message)
        {
            message.VoicePlaying = false;
            message.VoiceActive = false;
            message.VoiceProgress = 0;
            if (!keepTime)
            {
                message.VoiceTime = "";
            }
        }
        _voiceFor = null;
        _voiceWhenReady = null;
        _voiceDecoding = null;
        _voiceScrubbing = false;
        _voiceShownSecond = -1;
        UpdateVoiceMiniBar();
    }

    private void PauseVoiceIfPlaying()
    {
        if (_voiceFor is MessageItem playing && playing.VoicePlaying)
        {
            _voicePlayer.Pause();
            playing.VoicePlaying = false;
            StopVoiceFrames();
            UpdateVoiceMiniBar();
        }
    }

    private static void MediaSession(MediaPlayer player, bool open, string title = "", string artist = "")
    {
        try
        {
            Windows.Media.SystemMediaTransportControls controls = player.SystemMediaTransportControls;
            if (open)
            {
                player.CommandManager.IsEnabled = true;
                controls.IsEnabled = true;
                controls.DisplayUpdater.Type = Windows.Media.MediaPlaybackType.Music;
                controls.DisplayUpdater.MusicProperties.Title = title.Length > 0 ? title : "WinZap";
                controls.DisplayUpdater.MusicProperties.Artist = artist;
                controls.DisplayUpdater.Update();
                return;
            }
            player.CommandManager.IsEnabled = false;
            controls.PlaybackStatus = Windows.Media.MediaPlaybackStatus.Closed;
            controls.DisplayUpdater.ClearAll();
            controls.DisplayUpdater.Update();
            controls.IsEnabled = false;
        }
        catch (Exception)
        {
        }
    }

    private static string SpeedText(double rate) => (rate == 1.5 ? "1.5" : ((int)rate).ToString()) + "\u00D7";

    private static double NextRate(double rate) => rate switch { 1 => 1.5, 1.5 => 2, _ => 1 };

    /// <summary>The speed button of a voice message or a round video.</summary>
    private void CycleVoiceSpeed(MessageItem message)
    {
        if (message.IsRound)
        {
            _noteRate = NextRate(_noteRate);
            ApplyNoteRate();
            message.VoiceSpeedText = SpeedText(_noteRate);
            return;
        }
        _voiceRate = NextRate(_voiceRate);
        if (ReferenceEquals(_voiceFor, message) && _voicePlayer.Source is not null)
        {
            ApplyVoiceRate();
            ResetVoiceClock();
        }
        message.VoiceSpeedText = SpeedText(_voiceRate);
        _voiceMiniSpeed.Content = SpeedText(_voiceRate);
    }

    private bool _voiceScrubbing;

    private void VoiceScrubbed(MessageItem message, double fraction, bool done)
    {
        _voiceScrubbing = !done;
        message.VoiceProgress = fraction * 100;
        bool live = ReferenceEquals(_voiceFor, message) && _voicePlayer.Source is not null;
        double total = live ? _voicePlayer.PlaybackSession.Length().TotalSeconds : 0;
        if (total <= 0)
        {
            // Not open yet, or not what plays: as long as its message says.
            total = message.Duration;
        }
        message.VoiceTime = Format.Duration((long)(total * fraction));
        if (live && done)
        {
            double target = total * fraction;
            _voicePlayer.PlaybackSession.Position = TimeSpan.FromSeconds(target);
            _voiceRawPos = target;
            _voiceAnchorPos = target;
            _voiceSmoothPos = target;
            _voiceAnchorTicks = Stopwatch.GetTimestamp();
        }
    }

    private void VoiceMediaArrived(string chat, string id, string path)
    {
        if (_transcribeWaitingMedia.Remove((chat, id), out MessageItem? transcribeMsg))
        {
            TranscribeVoiceFile(transcribeMsg, path);
        }
        if (_voiceWhenReady is (string waitingChat, string waitingId) && waitingChat == chat && waitingId == id
            && _voiceFor is MessageItem message)
        {
            _voiceWhenReady = null;
            message.VoiceTime = "";
            PlayVoice(message, path);
        }
    }

    private void VoiceMediaFailed(string chat, string id)
    {
        if (_transcribeWaitingMedia.Remove((chat, id), out MessageItem? transcribeMsg))
        {
            Transcribed(transcribeMsg, Strings.T("Couldn't download"), words: false);
        }
        if (_voiceWhenReady is (string waitingChat, string waitingId) && waitingChat == chat && waitingId == id
            && _voiceFor is MessageItem message)
        {
            message.VoiceTime = Strings.T("Couldn't download");
            _voiceWhenReady = null;
            _voiceFor = null;
            UpdateVoiceMiniBar();
        }
    }

    /// <summary>Transcribes a voice message or a round video on this PC
    /// (downloading the languages once, on first use).</summary>
    private void TranscribeVoice(MessageItem message)
    {
        if (!message.IsSpoken || message.IsViewOnce || message.IsRevoked)
        {
            return;
        }
        if (VoiceTranscriber.GetCached(message.Chat, message.Id) is { Length: > 0 } cached)
        {
            message.CompleteVoiceTranscript(cached, animateWords: true);
            return;
        }
        var key = (message.Chat, message.Id);
        if (_autoNow == key)
        {
            // Being written out by itself already: this shows it.
            _autoAsked = message;
            message.BeginVoiceTranscript(Strings.T("Transcribing…"));
            return;
        }
        if (!_transcribing.TryAdd(key, message))
        {
            if (_transcribing[key] != message)
            {
                _transcribing[key] = message;
                message.BeginVoiceTranscript(Strings.T("Transcribing…"));
            }
            return;
        }
        if (message.MediaPath.Length > 0 && File.Exists(message.MediaPath))
        {
            TranscribeVoiceFile(message, message.MediaPath);
            return;
        }
        message.BeginVoiceTranscript(message.IsRound ? Strings.T("Downloading video message…") : Strings.T("Downloading voice message…"));
        _transcribeWaitingMedia[key] = message;
        Engine.GetMedia(message.Chat, message.Id);
    }

    private void TranscribeVoiceFile(MessageItem message, string path)
    {
        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            _ = TranscribeWavAsync(message, path);
            return;
        }
        if (VideoSound.IsVideo(path))
        {
            message.BeginVoiceTranscript(Strings.T("Preparing audio…"));
            _ = TranscribeVideoAsync(message, path);
            return;
        }
        string wav = Path.ChangeExtension(path, ".play.wav");
        if (File.Exists(wav))
        {
            _ = TranscribeWavAsync(message, wav);
            return;
        }
        message.BeginVoiceTranscript(Strings.T("Preparing audio…"));
        _transcribeWaitingWav[path] = message;
        Engine.VoiceAudio(path);
    }

    private async Task TranscribeVideoAsync(MessageItem message, string path)
    {
        string? wav = await VideoSound.SpeechAsync(path);
        if (wav is not { Length: > 0 })
        {
            Transcribed(message, wav is null ? Strings.T("Couldn't decode audio.") : Strings.T("(No speech detected)"), words: false);
            return;
        }
        await TranscribeWavAsync(message, wav);
        TryDelete(wav);
    }

    private async Task TranscribeWavAsync(MessageItem message, string wavPath)
    {
        TranscribeStatus(message, Strings.T("Transcribing…"));
        try
        {
            string text = await VoiceTranscriber.TranscribeWavAsync(
                wavPath,
                status => DispatcherQueue.TryEnqueue(() => TranscribeStatus(message, status)));
            // Logged out meanwhile: nothing of it is kept.
            if (Transcribed(message, text.Length > 0 ? text : Strings.T("(No speech detected)"), words: text.Length > 0) && text.Length > 0)
            {
                VoiceTranscriber.SaveCached(message.Chat, message.Id, text);
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("transcribing a voice message", error);
            Transcribed(message, Strings.T("Couldn't transcribe voice message."), words: false);
        }
    }

    // --- recording with live waveform, pause/listen preview, and view-once -----

    private async Task<bool> StartCaptureSegmentAsync()
    {
        _capture = new MediaCapture();
        string seg = Path.Combine(Path.GetTempPath(), $"WinZap seg {Guid.NewGuid():N}.wav");
        await RecordToAsync(_capture, _settings.Microphone, seg);
        _recordCurrentSegment = seg;
        _recordSegments.Add(seg);
        return true;
    }

    /// <summary>A microphone (Windows' own choice, if empty) into a file.</summary>
    internal static async Task RecordToAsync(MediaCapture capture, string microphone, string path)
    {
        var setup = new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Audio };
        if (microphone.Length > 0)
        {
            setup.AudioDeviceId = microphone;
        }
        await capture.InitializeAsync(setup);
        File.WriteAllBytes(path, []);
        MediaEncodingProfile profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
        profile.Audio = AudioEncodingProperties.CreatePcm(48000, 1, 16);
        await capture.StartRecordToStorageFileAsync(profile, await StorageFile.GetFileFromPathAsync(path));
    }

    private async Task StopCaptureSegmentAsync()
    {
        MediaCapture? capture = _capture;
        _capture = null;
        if (capture is null)
        {
            return;
        }
        try
        {
            await capture.StopRecordAsync();
        }
        catch (Exception)
        {
        }
        capture.Dispose();
    }

    private async Task StartRecordingAsync()
    {
        if (_open is not ChatItem chat || _recordingActive || _recordStarting)
        {
            return;
        }
        StopVoice();
        StopRecordPreview();
        _recordSegments.Clear();
        _recordCurrentSegment = "";
        _recordPath = Path.Combine(Path.GetTempPath(), $"WinZap voice {DateTime.Now:yyyyMMdd-HHmmss}.wav");
        _recordPreviewPath = Path.Combine(Path.GetTempPath(), $"WinZap preview {Guid.NewGuid():N}.wav");

        // The microphone takes a moment, in which the button is there still.
        _recordStarting = true;
        try
        {
            await StartCaptureSegmentAsync();
            if (!ReferenceEquals(_open, chat))
            {
                // In another chat by now: it wasn't meant for this one.
                await StopCaptureSegmentAsync();
                CleanupRecordFiles();
                return;
            }
        }
        catch (Exception error)
        {
            _capture?.Dispose();
            _capture = null;
            CleanupRecordFiles();
            Toast(Strings.T("WinZap couldn't use the microphone. In Windows Settings, Privacy & security > Microphone, ") +
                Strings.T("allow desktop apps to use it. (") + error.Message + ")", ToastKind.Error);
            return;
        }
        finally
        {
            _recordStarting = false;
        }

        _recordingActive = true;
        _recordChat = chat.Id;
        _recordPaused = false;
        _recordStarted = DateTime.UtcNow;
        _recordPausedFor = TimeSpan.Zero;
        _recordPausedAt = null;
        FluentIcons.Put(_recordPauseGlyph, FluentIcons.Pause);
        _recordDot.Background = Theme.Brush("SystemFillColorCriticalBrush");
        PulseRecordDot(true);
        _recordPreviewBtn.Visibility = Visibility.Collapsed;
        _recordViewOnce.IsChecked = false;
        _recordTime.Text = "0:00";
        _recordWave.Clear();

        Engine.SendTyping(chat.Id, "recording");
        _typingSentTo = chat.Id;
        ShowRecordBar();
        Motion.SlideUp(_recordBar);
    }

    /// <summary>The recording's bar in place of the text box and its buttons.</summary>
    private void ShowRecordBar()
    {
        _hiddenWhileRecording.Clear();
        foreach (FrameworkElement child in ComposerArea.Children.OfType<FrameworkElement>())
        {
            if (!ReferenceEquals(child, _recordBar) && Grid.GetRow(child) == Grid.GetRow(_recordBar)
                && child.Visibility == Visibility.Visible)
            {
                child.Visibility = Visibility.Collapsed;
                _hiddenWhileRecording.Add(child);
            }
        }
        _recordBar.Visibility = Visibility.Visible;
        _recordTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _recordTimer.Tick -= RecordTick;
        _recordTimer.Tick += RecordTick;
        _recordTimer.Start();
    }

    private void ShowBehindRecording()
    {
        foreach (FrameworkElement child in _hiddenWhileRecording)
        {
            child.Visibility = Visibility.Visible;
            Motion.FadeIn(child);
        }
        _hiddenWhileRecording.Clear();
        ShowMicOrSend();
    }

    private TimeSpan Recorded => (_recordPausedAt ?? DateTime.UtcNow) - _recordStarted - _recordPausedFor;

    private void RecordTick(object? sender, object args)
    {
        _recordTime.Text = Format.Duration((long)Math.Max(0, Recorded.TotalSeconds));
        if (!_recordPaused && _recordCurrentSegment.Length > 0)
        {
            _recordWave.Add(SampleWavTailLoudness(_recordCurrentSegment));
        }
    }

    /// <summary>The red dot breathing while it records, dim and still while
    /// paused.</summary>
    private void PulseRecordDot(bool on)
    {
        _recordPulse?.Stop();
        _recordPulse = null;
        _recordDot.Opacity = on ? 1 : 0.4;
        if (!on || !_uiSettings.AnimationsEnabled)
        {
            return;
        }
        var breath = new DoubleAnimation
        {
            From = 1,
            To = 0.3,
            Duration = TimeSpan.FromMilliseconds(800),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(breath, _recordDot);
        Storyboard.SetTargetProperty(breath, "Opacity");
        _recordPulse = new Storyboard();
        _recordPulse.Children.Add(breath);
        _recordPulse.Begin();
    }

    /// <summary>Reads the latest 16-bit PCM samples from the active WAV file
    /// without locking it: their loudness (RMS), 0 when there are none.</summary>
    internal static double SampleWavTailLoudness(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 128)
            {
                return 0;
            }
            // The 90 ms since the last look.
            int want = (int)Math.Min(8640, fs.Length - 44);
            want &= ~1; // 16-bit aligned
            if (want < 16)
            {
                return 0;
            }
            fs.Seek(fs.Length - want, SeekOrigin.Begin);
            byte[] buf = new byte[want];
            int read = fs.Read(buf, 0, want);
            if (read < 16)
            {
                return 0;
            }
            double sumSq = 0;
            int count = read / 2;
            for (int i = 0; i + 1 < read; i += 2)
            {
                short s = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(i, 2));
                sumSq += (double)s * s;
            }
            return Math.Sqrt(sumSq / count);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private async Task TogglePauseRecordingAsync()
    {
        if (!_recordingActive || _recordStarting)
        {
            return;
        }
        _recordStarting = true;
        try
        {
            if (_recordPaused)
            {
                StopRecordPreview();
                await StartCaptureSegmentAsync();
                if (!_recordingActive)
                {
                    return;
                }
                if (_recordPausedAt is DateTime pausedAt)
                {
                    _recordPausedFor += DateTime.UtcNow - pausedAt;
                }
                _recordPausedAt = null;
                _recordPaused = false;
                Motion.Glyph(_recordPauseGlyph, FluentIcons.Pause);
                PulseRecordDot(true);
                _recordWave.Paused = false;
                _recordPreviewBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                _recordPaused = true;
                _recordPausedAt = DateTime.UtcNow;
                await StopCaptureSegmentAsync();
                Motion.Glyph(_recordPauseGlyph, FluentIcons.Mic);
                PulseRecordDot(false);
                _recordWave.Paused = true;
                if (MergeWavSegments(_recordSegments, _recordPreviewPath))
                {
                    _recordPreviewBtn.Visibility = Visibility.Visible;
                    Motion.PopIn(_recordPreviewBtn);
                }
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            _recordStarting = false;
        }
    }

    private void ToggleRecordPreview()
    {
        if (!_recordPaused || !File.Exists(_recordPreviewPath))
        {
            return;
        }
        if (_recordPreviewPlaying && _recordPreviewPlayer is not null)
        {
            StopRecordPreview();
            return;
        }
        try
        {
            _recordPreviewPlayer ??= new MediaPlayer();
            _recordPreviewPlayer.MediaEnded -= RecordPreviewEnded;
            _recordPreviewPlayer.MediaEnded += RecordPreviewEnded;
            OnSpeaker(_recordPreviewPlayer);
            _recordPreviewPlayer.Source = MediaSource.CreateFromUri(new Uri(_recordPreviewPath));
            _recordPreviewPlayer.Play();
            _recordPreviewPlaying = true;
            Motion.Glyph(_recordPreviewGlyph, FluentIcons.Pause);
        }
        catch (Exception)
        {
            StopRecordPreview();
        }
    }

    private void RecordPreviewEnded(MediaPlayer sender, object args) =>
        DispatcherQueue.TryEnqueue(StopRecordPreview);

    private void StopRecordPreview()
    {
        _recordPreviewPlaying = false;
        if (_recordPreviewGlyph is not null)
        {
            Motion.Glyph(_recordPreviewGlyph, FluentIcons.Play);
        }
        try
        {
            if (_recordPreviewPlayer is not null)
            {
                _recordPreviewPlayer.Pause();
                _recordPreviewPlayer.Source = null;
            }
        }
        catch (Exception)
        {
        }
    }

    private void DisposeRecordPreviewPlayer()
    {
        if (_recordPreviewPlaying || _recordPreviewPlayer is null)
        {
            return;
        }
        try
        {
            _recordPreviewPlayer.MediaEnded -= RecordPreviewEnded;
            _recordPreviewPlayer.Pause();
            _recordPreviewPlayer.Source = null;
            _recordPreviewPlayer.Dispose();
        }
        catch (Exception)
        {
        }
        _recordPreviewPlayer = null;
    }

    /// <summary>Ends the recording: merges segments, sends as a voice message
    /// (with optional view_once), or discards.</summary>
    private async Task StopRecordingAsync(bool send)
    {
        if (!_recordingActive)
        {
            return;
        }
        _recordingActive = false;
        string chat = _recordChat;
        string? reply = _replyTo is not null && _replyTo.Chat == chat ? _replyTo.Id : null;
        while (_recordStarting)
        {
            // Paused, or gone on with, just now: what was said is whole first.
            await Task.Delay(20);
        }
        StopOurTyping();
        StopRecordPreview();
        _recordTimer?.Stop();
        PulseRecordDot(false);
        TimeSpan length = Recorded;
        bool viewOnce = _recordViewOnce.IsChecked == true;
        await StopCaptureSegmentAsync();

        // The bar fades out as the text box and its buttons fade back in.
        Motion.Leave(_recordBar);
        ShowBehindRecording();
        ScheduleComposerFocusRestore();

        if (!send || length.TotalSeconds < 1 || !MergeWavSegments(_recordSegments, _recordPath))
        {
            CleanupRecordFiles();
            TryDelete(_recordPath);
            return;
        }
        CleanupRecordFiles();

        var request = new JsonObject
        {
            ["cmd"] = "send_media",
            ["chat"] = chat,
            ["kind"] = "audio",
            ["path"] = _recordPath,
            ["mimetype"] = "audio/wav",
            ["duration"] = (uint)Math.Round(length.TotalSeconds),
            ["ptt"] = true,
            // The recording itself is for nobody once it is sent.
            ["temporary"] = true,
            ["reply_to"] = reply,
        };
        if (viewOnce)
        {
            request["view_once"] = true;
        }
        Engine.SendMedia(request);
        if (_open?.Id == chat)
        {
            CancelReply();
        }
    }

    /// <summary>Concatenates one or more 48kHz mono 16-bit PCM WAV segment files
    /// into a single valid WAV file.</summary>
    private static bool MergeWavSegments(IReadOnlyList<string> segments, string destination)
    {
        try
        {
            var pcm = new MemoryStream();
            foreach (string seg in segments)
            {
                if (!File.Exists(seg))
                {
                    continue;
                }
                byte[] bytes = File.ReadAllBytes(seg);
                if (FindWavDataChunk(bytes, out int offset, out int size) && size > 0)
                {
                    pcm.Write(bytes, offset, size);
                }
            }
            if (pcm.Length == 0)
            {
                return false;
            }
            int dataLen = (int)pcm.Length;
            byte[] header = new byte[44];
            "RIFF"u8.CopyTo(header.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), 36 + dataLen);
            "WAVE"u8.CopyTo(header.AsSpan(8, 4));
            "fmt "u8.CopyTo(header.AsSpan(12, 4));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16, 4), 16); // PCM chunk size
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20, 2), 1);  // PCM format
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22, 2), 1);  // mono
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), 48000);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28, 4), 48000 * 2);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32, 2), 2);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34, 2), 16);
            "data"u8.CopyTo(header.AsSpan(36, 4));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40, 4), dataLen);
            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.Read);
            output.Write(header);
            pcm.Position = 0;
            pcm.CopyTo(output);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool FindWavDataChunk(byte[] wav, out int dataOffset, out int dataLength)
    {
        dataOffset = 0;
        dataLength = 0;
        if (wav.Length < 44)
        {
            return false;
        }
        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
            if (wav[pos] == 'd' && wav[pos + 1] == 'a' && wav[pos + 2] == 't' && wav[pos + 3] == 'a')
            {
                dataOffset = pos + 8;
                dataLength = Math.Clamp(size, 0, wav.Length - dataOffset);
                return dataLength > 0;
            }
            if (size < 0)
            {
                break;
            }
            pos += 8 + size + (size & 1);
        }
        return false;
    }

    private void CleanupRecordFiles()
    {
        foreach (string seg in _recordSegments)
        {
            TryDelete(seg);
        }
        _recordSegments.Clear();
        _recordCurrentSegment = "";
        TryDelete(_recordPreviewPath);
    }
}
