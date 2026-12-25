using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>Icons the icon font lacks, made from ones it has.</summary>
internal static class Glyphs
{
    /// <summary>WhatsApp's Forward: the Reply arrow turned the other way.
    /// A mark, turned into that by <see cref="Fix"/>.</summary>
    public const string Forward = "⁠";

    /// <summary>The icon as it should look: Forward mirrored; anything else as is.</summary>
    public static FontIcon Fix(FontIcon icon)
    {
        if (icon.Glyph == Forward)
        {
            icon.Glyph = "";
            icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            icon.RenderTransform = new ScaleTransform { ScaleX = -1 };
        }
        return icon;
    }
}
