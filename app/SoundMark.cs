using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// The mark on a sticker that has a sound: a speaker on a small dark disc,
/// read over any picture; three thin bars moving in its place while it
/// plays, and round the disc's edge how far the sound has got. Everything
/// straight in it lies on whole pixels, and the bars grow by being uncovered,
/// not stretched: at this size anything between two pixels is a blur.
/// </summary>
internal sealed class SoundMark
{
    /// <summary>A bar's width, and as much between two of them.</summary>
    private const int Bar = 2;
    /// <summary>How long each bar takes to go up or down (milliseconds), each
    /// in a time of its own: they are never quite in step.</summary>
    private static readonly int[] Times = [440, 360, 400];
    /// <summary>What is cut off each end of a bar that stands still.</summary>
    private static readonly double[] Still = [0.33, 0, 0.2];
    /// <summary>What is cut off a moving bar's ends at its shortest.</summary>
    private const float Short = 0.36f;
    /// <summary>The line round the disc that says how far the sound is.</summary>
    private const float Line = 1.5f;

    /// <summary>A sound's length that can be one: what plays it says one
    /// past any when it doesn't know. And the least of it worth a line
    /// (Windows takes no animation shorter than a millisecond).</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromHours(1), Least = TimeSpan.FromMilliseconds(20);

