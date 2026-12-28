using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>The padlock of WinZap's lock, with the logo's bolt on it: it
/// snaps shut as WinZap locks, shakes its head at a wrong PIN, and springs
/// open at the right one.</summary>
internal sealed class Padlock
{
    /// <summary>The shackle, open: how far up it is, and how far aside.</summary>
    private const double Up = -9, Aside = 16;
    private const double Drawn = 96;

    private readonly CompositeTransform _shackle = new() { CenterX = 66, CenterY = 44 };
    private readonly TranslateTransform _drop = new();
    private readonly RotateTransform _shake = new();

    public FrameworkElement View { get; }

    public Padlock(double size)
    {
        var shackle = new Path
        {
            Data = Ui.ShapeOf("M30,44 V30 A18,18,0,0,1,66,30 V44"),
            Stroke = Theme.Paired(Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x7F, 0x7A), Windows.UI.Color.FromArgb(0xFF, 0xA7, 0x9C, 0x97)),
            StrokeThickness = 8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = _shackle,
        };
        var body = new Rectangle { Width = 64, Height = 50, RadiusX = 15, RadiusY = 15, Fill = Theme.Brush("AccentFillColorDefaultBrush") };
        Canvas.SetLeft(body, 16);
        Canvas.SetTop(body, 40);
        Geometry mark = Ui.ShapeOf(Logo.Bolt);
        mark.Transform = new CompositeTransform { ScaleX = 0.19, ScaleY = 0.19, TranslateX = 23.5, TranslateY = 41 };
        var bolt = new Path { Data = mark, Fill = Theme.Brush("TextOnAccentFillColorPrimaryBrush") };
        View = new Viewbox
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = _shake,
            Child = new Canvas
            {
                Width = Drawn,
                Height = Drawn,
                Children = { shackle, new Canvas { RenderTransform = _drop, Children = { body, bolt } } },
            },
        };
        AutomationProperties.SetAccessibilityView(View, AccessibilityView.Raw);
    }

    public void Shut()
    {
        (_shackle.TranslateY, _shackle.Rotation) = (0, 0);
        var story = new Storyboard();
        Spring(story, "TranslateY", Up, 0, 420, 100);
        Spring(story, "Rotation", Aside, 0, 420, 100);
        // The rest of it gives a little, once it is hit.
        story.Children.Add(Motion.Along(_drop, "Y", new double[] { 0, 0, 0, 0, 3, 1.5, 0 }, 60));
        Run(story);
    }

    public void Open()
    {
        (_shackle.TranslateY, _shackle.Rotation) = (Up, Aside);
        var story = new Storyboard();
        Spring(story, "TranslateY", 0, Up, 300, 0);
        Spring(story, "Rotation", 0, Aside, 300, 0);
        Run(story);
    }

    public void Refuse()
    {
        var story = new Storyboard();
        story.Children.Add(Motion.Along(_shake, "Angle", new double[] { 0, -7, 7, -7, 7, 0 }, 80));
        Run(story);
    }

    private void Spring(Storyboard story, string property, double from, double to, int milliseconds, int wait)
    {
        var spring = new DoubleAnimation
        {
            From = from,
            To = to,
            BeginTime = TimeSpan.FromMilliseconds(wait),
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 },
        };
        Storyboard.SetTarget(spring, _shackle);
        Storyboard.SetTargetProperty(spring, property);
        story.Children.Add(spring);
    }

    private void Run(Storyboard story)
    {
        if (Motion.Enabled)
        {
            Motion.Play(View, story);
        }
    }
}
