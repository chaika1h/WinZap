using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace WinZap;

/// <summary>
/// A video call made small: their picture and nothing else, over other
/// windows, in the picture's shape; a group's, a few of them, or the one in
/// front. Its buttons come with the pointer; it is dragged by the picture, and
/// a double click makes it large again. (A voice call's small bar is in
/// CallWindow.cs.)
/// </summary>
internal sealed partial class CallWindow
{
    private Grid _pip = null!;
    private readonly Image _pipImage = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private PersonPicture _pipPicture = null!;
    /// <summary>What comes with the pointer: the buttons, and whose it is.</summary>
    private Grid _pipOver = null!;
    private TextBlock _pipStatus = null!;
    private Border _pipMuted = null!;
    private readonly FontIcon _pipMicIcon = new() { FontSize = 16 };
    private Button _pipMic = null!;
    private Button _pipCamera = null!;
    /// <summary>All of the window that Windows itself drags it by, which gets
    /// no clicks: next to nothing, at the very top.</summary>
    private readonly Border _pipStrip = new() { Height = 2, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Colors.Transparent) };
    private readonly DispatcherTimer _pipHides = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private bool _pipPointed;
    /// <summary>Where the pointer, and the window, were when it was picked up.</summary>
    private (int X, int Y, PointInt32 Window)? _pipHeld;
    /// <summary>Where it was the last time, for the next.</summary>
    private PipPlace? _pipPlace;
    private bool _titleHidden;

    /// <summary>Small, and with video: the picture rather than the bar.</summary>
    private bool Pip => _compact && _video;

    private Grid PipLayout(string peer, string name, ImageSource? picture, bool group)
    {
        _pipPicture = Faces.Make(peer, name, 72, picture, group);
        _pipPicture.HorizontalAlignment = HorizontalAlignment.Center;
        _pipPicture.VerticalAlignment = VerticalAlignment.Center;

        // Whose it is, and the call's time, beside the way back.
        _pipStatus = PipText("CaptionTextBlockStyle");
        TextBlock who = PipText("CaptionTextBlockStyle");
        who.Text = name;
        who.TextTrimming = TextTrimming.CharacterEllipsis;
        var heading = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 10, 0) };
        foreach (GridUnitType unit in new[] { GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto })
        {
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, unit) });
        }
        heading.Children.Add(PictureZoom.Key(new FontIcon { Glyph = ExpandGlyph, FontSize = 14 }, Strings.T("Expand call"), 32, () => SetCompact(false)));
        Grid whose = WithShare(WithMuted(who, name, 12, HorizontalAlignment.Left, new SolidColorBrush(Colors.White)), name, 13);
        Grid.SetColumn(whose, 1);
        heading.Children.Add(whose);
        Grid.SetColumn(_pipStatus, 2);
        heading.Children.Add(_pipStatus);
        Border top = PipPanel(heading);
        top.HorizontalAlignment = HorizontalAlignment.Left;
        top.VerticalAlignment = VerticalAlignment.Top;

        _pipMic = PictureZoom.Key(_pipMicIcon, Strings.T("Mute"), 40, ToggleMute);
        _pipCamera = PictureZoom.Key(CameraIcon(_cameraOn), Strings.T("Turn on camera"), 40, () => TurnCamera(!_cameraOn));
        Button hangUp = Critical(Icon(HangUpGlyph), Strings.T("End call"), () => HungUp?.Invoke());
        hangUp.Width = 48;
        hangUp.Height = 32;
        hangUp.Padding = new Thickness(0);
        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(2) };
        keys.Children.Add(_pipMic);
        keys.Children.Add(_pipCamera);
        keys.Children.Add(PipShareKey());
        keys.Children.Add(hangUp);
        Border bottom = PipPanel(keys);
        bottom.HorizontalAlignment = HorizontalAlignment.Center;
        bottom.VerticalAlignment = VerticalAlignment.Bottom;

        _pipOver = new Grid { Opacity = 0, IsHitTestVisible = false };
        _pipOver.Children.Add(top);
        _pipOver.Children.Add(bottom);
        _pipOver.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        // By the keyboard they are reached all the same.
        _pipOver.GettingFocus += (_, args) =>
        {
            if (args.InputDevice == FocusInputDeviceKind.Keyboard)
            {
                ShowPipFor();
            }
        };
        _pipOver.DoubleTapped += (_, args) => args.Handled = true;

        // Muted is seen without the pointer, too.
        _pipMuted = PipPanel(new FontIcon { Glyph = MicOffGlyph, FontSize = 14, Margin = new Thickness(8, 7, 8, 7), Foreground = new SolidColorBrush(Colors.White) });
        _pipMuted.HorizontalAlignment = HorizontalAlignment.Left;
        _pipMuted.VerticalAlignment = VerticalAlignment.Bottom;
        _pipMuted.Visibility = Visibility.Collapsed;
        _pipMuted.IsHitTestVisible = false;

        // Over any picture, so dark in either theme.
        _pip = new Grid
        {
            Visibility = Visibility.Collapsed,
            RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x20, 0x20, 0x20)),
        };
        _pip.Children.Add(_pipPicture);
        _pip.Children.Add(_pipImage);
        _pip.Children.Add(_pipTiles);
        _pip.Children.Add(_pipMuted);
        _pip.Children.Add(_pipOver);
        _pip.Children.Add(_pipStrip);
        _pip.PointerEntered += (_, _) => PointPip(true);
        _pip.PointerMoved += (_, args) =>
        {
            PointPip(true);
            DragPip(args);
        };
        _pip.PointerExited += (_, args) =>
        {
            // Also said when it only goes from the picture onto a button.
            Point at = args.GetCurrentPoint(_pip).Position;
            if (_pipHeld is not null)
            {
                return;
            }
            if (at.X <= 0 || at.Y <= 0 || at.X >= _pip.ActualWidth || at.Y >= _pip.ActualHeight)
            {
                PointPip(false);
            }
        };
        _pip.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(_pip).Properties.IsLeftButtonPressed && GetCursorPos(out PointInt32 at) && _pip.CapturePointer(args.Pointer))
            {
                _pipHeld = (at.X, at.Y, AppWindow.Position);
            }
        };
        _pip.PointerReleased += (_, args) =>
        {
            _pipHeld = null;
            _pip.ReleasePointerCapture(args.Pointer);
        };
        _pip.PointerCaptureLost += (_, _) => _pipHeld = null;
        _pip.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            SetCompact(false);
        };
        _pipHides.Tick += (_, _) =>
        {
            _pipHides.Stop();
            ShowPipOver(_pipPointed);
        };
        Closed += (_, _) => _pipHides.Stop();
        return _pip;
    }

    private static TextBlock PipText(string style) => new()
    {
        Style = Style(style),
        Foreground = new SolidColorBrush(Colors.White),
        VerticalAlignment = VerticalAlignment.Center,
        MaxLines = 1,
    };

    private static Border PipPanel(UIElement inside) => new()
    {
        Margin = new Thickness(8),
        CornerRadius = new CornerRadius(6),
        Background = new SolidColorBrush(ColorHelper.FromArgb(0x99, 0, 0, 0)),
        Child = inside,
    };

    // --- its buttons, with the pointer ----------------------------------------------

    private void PointPip(bool over)
    {
        if (_pipPointed != over)
        {
            _pipPointed = over;
            _pipHides.Stop();
            ShowPipOver(over);
        }
    }

    /// <summary>For a moment, without the pointer.</summary>
    private void ShowPipFor()
    {
        ShowPipOver(true);
        _pipHides.Stop();
        _pipHides.Start();
    }

    private void ShowPipOver(bool shown)
    {
        // Once the call is over it says so, till the window goes.
        shown |= Ended;
        _pipOver.Opacity = shown ? 1 : 0;
        _pipOver.IsHitTestVisible = shown;
        _pipMuted.Opacity = shown ? 0 : 1;
    }

    private void ShowPipMute()
    {
        _pipMicIcon.Glyph = _muted ? MicOffGlyph : MicGlyph;
        Tip(_pipMic, _muted ? Strings.T("Unmute") : Strings.T("Mute"));
        _pipMuted.Visibility = _muted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowPipCamera()
    {
        _pipCamera.Content = CameraIcon(_cameraOn);
        Tip(_pipCamera, _cameraOn ? Strings.T("Turn off camera") : Strings.T("Turn on camera"));
    }

    // --- its place ------------------------------------------------------------------

    /// <summary>Their picture's shape, or one for their photo, or for a
    /// group's few.</summary>
    private double PipShape => _tilesShown ? TilesShape : _showingVideo && _sight.Any ? _sight.Shape : 4.0 / 3;

    private PipPlace WorkArea(WindowId near)
    {
        RectInt32 work = DisplayArea.GetFromWindowId(near, DisplayAreaFallback.Primary).WorkArea;
        return new PipPlace(work.X, work.Y, work.Width, work.Height);
    }

    /// <summary>The window's own edge, round the picture and not of it.</summary>
    private (int Wide, int High) PipEdge
    {
        get
        {
            SizeInt32 whole = AppWindow.Size, inside = AppWindow.ClientSize;
            return (whole.Width - inside.Width, whole.Height - inside.Height);
        }
    }

    /// <summary>Where the picture is on the screen.</summary>
    private PipPlace PipNow
    {
        get
        {
            PointInt32 at = AppWindow.Position;
            SizeInt32 inside = AppWindow.ClientSize;
            return new PipPlace(at.X + (PipEdge.Wide / 2), at.Y, inside.Width, inside.Height);
        }
    }

    private void PutPip(PipPlace place)
    {
        (int wide, int high) = PipEdge;
        AppWindow.MoveAndResize(new RectInt32(place.X - (wide / 2), place.Y, place.Width + wide, place.Height + high));
    }

    private void PlacePip()
    {
        PipPlace screen = WorkArea(AppWindow.Id);
        PutPip(_pipPlace?.Turned(screen, PipShape, _scale) ?? PipPlace.First(screen, PipShape, _scale));
        // Seen at first, to be known of.
        _pipPointed = false;
        ShowPipFor();
    }

    /// <summary>Their picture is of another shape, or there is one now: the
    /// small window follows.</summary>
    private void TurnPip()
    {
        if (Pip && !Ended)
        {
            PutPip(PipNow.Turned(WorkArea(AppWindow.Id), PipShape, _scale));
        }
    }

    private void DragPip(PointerRoutedEventArgs args)
    {
        if (_pipHeld is not (int x, int y, PointInt32 window))
        {
            return;
        }
        args.Handled = true;
        // By the screen's pointer: the window moves under the one it has.
        if (GetCursorPos(out PointInt32 at))
        {
            AppWindow.Move(new PointInt32(window.X + at.X - x, window.Y + at.Y - y));
        }
    }

    /// <summary>Windows' own buttons, and its bar, gone from the small window
    /// with the picture, and back again.</summary>
    private void HideTitle(bool hidden)
    {
        if (hidden == _titleHidden)
        {
            return;
        }
        _titleHidden = hidden;
        try
        {
            AppWindow.TitleBar.PreferredHeightOption = hidden ? TitleBarHeightOption.Collapsed : TitleBarHeightOption.Standard;
        }
        catch (Exception error)
        {
            CrashLog.Write("hiding the small call window's title bar", error);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointInt32 point);
}
