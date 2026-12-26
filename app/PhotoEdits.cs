namespace WinZap;

/// <summary>Which sides of a crop's frame are held: two of them at a corner,
/// all four to move it as it is.</summary>
[Flags]
internal enum CropSide
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    All = Left | Top | Right | Bottom,
}

/// <summary>
/// What was done to a photo before sending it: lines drawn on it, places
/// hidden, and the part of it that is sent. Kept beside the photo and never
/// drawn into it until it is sent, so each can still be changed, and the
/// photo made again in HD without losing any. One of these doesn't change:
/// every step makes the next. Places are parts of the photo's width and
/// height as it is turned now.
/// </summary>
internal sealed record PhotoEdits(
    IReadOnlyList<MarkupStroke> Strokes,
    IReadOnlyList<MarkupRect> Blurs,
    MarkupRect Crop,
    double Shape)
{
    public static readonly PhotoEdits None = new(Array.Empty<MarkupStroke>(), Array.Empty<MarkupRect>(), MarkupRect.Whole, 0);

    public bool Cropped => Crop.X > 0.001 || Crop.Y > 0.001 || Crop.W < 0.999 || Crop.H < 0.999;

    public bool Any => Strokes.Count > 0 || Blurs.Count > 0 || Cropped;

    public PhotoEdits Drawn(MarkupStroke stroke) => this with { Strokes = (MarkupStroke[])[.. Strokes, stroke] };

    public PhotoEdits Hidden(MarkupRect place) => this with { Blurs = (MarkupRect[])[.. Blurs, place] };

    public PhotoEdits WithoutLastStroke() => this with { Strokes = Strokes.Take(Strokes.Count - 1).ToArray() };

    public PhotoEdits WithoutLastBlur() => this with { Blurs = Blurs.Take(Blurs.Count - 1).ToArray() };

    /// <summary>The same on the photo turned a quarter to the right.</summary>
    public PhotoEdits Turned() => new(
        Strokes.Select(stroke => stroke with { Points = stroke.Points.ConvertAll(point => new MarkupPoint(1 - point.Y, point.X)) }).ToArray(),
        Blurs.Select(Turn).ToArray(),
        Turn(Crop),
        Shape > 0 ? 1 / Shape : 0);

    private static MarkupRect Turn(MarkupRect place) => new(1 - place.Y - place.H, place.X, place.H, place.W);

    // --- the crop's frame --------------------------------------------------------

    /// <summary>The largest frame of a shape (its width over its height; 0:
    /// any, so all of it), in the middle.</summary>
    /// <param name="aspect">The photo's own width over its height.</param>
    public static MarkupRect Fitted(double shape, double aspect)
    {
        if (shape <= 0 || aspect <= 0)
        {
            return MarkupRect.Whole;
        }
        double wide = Math.Min(1, shape / aspect), high = Math.Min(1, aspect / shape);
        return new MarkupRect((1 - wide) / 2, (1 - high) / 2, wide, high);
    }

    /// <summary>A frame after its held sides moved by so much: it stays on
    /// the photo, keeps its shape if it has one, and gets no smaller than
    /// <paramref name="leastWide"/> and <paramref name="leastHigh"/>.</summary>
    public static MarkupRect Dragged(
        MarkupRect frame, CropSide held, double x, double y, double shape, double aspect, double leastWide, double leastHigh)
    {
        if (held == CropSide.All)
        {
            return frame with { X = Math.Clamp(frame.X + x, 0, 1 - frame.W), Y = Math.Clamp(frame.Y + y, 0, 1 - frame.H) };
        }
        double right = frame.X + frame.W, foot = frame.Y + frame.H;
        leastWide = Math.Min(leastWide, frame.W);
        leastHigh = Math.Min(leastHigh, frame.H);
        if (shape <= 0 || aspect <= 0)
        {
            double left = held.HasFlag(CropSide.Left) ? Math.Clamp(frame.X + x, 0, right - leastWide) : frame.X;
            double top = held.HasFlag(CropSide.Top) ? Math.Clamp(frame.Y + y, 0, foot - leastHigh) : frame.Y;
            right = held.HasFlag(CropSide.Right) ? Math.Clamp(right + x, frame.X + leastWide, 1) : right;
            foot = held.HasFlag(CropSide.Bottom) ? Math.Clamp(foot + y, frame.Y + leastHigh, 1) : foot;
            return new MarkupRect(left, top, right - left, foot - top);
        }
        // Its height for each part of its width, both as parts of the photo.
        double tall = aspect / shape;
        bool sideways = (held & (CropSide.Left | CropSide.Right)) != 0, upDown = (held & (CropSide.Top | CropSide.Bottom)) != 0;
        double byWidth = frame.W + (held.HasFlag(CropSide.Left) ? -x : x);
        double byHeight = (frame.H + (held.HasFlag(CropSide.Top) ? -y : y)) / tall;
        double wide = sideways && upDown ? Math.Max(byWidth, byHeight) : sideways ? byWidth : byHeight;
        // The side across frame the one held stays; with one side held, the
        // other two go the same way frame the middle.
        double middleX = frame.X + (frame.W / 2), middleY = frame.Y + (frame.H / 2);
        double roomWide = held.HasFlag(CropSide.Left) ? right : held.HasFlag(CropSide.Right) ? 1 - frame.X : 2 * Math.Min(middleX, 1 - middleX);
        double roomHigh = held.HasFlag(CropSide.Top) ? foot : held.HasFlag(CropSide.Bottom) ? 1 - frame.Y : 2 * Math.Min(middleY, 1 - middleY);
        double most = Math.Min(roomWide, roomHigh / tall);
        wide = Math.Clamp(wide, Math.Min(most, Math.Max(leastWide, leastHigh / tall)), most);
        double high = wide * tall;
        return new MarkupRect(
            held.HasFlag(CropSide.Left) ? right - wide : held.HasFlag(CropSide.Right) ? frame.X : middleX - (wide / 2),
            held.HasFlag(CropSide.Top) ? foot - high : held.HasFlag(CropSide.Bottom) ? frame.Y : middleY - (high / 2),
            wide,
            high);
    }
}
