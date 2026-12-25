using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Middle-click scrolling in a chat, as in a browser: press the wheel and
/// move the pointer away; the further it is, the faster the chat scrolls.
/// Held and dragged, it stops on release; clicked, it runs until the next
/// click or Esc.
/// </summary>
public sealed partial class MainWindow
{
    private Popup? _autoScrollMark;
    /// <summary>Stepping every frame the screen draws (a timer's 16 ms was
    /// 60 steps a second, a judder on faster screens).</summary>
    private bool _autoScrollStepping;
    private Point _autoScrollAnchor;
    private Point _autoScrollPointer;
    private bool _autoScrolling;
    /// <summary>The pointer moved while the wheel was held: release stops.</summary>
    private bool _autoScrollDragged;
    private long _autoScrollTicks;
    private double _autoScrollOffset;

    /// <summary>Pixels from the anchor before scrolling starts.</summary>
    private const double AutoScrollDeadZone = 12;

    private void BuildAutoScroll()
    {
        MessageList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(AutoScroll_Pressed), true);
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
        {
            if (_autoScrolling)
            {
                _autoScrollPointer = args.GetCurrentPoint(null).Position;
                if (Distance(_autoScrollPointer, _autoScrollAnchor) > AutoScrollDeadZone)
                {
                    _autoScrollDragged = true;
                }
            }
        }), true);
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, args) =>
        {
            // Held and dragged: letting go stops. Just clicked: keeps going.
            if (_autoScrolling && _autoScrollDragged
                && args.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
            {
                StopAutoScroll();
            }
        }), true);
    }

    private void AutoScroll_Pressed(object sender, PointerRoutedEventArgs args)
    {
        PointerPoint point = args.GetCurrentPoint(null);
        if (_autoScrolling)
        {
            // Any click stops it.
            StopAutoScroll();
            args.Handled = true;
            return;
        }
        if (!point.Properties.IsMiddleButtonPressed || _messageScroll is null || _open is null)
        {
            return;
        }
        args.Handled = true;
        StopWheelScroll();
        StopEndGlide();
        _autoScrollAnchor = point.Position;
        _autoScrollPointer = point.Position;
        _autoScrollDragged = false;
        _autoScrolling = true;
        _autoScrollOffset = _messageScroll.VerticalOffset;
        ShowAutoScrollMark();
        _autoScrollTicks = Stopwatch.GetTimestamp();
        if (!_autoScrollStepping)
        {
            _autoScrollStepping = true;
            CompositionTarget.Rendering += AutoScrollFrame;
        }
    }

    private void AutoScrollFrame(object? sender, object e) => AutoScrollStep();

    private void AutoScrollStep()
    {
        if (!_autoScrolling || _messageScroll is null)
        {
            StopAutoScroll();
            return;
        }
        long nowTicks = Stopwatch.GetTimestamp();
        double seconds = Math.Min((nowTicks - _autoScrollTicks) / (double)Stopwatch.Frequency, 0.1);
        _autoScrollTicks = nowTicks;
        double away = _autoScrollPointer.Y - _autoScrollAnchor.Y;
        if (Math.Abs(away) <= AutoScrollDeadZone)
        {
            return;
        }
        // Re-sync if prepending older messages shifted the scroll position.
        double actual = _messageScroll.VerticalOffset;
        if (Math.Abs(actual - _autoScrollOffset) > 2.0)
        {
            _autoScrollOffset = actual;
        }
        // Speed grows faster than the distance: small moves read, large
        // ones fly through the history (pixels per second).
        double beyond = Math.Abs(away) - AutoScrollDeadZone;
        double speed = Math.Min(beyond * 6 + beyond * beyond * 0.15, 20000) * Math.Sign(away);
        _autoScrollOffset = Math.Clamp(_autoScrollOffset + speed * seconds, 0, _messageScroll.ScrollableHeight);
        _messageScroll.ChangeView(null, _autoScrollOffset, null, true);
    }

    private void ShowAutoScrollMark()
    {
        if (_autoScrollMark is null)
        {
            var mark = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
                BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new FontIcon { Glyph = "", FontSize = 9 },
                        new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 1, 0, 1), Background = Res<Brush>("TextFillColorPrimaryBrush") },
                        new FontIcon { Glyph = "", FontSize = 9 },
                    },
                },
            };
            _autoScrollMark = new Popup { Child = mark, IsHitTestVisible = false };
        }
        _autoScrollMark.XamlRoot = Root.XamlRoot;
        _autoScrollMark.HorizontalOffset = _autoScrollAnchor.X - 16;
        _autoScrollMark.VerticalOffset = _autoScrollAnchor.Y - 16;
        _autoScrollMark.IsOpen = true;
    }

    private void StopAutoScroll()
    {
        if (_autoScrolling)
        {
            // Where it stopped is where the reader is.
            _readerMovedAt = DateTime.UtcNow;
        }
        _autoScrolling = false;
        if (_autoScrollStepping)
        {
            _autoScrollStepping = false;
            CompositionTarget.Rendering -= AutoScrollFrame;
        }
        if (_autoScrollMark is not null)
        {
            _autoScrollMark.IsOpen = false;
        }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
