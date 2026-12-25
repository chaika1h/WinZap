using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.System;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Which seconds of a video go into a sticker: its frames in a strip with a
/// grip at each end of what is taken, play and sound beside it, and the
/// times under it. The grips are dragged, or moved by the arrow keys a tenth
/// of a second at a time; between them, all of it is. One pushed too far
/// from the other takes it along. Only times are kept here: whoever plays
/// the video is told of them.
/// </summary>
internal sealed class StickerTrim
{
    public const double Longest = 6;
    public const double Shortest = 1;

    private const double GripWide = 14, StripHigh = 48, Line = 2.5;
    private const int Frames = 7;

    private static readonly SolidColorBrush Veil = Theme.Paired(Color.FromArgb(0xB8, 0xFF, 0xFE, 0xFD), Color.FromArgb(0xB8, 0x1F, 0x1C, 0x1B));
    private static readonly SolidColorBrush GripGround = Theme.Paired(Color.FromArgb(0xFF, 0x33, 0x30, 0x2E), Color.FromArgb(0xFF, 0xF7, 0xF3, 0xF1));
    private static readonly SolidColorBrush GripInk = Theme.Paired(Color.FromArgb(0xC7, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x8C, 0, 0, 0));
    private static readonly SolidColorBrush TipGround = Theme.Paired(Color.FromArgb(0xFF, 0x2B, 0x28, 0x27), Color.FromArgb(0xFF, 0xF7, 0xF3, 0xF1));
    private static readonly SolidColorBrush TipInk = Theme.Paired(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0x1C, 0x1A, 0x19));

    /// <summary>What of it is held.</summary>
    private enum Part
    {
        None,
        Start,
        End,
        Middle,
    }

    private sealed record Grip(ContentControl View, Border Tip, TextBlock Words);

    private readonly Grid _strip;
    private readonly Grid _frames;
    private readonly Border _before, _after, _between;
    private readonly Grip _startGrip, _endGrip;
    private readonly Border _head;
    private readonly TranslateTransform _headAt = new();
    private readonly TextBlock _range = Small(), _length = Small();
    private readonly Button _play, _sound;
    private readonly Face _playFace, _soundFace;

    private double _seconds = 1, _shortest = Shortest, _longest = Longest;
    private double _at;
    private Part _held;
    private double _heldAt, _heldStart, _heldEnd;
    private CancellationTokenSource? _filling;

    public StickerTrim()
    {
        _frames = new Grid { Margin = new Thickness(GripWide, 0, GripWide, 0), CornerRadius = new CornerRadius(4), Background = Res<Brush>("SubtleFillColorSecondaryBrush") };
        for (int frame = 0; frame < Frames; frame++)
        {
            _frames.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        _before = new Border { Height = StripHigh, Background = Veil, CornerRadius = new CornerRadius(4, 0, 0, 4), IsHitTestVisible = false };
        _after = new Border { Height = StripHigh, Background = Veil, CornerRadius = new CornerRadius(0, 4, 4, 0), IsHitTestVisible = false };
        _between = new Border
        {
            Height = StripHigh,
            BorderBrush = GripGround,
            BorderThickness = new Thickness(0, Line, 0, Line),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        Cursors.Move(_between, true);
        _startGrip = MakeGrip(Strings.T("Where the sticker starts"), new CornerRadius(6, 0, 0, 6));
        _endGrip = MakeGrip(Strings.T("Where the sticker ends"), new CornerRadius(0, 6, 6, 0));
        _head = new Border
        {
            Width = 5,
            Height = StripHigh + 8,
            Padding = new Thickness(1),
            CornerRadius = new CornerRadius(2.5),
            Background = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false,
            RenderTransform = _headAt,
            Child = new Border { CornerRadius = new CornerRadius(1.5), Background = Theme.Brush("AccentFillColorDefaultBrush") },
        };
        Canvas.SetTop(_head, -4);
        _strip = new Grid { Height = StripHigh, ManipulationMode = ManipulationModes.None };
        _strip.Children.Add(_frames);
        _strip.Children.Add(new Canvas { Children = { _before, _after, _between, _startGrip.View, _endGrip.View, _head, _startGrip.Tip, _endGrip.Tip } });
        _strip.SizeChanged += (_, _) => Place();
        Held(_startGrip.View, Part.Start);
        Held(_endGrip.View, Part.End);
        Held(_between, Part.Middle);

        _playFace = new Face(FluentIcons.Pause, FluentIcons.Play);
        _soundFace = new Face(FluentIcons.Speaker, FluentIcons.SpeakerOff);
        _play = Beside(_playFace);
        _play.Click += (_, _) => PlayClicked?.Invoke();
        _sound = Beside(_soundFace);
        _sound.Click += (_, _) => SoundClicked?.Invoke();

        var under = new Grid { Padding = new Thickness(GripWide, 0, GripWide, 0), Children = { _range, _length } };
        _length.HorizontalAlignment = HorizontalAlignment.Right;
        View = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        View.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        View.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        View.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        View.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        View.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(_strip, 1);
        Grid.SetColumn(_sound, 2);
        Grid.SetColumn(under, 1);
        Grid.SetRow(under, 1);
        View.Children.Add(_play);
        View.Children.Add(under);
        View.Children.Add(_sound);
        // Last: the time over a grip lies over what is above the strip.
        View.Children.Add(_strip);
        Playing(true);
        Loud(true);
    }

    public Grid View { get; }

    public double Start { get; private set; }

    public double End { get; private set; }

    /// <summary>One of its parts is being dragged: the video stands still
    /// and shows the end that moves.</summary>
    public bool Dragging => _held != Part.None;

    public event Action? PlayClicked;

    public event Action? SoundClicked;

    /// <summary>Its times changed: the moment to show is said along.</summary>
    public event Action<double>? Moved;

    /// <summary>A part was let go of.</summary>
    public event Action? Dropped;

    // --- what it shows -------------------------------------------------------------

    /// <summary>Another video, its first seconds taken.</summary>
    /// <param name="sound">It has one, to take or to leave.</param>
    public void Put(StorageFile file, double seconds, bool sound)
    {
        Clear();
        _sound.IsEnabled = sound;
        _sound.Opacity = sound ? 1 : 0.38;
        _seconds = seconds;
        _shortest = Math.Min(Shortest, seconds);
        _longest = Math.Min(Longest, seconds);
        (Start, End, _at) = (0, _longest, 0);
        Place();
        var filling = new CancellationTokenSource();
        _filling = filling;
        _ = FillAsync(file, filling.Token);
    }

    /// <summary>No video any more: what is still read for it stops.</summary>
    public void Clear()
    {
        _filling?.Cancel();
        _filling = null;
        _frames.Children.Clear();
    }

    private async Task FillAsync(StorageFile file, CancellationToken stop)
    {
        try
        {
            List<BitmapImage> frames = await VideoEditor.ExtractFilmstripAsync(file, Frames, 160, stop);
            if (stop.IsCancellationRequested)
            {
                return;
            }
            for (int at = 0; at < Math.Min(Frames, frames.Count); at++)
            {
                var frame = new Border { Background = new ImageBrush { ImageSource = frames[at], Stretch = Stretch.UniformToFill } };
                Grid.SetColumn(frame, at);
                _frames.Children.Add(frame);
                Motion.FadeIn(frame);
            }
        }
        catch (Exception)
        {
            // Only to tell the moments apart: it is trimmed without them too.
        }
    }

    public void Playing(bool on) => Tell(_play, _playFace, on, Strings.T("Pause"), Strings.T("Play"));

    public void Loud(bool on) => Tell(_sound, _soundFace, on, Strings.T("Turn sound off"), Strings.T("Turn sound on"));

    private static void Tell(Button button, Face face, bool on, string name, string otherwise)
    {
        face.Show(on);
        ToolTipService.SetToolTip(button, on ? name : otherwise);
        AutomationProperties.SetName(button, on ? name : otherwise);
    }

    /// <summary>Where the video is.</summary>
    public void At(double seconds)
    {
        _at = seconds;
        PlaceHead();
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
        Canvas.SetLeft(_startGrip.View, from - GripWide);
        Canvas.SetLeft(_endGrip.View, to);
        PlaceTip(_startGrip, Start, from - (GripWide / 2));
        PlaceTip(_endGrip, End, to + (GripWide / 2));
        _range.Text = $"{Clock(Start)} – {Clock(End)}";
        double taken = End - Start;
        _length.Text = taken > Longest - 0.05
            ? Strings.F($"{Longest:0} s, the longest it can be")
            : Strings.F($"{taken:0.0} s");
        PlaceHead();
    }

    private static void PlaceTip(Grip grip, double seconds, double middle)
    {
        grip.Words.Text = Clock(seconds);
        grip.Tip.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(grip.Tip, Math.Round(middle - (grip.Tip.DesiredSize.Width / 2)));
        Canvas.SetTop(grip.Tip, -6 - grip.Tip.DesiredSize.Height);
    }

    private void PlaceHead() =>
        _headAt.X = GripWide + (Math.Clamp(_at, Start, Math.Max(Start, End)) * Second) - (_head.Width / 2);

    /// <summary>A moment with its tenth: "1:04,5".</summary>
    private static string Clock(double seconds)
    {
        int tenths = (int)Math.Round(seconds * 10);
        return string.Format(
            CultureInfo.CurrentCulture, "{0}:{1:00}{2}{3}",
            tenths / 600, tenths / 10 % 60, CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, tenths % 10);
    }

    // --- dragging --------------------------------------------------------------------

    private void Held(UIElement part, Part which)
    {
        part.PointerPressed += (_, args) =>
        {
            Microsoft.UI.Input.PointerPoint point = args.GetCurrentPoint(_strip);
            if (_held != Part.None || !point.Properties.IsLeftButtonPressed || !part.CapturePointer(args.Pointer))
            {
                return;
            }
            _held = which;
            (_heldAt, _heldStart, _heldEnd) = (point.Position.X, Start, End);
            ShowTip(which, on: true);
            args.Handled = true;
        };
        part.PointerMoved += (_, args) =>
        {
            if (_held == which && Second > 0)
            {
                Take(which, (args.GetCurrentPoint(_strip).Position.X - _heldAt) / Second, _heldStart, _heldEnd);
                args.Handled = true;
            }
        };
        void Drop(PointerRoutedEventArgs args)
        {
            if (_held != which)
            {
                return;
            }
            _held = Part.None;
            ShowTip(which, on: false);
            part.ReleasePointerCapture(args.Pointer);
            Dropped?.Invoke();
            args.Handled = true;
        }
        part.PointerReleased += (_, args) => Drop(args);
        part.PointerCanceled += (_, args) => Drop(args);
        part.PointerCaptureLost += (_, args) => Drop(args);
        if (which == Part.Middle)
        {
            return;
        }
        part.KeyDown += (_, args) =>
        {
            double step = args.Key switch { VirtualKey.Left => -0.1, VirtualKey.Right => 0.1, _ => 0 };
            if (step != 0)
            {
                Take(which, step, Start, End);
                args.Handled = true;
            }
        };
    }

    private void ShowTip(Part which, bool on)
    {
        if (which != Part.Middle)
        {
            (which == Part.Start ? _startGrip : _endGrip).Tip.Opacity = on ? 1 : 0;
        }
    }

    /// <summary>A part moved by so many seconds from where it was: one end
    /// can't come closer to the other than the shortest sticker, and takes
    /// it along past the longest.</summary>
    private void Take(Part which, double by, double start, double end)
    {
        switch (which)
        {
            case Part.Start:
                Start = Math.Clamp(start + by, 0, Math.Max(0, end - _shortest));
                End = Math.Min(end, Start + _longest);
                break;
            case Part.End:
                End = Math.Clamp(end + by, Math.Min(_seconds, start + _shortest), _seconds);
                Start = Math.Max(start, End - _longest);
                break;
            default:
                Start = Math.Clamp(start + by, 0, Math.Max(0, _seconds - (end - start)));
                End = Start + (end - start);
                break;
        }
        _at = which == Part.End ? End : Start;
        Place();
        Moved?.Invoke(which == Part.End ? Math.Max(Start, End - 0.05) : Start);
    }

    // --- its pieces -----------------------------------------------------------------

    private static TextBlock Small() => new()
    {
        FontSize = 12,
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
    };

    private static Grip MakeGrip(string name, CornerRadius corners)
    {
        var view = new ContentControl
        {
            Width = GripWide,
            Height = StripHigh,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            Content = new Border
            {
                Background = GripGround,
                CornerRadius = corners,
                Child = new Border
                {
                    Width = 2,
                    Height = 16,
                    CornerRadius = new CornerRadius(1),
                    Background = GripInk,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        AutomationProperties.SetName(view, name);
        Cursors.Resize(view);
        var words = new TextBlock { FontSize = 12, Foreground = TipInk };
        var tip = new Border
        {
            Padding = new Thickness(8, 3, 8, 4),
            CornerRadius = new CornerRadius(6),
            Background = TipGround,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) },
            IsHitTestVisible = false,
            Child = words,
        };
        return new Grip(view, tip, words);
    }

    private static Button Beside(Face face)
    {
        Button button = PanelTab.Quiet(face.View, 40, 20);
        button.Width = 40;
        return button;
    }

    /// <summary>Two icons in one place, one growing in as the other goes.</summary>
    private sealed class Face
    {
        private readonly FrameworkElement _on, _off;
        private bool? _shown;

        public Face(string on, string off)
        {
            _on = FluentIcons.Make(on, 20);
            _off = FluentIcons.Make(off, 20);
            View = new Grid { Width = 20, Height = 20, Children = { _on, _off } };
        }

        public Grid View { get; }

        public void Show(bool on)
        {
            if (_shown == on)
            {
                return;
            }
            bool first = _shown is null;
            _shown = on;
            (_on.Opacity, _off.Opacity) = on ? (1, 0) : (0, 1);
            if (!first)
            {
                Motion.PopIn(on ? _on : _off);
            }
        }
    }
}
