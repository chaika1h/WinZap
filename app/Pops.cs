using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>
/// Small things of a row that grow in when they change on screen: the
/// play or pause sign of a voice message, the reactions under a bubble, a
/// chat's unread number. Set on the part in its template. A row being made,
/// or reused for another message as the list scrolls, doesn't move.
/// </summary>
public sealed partial class Pops : DependencyObject
{
    // --- play and pause: the one that takes the other's place -----------------------

    /// <summary>The same value as its Visibility: shown again, it grows in.</summary>
    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(Visibility), typeof(Pops), new PropertyMetadata(Visibility.Visible, OnShownChanged));

    public static Visibility GetShown(DependencyObject element) => (Visibility)element.GetValue(ShownProperty);

    public static void SetShown(DependencyObject element, Visibility value) => element.SetValue(ShownProperty, value);

    private static void OnShownChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is FrameworkElement { IsLoaded: true } icon && args.NewValue is Visibility.Visible)
        {
            Motion.PopIn(icon);
        }
    }

    // --- a bubble's reactions -------------------------------------------------------

    public static readonly DependencyProperty ReactionsProperty = DependencyProperty.RegisterAttached(
        "Reactions", typeof(MessageItem), typeof(Pops), new PropertyMetadata(null, OnReactionsChanged));

    public static MessageItem? GetReactions(DependencyObject element) => (MessageItem?)element.GetValue(ReactionsProperty);

    public static void SetReactions(DependencyObject element, MessageItem? value) => element.SetValue(ReactionsProperty, value);

    private static void OnReactionsChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement pill)
        {
            return;
        }
        Unwatch(pill);
        if (args.NewValue is not MessageItem message)
        {
            return;
        }
        string shown = message.ReactionsText;
        Watch(pill, message, change =>
        {
            if (change != nameof(MessageItem.ReactionsText) || message.ReactionsText == shown)
            {
                return;
            }
            shown = message.ReactionsText;
            if (shown.Length > 0 && pill.IsLoaded)
            {
                Motion.PopIn(pill);
            }
        });
    }

    // --- somebody typing ------------------------------------------------------------

    /// <summary>Three dots in it that rise one after the other, for as long as
    /// it is on screen.</summary>
    public static readonly DependencyProperty DotsProperty = DependencyProperty.RegisterAttached(
        "Dots", typeof(bool), typeof(Pops), new PropertyMetadata(false, OnDotsChanged));

    public static bool GetDots(DependencyObject element) => (bool)element.GetValue(DotsProperty);

    public static void SetDots(DependencyObject element, bool value) => element.SetValue(DotsProperty, value);

    private static void OnDotsChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel { Children.Count: 0 } part || args.NewValue is not true)
        {
            return;
        }
        var rising = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        for (int index = 0; index < 3; index++)
        {
            var up = new TranslateTransform();
            var dot = new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = Theme.Brush("AccentTextFillColorPrimaryBrush"),
                Opacity = 0.4,
                RenderTransform = up,
            };
            part.Children.Add(dot);
            rising.Children.Add(Wave(dot, "Opacity", index, 0.4, 1));
            rising.Children.Add(Wave(up, "Y", index, 0, -2));
        }
        part.Loaded += (_, _) =>
        {
            if (Motion.Enabled)
            {
                rising.Begin();
            }
        };
        part.Unloaded += (_, _) => rising.Stop();
    }

    private static DoubleAnimationUsingKeyFrames Wave(DependencyObject target, string property, int order, double rest, double top)
    {
        const int Turn = 1200, Half = 340, Apart = 150;
        var wave = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(Turn) };
        foreach ((int at, double value) in new[] { (0, rest), (order * Apart, rest), ((order * Apart) + Half, top), ((order * Apart) + (2 * Half), rest), (Turn, rest) })
        {
            wave.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(at), Value = value });
        }
        Storyboard.SetTarget(wave, target);
        Storyboard.SetTargetProperty(wave, property);
        return wave;
    }

    // --- a chat's unread number -----------------------------------------------------

    public static readonly DependencyProperty BadgeProperty = DependencyProperty.RegisterAttached(
        "Badge", typeof(ChatItem), typeof(Pops), new PropertyMetadata(null, OnBadgeChanged));

    public static ChatItem? GetBadge(DependencyObject element) => (ChatItem?)element.GetValue(BadgeProperty);

    public static void SetBadge(DependencyObject element, ChatItem? value) => element.SetValue(BadgeProperty, value);

    private static void OnBadgeChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement badge)
        {
            return;
        }
        Unwatch(badge);
        if (args.NewValue is not ChatItem chat)
        {
            return;
        }
        // A new message also moves its chat to the top, where another row
        // shows it: that one grows its number in.
        if (chat.UnreadJustGrew)
        {
            Motion.PopIn(badge);
        }
        Watch(badge, chat, change =>
        {
            if (change == nameof(ChatItem.BadgeValue) && chat.UnreadJustGrew && badge.IsLoaded)
            {
                Motion.PopIn(badge);
            }
        });
    }

    // --- a sound sticker's mark ------------------------------------------------------

    /// <summary>On what is pressed for the sound, larger than the mark in
    /// its middle (SoundMark.cs); a sticker with no sound gets none.</summary>
    public static readonly DependencyProperty SoundProperty = DependencyProperty.RegisterAttached(
        "Sound", typeof(MessageItem), typeof(Pops), new PropertyMetadata(null, OnSoundChanged));

    public static MessageItem? GetSound(DependencyObject element) => (MessageItem?)element.GetValue(SoundProperty);

    public static void SetSound(DependencyObject element, MessageItem? value) => element.SetValue(SoundProperty, value);

    private static readonly DependencyProperty MarkProperty = DependencyProperty.RegisterAttached(
        "Mark", typeof(object), typeof(Pops), new PropertyMetadata(null));

    private static void OnSoundChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel part)
        {
            return;
        }
        Unwatch(part);
        var mark = part.GetValue(MarkProperty) as SoundMark;
        if (args.NewValue is not MessageItem { IsSoundSticker: true } message)
        {
            mark?.Rest();
            return;
        }
        if (mark is null)
        {
            mark = new SoundMark(26);
            mark.PressedBy(part);
            part.Children.Add(mark.View);
            part.SetValue(MarkProperty, mark);
            // Its bars go on by themselves, seen or not; back on screen, it
            // is as its sticker's sound is again (below).
            SoundMark made = mark;
            part.Unloaded += (_, _) =>
            {
                if (!part.IsLoaded)
                {
                    made.Rest();
                }
            };
        }
        mark.Reset();
        mark.Show(message);
        Watch(part, message, change =>
        {
            // Back on screen, too: it may have ended meanwhile.
            if (change is null or nameof(MessageItem.SoundPlaying) or nameof(MessageItem.SoundRun))
            {
                mark.Show(message);
            }
        });
    }

    // --- what a part listens to -------------------------------------------------------

    private static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached(
        "Watch", typeof(object), typeof(Pops), new PropertyMetadata(null));

    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(bool), typeof(Pops), new PropertyMetadata(false));

    /// <summary>Listens only while its part is on screen: a chat outlives the
    /// rows that show it, and would keep each of them.</summary>
    private sealed class Watching(INotifyPropertyChanged item, Action<string?> changed)
    {
        private bool _listens;

        public void Listen(bool on)
        {
            if (on == _listens)
            {
                return;
            }
            _listens = on;
            if (on)
            {
                item.PropertyChanged += Changed;
                // Whatever it missed: no property in particular.
                changed(null);
            }
            else
            {
                item.PropertyChanged -= Changed;
            }
        }

        private void Changed(object? sender, PropertyChangedEventArgs change) => changed(change.PropertyName);
    }

    private static void Watch(FrameworkElement part, INotifyPropertyChanged item, Action<string?> changed)
    {
        if (!(bool)part.GetValue(HookedProperty))
        {
            part.SetValue(HookedProperty, true);
            part.Loaded += (_, _) => (part.GetValue(WatchProperty) as Watching)?.Listen(true);
            part.Unloaded += (_, _) =>
            {
                // Not of a row put back at once, which can hear of it late.
                if (!part.IsLoaded)
                {
                    (part.GetValue(WatchProperty) as Watching)?.Listen(false);
                }
            };
        }
        var watching = new Watching(item, changed);
        part.SetValue(WatchProperty, watching);
        watching.Listen(part.IsLoaded);
    }

    private static void Unwatch(FrameworkElement part)
    {
        if (part.GetValue(WatchProperty) is Watching old)
        {
            old.Listen(false);
            part.ClearValue(WatchProperty);
        }
        // A row reused part way through starts at rest.
        Motion.Cancel(part);
    }
}
