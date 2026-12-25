namespace WinZap;

/// <summary>
/// Where a zoomed picture stands in its place: how many times as large as
/// when all of it fits, and how far its middle is from the place's.
/// Everything here is in the place's units, points from its top left, and
/// the picture's size is what it is when all of it fits.
/// </summary>
internal readonly record struct ZoomSpot(double Scale, double X, double Y)
{
    /// <summary>All of the picture, in the middle.</summary>
    public static readonly ZoomSpot Whole = new(1, 0, 0);

    /// <summary>As close as it goes, as a photo in the viewer.</summary>
    public const double Most = 8;

    /// <summary>Closer (or further), what is under a point staying there;
    /// further, a hair from the whole of it is the whole of it.</summary>
    public ZoomSpot At(double x, double y, double scale, (double Width, double Height) picture, (double Width, double Height) place)
    {
        if (scale <= 1 || (scale < Scale && scale < 1.02))
        {
            return Whole;
        }
        scale = Math.Min(scale, Most);
        double by = scale / Scale;
        double fromX = x - (place.Width / 2), fromY = y - (place.Height / 2);
        return new ZoomSpot(scale, fromX - ((fromX - X) * by), fromY - ((fromY - Y) * by)).Kept(picture, place);
    }

    public ZoomSpot Moved(double x, double y, (double Width, double Height) picture, (double Width, double Height) place) =>
        (this with { X = X + x, Y = Y + y }).Kept(picture, place);

    /// <summary>No edge of the picture further in than its place's; along a
    /// side it doesn't fill, in the middle.</summary>
    public ZoomSpot Kept((double Width, double Height) picture, (double Width, double Height) place)
    {
        double wide = Math.Max(0, ((picture.Width * Scale) - place.Width) / 2);
        double high = Math.Max(0, ((picture.Height * Scale) - place.Height) / 2);
        return this with { X = Math.Clamp(X, -wide, wide), Y = Math.Clamp(Y, -high, high) };
    }

    /// <summary>A part of the way to another: all of it moves alike, so what
    /// is held still under the pointer is still all along.</summary>
    public ZoomSpot Towards(ZoomSpot other, double share) => new(
        Scale + ((other.Scale - Scale) * share), X + ((other.X - X) * share), Y + ((other.Y - Y) * share));

    public bool Near(ZoomSpot other) =>
        Math.Abs(other.Scale - Scale) < 0.001 && Math.Abs(other.X - X) < 0.25 && Math.Abs(other.Y - Y) < 0.25;
}
