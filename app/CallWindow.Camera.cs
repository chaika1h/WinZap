using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Our own camera: its button beside the microphone's, whether it is on when
/// a video call is answered, and the small picture of us in the corner (in a
/// group's call, on a tile of our own). The camera itself is
/// <see cref="CallCamera"/>. A call made with video begins with it on; one
/// answered, or joined by its link, with it off unless it was turned on
/// before. In a person's voice call, turning it on asks for video; a group's
/// can't be made one from here. (Our screen in its place:
/// CallWindow.Share.cs.)
/// </summary>
internal sealed partial class CallWindow
{
    /// <summary>Our camera is on (its frames come), or off: for the engine,
    /// which tells the other side.</summary>
    public event Action<bool>? CameraChanged;

    /// <summary>Whether a call answered now is answered with our camera on.</summary>
    public bool AcceptCamera => _cameraOn;

    private readonly StackPanel _cameraGroup = new() { Orientation = Orientation.Horizontal, Spacing = 1 };
    private CallKey _cameraKey = null!;
    private Button _cameraChooser = null!;
    private RingChoice _ringCamera = null!;

    /// <summary>The user has it on (it may still be opening).</summary>
    private bool _cameraOn;
    /// <summary>What the others see of us: it, or our screen.</summary>
    private IOwnPicture? _camera;
    /// <summary>Counts the changes: an opening a later one overtook is given up.</summary>
    private int _cameraTurn;
    /// <summary>The last closing, and the last opening: a camera is one
    /// app's at a time, ours too (including across a rapid Call again window).</summary>
    private static Task _cameraClosing = Task.CompletedTask;
    private Task _cameraOpening = Task.CompletedTask;
    /// <summary>The window's own, for threads that aren't: a window that is
    /// closing no longer gives it.</summary>
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();

    private Border _mirror = null!;
    private readonly Image _mirrorImage = new() { Stretch = Stretch.UniformToFill };
    private ProgressRing _mirrorWait = null!;
    private readonly Moving _mirrored = new();
    /// <summary>1 while a picture for the corner waits to be drawn.</summary>
    private int _mirrorWaits;
    /// <summary>The picture's shape, wide by high; a camera's usual one till
    /// its first frame.</summary>
    private double _mirrorShape = 16.0 / 9;

    // --- its buttons ----------------------------------------------------------------

    private static string CameraIcon(bool on) => on ? FluentIcons.Video : FluentIcons.VideoOff;

    /// <summary>The button in the bar. As the microphone's: red, and its sign
    /// crossed out, while the other side doesn't get it.</summary>
    private StackPanel CameraButton()
    {
        _cameraKey = new CallKey(CameraIcon(_cameraOn), Strings.T("Camera"), () => TurnCamera(!_cameraOn));
        _cameraChooser = CallKey.Chooser(Strings.T("Camera"), DeviceMenu(("camera", Strings.T("Camera"))));
        _cameraGroup.Children.Add(_cameraKey.Button);
        _cameraGroup.Children.Add(_cameraChooser);
        _cameraGroup.Visibility = HasCamera ? Visibility.Visible : Visibility.Collapsed;
        // A voice call's: once it is answered (SetVideoCall).
        AllowCamera(_video);
        return _cameraGroup;
    }

    private void AllowCamera(bool allowed) => _cameraKey.Button.IsEnabled = _cameraChooser.IsEnabled = allowed;

    /// <summary>While it rings: with the camera or not, chosen before it is
    /// answered. Only then does the camera open.</summary>
    private Button RingCamera()
    {
        _ringCamera = new RingChoice(CameraIcon(_cameraOn), Strings.T("Camera off"), Strings.T("Camera"), () =>
        {
            _cameraOn = !_cameraOn;
            ShowCamera();
        });
        _ringCamera.Button.Visibility = _video ? Visibility.Visible : Visibility.Collapsed;
        return _ringCamera.Button;
    }

    private void ShowCamera()
    {
        // A voice call has none to be off: turning it on asks for video.
        _cameraKey.Show(CameraIcon(_cameraOn),
            _cameraOn ? Strings.T("Turn off camera") : _video ? Strings.T("Turn on camera") : Strings.T("Switch to a video call"),
            _video && !_cameraOn ? KeyLook.Off : KeyLook.Plain);
        _ringCamera.Show(CameraIcon(_cameraOn), _cameraOn ? Strings.T("Camera on") : Strings.T("Camera off"),
            _cameraOn ? Strings.T("Answer with the camera off") : Strings.T("Answer with the camera on"), !_cameraOn);
        ShowPipCamera();
    }

    // --- on and off -----------------------------------------------------------------

    /// <summary>The call is made, or answered: the camera opens if it is to
    /// be on. The engine knows of it already.</summary>
    public void BeginCamera()
    {
        if (_video && _cameraOn && !Ended)
        {
            OpenCamera();
        }
    }

    private void TurnCamera(bool on)
    {
        if (Ended || !HasCamera || on == _cameraOn)
        {
            return;
        }
        if (_sharing)
        {
            // In the screen's place, then.
            _cameraBefore = true;
            StopSharing(cameraBack: true);
            return;
        }
        _cameraOn = on;
        ShowCamera();
        if (on)
        {
            OpenCamera();
        }
        else
        {
            CloseCamera();
            CameraChanged?.Invoke(false);
        }
    }

    /// <summary>The engine couldn't send our picture: off, and said why.</summary>
    public void CameraFailed(string why)
    {
        if (_cameraOn && !Ended)
        {
            TurnCamera(false);
            Notice(why);
        }
    }

    private void OpenCamera()
    {
        Task before = _cameraOpening;
        _cameraOpening = OpenCameraAsync(before);
    }

