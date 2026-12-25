using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Closer to a call's picture, to read what is held up to the camera: the
/// wheel (or two fingers on a touchpad) goes to where the pointer is,
/// dragging looks around, a double click goes closer and back, and a small
/// bar in the corner says how close it is. The frames go on coming
/// meanwhile: only where the picture is drawn changes.
/// </summary>
internal sealed class PictureZoom
{
    /// <summary>The bar's room in the corner, its margins with it.</summary>
    public const double BarRoom = 32 + 44 + 32 + (2 * 12);

    private readonly Grid _place;
    private readonly FrameworkElement _picture;
    private readonly CompositeTransform _move = new();
    private readonly Border _bar;
    private readonly TextBlock _says;
    private (double Width, double Height) _size;
    private readonly ZoomGlide _glide;
    private Point? _held;
    private bool _over;
    private bool _cursor;

    /// <param name="place">What the picture is in; it sees only as much.</param>
    /// <param name="picture">In the middle of it, all of it.</param>
    public PictureZoom(Grid place, FrameworkElement picture)
    {
        _place = place;
        _picture = picture;
        _glide = new ZoomGlide(Put);
        picture.RenderTransformOrigin = new Point(0.5, 0.5);
        picture.RenderTransform = _move;
        _says = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center };
        _bar = Bar();
        place.Children.Add(_bar);
        Say();

        place.SizeChanged += (_, args) =>
        {
            place.Clip = new RectangleGeometry { Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
            Keep();
        };
        place.PointerWheelChanged += Wheel;
        place.PointerPressed += (_, args) =>
        {
            PointerPoint point = args.GetCurrentPoint(place);
            if (Closer && point.Properties.IsLeftButtonPressed && place.CapturePointer(args.Pointer))
            {
                _held = point.Position;
                args.Handled = true;
            }
        };
        place.PointerMoved += (_, args) =>
        {
            if (_held is not Point from)
            {
                return;
            }
            // It goes with the pointer, not after it.
            Point to = args.GetCurrentPoint(place).Position;
            _held = to;
            Look(to.X - from.X, to.Y - from.Y);
            args.Handled = true;
        };
        place.PointerReleased += (_, args) =>
        {
            if (_held is not null)
            {
                _held = null;
                place.ReleasePointerCapture(args.Pointer);
            }
        };
        place.PointerCaptureLost += (_, _) => _held = null;
        place.PointerEntered += (_, _) => ShowBar(over: true);
        place.PointerExited += (_, _) => ShowBar(over: false);
        place.PointerCanceled += (_, _) => ShowBar(over: false);
        place.DoubleTapped += (_, args) =>
        {
            Point at = args.GetPosition(place);
            To(Closer ? 1 : ZoomGlide.Tapped, at);
            args.Handled = true;
        };
        place.Unloaded += (_, _) => _glide.Stop();
    }

    /// <summary>The frames' size: another, when their phone is turned.</summary>
    public void Fit(int width, int height)
    {
        if (_size != (width, height))
        {
            _size = (width, height);
            Keep();
        }
    }

    /// <summary>Closer, or further, at the middle of what is seen.</summary>
    public void In() => To(_glide.Going.Scale * ZoomGlide.Step, Middle);

    public void Out() => To(_glide.Going.Scale / ZoomGlide.Step, Middle);

    /// <summary>All of the picture again, <paramref name="atOnce"/> when it
    /// is gone.</summary>
    public void Whole(bool atOnce = false)
    {
        if (atOnce)
        {
            _held = null;
            _glide.Set(ZoomSpot.Whole);
        }
        else
        {
            _glide.To(ZoomSpot.Whole);
        }
        Say();
    }

    private bool Closer => _glide.Going.Scale > 1;

    private (double Width, double Height) Room => (_place.ActualWidth, _place.ActualHeight);

    private Point Middle => new(_place.ActualWidth / 2, _place.ActualHeight / 2);

