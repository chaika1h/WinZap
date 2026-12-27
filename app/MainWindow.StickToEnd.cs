using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// The chat keeps to its newest message as WhatsApp's does: while the reader
/// is at the end it stays there, as messages come and pictures take their
/// size; once they scroll up nothing pulls them back down (a new message
/// counts on the round button instead). Older and newer messages load when
/// the scrollbar is let go, not under a held thumb, where every batch moved
/// the thumb away from the pointer and the chat jumped.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Within this of the end, the reader is at the end.</summary>
    private const double EndSlack = 40;

    /// <summary>Pixels scrolled per standard mouse-wheel notch (120 delta),
    /// keeping wheel scrolling predictable so dates aren't skipped.</summary>
    private const double WheelStepPx = 96;

    /// <summary>Maximum queued wheel lookahead as a multiple of viewport height.</summary>
    private const double WheelMaxQueueFactor = 1.6;

    /// <summary>Exponential smoothing rate (per second) for smooth mouse-wheel scrolling.</summary>
    private const double WheelDecayRate = 16.0;

    /// <summary>The same for a wheel that turns in small steps (a touchpad
    /// that says it is a wheel, a free-spinning mouse): its steps are even
    /// already, and following them slowly felt like dragging the chat by a
    /// rubber band.</summary>
    private const double FineDecayRate = 45.0;

    /// <summary>The list follows its end as it grows.</summary>
    private bool _stickToEnd = true;

    /// <summary>The scrollbar's thumb (or arrows, or track) is held.</summary>
    private bool _thumbHeld;

    /// <summary>A touch or touchpad pan is under way.</summary>
    private bool _manipulating;

    /// <summary>A smooth mouse-wheel scroll animation is in progress.</summary>
    private bool _wheelAnimating;
    private double _wheelCurrent;
    private double _wheelTarget;
    private long _wheelLastTicks;
    private double _wheelRate = WheelDecayRate;
    /// <summary>The list's length as the last step of the glide saw it.</summary>
    private double _wheelExtent;

    /// <summary>Last visible row range passed to LoadNearRows, avoiding redundant
    /// per-frame work while scrolling through the same messages.</summary>
    private int _lastNearFirst = -1;
    private int _lastNearLast = -1;
    private int _lastNearCount = -1;

    /// <summary>The last wheel turn or release over the list.</summary>
    private DateTime _readerMovedAt;

    /// <summary>Counts the wheel's turns, keys and presses that move the list:
    /// a jump on its way sees by it that the reader took over.</summary>
    private int _readerTook;

    /// <summary>The reader is moving the list: what it shows is theirs.</summary>
    private bool ReaderScrolling =>
        _thumbHeld || _manipulating || _autoScrolling || _wheelAnimating || _endGlide || (DateTime.UtcNow - _readerMovedAt).TotalMilliseconds < 600;

    /// <summary>The down button's glide to the newest message is on.</summary>
    private bool _endGlide;
    private bool _endGlideJumping;
    private double _endGlideTarget = -1;
    private DispatcherTimer? _endGlideWait;

    /// <summary>The longest the down button's glide is waited for before the
    /// list is put at its end as it stands.</summary>
    private static readonly TimeSpan EndGlideWait = TimeSpan.FromMilliseconds(1500);

    private static bool AtEnd(ScrollViewer scroll) => scroll.ScrollableHeight - scroll.VerticalOffset < EndSlack;

    /// <summary>Called once the list's scroller is found.</summary>
    private void WatchReader(ScrollViewer scroll)
    {
        // The rows' real heights, a picture that came, a reaction, the typing
        // dots, a taller message box: the end moves, and the list with it.
        scroll.RegisterPropertyChangedCallback(ScrollViewer.ExtentHeightProperty, (_, _) => ExtentChanged());
        scroll.RegisterPropertyChangedCallback(ScrollViewer.ViewportHeightProperty, (_, _) => ExtentChanged());
        WatchRows();
        // Intercept discrete mouse-wheel ticks inside ScrollContentPresenter
        // (before ScrollViewer's large viewport-percentage jumps) for smooth,
        // consistent pixel scrolling; precision touchpads continue via DirectManipulation.
        UIElement wheelHost = Descendant<ScrollContentPresenter>(scroll) ?? (scroll.Content as UIElement) ?? scroll;
        wheelHost.PointerWheelChanged += OnMessageWheel;
        scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) =>
        {
            CloseHeldFlyout();
            StopEndGlide();
            _readerTook++;
            _readerMovedAt = DateTime.UtcNow;
        }), true);
        // Page Up, the arrows, Home and End with the list focused.
        scroll.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) =>
        {
            StopWheelScroll();
            StopEndGlide();
            _readerTook++;
            _readerMovedAt = DateTime.UtcNow;
        }), true);
        scroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            // The reader's hand on the list (a touch, the scrollbar) takes
            // it from the down button's glide.
            StopEndGlide();
            if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            {
                _readerTook++;
            }
            if (InScrollBar(args.OriginalSource as DependencyObject, scroll))
            {
                _readerTook++;
                StopWheelScroll();
                _thumbHeld = true;
                _readerMovedAt = DateTime.UtcNow;
            }
        }), true);
        scroll.DirectManipulationStarted += (_, _) =>
        {
            StopWheelScroll();
            _manipulating = true;
        };
        scroll.DirectManipulationCompleted += (_, _) =>
        {
            _manipulating = false;
            // The down button's own glide (which may come as a manipulation
            // too) isn't the reader's: it ends at the end, kept there.
            if (_endGlide)
            {
                EndGlideArrived(scroll);
                return;
            }
            _readerMovedAt = DateTime.UtcNow;
            ReaderSettled(scroll);
        };
        // Wherever the pointer is let go: the thumb follows it out of the list.
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => ThumbLetGo()), true);
        Root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => ThumbLetGo()), true);
        // If the button was released outside the window, clear _thumbHeld on the first move back.
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
        {
            if (_thumbHeld && !args.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
            {
                ThumbLetGo();
            }
        }), true);
    }

    /// <summary>The panel the list's rows are in, as last seen: it gets
    /// another when they are dropped.</summary>
    private Panel? _rowsPanel;

    private void WatchRows()
    {
        if (MessageList.ItemsPanelRoot is Panel panel && !ReferenceEquals(panel, _rowsPanel))
        {
            _rowsPanel = panel;
            panel.SizeChanged += (_, _) => ExtentChanged();
            MakeRowsAhead();
        }
    }

    /// <summary>The rows the list made, let go of while nobody looks. Emptied,
    /// it keeps them for the next chat, which opens the sooner for it, with
    /// all that is in them; they only go with the panel they are in.</summary>
    private void DropRows()
    {
        if (_open is not null || ShownMessages.Count > 0 || MessageList.ItemsPanelRoot is not Panel { Children.Count: > 0 })
        {
            return;
        }
        ItemsPanelTemplate own = MessageList.ItemsPanel;
        Visibility chatView = ChatView.Visibility;
        Visibility chatColumn = ChatColumn.Visibility;
        Visibility conversation = ConversationView.Visibility;
        try
        {
            // Hidden (or under a hidden pane, as in Calls/Settings or narrow mode), it isn't laid out.
            ChatView.Visibility = Visibility.Visible;
            ChatColumn.Visibility = Visibility.Visible;
            ConversationView.Visibility = Visibility.Visible;
            MessageList.ClearValue(ItemsControl.ItemsPanelProperty);
            MessageList.UpdateLayout();
            MessageList.ItemsPanel = own;
            MessageList.UpdateLayout();
        }
        finally
        {
            ConversationView.Visibility = conversation;
            ChatColumn.Visibility = chatColumn;
            ChatView.Visibility = chatView;
        }
        WatchRows();
    }

    private DispatcherTimer? _thumbLoadTimer;

    private void OnMessageWheel(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse
            || args.KeyModifiers != VirtualKeyModifiers.None
            || _messageScroll is not ScrollViewer scroll
            || scroll.ScrollableHeight <= 0)
        {
            return;
        }
        PointerPointProperties props = args.GetCurrentPoint(scroll).Properties;
        if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0)
        {
            return;
        }
        if (_thumbHeld && !props.IsLeftButtonPressed)
        {
            _thumbHeld = false;
            _thumbLoadTimer?.Stop();
        }
        args.Handled = true;
        StopEndGlide();
        StopAutoScroll();
        _readerMovedAt = DateTime.UtcNow;
        double current = scroll.VerticalOffset;
        double step = -(props.MouseWheelDelta / 120.0) * WheelStepPx;
        if (!_wheelAnimating || (Math.Sign(step) != Math.Sign(_wheelTarget - current) && Math.Abs(_wheelTarget - current) > 1))
        {
            _wheelCurrent = current;
            _wheelTarget = current;
        }
        _wheelRate = props.MouseWheelDelta % 120 == 0 ? WheelDecayRate : FineDecayRate;
        double maxQueue = Math.Max(scroll.ViewportHeight * WheelMaxQueueFactor, 480);
        _wheelTarget = Math.Clamp(
            _wheelTarget + step,
            Math.Max(0, current - maxQueue),
            Math.Min(scroll.ScrollableHeight, current + maxQueue));
        if (Math.Abs(_wheelTarget - current) < 0.5)
        {
            // At an end already: nowhere to go.
            return;
        }
        if (!_wheelAnimating)
        {
            _wheelAnimating = true;
            _wheelCurrent = current;
            _wheelExtent = scroll.ExtentHeight;
            _wheelLastTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += WheelTick;
        }
    }

    private void WheelTick(object? sender, object e)
    {
        if (!_wheelAnimating || _messageScroll is not ScrollViewer scroll
            || _thumbHeld || _manipulating || _autoScrolling || _open is null)
        {
            StopWheelScroll();
            return;
        }
        long nowTicks = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((nowTicks - _wheelLastTicks) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _wheelLastTicks = nowTicks;
        _readerMovedAt = DateTime.UtcNow;
        // The list moved what it shows by itself, more than a rounding: rows
        // above turned out taller or shorter than guessed. Where the glide
        // goes moves along: left where it was, it was suddenly further or
        // nearer, and the chat lurched.
        double actual = scroll.VerticalOffset;
        double extent = scroll.ExtentHeight;
        if (Math.Abs(actual - _wheelCurrent) > 2.0)
        {
            if (Math.Abs(extent - _wheelExtent) > 0.5)
            {
                _wheelTarget += actual - _wheelCurrent;
            }
            _wheelCurrent = actual;
        }
        _wheelExtent = extent;
        _wheelTarget = Math.Clamp(_wheelTarget, 0, scroll.ScrollableHeight);
        double remaining = _wheelTarget - _wheelCurrent;
        if (Math.Abs(remaining) < 0.5)
        {
            if (Math.Abs(_wheelTarget - actual) > 0.05)
            {
                scroll.ChangeView(null, _wheelTarget, null, true);
            }
            StopWheelScroll();
            ReaderSettled(scroll);
            return;
        }
        _wheelCurrent += remaining * (1.0 - Math.Exp(-_wheelRate * dt));
        scroll.ChangeView(null, _wheelCurrent, null, true);
    }

    /// <summary>The wheel's glide is over.</summary>
    private void StopWheelScroll()
    {
        if (!_wheelAnimating)
        {
            return;
        }
        _wheelAnimating = false;
        CompositionTarget.Rendering -= WheelTick;
    }

    /// <summary>The down button: a glide to the newest message. It is aimed
    /// at the end as the list guesses it, and again each time the list
    /// measures it anew (rows made on the way), so it stops at the newest
    /// message: aimed once, it went past the real end into nothing (the
    /// guess too long) and came back, or the list jumped there under it.
    /// From far back most of the way is gone at once, as rows passed at
    /// that speed would only flash by unmade; the last screens glide.</summary>
    private void GlideToEnd(ScrollViewer scroll)
    {
        StopEndGlide();
        _stickToEnd = true;
        _readerMovedAt = DateTime.MinValue;
        double far = scroll.ScrollableHeight - scroll.VerticalOffset;
        if (far < 0.5)
        {
            KeepAtEnd(scroll);
            return;
        }
        _endGlide = true;
        if (_endGlideWait is null)
        {
            _endGlideWait = new DispatcherTimer { Interval = EndGlideWait };
            _endGlideWait.Tick += (_, _) => EndGlideArrived(scroll);
        }
        _endGlideWait.Start();
        if (far > scroll.ViewportHeight * 3)
        {
            _endGlideJumping = true;
            scroll.ChangeView(null, scroll.ScrollableHeight - scroll.ViewportHeight * 2, null, true);
            // Once the rows there are made and the end measured again.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _endGlideJumping = false;
                if (_endGlide)
                {
                    _endGlideTarget = scroll.ScrollableHeight;
                    scroll.ChangeView(null, _endGlideTarget, null, false);
                }
            });
            return;
        }
        _endGlideTarget = scroll.ScrollableHeight;
        scroll.ChangeView(null, _endGlideTarget, null, false);
    }

    /// <summary>The list measured anew during the down button's glide: aimed
    /// again at the end as it is now (where it was going, nothing changes).</summary>
    private void AimEndGlide(ScrollViewer scroll)
    {
        if (_endGlide && !_endGlideJumping)
        {
            double end = scroll.ScrollableHeight;
            if (Math.Abs(end - _endGlideTarget) > 0.5 && Math.Abs(end - scroll.VerticalOffset) > 0.5)
            {
                _endGlideTarget = end;
                scroll.ChangeView(null, end, null, false);
            }
        }
    }

    /// <summary>The down button's glide got there (or was waited for long
    /// enough): at the end, and kept there.</summary>
    private void EndGlideArrived(ScrollViewer scroll)
    {
        if (!_endGlide)
        {
            return;
        }
        StopEndGlide();
        _stickToEnd = !_moreNewer;
        _readerMovedAt = DateTime.MinValue;
        KeepAtEnd(scroll);
        LoadNearEdges(scroll);
        UpdateDownButton();
        PlaceTyping();
    }

    private void StopEndGlide()
    {
        _endGlide = false;
        _endGlideJumping = false;
        _endGlideTarget = -1;
        _endGlideWait?.Stop();
    }

    private void InvalidateNearRows()
    {
        _lastNearFirst = -1;
        _lastNearLast = -1;
        _lastNearCount = -1;
    }

    private void ScheduleThumbNearLoad()
    {
        if (_thumbLoadTimer is null)
        {
            _thumbLoadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _thumbLoadTimer.Tick += (_, _) =>
            {
                _thumbLoadTimer.Stop();
                LoadNearRows(force: true);
            };
        }
        _thumbLoadTimer.Stop();
        _thumbLoadTimer.Start();
    }

    private static bool InScrollBar(DependencyObject? node, DependencyObject stop)
    {
        for (; node is not null && !ReferenceEquals(node, stop); node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollBar)
            {
                return true;
            }
        }
        return false;
    }

    private void ThumbLetGo()
    {
        if (!_thumbHeld)
        {
            return;
        }
        _thumbHeld = false;
        _thumbLoadTimer?.Stop();
        _readerMovedAt = DateTime.UtcNow;
        InvalidateNearRows();
        LoadNearRows(force: true);
        if (_messageScroll is ScrollViewer scroll)
        {
            ReaderSettled(scroll);
        }
    }

    /// <summary>The reader stopped where they are: the end holds them if
    /// they are there, and what is near the edges loads now.</summary>
    private void ReaderSettled(ScrollViewer scroll)
    {
        _stickToEnd = !_moreNewer && AtEnd(scroll);
        LoadNearEdges(scroll);
        UpdateDownButton();
        PlaceTyping();
    }

    /// <summary>A view change: the reader's moves decide whether the list
    /// keeps to its end; the list's own (rows measured, the end followed)
    /// don't. One that settles away from the end while the list keeps to it,
    /// with nobody scrolling, goes back to the end: the list moved itself
    /// (rows of a chat just opened measured late), and the chat showed older
    /// messages until the next reply put it right.</summary>
    private void ReaderViewChanged(ScrollViewer scroll, bool intermediate)
    {
        if (_rowsHeld)
        {
            return;
        }
        if (_endGlide && !intermediate && !_manipulating && AtEnd(scroll))
        {
            EndGlideArrived(scroll);
        }
        LoadNearRows();
        UpdateFloatingDay();
        if (ReaderScrolling)
        {
            ScrollWatch.Moved(
                _manipulating ? "touchpad" : _thumbHeld ? "thumb" : !_wheelAnimating ? "other" : _wheelRate == FineDecayRate ? "fine wheel" : "wheel",
                scroll.VerticalOffset);
            if (!_endGlide)
            {
                _stickToEnd = !_moreNewer && AtEnd(scroll);
            }
        }
        else if (!intermediate)
        {
            KeepAtEnd(scroll);
        }
        if (!_thumbHeld && !_manipulating)
        {
            LoadNearEdges(scroll);
        }
        PlaceTyping();
    }

    private bool _keepingAtEnd;

    /// <summary>To the end, when the list keeps to it and isn't there.</summary>
    private void KeepAtEnd(ScrollViewer scroll)
    {
        if (_keepingAtEnd || !_stickToEnd || _moreNewer || _jumpTo is not null || ReaderScrolling || Messages.Count == 0)
        {
            return;
        }
        double end = scroll.ScrollableHeight;
        if (end - scroll.VerticalOffset <= 0.5)
        {
            return;
        }
        _keepingAtEnd = true;
        try
        {
            scroll.ChangeView(null, end, null, true);
        }
        finally
        {
            _keepingAtEnd = false;
        }
    }

    private void LoadNearEdges(ScrollViewer scroll)
    {
        // Moved by the reader: asked for sooner. One flick of a touchpad goes
        // further than a screen, and nothing is put in while it runs: it
        // stopped dead at the top of what was loaded.
        double near = ReaderScrolling ? Math.Max(900, scroll.ViewportHeight * 2.5) : 900;
        if (scroll.VerticalOffset < near)
        {
            LoadOlder();
        }
        if (scroll.ScrollableHeight - scroll.VerticalOffset < near)
        {
            LoadNewer();
        }
    }

    /// <summary>The list grew or shrank: at its end, it stays at its end.</summary>
    private void ExtentChanged()
    {
        if (_rowsHeld || _messageScroll is not ScrollViewer scroll)
        {
            return;
        }
        WatchRows();
        LoadNearRows();
        AimEndGlide(scroll);
        KeepAtEnd(scroll);
        UpdateDownButton();
        PlaceTyping();
    }

    /// <summary>A message just added at the end, followed: once its row is
    /// laid out (measured, its picture sized), to the end again, and a moment
    /// later once more, unless the reader took the list meanwhile. Keeping to
    /// the end otherwise waits for a scroll the list thought still going (a
    /// wheel glide, the down button's), and a new message was left below.</summary>
    private void FollowNewest()
    {
        DateTime asked = DateTime.UtcNow;
        void Again()
        {
            if (_rowsHeld || _messageScroll is not ScrollViewer scroll || !_stickToEnd || _moreNewer || _jumpTo is not null
                || _thumbHeld || _manipulating || _readerMovedAt > asked)
            {
                return;
            }
            double end = Math.Max(0, scroll.ExtentHeight - scroll.ViewportHeight);
            if (end - scroll.VerticalOffset > 0.5)
            {
                SlideRows(() => scroll.ChangeView(null, end, null, true));
            }
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Again);
        foreach (int wait in new[] { 150, 450 })
        {
            Later(wait, Again);
        }
    }

    /// <summary>To the newest message, and kept there: to the end as the
    /// list now measures it, and again each time it measures more (rows
    /// made, pictures sized). Not by bringing the last row into view: that
    /// lands later, where the rows' guessed heights put it, after the list
    /// had already reached its end, and left a chat just opened a screen
    /// short of its newest message.</summary>
    private void ScrollToEnd()
    {
        StopWheelScroll();
        StopEndGlide();
        _stickToEnd = true;
        _readerMovedAt = DateTime.MinValue;
        ExtentChanged();
    }

    // --- rows made ahead, pictures only near the screen ---------------------------
    //
    // A ListView only averages the rows it has made: rows made far ahead
    // (the panel's cache, filled when the app is idle) give it their real
    // heights, so the list's length is the real one and dragging the thumb
    // or turning the wheel goes where it shows. The pictures in those rows
    // wait until they come near the screen, so making them ahead reads no
    // files and downloads nothing.

    /// <summary>Viewports of rows kept realized around the screen: modest so
    /// fast scrollbar drags realize the visible viewport in one pass instead of
    /// stalling on hundreds of cached containers.</summary>
    private const double RowsAhead = 2;

    /// <summary>Rows each side of the screen whose pictures are ready.</summary>
    private const int NearRows = 10;

    private void MakeRowsAhead()
    {
        if (MessageList.ItemsPanelRoot is ItemsStackPanel panel && Math.Abs(panel.CacheLength - RowsAhead) > 0.01)
        {
            panel.CacheLength = RowsAhead;
        }
    }

    /// <summary>Whether the message at <paramref name="index"/> is on screen
    /// or close to it. Before the list is first laid out: the newest ones,
    /// where a chat opens.</summary>
    private bool IsNearScreen(int index)
    {
        if (index < 0)
        {
            return false;
        }
        if (_rowsHeld || MessageList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0)
        {
            return index >= Messages.Count - NearRows * 2;
        }
        return index >= panel.FirstVisibleIndex - NearRows && index <= panel.LastVisibleIndex + NearRows;
    }

    /// <summary>The list moved or changed: the rows now near the screen get
    /// their pictures.</summary>
    private void LoadNearRows(bool force = false)
    {
        if (_thumbHeld && !force)
        {
            // While actively dragging the scrollbar thumb, defer image decodes
            // and LRU evictions until the thumb pauses or is released so layout
            // stays responsive and never stalls mid-drag.
            ScheduleThumbNearLoad();
            return;
        }
        if (_rowsHeld || MessageList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0)
        {
            return;
        }
        int first = panel.FirstVisibleIndex;
        int last = panel.LastVisibleIndex;
        int count = Messages.Count;
        if (!force && first == _lastNearFirst && last == _lastNearLast && count == _lastNearCount)
        {
            return;
        }
        _lastNearFirst = first;
        _lastNearLast = last;
        _lastNearCount = count;
        int from = Math.Max(0, first - NearRows);
        int to = Math.Min(count - 1, last + NearRows);
        for (int index = from; index <= to; index++)
        {
            MessageNear(Messages[index]);
        }
    }

    // --- a chat opens on its newest message, not on its way there ------------------
    //
    // A chat's rows are measured as they are made, so a chat just opened
    // reaches its end in steps, a frame each (the list guesses the rows'
    // heights, then corrects them): the messages moved up and down. The
    // list stays hidden while it settles, then fades in, at its end.

    /// <summary>The longest a chat with messages stays hidden to settle.</summary>
    private const double SettleMs = 220;
    /// <summary>The longest an empty one waits for the engine's messages.</summary>
    private const double SettleEmptyMs = 1000;

    private bool _settling;
    private int _settleFor;
    private DateTime _settleStarted;
    private double _settleExtent;
    private (int First, double FirstTop, double LastTop)? _settlePlaces;
    private int _settleSteady;
    /// <summary>The engine's messages for the chat on screen came.</summary>
    private bool _messagesCame;

    /// <summary>Hidden until the chat just opened sits at its end.</summary>
    private void HideUntilAtEnd()
    {
        _settleFor = _jumpGeneration;
        if (_rowsHeld)
        {
            // The chat being left stays in sight till then (ShowRows).
            _revealMotion?.Stop();
            _hiddenFor = _settleFor;
        }
        else
        {
            HideMessages(_settleFor);
        }
        RestartSettling();
        if (!_settling)
        {
            _settling = true;
            CompositionTarget.Rendering += SettleTick;
        }
    }

    /// <summary>The wait counted from now (rows just put in).</summary>
    private void RestartSettling()
    {
        _settleStarted = DateTime.UtcNow;
        _settleExtent = -1;
        _settlePlaces = null;
        _settleSteady = 0;
    }

    private void StopSettling()
    {
        if (_settling)
        {
            _settling = false;
            CompositionTarget.Rendering -= SettleTick;
        }
    }

    /// <summary>Each frame while hidden: shown once the rows on screen have
    /// stayed put at the list's end for a frame, or two while its length
    /// still changes (or the wait is over). The length alone kept a chat
    /// hidden the whole wait: rows made further up, out of sight, go on
    /// changing it long after the ones on screen have settled.</summary>
    private void SettleTick(object? sender, object e)
    {
        double waited = (DateTime.UtcNow - _settleStarted).TotalMilliseconds;
        if (_rowsHeld)
        {
            // The new chat's messages are on their way.
            if (waited > HoldMs)
            {
                ShowRows();
            }
            return;
        }
        // A jump took over (it hides and shows the list itself), or another
        // chat opened (and watches for itself).
        if (_hiddenFor != _settleFor || _jumpTo is not null || _open is null)
        {
            StopSettling();
            return;
        }
        bool done;
        if (Messages.Count == 0)
        {
            done = _messagesCame || waited > SettleEmptyMs;
        }
        else if (_messageScroll is ScrollViewer scroll && MessageList.ItemsPanelRoot is ItemsStackPanel panel)
        {
            var places = RowsAtEnd(scroll, panel);
            bool still = places is { } now && _settlePlaces is { } then && now.First == then.First
                && Math.Abs(now.FirstTop - then.FirstTop) < 0.5 && Math.Abs(now.LastTop - then.LastTop) < 0.5;
            _settleSteady = still ? _settleSteady + 1 : 0;
            bool sameLength = Math.Abs(scroll.ExtentHeight - _settleExtent) < 0.5;
            _settlePlaces = places;
            _settleExtent = scroll.ExtentHeight;
            done = _settleSteady >= (sameLength ? 1 : 2) || waited > SettleMs;
        }
        else
        {
            done = waited > SettleMs;
        }
        if (done)
        {
            StopSettling();
            ShowMessages(_settleFor);
        }
    }

    /// <summary>A new chat: it opens at its end, nothing held.</summary>
    private void ResetReader()
    {
        StopWheelScroll();
        StopEndGlide();
        _thumbLoadTimer?.Stop();
        HideFloatingDay(immediate: true);
        InvalidateNearRows();
        _stickToEnd = true;
        _thumbHeld = false;
        _manipulating = false;
        _readerMovedAt = DateTime.MinValue;
    }
}
