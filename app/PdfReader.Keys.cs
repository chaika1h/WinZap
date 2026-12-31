using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// The arrows, Page Up and Down, Space, Home and End read on through a PDF.
/// WinUI's scroller hands them to Windows' own scrolling, which took one of
/// them after each touch of the touchpad and no more, and it only has them
/// while it is focused itself: not after a button of the bar was pressed. So
/// they are the reader's, wherever the focus is.
/// </summary>
internal sealed partial class PdfReader
{
    /// <summary>How far an arrow goes, in pixels.</summary>
    private const double PdfKeyStep = 64;

    /// <summary>How soon the pages are where a key sends them (per second),
    /// as the chat's own wheel is.</summary>
    private const double PdfGlideRate = 16;

    private bool _pdfGliding;
    private long _pdfGlideLast;
    /// <summary>Where the glide is, and where it goes.</summary>
    private Windows.Foundation.Point _pdfGlideAt, _pdfGlideTo;

    /// <summary>Set up once, with the reader.</summary>
    private void WatchPdfKeys()
    {
        // Before the scroller or a button sees it; from the whole window, which
        // the reader covers: also with the focus still on what is under it.
        host.Root.PreviewKeyDown += PdfScrollKey;
        // The reader's hand takes the pages from the glide.
        _pdfScroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => TakePdf()), true);
        _pdfScroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => TakePdf()), true);
        _pdfScroll.DirectManipulationStarted += (_, _) => TakePdf();
    }

    private void PdfScrollKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || !_pdfOpen || host.Locked || _pdfViews.Count == 0 || args.OriginalSource is PasswordBox || PdfKeyHeld(VirtualKey.Menu))
        {
            return;
        }
        // In the search box, only those that do nothing in a single line.
        bool typing = args.OriginalSource is TextBox;
        bool control = PdfKeyHeld(VirtualKey.Control), shift = PdfKeyHeld(VirtualKey.Shift);
        // A little of what was read stays in view.
        double page = Math.Max(PdfKeyStep, _pdfScroll.ViewportHeight * 0.88);
        switch (args.Key)
        {
            case VirtualKey.Down or VirtualKey.Up when !control && !shift:
                GlidePdf(0, args.Key == VirtualKey.Down ? PdfKeyStep : -PdfKeyStep);
                break;
            case VirtualKey.PageDown or VirtualKey.PageUp when !control && !shift:
                GlidePdf(0, args.Key == VirtualKey.PageDown ? page : -page);
                break;
            // On a button, Space presses it.
            case VirtualKey.Space when !control && args.OriginalSource is ScrollViewer:
                GlidePdf(0, shift ? -page : page);
                break;
            case VirtualKey.Right or VirtualKey.Left when !typing && !control && !shift
                && _pdfScroll.ScrollableWidth > 0 && (args.OriginalSource is not Control || args.OriginalSource is ScrollViewer):
                GlidePdf(args.Key == VirtualKey.Right ? PdfKeyStep : -PdfKeyStep, 0);
                break;
            // At once: the pages between would only flash by.
            case VirtualKey.Home or VirtualKey.End when !typing && !shift:
                TakePdf();
                _pdfScroll.ChangeView(null, args.Key == VirtualKey.Home ? 0 : _pdfScroll.ScrollableHeight, null, true);
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    /// <summary>On by so much, from where the pages are being sent already: a
    /// key held down is one even movement.</summary>
    private void GlidePdf(double x, double y)
    {
        _pdfAimed = -1;
        var here = new Windows.Foundation.Point(_pdfScroll.HorizontalOffset, _pdfScroll.VerticalOffset);
        Windows.Foundation.Point from = _pdfGliding ? _pdfGlideTo : here;
        _pdfGlideTo = new Windows.Foundation.Point(
            Math.Clamp(from.X + x, 0, _pdfScroll.ScrollableWidth),
            Math.Clamp(from.Y + y, 0, _pdfScroll.ScrollableHeight));
        if (!Motion.Enabled)
        {
            _pdfScroll.ChangeView(_pdfGlideTo.X, _pdfGlideTo.Y, null, true);
            return;
        }
        if (!_pdfGliding)
        {
            BeginPdfGlide(here);
        }
    }

    private void BeginPdfGlide(Windows.Foundation.Point from)
    {
        _pdfGliding = true;
        _pdfGlideAt = from;
        _pdfGlideLast = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += PdfGlideTick;
    }

    /// <summary>The page asked for that is being gone to, or was; -1 once the
    /// pages were moved otherwise.</summary>
    private int _pdfAimed = -1;

    /// <summary>The reader's hand is on the pages.</summary>
    private void TakePdf()
    {
        StopPdfGlide();
        _pdfAimed = -1;
    }

    /// <summary>To the top of a page: gliding, the last stretch of it only
    /// when it is far.</summary>
    private void GoToPdfPage(int page)
    {
        if (page < 0 || page >= _pdfViews.Count)
        {
            return;
        }
        StopPdfGlide();
        double to = Math.Clamp(PdfPageTops()[page] - PdfPageGap, 0, _pdfScroll.ScrollableHeight);
        double from = _pdfScroll.VerticalOffset, stretch = _pdfScroll.ViewportHeight;
        if (Math.Abs(to - from) > 3 * stretch)
        {
            from = to + (to > from ? -stretch : stretch);
        }
        _pdfAimed = page;
        ShowPdfPageNumber();
        if (!Motion.Enabled)
        {
            _pdfScroll.ChangeView(null, to, null, true);
            return;
        }
        double across = _pdfScroll.HorizontalOffset;
        _pdfGlideTo = new Windows.Foundation.Point(across, to);
        BeginPdfGlide(new Windows.Foundation.Point(across, Math.Clamp(from, 0, _pdfScroll.ScrollableHeight)));
    }

    private void PdfGlideTick(object? sender, object e)
    {
        if (!_pdfOpen || _pdfViews.Count == 0 || _pdfDragging)
        {
            StopPdfGlide();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double passed = Math.Clamp((now - _pdfGlideLast) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _pdfGlideLast = now;
        double left = Math.Exp(-PdfGlideRate * passed);
        double x = _pdfGlideTo.X - ((_pdfGlideTo.X - _pdfGlideAt.X) * left);
        double y = _pdfGlideTo.Y - ((_pdfGlideTo.Y - _pdfGlideAt.Y) * left);
        if (Math.Abs(_pdfGlideTo.X - x) < 0.5 && Math.Abs(_pdfGlideTo.Y - y) < 0.5)
        {
            StopPdfGlide();
            _pdfScroll.ChangeView(_pdfGlideTo.X, _pdfGlideTo.Y, null, true);
            return;
        }
        _pdfGlideAt = new Windows.Foundation.Point(x, y);
        _pdfScroll.ChangeView(x, y, null, true);
    }

    private void StopPdfGlide()
    {
        if (_pdfGliding)
        {
            _pdfGliding = false;
            CompositionTarget.Rendering -= PdfGlideTick;
        }
    }
}
