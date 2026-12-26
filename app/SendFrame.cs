using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// What is about to be sent (a photo, a video, a PDF's page), in its own
/// shape on the ground of the page: as large as the room lets it be, its
/// corners rounded, a shadow under it, and no box round it. It turns by a
/// quarter as a photo in the hand does, and only then takes its new shape.
/// </summary>
internal sealed class SendFrame
{
    private const float Corner = 10;
    /// <summary>A small picture isn't blown up past this many times its size.</summary>
    private const double Largest = 2;
    /// <summary>But a tiny one until its longer side is this long.</summary>
    private const double Least = 240;

    private readonly Grid _card;
    private readonly RectangleClip _cut;
    private readonly CompositeTransform _spin = new();
    private double _wide = 1, _high = 1;
    private Action? _turning;

    public SendFrame()
    {
        Inside = new Grid { CornerRadius = new CornerRadius(Corner) };
        // A video draws on a surface of its own, which the rounded corners
        // above may leave square: this cuts everything in it.
        var cut = new Grid { Children = { Inside } };
        Visual visual = ElementCompositionPreview.GetElementVisual(cut);
        _cut = visual.Compositor.CreateRectangleClip();
        _cut.TopLeftRadius = _cut.TopRightRadius = _cut.BottomLeftRadius = _cut.BottomRightRadius = new Vector2(Corner);
        visual.Clip = _cut;
        Badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        _card = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = _spin,
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(Corner),
                    Background = Theme.Brush("SolidBackgroundFillColorBaseBrush"),
                    Shadow = new ThemeShadow(),
                    Translation = new Vector3(0, 0, 32),
                },
                cut,
                Badges,
            },
        };
        View = new Grid { Children = { _card } };
        View.SizeChanged += (_, _) => Place();
    }

    /// <summary>It in the middle of all the room there is.</summary>
    public Grid View { get; }

    /// <summary>What it shows goes in here, stretched over all of it.</summary>
    public Grid Inside { get; }

    /// <summary>What is said of it, over its upper right corner.</summary>
    public StackPanel Badges { get; }

    /// <summary>How large it is on the screen.</summary>
    public double Width { get; private set; }

    public double Height { get; private set; }

    /// <summary>Its size changed: what lies on it is put again.</summary>
    public event Action? Placed;

    /// <summary>Being turned: a place on it isn't one on the photo.</summary>
    public bool Turning => _turning is not null;

    /// <summary>The size of what it shows, in pixels.</summary>
    public void Shape(double wide, double high)
    {
        (_wide, _high) = (Math.Max(1, wide), Math.Max(1, high));
        Place();
    }

    private (double Width, double Height) Fit(double wide, double high)
    {
        double scale = Math.Min(
            Math.Min(View.ActualWidth / wide, View.ActualHeight / high),
            Math.Max(Largest, Least / Math.Max(wide, high)));
        return (Math.Max(1, Math.Round(wide * scale)), Math.Max(1, Math.Round(high * scale)));
    }

    private void Place()
    {
        if (View.ActualWidth <= 0 || View.ActualHeight <= 0)
        {
            return;
        }
        (Width, Height) = Fit(_wide, _high);
        (_card.Width, _card.Height) = (Width, Height);
        (_cut.Right, _cut.Bottom) = ((float)Width, (float)Height);
        Placed?.Invoke();
    }

    /// <summary>A quarter to the right, shown at once; then
    /// <paramref name="turned"/> gives it its new shape and picture, in the
    /// same frame as the turn comes off. Asked again meanwhile, the first is
    /// done where it is.</summary>
    public void Turn(Action turned)
    {
        _turning?.Invoke();
        if (!Motion.Enabled || !_card.IsLoaded || Height <= 0)
        {
            turned();
            return;
        }
        double scale = Fit(_high, _wide).Width / Height;
        var story = new Storyboard();
        story.Children.Add(Motion.Tween(_spin, "Rotation", 0, 90, Motion.Gentle, Motion.EasyEase));
        story.Children.Add(Motion.Tween(_spin, "ScaleX", 1, scale, Motion.Gentle, Motion.EasyEase));
        story.Children.Add(Motion.Tween(_spin, "ScaleY", 1, scale, Motion.Gentle, Motion.EasyEase));
        void End()
        {
            _turning = null;
            story.Stop();
            turned();
        }
        _turning = End;
        story.Completed += (_, _) =>
        {
            if (_turning == End)
            {
                End();
            }
        };
        story.Begin();
    }

    /// <summary>A turn still going on is done at once.</summary>
    public void Settle() => _turning?.Invoke();
}
