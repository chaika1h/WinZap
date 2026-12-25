using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A voice message's WinUI 3 waveform: dual-layer clipped capsule bars so the
/// played fill tracks the exact center of the slider thumb pixel-for-pixel. The
/// thumb is WinUI's Slider's: a solid disc with a dot in it that grows under
/// the pointer and shrinks when pressed.
/// </summary>
public sealed partial class Waveform : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(Waveform), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty HandlerProperty = DependencyProperty.RegisterAttached(
        "Handler", typeof(object), typeof(Waveform), new PropertyMetadata(null));

    private static readonly DependencyProperty ThumbScaleProperty = DependencyProperty.RegisterAttached(
        "ThumbScale", typeof(ScaleTransform), typeof(Waveform), new PropertyMetadata(null));

    private const int Bars = 49;
    // Four pixels from bar to bar: whole pixels at every scale Windows offers
    // (125% makes five), so all bars are as wide and as far apart.
    internal const double BarWidth = 2;
    internal const double Gap = 2;
    private const double BarMinHeight = 4;
    private const double BarMaxExtra = 20;
    internal const double WaveformHeight = 28;
    private const double Knob = 14;
    private const double KnobDot = 6;
    private const double DotHover = 1.2;
    private const double DotPressed = 0.75;
    private const double PadX = (Knob - BarWidth) / 2;

    /// <summary>The waveform's bar span width.</summary>
    public const double TotalWidth = Bars * BarWidth + (Bars - 1) * Gap;

    private static readonly SolidColorBrush FallbackThumbBrush = new(Colors.White);

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel panel)
        {
            return;
        }
        if (args.OldValue is MessageItem old && panel.GetValue(HandlerProperty) is PropertyChangedEventHandler previous)
        {
            old.PropertyChanged -= previous;
        }
        panel.Children.Clear();
        panel.ClearValue(ThumbScaleProperty);
        if (args.NewValue is not MessageItem message || !message.IsVoice)
        {
            return;
        }

        double[] levels = Levels(message).ToArray();
        var unplayedRow = MakeBarRow(levels, opacity: 0.34);
        var playedRow = MakeBarRow(levels, opacity: 0.96);

        // Clip the played layer at the exact playhead X so bars fill smoothly
        // right up to the thumb's center and never light up ahead of it.
        var playedClip = new RectangleGeometry { Rect = new Rect(0, 0, 0, WaveformHeight) };
        var playedHost = new Grid
        {
            Width = TotalWidth,
            Height = WaveformHeight,
            Margin = new Thickness(PadX, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Clip = playedClip,
            IsHitTestVisible = false,
        };
        playedHost.Children.Add(playedRow);

        var unplayedHost = new Grid
        {
            Width = TotalWidth,
            Height = WaveformHeight,
            Margin = new Thickness(PadX, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        unplayedHost.Children.Add(unplayedRow);

        var knobScale = new ScaleTransform { CenterX = KnobDot / 2, CenterY = KnobDot / 2, ScaleX = 1, ScaleY = 1 };
        var knobDisc = new Ellipse { Width = Knob, Height = Knob, StrokeThickness = 1 };
        var knobDot = new Ellipse
        {
            Width = KnobDot,
            Height = KnobDot,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = knobScale,
        };
        var knobTransform = new TranslateTransform();
        var knobHost = new Grid
        {
            Width = Knob,
            Height = Knob,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = knobTransform,
            IsHitTestVisible = false,
        };
        knobHost.Children.Add(knobDisc);
        knobHost.Children.Add(knobDot);

        panel.Width = TotalWidth + PadX * 2;
        panel.Children.Add(unplayedHost);
        panel.Children.Add(playedHost);
        panel.Children.Add(knobHost);
        panel.SetValue(ThumbScaleProperty, knobScale);

        // On ours all is in the bubble's text colour, the dot cut out of the
        // disc; on others' the played bars and the dot say whether we heard it.
        void ColourPlayed()
        {
            Brush played = PlayedBrush(message);
            ApplyInk(playedRow, played);
            knobDisc.Fill = message.FromMe ? played : Resource("ControlSolidFillColorDefaultBrush") ?? FallbackThumbBrush;
            knobDisc.Stroke = message.FromMe ? null : Resource("ControlStrokeColorDefaultBrush");
            knobDot.Fill = message.FromMe ? MessageItem.OwnBubbleBrush : played;
        }

        Brush? lastInk = null;
        void Update(bool retheme)
        {
            Brush? ink = message.FromMe ? MessageItem.OwnBubbleTextBrush : Resource("TextFillColorPrimaryBrush");
            if (retheme || !ReferenceEquals(ink, lastInk))
            {
                lastInk = ink;
                ApplyInk(unplayedRow, ink);
                ColourPlayed();
            }
            double fraction = Math.Clamp(message.VoiceProgress / 100.0, 0, 1);
            // Playhead travels from the center of bar 0 to the center of the last bar.
            double span = TotalWidth - BarWidth;
            double localX = BarWidth / 2 + fraction * span;
            // At 0% (not yet started), clip width is 0 so bar 0 stays unplayed until playback begins.
            double clipWidth = fraction <= 0.0001 ? 0 : localX;
            playedClip.Rect = new Rect(0, 0, clipWidth, WaveformHeight);
            knobTransform.X = fraction * span;
        }

        Update(retheme: true);
        PropertyChangedEventHandler handler = (_, change) =>
        {
            if (change.PropertyName == nameof(MessageItem.VoiceProgress))
            {
                Update(retheme: false);
            }
            else if (change.PropertyName is nameof(MessageItem.BubbleTextBrush) or nameof(MessageItem.VoiceControlTextBrush))
            {
                Update(retheme: true);
            }
            else if (change.PropertyName == nameof(MessageItem.Heard))
            {
                ColourPlayed();
            }
        };
        message.PropertyChanged += handler;
        panel.SetValue(HandlerProperty, handler);
        WireScrubbing(panel);
    }

    private static StackPanel MakeBarRow(double[] levels, double opacity)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Gap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = opacity,
        };
        foreach (double level in levels)
        {
            row.Children.Add(Bar(level));
        }
        return row;
    }

    /// <summary>One bar, of a loudness from 0 to 1.</summary>
    internal static Rectangle Bar(double level) => new()
    {
        Width = BarWidth,
        Height = BarHeight(level),
        RadiusX = BarWidth / 2,
        RadiusY = BarWidth / 2,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>An even height, so a bar reaches as far up as down.</summary>
    internal static double BarHeight(double level) =>
        2 * Math.Round((BarMinHeight + Math.Clamp(level, 0, 1) * BarMaxExtra) / 2);

    private static void ApplyInk(StackPanel row, Brush? ink)
    {
        foreach (UIElement child in row.Children)
        {
            if (child is Rectangle bar)
            {
                bar.Fill = ink;
            }
        }
    }

    /// <summary>The played bars and the dot: on someone's voice message, green
    /// (the accent) until we listen to it, then WhatsApp's blue.</summary>
    private static Brush PlayedBrush(MessageItem message) => message.FromMe
        ? (MessageItem.OwnBubbleTextBrush ?? FallbackThumbBrush)
        : message.Heard
            ? MessageItem.ReadBrush
            : (Resource("AccentFillColorDefaultBrush") ?? FallbackThumbBrush);

    private static void AnimateThumb(Panel panel, double target)
    {
        if (panel.GetValue(ThumbScaleProperty) is not ScaleTransform scale)
        {
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(120);
        var sx = new DoubleAnimation { To = target, Duration = duration, EasingFunction = ease };
        var sy = new DoubleAnimation { To = target, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(sx, scale);
        Storyboard.SetTargetProperty(sx, "ScaleX");
        Storyboard.SetTarget(sy, scale);
        Storyboard.SetTargetProperty(sy, "ScaleY");
        var board = new Storyboard();
        board.Children.Add(sx);
        board.Children.Add(sy);
        board.Begin();
    }

    /// <summary>The dot moved by hand: the message, where (0 to 1), and
    /// whether the button was let go.</summary>
    public static event Action<MessageItem, double, bool>? Scrubbed;

    private static readonly DependencyProperty WiredProperty = DependencyProperty.RegisterAttached(
        "Wired", typeof(bool), typeof(Waveform), new PropertyMetadata(false));

    /// <summary>Press, drag and let go along the waveform, playing or not.
    /// Wired once per panel (a recycled row keeps its handlers, and they read
    /// the message it shows now).</summary>
    private static void WireScrubbing(Panel panel)
    {
        if ((bool)panel.GetValue(WiredProperty))
        {
            return;
        }
        panel.SetValue(WiredProperty, true);
        bool down = false;
        bool hovering = false;
        // What is dragged, and how far: a drag can end without a word on where
        // (Alt+Tab), or with another message in this row.
        MessageItem? dragged = null;
        double at = 0;

        double Fraction(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
        {
            double x = args.GetCurrentPoint(panel).Position.X;
            double span = TotalWidth - BarWidth;
            return span > 0 ? Math.Clamp((x - Knob / 2) / span, 0, 1) : 0;
        }

        panel.PointerEntered += (_, _) =>
        {
            hovering = true;
            if (!down)
            {
                AnimateThumb(panel, DotHover);
            }
        };
        panel.PointerExited += (_, _) =>
        {
            hovering = false;
            if (!down)
            {
                AnimateThumb(panel, 1.0);
            }
        };
        panel.PointerPressed += (_, args) =>
        {
            if (GetMessage(panel) is not MessageItem message)
            {
                return;
            }
            down = panel.CapturePointer(args.Pointer);
            dragged = message;
            at = Fraction(args);
            AnimateThumb(panel, down ? DotPressed : DotHover);
            Scrubbed?.Invoke(message, at, !down);
            args.Handled = true;
        };
        panel.PointerMoved += (_, args) =>
        {
            if (down && dragged is not null && ReferenceEquals(GetMessage(panel), dragged))
            {
                at = Fraction(args);
                Scrubbed?.Invoke(dragged, at, false);
            }
        };
        void LetGo()
        {
            if (!down)
            {
                return;
            }
            down = false;
            AnimateThumb(panel, hovering ? DotHover : 1.0);
            if (dragged is MessageItem message)
            {
                dragged = null;
                Scrubbed?.Invoke(message, at, true);
            }
        }
        panel.PointerReleased += (_, args) =>
        {
            if (down)
            {
                at = Fraction(args);
                LetGo();
                panel.ReleasePointerCapture(args.Pointer);
            }
        };
        panel.PointerCaptureLost += (_, _) => LetGo();
    }

    /// <summary>The message's own loudness (0 to 1), 49 bars from its 64
    /// values; a quiet, even pattern when it came without one.</summary>
    private static IEnumerable<double> Levels(MessageItem message)
    {
        byte[] wave = message.Waveform;
        if (wave.Length == 0)
        {
            int seed = message.Id.GetHashCode();
            for (int index = 0; index < Bars; index++)
            {
                seed = unchecked(seed * 1103515245 + 12345);
                yield return 0.15 + ((seed >> 16) & 0xFF) / 255.0 * 0.35;
            }
            yield break;
        }
        double top = Math.Max(1.0, (double)wave.Max());
        for (int index = 0; index < Bars; index++)
        {
            int from = index * wave.Length / Bars;
            int to = Math.Max(from + 1, (index + 1) * wave.Length / Bars);
            double level = 0;
            for (int at = from; at < to && at < wave.Length; at++)
            {
                level = Math.Max(level, wave[at]);
            }
            yield return level / top;
        }
    }

    private static Brush? Resource(string key) => Theme.Brush(key);
}
