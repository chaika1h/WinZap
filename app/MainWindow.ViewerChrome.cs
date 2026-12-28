using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// What lies round the photo: the line under it with its caption, the arrows
/// at its sides and the cross. Over a photo or a video they fade away when the
/// pointer rests a moment, and come back as it moves, so the picture is left
/// alone; not while the pointer is on them, a menu of theirs is open, photos
/// are being selected, or its text is picked out.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _viewerChromeTimer;
    private bool _viewerChromeShown = true;
    private bool _viewerOverChrome;

    /// <summary>On an arrow that is there: the one at the last photo goes from
    /// under the pointer, and may still think it is on it.</summary>
    private bool OverViewerArrow =>
        (_viewerPrevious.IsPointerOver && _viewerBefore.View.Visibility == Visibility.Visible)
        || (_viewerNext.IsPointerOver && _viewerAfter.View.Visibility == Visibility.Visible);

    private void WatchViewerChrome()
    {
        // Any move over the viewer brings them back (handled or not: the
        // photo's own panning takes the pointer).
        _viewer.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => ViewerActivity()), true);
        foreach (FrameworkElement part in new FrameworkElement[] { _viewerLine, _viewerShut.View })
        {
            part.PointerEntered += (_, _) => _viewerOverChrome = true;
            part.PointerExited += (_, _) => _viewerOverChrome = false;
        }
    }

    /// <summary>The pointer moved, or the viewer opened: all of it shown,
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
            if (_viewerOverChrome || OverViewerArrow || menuOpen || _viewerSelecting || _viewerReading)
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
        foreach (FrameworkElement part in ViewerParts)
        {
            part.IsHitTestVisible = true;
            Motion.Fade(part, 1, Motion.Fast, Motion.DecelerateMid);
        }
        if (!_viewerNear)
        {
            Motion.Fade(_viewerCaption, 1, Motion.Fast, Motion.DecelerateMid);
        }
        ShowViewerArrows();
    }

    /// <summary>What fades with a rest, the caption and the arrows aside: they
    /// aren't there over a zoomed photo either.</summary>
    private FrameworkElement[] ViewerParts => [_viewerLine, _viewerShut.View];

    private void HideViewerChrome()
    {
        if (!_viewerChromeShown)
        {
            return;
        }
        _viewerChromeShown = false;
        _viewerOverChrome = false;
        foreach (FrameworkElement part in ViewerParts)
        {
            part.IsHitTestVisible = false;
            Motion.Fade(part, 0, Motion.Slow, Motion.EasyEase);
        }
        Motion.Fade(_viewerCaption, 0, Motion.Slow, Motion.EasyEase);
        // Still there to a finger, which has no pointer to bring them back
        // with, and to the arrow keys.
        foreach (ViewerPart arrow in new[] { _viewerBefore, _viewerAfter })
        {
            Motion.Fade(arrow.View, 0, Motion.Slow, Motion.EasyEase);
        }
    }

    /// <summary>The viewer opens: all of it shown, the photo whole.</summary>
    private void ResetViewerChrome()
    {
        _viewerChromeTimer?.Stop();
        _viewerChromeShown = true;
        _viewerOverChrome = false;
        _viewer.Opacity = 1;
        foreach (FrameworkElement part in ViewerParts.Concat(new FrameworkElement[] { _viewerFrame, _viewerLight, _viewerCaption, _viewerBefore.View, _viewerAfter.View }))
        {
            Motion.Cancel(part);
            part.Opacity = 1;
            part.IsHitTestVisible = !ReferenceEquals(part, _viewerLight);
        }
    }
}
