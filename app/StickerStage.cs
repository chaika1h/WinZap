using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// Where a sticker is cut out: all of the picture is seen, from one edge of
/// the dialog to the other over its own blurred colours, and what isn't in
/// the sticker is dimmed. The picture is dragged under the shape and zoomed
/// by the wheel; the shape stays in the middle and turns into another.
/// Everything that moves is drawn from one place (<see cref="Place"/>), so
/// the outline, the dimming and the picture are never a frame apart.
/// </summary>
internal sealed class StickerStage
{
    /// <summary>The sticker's side on it, where the window is tall enough.</summary>
    public const double Side = 260;
    /// <summary>What is above and below the sticker, together.</summary>
    public const double Beside = 48;

    /// <summary>How much of a notch of the wheel is zoom: a sixth more.</summary>
    private const double Notch = 0.15;
    /// <summary>Moved less than this, a press was a click.</summary>
    private const double Slack = 3;
    private const double MarkSide = 26;
    /// <summary>How strong the blurred colours behind the picture are.</summary>
    private const double Colours = 0.8;

    private static readonly SolidColorBrush Under = Theme.Paired(Rgb(0xFF, 0xEC, 0xE8, 0xE5), Rgb(0xFF, 0x1C, 0x1A, 0x19));
    private static readonly SolidColorBrush Dim = Theme.Paired(Rgb(0x94, 0xFF, 0xFE, 0xFD), Rgb(0xA3, 0x1F, 0x1C, 0x1B));
    private static readonly SolidColorBrush TipGround = Theme.Paired(Rgb(0xFF, 0x2B, 0x28, 0x27), Rgb(0xFF, 0xF7, 0xF3, 0xF1));
    private static readonly SolidColorBrush TipInk = Theme.Paired(Rgb(0xFF, 0xFF, 0xFF, 0xFF), Rgb(0xFF, 0x1C, 0x1A, 0x19));

    private static Color Rgb(byte alpha, byte red, byte green, byte blue) => Color.FromArgb(alpha, red, green, blue);

    /// <summary>How it all stands at a moment: the shape's size and its
    /// corners, the picture's zoom and how far its middle is from the
    /// shape's, and the sound mark's distance from the shape's corner.</summary>
    private readonly record struct Pose(double Wide, double High, double Corner, double Zoom, double X, double Y, double Inset)
    {
        public static Pose Between(Pose from, Pose to, double at)
        {
            double Mid(double one, double other) => one + ((other - one) * at);
            return new Pose(
                Mid(from.Wide, to.Wide), Mid(from.High, to.High), Mid(from.Corner, to.Corner),
                Mid(from.Zoom, to.Zoom), Mid(from.X, to.X), Mid(from.Y, to.Y), Mid(from.Inset, to.Inset));
        }
    }

    private readonly Image _ground = new() { Stretch = Stretch.Fill, Opacity = Colours };
    private readonly Canvas _pictures = new() { RenderTransform = new TranslateTransform() };
    private readonly CompositeTransform _pose = new();
    private readonly Path _dim;
    private readonly Path _edge;
    private readonly Path _rim;
    private readonly Path _thirds;
    private readonly Outline _all = new();
    private readonly Outline _hole = new();
    private readonly Outline _edgeLine = new();
    private readonly Outline _rimLine = new();
    private readonly LineGeometry[] _lines = [new(), new(), new(), new()];
    private readonly SoundMark _mark = new((int)MarkSide);
    private readonly Grid _markPlace;
    private readonly TranslateTransform _markAt = new();
    private readonly Border _tip;
    private readonly TextBlock _tipWords;
    private readonly RectangleGeometry _clip = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _tipTimer;

    private FrameworkElement? _picture;
    private double _width = 1, _height = 1;
    /// <summary>How much larger the picture is laid out than it is shown at rest.</summary>
    private double _over = 1;
    private double _side = Side;

    private StickerShape _shape = StickerShape.Soft;
    private double _zoom = 1, _x = 0.5, _y = 0.5;

    private Pose _shown, _from, _to;
    private long _began;
    private bool _moving;

    private bool _pressed, _dragged;
    private Point _pressedAt;
    private Pose _held;

