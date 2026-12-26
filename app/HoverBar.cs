using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// The bar beside a message under the pointer: react, reply and its menu,
/// outside the bubble so it covers nothing of it. Set on a canvas over the
/// whole row in each bubble's template (local:HoverBar.Message), empty until
/// the message is <see cref="MessageItem.Hovered"/>: most rows never make
/// one. The smiling face widens it into the quick reactions, where it is;
/// its other buttons are tagged, and the chat's own click handler knows them
/// by that (MainWindow.Sections.cs).
/// </summary>
public sealed partial class HoverBar : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(HoverBar),
        new PropertyMetadata(null, (element, args) =>
        {
            if (element is Canvas canvas)
            {
                Of(canvas).Set(args.NewValue as MessageItem);
            }
        }));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty RowProperty = DependencyProperty.RegisterAttached(
        "Row", typeof(object), typeof(HoverBar), new PropertyMetadata(null));

    private static Row Of(Canvas canvas)
    {
        if (canvas.GetValue(RowProperty) is Row row)
        {
            return row;
        }
        row = new Row(canvas);
        canvas.SetValue(RowProperty, row);
        return row;
    }

    /// <summary>Whether the open chat takes an answer: not one only its
    /// admins write in.</summary>
    internal static Func<MessageItem, bool>? CanReply { get; set; }

    /// <summary>A message's quick reactions in a row, which calls back once
    /// one is picked: the window makes them.</summary>
    internal static Func<MessageItem, Action, FrameworkElement>? Quick { get; set; }

    // --- coming a moment after the pointer ------------------------------------------

    /// <summary>How long the pointer stays on a message before its bar comes:
    /// moved across the chat, it doesn't set one off on every row.</summary>
    private const int After = 90;

    private static Row? _next;
    private static DispatcherQueueTimer? _timer;

    private static void Wait(Row row)
    {
        _next = row;
        if (_timer is null)
        {
            _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(After);
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) =>
            {
                Row? next = _next;
                _next = null;
                next?.Show();
            };
        }
        _timer.Stop();
        _timer.Start();
    }

    private static void Forget(Row row)
    {
        if (ReferenceEquals(_next, row))
        {
            _next = null;
            _timer?.Stop();
        }
    }

    // --- one row's ----------------------------------------------------------------------

    private sealed class Row(Canvas canvas) : RowLayer(canvas)
    {
        /// <summary>A button's size, and the bar's height with its edge.</summary>
        private const double ButtonWidth = 32, ButtonHeight = 30, Tall = 36;
        private const int DoubleClick = 350;
        /// <summary>Between the bubble and the bar.</summary>
        private const double Gap = 8;

        private static readonly (double, double)[] Shadow =
            { (8, 0.004), (6, 0.007), (4, 0.010), (2.5, 0.012), (1, 0.012) };

        private Grid? _bar;
        /// <summary>What is in it, with its ground and edge.</summary>
        private Border? _face;
        private double _wide;

        protected override string Property => nameof(MessageItem.Hovered);

        protected override bool Asked(MessageItem message) => message.Hovered;

        protected override void Come() => Wait(this);

        protected override void Drop()
        {
            Forget(this);
            if (_bar is not null)
            {
                Motion.Cancel(_bar);
                Remove(_bar);
            }
        }

        /// <summary>The bar, sliding out from the bubble's edge.</summary>
        public void Show()
        {
            if (!Following || Message is not { Hovered: true } message || _bar is { IsHitTestVisible: true })
            {
                return;
            }
            Layer.Children.Clear();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            if (message.CanReact)
            {
                Border react = Button("react", "\uE76E", Strings.T("React"));
                react.Tapped += (_, _) => Widen(message);
                buttons.Children.Add(react);
            }
            if (!message.IsRevoked && CanReply?.Invoke(message) != false)
            {
                buttons.Children.Add(Button("reply", "\uE97A", Strings.T("Reply")));
            }
            buttons.Children.Add(Button("menu", "\uE712", Strings.T("Message menu")));
            _wide = (buttons.Children.Count * ButtonWidth) + 6;
            var move = new TranslateTransform();
            // Tagged as a whole too: a click between its buttons is not one on
            // the empty space beside the message (which twice answers it).
            _bar = new Grid { Width = _wide, Height = Tall, Tag = "bar", RenderTransform = move };
            Soften(_bar, Microsoft.UI.Colors.Black, Tall / 2, 2, Theme.Current == ElementTheme.Light ? 1 : 2, Shadow);
            _face = new Border
            {
                Padding = new Thickness(2),
                CornerRadius = new CornerRadius(Tall / 2),
                Background = Theme.Brush("SolidBackgroundFillColorTertiaryBrush"),
                BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = buttons,
            };
            _bar.Children.Add(_face);
            Layer.Children.Add(_bar);
            if (!Place())
            {
                Remove(_bar);
                return;
            }
            if (!Motion.Enabled)
            {
                return;
            }
            var storyboard = new Storyboard();
            storyboard.Children.Add(Motion.Tween(_bar, "Opacity", 0, 1, Motion.Fast, Motion.DecelerateMax));
            storyboard.Children.Add(_over
                ? Motion.Tween(_bar, "(UIElement.RenderTransform).(TranslateTransform.Y)", 4, 0, Motion.Fast, Motion.DecelerateMax)
                : Motion.Tween(_bar, "(UIElement.RenderTransform).(TranslateTransform.X)", message.FromMe ? 4 : -4, 0, Motion.Fast, Motion.DecelerateMax));
            Motion.Play(_bar, storyboard);
        }

        /// <summary>The bar grows into the quick reactions, away from the
        /// bubble; with one picked it is the bar again.</summary>
        private void Widen(MessageItem message)
        {
            if (_bar is not { IsHitTestVisible: true } bar || _face is null || Quick is null)
            {
                return;
            }
            FrameworkElement row = Quick(message, () =>
            {
                if (ReferenceEquals(_bar, bar))
                {
                    Motion.Cancel(bar);
                    Remove(bar);
                    Show();
                }
            });
            row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // All of it from the start, cut by the bar's round ends as it grows.
            row.Width = row.DesiredSize.Width;
            row.HorizontalAlignment = message.FromMe ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            (double narrow, double left, bool over) = (_wide, Canvas.GetLeft(bar), _over);
            // The first of them comes under the pointer: a double click on the
            // face is no thumbs up.
            row.IsHitTestVisible = false;
            Later(DoubleClick, () => row.IsHitTestVisible = true);
            _face.Child = row;
            bar.Width = _wide = row.Width + 6;
            if (!Place() || !Motion.Enabled)
            {
                return;
            }
            var storyboard = new Storyboard();
            storyboard.Children.Add(Motion.Tween(row, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMid));
            if (over == _over)
            {
                storyboard.Children.Add(Motion.Tween(bar, "Width", narrow, _wide, Motion.Normal, Motion.DecelerateMid, layout: true));
                if (Math.Abs(Canvas.GetLeft(bar) - left) > 0.5)
                {
                    storyboard.Children.Add(Motion.Tween(bar, "(Canvas.Left)", left, Canvas.GetLeft(bar), Motion.Normal, Motion.DecelerateMid, layout: true));
                }
            }
            Motion.Play(bar, storyboard);
        }

        protected override void Go()
        {
            Forget(this);
            if (_bar is not { IsHitTestVisible: true } bar)
            {
                return;
            }
            bar.IsHitTestVisible = false;
            if (Motion.Enabled)
            {
                Motion.Fade(bar, 0, Motion.Faster, Motion.EasyEase, () => Remove(bar));
            }
            else
            {
                Remove(bar);
            }
        }

        private void Remove(Grid bar)
        {
            Layer.Children.Remove(bar);
            if (ReferenceEquals(_bar, bar))
            {
                _bar = null;
                Raise(false);
            }
        }

        /// <summary>On the bubble's top edge rather than beside it.</summary>
        private bool _over;

        /// <summary>Beside the bubble, on the side away from the chat's edge,
        /// in the middle of what is seen of it; where the chat is too narrow
        /// for that, over the bubble's top edge.</summary>
        protected override bool Place()
        {
            if (_bar is null || Message is null || Bubble() is not Rect at)
            {
                return false;
            }
            double top = double.NegativeInfinity;
            double bottom = double.PositiveInfinity;
            if (Above<ScrollViewer>() is ScrollViewer scroll)
            {
                Rect seen = scroll.TransformToVisual(Layer).TransformBounds(new Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight));
                (top, bottom) = (seen.Top, seen.Bottom);
            }
            double x = Message.FromMe ? at.Left - Gap - _wide : at.Right + Gap;
            double y = (Math.Max(at.Top, top) + Math.Min(at.Bottom, bottom) - Tall) / 2;
            // The row has 12 more on each side of it.
            _over = x < -Gap || x + _wide > Layer.ActualWidth + Gap;
            if (_over)
            {
                x = Math.Max(0, Math.Min(at.Right, Layer.ActualWidth) - 6 - _wide);
                y = Math.Max(at.Top - (Tall * 0.7), top + 4);
            }
            Canvas.SetLeft(_bar, Math.Round(x));
            Canvas.SetTop(_bar, Math.Round(y));
            Raise(_over);
            return true;
        }

        private ListViewItem? _raised;

        /// <summary>The row over the one above it, which the bar then reaches.</summary>
        private void Raise(bool up)
        {
            _raised?.ClearValue(Canvas.ZIndexProperty);
            _raised = up ? Above<ListViewItem>() : null;
            if (_raised is not null)
            {
                Canvas.SetZIndex(_raised, 1);
            }
        }

        /// <summary>One of its buttons: round, filled under the pointer.</summary>
        private static Border Button(string tag, string glyph, string tip)
        {
            var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var icon = new FontIcon { Glyph = glyph, FontSize = 15, Foreground = Theme.Brush("TextFillColorPrimaryBrush") };
            AutomationProperties.SetName(icon, tip);
            var button = new Border
            {
                Width = ButtonWidth,
                Height = ButtonHeight,
                CornerRadius = new CornerRadius(ButtonHeight / 2),
                Background = clear,
                Child = icon,
                Tag = tag,
            };
            ToolTipService.SetToolTip(button, tip);
            button.PointerEntered += (_, _) => button.Background = Theme.Brush("SubtleFillColorSecondaryBrush");
            button.PointerPressed += (_, _) => button.Background = Theme.Brush("SubtleFillColorTertiaryBrush");
            button.PointerReleased += (_, _) => button.Background = Theme.Brush("SubtleFillColorSecondaryBrush");
            button.PointerExited += (_, _) => button.Background = clear;
            button.PointerCanceled += (_, _) => button.Background = clear;
            return button;
        }
    }
}