    // Dark whatever the theme: what it lies on is the sticker.
    private static readonly SolidColorBrush Ground = new(Windows.UI.Color.FromArgb(0xD1, 0x1C, 0x1A, 0x19));
    private static readonly SolidColorBrush Edge = new(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush Halo = new(Windows.UI.Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush Ink = new(Microsoft.UI.Colors.White);

    private readonly int _size;
    /// <summary>The bars' height.</summary>
    private readonly int _tall;
    private readonly Canvas _speaker;
    private readonly Canvas _bars;
    private readonly Ellipse _halo;
    /// <summary>What the line of the sound's progress is drawn in.</summary>
    private readonly Border _round = new() { Opacity = 0 };
    private RectangleClip[]? _cuts;
    private CompositionPathGeometry? _arc;
    private bool _playing;

    public Grid View { get; }

    /// <param name="size">The disc's, in whole even pixels: 20 on the
    /// panel's small stickers, 26 or 28 on large ones.</param>
    public SoundMark(int size)
    {
        _size = size;
        bool large = size >= 26;
        _tall = large ? 12 : 10;
        // Each drawn for its size: the speaker's straight sides fall on whole
        // pixels, and the small one has one wave, as two would run together.
        _speaker = large
            ? Speaker(18, 1.2, 1.2, "M3.6,6.6 V11.4 H5.4 L8.4,14.4 V3.6 L5.4,6.6 Z", "M11.4,7 Q12.8,9 11.4,11 M13.6,5.2 Q16.4,9 13.6,12.8")
            : Speaker(14, 1, 1.4, "M2.5,5.5 V8.5 H3.5 L6.5,11.5 V2.5 L3.5,5.5 Z", "M9.3,4.2 Q11.7,7 9.3,9.8");
        _bars = new Canvas { Width = Bar * 5, Height = _tall, Opacity = 0 };
        for (int bar = 0; bar < Times.Length; bar++)
        {
            var one = new Border { Width = Bar, Height = _tall, Background = Ink };
            Canvas.SetLeft(one, bar * Bar * 2);
            _bars.Children.Add(one);
        }
        // Set going before they were laid out, or the screen's scale changed:
        // their openings are cut to the size they have.
        _bars.SizeChanged += (_, _) =>
        {
            if (_playing)
            {
                MoveBars();
            }
        };
        _halo = new Ellipse
        {
            Margin = new Thickness(-2),
            Stroke = Halo,
            StrokeThickness = 2,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) },
        };
        View = new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
            Children =
            {
                _halo,
                new Ellipse { Fill = Ground, Stroke = Edge, StrokeThickness = 1 },
                _round,
                _speaker,
                _bars,
            },
        };
    }

    private static Canvas Speaker(double side, double outline, double line, string body, string waves)
    {
        Path Drawn(string shape, double thickness, bool filled) => new()
        {
            Data = ShapeOf(shape),
            Fill = filled ? Ink : null,
            Stroke = Ink,
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        return new Canvas { Width = side, Height = side, Children = { Drawn(body, outline, filled: true), Drawn(waves, line, filled: false) } };
    }

    /// <summary>What it is pressed by (larger than the disc): a paler edge
    /// under the pointer, a little smaller while pressed.</summary>
    public void PressedBy(UIElement part)
    {
        bool down = false;
        void Press()
        {
            down = true;
            Motion.Scale(View, 0.94, still: false);
        }
        void Lift()
        {
            if (down)
            {
                down = false;
                Motion.Scale(View, 1, still: false);
            }
        }
        part.PointerEntered += (_, _) => _halo.Opacity = 1;
        part.PointerExited += (_, _) =>
        {
            _halo.Opacity = 0;
            Lift();
        };
        // A button takes its presses for itself.
        part.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Press()), true);
        part.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Lift()), true);
        part.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Lift()), true);
    }

    /// <summary>As its sticker's sound is: at rest, on its way, or so far
    /// through. Again and again as it likes: what shows already goes on.</summary>
    public void Show(MessageItem message)
    {
        Play(message.SoundPlaying);
        Follow(message.SoundRun);
    }

    /// <summary>Out of sight, or on no sticker: nothing in it moves.</summary>
    public void Rest()
    {
        Play(false);
        Follow(null);
    }

    /// <summary>Another sticker's from here on: nothing left of the last one's pointer.</summary>
    public void Reset()
    {
        _halo.Opacity = 0;
        Motion.Scale(View, 1, still: true);
    }

    /// <summary>The bars, moving, in the speaker's place; or the speaker.
    /// With Windows' animations off the bars stand still.</summary>
    public void Play(bool on)
    {
        if (_playing == on)
        {
            return;
        }
        _playing = on;
        _speaker.Opacity = on ? 0 : 1;
        _bars.Opacity = on ? 1 : 0;
        if (!on)
        {
            foreach (RectangleClip cut in _cuts ?? [])
            {
                cut.StopAnimation("Top");
                cut.StopAnimation("Bottom");
            }
            return;
        }
        MoveBars();
    }

    private void MoveBars()
    {
        _cuts ??= Cuts();
        for (int bar = 0; bar < _cuts.Length; bar++)
        {
            RectangleClip cut = _cuts[bar];
            // The bar as it was laid out: at 125% its two pixels are three,
            // and an opening of two and a half would blur its side.
            Vector2 laid = _bars.Children[bar].ActualSize;
            float wide = laid.X > 0 ? laid.X : Bar, tall = laid.Y > 0 ? laid.Y : _tall;
            cut.Right = wide;
            cut.TopLeftRadius = cut.TopRightRadius = cut.BottomRightRadius = cut.BottomLeftRadius = new Vector2(wide / 2);
            if (!Motion.Enabled)
            {
                cut.Top = (float)Math.Round(tall * Still[bar]);
                cut.Bottom = tall - cut.Top;
                continue;
            }
            // The middle one starts tall as the others start short.
            (float from, float to) = bar == 1 ? (0f, tall * Short) : (tall * Short, 0f);
            Swing(cut, "Top", from, to, Times[bar]);
            Swing(cut, "Bottom", tall - from, tall - to, Times[bar]);
        }
    }

    /// <summary>A rounded opening over each bar. It moves by itself, not on
    /// the window's thread.</summary>
    private RectangleClip[] Cuts() => _bars.Children.Select(bar =>
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(bar);
        RectangleClip cut = visual.Compositor.CreateRectangleClip(0, 0, Bar, _tall);
        visual.Clip = cut;
        return cut;
    }).ToArray();

    private static void Swing(RectangleClip cut, string edge, float from, float to, int milliseconds)
    {
        ScalarKeyFrameAnimation swing = cut.Compositor.CreateScalarKeyFrameAnimation();
        swing.InsertKeyFrame(0, from);
        swing.InsertKeyFrame(1, to, cut.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0), new Vector2(0.58f, 1)));
        swing.Duration = TimeSpan.FromMilliseconds(milliseconds);
        swing.Direction = AnimationDirection.Alternate;
        swing.IterationBehavior = AnimationIterationBehavior.Forever;
        cut.StartAnimation(edge, swing);
    }

    /// <summary>The line round the disc, from where the sound is to its end;
    /// none when hardly any is left, or its length isn't known.</summary>
    private void Follow((long Began, TimeSpan Length)? run)
    {
        _arc?.StopAnimation(nameof(CompositionGeometry.TrimEnd));
        (long began, TimeSpan length) = run ?? default;
        TimeSpan left = length > TimeSpan.Zero && length < Longest ? length - Stopwatch.GetElapsedTime(began) : TimeSpan.Zero;
        if (left < Least || !Motion.Enabled)
        {
            _round.Opacity = 0;
            return;
        }
        _arc ??= Arc();
        ScalarKeyFrameAnimation on = _arc.Compositor.CreateScalarKeyFrameAnimation();
        on.InsertKeyFrame(0, (float)(1 - (left / length)));
        on.InsertKeyFrame(1, 1, _arc.Compositor.CreateLinearEasingFunction());
        on.Duration = left;
        _arc.StartAnimation(nameof(CompositionGeometry.TrimEnd), on);
        _round.Opacity = 1;
    }

    /// <summary>A circle just inside the disc's edge, begun at its top and
    /// going round as a clock does, none of it drawn yet.</summary>
    private CompositionPathGeometry Arc()
    {
        Compositor compositor = ElementCompositionPreview.GetElementVisual(_round).Compositor;
        float middle = _size / 2f, radius = middle - (Line / 2);
        using var path = new CanvasPathBuilder(null);
        path.BeginFigure(middle, middle - radius);
        path.AddArc(new Vector2(middle, middle + radius), radius, radius, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        path.AddArc(new Vector2(middle, middle - radius), radius, radius, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        path.EndFigure(CanvasFigureLoop.Open);
        CompositionPathGeometry arc = compositor.CreatePathGeometry(new CompositionPath(CanvasGeometry.CreatePath(path)));
        arc.TrimEnd = 0;
        CompositionSpriteShape line = compositor.CreateSpriteShape(arc);
        line.StrokeBrush = compositor.CreateColorBrush(Microsoft.UI.Colors.White);
        line.StrokeThickness = Line;
        ShapeVisual shown = compositor.CreateShapeVisual();
        shown.Size = new Vector2(_size);
        shown.Shapes.Add(line);
        ElementCompositionPreview.SetElementChildVisual(_round, shown);
        return arc;
    }
}
