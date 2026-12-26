using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace WinZap;

/// <summary>What a hand on the photo does.</summary>
internal enum PhotoTool
{
    None,
    Draw,
    Highlight,
    Hide,
    Crop,
}

/// <summary>
/// A photo about to be sent, with what was done to it laid over it: lines,
/// places hidden, and only the part that is sent, or all of it under the
/// crop's frame while that is being moved. The photo itself is never
/// touched, nor made again when it is turned: it is shown turned. What is
/// done is told as a new <see cref="PhotoEdits"/>, for whoever sends it.
/// </summary>
internal sealed class PhotoStage
{
    /// <summary>A finger's room round the frame's corners and sides.</summary>
    private const double Reach = 18;
    /// <summary>The frame gets no smaller than this on the screen.</summary>
    private const double Smallest = 56;

    private static readonly SolidColorBrush Veil = new(Color.FromArgb(0x8C, 0, 0, 0));
    private static readonly SolidColorBrush White = new(Microsoft.UI.Colors.White);
    private static readonly SolidColorBrush Thirds = new(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush Covered = new(Color.FromArgb(0xFF, 0x3A, 0x36, 0x34));

    private readonly SendFrame _frame;
    private readonly Canvas _layer = new();
    private readonly Image _picture = new() { Stretch = Stretch.Fill, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly RotateTransform _upright = new();
    private readonly Canvas _done = new() { IsHitTestVisible = false };
    private readonly Canvas _crop = new() { IsHitTestVisible = false };
    private readonly Grid _hand;

    private double _wide = 1, _high = 1;
    private int _rotation;
    private PhotoEdits _edits = PhotoEdits.None;
    private PhotoTool _tool;

    /// <summary>What a place looks like hidden, once worked out; until then
    /// it is covered.</summary>
    private readonly Dictionary<MarkupRect, ImageSource> _patches = new();
    private Func<Task<(byte[] Pixels, int Width, int Height)?>>? _pixels;
    private Task<(byte[] Pixels, int Width, int Height)?>? _read;

    // What the hand is at.
    private Pointer? _pointer;
    private Point _from;
    private MarkupRect _fromCrop;
    private CropSide _side;
    /// <summary>Where the hand moving the crop's frame has got to since the
    /// frame was last drawn.</summary>
    private Point? _cropTo;
    private List<MarkupPoint>? _line;
    private Polyline? _drawing;
    private Rectangle? _box;

    public PhotoStage(SendFrame frame)
    {
        _frame = frame;
        _picture.RenderTransform = _upright;
        _layer.Children.Add(_picture);
        _layer.Children.Add(_done);
        _hand = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed };
        frame.Inside.Children.Add(_layer);
        frame.Inside.Children.Add(_crop);
        frame.Inside.Children.Add(_hand);
        frame.Placed += Place;
        _hand.PointerPressed += Pressed;
        _hand.PointerMoved += Moved;
        _hand.PointerReleased += (_, args) => Released(args);
        _hand.PointerCaptureLost += (_, _) => Dropped();
    }

    /// <summary>The pen's colour and how thick it is, as a part of the
    /// photo's longer side.</summary>
    public Color Ink { get; set; } = Microsoft.UI.Colors.Red;

    public double Thick { get; set; } = 0.011;

    /// <summary>Something was done to the photo.</summary>
    public event Action<PhotoEdits>? Edited;

    /// <summary>The photo was taken hold of: the keyboard leaves the caption.</summary>
    public event Action? Touched;

    /// <param name="wide">The photo's own size, before it is turned.</param>
    /// <param name="pixels">Reads it, to show what a hidden place looks like.</param>
    public void Show(ImageSource? picture, double wide, double high, int rotation, PhotoEdits edits,
        Func<Task<(byte[] Pixels, int Width, int Height)?>> pixels)
    {
        if (!ReferenceEquals(_picture.Source, picture))
        {
            _picture.Source = picture;
            _patches.Clear();
            _read = null;
        }
        _pixels = pixels;
        (_wide, _high) = (Math.Max(1, wide), Math.Max(1, high));
        if (_rotation != rotation)
        {
            // What was hidden is the same place, seen from another side.
            _patches.Clear();
        }
        _rotation = rotation;
        _edits = edits;
        Arrange();
    }

    /// <summary>Another photo, or none: what was read of this one goes.</summary>
    public void Clear()
    {
        Dropped();
        _picture.Source = null;
        _patches.Clear();
        _read = null;
        _pixels = null;
        _edits = PhotoEdits.None;
        _done.Children.Clear();
        Tool = PhotoTool.None;
    }

    public PhotoTool Tool
    {
        get => _tool;
        set
        {
            if (_tool == value)
            {
                return;
            }
            Dropped();
            bool cropped = _tool == PhotoTool.Crop || value == PhotoTool.Crop;
            _tool = value;
            _hand.Visibility = value == PhotoTool.None ? Visibility.Collapsed : Visibility.Visible;
            Cursors.Set(_hand, InputSystemCursorShape.Cross);
            if (cropped)
            {
                Arrange();
            }
        }
    }

    // --- where everything is -------------------------------------------------------

    private bool Sideways => _rotation / 90 % 2 != 0;

    /// <summary>The photo's shape as it is turned.</summary>
    public double Aspect => Sideways ? _high / _wide : _wide / _high;

    /// <summary>The part of the photo that is seen: all of it while the
    /// crop's frame is on it.</summary>
    private MarkupRect Seen => _tool == PhotoTool.Crop ? MarkupRect.Whole : _edits.Crop;

    private void Arrange()
    {
        (double wide, double high) = Sideways ? (_high, _wide) : (_wide, _high);
        MarkupRect seen = Seen;
        _frame.Shape(wide * seen.W, high * seen.H);
    }

    /// <summary>All of the photo as large as what is seen of it asks for,
    /// and how far it is up and to the left of that.</summary>
    private Rect Whole
    {
        get
        {
            MarkupRect seen = Seen;
            double wide = _frame.Width / seen.W, high = _frame.Height / seen.H;
            return new Rect(-seen.X * wide, -seen.Y * high, wide, high);
        }
    }

    private void Place()
    {
        Rect whole = Whole;
        // Turned about its own middle, which is the middle of where it goes.
        (_picture.Width, _picture.Height) = Sideways ? (whole.Height, whole.Width) : (whole.Width, whole.Height);
        Canvas.SetLeft(_picture, whole.X + ((whole.Width - _picture.Width) / 2));
        Canvas.SetTop(_picture, whole.Y + ((whole.Height - _picture.Height) / 2));
        _upright.Angle = _rotation;
        DrawDone();
        DrawCrop();
    }

    private void DrawDone()
    {
        _done.Children.Clear();
        Rect whole = Whole;
        foreach (MarkupRect place in _edits.Blurs)
        {
            FrameworkElement patch = _patches.TryGetValue(place, out ImageSource? hidden)
                ? new Image { Source = hidden, Stretch = Stretch.Fill }
                : new Rectangle { Fill = Covered };
            Put(patch, whole, place);
            _done.Children.Add(patch);
            if (hidden is null)
            {
                _ = HideAsync(place);
            }
        }
        foreach (MarkupStroke stroke in _edits.Strokes)
        {
            Polyline line = Line(Color.FromArgb(stroke.A, stroke.R, stroke.G, stroke.B), stroke.ThicknessRatio, whole);
            foreach (MarkupPoint point in stroke.Points)
            {
                line.Points.Add(On(whole, point));
            }
            if (stroke.Points.Count == 1)
            {
                // A line of one point draws nothing: a dot is two, side by side.
                Point only = On(whole, stroke.Points[0]);
                line.Points.Add(new Point(only.X + 0.1, only.Y));
            }
            _done.Children.Add(line);
        }
        // What the hand is at now, over what was done before.
        if (((FrameworkElement?)_drawing ?? _box) is FrameworkElement now)
        {
            _done.Children.Add(now);
        }
    }

    private static Point On(Rect whole, MarkupPoint point) =>
        new(whole.X + (point.X * whole.Width), whole.Y + (point.Y * whole.Height));

    private static void Put(FrameworkElement element, Rect whole, MarkupRect place)
    {
        Canvas.SetLeft(element, whole.X + (place.X * whole.Width));
        Canvas.SetTop(element, whole.Y + (place.Y * whole.Height));
        element.Width = Math.Max(0, place.W * whole.Width);
        element.Height = Math.Max(0, place.H * whole.Height);
    }

    private static Polyline Line(Color ink, double thick, Rect whole) => new()
    {
        Stroke = new SolidColorBrush(ink),
        StrokeThickness = Math.Max(1.5, thick * Math.Max(whole.Width, whole.Height)),
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
    };

    /// <summary>A hidden place as it is sent, made of the photo by the same
    /// hand (<see cref="PhotoMarkup"/>).</summary>
    private async Task HideAsync(MarkupRect place)
    {
        try
        {
            if (_pixels is null)
            {
                return;
            }
            ImageSource? of = _picture.Source;
            int rotation = _rotation;
            if (await (_read ??= _pixels()) is not { } photo)
            {
                return;
            }
            // The photo as it was read is upright: the place on that.
            MarkupRect there = place;
            for (int turn = rotation / 90 % 4; turn is > 0 and < 4; turn++)
            {
                there = new MarkupRect(1 - there.Y - there.H, there.X, there.H, there.W);
            }
            (byte[] pixels, int wide, int high) = await Task.Run(() =>
                PhotoMarkup.Bake(photo.Pixels, photo.Width, photo.Height, Array.Empty<MarkupStroke>(), new[] { there }, there));
            if (!ReferenceEquals(of, _picture.Source) || rotation != _rotation || !_edits.Blurs.Contains(place))
            {
                return;
            }
            (pixels, wide, high) = Turned(pixels, wide, high, rotation / 90 % 4);
            var patch = new WriteableBitmap(wide, high);
            pixels.CopyTo(0, patch.PixelBuffer, 0, wide * high * 4);
            patch.Invalidate();
            _patches[place] = patch;
            DrawDone();
        }
        catch (Exception)
        {
            // It stays covered, which hides it as well; sent, it is made
            // from the photo again.
        }
    }

    /// <summary>A small picture turned by quarters to the right.</summary>
    private static (byte[] Pixels, int Width, int Height) Turned(byte[] pixels, int wide, int high, int quarters)
    {
        for (; quarters > 0; quarters--)
        {
            var turned = new byte[wide * high * 4];
            for (int y = 0; y < high; y++)
            {
                for (int x = 0; x < wide; x++)
                {
                    Buffer.BlockCopy(pixels, ((y * wide) + x) * 4, turned, ((x * high) + (high - 1 - y)) * 4, 4);
                }
            }
            (pixels, wide, high) = (turned, high, wide);
        }
        return (pixels, wide, high);
    }

    // --- the crop's frame -------------------------------------------------------------

    /// <summary>What the frame is made of, made once and then only moved:
    /// a mouse tells of its every step, up to a thousand a second, and made
    /// anew at each of them the frame stood still while the mouse went on.</summary>
    private readonly List<Rectangle> _pieces = [];

    private void DrawCrop()
    {
        _crop.Visibility = _tool == PhotoTool.Crop ? Visibility.Visible : Visibility.Collapsed;
        if (_tool != PhotoTool.Crop)
        {
            return;
        }
        double wide = _frame.Width, high = _frame.Height;
        MarkupRect crop = _edits.Crop;
        double left = crop.X * wide, top = crop.Y * high, across = crop.W * wide, down = crop.H * high;
        int at = 0;
        void Piece(double x, double y, double w, double h, Brush fill)
        {
            if (at == _pieces.Count)
            {
                var made = new Rectangle { Fill = fill };
                _pieces.Add(made);
                _crop.Children.Add(made);
            }
            Rectangle piece = _pieces[at++];
            piece.Width = Math.Max(0, w);
            piece.Height = Math.Max(0, h);
            Canvas.SetLeft(piece, x);
            Canvas.SetTop(piece, y);
        }
        Piece(0, 0, wide, top, Veil);
        Piece(0, top + down, wide, high - top - down, Veil);
        Piece(0, top, left, down, Veil);
        Piece(left + across, top, wide - left - across, down, Veil);
        for (int third = 1; third < 3; third++)
        {
            Piece(left + (across * third / 3), top, 1, down, Thirds);
            Piece(left, top + (down * third / 3), across, 1, Thirds);
        }
        Piece(left, top, across, 1, White);
        Piece(left, top + down - 1, across, 1, White);
        Piece(left, top, 1, down, White);
        Piece(left + across - 1, top, 1, down, White);
        // Its corners, thick, inside it: at the photo's edge they would be cut off.
        const double thick = 4;
        double arm = Math.Min(22, Math.Min(across, down) / 3);
        for (int corner = 0; corner < 4; corner++)
        {
            double x = corner % 2 == 0 ? left : left + across, y = corner < 2 ? top : top + down;
            double inX = corner % 2 == 0 ? 0 : 1, inY = corner < 2 ? 0 : 1;
            Piece(x - (inX * arm), y - (inY * thick), arm, thick, White);
            Piece(x - (inX * thick), y - (inY * arm), thick, arm, White);
        }
    }

    /// <summary>The frame where the hand is now, once for every picture the
    /// screen shows.</summary>
    private void CropFrame(object? sender, object args) => FollowHand();

    private void FollowHand()
    {
        if (_cropTo is not Point at)
        {
            return;
        }
        _cropTo = null;
        _edits = _edits with
        {
            Crop = PhotoEdits.Dragged(
                _fromCrop, _side,
                (at.X - _from.X) / _frame.Width, (at.Y - _from.Y) / _frame.Height,
                _edits.Shape, Aspect,
                Smallest / _frame.Width, Smallest / _frame.Height),
        };
        DrawCrop();
    }

    private CropSide SideAt(Point at)
    {
        MarkupRect crop = _edits.Crop;
        double left = crop.X * _frame.Width, top = crop.Y * _frame.Height;
        double right = left + (crop.W * _frame.Width), foot = top + (crop.H * _frame.Height);
        if (at.X < left - Reach || at.X > right + Reach || at.Y < top - Reach || at.Y > foot + Reach)
        {
            return CropSide.None;
        }
        // No more than a third of it from either side: the middle of a small
        // one still moves it.
        double nearX = Math.Min(Reach, (right - left) / 3), nearY = Math.Min(Reach, (foot - top) / 3);
        CropSide side = CropSide.None;
        side |= at.X < left + nearX ? CropSide.Left : at.X > right - nearX ? CropSide.Right : CropSide.None;
        side |= at.Y < top + nearY ? CropSide.Top : at.Y > foot - nearY ? CropSide.Bottom : CropSide.None;
        return side == CropSide.None ? CropSide.All : side;
    }

    private static InputSystemCursorShape PointerFor(CropSide side) => side switch
    {
        CropSide.None => InputSystemCursorShape.Arrow,
        CropSide.All => InputSystemCursorShape.SizeAll,
        CropSide.Left or CropSide.Right => InputSystemCursorShape.SizeWestEast,
        CropSide.Top or CropSide.Bottom => InputSystemCursorShape.SizeNorthSouth,
        CropSide.Left | CropSide.Top or CropSide.Right | CropSide.Bottom => InputSystemCursorShape.SizeNorthwestSoutheast,
        _ => InputSystemCursorShape.SizeNortheastSouthwest,
    };

    /// <summary>The crop's frame in a shape, as large as fits; or (0) let
    /// go of its shape, where it is.</summary>
    public void CropTo(double shape) =>
        Edit(_edits with { Shape = shape, Crop = shape > 0 ? PhotoEdits.Fitted(shape, Aspect) : _edits.Crop });

    // --- the hand on it ----------------------------------------------------------------

    private void Edit(PhotoEdits edits)
    {
        _edits = edits;
        DrawDone();
        DrawCrop();
        Edited?.Invoke(edits);
    }

    /// <summary>A place on the screen as one on the photo.</summary>
    private MarkupPoint OnPhoto(Point at)
    {
        Rect whole = Whole;
        return new MarkupPoint(
            Math.Clamp((at.X - whole.X) / whole.Width, 0, 1),
            Math.Clamp((at.Y - whole.Y) / whole.Height, 0, 1));
    }

    private void Pressed(object sender, PointerRoutedEventArgs args)
    {
        PointerPoint point = args.GetCurrentPoint(_hand);
        if (_pointer is not null || _frame.Turning || !point.Properties.IsLeftButtonPressed)
        {
            return;
        }
        Touched?.Invoke();
        _from = point.Position;
        if (_tool == PhotoTool.Crop)
        {
            _side = SideAt(_from);
            _fromCrop = _edits.Crop;
            if (_side == CropSide.None)
            {
                return;
            }
        }
        if (!_hand.CapturePointer(args.Pointer))
        {
            return;
        }
        _pointer = args.Pointer;
        args.Handled = true;
        if (_tool == PhotoTool.Crop)
        {
            CompositionTarget.Rendering += CropFrame;
        }
        Rect whole = Whole;
        if (_tool is PhotoTool.Draw or PhotoTool.Highlight)
        {
            _line = [OnPhoto(_from)];
            _drawing = Line(Ink, Thick, whole);
            _drawing.Points.Add(On(whole, _line[0]));
            _drawing.Points.Add(new Point(_from.X + 0.1, _from.Y));
            _done.Children.Add(_drawing);
        }
        else if (_tool == PhotoTool.Hide)
        {
            _box = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)),
                Stroke = White,
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 3 },
            };
            _done.Children.Add(_box);
            Put(_box, whole, Between(OnPhoto(_from), OnPhoto(_from)));
        }
    }

    private static MarkupRect Between(MarkupPoint one, MarkupPoint other) => new(
        Math.Min(one.X, other.X), Math.Min(one.Y, other.Y), Math.Abs(one.X - other.X), Math.Abs(one.Y - other.Y));

    private void Moved(object sender, PointerRoutedEventArgs args)
    {
        Point at = args.GetCurrentPoint(_hand).Position;
        if (_pointer is null)
        {
            if (_tool == PhotoTool.Crop)
            {
                Cursors.Set(_hand, PointerFor(SideAt(at)));
            }
            return;
        }
        args.Handled = true;
        Rect whole = Whole;
        if (_line is not null && _drawing is not null)
        {
            _line.Add(OnPhoto(at));
            _drawing.Points.Add(On(whole, _line[^1]));
        }
        else if (_box is not null)
        {
            Put(_box, whole, Between(OnPhoto(_from), OnPhoto(at)));
        }
        else if (_tool == PhotoTool.Crop)
        {
            _cropTo = at;
        }
    }

    private void Released(PointerRoutedEventArgs args)
    {
        if (_pointer is null)
        {
            return;
        }
        FollowHand();
        MarkupPoint from = OnPhoto(_from), to = OnPhoto(args.GetCurrentPoint(_hand).Position);
        List<MarkupPoint>? line = _line;
        bool box = _box is not null;
        MarkupRect fromCrop = _fromCrop;
        Pointer pointer = _pointer;
        Forget();
        _hand.ReleasePointerCapture(pointer);
        args.Handled = true;
        if (line is not null)
        {
            Edit(_edits.Drawn(new MarkupStroke(line, Ink.R, Ink.G, Ink.B, Ink.A, Thick)));
        }
        else if (box)
        {
            MarkupRect place = Between(from, to);
            Rect whole = Whole;
            // A click hides nothing.
            if (place.W * whole.Width > 6 && place.H * whole.Height > 6)
            {
                Edit(_edits.Hidden(place));
            }
            else
            {
                DrawDone();
            }
        }
        else if (_tool == PhotoTool.Crop && fromCrop != _edits.Crop)
        {
            Edit(_edits);
        }
    }

    /// <summary>The hand was taken off it by something else (another window
    /// came to the front): what was being drawn is left.</summary>
    private void Dropped()
    {
        if (_pointer is null)
        {
            return;
        }
        FollowHand();
        bool crop = _tool == PhotoTool.Crop && _fromCrop != _edits.Crop;
        Forget();
        if (crop)
        {
            Edit(_edits);
        }
        else
        {
            DrawDone();
        }
    }

    private void Forget()
    {
        CompositionTarget.Rendering -= CropFrame;
        _cropTo = null;
        _pointer = null;
        _line = null;
        _drawing = null;
        _box = null;
        _side = CropSide.None;
    }
}
