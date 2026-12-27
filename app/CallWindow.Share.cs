using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Capture;

namespace WinZap;

/// <summary>
/// Screens in a video call. Ours: its button asks which screen or window
/// (<see cref="SharePicker"/>), and that goes to the others in place of our
/// camera (<see cref="ScreenShare"/>), which comes back once it is over. While it lasts
/// this window isn't in any picture of the screen: they would see themselves,
/// in themselves. The others': seen whole, and in a group in front.
/// </summary>
internal sealed partial class CallWindow
{
    // Fluent's own, as the camera's are (fluentui-system-icons, 20 regular):
    // share screen start, and stop.
    private const string ShareShape =
        "F1 M10,14 A0.5,0.5,0,0,1,9.5,13.5 L9.5,7.7 L7.85,9.36 A0.5,0.5,0,1,1,7.15,8.66 L9.65,6.16 "
        + "C9.85,5.96,10.15,5.96,10.35,6.16 L12.85,8.66 A0.5,0.5,0,0,1,12.15,9.36 L10.5,7.71 L10.5,13.5 "
        + "A0.5,0.5,0,0,1,10,14 Z M2,6 C2,4.9,2.9,4,4,4 L16,4 A2,2,0,0,1,18,6 L18,14 A2,2,0,0,1,16,16 L4,16 "
        + "A2,2,0,0,1,2,14 Z M4,5 A1,1,0,0,0,3,6 L3,14 A1,1,0,0,0,4,15 L16,15 A1,1,0,0,0,17,14 L17,6 A1,1,0,0,0,16,5 Z";
    private const string ShareStopShape =
        "F1 M 7.15,7.15 c 0.2,-0.2,0.5,-0.2,0.7,0 L 10,9.29 l 2.15,-2.14 a 0.5,0.5,0,0,1,0.7,0.7 L 10.71,10 l 2.14,2.15 " +
        "a 0.5,0.5,0,0,1,-0.7,0.7 L 10,10.71 l -2.15,2.14 a 0.5,0.5,0,0,1,-0.7,-0.7 L 9.29,10 L 7.15,7.85 a 0.5,0.5,0,0,1,0,-0.7 z " +
        "M 2,6.5 A 2.5,2.5,0,0,1,4.5,4 h 11 A 2.5,2.5,0,0,1,18,6.5 v 7 a 2.5,2.5,0,0,1,-2.5,2.5 h -11 A 2.5,2.5,0,0,1,2,13.5 z " +
        "M 4.5,5 C 3.67,5,3,5.67,3,6.5 v 7 c 0,0.83,0.67,1.5,1.5,1.5 h 11 c 0.83,0,1.5,-0.67,1.5,-1.5 v -7 c 0,-0.83,-0.67,-1.5,-1.5,-1.5 z";

    /// <summary>Our screen is shared, in place of our camera, or no longer:
    /// for the engine, which tells the others.</summary>
    public event Action<bool>? ShareChanged;

    private ToggleButton _shareButton = null!;
    private Button _pipShare = null!;
    private bool _showingShare;
    /// <summary>Our screen is shared (it may still be starting).</summary>
    private bool _sharing;
    /// <summary>What to share is being asked.</summary>
    private SharePicker? _picker;
    /// <summary>The camera was on before: it is again afterwards.</summary>
    private bool _cameraBefore;
    /// <summary>The other side of a person's call shares their screen.</summary>
    private bool _theyShare;
    /// <summary>Who of a group's people share theirs.</summary>
    private HashSet<string> _sharers = new();
    /// <summary>The one in front is there for the screen they share, and not
    /// because the user wants them there.</summary>
    private bool _frontForScreen;
    private readonly List<FrameworkElement> _theirShare = new();

    /// <summary>The others get a picture of us: our camera's, or our screen's.</summary>
    private bool Shown => _cameraOn || _sharing;

    private static PathIcon ShareIcon(bool stop) => new() { Data = Ui.ShapeOf(stop ? ShareStopShape : ShareShape), Width = 20, Height = 20 };

    // --- ours -----------------------------------------------------------------------

    private ToggleButton ShareButton()
    {
        _shareButton = new ToggleButton { Width = SpareWidth, Height = 40, Padding = new Thickness(0) };
        void Pressed(bool on)
        {
            if (!_showingShare && on != _sharing)
            {
                ToggleShare();
            }
        }
        _shareButton.Checked += (_, _) => Pressed(on: true);
        _shareButton.Unchecked += (_, _) => Pressed(on: false);
        return _shareButton;
    }

    private Button PipShareKey()
    {
        _pipShare = PictureZoom.Key(ShareIcon(stop: true), Strings.T("Stop sharing"), 40, () => StopSharing(cameraBack: true));
        _pipShare.Visibility = Visibility.Collapsed;
        return _pipShare;
    }

