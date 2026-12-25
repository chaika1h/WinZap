namespace WinZap;

/// <summary>
/// What is left to see of a row while others go over it. The rows of the
/// chat list have no ground of their own (Windows' Mica shows through, in a
/// colour of the wallpaper's that no brush has), so one going over another
/// can't hide it: the one under it is cut where they overlap.
/// </summary>
internal static class Passing
{
    /// <summary>A row on its way: its top at rest, how far from there it
    /// starts, and its height.</summary>
    public readonly record struct Way(double Top, double From, double Height)
    {
        /// <summary>Its top with that part of the way gone (0 to 1).</summary>
        public double At(double gone) => Top + From * (1 - gone);
    }

    /// <summary>The part of a row that shows, from its own top: the largest
    /// one that no row over it covers. None at all is a part with no height,
    /// at the edge it went or will come by.</summary>
    public static (double Top, double Bottom) Shown(Way row, IReadOnlyList<Way> over, double gone)
    {
        double top = row.At(gone);
        var covers = new List<(double Top, double Bottom)>(over.Count);
        foreach (Way way in over)
        {
            double from = way.At(gone) - top;
            if (from < row.Height && from + way.Height > 0)
            {
                covers.Add((from, from + way.Height));
            }
        }
        if (covers.Count == 0)
        {
            return (0, row.Height);
        }
        covers.Sort((one, other) => one.Top.CompareTo(other.Top));
        (double Top, double Bottom) best = (0, 0);
        double free = 0;
        foreach ((double from, double to) in covers)
        {
            if (from - free > best.Bottom - best.Top)
            {
                best = (free, from);
            }
            free = Math.Max(free, to);
        }
        if (row.Height - free > best.Bottom - best.Top)
        {
            best = (free, row.Height);
        }
        if (best.Bottom > best.Top)
        {
            return best;
        }
        double above = -covers[0].Top, below = free - row.Height;
        return above <= below ? (0, 0) : (row.Height, row.Height);
    }

    /// <summary>How far along a curve (as CSS's cubic-bezier) is at that part
    /// of its time (0 to 1).</summary>
    public static double Gone((double X1, double Y1, double X2, double Y2) curve, double time)
    {
        if (time <= 0 || time >= 1)
        {
            return Math.Clamp(time, 0, 1);
        }
        static double On(double one, double two, double at) =>
            (3 * (1 - at) * (1 - at) * at * one) + (3 * (1 - at) * at * at * two) + (at * at * at);
        double low = 0, high = 1;
        for (int step = 0; step < 30; step++)
        {
            double middle = (low + high) / 2;
            if (On(curve.X1, curve.X2, middle) < time)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }
        return On(curve.Y1, curve.Y2, (low + high) / 2);
    }
}
