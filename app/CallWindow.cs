using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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
/// or dark theme, the app and "End-to-end encrypted" in its title bar. Shows a
/// live speaking wave around the avatar, compact Picture-in-Picture mini-bar mode,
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

    // Segoe Fluent Icons.
    private const string MicGlyph = "\uE720";
    private const string MicOffGlyph = "\uF781";
    private const string PhoneGlyph = "\uE717";
    private const string HangUpGlyph = "\uE778";
    private const string EmojiGlyph = "\uE76E";
    private const string AddPersonGlyph = "\uE8FA";
    private const string PeopleGlyph = "\uE716";
    private const string ChatGlyph = "\uE8BD";
    private const string LockGlyph = "\uE72E";
    private const string LinkGlyph = "\uE71B";
    private const string CompactGlyph = "\uE8A7";
    private const string ExpandGlyph = "\uE740";
    private const string CheckGlyph = "\uE73E";
    private const string CloseGlyph = "\uE711";
    private const string SilenceGlyph = "\uE74F";

    private static readonly string[] CallReactionEmojis = ["👍", "❤️", "😂", "😮", "😢", "🙏", "🎉", "👏"];

    /// <summary>Windows' own red for what ends something (its close
    /// button's) and its green for what goes, the same in light and dark.</summary>
    private static readonly Windows.UI.Color Red = ColorHelper.FromArgb(0xFF, 0xC4, 0x2B, 0x1C);
    private static readonly Windows.UI.Color Green = ColorHelper.FromArgb(0xFF, 0x10, 0x7C, 0x10);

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

    /// <summary>Buttons with no fill until pointed at (the bar's middle
    /// ones), as Windows' subtle buttons, per theme.</summary>
    private const string SubtleButtons =
        "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><ResourceDictionary.ThemeDictionaries>" +
        "<ResourceDictionary x:Key=\"Light\">" +
        "<SolidColorBrush x:Key=\"ButtonBackground\" Color=\"#00000000\" />" +
        "<SolidColorBrush x:Key=\"ButtonBackgroundPointerOver\" Color=\"#09000000\" />" +
        "<SolidColorBrush x:Key=\"ButtonBackgroundPressed\" Color=\"#06000000\" />" +
        "<SolidColorBrush x:Key=\"ButtonBorderBrush\" Color=\"#00000000\" />" +
        "<SolidColorBrush x:Key=\"ButtonBorderBrushPointerOver\" Color=\"#00000000\" />" +
        "<SolidColorBrush x:Key=\"ButtonBorderBrushPressed\" Color=\"#00000000\" />" +
        "</ResourceDictionary>" +
        "<ResourceDictionary x:Key=\"Dark\">" +
        "<SolidColorBrush x:Key=\"ButtonBackground\" Color=\"#00FFFFFF\" />" +
        "<SolidColorBrush x:Key=\"ButtonBackgroundPointerOver\" Color=\"#0FFFFFFF\" />" +
        "<SolidColorBrush x:Key=\"ButtonBackgroundPressed\" Color=\"#0AFFFFFF\" />" +
        "<SolidColorBrush x:Key=\"ButtonBorderBrush\" Color=\"#00FFFFFF\" />" +
        "<SolidColorBrush x:Key=\"ButtonBorderBrushPointerOver\" Color=\"#00FFFFFF\" />" +
        "<SolidColorBrush x:Key=\"ButtonBorderBrushPressed\" Color=\"#00FFFFFF\" />" +
        "</ResourceDictionary>" +
        "</ResourceDictionary.ThemeDictionaries></ResourceDictionary>";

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
    /// <summary>Ring, on the tile of one who didn't answer or left: their id.</summary>
    public event Action<string>? RingPressed;

    /// <summary>One of a group call's people: id, name, `ringing`/`connected`/`left`,
    /// raised hand, microphone off, what the engine knows their picture by (0
    /// with none), and whether that is their screen's.</summary>
    public sealed record Person(string Id, string Name, string State, bool HandRaised = false, bool Muted = false, uint Picture = 0, bool Shares = false);

    /// <summary>One person waiting in a call-link lobby.</summary>
    public sealed record WaitingPerson(string Id, string Jid, string Name, string State);

    private readonly WindowId _near;
    private ElementTheme _theme;
    private readonly Grid _root;
    private readonly Grid _fullLayout;
    private readonly Grid _compactLayout;
    private readonly PersonPicture _picture;
    private readonly PersonPicture _compactPicture;
    private readonly TextBlock _compactName;
    private readonly TextBlock _compactStatus;
    private readonly Border _compactDrag;
    private readonly FontIcon _compactMicIcon;
    private readonly ToggleButton _compactMic;
    private readonly Ellipse _waveOuter;
    private readonly Ellipse _waveInner;
    private readonly ScaleTransform _waveOuterScale;
    private readonly ScaleTransform _waveInnerScale;
    private readonly TextBlock _name;
    private readonly TextBlock _status;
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
    private readonly Grid _bar;
    private readonly Border _controls;
    private readonly StackPanel _ringPanel;
    private readonly StackPanel _endedButtons;
    private readonly ToggleSplitButton _mic;
    private readonly FontIcon _micIcon;
    private readonly ToggleButton _ringMute;
    private readonly FontIcon _ringMuteIcon;
    private readonly TextBlock _ringMuteLabel;
    private readonly Button _ringSilence;
    private bool _showingMute;
    private bool _showingHand;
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
        encrypted.Children.Add(new FontIcon { Glyph = LockGlyph, FontSize = 10, Foreground = Theme.Brush("TextFillColorSecondaryBrush") });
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

        // Live audio speaking rings around the 1:1 avatar.
        _waveOuterScale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        _waveInnerScale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        _waveOuter = new Ellipse
        {
            Width = incoming ? 96 : 120,
            Height = incoming ? 96 : 120,
            Fill = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = _waveOuterScale,
        };
        _waveInner = new Ellipse
        {
            Width = incoming ? 96 : 120,
            Height = incoming ? 96 : 120,
            Fill = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = _waveInnerScale,
        };
        _picture = Faces.Make(peer, name, incoming ? 96 : 120, picture, group);
        var avatarBox = new Grid { Margin = new Thickness(0, 0, 0, 16), HorizontalAlignment = HorizontalAlignment.Center };
        avatarBox.Children.Add(_waveOuter);
        avatarBox.Children.Add(_waveInner);
        avatarBox.Children.Add(_picture);

        _single = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(24, 0, 24, 0),
        };
        _single.Children.Add(avatarBox);
        _name = new TextBlock
        {
            Text = name,
            Style = Style(incoming ? "SubtitleTextBlockStyle" : "TitleTextBlockStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
        };
        _single.Children.Add(WithMuted(_name, name, 16, HorizontalAlignment.Center));
        _status = Secondary("BodyTextBlockStyle");
        if (group && incoming && caller.Length > 0)
        {
            TextBlock calling = Secondary("BodyTextBlockStyle");
            calling.Text = Strings.F($"{caller} is calling");
            _single.Children.Add(calling);
        }
        _single.Children.Add(_status);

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
            BorderBrush = Theme.Brush("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1, 0, 0, 0),
            Background = Theme.Brush("LayerFillColorAltBrush"),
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
        stageContent.Children.Add(_inside);
        Grid.SetColumn(_drawer, 1);
        stageContent.Children.Add(_drawer);

        var stage = new Border
        {
            Margin = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("LayerFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = stageContent,
        };
        Grid.SetRow(stage, 1);
        _fullLayout.Children.Add(stage);

        // --- Controls bar -----------------------------------------------------------
        _micIcon = new FontIcon { Glyph = MicGlyph, FontSize = 16 };
        _mic = new ToggleSplitButton
        {
            Content = _micIcon,
            Height = 40,
            MinWidth = 76,
            Flyout = DeviceMenu(("mic", Strings.T("Microphone")), ("speaker", Strings.T("Speakers"))),
        };
        Tip(_mic, Strings.T("Mute"));
        _mic.IsCheckedChanged += (_, _) =>
        {
            if (!_showingMute && _mic.IsChecked != _muted)
            {
                ToggleMute();
            }
        };
        _buttons.Children.Add(_mic);
        _buttons.Children.Add(CameraButton());
        _buttons.Children.Add(Divider());

        _buttons.Children.Add(Between());
        _buttons.Children.Add(Divider());

        Button hangUp = Critical(Icon(HangUpGlyph), Strings.T("End call"), () => HungUp?.Invoke());
        hangUp.Width = 64;
        _buttons.Children.Add(hangUp);
        _controls = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = _buttons,
        };

        // Incoming call controls: pre-answer mic toggle + Silence ringtone + Decline / Accept.
        _ringMuteIcon = new FontIcon { Glyph = MicGlyph, FontSize = 14 };
        _ringMuteLabel = new TextBlock { Text = Strings.T("Mic on"), VerticalAlignment = VerticalAlignment.Center, Style = Style("CaptionTextBlockStyle") };
        var ringMuteBody = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        ringMuteBody.Children.Add(_ringMuteIcon);
        ringMuteBody.Children.Add(_ringMuteLabel);
        _ringMute = new ToggleButton
        {
            Content = ringMuteBody,
            Padding = new Thickness(12, 4, 12, 4),
        };
        Tip(_ringMute, Strings.T("Answer muted"));
        _ringMute.Checked += (_, _) => UpdateRingMute(true);
        _ringMute.Unchecked += (_, _) => UpdateRingMute(false);

        var ringSilenceBody = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        ringSilenceBody.Children.Add(new FontIcon { Glyph = SilenceGlyph, FontSize = 14 });
        // Beside the camera's button there is no room for its words: its tip has them.
        if (!_video)
        {
            ringSilenceBody.Children.Add(new TextBlock { Text = Strings.T("Silence"), VerticalAlignment = VerticalAlignment.Center, Style = Style("CaptionTextBlockStyle") });
        }
        _ringSilence = new Button
        {
            Content = ringSilenceBody,
            Padding = new Thickness(12, 4, 12, 4),
            Visibility = silenced ? Visibility.Collapsed : Visibility.Visible,
        };
        Tip(_ringSilence, Strings.T("Silence"));
        _ringSilence.Click += (_, _) =>
        {
            _ringSilenced = true;
            _ringSilence.Visibility = Visibility.Collapsed;
            Silenced?.Invoke();
            if (_state == "incoming")
            {
                SetStatus(IncomingLabel());
            }
        };

        var ringOptions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ringOptions.Children.Add(_ringMute);
        ringOptions.Children.Add(RingCamera());
        ringOptions.Children.Add(_ringSilence);

        var ringButtons = new Grid { ColumnSpacing = 8 };
        ringButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ringButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Button decline = Critical(Labelled(HangUpGlyph, Strings.T("Decline")), Strings.T("Decline"), () => Declined?.Invoke());
        decline.HorizontalAlignment = HorizontalAlignment.Stretch;
        ringButtons.Children.Add(decline);
        Button accept = Filled(Green, Labelled(PhoneGlyph, Strings.T("Accept")), Strings.T("Accept"), () => Accepted?.Invoke());
        accept.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(accept, 1);
        ringButtons.Children.Add(accept);

        _ringPanel = new StackPanel { Spacing = 8 };
        _ringPanel.Children.Add(ringOptions);
        _ringPanel.Children.Add(ringButtons);

        // Call-failed / unanswered controls: Call again, Message, Close.
        _endedButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Button callAgain = Filled(Green, Labelled(PhoneGlyph, Strings.T("Call again")), Strings.T("Call again"), () => CallAgainPressed?.Invoke());
        _endedButtons.Children.Add(callAgain);
        if (peer.Contains('@'))
        {
            var msgBtn = new Button
            {
                Content = Labelled(ChatGlyph, Strings.T("Message")),
                Height = 40,
            };
            msgBtn.Click += (_, _) =>
            {
                ChatPressed?.Invoke();
                Close();
            };
            _endedButtons.Children.Add(msgBtn);
        }
        var closeBtn = new Button
        {
            Content = Strings.T("Close"),
            Height = 40,
        };
        closeBtn.Click += (_, _) => Close();
        _endedButtons.Children.Add(closeBtn);

        _bar = new Grid { Margin = new Thickness(12) };
        _bar.Children.Add(About(name));
        _bar.Children.Add(_controls);
        _bar.Children.Add(_ringPanel);
        _bar.Children.Add(_endedButtons);
        _bar.SizeChanged += (_, _) => FitBar();
        _buttons.SizeChanged += (_, _) => FitBar();
        Grid.SetRow(_bar, 2);
        _fullLayout.Children.Add(_bar);

        // --- Compact Picture-in-Picture mini-bar layout -----------------------------
        _compactPicture = Faces.Make(peer, name, 40, picture, group);
        _compactPicture.VerticalAlignment = VerticalAlignment.Center;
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

        _compactMicIcon = new FontIcon { Glyph = MicGlyph, FontSize = 14 };
        _compactMic = new ToggleButton
        {
            Content = _compactMicIcon,
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
        };
        Tip(_compactMic, Strings.T("Mute"));
        _compactMic.Checked += (_, _) => { if (!_showingMute && !_muted) ToggleMute(); };
        _compactMic.Unchecked += (_, _) => { if (!_showingMute && _muted) ToggleMute(); };

        Button expandBtn = IconButton(ExpandGlyph, Strings.T("Expand call"), () => SetCompact(false));
        expandBtn.Width = 36;
        expandBtn.Height = 36;

        Button compactHangUp = Critical(Icon(HangUpGlyph), Strings.T("End call"), () => HungUp?.Invoke());
        compactHangUp.Width = 40;
        compactHangUp.Height = 36;

        var compactControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        compactControls.Children.Add(_compactMic);
        compactControls.Children.Add(expandBtn);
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
        compactRow.Children.Add(_compactPicture);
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

        _root.Children.Add(_fullLayout);
        _root.Children.Add(_compactLayout);
        _root.Children.Add(PipLayout(peer, name, picture, group));
        ShowPipMute();
        Content = _root;
        Veil.Give(_root);

        ShowCamera();
        ShowShare();
        _ = FindDevicesAsync();
        _ticker.Tick += (_, _) => ShowTime();
        SetState(incoming ? "incoming" : "calling", 0, false);
        Closed += (_, _) =>
        {
            Veil.Take(_root);
            _ticker.Stop();
            _noticeTimer?.Stop();
            _reactionTimer.Stop();
            _closes?.Stop();
            _picker?.Close();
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
        if (picture is not null)
        {
            Faces.Fill(_picture, picture);
            Faces.Fill(_compactPicture, picture);
            Faces.Fill(_pipPicture, picture);
        }
    }

    public void SetTheme(ElementTheme theme)
    {
        if (theme == _theme || Ended)
        {
            return;
        }
        ElementTheme from = _theme;
        _theme = theme;
        _root.RequestedTheme = theme;
        Theme.Swap(from, theme, new DependencyObject[] { _root });
        Theme.TitleBar(AppWindow, theme);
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
        UpdateGroupControlsVisibility();

        bool wasRinging = _state == "incoming";
        _state = state;
        _shareButton.IsEnabled = state == "active";
        if (state != "incoming")
        {
            Ringing = false;
        }
        bool ringing = state == "incoming";
        _ringPanel.Visibility = ringing ? Visibility.Visible : Visibility.Collapsed;
        _controls.Visibility = ringing ? Visibility.Collapsed : Visibility.Visible;
        _endedButtons.Visibility = Visibility.Collapsed;
        if (wasRinging && !ringing)
        {
            _picture.Width = _picture.Height = 120;
            _waveOuter.Width = _waveOuter.Height = 120;
            _waveInner.Width = _waveInner.Height = 120;
            _name.Style = Style("TitleTextBlockStyle");
            CallSize();
            SetPeople(_people);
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
            _showingHand = true;
            _handButton.IsChecked = handRaised;
            _showingHand = false;
            UpdateTiles();
        }
        SetStatus(state switch
        {
            "incoming" => IncomingLabel(),
            "calling" => Strings.T("Calling…"),
            "ringing" => Strings.T("Ringing…"),
            "connecting" => Strings.T("Connecting…"),
            _ => _status.Text,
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

    /// <summary>Live audio levels (0..100) for the speaking wave around the avatar.</summary>
    public void SetLevels(int mic, int speaker)
    {
        if (Ended || Ringing)
        {
            return;
        }
        double level = Math.Clamp(Math.Max(speaker, mic * 0.7) / 100.0, 0, 1);
        if (level < 0.04)
        {
            _waveInner.Opacity = 0;
            _waveOuter.Opacity = 0;
            _waveInnerScale.ScaleX = _waveInnerScale.ScaleY = 1;
            _waveOuterScale.ScaleX = _waveOuterScale.ScaleY = 1;
            return;
        }
        _waveInner.Opacity = 0.14 + level * 0.22;
        _waveOuter.Opacity = 0.06 + level * 0.14;
        double inner = 1.06 + level * 0.22;
        double outer = 1.14 + level * 0.42;
        _waveInnerScale.ScaleX = _waveInnerScale.ScaleY = inner;
        _waveOuterScale.ScaleX = _waveOuterScale.ScaleY = outer;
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
                Content = Labelled(CheckGlyph, Strings.T("Admit")),
                Padding = new Thickness(10, 4, 10, 4),
            };
            admit.Click += (_, _) => AdmitPressed?.Invoke(first.Jid);
            var deny = new Button
            {
                Content = Labelled(CloseGlyph, Strings.T("Deny")),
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
        _ticker.Stop();
        _reactionTimer.Stop();
        _waitingBanner.Visibility = Visibility.Collapsed;
        _waveInner.Opacity = 0;
        _waveOuter.Opacity = 0;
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
            SetStatus(_status.Text + " · " + Format.Duration(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _answered)));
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

    private void ShowTime()
    {
        if (_state == "active" && _answered > 0 && !Ended)
        {
            SetStatus(Format.Duration(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _answered)));
        }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _screenStatus.Text = text;
        _compactStatus.Text = text;
        _pipStatus.Text = text;
        SayAbout();
    }

    private void UpdateGroupControlsVisibility()
    {
        _cameraButton.Visibility = HasCamera ? Visibility.Visible : Visibility.Collapsed;
        FitBar();
    }

    private void UpdateRingMute(bool muted)
    {
        _ringMuted = muted;
        _ringMuteIcon.Glyph = muted ? MicOffGlyph : MicGlyph;
        _ringMuteLabel.Text = muted ? Strings.T("Answer muted") : Strings.T("Mic on");
    }

    private void SetOwnHand(bool raised)
    {
        if (_showingHand)
        {
            return;
        }
        _handRaised = raised;
        Tip(_handButton, raised ? Strings.T("Lower hand") : Strings.T("Raise hand"));
        HandRaisedChanged?.Invoke(raised);
        UpdateTiles();
    }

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
        _drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            RebuildDrawer();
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
        Button close = IconButton(CloseGlyph, Strings.T("Close"), () => _drawer.Visibility = Visibility.Collapsed);
        close.Width = 28;
        close.Height = 28;
        Grid.SetColumn(close, 1);
        headerRow.Children.Add(close);
        _drawerContent.Children.Add(headerRow);

        if (_link)
        {
            var copy = new Button
            {
                Content = Labelled(LinkGlyph, Strings.T("Copy call link")),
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
                    Button admit = IconButton(CheckGlyph, Strings.T("Admit"), () => AdmitPressed?.Invoke(person.Jid));
                    admit.Width = 30;
                    admit.Height = 30;
                    admit.Foreground = new SolidColorBrush(Green);
                    Grid.SetColumn(admit, 1);
                    row.Children.Add(admit);

                    Button deny = IconButton(CloseGlyph, Strings.T("Deny"), () => DenyPressed?.Invoke(person.Jid));
                    deny.Width = 30;
                    deny.Height = 30;
                    deny.Foreground = new SolidColorBrush(Red);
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
        _drawerContent.Children.Add(DrawerPersonRow(Strings.T("You"),
            _sharing ? Strings.T("Sharing your screen") : _muted ? Strings.T("Muted") : "", _handRaised));
        foreach (Person person in _people)
        {
            string sub = person.State switch
            {
                "ringing" => Strings.T("Ringing…"),
                "left" => Strings.T("Not in the call"),
                _ => person.Shares ? Strings.T("Sharing their screen") : person.Muted ? Strings.T("Muted") : "",
            };
            _drawerContent.Children.Add(DrawerPersonRow(person.Name, sub, person.HandRaised));
        }
    }

    private Grid DrawerPersonRow(string name, string subtitle, bool handRaised)
    {
        var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel();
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
        row.Children.Add(labels);
        if (handRaised)
        {
            var hand = new TextBlock { Text = "✋", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(hand, 1);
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
        _showingMute = true;
        _mic.IsChecked = _muted;
        _compactMic.IsChecked = _muted;
        _showingMute = false;
        _micIcon.Glyph = _muted ? MicOffGlyph : MicGlyph;
        _compactMicIcon.Glyph = _muted ? MicOffGlyph : MicGlyph;
        ShowPipMute();
        Tip(_mic, _muted ? Strings.T("Unmute") : Strings.T("Mute"));
        Tip(_compactMic, _muted ? Strings.T("Unmute") : Strings.T("Mute"));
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

    private static FontIcon Icon(string glyph) => new() { Glyph = glyph, FontSize = 16 };

    private static StackPanel Labelled(string glyph, string text)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(Icon(glyph));
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return content;
    }

    private static void Tip(FrameworkElement element, string tip)
    {
        ToolTipService.SetToolTip(element, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, tip);
    }

    private static Button IconButton(string glyph, string tip, Action click)
    {
        var button = new Button { Content = Icon(glyph), Width = 40, Height = 40, Padding = new Thickness(0) };
        Tip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>What ends or refuses the call.</summary>
    private static Button Critical(UIElement content, string tip, Action click) => Filled(Red, content, tip, click);

    /// <summary>A button in a colour of its own, whatever the app's is: red
    /// for no, green for yes (with the app in red, Accept looked as Decline
    /// does).</summary>
    private static Button Filled(Windows.UI.Color colour, UIElement content, string tip, Action click)
    {
        var button = new Button { Content = content, Height = 40, Background = new SolidColorBrush(colour), Foreground = new SolidColorBrush(Colors.White) };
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
