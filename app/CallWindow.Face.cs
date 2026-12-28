using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Whose call it is, where there is no picture to see: their photo in the
/// middle, their name, and how it goes. Rings go out from the photo while it
/// rings, and are as large as the voices are loud while they speak; the light
/// behind is the photo's colour. It is grey once the call is over.
/// </summary>
internal sealed partial class CallWindow
{
    private const double FaceSize = 140;
    private const double RingFaceSize = 112;
    private const double CompactFaceSize = 44;
    /// <summary>How far the rings go: those of a call that rings, and the
    /// nearer and the farther one at the loudest.</summary>
    private const float RippleReach = 1.62f, NearReach = 0.26f, FarReach = 0.5f;
    private const int RippleMs = 2200;

    /// <summary>The photo's colour, or the person's own without one.</summary>
    private Color _tone;
    private readonly SolidColorBrush _toneBrush = new();
    /// <summary>The light behind it all, but where a picture is shown.</summary>
    private readonly Rectangle _light = new()
    {
        IsHitTestVisible = false,
        OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Slow) },
    };

    private PersonPicture _picture = null!;
    private PersonPicture _compactPicture = null!;
    private readonly List<Ellipse> _ripples = new();
    private readonly List<(Ellipse Ring, float Reach)> _levels = new();
    private bool _rippling;
    private TextBlock _name = null!;
    /// <summary>Who of a group calls, while it rings.</summary>
    private TextBlock? _calling;
    private StackPanel _statusRow = null!;
    private TextBlock _status = null!;
    private StackPanel _dots = null!;
    /// <summary>What the status says, whole.</summary>
    private string _said = "";
    private Border _hush = null!;
    private Grid _hushRoom = null!;

    /// <summary>Their photo, name and state, in the middle of the window.</summary>
    private StackPanel Face(string peer, string name, ImageSource? picture, bool group, bool incoming, string caller)
    {
        _picture = Faces.Make(peer, name, FaceSize, picture, group);
        _picture.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        _picture.RenderTransform = new ScaleTransform();
        _picture.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Slow) };
        var face = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        for (int at = 0; at < 2; at++)
        {
            var ripple = new Ellipse { Fill = _toneBrush, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _ripples.Add(ripple);
            face.Children.Add(ripple);
        }
        AddLevels(face);
        face.Children.Add(_picture);
        SizeFace(incoming ? RingFaceSize : FaceSize);

        _name = new TextBlock
        {
            Text = name,
            FontSize = incoming ? 23 : 28,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 22, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
        };
        var single = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(24, 0, 24, 0),
            Children = { face, _name },
        };
        if (group && incoming && caller.Length > 0)
        {
            _calling = Secondary("BodyTextBlockStyle");
            _calling.Text = Strings.F($"{caller} is calling");
            _calling.Margin = new Thickness(0, 3, 0, 0);
            single.Children.Add(_calling);
        }
        _status = Secondary("BodyTextBlockStyle");
        _status.FontSize = incoming ? 14 : 16;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_status, FontNumeralAlignment.Tabular);
        _dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(7, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Children = { _status, _dots } };
        single.Children.Add(_statusRow);

        // Its room is there before it is, so that nothing moves for it.
        TextBlock hush = InfoPieces.Words(Strings.F($"{name} is muted"), 13);
        hush.TextTrimming = TextTrimming.CharacterEllipsis;
        _hush = Pill(FluentIcons.Make(FluentIcons.MicOff, 16, Theme.Brush("TextFillColorPrimaryBrush")), hush);
        _hush.Visibility = Visibility.Collapsed;
        _hushRoom = new Grid { Height = 44, Padding = new Thickness(0, 14, 0, 0), Visibility = incoming ? Visibility.Collapsed : Visibility.Visible, Children = { _hush } };
        single.Children.Add(_hushRoom);
        return single;
    }

    /// <summary>A few words with an icon on a small raised ground.</summary>
    private static Border Pill(FrameworkElement icon, TextBlock words)
    {
        Grid inside = InfoPieces.Columns(7, (icon, false), (words, true));
        inside.Padding = new Thickness(0);
        return new Border
        {
            Height = 30,
            MaxWidth = 420,
            Padding = new Thickness(11, 0, 13, 0),
            CornerRadius = new CornerRadius(15),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Theme.Brush("SolidBackgroundFillColorQuarternaryBrush"),
            BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
            Child = inside,
        };
    }

    /// <summary>The two rings the voices move, behind a photo.</summary>
    private void AddLevels(Panel face)
    {
        foreach ((float reach, double seen) in new[] { (FarReach, 0.17), (NearReach, 0.3) })
        {
            var ring = new Ellipse
            {
                Fill = _toneBrush,
                Opacity = seen,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                // From one level told to the next.
                ScaleTransition = Motion.Enabled ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(140) } : null,
            };
            _levels.Add((ring, reach));
            face.Children.Add(ring);
        }
    }

    private static void SizeRing(Ellipse ring, double size)
    {
        // A little under the photo's edge: at rest nothing of it is seen.
        ring.Width = ring.Height = size - 1;
        ring.CenterPoint = new Vector3((float)(size - 1) / 2, (float)(size - 1) / 2, 0);
    }

    private void SizeFace(double size)
    {
        _picture.Width = _picture.Height = size;
        foreach (Ellipse ripple in _ripples)
        {
            ripple.Width = ripple.Height = size;
        }
        foreach ((Ellipse ring, _) in _levels.Take(2))
        {
            SizeRing(ring, size);
        }
    }

    /// <summary>A small window's photo, with the same rings.</summary>
    private Grid CompactFace(string peer, string name, ImageSource? picture, bool group)
    {
        _compactPicture = Faces.Make(peer, name, CompactFaceSize, picture, group);
        var face = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4) };
        AddLevels(face);
        foreach ((Ellipse ring, _) in _levels.Skip(2))
        {
            SizeRing(ring, CompactFaceSize);
        }
        face.Children.Add(_compactPicture);
        return face;
    }

    /// <summary>Rings going out from the photo, for as long as it rings, here
    /// or there.</summary>
    private void Ripple(bool on)
    {
        if (on == _rippling)
        {
            return;
        }
        _rippling = on;
        for (int at = 0; at < _ripples.Count; at++)
        {
            Ellipse ripple = _ripples[at];
            ripple.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on)
            {
                Motion.Ripple(ripple, ripple.Width, RippleReach, RippleMs, at * RippleMs / _ripples.Count);
            }
            else
            {
                Motion.Settle(ripple);
            }
        }
    }

    /// <summary>Live audio levels (0..100) for the rings around the photo.</summary>
    public void SetLevels(int mic, int speaker)
    {
        if (Ended || Ringing)
        {
            return;
        }
        double level = Math.Clamp(Math.Max(speaker, mic * 0.7) / 100.0, 0, 1);
        ShowLevel(level < 0.04 ? 0 : level);
    }

    private void ShowLevel(double level)
    {
        foreach ((Ellipse ring, float reach) in _levels)
        {
            float scale = 1 + (reach * (float)level);
            ring.Scale = new Vector3(scale, scale, 1);
        }
    }

    // --- how it goes ----------------------------------------------------------------

    /// <summary>The state in words. One that is waited for ("Calling…") has
    /// moving dots in place of its own.</summary>
    /// <param name="still">Only the time went on.</param>
    private void SetStatus(string text, bool still = false)
    {
        if (text == _said)
        {
            return;
        }
        _said = text;
        bool waits = text.EndsWith('…');
        _status.Text = waits ? text[..^1] : text;
        ShowDots(waits);
        if (!still)
        {
            Motion.SlideUp(_statusRow, 6);
        }
        _screenStatus.Text = text;
        _compactStatus.Text = text;
        _pipStatus.Text = text;
        SayAbout();
    }

    private void ShowDots(bool shown)
    {
        if (shown == _dots.Children.Count > 0)
        {
            return;
        }
        _dots.Children.Clear();
        for (int at = 0; shown && at < 3; at++)
        {
            var dot = new Ellipse { Width = 4, Height = 4, Fill = Theme.Brush("TextFillColorSecondaryBrush") };
            int wait = at * 150;
            dot.Loaded += (_, _) => Motion.Breathe(dot, 0.35, 1200, wait);
            _dots.Children.Add(dot);
        }
    }

    /// <summary>They turned their microphone off, or on again.</summary>
    private void ShowHush(bool shown)
    {
        if (!shown)
        {
            Motion.Leave(_hush);
            return;
        }
        Motion.Cancel(_hush);
        _hush.Visibility = Visibility.Visible;
        Motion.SlideUp(_hush);
    }

    /// <summary>The call is over: nothing moves any more, and the photo
    /// steps back.</summary>
    private void Fade()
    {
        Ripple(false);
        ShowLevel(0);
        ShowHush(false);
        _picture.Opacity = 0.5;
        Motion.Scale(_picture, 0.94, still: false);
    }

    // --- the light ------------------------------------------------------------------

    /// <summary>The light takes the colour of the photo in this file; without
    /// one, the person's own.</summary>
    public async void SetLight(string path)
    {
        Color? tone = path.Length > 0 && File.Exists(path) ? await InfoGlow.Tone(path) : null;
        if (!Ended)
        {
            ShowLight(tone ?? Faces.Glow(Peer));
        }
    }

    private void ShowLight(Color tone)
    {
        _tone = tone;
        _toneBrush.Color = tone;
        byte strength = _theme == ElementTheme.Light ? (byte)0x4D : (byte)0x61;
        var middle = new Windows.Foundation.Point(0.5, 0.36);
        _light.Fill = new RadialGradientBrush
        {
            Center = middle,
            GradientOrigin = middle,
            RadiusX = 0.65,
            RadiusY = 0.47,
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(strength, tone.R, tone.G, tone.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(0, tone.R, tone.G, tone.B), Offset = 1 },
            },
        };
    }

    /// <summary>Pictures stand on a ground of their own; a face in the light
    /// needs none.</summary>
    private void DressStage()
    {
        bool face = _single.Visibility == Visibility.Visible;
        _stage.Background = face ? null : Theme.Brush("LayerFillColorDefaultBrush");
        _stage.BorderThickness = new Thickness(face ? 0 : 1);
        // Round, it would cut the rings off at its edge.
        _stage.CornerRadius = new CornerRadius(face ? 0 : 8);
        _light.Opacity = face ? 1 : 0;
    }
}
