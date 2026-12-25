using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The icons of the emoji panel and the galleries (MediaGallery), drawn as
/// WhatsApp draws its own: thin rounded outlines on a 24×24 grid, in the
/// text's colours. (The icon fonts have none that look like them.)
/// </summary>
internal static class PanelIcons
{
    private const string Circle = "M12,3 A9,9 0 1 1 11.99,3 Z ";

    public const string Clock = Circle + "M12,7 V12 L15.5,14";
    public const string Smile = Circle + "M9,9.2 V10.2 M15,9.2 V10.2 M8,14 Q12,18 16,14";
    public const string Star = "M12,3.3 L14.6,8.6 L20.5,9.4 L16.2,13.5 L17.3,19.3 L12,16.5 L6.7,19.3 L7.8,13.5 L3.5,9.4 L9.4,8.6 Z";
    public const string Plus = "M12,5.5 V18.5 M5.5,12 H18.5";
    public const string Cross = "M7,7 L17,17 M17,7 L7,17";
    public const string Magnifier = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.3,15.3 L20,20";
    public const string Person = "M12,4 A4,4 0 1 1 11.99,4 Z M4.5,21 A7.5,7 0 0 1 19.5,21";
    public const string Paw = "M12,12.2 C9.3,12.2 7,15.1 7,17.4 C7,19.4 8.5,20.3 12,20.3 C15.5,20.3 17,19.4 17,17.4 C17,15.1 14.7,12.2 12,12.2 Z "
        + "M5.2,9.6 V11.1 M9.3,5.5 V7 M14.7,5.5 V7 M18.8,9.6 V11.1";
    /// <summary>A bowl, steaming.</summary>
    public const string Food = "M3.5,11.5 H20.5 A8.5,8.5 0 0 1 3.5,11.5 Z M9,8.3 C7.8,7.1 10.2,6 9,4.5 M14,8.3 C12.8,7.1 15.2,6 14,4.5";
    public const string Ball = Circle + "M12,8.2 L15.6,10.8 L14.2,15 H9.8 L8.4,10.8 Z "
        + "M12,8.2 V3.2 M15.6,10.8 L20.4,9.2 M14.2,15 L17.2,19.2 M9.8,15 L6.8,19.2 M8.4,10.8 L3.6,9.2";
    public const string Bulb = "M9,17.5 C9,15 6,13.5 6,9.8 A6,6 0 0 1 18,9.8 C18,13.5 15,15 15,17.5 Z M9.7,20.5 H14.3";
    public const string Car = "M3,16 V12 L5.2,7 H18.8 L21,12 V16 Z M3,12 H21 M7.5,14 V14.1 M16.5,14 V14.1 M6,16 V18.5 M18,16 V18.5";
    public const string Symbols = "M9,4 L7,20 M17,4 L15,20 M4.5,9 H20 M4,15 H19.5";
    public const string Flag = "M5,21 V4 M5,4 H18 L15.8,8 L18,12 H5";
    /// <summary>"GIF" in a rounded box: the panel's GIF tab.</summary>
    public const string Gif = "M5.5,4 H18.5 A3.5,3.5 0 0 1 22,7.5 V16.5 A3.5,3.5 0 0 1 18.5,20 H5.5 A3.5,3.5 0 0 1 2,16.5 V7.5 A3.5,3.5 0 0 1 5.5,4 Z "
        + "M10.6,9.2 Q9.9,8.5 8.4,8.5 Q6,8.5 6,12 Q6,15.5 8.4,15.5 Q10.6,15.5 10.6,12.6 H8.8 "
        + "M12.9,8.5 V15.5 M18.4,8.5 H15.2 V15.5 M15.2,12 H17.8";

