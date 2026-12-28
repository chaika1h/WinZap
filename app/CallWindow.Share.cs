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
    /// <summary>Our screen is shared, in place of our camera, or no longer:
    /// for the engine, which tells the others.</summary>
    public event Action<bool>? ShareChanged;

    private CallKey _shareKey = null!;
    private Button _pipShare = null!;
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

    // --- ours -----------------------------------------------------------------------

    private CallKey ShareButton() => _shareKey = new CallKey(FluentIcons.ShareScreen, ShareWords, ToggleShare);

    private Button PipShareKey()
    {
        _pipShare = PictureZoom.Key(FluentIcons.Sign(FluentIcons.ShareStop, 20), Strings.T("Stop sharing"), 40, () => StopSharing(cameraBack: true));
        _pipShare.Visibility = Visibility.Collapsed;
        return _pipShare;
    }

    private void ShowShare()
    {
        _shareKey.Button.IsEnabled = _state == "active";
        _shareKey.Show(_sharing ? FluentIcons.ShareStop : FluentIcons.ShareScreen, ShareWords, _sharing ? KeyLook.On : KeyLook.Plain);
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
                    ShareFailed(closed ? Strings.T("What you were sharing was closed.") : Strings.T("Screen sharing stopped."));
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
        FrameworkElement sign = Ui.ShapeIcon(FluentIcons.ShareScreen, size, new SolidColorBrush(Microsoft.UI.Colors.White));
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
