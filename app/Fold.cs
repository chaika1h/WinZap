using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Room for something that comes and goes over the text box (the message
/// being answered, a link's preview). The box grows by it, and the chat over
/// the box moves up as much, so its height runs rather than being there from
/// one frame to the next: the chat glides with it instead of jumping.
/// </summary>
internal sealed class Fold
{
    private readonly FrameworkElement _inside;
    private Storyboard? _motion;

    public Fold(FrameworkElement inside)
    {
        _inside = inside;
        inside.Visibility = Visibility.Visible;
        Room = new Grid { Visibility = Visibility.Collapsed };
        // A row as high as what is in it, whatever the room's own height: laid
        // out in less, it would be squeezed as the room opens.
        Room.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Room.Children.Add(inside);
        // It hangs from the box's top edge and shows as far as there is room:
        // it comes out from behind the text, and goes back there.
        Room.SizeChanged += (_, args) =>
        {
            if (_motion is not null)
            {
                Room.Clip = new RectangleGeometry { Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
            }
        };
    }

    /// <summary>What goes in the column, in place of the thing itself.</summary>
    public Grid Room { get; }

    /// <summary>Shown, or on its way there.</summary>
    public bool IsOpen { get; private set; }

    public void Open(bool atOnce = false)
    {
        if (IsOpen)
        {
            return;
        }
        IsOpen = true;
        double from = Room.Visibility == Visibility.Visible ? Room.ActualHeight : 0;
        double seen = Room.Visibility == Visibility.Visible ? _inside.Opacity : 0;
        Stop();
        Room.Visibility = Visibility.Visible;
        // As wide as the column it is in: how high it will be (its words may wrap).
        double width = (Room.Parent as FrameworkElement)?.ActualWidth ?? 0;
        if (atOnce || width < 1 || !Motion.Enabled)
        {
            Rest();
            return;
        }
        _inside.Measure(new Size(width, double.PositiveInfinity));
        Run(from, _inside.DesiredSize.Height, seen, null);
    }

    /// <summary>Gone, <paramref name="atOnce"/> with the chat it was in; then
    /// <paramref name="gone"/>, unless it was opened again meanwhile.</summary>
    public void Close(bool atOnce = false, Action? gone = null)
    {
        if (!IsOpen && (_motion is null || !atOnce))
        {
            return;
        }
        IsOpen = false;
        double from = Room.ActualHeight;
        double seen = _inside.Opacity;
        Stop();
        if (atOnce || from < 1 || !Motion.Enabled)
        {
            Rest();
            gone?.Invoke();
            return;
        }
        Run(from, 0, seen, gone);
    }

    /// <summary>From one height to another. Its own values are where it
    /// ends; the storyboard runs over them.</summary>
    private void Run(double from, double to, double seen, Action? gone)
    {
        bool open = IsOpen;
        Room.Height = open ? double.NaN : 0;
        _inside.Opacity = open ? 1 : 0;
        var motion = new Storyboard();
        // Set off softly, and arrive softly: it moves the whole chat.
        motion.Children.Add(Motion.Tween(Room, "Height", from, to, Motion.Normal, Motion.EasyEase, layout: true));
        motion.Children.Add(Motion.Tween(_inside, "Opacity", seen, open ? 1 : 0, open ? Motion.Normal : Motion.Fast, Motion.EasyEase));
        motion.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_motion, motion))
            {
                return;
            }
            Stop();
            Rest();
            gone?.Invoke();
        };
        _motion = motion;
        Motion.BeginAfterLayout(Room, motion, () => ReferenceEquals(_motion, motion));
    }

    private void Stop()
    {
        Storyboard? motion = _motion;
        _motion = null;
        motion?.Stop();
    }

    /// <summary>As it stands with nothing moving: open, as high as what is
    /// in it, whatever that becomes; or not there.</summary>
    private void Rest()
    {
        Room.Clip = null;
        Room.Height = double.NaN;
        _inside.Opacity = 1;
        Room.Visibility = IsOpen ? Visibility.Visible : Visibility.Collapsed;
    }
}
