using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>
/// The four shapes a sticker can have, side by side in one well: each with
/// its outline drawn before its name, the one picked on a card of its own
/// with a short line of the app's colour under it.
/// </summary>
internal sealed class StickerShapes
{
    private static readonly SolidColorBrush Card = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x46, 0x44));

    private sealed record Choice(StickerShape Shape, Button View, Rectangle Icon, TextBlock Words, Border Ground, Border Line);

    private readonly List<Choice> _choices = new();
    private StickerShape? _picked;

    public StickerShapes(Action<StickerShape> pick)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };
        void Add(StickerShape shape, string name, double side, double corner)
        {
            var icon = new Rectangle
            {
                Width = side,
                Height = side,
                RadiusX = corner,
                RadiusY = corner,
                StrokeThickness = 1.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var words = new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var ground = new Border
            {
                Background = Card,
                BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Opacity = 0,
            };
            var line = new Border
            {
                Width = 16,
                Height = 2.5,
                Margin = new Thickness(0, 0, 0, 2),
                CornerRadius = new CornerRadius(1.25),
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 0 },
            };
            var face = new Grid { Height = 32 };
            face.Children.Add(ground);
            face.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Padding = new Thickness(11, 0, 11, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { icon, words },
            });
            face.Children.Add(line);
            Button view = PanelTab.Quiet(face, 32, 6);
            AutomationProperties.SetName(view, name);
            view.Click += (_, _) => pick(shape);
            row.Children.Add(view);
            _choices.Add(new Choice(shape, view, icon, words, ground, line));
        }
        Add(StickerShape.Whole, Strings.T("All of it"), 14, 2);
        Add(StickerShape.Square, Strings.T("Square"), 14, 1);
        Add(StickerShape.Soft, Strings.T("Soft"), 14, 4.5);
        Add(StickerShape.Round, Strings.T("Round"), 15, 7.5);
        View = new Border
        {
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = row,
        };
        AutomationProperties.SetName(row, Strings.T("Shape"));
    }

    public Border View { get; }

    /// <summary>The one with nothing cut off is drawn as the picture lies.</summary>
    public void Of(double width, double height)
    {
        Rectangle icon = _choices[0].Icon;
        (icon.Width, icon.Height) = width >= height * 1.1 ? (18, 12) : height >= width * 1.1 ? (12, 16) : (14, 14);
    }

    public void Pick(StickerShape shape)
    {
        if (_picked == shape)
        {
            return;
        }
        bool still = _picked is null;
        _picked = shape;
        foreach (Choice choice in _choices)
        {
            bool on = choice.Shape == shape;
            Brush? ink = Theme.Brush(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            choice.Icon.Stroke = ink;
            choice.Words.Foreground = ink;
            AutomationProperties.SetItemStatus(choice.View, on ? Strings.T("Selected") : "");
            Motion.Scale(choice.Line, on ? 1 : 0, 1, still, Motion.Normal);
            if (still)
            {
                choice.Ground.Opacity = on ? 1 : 0;
            }
            else if (choice.Ground.Opacity != (on ? 1 : 0))
            {
                Motion.Fade(choice.Ground, on ? 1 : 0, Motion.Faster, Motion.EasyEase);
            }
        }
    }
}
