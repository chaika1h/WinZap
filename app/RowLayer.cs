using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Something drawn round a message's bubble for a while: a canvas over the
/// whole row in the bubble's template, empty until its message asks for it
/// (the bar under the pointer, HoverBar; the ring when the chat goes to it,
/// Spotlight; the one when it is selected, PickRing). It knows the message its row shows now and where the bubble is.
/// </summary>
internal abstract class RowLayer
{
    private bool _following;

    protected RowLayer(Canvas canvas)
    {
        Layer = canvas;
        // Only while on screen: a row let go of stops listening. A row put
        // back at once can hear of its going after its coming back.
        canvas.Loaded += (_, _) => Follow();
        canvas.Unloaded += (_, _) =>
        {
            if (!canvas.IsLoaded)
            {
                LetGo();
            }
        };
        // The bubble grew under it (a voice message's words, a reaction).
        canvas.SizeChanged += (_, _) => Place();
    }

    protected Canvas Layer { get; }

    /// <summary>The message on this row, while it is listened to.</summary>
    protected MessageItem? Message { get; private set; }

    public void Set(MessageItem? message)
    {
        LetGo();
        Message = message;
        Follow();
    }

    private void Follow()
    {
        if (_following || Message is null)
        {
            return;
        }
        _following = true;
        Message.PropertyChanged += Changed;
        if (Asked(Message))
        {
            Uncut();
            Come();
        }
    }

    private void LetGo()
    {
        if (!_following || Message is null)
        {
            return;
        }
        _following = false;
        Message.PropertyChanged -= Changed;
        Drop();
    }

    private void Changed(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName != Property || Message is null)
        {
            return;
        }
        if (Asked(Message))
        {
            Uncut();
            Come();
        }
        else
        {
            Go();
        }
    }

    /// <summary>Lets what is drawn past the row's edges show. WinUI rounds
    /// a list row's corners a little, and whatever has round corners cuts
    /// all that is in it to its own edges: the ring lost its foot there. A
    /// message's row has no ground of its own, so nothing of it was round.</summary>
    private void Uncut()
    {
        if (Above<ListViewItemPresenter>() is ListViewItemPresenter row && row.CornerRadius != default)
        {
            row.CornerRadius = default;
        }
    }

    /// <summary>Whether the row still shows the message, on screen.</summary>
    protected bool Following => _following;

    /// <summary>What of the message says it is wanted.</summary>
    protected abstract string Property { get; }

    protected abstract bool Asked(MessageItem message);

    protected abstract void Come();

    protected abstract void Go();

    /// <summary>Gone at once: the row shows another message.</summary>
    protected abstract void Drop();

    /// <summary>Put where the bubble is; false with no bubble laid out yet.</summary>
    protected abstract bool Place();

    /// <summary>Where the bubble (or a notice's line) is on the canvas, or
    /// another of the row's parts by its tag.</summary>
    protected Rect? Bubble(string tag = "bubble")
    {
        if (VisualTreeHelper.GetParent(Layer) is not Panel row)
        {
            return null;
        }
        FrameworkElement? bubble = MainWindow.FindTagged(row, tag);
        for (int index = 0; bubble is null && index < row.Children.Count; index++)
        {
            bubble = row.Children[index] is FrameworkElement other and not Canvas ? other : null;
        }
        return bubble is { ActualWidth: > 0 }
            ? bubble.TransformToVisual(Layer).TransformBounds(new Rect(0, 0, bubble.ActualWidth, bubble.ActualHeight))
            : null;
    }

    /// <summary>The nearest of a kind that the row is in.</summary>
    protected T? Above<T>() where T : DependencyObject
    {
        for (DependencyObject? node = Layer; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>Rounded plates behind a shape, each reaching a little
    /// further and all faint: a soft shadow, or a glow, in its own shape
    /// (ThemeShadow draws a pill's square).</summary>
    protected static void Soften(Grid host, Windows.UI.Color colour, double radius, double down, double strength,
        (double Reach, double Alpha)[] plates)
    {
        foreach ((double reach, double alpha) in plates)
        {
            host.Children.Add(new Border
            {
                Margin = new Thickness(-reach, down - reach, -reach, -down - reach),
                CornerRadius = new CornerRadius(radius + reach),
                Background = new SolidColorBrush(colour) { Opacity = alpha * strength },
                IsHitTestVisible = false,
            });
        }
    }
}