    public StickerStage()
    {
        _dim = new Path { Fill = Dim, Data = new PathGeometry { FillRule = FillRule.EvenOdd, Figures = { _all.Figure, _hole.Figure } } };
        _rim = new Path { Stroke = new SolidColorBrush(Rgb(0x2E, 0, 0, 0)), StrokeThickness = 1, Data = new PathGeometry { Figures = { _rimLine.Figure } } };
        _edge = new Path { Stroke = new SolidColorBrush(Rgb(0xE6, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1.5, Data = new PathGeometry { Figures = { _edgeLine.Figure } } };
        var lines = new GeometryGroup();
        foreach (LineGeometry line in _lines)
        {
            lines.Children.Add(line);
        }
        _thirds = new Path
        {
            Stroke = new SolidColorBrush(Rgb(0x8C, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1,
            Data = lines,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        _markPlace = new Grid { Width = MarkSide, Height = MarkSide, RenderTransform = _markAt, Opacity = 0, Children = { _mark.View } };
        _tipWords = new TextBlock { FontSize = 13, Foreground = TipInk, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        _tip = new Border
        {
            MaxWidth = 460,
            Margin = new Thickness(16, 0, 16, 14),
            Padding = new Thickness(14, 7, 14, 8),
            CornerRadius = new CornerRadius(6),
            Background = TipGround,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0,
            Child = _tipWords,
        };
        var over = new Canvas { Children = { _pictures, _dim, _rim, _edge, _thirds, _markPlace } };
        View = new Grid { Background = Under, Clip = _clip, ManipulationMode = ManipulationModes.None };
        foreach (FrameworkElement part in new FrameworkElement[] { _ground, over, _tip })
        {
            // Pressed, dragged and scrolled as one.
            part.IsHitTestVisible = false;
            View.Children.Add(part);
        }
        // The blur reaches past the edges: its own aren't seen.
        _ground.Margin = new Thickness(-40);
        View.Height = Side + Beside;
        View.SizeChanged += (_, _) => Lay();
        View.PointerPressed += Pressed;
        View.PointerMoved += Moved;
        View.PointerReleased += (_, args) => Released(args, click: true);
        View.PointerCanceled += (_, args) => Released(args, click: false);
        View.PointerCaptureLost += (_, args) => Released(args, click: false);
        View.PointerWheelChanged += Wheeled;
        View.IsTabStop = true;
        View.UseSystemFocusVisuals = true;
        View.FocusVisualMargin = new Thickness(3);
        View.KeyDown += Keyed;
        AutomationProperties.SetName(View, Strings.T("The sticker's picture"));
        View.Unloaded += (_, _) => Still();
    }

    public Grid View { get; }

    /// <summary>The zoom, changed here by the wheel, or by a shape that has none.</summary>
    public event Action? Changed;

    /// <summary>Clicked, not dragged.</summary>
    public event Action? Clicked;

    public StickerCrop Crop => new(_shape, _zoom, _x, _y);

    public double Zoom => _zoom;

    // --- what is on it ----------------------------------------------------------

    /// <summary>Another picture, of this size, whole and in the middle again.</summary>
    /// <param name="over">How much larger to lay it out than it is seen: a
    /// video is drawn at the size it is laid out, not at its own.</param>
    public void Put(FrameworkElement picture, double width, double height, double over)
    {
        Still();
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        picture.VerticalAlignment = VerticalAlignment.Top;
        picture.RenderTransformOrigin = new Point(0.5, 0.5);
        picture.RenderTransform = _pose;
        _pictures.Children.Clear();
        _pictures.Children.Add(picture);
        _picture = picture;
        (_width, _height, _over) = (Math.Max(1, width), Math.Max(1, height), over);
        (_zoom, _x, _y) = (1, 0.5, 0.5);
        Lay();
        if (picture.IsLoaded || View.IsLoaded)
        {
            Motion.FadeIn(picture);
            Hint();
        }
        else
        {
            View.Loaded += Appeared;
        }
        Changed?.Invoke();
    }

    private void Appeared(object sender, RoutedEventArgs args)
    {
        View.Loaded -= Appeared;
        Hint();
    }

    /// <summary>Its colours, blurred, behind it (<see cref="GroundOf"/>).</summary>
    public void Ground(ImageSource? colours)
    {
        _ground.Source = colours;
        if (colours is not null && View.IsLoaded)
        {
            Motion.Cancel(_ground);
            _ground.Opacity = 0;
            Motion.Fade(_ground, Colours, Motion.Normal, Motion.EasyEase);
        }
    }

    /// <summary>What it can be dragged by, shown once without a word: it
    /// comes to rest from a little to the side there is more of.</summary>
    private void Hint()
    {
        if (!Motion.Enabled || _shape == StickerShape.Whole)
        {
            return;
        }
        (double acrossRoom, double downRoom) = Room(_zoom);
        double far = Math.Min(22, Math.Max(acrossRoom, downRoom));
        if (far < 1)
        {
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(
            _pictures.RenderTransform, acrossRoom >= downRoom ? "X" : "Y", -far, 0, 700, Motion.DecelerateMax));
        Motion.Play(_pictures, storyboard);
    }

    /// <summary>The mark of a sticker with a sound.</summary>
    public void Loud(bool on)
    {
        if (_markPlace.Opacity != (on ? 1 : 0))
        {
            Motion.Fade(_markPlace, on ? 1 : 0, Motion.Fast, Motion.EasyEase);
        }
    }

    /// <summary>A few words over it for a moment (a file that can't be used).</summary>
    public void Say(string words)
    {
        _tipWords.Text = words;
        Motion.Fade(_tip, 1, Motion.Fast, Motion.EasyEase);
        if (_tipTimer is null)
        {
            _tipTimer = View.DispatcherQueue.CreateTimer();
            _tipTimer.Interval = TimeSpan.FromSeconds(4);
            _tipTimer.IsRepeating = false;
            _tipTimer.Tick += (_, _) => Motion.Fade(_tip, 0, Motion.Normal, Motion.EasyEase);
        }
        _tipTimer.Start();
    }

    // --- shape and zoom ------------------------------------------------------------

    public void Pick(StickerShape shape, bool still = false)
    {
        _shape = shape;
        Cursors.Move(View, shape != StickerShape.Whole);
        Go(still);
        Changed?.Invoke();
    }

    public void ZoomTo(double zoom)
    {
        zoom = Math.Clamp(zoom, 1, StickerCrop.MaxZoom);
        if (_shape == StickerShape.Whole || zoom == _zoom)
        {
            return;
        }
        // About the point in the sticker's middle, but the picture's edges
        // stay out of it.
        _zoom = zoom;
        Hold();
        Go(still: false);
        Changed?.Invoke();
    }

    /// <summary>In a low window the sticker is smaller here.</summary>
    public void Fit(double side)
    {
        side = Math.Clamp(side, 120, Side);
        if (side != _side)
        {
            _side = side;
            View.Height = side + Beside;
            Lay();
        }
    }

    // --- where everything is ------------------------------------------------------

    /// <summary>The picture's width and height when it just fills the sticker.</summary>
    private (double Width, double Height) Filled
    {
        get
        {
            double scale = Math.Max(_side / _width, _side / _height);
            return (_width * scale, _height * scale);
        }
    }

    /// <summary>How far it can be moved from the middle, across and down.</summary>
    private (double Across, double Down) Room(double zoom)
    {
        (double width, double height) = Filled;
        return (((width * zoom) - _side) / 2, ((height * zoom) - _side) / 2);
    }

    /// <summary>The point in the middle, kept where no edge gets in.</summary>
    private void Hold()
    {
        (double width, double height) = Filled;
        double across = _side / (width * _zoom) / 2, down = _side / (height * _zoom) / 2;
        _x = Math.Clamp(_x, Math.Min(across, 0.5), Math.Max(1 - across, 0.5));
        _y = Math.Clamp(_y, Math.Min(down, 0.5), Math.Max(1 - down, 0.5));
    }

    private Pose Aim()
    {
        (double width, double height) = Filled;
        if (_shape == StickerShape.Whole)
        {
            double fit = Math.Min(_side / width, _side / height);
            return new Pose(width * fit, height * fit, 6, fit, 0, 0, 8);
        }
        double inset = _shape switch { StickerShape.Round => 44, StickerShape.Soft => 12, _ => 8 };
        return new Pose(
            _side, _side, StickerCrop.Corner(_shape) * _side, _zoom,
            (0.5 - _x) * width * _zoom, (0.5 - _y) * height * _zoom, inset * _side / Side);
    }

    /// <summary>To how it should stand now, from wherever it is.</summary>
    private void Go(bool still)
    {
        _to = Aim();
        if (still || !Motion.Enabled || !View.IsLoaded)
        {
            Still();
            _shown = _to;
            Place();
            return;
        }
        _from = _shown;
        _began = Stopwatch.GetTimestamp();
        if (!_moving)
        {
            _moving = true;
            CompositionTarget.Rendering += Step;
        }
    }

    private void Step(object? sender, object args)
    {
        double at = Stopwatch.GetElapsedTime(_began).TotalMilliseconds / Motion.Slow;
        _shown = at >= 1 ? _to : Pose.Between(_from, _to, Motion.At(Motion.DecelerateMax, at));
        if (at >= 1)
        {
            Still();
        }
        Place();
    }

    /// <summary>The window it is in is gone: nothing of it is waited for.</summary>
    public void End()
    {
        View.Loaded -= Appeared;
        _tipTimer?.Stop();
        Still();
    }

    private void Still()
    {
        if (_moving)
        {
            _moving = false;
            CompositionTarget.Rendering -= Step;
        }
    }

    /// <summary>The picture laid out anew: another one, or another size.</summary>
    private void Lay()
    {
        _clip.Rect = new Rect(0, 0, View.ActualWidth, View.ActualHeight);
        if (_picture is null || View.ActualWidth <= 0)
        {
            return;
        }
        (double width, double height) = Filled;
        _picture.Width = width * _over;
        _picture.Height = height * _over;
        Canvas.SetLeft(_picture, (View.ActualWidth - _picture.Width) / 2);
        Canvas.SetTop(_picture, (View.ActualHeight - _picture.Height) / 2);
        Hold();
        Go(still: true);
    }

    private void Place()
    {
        double middle = View.ActualWidth / 2, half = View.ActualHeight / 2;
        if (middle <= 0)
        {
            return;
        }
        _pose.ScaleX = _pose.ScaleY = _shown.Zoom / _over;
        _pose.TranslateX = _shown.X;
        _pose.TranslateY = _shown.Y;
        double left = middle - (_shown.Wide / 2), top = half - (_shown.High / 2);
        double corner = Math.Min(_shown.Corner, Math.Min(_shown.Wide, _shown.High) / 2);
        _all.Set(0, 0, View.ActualWidth, View.ActualHeight, 0);
        _hole.Set(left, top, _shown.Wide, _shown.High, corner);
        _edgeLine.Set(left + 0.75, top + 0.75, _shown.Wide - 1.5, _shown.High - 1.5, corner - 0.75);
        _rimLine.Set(left - 0.5, top - 0.5, _shown.Wide + 1, _shown.High + 1, corner > 0 ? corner + 0.5 : 0);
        _markAt.X = Math.Round(left + _shown.Wide - MarkSide - _shown.Inset);
        _markAt.Y = Math.Round(top + _shown.High - MarkSide - _shown.Inset);
        // The lines end where the shape does.
        double third = _shown.Wide / 6, straight = (_shown.Wide / 2) - corner;
        double reach = third <= straight
            ? _shown.High / 2
            : straight + Math.Sqrt(Math.Max(0, (corner * corner) - ((third - straight) * (third - straight))));
        reach -= 1.5;
        for (int line = 0; line < _lines.Length; line++)
        {
            double off = line % 2 == 0 ? -third : third;
            bool upright = line < 2;
            _lines[line].StartPoint = upright ? new Point(middle + off, half - reach) : new Point(middle - reach, half + off);
            _lines[line].EndPoint = upright ? new Point(middle + off, half + reach) : new Point(middle + reach, half + off);
        }
    }

    // --- the pointer ---------------------------------------------------------------

    private void Pressed(object sender, PointerRoutedEventArgs args)
    {
        PointerPoint point = args.GetCurrentPoint(View);
        if (_pressed || !point.Properties.IsLeftButtonPressed || !View.CapturePointer(args.Pointer))
        {
            return;
        }
        _pressed = true;
        _dragged = false;
        _pressedAt = point.Position;
        args.Handled = true;
    }

    private void Moved(object sender, PointerRoutedEventArgs args)
    {
        if (!_pressed)
        {
            return;
        }
        Point now = args.GetCurrentPoint(View).Position;
        double across = now.X - _pressedAt.X, down = now.Y - _pressedAt.Y;
        if (!_dragged)
        {
            if (Math.Abs(across) <= Slack && Math.Abs(down) <= Slack)
            {
                return;
            }
            _dragged = true;
            _pressedAt = now;
            _held = Aim();
            if (_shape != StickerShape.Whole)
            {
                _thirds.Opacity = 1;
            }
            return;
        }
        if (_shape == StickerShape.Whole)
        {
            return;
        }
        // Under the hand, without easing.
        (double width, double height) = Filled;
        _x = 0.5 - ((_held.X + across) / (width * _zoom));
        _y = 0.5 - ((_held.Y + down) / (height * _zoom));
        Hold();
        Go(still: true);
        args.Handled = true;
    }

    private void Released(PointerRoutedEventArgs args, bool click)
    {
        if (!_pressed)
        {
            return;
        }
        _pressed = false;
        _thirds.Opacity = 0;
        View.ReleasePointerCapture(args.Pointer);
        if (click && !_dragged)
        {
            Clicked?.Invoke();
        }
        args.Handled = true;
    }

    private void Wheeled(object sender, PointerRoutedEventArgs args)
    {
        PointerPointProperties wheel = args.GetCurrentPoint(View).Properties;
        if (_shape == StickerShape.Whole || wheel.IsHorizontalMouseWheel || _dragged && _pressed)
        {
            return;
        }
        ZoomTo(_zoom * Math.Exp(wheel.MouseWheelDelta / 120.0 * Notch));
        args.Handled = true;
    }

    /// <summary>The arrow keys move the picture as the hand would, plus and
    /// minus zoom, and the space bar is a click.</summary>
    private void Keyed(object sender, KeyRoutedEventArgs args)
    {
        const double Step = 10;
        switch (args.Key)
        {
            case VirtualKey.Left:
                Nudge(-Step, 0);
                break;
            case VirtualKey.Right:
                Nudge(Step, 0);
                break;
            case VirtualKey.Up:
                Nudge(0, -Step);
                break;
            case VirtualKey.Down:
                Nudge(0, Step);
                break;
            case VirtualKey.Add or (VirtualKey)0xBB:
                ZoomTo(_zoom + StickerCrop.ZoomStep);
                break;
            case VirtualKey.Subtract or (VirtualKey)0xBD:
                ZoomTo(_zoom - StickerCrop.ZoomStep);
                break;
            case VirtualKey.Space:
                Clicked?.Invoke();
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    private void Nudge(double across, double down)
    {
        if (_shape == StickerShape.Whole)
        {
            return;
        }
        (double width, double height) = Filled;
        _x -= across / (width * _zoom);
        _y -= down / (height * _zoom);
        Hold();
        Go(still: false);
    }

    /// <summary>A rectangle with round corners that can be another from one
    /// frame to the next: only its points change.</summary>
    private sealed class Outline
    {
        private readonly LineSegment[] _sides = [new(), new(), new(), new()];
        private readonly ArcSegment[] _corners = [Turn(), Turn(), Turn(), Turn()];

        public Outline()
        {
            Figure = new PathFigure { IsClosed = true };
            for (int at = 0; at < _sides.Length; at++)
            {
                Figure.Segments.Add(_sides[at]);
                Figure.Segments.Add(_corners[at]);
            }
        }

        public PathFigure Figure { get; }

        private static ArcSegment Turn() => new() { SweepDirection = SweepDirection.Clockwise };

        public void Set(double left, double top, double width, double height, double corner)
        {
            corner = Math.Max(0, corner);
            double right = left + Math.Max(0, width), low = top + Math.Max(0, height);
            Figure.StartPoint = new Point(left + corner, top);
            _sides[0].Point = new Point(right - corner, top);
            _corners[0].Point = new Point(right, top + corner);
            _sides[1].Point = new Point(right, low - corner);
            _corners[1].Point = new Point(right - corner, low);
            _sides[2].Point = new Point(left + corner, low);
            _corners[2].Point = new Point(left, low - corner);
            _sides[3].Point = new Point(left, top + corner);
            _corners[3].Point = new Point(left + corner, top);
            foreach (ArcSegment turn in _corners)
            {
                turn.Size = new Size(corner, corner);
            }
        }
    }
}
