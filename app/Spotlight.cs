using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Which message the chat went to: a ring in the chat's colour that closes in
/// on its bubble, with a soft glow round it, held a moment and gone. Behind
/// the bubble (local:Spotlight.Message in its template), so nothing of the
/// message is tinted, while it is <see cref="MessageItem.Spotlit"/>.
/// </summary>
public sealed partial class Spotlight : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(Spotlight),
        new PropertyMetadata(null, (element, args) =>
        {
            if (element is not Canvas canvas)
            {
                return;
            }
            if (canvas.GetValue(LayerProperty) is not Light light)
            {
                light = new Light(canvas);
                canvas.SetValue(LayerProperty, light);
            }
            light.Set(args.NewValue as MessageItem);
        }));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty LayerProperty = DependencyProperty.RegisterAttached(
        "Layer", typeof(object), typeof(Spotlight), new PropertyMetadata(null));

    private sealed class Light(Canvas canvas) : RowLayer(canvas)
    {
        /// <summary>From the bubble's edge to the ring's outer one: the
        /// space between two bubbles of one person's in a row
        /// (<see cref="MessageItem.InRowMargin"/>). Any further, and the next
        /// one, which is over it, hides the ring's foot.</summary>
        private const double Out = 3;
        /// <summary>How much further out it starts.</summary>
        private const double From = 8;

        /// <summary>How far the glow reaches past the ring, and how strong
        /// it is there where they meet.</summary>
        private const int Reach = 12;
        private const double Strength = 0.3;

        private Grid? _ring;
        private ListViewItem? _lowered;

        protected override string Property => nameof(MessageItem.Spotlit);

        protected override bool Asked(MessageItem message) => message.Spotlit;

        protected override void Come()
        {
            Drop();
            _ring = new Grid
            {
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(),
            };
            Shine(_ring);
            _ring.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8 + Out),
                BorderThickness = new Thickness(2),
                BorderBrush = ChatAccent.Fill,
            });
            Layer.Children.Add(_ring);
            // Under its neighbours' bubbles, which are closer than the glow reaches.
            _lowered = Above<ListViewItem>();
            if (_lowered is not null)
            {
                Canvas.SetZIndex(_lowered, -1);
            }
            // Not laid out yet: it is put in place as it is (Place).
            if (!Place() || !Motion.Enabled)
            {
                return;
            }
            var storyboard = new Storyboard();
            storyboard.Children.Add(Motion.Tween(_ring, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMin));
            storyboard.Children.Add(Motion.Tween(_ring, "(UIElement.RenderTransform).(ScaleTransform.ScaleX)",
                1 + (2 * From / _ring.Width), 1, Motion.Slower, Motion.DecelerateMax));
            storyboard.Children.Add(Motion.Tween(_ring, "(UIElement.RenderTransform).(ScaleTransform.ScaleY)",
                1 + (2 * From / _ring.Height), 1, Motion.Slower, Motion.DecelerateMax));
            Motion.Play(_ring, storyboard);
        }

        /// <summary>The glow: fading out evenly, a step at every pixel (in
        /// a few larger ones its edges showed as rings of their own), and
        /// only outside the ring, nothing between it and the bubble.</summary>
        private static void Shine(Grid ring)
        {
            static double At(int distance) => Strength * Math.Pow(1 - ((double)distance / Reach), 2);
            for (int reach = Reach; reach > 0; reach--)
            {
                ring.Children.Add(new Border
                {
                    Margin = new Thickness(-reach),
                    CornerRadius = new CornerRadius(8 + Out + reach),
                    BorderThickness = new Thickness(reach),
                    BorderBrush = new SolidColorBrush(ChatAccent.Fill.Color) { Opacity = At(reach - 1) - At(reach) },
                });
            }
        }

        protected override void Go()
        {
            if (_ring is not Grid ring)
            {
                return;
            }
            if (Motion.Enabled)
            {
                Motion.Fade(ring, 0, Motion.Slower, Motion.EasyEase, () => Remove(ring));
            }
            else
            {
                Remove(ring);
            }
        }

        protected override void Drop()
        {
            if (_ring is not null)
            {
                Motion.Cancel(_ring);
                Remove(_ring);
            }
        }

        private void Remove(Grid ring)
        {
            Layer.Children.Remove(ring);
            if (ReferenceEquals(_ring, ring))
            {
                _ring = null;
                _lowered?.ClearValue(Canvas.ZIndexProperty);
                _lowered = null;
            }
        }

        protected override bool Place()
        {
            if (_ring is null || Bubble() is not Rect at)
            {
                return false;
            }
            _ring.Width = at.Width + (2 * Out);
            _ring.Height = at.Height + (2 * Out);
            Canvas.SetLeft(_ring, at.X - Out);
            Canvas.SetTop(_ring, at.Y - Out);
            return true;
        }
    }
}