    /// <summary>A sticker, its corner peeling: the panel's sticker tab.</summary>
    public const string Sticker = "M6.5,3.5 H17.5 A3,3 0 0 1 20.5,6.5 V13 L13,20.5 H6.5 A3,3 0 0 1 3.5,17.5 V6.5 A3,3 0 0 1 6.5,3.5 Z "
        + "M20.5,13 H16 A3,3 0 0 0 13,16 V20.5";
    public const string Photo = "M5.5,4.5 H18.5 A2,2 0 0 1 20.5,6.5 V17.5 A2,2 0 0 1 18.5,19.5 H5.5 A2,2 0 0 1 3.5,17.5 V6.5 A2,2 0 0 1 5.5,4.5 Z "
        + "M4,16.5 L8.5,12 L12.5,16 L15,13.5 L20,18 M15.5,8.7 V8.8";
    public const string Video = "M4.5,6 H14.5 A2,2 0 0 1 16.5,8 V16 A2,2 0 0 1 14.5,18 H4.5 A2,2 0 0 1 2.5,16 V8 A2,2 0 0 1 4.5,6 Z M16.5,10.5 L21.5,7.5 V16.5 L16.5,13.5";
    public const string Clipboard = "M8.5,5 H6.5 A2,2 0 0 0 4.5,7 V19 A2,2 0 0 0 6.5,21 H17.5 A2,2 0 0 0 19.5,19 V7 A2,2 0 0 0 17.5,5 H15.5 "
        + "M9.5,3 H14.5 A1,1 0 0 1 15.5,4 V6 A1,1 0 0 1 14.5,7 H9.5 A1,1 0 0 1 8.5,6 V4 A1,1 0 0 1 9.5,3 Z";

    // The galleries'.
    public const string Back = "M19.5,12 H4.5 M11,5.5 L4.5,12 L11,18.5";
    public const string Sort = "M8,19 V5 M4.5,8.5 L8,5 L11.5,8.5 M16,5 V19 M12.5,15.5 L16,19 L19.5,15.5";
    /// <summary>A ticked box: picking.</summary>
    public const string Pick = "M6.5,4 H17.5 A2.5,2.5 0 0 1 20,6.5 V17.5 A2.5,2.5 0 0 1 17.5,20 H6.5 A2.5,2.5 0 0 1 4,17.5 V6.5 A2.5,2.5 0 0 1 6.5,4 Z "
        + "M8.3,12.2 L10.9,14.8 L15.8,9.6";
    public const string Download = "M12,4 V16 M7,11.5 L12,16.5 L17,11.5 M6,20 H18";
    /// <summary>An arrow out of a box: it opens in an app of its own.</summary>
    public const string Out = "M18,13.5 V17.5 A2.5,2.5 0 0 1 15.5,20 H6.5 A2.5,2.5 0 0 1 4,17.5 V8.5 A2.5,2.5 0 0 1 6.5,6 H10.5 M14,4 H20 V10 M20,4 L11,13";
    public const string Forward = "M13.5,5.5 L20.5,12 L13.5,18.5 V14.5 Q7,14 3.5,19 Q4.5,10.5 13.5,9.5 Z";
    public const string Bin = "M4.5,6.5 H19.5 M9.5,6.5 V4.5 H14.5 V6.5 M6.5,6.5 L7.5,20 H16.5 L17.5,6.5 M10.2,10.5 V16.5 M13.8,10.5 V16.5";
    public const string Copy = "M10.5,8.5 H18 A2,2 0 0 1 20,10.5 V18 A2,2 0 0 1 18,20 H10.5 A2,2 0 0 1 8.5,18 V10.5 A2,2 0 0 1 10.5,8.5 Z "
        + "M5.5,15.5 A2,2 0 0 1 4,13.5 V6 A2,2 0 0 1 6,4 H13.5 A2,2 0 0 1 15.5,5.5";

    /// <summary>One icon at <paramref name="size"/> pixels.</summary>
    public static FrameworkElement Make(string data, double size = 20) => Make(data, size, 1.7, out _);

    /// <summary>The same with its line, for whoever changes its colour.</summary>
    /// <param name="thickness">On the grid of 24.</param>
    public static FrameworkElement Make(string data, double size, double thickness, out Microsoft.UI.Xaml.Shapes.Path line)
    {
        line = new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 24,
            Height = 24,
            Data = Ui.ShapeOf(data),
            Stroke = Theme.Brush("TextFillColorSecondaryBrush"),
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        return new Viewbox { Width = size, Height = size, Child = line };
    }
}
