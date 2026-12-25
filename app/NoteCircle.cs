using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// A round video message's circle. At rest it is only the picture, with its
/// play button on the edge rather than on a face. Played, it grows, the
/// picture steps back a little and a ring runs round it for how far it is,
/// which can be taken hold of anywhere and dragged. Attached to an empty
/// grid in the message's row, which it fills; the player is the window's
/// (MainWindow.Notes.cs).
/// </summary>
public sealed partial class NoteCircle : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(NoteCircle), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty CircleProperty = DependencyProperty.RegisterAttached(
        "Circle", typeof(object), typeof(NoteCircle), new PropertyMetadata(null));

    /// <summary>Played or paused with the keyboard (a click is the row's).</summary>
    public static event Action<MessageItem, FrameworkElement>? Pressed;

    /// <summary>The ring dragged: the message, where (0 to 1), and whether
    /// it was let go.</summary>
    public static event Action<MessageItem, double, bool>? Scrubbed;

    /// <summary>So many seconds on, or back, with the arrow keys.</summary>
    public static event Action<MessageItem, double>? Stepped;

    /// <summary>What shows the playing video, put over the still picture;
    /// false when this isn't a circle.</summary>
    internal static bool Screen(FrameworkElement at, FrameworkElement view)
    {
        if (at.GetValue(CircleProperty) is not Circle circle)
        {
            return false;
        }
        circle.Screen(view);
        return true;
    }

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Grid host)
        {
            return;
        }
        if (host.GetValue(CircleProperty) is not Circle circle)
        {
            circle = new Circle(host);
            host.SetValue(CircleProperty, circle);
        }
        circle.Set(args.NewValue as MessageItem);
    }

    private sealed class Circle
    {
        // The circle at rest and playing; the ring runs on the edge of the
        // second, the picture just inside it.
        private const double Rest = MessageItem.RoundSide, Open = 296;
        private const double Line = 4, Middle = Open / 2, Radius = Middle - (Line / 2);
        private const double SteppedBack = 0.955;
        // How far round to take hold of the ring, and what it is held by.
        private const double Reach = 22, Knob = 16.5, KnobEdge = 2.5;
        // The button, and the paper's colour round it, which cuts it out of
        // the picture; it stands where the edge is halfway to the corner.
        private const double Button = 46, Cut = 3.5, Plate = Button + (2 * Cut);
        private const double Corner = 0.1464;
        private const double Hidden = 0.7, Down = 0.92;
        // The bubble under it, once there is something written in it.
        private const double Written = 272;
        private const int Growing = 320, Coming = 180, Showing = 120;
        /// <summary>One press of an arrow key, in seconds.</summary>
        private const double Step = 2;
        /// <summary>How much of the ring goes round while the video comes.</summary>
        private const double Coil = 0.22;

        private readonly Grid _host;
        private readonly Grid _inside;
        private readonly Border _picture;
        private readonly ScaleTransform _pictureSize = new();
        private readonly Image _still;
        private readonly Grid _spot;
        private readonly Border _plate;
        private readonly Grid _button;
        private readonly Border _disc;
        private readonly FrameworkElement _play, _pause;

        // Made the first time it is played.
        private Viewbox? _ring;
        private Grid? _dial;
        private Path? _arc;
        private ArcSegment? _sweep;
        private Ellipse? _knob, _grip;
        private readonly TranslateTransform _knobAt = new();
        private readonly RotateTransform _turn = new() { CenterX = Middle, CenterY = Middle };
        private Storyboard? _turning;

        private MessageItem? _message;
        private Border? _bubble;
        private bool _following;
        private bool _hover, _focused, _down, _held;
        private bool _shown = true, _going;
        private double _at;

        public Circle(Grid host)
        {
            _host = host;
            _still = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                // WhatsApp's own previews have a thin edge.
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 1.06, ScaleY = 1.06 },
            };
            AutomationProperties.SetName(_still, Strings.T("Video message"));
            _inside = new Grid();
            _inside.Children.Add(_still);
            _inside.Children.Add(new Ellipse
            {
                Stroke = new SolidColorBrush(ColorHelper.FromArgb(0x1F, 0, 0, 0)),
                StrokeThickness = 1,
                IsHitTestVisible = false,
            });
            _picture = new Border
            {
                Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(Middle),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _pictureSize,
                Child = _inside,
            };

            Brush? ink = Theme.Brush("TextOnAccentFillColorPrimaryBrush");
            _play = FluentIcons.Make(FluentIcons.Play, 22, ink);
            // A triangle's middle is not its box's.
            _play.Margin = new Thickness(2, 0, 0, 0);
            _pause = FluentIcons.Make(FluentIcons.Pause, 22, ink);
            _pause.Visibility = Visibility.Collapsed;
            var signs = new Grid();
            signs.Children.Add(_play);
            signs.Children.Add(_pause);
            _disc = new Border
            {
                Width = Button,
                Height = Button,
                CornerRadius = new CornerRadius(Button / 2),
                Background = ChatAccent.Fill,
                Child = signs,
            };
            _plate = new Border
            {
                Width = Plate,
                Height = Plate,
                CornerRadius = new CornerRadius(Plate / 2),
                Background = ChatPaper.Fill,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(),
                Child = _disc,
            };
            // Its middle on the corner of the grid's first cell, so it stays
            // on the edge as the circle grows.
            _button = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -Plate / 2, -Plate / 2),
            };
            _button.Children.Add(_plate);
            _spot = new Grid();
            _spot.ColumnDefinitions.Add(new ColumnDefinition());
            _spot.ColumnDefinitions.Add(new ColumnDefinition());
            _spot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - Corner, GridUnitType.Star) });
            _spot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Corner, GridUnitType.Star) });
            _spot.Children.Add(_button);

            host.Children.Add(_picture);
            host.Children.Add(_spot);

            // Reached with Tab, not taken by a click: that leaves the
            // keyboard with whoever is writing.
            host.IsTabStop = true;
            host.UseSystemFocusVisuals = true;
            host.AllowFocusOnInteraction = false;
            host.GotFocus += (_, _) => Focus(host.FocusState == FocusState.Keyboard);
            host.LostFocus += (_, _) => Focus(false);
            host.KeyDown += Key;
            // The key's letter too: a space would go to the message box.
            host.CharacterReceived += (_, args) => args.Handled |= args.Character is ' ' or '\r';

            host.PointerEntered += (_, _) => Hover(true);
            host.PointerExited += (_, _) => Hover(false);
            host.PointerPressed += (_, args) =>
                Press(args.GetCurrentPoint(host).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed);
            host.PointerReleased += (_, _) => Press(false);
            host.PointerCanceled += (_, _) => Press(false);
            host.PointerCaptureLost += (_, _) => Press(false);

            // Only while on screen, as the row's other layers (RowLayer).
            host.Loaded += (_, _) => Follow();
            host.Unloaded += (_, _) =>
            {
                if (!host.IsLoaded)
                {
                    LetGo();
                }
            };
        }

        public void Set(MessageItem? message)
        {
            LetGo();
            _message = message;
            Follow();
        }

        public void Screen(FrameworkElement view)
        {
            // Over the picture, under its edge.
            _inside.Children.Insert(1, view);
        }

        private void Follow()
        {
            if (_following || _message is not MessageItem message)
            {
                return;
            }
            _following = true;
            message.PropertyChanged += Changed;
            // Ours has it on the left, as its bubble hangs on the right.
            double side = message.FromMe ? Corner : 1 - Corner;
            _spot.ColumnDefinitions[0].Width = new GridLength(side, GridUnitType.Star);
            _spot.ColumnDefinitions[1].Width = new GridLength(1 - side, GridUnitType.Star);
            _still.Source = message.Picture;
            Size(still: true);
            Ring(still: true);
            Turn();
            Face(still: true);
        }

        private void LetGo()
        {
            if (!_following || _message is not MessageItem message)
            {
                return;
            }
            _following = false;
            message.PropertyChanged -= Changed;
            Drop();
            StopTurning();
            _hover = _focused = _down = false;
        }

        private void Changed(object? sender, PropertyChangedEventArgs change)
        {
            switch (change.PropertyName)
            {
                case nameof(MessageItem.VoiceProgress):
                    Along();
                    break;
                case nameof(MessageItem.NoteOpen):
                    Size(still: false);
                    Ring(still: false);
                    Turn();
                    Face(still: false);
                    break;
                case nameof(MessageItem.NoteWaiting):
                    Turn();
                    Face(still: false);
                    break;
                case nameof(MessageItem.VoicePlaying) or nameof(MessageItem.Unavailable):
                    Face(still: false);
                    break;
                case nameof(MessageItem.Picture):
                    _still.Source = _message?.Picture;
                    break;
                case nameof(MessageItem.VoiceTranscriptVisibility):
                    Widen();
                    break;
            }
        }

        // --- how large it is ------------------------------------------------

        /// <summary>The circle to its size, the picture in it, and the bubble
        /// under it.</summary>
        private void Size(bool still)
        {
            bool open = _message!.NoteOpen;
            double side = open ? Open : Rest;
            double back = open ? SteppedBack : 1;
            Border? bubble = Bubble();
            (double was, double wasBack, double wasWide) = (_host.ActualWidth, _pictureSize.ScaleX, bubble?.ActualWidth ?? 0);
            Motion.Cancel(_host);
            _host.Width = _host.Height = side;
            _pictureSize.ScaleX = _pictureSize.ScaleY = back;
            Widen();
            if (still || was <= 0 || !Motion.Enabled)
            {
                return;
            }
            var board = new Storyboard();
            foreach (string way in new[] { "Width", "Height" })
            {
                board.Children.Add(Motion.Tween(_host, way, was, side, Growing, Motion.DecelerateMax, layout: true));
            }
            foreach (string way in new[] { "ScaleX", "ScaleY" })
            {
                board.Children.Add(Motion.Tween(_pictureSize, way, wasBack, back, Growing, Motion.DecelerateMax));
            }
            if (bubble is { Width: > 0 } && wasWide > 0)
            {
                board.Children.Add(Motion.Tween(bubble, "Width", wasWide, bubble.Width, Growing, Motion.DecelerateMax, layout: true));
            }
            Motion.Play(_host, board);
        }

        /// <summary>The bubble as wide as its line, or, with words in it, about
        /// as wide as the circle.</summary>
        private void Widen()
        {
            if (Bubble() is Border bubble && _message is MessageItem message)
            {
                bubble.Width = message.VoiceTranscriptVisibility != Visibility.Visible ? double.NaN
                    : message.NoteOpen ? Open : Written;
            }
        }

        /// <summary>The bubble under the circle: what comes after it in the row.</summary>
        private Border? Bubble()
        {
            if (_bubble is null && _host.Parent is Panel column)
            {
                int at = column.Children.IndexOf(_host) + 1;
                _bubble = at > 0 && at < column.Children.Count ? column.Children[at] as Border : null;
            }
            return _bubble;
        }

        // --- the ring ---------------------------------------------------------

        private void Ring(bool still)
        {
            bool open = _message!.NoteOpen;
            if (!open && _ring is null)
            {
                return;
            }
            Viewbox ring = _ring ?? MakeRing();
            if (open)
            {
                ring.Visibility = Visibility.Visible;
                Along();
                Fade(ring, 1, Coming, still);
            }
            else
            {
                Drop();
                Fade(ring, 0, Coming, still, () => ring.Visibility = Visibility.Collapsed);
            }
        }

        private Viewbox MakeRing()
        {
            _sweep = new ArcSegment { Size = new Size(Radius, Radius), SweepDirection = SweepDirection.Clockwise };
            var figure = new PathFigure { StartPoint = new Point(Middle, Line / 2), IsClosed = false, IsFilled = false };
            figure.Segments.Add(_sweep);
            var round = new PathGeometry();
            round.Figures.Add(figure);
            _arc = new Path
            {
                Width = Open,
                Height = Open,
                Data = round,
                Stroke = ChatAccent.Fill,
                StrokeThickness = Line,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = _turn,
                IsHitTestVisible = false,
            };
            _knob = new Ellipse
            {
                Width = Knob,
                Height = Knob,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Fill = ChatAccent.Fill,
                Stroke = ChatPaper.Fill,
                StrokeThickness = KnobEdge,
                RenderTransform = _knobAt,
                Opacity = 0,
                IsHitTestVisible = false,
            };
            // Wider than the line, and a little past the circle: easy to
            // get hold of. A click on it is the ring's, not the picture's.
            _grip = new Ellipse
            {
                Margin = new Thickness((Line - Reach) / 2),
                Stroke = new SolidColorBrush(Colors.Transparent),
                StrokeThickness = Reach,
                Tag = "voiceseek",
                // Under a finger too: the list doesn't scroll from here.
                ManipulationMode = ManipulationModes.None,
            };
            _grip.PointerPressed += Take;
            _grip.PointerMoved += Pull;
            _grip.PointerReleased += (_, args) =>
            {
                Drop();
                _grip.ReleasePointerCapture(args.Pointer);
            };
            _grip.PointerCaptureLost += (_, _) => Drop();
            _dial = new Grid { Width = Open, Height = Open };
            _dial.Children.Add(new Ellipse
            {
                Stroke = ChatAccent.Fill,
                StrokeThickness = Line,
                Opacity = 0.24,
                IsHitTestVisible = false,
            });
            _dial.Children.Add(_arc);
            _dial.Children.Add(_knob);
            _dial.Children.Add(_grip);
            _ring = new Viewbox { Child = _dial, Opacity = 0, Visibility = Visibility.Collapsed };
            // Over the picture, under the button.
            _host.Children.Insert(1, _ring);
            return _ring;
        }

        /// <summary>How far round the ring is.</summary>
        private void Along()
        {
            // Closed, it fades with what it had.
            if (_ring is null || _message is not { NoteOpen: true } message)
            {
                return;
            }
            _at = Math.Clamp(message.VoiceProgress / 100, 0, 1);
            if (message.NoteWaiting)
            {
                Draw(Coil);
                return;
            }
            Point tip = Draw(_at);
            _knobAt.X = tip.X - (Knob / 2);
            _knobAt.Y = tip.Y - (Knob / 2);
        }

        private Point Draw(double part)
        {
            // An arc that comes back to where it began is none at all.
            double angle = Math.Min(part, 0.9999) * 2 * Math.PI;
            var tip = new Point(Middle + (Radius * Math.Sin(angle)), Middle - (Radius * Math.Cos(angle)));
            _arc!.Visibility = part > 0.0005 ? Visibility.Visible : Visibility.Collapsed;
            _sweep!.IsLargeArc = part > 0.5;
            _sweep.Point = tip;
            return tip;
        }

        /// <summary>A piece of the ring going round while the video is on its
        /// way; still where Windows shows no animations.</summary>
        private void Turn()
        {
            StopTurning();
            Along();
            if (_ring is null || _message is not { NoteOpen: true, NoteWaiting: true } || !Motion.Enabled)
            {
                return;
            }
            var round = new DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromMilliseconds(1100),
                RepeatBehavior = RepeatBehavior.Forever,
            };
            Storyboard.SetTarget(round, _turn);
            Storyboard.SetTargetProperty(round, "Angle");
            _turning = new Storyboard();
            _turning.Children.Add(round);
            _turning.Begin();
        }

        private void StopTurning()
        {
            _turning?.Stop();
            _turning = null;
        }

        // --- the ring by hand -------------------------------------------------

        private void Take(object sender, PointerRoutedEventArgs args)
        {
            if (_message is not { NoteOpen: true, NoteWaiting: false } message
                || args.GetCurrentPoint(_dial).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            {
                return;
            }
            args.Handled = true;
            double to = Where(args);
            _held = _grip!.CapturePointer(args.Pointer);
            _at = to;
            Scrubbed?.Invoke(message, to, !_held);
            Face(still: false);
        }

        private void Pull(object sender, PointerRoutedEventArgs args)
        {
            if (!_held || _message is not MessageItem message)
            {
                return;
            }
            double to = Where(args);
            // Past the top it stops there: the end isn't beside the start.
            if (Math.Abs(to - _at) > 0.5)
            {
                to = _at > 0.5 ? 1 : 0;
            }
            _at = to;
            Scrubbed?.Invoke(message, to, false);
        }

        private void Drop()
        {
            if (!_held)
            {
                return;
            }
            _held = false;
            if (_message is MessageItem message)
            {
                Scrubbed?.Invoke(message, _at, true);
                if (_following)
                {
                    Face(still: false);
                }
            }
        }

        /// <summary>Where the pointer is round the circle, from the top, 0 to 1.</summary>
        private double Where(PointerRoutedEventArgs args)
        {
            Point at = args.GetCurrentPoint(_dial).Position;
            double turns = Math.Atan2(at.X - Middle, Middle - at.Y) / (2 * Math.PI);
            return turns < 0 ? turns + 1 : turns;
        }

        private void Key(object sender, KeyRoutedEventArgs args)
        {
            if (_message is not MessageItem message)
            {
                return;
            }
            switch (args.Key)
            {
                case VirtualKey.Space or VirtualKey.Enter:
                    args.Handled = true;
                    // Held down, it would play and pause over and over.
                    if (!args.KeyStatus.WasKeyDown)
                    {
                        Pressed?.Invoke(message, _host);
                    }
                    break;
                case VirtualKey.Left or VirtualKey.Right when message is { NoteOpen: true, NoteWaiting: false }:
                    args.Handled = true;
                    Stepped?.Invoke(message, args.Key == VirtualKey.Left ? -Step : Step);
                    break;
            }
        }

        // --- the button and the knob ------------------------------------------

        private void Hover(bool on)
        {
            _hover = on;
            _down &= on;
            Refresh();
        }

        private void Focus(bool on)
        {
            _focused = on;
            Refresh();
        }

        private void Press(bool on)
        {
            if (_down != on)
            {
                _down = on;
                Refresh();
            }
        }

        private void Refresh()
        {
            if (_following)
            {
                Face(still: false);
            }
        }

        /// <summary>The play button: there at rest; playing, only with the
        /// pointer over the circle or the keyboard on it, to pause; out of the
        /// way while the ring is dragged. And the ring's knob.</summary>
        private void Face(bool still)
        {
            MessageItem message = _message!;
            bool going = message.VoicePlaying || message.NoteWaiting;
            bool near = _hover || _focused;
            bool shown = !_held && !message.UnavailableForGood && (!going || near);
            // Going, it goes with the sign it had.
            if (shown && going != _going)
            {
                _going = going;
                _play.Visibility = going ? Visibility.Collapsed : Visibility.Visible;
                _pause.Visibility = going ? Visibility.Visible : Visibility.Collapsed;
                if (!still && _shown)
                {
                    Motion.PopIn(going ? _pause : _play);
                }
            }
            _disc.Background = _down ? ChatAccent.FillPressed : _hover ? ChatAccent.FillHover : ChatAccent.Fill;
            if (shown != _shown || still)
            {
                _shown = shown;
                _button.IsHitTestVisible = shown;
                Fade(_button, shown ? 1 : 0, Coming, still);
            }
            double size = !shown ? Hidden : _down ? Down : 1;
            if (still || ((ScaleTransform)_plate.RenderTransform).ScaleX != size)
            {
                Motion.Scale(_plate, size, size, still, Motion.Gentle);
            }
            if (_knob is not null)
            {
                double knob = message is { NoteOpen: true, NoteWaiting: false } && (near || _held) ? 1 : 0;
                if (still || _knob.Opacity != knob)
                {
                    Fade(_knob, knob, Showing, still);
                }
            }
        }

        private static void Fade(FrameworkElement element, double to, int milliseconds, bool still, Action? done = null)
        {
            if (still || !Motion.Enabled)
            {
                Motion.Cancel(element);
                element.Opacity = to;
                done?.Invoke();
                return;
            }
            Motion.Fade(element, to, milliseconds, Motion.EasyEase, done);
        }
    }
}
