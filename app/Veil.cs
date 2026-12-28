using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// What darkens a window behind a dialog (HeadedDialog) or the Media window:
/// a layer of our own over all that is in it, which comes and goes softly,
/// and goes on doing so from one dialog to the next. WinUI's is there within
/// a twelfth of a second, and as it went the window could be dark again for
/// a frame: it is given no colour (App.xaml), and only keeps clicks from what
/// is under it.
/// </summary>
internal sealed class Veil
{
    /// <summary>How long it takes to come, and to go.</summary>
    public const int Comes = Motion.Slow, Goes = Motion.Gentle;

    /// <summary>Where it lies among what is in the window: over the toasts,
    /// under the lock.</summary>
    public const int Lies = 900;

    private static readonly List<Veil> All = [];

    private readonly Grid _window;
    private readonly Border _shade;
    /// <summary>How many are over the window now.</summary>
    private int _over;

    private Veil(Grid window)
    {
        _window = window;
        _shade = new Border
        {
            Background = Theme.Brush("SmokeFillColorDefaultBrush"),
            IsHitTestVisible = false,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetZIndex(_shade, Lies);
        window.Children.Add(_shade);
    }

    /// <summary>A window gets one, by the grid all of it is in.</summary>
    public static void Give(Grid window) => All.Add(new Veil(window));

    /// <summary>The window is closed for good.</summary>
    public static void Take(Grid window) => All.RemoveAll(veil => ReferenceEquals(veil._window, window));

    /// <summary>The one of the window that something opens over.</summary>
    public static Veil? Of(XamlRoot? root) =>
        root is null ? null : All.Find(veil => veil._window.XamlRoot is { } its && its.Equals(root));

    public void Come()
    {
        if (_over++ > 0)
        {
            return;
        }
        Grid.SetRowSpan(_shade, Math.Max(1, _window.RowDefinitions.Count));
        Grid.SetColumnSpan(_shade, Math.Max(1, _window.ColumnDefinitions.Count));
        _shade.Visibility = Visibility.Visible;
        To(1, Comes, () => { });
    }

    public void Go()
    {
        if (_over == 0 || --_over > 0)
        {
            return;
        }
        To(0, Goes, () =>
        {
            if (_over == 0)
            {
                _shade.Visibility = Visibility.Collapsed;
            }
        });
    }

    private void To(double seen, int milliseconds, Action done)
    {
        if (Motion.Enabled && _shade.IsLoaded)
        {
            // From wherever it is: a dialog that comes as another goes.
            Motion.Fade(_shade, seen, milliseconds, Motion.EasyEase, done);
            return;
        }
        Motion.Cancel(_shade);
        _shade.Opacity = seen;
        done();
    }
}
