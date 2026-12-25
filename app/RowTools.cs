using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// What can be done with a row at once, in the place of something on it (its
/// time) while the pointer rests there. Only ever made for the row pointed at.
/// </summary>
internal static class RowTools
{
    /// <summary>The pointer rests on a row this long before its buttons come:
    /// on its way to somewhere else it changes nothing.</summary>
    private const int RestMs = 150;

    private static DispatcherTimer? _rest;
    /// <summary>The row the pointer is on, and what shows its buttons.</summary>
    private static (Grid Row, Action Show)? _over;

    /// <param name="place">What gives them its place, a child of the row.</param>
    /// <param name="make">Makes the buttons.</param>
    public static void Give(Grid row, FrameworkElement place, Func<FrameworkElement> make)
    {
        FrameworkElement? tools = null;
        void Show()
        {
            if (tools is not null || !row.IsLoaded)
            {
                return;
            }
            tools = make();
            Grid.SetColumn(tools, Grid.GetColumn(place));
            place.Visibility = Visibility.Collapsed;
            row.Children.Add(tools);
            Motion.FadeIn(tools);
        }
        void Drop()
        {
            if (_over?.Row == row)
            {
                _rest?.Stop();
                _over = null;
            }
            if (tools is null)
            {
                return;
            }
            Motion.Cancel(tools);
            row.Children.Remove(tools);
            tools = null;
            place.Visibility = Visibility.Visible;
        }
        row.PointerEntered += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch)
            {
                Wait(row, Show);
            }
        };
        row.PointerExited += (_, _) => Drop();
        row.PointerCanceled += (_, _) => Drop();
        row.Unloaded += (_, _) => Drop();
    }

    private static void Wait(Grid row, Action show)
    {
        if (_rest is null)
        {
            _rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RestMs) };
            _rest.Tick += (_, _) =>
            {
                _rest.Stop();
                _over?.Show();
            };
        }
        _rest.Stop();
        _over = (row, show);
        _rest.Start();
    }
}
