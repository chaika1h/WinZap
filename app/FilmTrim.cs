using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI;

namespace WinZap;

/// <summary>
/// A video's frames in a strip, with where it is on them and a grip at each
/// end of what is sent of it. A grip is dragged, or moved by the arrow keys a
/// tenth of a second at a time; anywhere else on the strip is a moment to go
/// to. Where only so many seconds can be taken (a GIF), a grip pushed further
/// takes the other along. Only times are kept here: whoever plays the video
/// is told of them.
/// </summary>
internal sealed class FilmTrim
{
    private const double GripWide = 13, High = 44, Rail = 2.5;
    /// <summary>How far beside a grip it is still taken hold of.</summary>
    private const double Near = 9;

    private static readonly SolidColorBrush Veil = new(Color.FromArgb(0xA6, 0, 0, 0));

    private enum Part
    {
        None,
        Start,
        End,
        Head,
    }

    private readonly Grid _strip, _frames;
    private readonly Border _before, _after, _between, _head, _tip;
    private readonly TextBlock _tipWords;
    private readonly ContentControl _startGrip, _endGrip;
    private double _seconds = 1, _shortest;
    private Part _held, _lastHeld;
    private int _filling;

    public FilmTrim()
    {
        _frames = new Grid
        {
            Margin = new Thickness(GripWide, 0, GripWide, 0),
            CornerRadius = new CornerRadius(3),
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            IsHitTestVisible = false,
        };
        _before = Piece(Veil);
        _after = Piece(Veil);
        _between = Piece(null);
        _between.BorderBrush = Theme.Brush("AccentFillColorDefaultBrush");
        _startGrip = Grip(Strings.T("Where it starts"), new CornerRadius(6, 0, 0, 6), Part.Start);
        _endGrip = Grip(Strings.T("Where it ends"), new CornerRadius(0, 6, 6, 0), Part.End);
        _head = new Border
        {
            Width = 4,
            Height = High - 4,
            Padding = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)),
            IsHitTestVisible = false,
            Child = new Border { CornerRadius = new CornerRadius(1), Background = new SolidColorBrush(Microsoft.UI.Colors.White) },
        };
        Canvas.SetTop(_head, 2);
        _tipWords = new TextBlock { FontSize = 12, Foreground = Theme.Brush("TextFillColorPrimaryBrush") };
        _tip = new Border
        {
            Padding = new Thickness(8, 3, 8, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("SolidBackgroundFillColorQuarternaryBrush"),
            BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) },
            IsHitTestVisible = false,
            Child = _tipWords,
        };
        _strip = new Grid
        {
            Height = High,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            ManipulationMode = ManipulationModes.None,
            Children = { _frames, new Canvas { Children = { _before, _after, _between, _startGrip, _endGrip, _head, _tip } } },
        };
        Cursors.Clickable(_strip);
        _strip.SizeChanged += (_, _) => Place();
        _strip.PointerPressed += Pressed;
        _strip.PointerMoved += Dragged;
        _strip.PointerReleased += (_, args) => LetGo(args.Pointer);
        _strip.PointerCanceled += (_, args) => LetGo(args.Pointer);
        _strip.PointerCaptureLost += (_, _) => LetGo(null);
    }

    public Grid View => _strip;

    /// <summary>What is sent of it, in seconds.</summary>
    public double Start { get; private set; }

    public double End { get; private set; }

    /// <summary>Where it is.</summary>
    public double At { get; private set; }

    /// <summary>A part of it is held: the video stands still and shows the
    /// moment under the hand.</summary>
    public bool Held => _held != Part.None;

    /// <summary>One of the grips has the keyboard and the arrows are its:
    /// not after a click between them, which is about where it is.</summary>
    public bool GripHasKeys => Has(_startGrip) || Has(_endGrip);

    private bool Has(ContentControl grip) =>
        grip.FocusState == FocusState.Keyboard || (grip.FocusState != FocusState.Unfocused && _lastHeld != Part.Head);

    /// <summary>The moment to show.</summary>
    public event Action<double>? Seek;

    /// <summary>What is sent of it changed.</summary>
    public event Action? Changed;

    /// <summary>A part of it was taken hold of.</summary>
    public event Action? Taken;

    // --- what it shows -------------------------------------------------------------

    /// <param name="longest">The most seconds that can be taken of it.</param>
    /// <param name="cut">Whether it is long enough to take a part of.</param>
    public void Put(double seconds, double start, double end, double longest, bool cut)
    {
        _seconds = Math.Max(0.1, seconds);
        _shortest = Math.Min(VideoEditor.MinTrimSeconds, _seconds);
        Start = Math.Clamp(start, 0, _seconds - _shortest);
        End = Math.Clamp(end, Start + _shortest, _seconds);
        Longest = longest;
        At = Math.Clamp(At, Start, End);
        _startGrip.Visibility = _endGrip.Visibility = _between.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;
        Place();
    }

    /// <summary>The most seconds that can be taken: with more taken now, the
    /// end comes nearer.</summary>
    public double Longest { get; private set; } = double.PositiveInfinity;

    /// <summary>Where it is now, by whoever plays it.</summary>
    public void To(double seconds)
    {
        At = Math.Clamp(seconds, 0, _seconds);
        PlaceHead();
    }

    /// <summary>Its frames when they come; until then its first one, dimmed,
    /// all along it.</summary>
    public async void Fill(Task<List<BitmapImage>> coming, ImageSource? first)
    {
        int mine = ++_filling;
        _frames.Children.Clear();
        Grid? waiting = null;
        if (!coming.IsCompletedSuccessfully && first is not null)
        {
            waiting = Row(Enumerable.Repeat(first, 10).ToArray(), 0.45);
            _frames.Children.Add(waiting);
        }
        try
        {
            List<BitmapImage> pictures = await coming;
            if (mine != _filling || pictures.Count == 0)
            {
                return;
            }
            Grid row = Row(pictures, 1);
            _frames.Children.Add(row);
            if (waiting is not null)
            {
                Motion.FadeIn(row);
            }
        }
        catch (Exception)
        {
            // Only to tell the moments apart: it is trimmed without them too.
        }
    }

    private static Grid Row(IReadOnlyList<ImageSource> pictures, double opacity)
    {
        var row = new Grid { Opacity = opacity };
        for (int at = 0; at < pictures.Count; at++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var frame = new Border { Background = new ImageBrush { ImageSource = pictures[at], Stretch = Stretch.UniformToFill } };
            Grid.SetColumn(frame, at);
            row.Children.Add(frame);
        }
        return row;
    }

    // --- where everything is -------------------------------------------------------

    /// <summary>A second's width.</summary>
    private double Second => Math.Max(0, _strip.ActualWidth - (GripWide * 2)) / _seconds;

    private void Place()
    {
        double second = Second;
        if (second <= 0)
        {
            return;
        }
        double from = GripWide + (Start * second), to = GripWide + (End * second);
        Canvas.SetLeft(_before, GripWide);
        _before.Width = from - GripWide;
        Canvas.SetLeft(_after, to);
        _after.Width = Math.Max(0, _strip.ActualWidth - GripWide - to);
        Canvas.SetLeft(_between, from);
        _between.Width = Math.Max(0, to - from);
        _between.BorderThickness = new Thickness(0, Rail, 0, Rail);
        Canvas.SetLeft(_startGrip, from - GripWide);
        Canvas.SetLeft(_endGrip, to);
        PlaceHead();
    }

    private void PlaceHead() =>
        Canvas.SetLeft(_head, GripWide + (At * Second) - (_head.Width / 2));

    /// <summary>A moment with its tenth: "1:04,5".</summary>
    public static string Clock(double seconds)
    {
        int tenths = (int)Math.Round(Math.Max(0, seconds) * 10);
        string separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        return tenths >= 36000
            ? string.Format(CultureInfo.CurrentCulture, "{0}:{1:00}:{2:00}{3}{4}", tenths / 36000, tenths / 600 % 60, tenths / 10 % 60, separator, tenths % 10)
            : string.Format(CultureInfo.CurrentCulture, "{0}:{1:00}{2}{3}", tenths / 600, tenths / 10 % 60, separator, tenths % 10);
    }

    // --- taking hold of it --------------------------------------------------------

    private Part Under(double x)
    {
        if (_startGrip.Visibility != Visibility.Visible)
        {
            return Part.Head;
        }
        double fromStart = Math.Abs(x - (GripWide + (Start * Second) - (GripWide / 2)));
        double fromEnd = Math.Abs(x - (GripWide + (End * Second) + (GripWide / 2)));
        double reach = (GripWide / 2) + Near;
        return Math.Min(fromStart, fromEnd) > reach ? Part.Head
            : fromStart < fromEnd ? Part.Start
            : Part.End;
    }

    private void Pressed(object sender, PointerRoutedEventArgs args)
    {
        PointerPoint point = args.GetCurrentPoint(_strip);
        if (Held || !point.Properties.IsLeftButtonPressed || Second <= 0 || !_strip.CapturePointer(args.Pointer))
        {
            return;
        }
        _held = _lastHeld = Under(point.Position.X);
        // The keyboard comes along, out of the caption: the arrows are for
        // the video now, and Space plays it.
        (_held == Part.End ? _endGrip : _startGrip).Focus(FocusState.Pointer);
        Taken?.Invoke();
        if (_held == Part.Head)
        {
            Go(point.Position.X);
        }
        ShowTip();
        args.Handled = true;
    }

    private void Dragged(object sender, PointerRoutedEventArgs args)
    {
        double x = args.GetCurrentPoint(_strip).Position.X;
        if (Held)
        {
            Go(x);
            ShowTip();
            args.Handled = true;
        }
        else if (Under(x) == Part.Head)
        {
            Cursors.Set(_strip, true);
        }
        else
        {
            Cursors.Resize(_strip);
        }
    }

    private void LetGo(Pointer? pointer)
    {
        if (!Held)
        {
            return;
        }
        _held = Part.None;
        _tip.Opacity = 0;
        if (pointer is not null)
        {
            _strip.ReleasePointerCapture(pointer);
        }
    }

    private void Go(double x)
    {
        // A grip is held by its middle, half its width from the moment it is at.
        double hand = _held switch { Part.Start => GripWide / 2, Part.End => -GripWide / 2, _ => 0 };
        double moment = Math.Clamp((x + hand - GripWide) / Second, 0, _seconds);
        if (_held == Part.Head)
        {
            To(moment);
            Seek?.Invoke(At);
        }
        else
        {
            Move(_held, moment);
        }
    }

    private void Move(Part which, double moment)
    {
        if (which == Part.Start)
        {
            Start = Math.Clamp(moment, 0, End - _shortest);
            End = Math.Min(End, Start + Longest);
        }
        else
        {
            End = Math.Clamp(moment, Start + _shortest, _seconds);
            Start = Math.Max(Start, End - Longest);
        }
        At = which == Part.Start ? Start : End;
        Place();
        Changed?.Invoke();
        Seek?.Invoke(At);
    }

    /// <summary>It starts, or ends, where it is now.</summary>
    public void StartHere() => Move(Part.Start, At);

    public void EndHere() => Move(Part.End, At);

    /// <summary>To a moment, by a key.</summary>
    public void Step(double to)
    {
        To(to);
        Seek?.Invoke(At);
    }

    private void ShowTip()
    {
        _tipWords.Text = Clock(At);
        _tip.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double middle = GripWide + (At * Second) + (_held switch { Part.Start => -GripWide / 2, Part.End => GripWide / 2, _ => 0 });
        Canvas.SetLeft(_tip, Math.Round(middle - (_tip.DesiredSize.Width / 2)));
        Canvas.SetTop(_tip, -6 - _tip.DesiredSize.Height);
        _tip.Opacity = 1;
    }

    // --- its pieces -----------------------------------------------------------------

    private static Border Piece(Brush? ground) => new() { Height = High, Background = ground, IsHitTestVisible = false };

    private ContentControl Grip(string name, CornerRadius corners, Part which)
    {
        var grip = new ContentControl
        {
            Width = GripWide,
            Height = High,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            Content = new Border
            {
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                CornerRadius = corners,
                Child = new Border
                {
                    Width = 2,
                    Height = 16,
                    CornerRadius = new CornerRadius(1),
                    Background = Theme.Brush("TextOnAccentFillColorPrimaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        AutomationProperties.SetName(grip, name);
        grip.KeyDown += (_, args) =>
        {
            double step = args.Key switch { VirtualKey.Left => -0.1, VirtualKey.Right => 0.1, _ => 0 };
            if (step != 0)
            {
                Move(which, (which == Part.Start ? Start : End) + step);
                args.Handled = true;
            }
        };
        return grip;
    }
}
