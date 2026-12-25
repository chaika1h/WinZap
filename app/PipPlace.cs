namespace WinZap;

/// <summary>
/// Where a video call's small window goes, and how large: the picture's
/// shape, at the screen's edge where it was. In the screen's own pixels.
/// </summary>
internal readonly record struct PipPlace(int X, int Y, int Width, int Height)
{
    /// <summary>The longer side at first, and what its buttons need across,
    /// the four there are while our screen is shared (layout points).</summary>
    public const int Long = 320;
    public const int LeastWide = 196;
    public const int LeastHigh = 120;

    /// <summary>A picture's shape (wide by high), as large as its longer side
    /// is to be. A very narrow one is cut rather than its buttons.</summary>
    public static (int Width, int Height) Size(double shape, double longer, double scale)
    {
        double wide = shape >= 1 ? longer : longer * shape;
        double high = shape >= 1 ? longer / shape : longer;
        return ((int)Math.Round(Math.Max(wide, LeastWide * scale)), (int)Math.Round(Math.Max(high, LeastHigh * scale)));
    }

    /// <summary>At first: the screen's upper right, a little off its edges.</summary>
    public static PipPlace First(PipPlace screen, double shape, double scale)
    {
        (int width, int height) = Size(shape, Long * scale, scale);
        int margin = (int)(16 * scale);
        return new PipPlace(screen.X + screen.Width - width - margin, screen.Y + margin, width, height);
    }

    /// <summary>Another shape (their phone was turned): as large as it was,
    /// its corner nearest the screen's staying where it is.</summary>
    public PipPlace Turned(PipPlace screen, double shape, double scale)
    {
        (int width, int height) = Size(shape, Math.Max(Width, Height), scale);
        bool right = X + (Width / 2) > screen.X + (screen.Width / 2);
        bool below = Y + (Height / 2) > screen.Y + (screen.Height / 2);
        return new PipPlace(right ? X + Width - width : X, below ? Y + Height - height : Y, width, height).Within(screen);
    }

    /// <summary>On the screen, whole if it fits.</summary>
    public PipPlace Within(PipPlace screen)
    {
        int width = Math.Min(Width, screen.Width), height = Math.Min(Height, screen.Height);
        return new PipPlace(
            Math.Clamp(X, screen.X, screen.X + screen.Width - width),
            Math.Clamp(Y, screen.Y, screen.Y + screen.Height - height), width, height);
    }
}
