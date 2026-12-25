using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;

namespace WinZap;

/// <summary>
/// Custom WinUI 3 Fluent / Acrylic video &amp; audio player for the media viewer,
/// plus a draggable in-app Picture-in-Picture (PiP) mini player that keeps
/// playing seamlessly while you continue chatting.
/// </summary>
public sealed partial class MainWindow
{
    private Grid _videoHost = null!;
    private Border _videoFrame = null!;
    private Image _videoPoster = null!;
    private Border _videoAudioCard = null!;
    private TextBlock _videoAudioTitle = null!;
    private Border _videoCenterBadge = null!;
    private FontIcon _videoCenterIcon = null!;
    /// <summary>The video and its controls, which lie on its lower edge.</summary>
    private Grid _videoStack = null!;
    private Grid _videoBar = null!;
    /// <summary>The dark the controls stand on, rising into the picture.</summary>
    private Border _videoScrim = null!;
    private StackPanel _videoControls = null!;
    /// <summary>The thin line the seek slider is until the pointer is on it.</summary>
    private Grid _videoLine = null!;
    private ScaleTransform _videoLineFill = null!;
    private bool _videoSeekHovered;
    private Button _videoBackBtn = null!;
    private Button _videoForwardBtn = null!;
    private Grid _videoVolumeBox = null!;
    private Storyboard? _videoVolumeMotion;
    private bool _videoVolumeOpen;
    private bool _videoVolumeHovered;
    private bool _videoVolumeDragging;
    private StackPanel _videoTime = null!;
    private StackPanel _videoRight = null!;
    private readonly Playhead _videoHead = new();
    private bool _videoFramesOn;
    /// <summary>The viewer's video is a GIF: looped, without the bar.</summary>
    private bool _videoIsGif;
    private TextBlock _videoElapsed = null!;
    private TextBlock _videoDuration = null!;
    private Slider _videoSeek = null!;
    private FontIcon _videoPlayIcon = null!;
    private Button _videoPlayBtn = null!;
    private FontIcon _videoMuteIcon = null!;
    private Button _videoMuteBtn = null!;
    private Slider _videoVolume = null!;
    private Button _videoSpeedBtn = null!;
    private Button _videoPipBtn = null!;
    private MediaSource? _videoSource;
    private Border _seekTime = null!;
    private TextBlock _seekTimeText = null!;
    private Popup _seekPopup = null!;

    private DispatcherTimer? _videoTickTimer;
    private DispatcherTimer? _videoIdleTimer;
    private Windows.Foundation.Point? _lastVideoPointerPos;
    private bool _videoScrubbing;
    private bool _videoSyncingSlider;
    private bool _videoSyncingVolume;
    private bool _videoBarHovered;
    private bool _videoIsAudio;
    private double _videoSavedVolume = 1.0;

    // --- Picture-in-Picture (PiP) mini player ----------------------------------
    private Border? _pipCard;
    private MediaPlayerElement _pipPlayer = null!;
    private Grid _pipOverlay = null!;
    private TextBlock _pipTitle = null!;
    private FontIcon _pipPlayIcon = null!;
    private FontIcon _pipMuteIcon = null!;
    private Slider _pipSeek = null!;
    private TranslateTransform _pipTranslate = null!;
    private bool _pipActive;
    private bool _pipHovered;
    private bool _pipScrubbing;
    private List<ViewerItem> _pipItems = [];
    private int _pipIndex;

    private static readonly double[] PlaybackSpeeds = [1.0, 1.5, 2.0, 0.5];

    /// <summary>The speed chosen: the player takes it a moment later, once
    /// faded (SmoothRate), so a second click goes on from this one.</summary>
    private double _videoRate = 1.0;

