using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// At the chat's end the rows go up for a new message, and up and down for
/// who types. They are at their new place at once, laid out and scrolled to
/// in the one frame, and only drawn as coming to it from where they were
/// seen. Laid out anew at every step instead, the list came to its end behind
/// each of them, in jumps, and the message was there before the room for it.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The row the way is measured by, the last one seen, and where
    /// its top was, from before this frame's changes.</summary>
    private MessageItem? _slideRow;
    private double _slideTop;

    /// <summary>The way they are on: how far it was, and since when.</summary>
    private double _slideFrom;
    private long _slideSince;

    /// <summary>How far the rows are still drawn from their place.</summary>
    private double SlideLeft => _slideFrom == 0 ? 0 : _slideFrom * Motion.GlideLeft(Stopwatch.GetElapsedTime(_slideSince));

    /// <summary>A change to what is at the chat's end, which the rows then
    /// glide to. Several before the next frame are one.</summary>
    private void SlideRows(Action change)
    {
        if (_slideRow is null && Motion.Enabled && !_rowsHeld && !_settling && _hiddenFor < 0 && _jumpTo is null
            && MessageList.ItemsPanelRoot is ItemsStackPanel { LastVisibleIndex: >= 0 } panel && panel.LastVisibleIndex < ShownMessages.Count
            && MessageList.ContainerFromIndex(panel.LastVisibleIndex) is ListViewItem row && TopOf(row) is double top)
        {
            _slideRow = ShownMessages[panel.LastVisibleIndex];
            _slideTop = top;
            CompositionTarget.Rendering += SlideFrame;
        }
        change();
    }

    /// <summary>The next frame, before it is drawn.</summary>
    private void SlideFrame(object? sender, object e)
    {
        CompositionTarget.Rendering -= SlideFrame;
        MessageItem? row = _slideRow;
        _slideRow = null;
        // Further up, or moved by the reader, the rows don't follow the end:
        // how they moved is the reader's own scrolling.
        if (row is null || !_stickToEnd || _moreNewer || ReaderScrolling || _rowsHeld || _hiddenFor >= 0 || _jumpTo is not null
            || _messageScroll is not ScrollViewer scroll || MessageList.ItemsPanelRoot is not FrameworkElement rows)
        {
            return;
        }
        // To the end now, not a frame later. A row made on the way there can
        // be taller than the list thought, and the end further.
        for (int pass = 0; ; pass++)
        {
            MessageList.UpdateLayout();
            if (pass == 3 || scroll.ScrollableHeight - scroll.VerticalOffset <= 0.5)
            {
                break;
            }
            KeepAtEnd(scroll);
        }
        if (MessageList.ContainerFromItem(row) is not ListViewItem now || TopOf(now) is not double top)
        {
            StopRowSlide();
            return;
        }
        double moved = _slideTop - top;
        if (Math.Abs(moved) < 0.5)
        {
            return;
        }
        // Still on the way from the last change: from where they have got to.
        double from = moved + SlideLeft;
        // Not from further than the rows made ahead reach: that is a jump.
        if (Math.Abs(from) < 1 || Math.Abs(from) > scroll.ViewportHeight * 0.8)
        {
            StopRowSlide();
            return;
        }
        _slideFrom = from;
        _slideSince = Stopwatch.GetTimestamp();
        Motion.GlideFrom(rows, from);
    }

    /// <summary>The rows drawn where they are.</summary>
    private void StopRowSlide()
    {
        if (_slideFrom != 0 && MessageList.ItemsPanelRoot is FrameworkElement rows)
        {
            Motion.Cancel(rows);
        }
        _slideFrom = 0;
    }
}
