using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// The "3 unread messages" pill over the first message not read when its
/// chat opened. Set on the pill's row in the bubble's template
/// (local:UnreadPill.Message); when the window says it was seen long
/// enough (<see cref="MessageItem.UnreadFading"/>), it fades and its row
/// closes up smoothly, rather than the messages jumping, then it is gone.
/// </summary>
public sealed partial class UnreadPill : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(UnreadPill), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached(
        "Watch", typeof(object), typeof(UnreadPill), new PropertyMetadata(null));

    private sealed record Watching(MessageItem Message, PropertyChangedEventHandler Handler);

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement row)
        {
            return;
        }
        if (row.GetValue(WatchProperty) is Watching old)
        {
            old.Message.PropertyChanged -= old.Handler;
            row.ClearValue(WatchProperty);
        }
        // A row reused for another message starts whole again.
        row.Opacity = 1;
        row.ClearValue(FrameworkElement.HeightProperty);
        if (args.NewValue is not MessageItem message)
        {
            return;
        }
        PropertyChangedEventHandler handler = (_, change) =>
        {
            if (change.PropertyName == nameof(MessageItem.UnreadFading) && message.UnreadFading
                && ReferenceEquals(GetMessage(row), message))
            {
                Fade(row, message);
            }
        };
        message.PropertyChanged += handler;
        row.SetValue(WatchProperty, new Watching(message, handler));
    }

    private static void Fade(FrameworkElement row, MessageItem message)
    {
        if (row.ActualHeight <= 0 || row.Visibility != Visibility.Visible)
        {
            message.UnreadAbove = "";
            return;
        }
        var story = new Storyboard();
        var fade = new DoubleAnimation
        {
            To = 0,
            Duration = TimeSpan.FromMilliseconds(220),
        };
        Storyboard.SetTarget(fade, row);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);
        // Its row closes up after it has faded, the messages gliding together.
        row.Height = row.ActualHeight;
        var close = new DoubleAnimation
        {
            To = 0,
            BeginTime = TimeSpan.FromMilliseconds(160),
            Duration = TimeSpan.FromMilliseconds(260),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(close, row);
        Storyboard.SetTargetProperty(close, "Height");
        story.Children.Add(close);
        story.Completed += (_, _) =>
        {
            // Gone first (its row collapses), then the animation let go of,
            // so it doesn't flash back.
            message.UnreadAbove = "";
            story.Stop();
            row.Opacity = 1;
            row.ClearValue(FrameworkElement.HeightProperty);
        };
        story.Begin();
    }
}