    /// <summary>Builds the custom Fluent video/audio surface inside <c>_viewerStage</c>.</summary>
    private Grid BuildVideoPlayer()
    {
        _viewerPlayer = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _viewerPlayer.SetMediaPlayer(_player);
        _player.AutoPlay = true;
        _player.PlaybackSession.NaturalVideoSizeChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            FitPlayer();
            if (_pipActive)
            {
                SizePipCard();
            }
        });
        _player.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(SyncPlayerUi);
        _player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            _viewerPlayer.Opacity = 1;
            FitPlayer();
            SyncPlayerUi();
            SyncPlayerProgress();
            ShowVideoBar();
        });
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            SyncPlayerUi();
            ShowVideoBar();
        });

        _videoPoster = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        var frameContent = new Grid();
        frameContent.Children.Add(_videoPoster);
        frameContent.Children.Add(_viewerPlayer);

        // Square, as a photo is here: the video is drawn on a surface of its
        // own, which only takes a square cut. Round corners were the frame's
        // and the shade's alone, and the video's stuck out of them.
        _videoFrame = new Border
        {
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Colors.Black),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = frameContent,
        };
        Cursors.Clickable(_videoFrame);
        _videoFrame.Tapped += (_, args) =>
        {
            args.Handled = true;
            ToggleVideoPlay(showCenterBadge: true);
        };

        // Sleek card for standalone audio files opened in the viewer.
        _videoAudioTitle = new TextBlock
        {
            Style = Res<Style>("SubtitleTextBlockStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 420,
        };
        var audioStack = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        audioStack.Children.Add(new Border
        {
            Width = 72,
            Height = 72,
            CornerRadius = new CornerRadius(36),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE8D6",
                FontSize = 30,
                Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });
        audioStack.Children.Add(_videoAudioTitle);
        _videoAudioCard = new Border
        {
            Padding = new Thickness(32, 28, 32, 28),
            CornerRadius = new CornerRadius(14),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = audioStack,
        };

        // Brief center Play/Pause feedback badge when clicking the video.
        _videoCenterIcon = new FontIcon
        {
            Glyph = PlayGlyph,
            FontSize = 26,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _videoCenterBadge = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xB8, 0x00, 0x00, 0x00)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
            Child = _videoCenterIcon,
        };

        // The controls on the video's own lower edge.
        _videoBar = BuildVideoControlBar();
        _videoStack = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _videoStack.Children.Add(_videoFrame);
        _videoStack.Children.Add(_videoBar);

        _videoHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        _videoHost.Children.Add(_videoAudioCard);
        _videoHost.Children.Add(_videoStack);
        _videoHost.Children.Add(_videoCenterBadge);

        _viewerStage.PointerMoved += (_, args) =>
        {
            if (_videoHost.Visibility != Visibility.Visible)
            {
                return;
            }
            // Ignore synthetic PointerMoved events WinUI synthesizes when the seek slider
            // updates every 200ms while the cursor is actually stationary.
            Windows.Foundation.Point pos = args.GetCurrentPoint(_viewerStage).Position;
            if (_lastVideoPointerPos is Windows.Foundation.Point prev
                && Math.Abs(pos.X - prev.X) < 2
                && Math.Abs(pos.Y - prev.Y) < 2)
            {
                return;
            }
            _lastVideoPointerPos = pos;
            ShowVideoBar();
        };
        _viewerStage.PointerExited += (_, _) =>
        {
            if (_videoHost.Visibility == Visibility.Visible)
            {
                ScheduleVideoBarHide(300);
            }
        };

        // Keyboard controls when a video/audio is active in the full viewer.
        _viewer.PreviewKeyDown += (_, args) =>
        {
            if (_viewer.Visibility != Visibility.Visible || _videoHost.Visibility != Visibility.Visible)
            {
                return;
            }
            switch (args.Key)
            {
                case VirtualKey.Space:
                case VirtualKey.K:
                    args.Handled = true;
                    ToggleVideoPlay(showCenterBadge: !_videoIsAudio);
                    break;
                case VirtualKey.M:
                    args.Handled = true;
                    ToggleVideoMute();
                    break;
                case VirtualKey.J:
                    args.Handled = true;
                    SeekRelative(-5);
                    break;
                case VirtualKey.L:
                    args.Handled = true;
                    SeekRelative(5);
                    break;
                case VirtualKey.Number0:
                case VirtualKey.NumberPad0:
                    args.Handled = true;
                    SeekTo(TimeSpan.Zero);
                    break;
                case VirtualKey.Up:
                    args.Handled = true;
                    AdjustVolume(0.10);
                    break;
                case VirtualKey.Down:
                    args.Handled = true;
                    AdjustVolume(-0.10);
                    break;
                case VirtualKey.P:
                    if (!_videoIsAudio)
                    {
                        args.Handled = true;
                        EnterPip();
                    }
                    break;
            }
        };

        _videoTickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _videoTickTimer.Tick += (_, _) => SyncPlayerProgress();

        _videoIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        _videoIdleTimer.Tick += (_, _) =>
        {
            _videoIdleTimer.Stop();
            if (!_videoIsAudio && !_videoBarHovered && !_videoScrubbing
                && _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                _videoBar.IsHitTestVisible = false;
                FadeElement(_videoBar, 0, 160);
            }
        };

        return _videoHost;
    }

    // Filled signs (PlaySolid, PauseBold): thin ones are lost on a picture.
    private const string PlayGlyph = "\uF5B0";
    private const string PauseGlyph = "\uF8AE";

    /// <summary>What stands on a video is white in either theme.</summary>
    private static SolidColorBrush OnVideo(byte alpha = 0xFF) => new(ColorHelper.FromArgb(alpha, 0xFF, 0xFF, 0xFF));

    /// <summary>The video's controls: the line it is at from side to side,
    /// and under it the buttons, white on a dark that rises softly into the
    /// picture. For a sound, which has no picture, on a small dark card.</summary>
    private Grid BuildVideoControlBar()
    {
        Brush accent = Res<Brush>("AccentFillColorDefaultBrush") ?? OnVideo();
        TextBlock Time(byte alpha)
        {
            var text = new TextBlock
            {
                Text = "0:00",
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = OnVideo(alpha),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
            return text;
        }
        _videoElapsed = Time(0xFF);
        _videoDuration = Time(0xC7);

        // Where it is: a thin line; under the pointer (or the keyboard's
        // focus), the slider it is, with its thumb.
        _videoLineFill = new ScaleTransform { ScaleX = 0 };
        _videoLine = new Grid { Height = 3, CornerRadius = new CornerRadius(1.5), Background = OnVideo(0x59), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _videoLine.Children.Add(new Border { Background = accent, RenderTransform = _videoLineFill });
        _videoSeek = new Slider
        {
            Minimum = 0,
            Maximum = 1000,
            Value = 0,
            Opacity = 0,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            // Taller than its row, which it would be cut to.
            Margin = new Thickness(0, -6, 0, -6),
        };
        SliderOnVideo(_videoSeek, accent);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_videoSeek, Strings.T("Position"));
        SetupSeekHoverPopup(_videoSeek);
        _videoSeek.PointerEntered += (_, _) =>
        {
            _videoSeekHovered = true;
            SyncSeekLook();
        };
        _videoSeek.PointerExited += (_, _) =>
        {
            _videoSeekHovered = false;
            SyncSeekLook();
        };
        _videoSeek.GotFocus += (_, _) => SyncSeekLook();
        _videoSeek.LostFocus += (_, _) => SyncSeekLook();
        _videoSeek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            _videoScrubbing = true;
        }), true);
        _videoSeek.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndScrub()), true);
        _videoSeek.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndScrub()), true);
        _videoSeek.ValueChanged += (_, args) =>
        {
            if (_videoSyncingSlider)
            {
                return;
            }
            TimeSpan total = _player.PlaybackSession.Length();
            if (total > TimeSpan.Zero)
            {
                _videoLineFill.ScaleX = args.NewValue / 1000.0;
                SendVideoTo(total * (args.NewValue / 1000.0));
                _videoElapsed.Text = FormatMediaTime(total * (args.NewValue / 1000.0));
            }
        };
        var seekRow = new Grid { Height = 20, Margin = new Thickness(4, 0, 4, 0) };
        seekRow.Children.Add(_videoLine);
        seekRow.Children.Add(_videoSeek);

        // Left: play, 5 seconds back and on, the volume, the time.
        _videoPlayIcon = new FontIcon { Glyph = PlayGlyph, FontSize = 16 };
        _videoPlayBtn = CompactBarButton(_videoPlayIcon, Strings.T("Play"), () => ToggleVideoPlay(showCenterBadge: false));
        _videoBackBtn = CompactBarButton(SkipSecondsIcon(forward: false), Strings.T("Back 5 seconds"), () => SeekRelative(-5));
        _videoForwardBtn = CompactBarButton(SkipSecondsIcon(forward: true), Strings.T("Forward 5 seconds"), () => SeekRelative(5));
        _videoMuteIcon = new FontIcon { Glyph = "\uE767", FontSize = 16 };
        _videoMuteBtn = CompactBarButton(_videoMuteIcon, Strings.T("Mute"), ToggleVideoMute);
        var volume = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            // All of it answers the pointer, the gap in it too.
            Background = new SolidColorBrush(Colors.Transparent),
        };
        volume.Children.Add(_videoMuteBtn);
        volume.Children.Add(BuildInlineVolume());
        volume.PointerEntered += (_, _) =>
        {
            _videoVolumeHovered = true;
            SyncInlineVolume();
        };
        volume.PointerExited += (_, _) =>
        {
            _videoVolumeHovered = false;
            SyncInlineVolume();
        };
        _videoTime = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        _videoTime.Children.Add(_videoElapsed);
        _videoTime.Children.Add(_videoDuration);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        left.Children.Add(_videoPlayBtn);
        left.Children.Add(_videoBackBtn);
        left.Children.Add(_videoForwardBtn);
        left.Children.Add(volume);
        left.Children.Add(_videoTime);

        // Right: the speed and picture-in-picture.
        _videoSpeedBtn = CompactBarButton(new TextBlock { Text = "1×", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = OnVideo() },
            Strings.T("Playback speed"), CyclePlaybackSpeed);
        _videoPipBtn = CompactBarButton(new FontIcon { Glyph = "\uEE49", FontSize = 16 }, Strings.T("Picture-in-picture"), EnterPip);
        _videoRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
        _videoRight.Children.Add(_videoSpeedBtn);
        _videoRight.Children.Add(_videoPipBtn);

        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Over the right ones' place too: the volume's slider may take it.
        Grid.SetColumnSpan(left, 2);
        buttons.Children.Add(left);
        Grid.SetColumn(_videoRight, 1);
        buttons.Children.Add(_videoRight);

        _videoControls = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _videoControls.Children.Add(seekRow);
        _videoControls.Children.Add(buttons);

        // Inside the frame's line, down to the video's own corners.
        _videoScrim = new Border
        {
            Height = 136,
            Margin = new Thickness(1, 0, 1, 1),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = ColorHelper.FromArgb(0x14, 0, 0, 0), Offset = 0.18 },
                    new GradientStop { Color = ColorHelper.FromArgb(0x59, 0, 0, 0), Offset = 0.4 },
                    new GradientStop { Color = ColorHelper.FromArgb(0xA6, 0, 0, 0), Offset = 0.62 },
                    new GradientStop { Color = ColorHelper.FromArgb(0xCC, 0, 0, 0), Offset = 1 },
                },
            },
        };

        // No background of its own: a click over the controls is the video's.
        var bar = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
        bar.Children.Add(_videoScrim);
        bar.Children.Add(_videoControls);
        bar.PointerEntered += (_, _) =>
        {
            _videoBarHovered = true;
            _viewerOverChrome = true;
            ShowVideoBar();
        };
        bar.PointerExited += (_, _) =>
        {
            _videoBarHovered = false;
            _viewerOverChrome = false;
            ScheduleVideoBarHide();
        };
        bar.Tapped += (_, args) => args.Handled = true;
        return bar;
    }

    /// <summary>A slider's colours on a video: its line and thumb the same
    /// in either theme, and at rest, under the pointer and pressed.</summary>
    private static void SliderOnVideo(Slider slider, Brush fill)
    {
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            slider.Resources["SliderTrackFill" + state] = OnVideo(0x59);
            slider.Resources["SliderTrackValueFill" + state] = fill;
            slider.Resources["SliderThumbBackground" + state] = fill;
        }
        slider.Resources["SliderOuterThumbBackground"] = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x45, 0x45, 0x45));
        slider.Resources["SliderThumbBorderBrush"] = new SolidColorBrush(ColorHelper.FromArgb(0x33, 0, 0, 0));
    }

    /// <summary>The slider in place of the thin line while it is pointed at,
    /// dragged or has the keyboard's focus.</summary>
    private void SyncSeekLook()
    {
        double slider = _videoSeekHovered || _videoScrubbing || _videoSeek.FocusState == FocusState.Keyboard ? 1 : 0;
        Motion.Fade(_videoSeek, slider, Motion.Faster, Motion.EasyEase);
        Motion.Fade(_videoLine, 1 - slider, Motion.Faster, Motion.EasyEase);
    }

    private void EndScrub()
    {
        CommitSeek(_videoSeek, ref _videoScrubbing);
        SyncSeekLook();
    }

    /// <summary>Curved skip-back / skip-forward arrow with "5" inside, so
    /// the ±5 s buttons aren't mistaken for fast-forward or track skip.</summary>
    private static UIElement SkipSecondsIcon(bool forward, string seconds = "5")
    {
        string data = forward
            ? "M 10.4,4.6 A 6.4,6.4 0 1 0 15.05,7.05 M 8.4,2.6 L 10.6,4.6 L 8.4,6.6"
            : "M 9.6,4.6 A 6.4,6.4 0 1 1 4.95,7.05 M 11.6,2.6 L 9.4,4.6 L 11.6,6.6";
        var icon = new Grid { Width = 20, Height = 20 };
        icon.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 20,
            Height = 20,
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data),
            Stroke = OnVideo(),
            StrokeThickness = 1.35,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });
        icon.Children.Add(new TextBlock
        {
            Text = seconds,
            FontSize = 8.5,
            Foreground = OnVideo(),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0),
        });
        return icon;
    }

    private void CyclePlaybackSpeed()
    {
        double current = _videoRate;
        int index = Array.FindIndex(PlaybackSpeeds, rate => Math.Abs(rate - current) < 0.05);
        double next = PlaybackSpeeds[(index + 1) % PlaybackSpeeds.Length];
        _videoRate = next;
        // Faded across the change, so it doesn't pop (SmoothRate).
        SmoothRate.Set(_player, next, rewind: false);
        UpdateSpeedButton(next);
        ShowVideoBar();
    }

    private void UpdateSpeedButton(double rate)
    {
        double safe = rate > 0 ? rate : 1.0;
        if (_videoSpeedBtn.Content is TextBlock tb)
        {
            tb.Text = $"{safe:0.##}×";
        }
    }

    /// <summary>A button on the video: only its sign, on a faint white
    /// under the pointer.</summary>
    private static Button CompactBarButton(UIElement content, string tip, Action click)
    {
        var button = new Button
        {
            Content = content,
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Colors.Transparent),
            Foreground = OnVideo(),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Resources["ButtonBackgroundPointerOver"] = OnVideo(0x1F);
        button.Resources["ButtonBackgroundPressed"] = OnVideo(0x14);
        button.Resources["ButtonForegroundPointerOver"] = OnVideo();
        button.Resources["ButtonForegroundPressed"] = OnVideo(0xC7);
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private void SetupSeekHoverPopup(Slider seek)
    {
        _seekTimeText = new TextBlock { Style = Res<Style>("CaptionTextBlockStyle") };
        _seekTime = new Border
        {
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(4),
            Background = Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = _seekTimeText,
            IsHitTestVisible = false,
        };
        _seekPopup = new Popup { Child = _seekTime, IsHitTestVisible = false };
        seek.PointerMoved += (_, args) =>
        {
            TimeSpan length = _player.PlaybackSession.Length();
            if (length <= TimeSpan.Zero || seek.ActualWidth <= 0 || seek.XamlRoot is null)
            {
                return;
            }
            double x = Math.Clamp(args.GetCurrentPoint(seek).Position.X, 0, seek.ActualWidth);
            TimeSpan at = length * (x / seek.ActualWidth);
            _seekTime.RequestedTheme = Root.ActualTheme;
            _seekTime.Background = Res<Brush>("SolidBackgroundFillColorTertiaryBrush");
            _seekTime.BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush");
            _seekTimeText.Text = FormatMediaTime(at);
            _seekTime.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Windows.Foundation.Point pointer = args.GetCurrentPoint(null).Position;
            Windows.Foundation.Point top = seek.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            _seekPopup.XamlRoot = seek.XamlRoot;
            _seekPopup.HorizontalOffset = pointer.X - _seekTime.DesiredSize.Width / 2;
            _seekPopup.VerticalOffset = top.Y - _seekTime.DesiredSize.Height - 6;
            _seekPopup.IsOpen = true;
        };
        seek.PointerExited += (_, _) => _seekPopup.IsOpen = false;
        seek.PointerCaptureLost += (_, _) => _seekPopup.IsOpen = false;
    }

    private void CommitSeek(Slider slider, ref bool scrubbing)
    {
        if (!scrubbing)
        {
            return;
        }
        scrubbing = false;
        TimeSpan total = _player.PlaybackSession.Length();
        if (total > TimeSpan.Zero)
        {
            SendVideoTo(total * (slider.Value / 1000.0));
        }
    }

    private void StartViewerMedia(ViewerItem item, bool preservePlayback = false)
    {
        _videoIsAudio = item.Kind == "audio";
        // A GIF loops, silent, with nothing over it, as WhatsApp's does: no
        // seek bar, time or speed (a click still pauses it).
        _videoIsGif = item.Message?.IsGif == true;
        _videoBar.Visibility = _videoIsGif ? Visibility.Collapsed : Visibility.Visible;
        _lastVideoPointerPos = null;
        _videoHost.Visibility = Visibility.Visible;
        _videoFrame.Visibility = _videoIsAudio ? Visibility.Collapsed : Visibility.Visible;
        _videoPoster.Source = _videoIsAudio ? null : item.Preview;
        _viewerPlayer.Opacity = !preservePlayback && !_videoIsAudio && item.Preview is not null ? 0 : 1;
        _videoAudioCard.Visibility = _videoIsAudio ? Visibility.Visible : Visibility.Collapsed;
        _videoAudioTitle.Text = item.Message?.FileName ?? Strings.T("Audio");
        _videoPipBtn.Visibility = _videoIsAudio ? Visibility.Collapsed : Visibility.Visible;
        ShowElement(_videoBar, 1);
        if (!preservePlayback)
        {
            if (_pipActive)
            {
                ClosePip(stop: false);
            }
            _videoElapsed.Text = "0:00";
            _videoDuration.Text = "/ 0:00";
            _videoHead.Reset();
            _videoLineFill.ScaleX = 0;
            _videoSyncingSlider = true;
            _videoSeek.Value = 0;
            _videoSyncingSlider = false;
            _player.IsLoopingEnabled = _videoIsGif;
            _player.PlaybackSession.PlaybackRate = 1.0;
            _videoRate = 1.0;
            OnSpeaker(_player);
            MediaSession(_player, open: true);
            MediaSource? previous = _videoSource;
            _videoSource = MediaSource.CreateFromUri(new Uri(item.Path));
            _player.Source = _videoSource;
            previous?.Dispose();
        }
        _videoTickTimer?.Start();
        FitPlayer();
        SyncPlayerUi();
        SyncPlayerProgress();
        ShowVideoBar();
    }

    private void HideVideoHost()
    {
        _videoHost.Visibility = Visibility.Collapsed;
        _videoPoster.Source = null;
        _lastVideoPointerPos = null;
        _videoIdleTimer?.Stop();
        if (_seekPopup is not null)
        {
            _seekPopup.IsOpen = false;
        }
        if (!_pipActive)
        {
            _videoTickTimer?.Stop();
        }
    }

    private void ToggleVideoPlay(bool showCenterBadge)
    {
        if (_player.Source is null)
        {
            return;
        }
        MediaPlaybackSession session = _player.PlaybackSession;
        bool willPlay;
        if (session.PlaybackState == MediaPlaybackState.Playing)
        {
            _player.Pause();
            willPlay = false;
        }
        else
        {
            if (session.Length() > TimeSpan.Zero && session.Position >= session.Length() - TimeSpan.FromMilliseconds(200))
            {
                session.Position = TimeSpan.Zero;
            }
            _player.Play();
            willPlay = true;
        }
        if (showCenterBadge)
        {
            FlashCenterPlayBadge(willPlay);
        }
        SyncPlayerUi();
        ShowVideoBar();
    }

    private void FlashCenterPlayBadge(bool playing)
    {
        _videoCenterIcon.Glyph = playing ? PlayGlyph : PauseGlyph;
        var sb = new Storyboard();
        var fadeIn = new DoubleAnimationUsingKeyFrames();
        fadeIn.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 0.95 });
        fadeIn.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180)), Value = 0.95 });
        fadeIn.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460)),
            Value = 0,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        Storyboard.SetTarget(fadeIn, _videoCenterBadge);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        sb.Children.Add(fadeIn);

        foreach (string axis in new[] { "ScaleX", "ScaleY" })
        {
            var grow = new DoubleAnimation
            {
                From = 0.85,
                To = 1.12,
                Duration = TimeSpan.FromMilliseconds(420),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(grow, _videoCenterBadge);
            Storyboard.SetTargetProperty(grow, $"(UIElement.RenderTransform).(ScaleTransform.{axis})");
            sb.Children.Add(grow);
        }
        sb.Begin();
    }

    /// <summary>From a volume slider (0 to 100).</summary>
    private void SetVideoVolume(double value)
    {
        if (_videoSyncingVolume)
        {
            return;
        }
        double vol = Math.Clamp(value / 100.0, 0, 1);
        _player.Volume = vol;
        _player.IsMuted = vol <= 0.001;
        if (vol > 0.001)
        {
            _videoSavedVolume = vol;
        }
        SyncMuteIcons();
    }

    private void ToggleVideoMute()
    {
        if (_player.IsMuted || _player.Volume <= 0.001)
        {
            _player.IsMuted = false;
            _player.Volume = Math.Max(0.2, _videoSavedVolume);
        }
        else
        {
            _videoSavedVolume = _player.Volume;
            _player.IsMuted = true;
        }
        SyncMuteIcons();
    }

    private void AdjustVolume(double delta)
    {
        double next = Math.Clamp((_player.IsMuted ? 0 : _player.Volume) + delta, 0, 1);
        _player.Volume = next;
        _player.IsMuted = next <= 0.001;
        if (next > 0.001)
        {
            _videoSavedVolume = next;
        }
        SyncMuteIcons();
        ShowVideoBar();
    }

    private void SeekRelative(double seconds)
    {
        TimeSpan total = _player.PlaybackSession.Length();
        if (total <= TimeSpan.Zero)
        {
            return;
        }
        // From where it was last sent, should the player not be there yet.
        TimeSpan next = TimeSpan.FromSeconds(Math.Clamp(VideoAt(total) + seconds, 0, total.TotalSeconds));
        SeekTo(next);
    }

    private void SeekTo(TimeSpan target)
    {
        SendVideoTo(target);
        SyncPlayerProgress();
        ShowVideoBar();
    }

    private static double Seconds => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    private void SendVideoTo(TimeSpan target)
    {
        _videoHead.Seek(target.TotalSeconds, Seconds);
        _player.PlaybackSession.Position = target;
    }

    /// <summary>Where the video is, in seconds, between the player's own
    /// answers too (<see cref="Playhead"/>).</summary>
    private double VideoAt(TimeSpan total)
    {
        MediaPlaybackSession session = _player.PlaybackSession;
        return _videoHead.At(session.Position.TotalSeconds, total.TotalSeconds, _videoRate,
            session.PlaybackState == MediaPlaybackState.Playing, Seconds);
    }

    /// <summary>While the video plays and its controls show, their line goes
    /// with every frame the screen draws; the timer alone moved it five
    /// times a second, in steps. It stops by itself.</summary>
    private void StartVideoFrames()
    {
        if (!_videoFramesOn && !_videoIsGif)
        {
            _videoFramesOn = true;
            CompositionTarget.Rendering += VideoFrame;
        }
    }

    private void VideoFrame(object? sender, object args)
    {
        if (_away || _videoHost.Visibility != Visibility.Visible || !_videoBar.IsHitTestVisible
            || _player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
        {
            _videoFramesOn = false;
            CompositionTarget.Rendering -= VideoFrame;
            return;
        }
        SyncPlayerProgress();
    }

    private void SyncPlayerUi()
    {
        bool playing = _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        if (playing)
        {
            _viewerPlayer.Opacity = 1;
        }
        string glyph = playing ? PauseGlyph : PlayGlyph;
        string tip = Strings.T(playing ? "Pause" : "Play");
        Motion.Glyph(_videoPlayIcon, glyph);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_videoPlayBtn, tip);
        ToolTipService.SetToolTip(_videoPlayBtn, tip);
        if (_pipPlayIcon is not null)
        {
            Motion.Glyph(_pipPlayIcon, glyph);
        }
        UpdateSpeedButton(_videoRate);
        SyncMuteIcons();
        if (!playing)
        {
            ShowVideoBar();
            if (_pipActive && _pipOverlay is not null)
            {
                FadeElement(_pipOverlay, 1, 140);
            }
        }
        else
        {
            ScheduleVideoBarHide();
            StartVideoFrames();
            if (_pipActive && !_pipHovered && _pipOverlay is not null)
            {
                FadeElement(_pipOverlay, 0, 200);
            }
        }
    }

    private void SyncMuteIcons()
    {
        bool muted = _player.IsMuted || _player.Volume <= 0.001;
        string glyph = muted ? "\uE74F" : _player.Volume < 0.5 ? "\uE993" : "\uE767";
        string tip = Strings.T(muted ? "Unmute" : "Mute");
        _videoMuteIcon.Glyph = glyph;
        ToolTipService.SetToolTip(_videoMuteBtn, tip);
        if (_pipMuteIcon is not null)
        {
            _pipMuteIcon.Glyph = glyph;
        }
        _videoSyncingVolume = true;
        _videoVolume.Value = muted ? 0 : Math.Round(_player.Volume * 100);
        _videoSyncingVolume = false;
    }

    private void SyncPlayerProgress()
    {
        if (_player.Source is null)
        {
            return;
        }
        TimeSpan total = _player.PlaybackSession.Length();
        if (total <= TimeSpan.Zero)
        {
            return;
        }
        double at = VideoAt(total);
        double val = Math.Clamp(at / total.TotalSeconds * 1000.0, 0, 1000);
        if (!_videoScrubbing)
        {
            _videoElapsed.Text = FormatMediaTime(TimeSpan.FromSeconds(at));
            _videoDuration.Text = "/ " + FormatMediaTime(total);
            _videoLineFill.ScaleX = val / 1000.0;
            _videoSyncingSlider = true;
            _videoSeek.Value = val;
            _videoSyncingSlider = false;
        }
        if (_pipActive && !_pipScrubbing && _pipSeek is not null)
        {
            _videoSyncingSlider = true;
            _pipSeek.Value = val;
            _videoSyncingSlider = false;
        }
    }

    /// <summary>The controls as wide as the video they lie on (a sound's, on
    /// their own card under it), with what fits: on a narrow one, first the
    /// 5-second buttons go (J and L on the keyboard), then the length, the
    /// speed. The volume's slider has what is left (MainWindow.VideoVolume.cs).</summary>
    private void FitVideoBar(double stageWidth, double? videoWidth)
    {
        bool onVideo = videoWidth is not null;
        double width = videoWidth ?? Math.Round(Math.Clamp(stageWidth - 24, Math.Min(260, stageWidth), 480));
        _videoStack.Width = width;
        _videoStack.VerticalAlignment = onVideo ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        _videoScrim.Visibility = onVideo ? Visibility.Visible : Visibility.Collapsed;
        _videoControls.Background = new SolidColorBrush(onVideo ? Colors.Transparent : ColorHelper.FromArgb(0xFF, 0x2C, 0x2C, 0x2C));
        _videoControls.CornerRadius = new CornerRadius(onVideo ? 0 : 8);
        _videoControls.Margin = new Thickness(0, 0, 0, onVideo ? 0 : 12);
        _videoControls.Padding = width < 300 ? new Thickness(8, 4, 8, 6) : new Thickness(12, 6, 12, 8);

        Visibility From(double least) => width >= least ? Visibility.Visible : Visibility.Collapsed;
        _videoBackBtn.Visibility = _videoForwardBtn.Visibility = From(340);
        _videoDuration.Visibility = From(260);
        _videoSpeedBtn.Visibility = From(210);
        int leftButtons = width >= 340 ? 4 : 2, rightButtons = width >= 210 ? 2 : 1;
        FitInlineVolume(width - _videoControls.Padding.Left - _videoControls.Padding.Right
            - (leftButtons + rightButtons) * BarButtonSpace, rightButtons);
    }

    private void ShowVideoBar()
    {
        bool going = !_videoBar.IsHitTestVisible;
        _videoBar.IsHitTestVisible = true;
        if (going || _videoBar.Opacity < 0.99)
        {
            FadeElement(_videoBar, 1, 120);
        }
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            StartVideoFrames();
        }
        ScheduleVideoBarHide();
    }

    private void ScheduleVideoBarHide(int delayMs = 2600)
    {
        if (_videoIdleTimer is null)
        {
            return;
        }
        _videoIdleTimer.Stop();
        if (!_videoIsAudio && !_videoBarHovered && !_videoScrubbing
            && _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _videoIdleTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
            _videoIdleTimer.Start();
        }
    }

    private static void FadeElement(FrameworkElement target, double to, int ms) =>
        Motion.Fade(target, to, ms, Motion.DecelerateMax);

    /// <summary>So at once, whatever fade it was in.</summary>
    private static void ShowElement(FrameworkElement target, double opacity)
    {
        Motion.Cancel(target);
        target.Opacity = opacity;
    }

    private static string FormatMediaTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    // --- Floating Mini Picture-in-Picture (PiP) player -------------------------

    private void EnsurePipBuilt()
    {
        if (_pipCard is not null)
        {
            return;
        }
        _pipPlayer = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        // Top overlay bar: title + expand back to viewer + close.
        _pipTitle = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.White),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Button expandBtn = PipOverlayButton("\uEE47", Strings.T("Back to viewer"), ExpandPip);
        Button closeBtn = PipOverlayButton("\uE711", Strings.T("Close"), () => ClosePip(stop: true));
        var topRow = new Grid { ColumnSpacing = 4 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.Children.Add(_pipTitle);
        Grid.SetColumn(expandBtn, 1);
        topRow.Children.Add(expandBtn);
        Grid.SetColumn(closeBtn, 2);
        topRow.Children.Add(closeBtn);
        var topBar = new Border
        {
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 6, 6, 12),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorHelper.FromArgb(0xCC, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 1 },
                },
            },
            Child = topRow,
        };

        // Bottom overlay bar: Play/Pause + compact seek bar + Mute.
        _pipPlayIcon = new FontIcon { Glyph = PauseGlyph, FontSize = 14, Foreground = new SolidColorBrush(Colors.White) };
        Button pipPlayBtn = PipOverlayButton(_pipPlayIcon, Strings.T("Play"), () => ToggleVideoPlay(showCenterBadge: false));
        _pipMuteIcon = new FontIcon { Glyph = "\uE767", FontSize = 14, Foreground = new SolidColorBrush(Colors.White) };
        Button pipMuteBtn = PipOverlayButton(_pipMuteIcon, Strings.T("Mute"), ToggleVideoMute);
        _pipSeek = new Slider
        {
            Minimum = 0,
            Maximum = 1000,
            Value = 0,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
        };
        _pipSeek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _pipScrubbing = true), true);
        _pipSeek.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => CommitSeek(_pipSeek, ref _pipScrubbing)), true);
        _pipSeek.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => CommitSeek(_pipSeek, ref _pipScrubbing)), true);
        _pipSeek.ValueChanged += (_, args) =>
        {
            if (_videoSyncingSlider)
            {
                return;
            }
            TimeSpan total = _player.PlaybackSession.Length();
            if (total > TimeSpan.Zero)
            {
                SendVideoTo(total * (args.NewValue / 1000.0));
            }
        };

        var bottomRow = new Grid { ColumnSpacing = 4 };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomRow.Children.Add(pipPlayBtn);
        Grid.SetColumn(_pipSeek, 1);
        bottomRow.Children.Add(_pipSeek);
        Grid.SetColumn(pipMuteBtn, 2);
        bottomRow.Children.Add(pipMuteBtn);

        var bottomBar = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(6, 12, 6, 6),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = ColorHelper.FromArgb(0xCC, 0, 0, 0), Offset = 1 },
                },
            },
            Child = bottomRow,
        };

        _pipOverlay = new Grid { Opacity = 0 };
        _pipOverlay.Children.Add(topBar);
        _pipOverlay.Children.Add(bottomBar);

        var host = new Grid { Background = new SolidColorBrush(Colors.Black) };
        host.Children.Add(_pipPlayer);
        host.Children.Add(_pipOverlay);

        _pipTranslate = new TranslateTransform();
        _pipCard = new Border
        {
            Width = 340,
            Height = 192,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 20, 20),
            // Square as well, for the same reason: its bars were cut round, the
            // video under them wasn't.
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Colors.Black),
            Visibility = Visibility.Collapsed,
            RenderTransform = _pipTranslate,
            Translation = new System.Numerics.Vector3(0, 0, 32),
            Child = host,
        };
        var shadow = new ThemeShadow();
        if (_nav is not null)
        {
            shadow.Receivers.Add(_nav);
        }
        _pipCard.Shadow = shadow;
        Cursors.Clickable(_pipCard);

        // Hover reveals PiP controls; dragging repositions the mini player inside Root.
        _pipCard.PointerEntered += (_, _) =>
        {
            _pipHovered = true;
            FadeElement(_pipOverlay, 1, 140);
        };
        _pipCard.PointerExited += (_, _) =>
        {
            _pipHovered = false;
            if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                FadeElement(_pipOverlay, 0, 180);
            }
        };

        bool dragging = false;
        bool moved = false;
        Windows.Foundation.Point dragStart = default;
        double startX = 0, startY = 0;

        static bool IsInteractiveChild(DependencyObject? node, DependencyObject stop)
        {
            for (; node is not null && !ReferenceEquals(node, stop); node = VisualTreeHelper.GetParent(node))
            {
                if (node is ButtonBase or Slider)
                {
                    return true;
                }
            }
            return false;
        }

        _pipCard.PointerPressed += (_, args) =>
        {
            if (IsInteractiveChild(args.OriginalSource as DependencyObject, _pipCard))
            {
                return;
            }
            Microsoft.UI.Input.PointerPoint pt = args.GetCurrentPoint(Root);
            if (!pt.Properties.IsLeftButtonPressed)
            {
                return;
            }
            dragging = true;
            moved = false;
            dragStart = pt.Position;
            startX = _pipTranslate.X;
            startY = _pipTranslate.Y;
            _pipCard.CapturePointer(args.Pointer);
            args.Handled = true;
        };
        _pipCard.PointerMoved += (_, args) =>
        {
            if (!dragging)
            {
                return;
            }
            Windows.Foundation.Point pt = args.GetCurrentPoint(Root).Position;
            double dx = pt.X - dragStart.X;
            double dy = pt.Y - dragStart.Y;
            if (Math.Abs(dx) > 5 || Math.Abs(dy) > 5)
            {
                moved = true;
            }
            if (moved)
            {
                _pipTranslate.X = startX + dx;
                _pipTranslate.Y = startY + dy;
                ClampPipPosition();
            }
            args.Handled = true;
        };
        void EndDrag(Pointer? pointer)
        {
            if (!dragging)
            {
                return;
            }
            bool wasClick = !moved;
            dragging = false;
            if (pointer is not null)
            {
                _pipCard.ReleasePointerCapture(pointer);
            }
            if (wasClick)
            {
                ToggleVideoPlay(showCenterBadge: false);
            }
        }
        _pipCard.PointerReleased += (_, args) => EndDrag(args.Pointer);
        _pipCard.PointerCaptureLost += (_, _) => dragging = false;
        Root.SizeChanged += (_, _) => ClampPipPosition();

        Grid.SetRowSpan(_pipCard, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(_pipCard, Math.Max(1, Root.ColumnDefinitions.Count));
        Canvas.SetZIndex(_pipCard, 95);
        Root.Children.Add(_pipCard);
    }

    private void ClampPipPosition()
    {
        if (_pipCard is null || _pipTranslate is null)
        {
            return;
        }
        double minX = -(Math.Max(0, Root.ActualWidth - _pipCard.Width - 40));
        double minY = -(Math.Max(0, Root.ActualHeight - _pipCard.Height - 72));
        _pipTranslate.X = Math.Clamp(_pipTranslate.X, minX, 0);
        _pipTranslate.Y = Math.Clamp(_pipTranslate.Y, minY, 0);
    }

    private static Button PipOverlayButton(string glyph, string tip, Action click) =>
        PipOverlayButton(new FontIcon { Glyph = glyph, FontSize = 13, Foreground = new SolidColorBrush(Colors.White) }, tip, click);

    private static Button PipOverlayButton(UIElement icon, string tip, Action click)
    {
        var btn = new Button
        {
            Content = icon,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x66, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(btn, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, tip);
        btn.Click += (_, _) => click();
        return btn;
    }

    private void SizePipCard()
    {
        if (_pipCard is null)
        {
            return;
        }
        double w = _player.PlaybackSession.NaturalVideoWidth;
        double h = _player.PlaybackSession.NaturalVideoHeight;
        if (w <= 0 || h <= 0)
        {
            ViewerItem? item = _pipIndex >= 0 && _pipIndex < _pipItems.Count ? _pipItems[_pipIndex] : null;
            (w, h) = item is not null && item.Width > 0 && item.Height > 0 ? (item.Width, item.Height) : (16, 9);
        }
        if (h > w)
        {
            // Portrait phone video: sleek tall PiP card.
            double cardH = 320;
            double cardW = Math.Clamp(cardH * (w / h), 185, 240);
            _pipCard.Width = Math.Round(cardW);
            _pipCard.Height = Math.Round(cardH);
        }
        else
        {
            // Landscape video: classic 16:9-ish PiP card.
            double cardW = 360;
            double cardH = Math.Clamp(cardW * (h / w), 170, 260);
            _pipCard.Width = Math.Round(cardW);
            _pipCard.Height = Math.Round(cardH);
        }
    }

    private void EnterPip()
    {
        if (_viewerItems.Count == 0 || _videoIsAudio || _player.Source is null)
        {
            return;
        }
        EnsurePipBuilt();
        _pipItems = _viewerItems.ToList();
        _pipIndex = _viewerIndex;
        ViewerItem current = _pipItems[_pipIndex];
        _pipTitle.Text = current.Title;

        // Zero-stutter MediaPlayer handoff from full viewer to PiP mini player.
        _viewerPlayer.SetMediaPlayer(null);
        _pipPlayer.SetMediaPlayer(_player);
        _pipActive = true;
        SizePipCard();
        _pipTranslate.X = 0;
        _pipTranslate.Y = 0;
        _pipCard!.Visibility = Visibility.Visible;
        // The pointer isn't over it, wherever it was when this one last closed.
        _pipHovered = false;
        ShowElement(_pipOverlay, _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing ? 0 : 1);
        _videoTickTimer?.Start();
        SyncPlayerUi();
        SyncPlayerProgress();

        CloseViewer(keepPlaying: true);
    }

    private void ExpandPip()
    {
        if (!_pipActive || _pipItems.Count == 0)
        {
            ClosePip(stop: true);
            return;
        }
        List<ViewerItem> items = _pipItems;
        int index = Math.Clamp(_pipIndex, 0, items.Count - 1);

        _pipActive = false;
        if (_pipCard is not null)
        {
            _pipCard.Visibility = Visibility.Collapsed;
        }
        _pipPlayer.SetMediaPlayer(null);
        _viewerPlayer.SetMediaPlayer(_player);

        _viewerItems = items;
        _viewerIndex = index;
        ShowViewer(preservePlayback: true);
    }

    private void ClosePip(bool stop = true)
    {
        if (!_pipActive && _pipCard is not { Visibility: Visibility.Visible })
        {
            return;
        }
        _pipActive = false;
        if (_pipCard is not null)
        {
            _pipCard.Visibility = Visibility.Collapsed;
            _pipPlayer.SetMediaPlayer(null);
            _viewerPlayer.SetMediaPlayer(_player);
        }
        _pipItems.Clear();
        if (stop)
        {
            StopPlayer();
            _videoTickTimer?.Stop();
        }
    }
}
