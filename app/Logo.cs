using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// WinZap's logo where WinZap itself shows it: drawn from its shapes, so it is
/// sharp at any size and scale. A round bubble whose lower left corner is its
/// tail, and a bolt that parts it in a light and a dark half. Windows gets it
/// as icons (Assets\WinZap.ico, Tray-*.ico), which tools\logo.py draws, and
/// these shapes are from there: <c>python tools/logo.py --paths</c>.
/// </summary>
internal static class Logo
{
    /// <summary>What the shapes were drawn on.</summary>
    private const double Grid = 256;

    private const string Bubble =
        "M128,16 A112,112,0,0,1,240,128 A112,112,0,0,1,128,240 L45.12,240 A29.12,29.12,0,0,1,16,210.88 L16,128 "
        + "A112,112,0,0,1,128,16 Z";
    /// <summary>The light half: along the bolt, and on from its tips.</summary>
    private const string Light =
        "M158.3,20.18 A112,112,0,0,0,16,128 L16,210.88 A29.12,29.12,0,0,0,45.12,240 L94.36,240 L103,213 L151,43 Z";
    internal const string Bolt =
        "M146.82,63.9 A5,5,0,0,0,137.96,59.86 L85.97,127.11 A8,8,0,0,0,92.3,140 L112.79,140 A5,5,0,0,1,117.67,146.07 "
        + "L107.78,191.18 A5,5,0,0,0,116.63,195.3 L170.08,125.88 A8,8,0,0,0,163.74,113 L143.1,113 A5,5,0,0,1,138.2,107.02 Z";

    /// <summary>In its colours, the same in either theme.</summary>
    public static FrameworkElement Make(double size) => Sized(size,
        Shape(Bubble, Between(0.3, 0.8, (0x0F, 0x8A, 0x66), (0x07, 0x50, 0x5A))),
        Shape(Light, Between(0.1, 0.5, (0x3B, 0xD0, 0x8A), (0x0F, 0x9D, 0x69))),
        Shape(Bolt, new SolidColorBrush(Microsoft.UI.Colors.White)));

    /// <summary>In grey, the bolt cut out of it: while WinZap starts.</summary>
    public static FrameworkElement Emblem(double size) => Sized(size,
        Shape("F0 " + Bubble + " " + Bolt, Theme.Paired(
            Windows.UI.Color.FromArgb(0xFF, 0xC4, 0xC4, 0xC4), Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x4A, 0x4A))));

    /// <summary>What a page or an empty list is about, on our bubble.</summary>
    /// <param name="icon">One of FluentIcons.Filled.</param>
    public static FrameworkElement Picture(string icon, double size = 96)
    {
        FrameworkElement sign = FluentIcons.MakeFilled(icon, Math.Round(size * 0.46), Theme.Brush("AccentTextFillColorPrimaryBrush"));
        sign.HorizontalAlignment = HorizontalAlignment.Center;
        return new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Sized(size, Shape(Bubble, AccentTint.Heat(2))), sign },
        };
    }

    private static Viewbox Sized(double size, params Path[] shapes)
    {
        var drawing = new Grid { Width = Grid, Height = Grid };
        foreach (Path shape in shapes)
        {
            drawing.Children.Add(shape);
        }
        return new Viewbox { Width = size, Height = size, Child = drawing, VerticalAlignment = VerticalAlignment.Center };
    }

    private static Path Shape(string data, Brush ink) => new() { Data = Ui.ShapeOf(data), Fill = ink };

    /// <summary>From one colour at the shape's top to another at its foot,
    /// <paramref name="from"/> and <paramref name="to"/> of the way across.</summary>
    private static LinearGradientBrush Between(double from, double to, (byte R, byte G, byte B) first, (byte R, byte G, byte B) last) => new()
    {
        StartPoint = new Windows.Foundation.Point(from, 0),
        EndPoint = new Windows.Foundation.Point(to, 1),
        GradientStops =
        {
            new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, first.R, first.G, first.B) },
            new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, last.R, last.G, last.B), Offset = 1 },
        },
    };
}
