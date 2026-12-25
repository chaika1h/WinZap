using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>How much of a message, or of what an album's tile stands for, is
/// picked while messages are selected; <see cref="Off"/> while none are.</summary>
public enum Picked { Off, None, Some, All }

/// <summary>
/// A message selected: a thin ring in the chat's colour round its bubble,
/// while the row behind it stays as it was (WinUI's own ground for a
/// selected row made it paler still under the pointer). An album has it once
/// all its photos are picked; with only some of them, the row's own checkbox
/// shows a dash for its tick. A message whose info is open has the ring too.
/// Behind the bubble, on the canvas the spotlight
/// uses (local:PickRing.Message in its template).
/// </summary>
public sealed partial class PickRing : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(PickRing),
        new PropertyMetadata(null, (element, args) =>
        {
            if (element is not Canvas canvas)
            {
                return;
            }
            if (canvas.GetValue(LayerProperty) is not Ring ring)
            {
                ring = new Ring(canvas);
                canvas.SetValue(LayerProperty, ring);
            }
            ring.Set(args.NewValue as MessageItem);
        }));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty LayerProperty = DependencyProperty.RegisterAttached(
        "Layer", typeof(object), typeof(PickRing), new PropertyMetadata(null));

    /// <summary>A checkbox's tick, and its dash for "some".</summary>
    internal const string Tick = "\uE73E", Dash = "\uE738";

    private sealed class Ring(Canvas canvas) : RowLayer(canvas)
    {
        /// <summary>The ring's width, all of it outside the bubble: half the
        /// space between two bubbles.</summary>
        private const double Thick = 2;

        private Border? _ring;
        /// <summary>The row's checkbox's own tick, while it is a dash.</summary>
        private FontIcon? _dashed;

        protected override string Property => nameof(MessageItem.RowPick);

        protected override bool Asked(MessageItem message) => message.InfoShown || message.RowPick is Picked.Some or Picked.All;

        protected override void Come()
        {
            if (Message?.RowPick == Picked.All || Message?.InfoShown == true)
            {
                ToTick();
                Close();
            }
            else
            {
                Open();
                if (!ToDash())
                {
                    // A row just made has no checkbox yet.
                    Layer.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (Following && Message?.RowPick == Picked.Some)
                        {
                            ToDash();
                        }
                    });
                }
            }
        }

        // The checkbox fades what it shows out by itself: a dash stays one.
        protected override void Go() => Open();

        protected override void Drop()
        {
            ToTick();
            if (_ring is not null)
            {
                Motion.Cancel(_ring);
                Remove(_ring);
            }
        }

        private void Close()
        {
            bool came = _ring is null;
            if (_ring is null)
            {
                // The faint ground shows only behind what has none of its
                // own (a sticker).
                _ring = new Border
                {
                    IsHitTestVisible = false,
                    BorderThickness = new Thickness(Thick),
                    BorderBrush = ChatAccent.Fill,
                    Background = new SolidColorBrush(ChatAccent.Fill.Color) { Opacity = MessageItem.PickedWash },
                };
                Layer.Children.Add(_ring);
            }
            // Not laid out yet: it is put in place as it is (Place).
            if (Place() && Motion.Enabled)
            {
                if (came)
                {
                    _ring.Opacity = 0;
                }
                Motion.Fade(_ring, 1, Motion.Faster, Motion.EasyEase);
            }
            else
            {
                Motion.Cancel(_ring);
                _ring.Opacity = 1;
            }
        }

        private void Open()
        {
            if (_ring is not Border ring)
            {
                return;
            }
            if (Motion.Enabled)
            {
                Motion.Fade(ring, 0, Motion.Faster, Motion.EasyEase, () => Remove(ring));
            }
            else
            {
                Remove(ring);
            }
        }

        private void Remove(Border ring)
        {
            Layer.Children.Remove(ring);
            if (ReferenceEquals(_ring, ring))
            {
                _ring = null;
            }
        }

        protected override bool Place()
        {
            // A video note has no bubble: the ring is its circle's.
            bool circle = Message?.IsRound == true;
            if (_ring is null || Bubble(circle ? "picture" : "bubble") is not Rect at)
            {
                return false;
            }
            _ring.CornerRadius = new CornerRadius((circle ? Math.Min(at.Width, at.Height) / 2 : 8) + Thick);
            _ring.Width = at.Width + (2 * Thick);
            _ring.Height = at.Height + (2 * Thick);
            Canvas.SetLeft(_ring, at.X - Thick);
            Canvas.SetTop(_ring, at.Y - Thick);
            return true;
        }

        /// <summary>The tick in the checkbox the list puts before the row, a
        /// dash; false with no checkbox there. WinUI has no "some" for it:
        /// the checkbox is a border beside the row's content, the tick an
        /// icon in it that only its fading is ever set of.</summary>
        private bool ToDash()
        {
            if (Above<ListViewItemPresenter>() is not ListViewItemPresenter row)
            {
                return false;
            }
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(row); index++)
            {
                if (VisualTreeHelper.GetChild(row, index) is Border { Child: FontIcon tick })
                {
                    tick.Glyph = Dash;
                    _dashed = tick;
                    return true;
                }
            }
            return false;
        }

        private void ToTick()
        {
            if (_dashed is not null)
            {
                _dashed.Glyph = Tick;
                _dashed = null;
            }
        }
    }
}
