using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Graphics;

namespace WinZap;

/// <summary>
/// A call's own window, in Windows' own look: Mica behind, the app's light
/// or dark theme, the app and "End-to-end encrypted" in its title bar. Shows
/// whose call it is (CallWindow.Face.cs), a compact Picture-in-Picture mini-bar mode,
/// group-call participant tiles with raised hands and floating emoji reactions,
/// a waiting-room lobby banner and participants drawer for call links, pre-answer
/// mute on incoming calls, and retry/message controls when a call fails or goes
/// unanswered. A video call's picture is in CallWindow.Video.cs, a group's
/// people and their pictures in CallWindow.Tiles.cs, our own camera in
/// CallWindow.Camera.cs, the buttons under it in CallWindow.Bar.cs, the small
/// window with the picture in CallWindow.Pip.cs, a voice call becoming a video
/// call in CallWindow.Upgrade.cs, and why it looks poor, when it does, in
/// CallWindow.Weak.cs.
/// </summary>
internal sealed partial class CallWindow : Window
{
    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr window);

    private static readonly string[] CallReactionEmojis = ["👍", "❤️", "😂", "😮", "😢", "🙏", "🎉", "👏"];

    /// <summary>Windows' own red for what ends something (its close
    /// button's) and its green for what goes, the same in light and dark.</summary>
    private static readonly Windows.UI.Color Red = ColorHelper.FromArgb(0xFF, 0xC4, 0x2B, 0x1C);
    private static readonly Windows.UI.Color Green = ColorHelper.FromArgb(0xFF, 0x10, 0x7C, 0x10);
    private static readonly SolidColorBrush AdmitBrush = Theme.Paired(
        ColorHelper.FromArgb(0xFF, 0x10, 0x7C, 0x10), ColorHelper.FromArgb(0xFF, 0x6C, 0xCB, 0x5F));
    private bool _closed;

    /// <summary>Window sizes (layout points): full call, incoming ring, compact mini-bar.</summary>
    private const int CallWidth = 860;
    private const int CallHeight = 640;
    private const int RingWidth = 384;
    private const int RingHeight = 460;
    /// <summary>What the buttons under it that never give way need
    /// (CallWindow.Bar.cs), or the ringing ones side by side.</summary>
    private const int LeastWidth = 380;
    private const int CompactWidth = 356;
    private const int CompactHeight = 104;

    /// <summary>The person called, calling, or the call link URL.</summary>
    public string Peer { get; }

    /// <summary>The call's id, once known (an offer ringing here has one at once).</summary>
    public string Id { get; set; }

    /// <summary>Ringing here, not yet answered or declined.</summary>
    public bool Ringing { get; private set; }

    public bool Ended { get; private set; }

    /// <summary>Whether the user toggled pre-answer mute on the incoming call screen.</summary>
    public bool AcceptMuted => _ringMuted;

    /// <summary>The devices picked (Windows' ids; empty for its default),
    /// set by the main window from Settings.</summary>
    public string MicId { get; set; } = "";
    public string SpeakerId { get; set; } = "";
    public string CameraId { get; set; } = "";

    public event Action? Accepted;
    public event Action? Declined;
    public event Action? Silenced;
    public event Action? HungUp;
    public event Action<bool>? MuteChanged;
    public event Action<string>? ReactionPicked;
    public event Action<bool>? HandRaisedChanged;
    public event Action<string>? AdmitPressed;
    public event Action<string>? DenyPressed;
    public event Action<bool>? ApprovalChanged;
    /// <summary>The chat button: the person's chat, in the main window.</summary>
    public event Action? ChatPressed;
    /// <summary>Call again, shown when an outgoing call fails or goes unanswered.</summary>
    public event Action? CallAgainPressed;
    /// <summary>A device picked from a ▾ menu: its kind ("mic",
    /// "speaker") and Windows' id for it.</summary>
    public event Action<string, string>? DevicePicked;
    /// <summary>A group call's Add people.</summary>
    public event Action? AddPeoplePressed;
    /// <summary>Ring, beside one who didn't answer or left: their id.</summary>
    public event Action<string>? RingPressed;

    /// <summary>One of a group call's people: id, name, `ringing`/`connected`/`left`,
    /// raised hand, microphone off, what the engine knows their picture by (0
    /// with none), and whether that is their screen's.</summary>
    public sealed record Person(string Id, string Name, string State, bool HandRaised = false, bool Muted = false, uint Picture = 0, bool Shares = false)
    {
        /// <summary>They left, didn't answer or said no.</summary>
        public bool Out => State is "left" or "declined";
    }

    /// <summary>One person waiting in a call-link lobby.</summary>
    public sealed record WaitingPerson(string Id, string Jid, string Name, string State);

    private readonly WindowId _near;
    private ElementTheme _theme;
    private readonly Grid _root;
    private readonly Grid _fullLayout;
    private readonly Grid _compactLayout;
    private readonly TextBlock _compactName;
    private readonly TextBlock _compactStatus;
    private readonly Border _compactDrag;
    private readonly CallKey _compactMic;
    private readonly InfoBar _notice;
    private readonly Border _waitingBanner;
    private readonly TextBlock _waitingText;
    private readonly StackPanel _waitingActions;
    private readonly Border _reactionBanner;
    private readonly TextBlock _reactionBannerText;
    private readonly DispatcherTimer _reactionTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly Dictionary<string, string> _tileReactions = new();

    private bool _group;
    private bool _link;
    private readonly StackPanel _single;
    private readonly Grid _groupView;
    private readonly Border _drawer;
    private readonly StackPanel _drawerContent;
    private readonly ToggleSwitch _approvalSwitch;
    private bool _showingApproval;
    private bool _waitingIsAdmin;
    private IReadOnlyList<WaitingPerson> _waitingUsers = [];

    private readonly Action<string, Action<ImageSource>> _pictureFor;
    private readonly ImageSource? _selfPicture;
    /// <summary>Our own id, for our picture's colour.</summary>
    private readonly string _self;
    private IReadOnlyList<Person> _people = [];
    /// <summary>The stage, without the drawer beside it.</summary>
    private readonly Grid _inside;
    private readonly Border _stage;
    private readonly Grid _bar;
    private readonly Border _controls;
    private readonly StackPanel _ringPanel;
    private readonly StackPanel _endedButtons;
    private readonly CallKey _mic;
    private readonly RingChoice _ringMute;
    private readonly RingChoice _ringSilence;
    /// <summary>The handset on Accept, which shakes while it rings.</summary>
    private readonly PathIcon _ringSign;
    private bool _compact;
    /// <summary>A video call: from the start, or since both agreed.</summary>
    private bool _video;
    /// <summary>Closes the window a moment after the call is over.</summary>
    private DispatcherTimer? _closes;
    private bool _muted;
    private bool _ringMuted;
    private bool _ringSilenced;
    private bool _handRaised;
    private long _answered;
    private string _state = "";
    private double _scale = 1;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(1) };
    private DispatcherTimer? _noticeTimer;
    private readonly Dictionary<string, List<(string Id, string Name)>> _found = new();

    public CallWindow(string peer, string id, string name, ImageSource? picture, bool incoming, bool video, WindowId near,
        bool group = false, string caller = "", Action<string, Action<ImageSource>>? pictureFor = null, ImageSource? selfPicture = null, string self = "", bool silenced = false)
    {
        Peer = peer;
        Id = id;
        Ringing = incoming;
        _ringSilenced = silenced;
        _video = video;
        _near = near;
        _group = group;
        _link = peer.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        // Made with video: seen from the start. Answered, or gone into by a
        // link: only if it is said so.
        _cameraOn = _video && !incoming && !_link;
        _pictureFor = pictureFor ?? ((_, _) => { });
        _selfPicture = selfPicture;
        _self = self;
        _theme = Theme.Current;
        Title = name.Length > 0 ? $"{name} – WinZap" : "WinZap";
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new MicaBackdrop();

        _root = new Grid { RequestedTheme = _theme };

        // --- Full call layout -------------------------------------------------------
        _fullLayout = new Grid();
        _fullLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        _fullLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _fullLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleBar = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        // The last of them in what is left of the bar, up to the window's
        // buttons: too long for it, it ends in "…" rather than cut through.
        var heading = new Grid
        {
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 140, 0),
        };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        FrameworkElement logo = Logo.Make(20);
        logo.Margin = new Thickness(4);
        heading.Children.Add(logo);
        var appName = new TextBlock { Text = "WinZap", Style = Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(appName, 1);
        heading.Children.Add(appName);
        var encrypted = new Grid { ColumnSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
        encrypted.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        encrypted.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        encrypted.Children.Add(FluentIcons.MakeSmall(FluentIcons.Small.Lock, 12, Theme.Brush("TextFillColorSecondaryBrush")));
        var encryptedWords = new TextBlock
        {
            Text = Strings.T("End-to-end encrypted"),
            Style = Style("CaptionTextBlockStyle"),
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(encryptedWords, 1);
        encrypted.Children.Add(encryptedWords);
        Grid.SetColumn(encrypted, 2);
        heading.Children.Add(encrypted);
        titleBar.Children.Add(heading);
        _fullLayout.Children.Add(titleBar);
        SetTitleBar(titleBar);

        _single = Face(peer, name, picture, group, incoming, caller);
        _groupView = GroupView();

        // Waiting room banner (call links when someone is waiting for approval).
        _waitingText = new TextBlock { Style = Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _waitingActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var waitingRow = new Grid { ColumnSpacing = 12 };
        waitingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        waitingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        waitingRow.Children.Add(_waitingText);
        Grid.SetColumn(_waitingActions, 1);
        waitingRow.Children.Add(_waitingActions);
        _waitingBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 560,
            Margin = new Thickness(12, 12, 12, 0),
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = waitingRow,
        };

        // Floating reaction pill (bottom-center of stage).
        _reactionBannerText = new TextBlock { Style = Style("BodyStrongTextBlockStyle"), FontSize = 18 };
        _reactionBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16),
            Padding = new Thickness(16, 8, 16, 8),
            CornerRadius = new CornerRadius(20),
            Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = _reactionBannerText,
        };
        _reactionTimer.Tick += (_, _) =>
        {
            _reactionTimer.Stop();
            _reactionBanner.Visibility = Visibility.Collapsed;
            if (_tileReactions.Count > 0)
            {
                _tileReactions.Clear();
                UpdateTiles();
            }
        };

        // InfoBar for warnings & device-switched confirmations.
        _notice = new InfoBar
        {
            IsOpen = false,
            IsClosable = true,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 560,
            Margin = new Thickness(12),
        };

        // Participants / Lobby side drawer (toggled from the controls bar).
        _approvalSwitch = new ToggleSwitch
        {
            Header = Strings.T("Require approval to join"),
            OnContent = Strings.T("On"),
            OffContent = Strings.T("Off"),
            Visibility = Visibility.Collapsed,
        };
        _approvalSwitch.Toggled += (_, _) =>
        {
            if (!_showingApproval)
            {
                ApprovalChanged?.Invoke(_approvalSwitch.IsOn);
            }
        };
        _drawerContent = new StackPanel { Spacing = 8, Padding = new Thickness(14) };
        var drawerScroll = new ScrollViewer { Content = _drawerContent };
        _drawer = new Border
        {
            Width = 272,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 12, 0),
            CornerRadius = new CornerRadius(8),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("LayerFillColorDefaultBrush"),
            Child = drawerScroll,
        };

        var stageContent = new Grid();
        stageContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stageContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _inside = new Grid();
        _inside.Children.Add(_single);
        _inside.Children.Add(_groupView);
        _inside.Children.Add(Screen(name));
        _inside.Children.Add(MirrorBox());
        _inside.Children.Add(WeakLabel());
        _inside.Children.Add(AsksCard(name));
        _inside.Children.Add(_waitingBanner);
        _inside.Children.Add(_reactionBanner);
        _inside.Children.Add(_notice);
        _inside.SizeChanged += (_, _) => PlaceMirror();
        _stage = new Border
        {
            Margin = new Thickness(12, 0, 12, 0),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            Child = _inside,
        };
        stageContent.Children.Add(_stage);
        Grid.SetColumn(_drawer, 1);
        stageContent.Children.Add(_drawer);
        Grid.SetRow(stageContent, 1);
        _fullLayout.Children.Add(stageContent);

        // --- Controls bar -----------------------------------------------------------
        _mic = new CallKey(FluentIcons.Mic, Strings.T("Mute"), ToggleMute);
        _micGroup.Children.Add(_mic.Button);
        _micGroup.Children.Add(CallKey.Chooser($"{Strings.T("Microphone")}, {Strings.T("Speakers")}",
            DeviceMenu(("mic", Strings.T("Microphone")), ("speaker", Strings.T("Speakers")))));
        _buttons.Children.Add(_micGroup);
        _buttons.Children.Add(CameraButton());
        _buttons.Children.Add(Divider());
        _buttons.Children.Add(Between());
        Button hangUp = HangUpButton(66, CallKey.Size, 24);
        hangUp.Margin = new Thickness(8, 0, 0, 0);
        _buttons.Children.Add(hangUp);
        _controls = Ui.FloatingCard(_buttons, 18);
        _controls.Padding = new Thickness(7);
        _controls.HorizontalAlignment = HorizontalAlignment.Center;
        _controls.Background = Theme.Brush("SolidBackgroundFillColorQuarternaryBrush");

        // Incoming call controls: pre-answer mic toggle + Silence ringtone + Decline / Accept.
        _ringMute = new RingChoice(FluentIcons.Mic, Strings.T("Mic on"), Strings.T("Answer muted"), () => UpdateRingMute(!_ringMuted));
        _ringSilence = new RingChoice(FluentIcons.Bell, Strings.T("Silence"), Strings.T("Silence"), () =>
        {
            if (_ringSilenced)
            {
                return;
            }
            _ringSilenced = true;
            ShowSilenced();
            SetStatus(IncomingLabel());
            Silenced?.Invoke();
        });
        ShowSilenced();

        var ringOptions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _ringMute.Button, RingCamera(), _ringSilence.Button },
        };

        var ringButtons = new Grid { ColumnSpacing = 10 };
        ringButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ringButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Button decline = Filled(Red, Labelled(FluentIcons.HangUp, Strings.T("Decline"), out _), Strings.T("Decline"), () => Declined?.Invoke(), 48);
        decline.HorizontalAlignment = HorizontalAlignment.Stretch;
        ringButtons.Children.Add(decline);
        Button accept = Filled(Green, Labelled(FluentIcons.CallNow, Strings.T("Accept"), out _ringSign), Strings.T("Accept"), () => Accepted?.Invoke(), 48);
        accept.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(accept, 1);
        ringButtons.Children.Add(accept);

        _ringPanel = new StackPanel { Spacing = 16, Margin = new Thickness(8, 0, 8, 6) };
        _ringPanel.Children.Add(ringOptions);
        _ringPanel.Children.Add(ringButtons);

        // Call-failed / unanswered controls: Call again, Message, Close.
        _endedButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Button callAgain = Filled(Green, Labelled(FluentIcons.CallNow, Strings.T("Call again"), out _), Strings.T("Call again"), () => CallAgainPressed?.Invoke(), 44);
        _endedButtons.Children.Add(callAgain);
        if (peer.Contains('@'))
        {
            _endedButtons.Children.Add(Round(FluentIcons.Chat, Strings.T("Message"), () =>
            {
                ChatPressed?.Invoke();
                Close();
            }));
        }
        _endedButtons.Children.Add(Round(FluentIcons.Dismiss, Strings.T("Close"), Close));

        _bar = new Grid { Margin = new Thickness(12, 4, 12, 14) };
        _bar.Children.Add(About(name));
        _bar.Children.Add(_controls);
        _bar.Children.Add(_ringPanel);
        _bar.Children.Add(_endedButtons);
        _bar.SizeChanged += (_, _) => FitBar();
        _buttons.SizeChanged += (_, _) => FitBar();
        Grid.SetRow(_bar, 2);
        _fullLayout.Children.Add(_bar);

        // --- Compact Picture-in-Picture mini-bar layout -----------------------------
        Grid compactFace = CompactFace(peer, name, picture, group);
        _compactName = new TextBlock
        {
            Text = name,
            Style = Style("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        _compactStatus = new TextBlock
        {
            Style = Style("CaptionTextBlockStyle"),
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        var compactText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        compactText.Children.Add(WithMuted(_compactName, name, 12, HorizontalAlignment.Left));
        compactText.Children.Add(_compactStatus);

        _compactMic = new CallKey(FluentIcons.Mic, Strings.T("Mute"), ToggleMute, 38, 20);
        var expand = new CallKey(FluentIcons.Expand, Strings.T("Expand call"), () => SetCompact(false), 38, 20);
        Button compactHangUp = HangUpButton(44, 38, 20);

        var compactControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        compactControls.Children.Add(_compactMic.Button);
        compactControls.Children.Add(expand.Button);
        compactControls.Children.Add(compactHangUp);

        _compactDrag = new Border
        {
            Height = 28,
            Background = new SolidColorBrush(Colors.Transparent),
        };

        var compactRow = new Grid
        {
            Padding = new Thickness(12, 4, 12, 10),
            ColumnSpacing = 10,
        };
        compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compactRow.Children.Add(compactFace);
        Grid.SetColumn(compactText, 1);
        compactRow.Children.Add(compactText);
        Grid.SetColumn(compactControls, 2);
        compactRow.Children.Add(compactControls);

        _compactLayout = new Grid
        {
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _compactLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        _compactLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _compactLayout.Children.Add(_compactDrag);
        Grid.SetRow(compactRow, 1);
        _compactLayout.Children.Add(compactRow);

        _root.Children.Add(_light);
        _root.Children.Add(_fullLayout);
        _root.Children.Add(_compactLayout);
        _root.Children.Add(PipLayout(peer, name, picture, group));
        ShowPipMute();
        ShowLight(Faces.Glow(peer));
        DressStage();
        Content = _root;
        Veil.Give(_root);

        ShowCamera();
        ShowShare();
        _ = FindDevicesAsync();
        _ticker.Tick += (_, _) => ShowTime();
        SetState(incoming ? "incoming" : "calling", 0, false);
        Closed += (_, _) =>
        {
            _closed = true;
            Veil.Take(_root);
            _ticker.Stop();
            _noticeTimer?.Stop();
            _reactionTimer.Stop();
            _closes?.Stop();
            _picker?.Close();
            CloseDialogs();
            LetGoOfCamera();
            Motion.LetGo(_root);
            if (Ended)
            {
                return;
            }
            Ended = true;
            if (Ringing)
            {
                Declined?.Invoke();
            }
            else
            {
                HungUp?.Invoke();
            }
        };
        Place(incoming);
        if (video)
        {
            FollowFrames();
        }
    }

    // --- placement & compact mode ---------------------------------------------------

    private void Place(bool incoming)
    {
        uint dpi = 0;
        try
        {
            dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
        catch (Exception)
        {
        }
        _scale = dpi > 0 ? dpi / 96.0 : 1;
        ApplyPresenter(compact: false);
        try
        {
            AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "WinZap.ico"));
        }
        catch (Exception)
        {
        }
        Theme.TitleBar(AppWindow, _theme);
        if (incoming)
        {
            RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var size = new SizeInt32((int)(RingWidth * _scale), (int)(RingHeight * _scale));
            int margin = (int)(12 * _scale);
            AppWindow.MoveAndResize(new RectInt32(work.X + work.Width - size.Width - margin, work.Y + work.Height - size.Height - margin, size.Width, size.Height));
        }
        else
        {
            CallSize();
        }
    }

    private void ApplyPresenter(bool compact, bool pip = false)
    {
        try
        {
            OverlappedPresenter presenter = OverlappedPresenter.Create();
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = !compact || pip;
            presenter.IsMaximizable = !compact;
            presenter.PreferredMinimumWidth = (int)((pip ? PipPlace.LeastWide : compact ? CompactWidth : LeastWidth) * _scale);
            presenter.PreferredMinimumHeight = (int)((pip ? PipPlace.LeastHigh : compact ? CompactHeight : 400) * _scale);
            if (pip)
            {
                presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            }
            AppWindow.SetPresenter(presenter);
        }
        catch (Exception)
        {
        }
        HideTitle(pip);
    }

    private void SetCompact(bool compact)
    {
        if (_compact == compact || (compact && Ended))
        {
            return;
        }
        if (Pip)
        {
            _pipPlace = PipNow;
        }
        _compact = compact;
        _picker?.Close();
        LayOut();
    }

    /// <summary>The call whole, its picture alone, or a voice call's bar.</summary>
    private void LayOut()
    {
        bool compact = _compact, pip = Pip;
        _fullLayout.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _compactLayout.Visibility = compact && !pip ? Visibility.Visible : Visibility.Collapsed;
        _pip.Visibility = pip ? Visibility.Visible : Visibility.Collapsed;
        HouseTiles();
        ApplyPresenter(compact, pip);
        WatchFrames();
        if (pip)
        {
            SetTitleBar(_pipStrip);
            PlacePip();
        }
        else if (compact)
        {
            SetTitleBar(_compactDrag);
            RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var size = new SizeInt32((int)(CompactWidth * _scale), (int)(CompactHeight * _scale));
            int margin = (int)(16 * _scale);
            AppWindow.MoveAndResize(new RectInt32(work.X + work.Width - size.Width - margin, work.Y + margin, size.Width, size.Height));
        }
        else
        {
            if (_fullLayout.Children[0] is UIElement bar)
            {
                SetTitleBar(bar);
            }
            CallSize();
        }
    }

    private void CallSize()
    {
        RectInt32 work = DisplayArea.GetFromWindowId(_near, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(CallWidth * _scale), work.Width * 9 / 10);
        int height = Math.Min((int)(CallHeight * _scale), work.Height * 9 / 10);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
    }

    public void Open(bool activate)
    {
        AppWindow.Show(activate);
        Activate();
    }

    public void SetPicture(ImageSource? picture)
    {
        if (picture is not null && !Ended)
        {
            Faces.Fill(_picture, picture);
            Faces.Fill(_compactPicture, picture);
            Faces.Fill(_pipPicture, picture);
        }
    }

    public void SetTheme(ElementTheme theme)
    {
        if (theme == _theme || _closed)
        {
            return;
        }
        ElementTheme from = _theme;
        _theme = theme;
        _root.RequestedTheme = theme;
        Theme.Swap(from, theme, new DependencyObject[] { _root });
        Theme.TitleBar(AppWindow, theme);
        ShowLight(_tone);
    }

    // --- state & live signals -------------------------------------------------------

    public void SetState(string state, long answered, bool muted, bool handRaised = false, bool group = false, bool link = false)
    {
        if (group)
        {
            _group = true;
        }
        if (link)
        {
            _link = true;
        }
        bool wasRinging = _state == "incoming";
        bool other = state != _state;
        _state = state;
        ShowShare();
        UpdateGroupControlsVisibility();
        if (state != "incoming")
        {
            Ringing = false;
        }
        bool ringing = state == "incoming";
        _ringPanel.Visibility = ringing ? Visibility.Visible : Visibility.Collapsed;
        _controls.Visibility = ringing ? Visibility.Collapsed : Visibility.Visible;
        _endedButtons.Visibility = Visibility.Collapsed;
        Ripple(state is "incoming" or "calling" or "ringing");
        if (other && ringing)
        {
            Motion.Ring(_ringSign, _ringSign.Width);
        }
        if (wasRinging && !ringing)
        {
            Motion.Settle(_ringSign);
            SizeFace(FaceSize);
            _name.FontSize = 28;
            _status.FontSize = 16;
            _hushRoom.Visibility = Visibility.Visible;
            if (_calling is not null)
            {
                _calling.Visibility = Visibility.Collapsed;
            }
            CallSize();
            SetPeople(_people);
            Motion.SlideUp(_single, 16);
            Motion.SlideUp(_controls, 16);
        }
        _answered = answered;
        if (muted != _muted)
        {
            _muted = muted;
            ShowMute();
        }
        if (handRaised != _handRaised)
        {
            _handRaised = handRaised;
            ShowHand();
            UpdateTiles();
        }
        SetStatus(state switch
        {
            "incoming" => IncomingLabel(),
            "calling" => Strings.T("Calling…"),
            "ringing" => Strings.T("Ringing…"),
            "connecting" => Strings.T("Connecting…"),
            _ => _said,
        });
        if (state == "active" && answered > 0)
        {
            ShowTime();
            _ticker.Start();
        }
    }

    private string IncomingLabel()
    {
        string label = _group
            ? (_video ? Strings.T("Incoming group video call") : Strings.T("Incoming group voice call"))
            : (_video ? Strings.T("Incoming video call") : Strings.T("Incoming voice call"));
        return _ringSilenced ? $"{label} · {Strings.T("Silenced")}" : label;
    }

    /// <summary>Shows a floating reaction pill in the call stage and on the sender's tile.</summary>
    public void ShowReaction(string participant, string name, string emoji, bool removed)
    {
        if (Ended || removed || emoji.Length == 0)
        {
            return;
        }
        _reactionBannerText.Text = name.Length > 0 ? $"{emoji}  {name}" : emoji;
        _reactionBanner.Visibility = Visibility.Visible;
        _tileReactions[participant] = emoji;
        UpdateTiles();
        _reactionTimer.Stop();
        _reactionTimer.Start();
    }

    /// <summary>Updates the call-link waiting room banner and lobby section in the drawer.</summary>
    public void SetWaitingRoom(bool enabled, bool isAdmin, IReadOnlyList<WaitingPerson> users)
    {
        _waitingIsAdmin = isAdmin;
        _waitingUsers = users;
        _showingApproval = true;
        _approvalSwitch.IsOn = enabled;
        _approvalSwitch.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
        _showingApproval = false;

        List<WaitingPerson> pending = users.Where(u => !string.Equals(u.State, "admitted", StringComparison.OrdinalIgnoreCase)).ToList();
        if (isAdmin && pending.Count > 0 && !Ended)
        {
            WaitingPerson first = pending[0];
            _waitingText.Text = pending.Count == 1
                ? Strings.F($"{first.Name} wants to join")
                : Strings.F($"{first.Name} and {pending.Count - 1} others want to join");
            _waitingActions.Children.Clear();
            var admit = new Button
            {
                Style = Style("AccentButtonStyle"),
                Content = Labelled(FluentIcons.Tick, Strings.T("Admit"), out _),
                Padding = new Thickness(10, 4, 10, 4),
            };
            admit.Click += (_, _) => AdmitPressed?.Invoke(first.Jid);
            var deny = new Button
            {
                Content = Labelled(FluentIcons.Dismiss, Strings.T("Deny"), out _),
                Padding = new Thickness(10, 4, 10, 4),
            };
            deny.Click += (_, _) => DenyPressed?.Invoke(first.Jid);
            _waitingActions.Children.Add(admit);
            _waitingActions.Children.Add(deny);
            _waitingBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _waitingBanner.Visibility = Visibility.Collapsed;
        }

        if (_drawer.Visibility == Visibility.Visible)
        {
            RebuildDrawer();
        }
    }

    /// <summary>The call is over: failed/unanswered calls offer Call again &amp; Message;
    /// normal endings close automatically after a short pause.</summary>
    public void End(string reason, string detail)
    {
        if (Ended)
        {
            return;
        }
        Ended = true;
        Ringing = false;
        _picker?.Close();
        CloseDialogs();
        _ticker.Stop();
        _reactionTimer.Stop();
        _waitingBanner.Visibility = Visibility.Collapsed;
        Fade();
        // Small, it says so where it is, and goes; large only for its buttons.
        bool showRetry = reason is "declined" or "unanswered" or "failed" or "lost";
        if (_compact && showRetry)
        {
            SetCompact(false);
        }
        SetVideo(0);
        SetWeak("");
        ShowAsks(false);
        ShowTiles(false);
        LetGoOfTiles();
        ForgetSharing();
        CloseCamera();
        ShowPipOver(true);

        _controls.Visibility = Visibility.Collapsed;
        _ringPanel.Visibility = Visibility.Collapsed;
        _endedButtons.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        _bar.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        for (int at = 0; showRetry && at < _endedButtons.Children.Count; at++)
        {
            Motion.Rise((FrameworkElement)_endedButtons.Children[at], at, 50);
        }

        SetStatus(reason switch
        {
            "declined" => Strings.T("Declined", "call"),
            "unanswered" => Strings.T("No answer"),
            "missed" => Strings.T("Missed call"),
            "elsewhere" => Strings.T("Answered on another device"),
            "declined_elsewhere" => Strings.T("Declined on another device"),
            "lost" => Strings.T("Connection lost"),
            "failed" => detail.Contains("microphone", StringComparison.OrdinalIgnoreCase) || detail.Contains("speaker", StringComparison.OrdinalIgnoreCase)
                ? Strings.T("Couldn't use your microphone or speakers")
                : Strings.T("Couldn't connect the call"),
            _ => Strings.T("Call ended"),
        });
        if (_answered > 0 && reason is "ended" or "lost")
        {
            SetStatus(_said + " · " + Format.Duration(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _answered)));
        }

        if (!showRetry)
        {
            DispatcherTimer closes = _closes = new DispatcherTimer { Interval = TimeSpan.FromSeconds(reason is "missed" or "elsewhere" or "declined_elsewhere" ? 0.8 : 2) };
            closes.Tick += (_, _) =>
            {
                closes.Stop();
                Close();
            };
            closes.Start();
        }
    }

    public void Dismiss()
    {
        Ended = true;
        Ringing = false;
        _ticker.Stop();
        Close();
    }

    /// <summary>A dialog over it goes: the call is over, or WinZap locked.</summary>
    public void CloseDialogs()
    {
        if (Content?.XamlRoot is not XamlRoot root)
        {
            return;
        }
        foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            (popup.Child as ContentDialog)?.Hide();
        }
    }

    public void Notice(string text, bool lasting = true)
    {
        _noticeTimer?.Stop();
        _notice.Message = text;
        _notice.Severity = lasting ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        _notice.IsOpen = text.Length > 0;
        if (!lasting && text.Length > 0)
        {
            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _noticeTimer.Tick += (_, _) =>
            {
                _noticeTimer?.Stop();
                _notice.IsOpen = false;
            };
            _noticeTimer.Start();
        }
    }

    /// <summary>The time is on already, and only goes on.</summary>
    private bool _timed;

    private void ShowTime()
    {
        if (_state == "active" && _answered > 0 && !Ended)
        {
            SetStatus(Format.Duration(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _answered)), still: _timed);
            _timed = true;
        }
    }

    private void UpdateGroupControlsVisibility()
    {
        _cameraGroup.Visibility = HasCamera ? Visibility.Visible : Visibility.Collapsed;
        FitBar();
    }

    private void UpdateRingMute(bool muted)
    {
        _ringMuted = muted;
        _ringMute.Show(muted ? FluentIcons.MicOff : FluentIcons.Mic, muted ? Strings.T("Answer muted") : Strings.T("Mic on"),
            muted ? Strings.T("Unmute") : Strings.T("Answer muted"), muted);
    }

    private void ShowSilenced()
    {
        _ringSilence.Show(_ringSilenced ? FluentIcons.BellOff : FluentIcons.Bell, Strings.T(_ringSilenced ? "Silenced" : "Silence"),
            Strings.T(_ringSilenced ? "Silenced" : "Silence"), _ringSilenced);
    }

    private void SetOwnHand(bool raised)
    {
        _handRaised = raised;
        ShowHand();
        HandRaisedChanged?.Invoke(raised);
        UpdateTiles();
    }

    private void ShowHand() => _hand.Show(_handRaised ? FluentIcons.HandUp : FluentIcons.Hand,
        _handRaised ? Strings.T("Lower hand") : Strings.T("Raise hand"), _handRaised ? KeyLook.On : KeyLook.Plain);

    private void CopyCallLink()
    {
        if (!_link || Peer.Length == 0)
        {
            return;
        }
        var package = new DataPackage();
        package.SetText(Peer);
        Clipboard.SetContent(package);
        Notice(Strings.T("Call link copied"), lasting: false);
    }

    private void ToggleDrawer()
    {
        bool open = _drawer.Visibility != Visibility.Visible;
        if (open)
        {
            RebuildDrawer();
            Motion.SlideIn(_drawer);
        }
        else
        {
            Motion.SlideOut(_drawer);
        }
    }

    private void RebuildDrawer()
    {
        _drawerContent.Children.Clear();
        var headerRow = new Grid();
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.Children.Add(new TextBlock
        {
            Text = Strings.T("Participants"),
            Style = Style("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        Button close = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Close"), ToggleDrawer, 30, 30, 15);
        Grid.SetColumn(close, 1);
        headerRow.Children.Add(close);
        _drawerContent.Children.Add(headerRow);

        if (_link)
        {
            var copy = new Button
            {
                Content = Labelled(FluentIcons.Link, Strings.T("Copy call link"), out _),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            copy.Click += (_, _) => CopyCallLink();
            _drawerContent.Children.Add(copy);
        }

        if (_waitingIsAdmin)
        {
            _drawerContent.Children.Add(_approvalSwitch);
        }

        List<WaitingPerson> pending = _waitingUsers.Where(u => !string.Equals(u.State, "admitted", StringComparison.OrdinalIgnoreCase)).ToList();
        if (pending.Count > 0)
        {
            _drawerContent.Children.Add(new TextBlock
            {
                Text = Strings.F($"Waiting ({pending.Count})"),
                Style = Style("CaptionTextBlockStyle"),
                Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
                Margin = new Thickness(0, 6, 0, 0),
            });
            foreach (WaitingPerson person in pending)
            {
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock
                {
                    Text = person.Name,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (_waitingIsAdmin)
                {
                    Button admit = InfoPieces.Quiet(FluentIcons.Make(FluentIcons.Tick, 18, AdmitBrush), 32, Strings.T("Admit"), () => AdmitPressed?.Invoke(person.Jid));
                    admit.Width = 32;
                    Grid.SetColumn(admit, 1);
                    row.Children.Add(admit);

                    Button deny = InfoPieces.Quiet(FluentIcons.Make(FluentIcons.Dismiss, 16, InfoPieces.Danger), 32, Strings.T("Deny"), () => DenyPressed?.Invoke(person.Jid));
                    deny.Width = 32;
                    Grid.SetColumn(deny, 2);
                    row.Children.Add(deny);
                }
                _drawerContent.Children.Add(row);
            }
        }

        _drawerContent.Children.Add(new TextBlock
        {
            Text = Strings.F($"In call ({1 + _people.Count(p => p.State == "connected")})"),
            Style = Style("CaptionTextBlockStyle"),
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            Margin = new Thickness(0, 6, 0, 0),
        });
        _drawerFaces.Clear();
        _drawerContent.Children.Add(DrawerPersonRow("", Strings.T("You"),
            _sharing ? Strings.T("Sharing your screen") : _muted ? Strings.T("Muted") : "", _handRaised));
        foreach (Person person in _people.Where(person => !person.Out))
        {
            string sub = person.State == "ringing" ? Strings.T("Ringing…")
                : person.Shares ? Strings.T("Sharing their screen") : person.Muted ? Strings.T("Muted") : "";
            _drawerContent.Children.Add(DrawerPersonRow(person.Id, person.Name, sub, person.HandRaised));
        }

        List<Person> left = _people.Where(person => person.Out).ToList();
        if (left.Count == 0)
        {
            return;
        }
        _drawerContent.Children.Add(new TextBlock
        {
            Text = Strings.T("Not in the call"),
            Style = Style("CaptionTextBlockStyle"),
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            Margin = new Thickness(0, 6, 0, 0),
        });
        foreach (Person person in left)
        {
            Grid row = DrawerPersonRow(person.Id, person.Name, person.State == "declined" ? Strings.T("Declined", "call") : "", handRaised: false);
            Button ring = InfoPieces.Tool(FluentIcons.Bell, Strings.T("Ring"), () => RingPressed?.Invoke(person.Id), 32, 32, 17);
            AutomationProperties.SetName(ring, $"{Strings.T("Ring")}, {person.Name}");
            Grid.SetColumn(ring, 2);
            row.Children.Add(ring);
            _drawerContent.Children.Add(row);
        }
    }

    /// <summary>The photos in the list, kept while it is made again, and the
    /// faces in it that one may still come for.</summary>
    private readonly Dictionary<string, ImageSource> _drawerPhotos = new();
    private readonly Dictionary<string, PersonPicture> _drawerFaces = new();
    private readonly HashSet<string> _drawerAsked = new();

    /// <param name="id">Whose; empty for us.</param>
    private PersonPicture DrawerFace(string id, string name)
    {
        if (id.Length == 0)
        {
            return Faces.Make(_self, name, 36, _selfPicture);
        }
        PersonPicture face = Faces.Make(id, name, 36, _drawerPhotos.GetValueOrDefault(id));
        _drawerFaces[id] = face;
        if (_drawerAsked.Add(id))
        {
            // One without a photo may be waited for longer than the call lasts.
            var window = new WeakReference<CallWindow>(this);
            _pictureFor(id, photo =>
            {
                if (window.TryGetTarget(out CallWindow? its))
                {
                    its._drawerPhotos[id] = photo;
                    if (its._drawerFaces.TryGetValue(id, out PersonPicture? shown))
                    {
                        Faces.Fill(shown, photo);
                    }
                }
            });
        }
        return face;
    }

    private Grid DrawerPersonRow(string id, string name, string subtitle, bool handRaised)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel();
        labels.VerticalAlignment = VerticalAlignment.Center;
        labels.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (subtitle.Length > 0)
        {
            labels.Children.Add(new TextBlock
            {
                Text = subtitle,
                Style = Style("CaptionTextBlockStyle"),
                Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            });
        }
        Grid.SetColumn(labels, 1);
        row.Children.Add(DrawerFace(id, name));
        row.Children.Add(labels);
        if (handRaised)
        {
            var hand = new TextBlock { Text = "✋", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(hand, 2);
            row.Children.Add(hand);
        }
        return row;
    }

    private void ToggleMute()
    {
        _muted = !_muted;
        ShowMute();
        MuteChanged?.Invoke(_muted);
    }

    private void ShowMute()
    {
        UpdateTiles();
        if (_drawer.Visibility == Visibility.Visible)
        {
            RebuildDrawer();
        }
        string icon = _muted ? FluentIcons.MicOff : FluentIcons.Mic, tip = _muted ? Strings.T("Unmute") : Strings.T("Mute");
        KeyLook look = _muted ? KeyLook.Off : KeyLook.Plain;
        _mic.Show(icon, tip, look);
        _compactMic.Show(icon, tip, look);
        ShowPipMute();
    }

    // --- reactions flyout & audio devices -------------------------------------------

    private Flyout ReactionFlyout()
    {
        // In a window of its own: a narrow call's hasn't room for them all.
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Top, ShouldConstrainToRootBounds = false };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (string emoji in CallReactionEmojis)
        {
            string picked = emoji;
            var btn = new Button
            {
                Content = new TextBlock { Text = picked, FontSize = 20 },
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            btn.Click += (_, _) =>
            {
                flyout.Hide();
                ReactionPicked?.Invoke(picked);
            };
            row.Children.Add(btn);
        }
        flyout.Content = row;
        flyout.Opened += (_, _) => ThemePopup();
        return flyout;
    }

    /// <summary>A button's ▾: the devices of each kind ("mic", "speaker" or
    /// "camera"), under its heading.</summary>
    private MenuFlyout DeviceMenu(params (string Key, string Heading)[] kinds)
    {
        // Our own motion, as every menu's (Ui.WindowMenu); but in a window of
        // its own, as the call's may be too small for the devices' names.
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top, AreOpenCloseAnimationsEnabled = false };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach ((string key, string heading) in kinds)
            {
                if (menu.Items.Count > 0)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
                AddDevices(menu, heading, key, key switch { "mic" => MicId, "speaker" => SpeakerId, _ => CameraId });
            }
        };
        menu.Opened += (_, _) =>
        {
            ThemePopup();
            Motion.MenuIn(menu);
        };
        menu.Closed += (_, _) => _ = FindDevicesAsync();
        return menu;
    }

    private void ThemePopup()
    {
        if (Content?.XamlRoot is XamlRoot root)
        {
            foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
            {
                if (popup.Child is FrameworkElement child && child.RequestedTheme != _theme)
                {
                    child.RequestedTheme = _theme;
                }
            }
        }
    }

    private async Task FindDevicesAsync()
    {
        foreach ((string key, DeviceClass kind) in new[] { ("mic", DeviceClass.AudioCapture), ("speaker", DeviceClass.AudioRender), ("camera", DeviceClass.VideoCapture) })
        {
            try
            {
                DeviceInformationCollection found = await DeviceInformation.FindAllAsync(kind);
                _found[key] = found.Where(device => device.IsEnabled).Select(device => (device.Id, device.Name)).ToList();
            }
            catch (Exception)
            {
            }
        }
    }

    private void AddDevices(MenuFlyout menu, string heading, string key, string current)
    {
        menu.Items.Add(new MenuFlyoutItem { Text = heading, IsEnabled = false });
        var choices = new List<(string Id, string Name)> { ("", Strings.T("Windows' default")) };
        if (_found.TryGetValue(key, out List<(string Id, string Name)>? found))
        {
            choices.AddRange(found);
        }
        foreach ((string id, string name) in choices)
        {
            var item = new RadioMenuFlyoutItem { Text = name, GroupName = key, IsChecked = id == current };
            item.Click += (_, _) =>
            {
                if (key == "mic")
                {
                    MicId = id;
                    Notice(Strings.F($"Switched microphone to {name}"), lasting: false);
                }
                else if (key == "camera")
                {
                    ChangeCamera(id);
                }
                else
                {
                    SpeakerId = id;
                    Notice(Strings.F($"Switched speakers to {name}"), lasting: false);
                }
                DevicePicked?.Invoke(key, id);
            };
            menu.Items.Add(item);
        }
    }

    // --- UI helpers -----------------------------------------------------------------

    private static Style Style(string key) => (Style)Application.Current.Resources[key];

    private static TextBlock Secondary(string style) => new()
    {
        Style = Style(style),
        Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>An icon and a word, in the button's own colour.</summary>
    private static StackPanel Labelled(string icon, string text, out PathIcon sign)
    {
        sign = FluentIcons.Sign(icon);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children = { sign, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
        };
    }

    private static void Tip(FrameworkElement element, string tip)
    {
        ToolTipService.SetToolTip(element, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, tip);
    }

    /// <summary>What ends the call. Its handset lifts a little as it is
    /// pointed at.</summary>
    private Button HangUpButton(double width, double height, double drawn)
    {
        PathIcon sign = FluentIcons.Sign(FluentIcons.HangUp, drawn);
        var lift = new RotateTransform();
        sign.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        sign.RenderTransform = lift;
        Button button = Filled(Red, sign, Strings.T("End call"), () => HungUp?.Invoke(), height);
        button.Width = width;
        button.Padding = new Thickness(0);
        button.PointerEntered += (_, _) => Motion.Turn(lift, -10);
        button.PointerExited += (_, _) => Motion.Turn(lift, 0);
        return button;
    }

    /// <summary>One beside <see cref="Filled"/>, of the button's usual colour.</summary>
    private static Button Round(string icon, string text, Action click)
    {
        var button = new Button
        {
            Content = Labelled(icon, text, out _),
            Height = 44,
            Padding = new Thickness(17, 0, 20, 0),
            CornerRadius = new CornerRadius(22),
        };
        Tip(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A button in a colour of its own, whatever the app's is: red
    /// for no, green for yes (with the app in red, Accept looked as Decline
    /// does).</summary>
    private static Button Filled(Windows.UI.Color colour, UIElement content, string tip, Action click, double height)
    {
        var button = new Button { Content = content, Height = height, MinWidth = 0, Padding = new Thickness(17, 0, 20, 0), CornerRadius = new CornerRadius(height / 2), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Background = new SolidColorBrush(colour), Foreground = new SolidColorBrush(Colors.White) };
        button.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Mix(colour, Colors.White, 0.1));
        button.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Mix(colour, Colors.Black, 0.12));
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            button.Resources["ButtonForeground" + state] = new SolidColorBrush(state == "Pressed" ? ColorHelper.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Colors.White);
            button.Resources["ButtonBorderBrush" + state] = new SolidColorBrush(ColorHelper.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        }
        Tip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private static Border Divider() => new()
    {
        Width = 1,
        Height = 24,
        Margin = new Thickness(4, 0, 4, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = Theme.Brush("DividerStrokeColorDefaultBrush"),
    };

    private static Windows.UI.Color Mix(Windows.UI.Color from, Windows.UI.Color to, double amount) => ColorHelper.FromArgb(
        from.A,
        (byte)(from.R + (to.R - from.R) * amount),
        (byte)(from.G + (to.G - from.G) * amount),
        (byte)(from.B + (to.B - from.B) * amount));
}
