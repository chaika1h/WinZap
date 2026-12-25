using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The viewer's top, as Windows 11's Photos and Media Player have it: no
/// band across the window, the photo up to the title bar, and two cards of
/// in-app acrylic floating over it, who sent it and when at the left, what
/// to do with it at the right. Over a photo or a video they fade away when
/// the pointer rests a moment, the arrows at the sides with them, and come
/// back as it moves, so the picture is left alone; not while the pointer is
/// on them, a menu of theirs is open, or photos are being selected.
/// </summary>
public sealed partial class MainWindow
{
    private Border _viewerWhoCard = null!;
    private Border _viewerActionsCard = null!;
    private DispatcherTimer? _viewerChromeTimer;
    private bool _viewerChromeShown = true;
    private bool _viewerOverChrome;

    /// <summary>On an arrow that is there: the one at the last photo goes from
    /// under the pointer, and may still think it is on it.</summary>
    private bool OverViewerArrow =>
        _viewerPrevious is { IsPointerOver: true, Visibility: Visibility.Visible }
        || _viewerNext is { IsPointerOver: true, Visibility: Visibility.Visible };

    private void WatchViewerChrome()
    {
        // Any move over the viewer brings them back (handled or not: the
        // photo's own panning takes the pointer).
        _viewer.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => ViewerActivity()), true);
        foreach (Border card in new[] { _viewerWhoCard, _viewerActionsCard, _filmstripCard })
        {
            card.PointerEntered += (_, _) => _viewerOverChrome = true;
            card.PointerExited += (_, _) => _viewerOverChrome = false;
        }
    }

    /// <summary>The pointer moved, or the viewer opened: the cards shown,
    /// and over a photo or video, gone again after a rest.</summary>
    private void ViewerActivity()
    {
        if (!_viewerOpen)
        {
            return;
        }
        ShowViewerChrome();
        _viewerChromeTimer ??= NewViewerChromeTimer();
        _viewerChromeTimer.Stop();
        if (_viewerItems.Count > 0 && _viewerItems[_viewerIndex].Kind is "image" or "video")
        {
            _viewerChromeTimer.Start();
        }
    }

    private DispatcherTimer NewViewerChromeTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_viewerOpen)
            {
                return;
            }
            // Kept while in use: the pointer on them, a menu of theirs, selecting.
            bool menuOpen = Root.XamlRoot is not null && VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count > 0;
            if (_viewerOverChrome || OverViewerArrow || menuOpen || _viewerSelecting)
            {
                timer.Start();
                return;
            }
            HideViewerChrome();
        };
        return timer;
    }

    private void ShowViewerChrome()
    {
        if (_viewerChromeShown)
        {
            return;
        }
        _viewerChromeShown = true;
        foreach (Border card in new[] { _viewerWhoCard, _viewerActionsCard })
        {
            card.IsHitTestVisible = true;
            Motion.Fade(card, 1, Motion.Fast, Motion.DecelerateMid);
        }
        foreach (Button arrow in new[] { _viewerPrevious, _viewerNext })
        {
            Motion.Fade(arrow, 1, Motion.Fast, Motion.DecelerateMid);
        }
    }

    private void HideViewerChrome()
    {
        if (!_viewerChromeShown)
        {
            return;
        }
        _viewerChromeShown = false;
        _viewerOverChrome = false;
        foreach (Border card in new[] { _viewerWhoCard, _viewerActionsCard })
        {
            card.IsHitTestVisible = false;
            Motion.Fade(card, 0, Motion.Normal, Motion.AccelerateMid);
        }
        // Still there to a finger, which has no pointer to bring them back
        // with, and to the arrow keys.
        foreach (Button arrow in new[] { _viewerPrevious, _viewerNext })
        {
            Motion.Fade(arrow, 0, Motion.Normal, Motion.AccelerateMid);
        }
    }

    /// <summary>The viewer closed: the cards as they start, shown.</summary>
    private void ResetViewerChrome()
    {
        _viewerChromeTimer?.Stop();
        _viewerChromeShown = true;
        _viewerOverChrome = false;
        foreach (Border card in new[] { _viewerWhoCard, _viewerActionsCard })
        {
            Motion.Cancel(card);
            card.Opacity = 1;
            card.IsHitTestVisible = true;
        }
        foreach (Button arrow in new[] { _viewerPrevious, _viewerNext })
        {
            Motion.Cancel(arrow);
            arrow.Opacity = 1;
        }
    }
}