    /// <summary>The picture's size when all of it is seen.</summary>
    private (double Width, double Height) Fitted
    {
        get
        {
            if (_size.Width <= 0 || _size.Height <= 0)
            {
                return (0, 0);
            }
            double fit = Math.Min(_place.ActualWidth / _size.Width, _place.ActualHeight / _size.Height);
            return (_size.Width * fit, _size.Height * fit);
        }
    }

    private void Wheel(object sender, PointerRoutedEventArgs args)
    {
        PointerPoint point = args.GetCurrentPoint(_place);
        args.Handled = true;
        if (!point.Properties.IsHorizontalMouseWheel)
        {
            // A wheel turns in notches; fingers on a touchpad are followed.
            To(_glide.Going.Scale * ZoomGlide.Turned(point.Properties.MouseWheelDelta), point.Position,
                glide: args.Pointer.PointerDeviceType == PointerDeviceType.Mouse);
        }
    }

    private void To(double scale, Point at, bool glide = true)
    {
        ZoomSpot spot = _glide.Going.At(at.X, at.Y, scale, Fitted, Room);
        if (glide)
        {
            _glide.To(spot);
        }
        else
        {
            _glide.Set(spot);
        }
        Say();
    }

    private void Look(double x, double y) => _glide.Both(spot => spot.Moved(x, y, Fitted, Room));

    /// <summary>Its place, or the picture, is of another size now.</summary>
    private void Keep() => _glide.Both(spot => spot.Kept(Fitted, Room));

    private void Put(ZoomSpot spot)
    {
        _move.ScaleX = spot.Scale;
        _move.ScaleY = spot.Scale;
        _move.TranslateX = spot.X;
        _move.TranslateY = spot.Y;
    }

    // --- the bar in the corner ---------------------------------------------------

    /// <summary>Something else is in the corner, this high: the bar is above it.</summary>
    public void Above(double high) => _bar.Margin = new Thickness(12, 12, 12, 12 + high);

    private Border Bar()
    {
        var keys = new StackPanel { Orientation = Orientation.Horizontal };
        keys.Children.Add(Key(new FontIcon { Glyph = "\uE738", FontSize = 12 }, Strings.T("Zoom out"), 32, Out));
        keys.Children.Add(Key(_says, Strings.T("Fit"), 44, () => Whole()));
        keys.Children.Add(Key(new FontIcon { Glyph = "\uE710", FontSize = 12 }, Strings.T("Zoom in"), 32, In));
        var bar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
            Child = keys,
            Opacity = 0,
            IsHitTestVisible = false,
        };
        // Only from here on: it isn't there at first, rather than fading out.
        bar.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        // Two quick presses of its buttons aren't a double click on the picture.
        bar.DoubleTapped += (_, args) => args.Handled = true;
        return bar;
    }

    /// <summary>A button on such a bar: nothing but its sign till it is
    /// pointed at, over any picture.</summary>
    public static Button Key(UIElement face, string tip, double width, Action press)
    {
        var button = new Button
        {
            Content = face,
            Width = width,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            Foreground = new SolidColorBrush(Colors.White),
        };
        foreach ((string state, byte light) in new[] { ("PointerOver", (byte)0x26), ("Pressed", (byte)0x14) })
        {
            button.Resources["ButtonBackground" + state] = new SolidColorBrush(Windows.UI.Color.FromArgb(light, 0xFF, 0xFF, 0xFF));
            button.Resources["ButtonForeground" + state] = new SolidColorBrush(Colors.White);
        }
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => press();
        return button;
    }

    /// <summary>While the pointer is on the picture, and for as long as it
    /// isn't seen whole.</summary>
    private void ShowBar(bool over)
    {
        _over = over;
        Say();
    }

    private void Say()
    {
        bool closer = Closer;
        _says.Text = _glide.Going.Scale.ToString(closer ? "0.0" : "0", System.Globalization.CultureInfo.CurrentCulture) + "×";
        bool shown = _over || closer;
        _bar.Opacity = shown ? 1 : 0;
        _bar.IsHitTestVisible = shown;
        if (closer != _cursor)
        {
            // The pointer says there is something to drag.
            _cursor = closer;
            Cursors.Move(_picture, closer);
        }
    }
}