    private void ShowShare()
    {
        _showingShare = true;
        _shareButton.IsChecked = _sharing;
        _showingShare = false;
        _shareButton.IsEnabled = _state == "active";
        _shareButton.Content = ShareIcon(_sharing);
        Tip(_shareButton, ShareWords);
        _pipShare.Visibility = _sharing ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_mirror, _sharing ? Strings.T("Your screen") : Strings.T("Your camera"));
    }

    private string ShareWords => _sharing ? Strings.T("Stop sharing") : Strings.T("Share your screen");

    private bool CanShare => _video && _state == "active" && !Ended;

    private void ToggleShare()
    {
        if (_sharing)
        {
            StopSharing(cameraBack: true);
        }
        else
        {
            _ = ShareAsync();
        }
    }

    private async Task ShareAsync()
    {
        if (_picker is not null || !CanShare)
        {
            ShowShare();
            return;
        }
        GraphicsCaptureItem? item = null;
        string why = "";
        try
        {
            if (ScreenShare.IsPossible)
            {
                _picker = new SharePicker(_root.XamlRoot, _theme, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await _picker.AskAsync() is ShareSource source && CanShare)
                {
                    if (source.Minimized)
                    {
                        await Task.Run(() => ShareSources.BringBack(source.Handle));
                    }
                    item = ScreenShare.ItemOf(source);
                }
            }
            else
            {
                why = Strings.T("This version of Windows can't share the screen.");
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("choosing what to share in a call", error);
            why = Strings.T("Your screen couldn't be shared.");
        }
        _picker = null;
        if (item is null || !CanShare)
        {
            // Nothing picked, or the call has gone on without waiting for it.
            if (!Ended)
            {
                ShowShare();
                if (why.Length > 0)
                {
                    Notice(why, lasting: false);
                }
            }
            return;
        }
        _cameraBefore = _cameraOn;
        LetGoOfCamera();
        int turn = _cameraTurn;
        _cameraOn = false;
        _sharing = true;
        ShowCamera();
        ShowShare();
        HideFromScreen(true);
        ShowMirror();
        SetPeople(_people);
        ScreenShare share;
        try
        {
            share = await Task.Run(() => new ScreenShare(item, Mirrored, closed => _queue.TryEnqueue(() =>
            {
                if (turn == _cameraTurn)
                {
                    ShareFailed(closed ? Strings.T("What you were sharing was closed.") : Strings.T("Sharing your screen stopped."));
                }
            })));
        }
        catch (Exception error)
        {
            CrashLog.Write("sharing the screen in a call", error);
            if (turn == _cameraTurn)
            {
                ShareFailed(Strings.T("Your screen couldn't be shared."));
            }
            return;
        }
        if (turn != _cameraTurn)
        {
            // Stopped, or the call ended, meanwhile.
            await share.CloseAsync();
            return;
        }
        _camera = share;
        WatchFrames();
        // Its first small picture may have come before this: of what stands
        // still there is no other.
        Mirrored();
        ShareChanged?.Invoke(true);
    }

    /// <summary>No longer shared; the camera is on again if it was before.</summary>
    private void StopSharing(bool cameraBack)
    {
        if (!_sharing)
        {
            return;
        }
        ForgetSharing();
        ShareChanged?.Invoke(false);
        if (cameraBack && _cameraBefore && _video && !Ended)
        {
            LetGoOfCamera();
            _cameraOn = true;
            ShowCamera();
            OpenCamera();
        }
        else
        {
            CloseCamera();
        }
        SetPeople(_people);
    }

    private void ForgetSharing()
    {
        _sharing = false;
        HideFromScreen(false);
        ShowShare();
    }

    /// <summary>It ended by itself, and why.</summary>
    public void ShareFailed(string why)
    {
        if (_sharing && !Ended)
        {
            StopSharing(cameraBack: true);
            Notice(why, lasting: false);
        }
    }

    private const uint InScreenPictures = 0x0;
    private const uint NotInScreenPictures = 0x11;

    /// <summary>This window left out of what is taken of the screen, by us or
    /// by anyone, or in it again. (Windows 10 has it since its version 2004;
    /// before that it stays in it.)</summary>
    private void HideFromScreen(bool hidden) =>
        SetWindowDisplayAffinity(WinRT.Interop.WindowNative.GetWindowHandle(this), hidden ? NotInScreenPictures : InScreenPictures);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    // --- theirs ---------------------------------------------------------------------

    /// <summary>A name over their picture, with a sign for when it is their
    /// screen's.</summary>
    private Grid WithShare(Grid row, string name, double size)
    {
        FrameworkElement sign = Ui.ShapeIcon(ShareShape, size, new SolidColorBrush(Microsoft.UI.Colors.White));
        sign.Margin = new Thickness(6, 0, 0, 0);
        sign.Visibility = Visibility.Collapsed;
        Tip(sign, Strings.F($"{name} is sharing their screen"));
        _theirShare.Add(sign);
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sign, row.ColumnDefinitions.Count - 1);
        row.Children.Add(sign);
        return row;
    }

    /// <summary>The other side of a person's call shares their screen, or no
    /// longer.</summary>
    public void SetTheirShare(bool shares)
    {
        if (shares == _theyShare || Ended)
        {
            return;
        }
        _theyShare = shares;
        foreach (FrameworkElement sign in _theirShare)
        {
            sign.Visibility = shares ? Visibility.Visible : Visibility.Collapsed;
        }
        if (shares)
        {
            Notice(Strings.F($"{_name.Text} is sharing their screen"), lasting: false);
        }
    }

    /// <summary>A group's people, as they are now: one who begins to share is
    /// told of, and comes to the front if nobody is there; and goes back once
    /// it is over.</summary>
    private void FollowSharers()
    {
        var now = _people.Where(person => person.Shares).ToList();
        Person? begun = now.Find(person => !_sharers.Contains(person.Id));
        _sharers = now.Select(person => person.Id).ToHashSet();
        if (_frontForScreen && (_front is null || !_sharers.Contains(_front)))
        {
            _front = now.Count > 0 ? now[0].Id : null;
            _frontForScreen = _front is not null;
        }
        if (begun is null || Ended)
        {
            return;
        }
        if (_front is null || _frontForScreen)
        {
            _front = begun.Id;
            _frontForScreen = true;
        }
        Notice(Strings.F($"{begun.Name} is sharing their screen"), lasting: false);
    }
}
