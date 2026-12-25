using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// When an animated sticker plays, as WhatsApp's: once through each time it
/// comes on screen (most of it in view), and again when the pointer comes
/// over it. Set on the sticker's Image from the template
/// (local:StickerMotion.Message); the playing is MessageItem's.
/// </summary>
public sealed partial class StickerMotion : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(StickerMotion), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>Whether the element listens already (rows are reused).</summary>
    private static readonly DependencyProperty WiredProperty = DependencyProperty.RegisterAttached(
        "Wired", typeof(bool), typeof(StickerMotion), new PropertyMetadata(false));

    /// <summary>Whether its message was told it is on screen.</summary>
    private static readonly DependencyProperty SeenProperty = DependencyProperty.RegisterAttached(
        "Seen", typeof(bool), typeof(StickerMotion), new PropertyMetadata(false));

    /// <summary>The part of it last in view (a boxed Rect, in its own space).</summary>
    private static readonly DependencyProperty ViewProperty = DependencyProperty.RegisterAttached(
        "View", typeof(object), typeof(StickerMotion), new PropertyMetadata(null));

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement image)
        {
            return;
        }
        if (args.OldValue is MessageItem old && (bool)image.GetValue(SeenProperty))
        {
            old.StickerSeen(false);
        }
        image.SetValue(SeenProperty, false);
        if (!(bool)image.GetValue(WiredProperty))
        {
            image.SetValue(WiredProperty, true);
            image.EffectiveViewportChanged += ViewportChanged;
            image.PointerEntered += PointerEntered;
        }
        // A reused row that stays where it was gets no new view: once laid
        // out, its last one says whether this message is on screen.
        if (args.NewValue is MessageItem message)
        {
            image.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(GetMessage(image), message) && image.GetValue(ViewProperty) is Rect view)
                {
                    Update(image, message, view);
                }
            });
        }
    }

    private static void ViewportChanged(FrameworkElement image, EffectiveViewportChangedEventArgs args)
    {
        image.SetValue(ViewProperty, args.EffectiveViewport);
        if (GetMessage(image) is MessageItem message)
        {
            Update(image, message, args.EffectiveViewport);
        }
    }

    private static void Update(FrameworkElement image, MessageItem message, Rect view)
    {
        bool seen = MostlyIn(view, image.ActualWidth, image.ActualHeight);
        if (seen == (bool)image.GetValue(SeenProperty))
        {
            return;
        }
        image.SetValue(SeenProperty, seen);
        message.StickerSeen(seen);
    }

    /// <summary>More than half of it, across and down, inside the view.</summary>
    private static bool MostlyIn(Rect view, double width, double height)
    {
        if (width <= 0 || height <= 0 || view.IsEmpty)
        {
            return false;
        }
        double across = Math.Min(view.X + view.Width, width) - Math.Max(view.X, 0);
        double down = Math.Min(view.Y + view.Height, height) - Math.Max(view.Y, 0);
        return across > width / 2 && down > height / 2;
    }

    private static void PointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (sender is FrameworkElement image && GetMessage(image) is MessageItem message)
        {
            message.PlaySticker();
        }
    }
}
