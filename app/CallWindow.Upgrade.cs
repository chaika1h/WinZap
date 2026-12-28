using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// A person's voice call becoming a video call (core/src/engine/call_upgrade.rs):
/// our camera's button asks them, and a card asks us when they do. Their phone
/// gives up after five seconds, so the card is short and comes to the front.
/// </summary>
internal sealed partial class CallWindow
{
    /// <summary>They asked for video: whether we said yes, and with our
    /// camera on or not.</summary>
    public event Action<bool, bool>? VideoAnswered;

    private Border _asks = null!;
    /// <summary>What the answers take side by side, their card round them.</summary>
    private const double AnswersWidth = 440;

    /// <summary>One person's call, not a group's or a link's.</summary>
    private bool IsPersons => !_group && !_link;

    /// <summary>Our camera has a use in it. A group's voice call can't be
    /// made a video call from here, only by the others.</summary>
    private bool HasCamera => IsPersons || _video;

    private Border AsksCard(string name)
    {
        var words = new TextBlock
        {
            Text = Strings.F($"{name} wants to switch to video"),
            Style = Style("BodyStrongTextBlockStyle"),
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Assertive);
        var answers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        // One under the other where they don't fit side by side.
        _inside.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < AnswersWidth;
            answers.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
            answers.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            foreach (UIElement answer in answers.Children)
            {
                ((Button)answer).HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            }
        };
        Button Answer(string text, string tip, bool accept, bool camera)
        {
            var button = new Button { Content = text };
            ToolTipService.SetToolTip(button, tip);
            button.Click += (_, _) => AnswerVideo(accept, camera);
            answers.Children.Add(button);
            return button;
        }
        Answer(Strings.T("With my camera"), Strings.T("Switch to video with your camera on"), accept: true, camera: true).Style = Style("AccentButtonStyle");
        Answer(Strings.T("Camera off"), Strings.T("See them without being seen"), accept: true, camera: false);
        Answer(Strings.T("Not now"), Strings.T("Stay on voice"), accept: false, camera: false);
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(words);
        body.Children.Add(answers);
        _asks = new Border
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 12, 12, 20),
            MaxWidth = 420,
            Padding = new Thickness(16, 14, 16, 16),
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("AcrylicInAppFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
            BorderThickness = new Thickness(1),
            Child = body,
        };
        return _asks;
    }

    /// <summary>Whether the call has video, and who asks for it: "ours",
    /// "theirs" or nobody.</summary>
    public void SetVideoCall(bool video, string asks)
    {
        if (Ended)
        {
            return;
        }
        if (video != _video)
        {
            if (Pip)
            {
                _pipPlace = PipNow;
            }
            if (!video && _cameraOn && !_sharing)
            {
                // While there is still a button for it: its light stayed on.
                TurnCamera(false);
            }
            _video = video;
            if (video)
            {
                FollowFrames();
            }
            else
            {
                StopSharing(cameraBack: false);
            }
            ShowCamera();
            if (_compact)
            {
                // From the voice call's bar to the picture, or back.
                LayOut();
            }
            else
            {
                WatchFrames();
            }
        }
        _cameraButton.IsEnabled = _video || _state == "active";
        UpdateGroupControlsVisibility();
        ShowAsks(asks == "theirs");
    }

    private void ShowAsks(bool shown)
    {
        if (!shown)
        {
            Motion.Leave(_asks);
            return;
        }
        if (_asks.Visibility == Visibility.Visible && !Motion.Leaving(_asks))
        {
            return;
        }
        // There are but a few seconds to answer.
        SetCompact(false);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore(activateWindow: false);
        }
        Motion.Cancel(_asks);
        _asks.Visibility = Visibility.Visible;
        Motion.SlideUp(_asks, distance: 16);
    }

    private void AnswerVideo(bool accept, bool camera)
    {
        ShowAsks(false);
        VideoAnswered?.Invoke(accept, camera);
        if (accept && camera && !_cameraOn)
        {
            _cameraOn = true;
            ShowCamera();
            OpenCamera();
        }
    }

    /// <summary>It stays, or is again, a voice call, and why.</summary>
    public void NoVideo(string why)
    {
        if (Ended)
        {
            return;
        }
        if (_cameraOn)
        {
            TurnCamera(false);
        }
        StopSharing(cameraBack: false);
        Notice(why, lasting: false);
    }
}