    private async Task OpenCameraAsync(Task before)
    {
        int turn = ++_cameraTurn;
        ShowMirror();
        // One overtaken while it opened closes its camera again first: two at
        // once, and the later would find it taken.
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        await _cameraClosing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        await CameraView.Idle.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        if (turn != _cameraTurn)
        {
            return;
        }
        CallCamera camera;
        try
        {
            camera = await CallCamera.OpenAsync(CameraId, Mirrored, () => _queue.TryEnqueue(() =>
            {
                if (turn == _cameraTurn)
                {
                    CameraFailed(Strings.T("The camera stopped. It may have been unplugged, or another app took it."));
                }
            }));
        }
        catch (Exception error)
        {
            if (turn == _cameraTurn)
            {
                string why = await CallCamera.WhyAsync(error);
                if (turn == _cameraTurn)
                {
                    CameraFailed(why);
                }
            }
            return;
        }
        if (turn != _cameraTurn)
        {
            // Turned off, or the call ended, meanwhile.
            _cameraClosing = camera.CloseAsync();
            return;
        }
        _camera = camera;
        WatchFrames();
        // Said once there is something to see.
        CameraChanged?.Invoke(true);
    }

    /// <summary>The camera, and our picture in the corner, gone; the engine
    /// isn't told (the call may be over).</summary>
    private void CloseCamera()
    {
        LetGoOfCamera();
        if (_mirror.Visibility == Visibility.Visible)
        {
            Motion.Leave(_mirror);
            PlaceMirror();
        }
        if (_tilesShown)
        {
            _mirrored.Clear();
            _own.Wait(false);
            _own.Seen();
            PlaceTiles(glide: true);
        }
    }

    private void LetGoOfCamera()
    {
        _cameraTurn++;
        if (_camera is not null)
        {
            _cameraClosing = _camera.CloseAsync();
            _camera = null;
        }
    }

    /// <summary>Another camera picked from the button's ▾: it goes on with
    /// that one, the other side seeing us still for a moment.</summary>
    private void ChangeCamera(string device)
    {
        CameraId = device;
        if (_cameraOn && !Ended)
        {
            LetGoOfCamera();
            OpenCamera();
        }
    }

    // --- our picture in the corner --------------------------------------------------

    private Border MirrorBox()
    {
        _mirrorWait = new ProgressRing
        {
            Width = 20,
            Height = 20,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var inside = new Grid { Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x20, 0x20, 0x20)) };
        inside.Children.Add(_mirrorWait);
        inside.Children.Add(_mirrorImage);
        _mirror = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(MirrorEdge),
            CornerRadius = new CornerRadius(8),
            BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
            BorderThickness = new Thickness(1),
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 16),
            Visibility = Visibility.Collapsed,
            Child = inside,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_mirror, Strings.T("Your camera"));
        return _mirror;
    }

    private const double MirrorEdge = 12;

    private void ShowMirror()
    {
        _mirrored.Clear();
        _mirrorImage.Source = null;
        _mirrorWait.IsActive = true;
        if (_tilesShown)
        {
            _own.Wait(true);
            _own.Seen();
            PlaceTiles(glide: true);
            return;
        }
        if (_mirror.Visibility != Visibility.Visible || Motion.Leaving(_mirror))
        {
            Motion.Cancel(_mirror);
            _mirror.Visibility = Visibility.Visible;
            Motion.PopIn(_mirror);
        }
        PlaceMirror();
    }

    /// <summary>A quarter of the window or so, whichever way the camera is
    /// held; what else is in that corner makes room.</summary>
    private void PlaceMirror()
    {
        double wide = _inside.ActualWidth, high = _inside.ActualHeight;
        double side = Math.Clamp(Math.Min(wide, high * 1.6) * 0.25, 112, 240);
        _mirror.Width = _mirrorShape >= 1 ? side : side * _mirrorShape;
        _mirror.Height = _mirrorShape >= 1 ? side / _mirrorShape : side;
        bool shown = _mirror.Visibility == Visibility.Visible && !Motion.Leaving(_mirror);
        _zoom.Above(shown ? _mirror.Height + 8 : 0);
        _screenCaption.Margin = new Thickness(MirrorEdge, MirrorEdge,
            shown ? Math.Max(PictureZoom.BarRoom, _mirror.Width + (2 * MirrorEdge)) : PictureZoom.BarRoom, MirrorEdge);
    }

    /// <summary>A picture for the corner, on the camera's thread: one drawing
    /// waits at a time. It is of whatever they see of us by then: told by a
    /// camera that is closed since, it is the first of the screen, which may
    /// be the only one for long.</summary>
    private void Mirrored()
    {
        if (Interlocked.Exchange(ref _mirrorWaits, 1) == 0 && !_queue.TryEnqueue(DrawMirror))
        {
            Volatile.Write(ref _mirrorWaits, 0);
        }
    }

    private void DrawMirror()
    {
        Volatile.Write(ref _mirrorWaits, 0);
        if (Ended || _camera is null)
        {
            return;
        }
        (byte[] pixels, int width, int height) = _camera.Mirror();
        double before = _mirrored.Shape;
        if (!_mirrored.Take(pixels, width, height, out bool turned))
        {
            return;
        }
        if (_tilesShown)
        {
            if (_own.Shows(before))
            {
                PlaceTiles(glide: true);
            }
            return;
        }
        if (turned)
        {
            _mirrorShape = _mirrored.Shape;
            PlaceMirror();
        }
        _mirrored.ShowIn(_mirrorImage);
        if (before <= 0)
        {
            _mirrorWait.IsActive = false;
            Motion.FadeIn(_mirrorImage);
        }
    }
}
