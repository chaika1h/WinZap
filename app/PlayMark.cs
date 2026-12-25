namespace WinZap;

/// <summary>
/// Whether a picture already has a play button drawn into its middle, as the
/// ones Instagram, X and TikTok give for a video's link do: a white triangle,
/// its corners rounded, on a dark see-through disc. With ours over it there
/// were two, one inside the other. It is told by its shape, not by the site:
/// the same site's older links come without it.
/// </summary>
internal static class PlayMark
{
    /// <summary>Nothing darker than this is of the triangle: behind it a white
    /// picture, seen through the disc, is a light grey.</summary>
    private const int White = 190;

    /// <param name="bgra">The picture, four bytes a pixel, row after row.</param>
    public static bool In(ReadOnlySpan<byte> bgra, int width, int height)
    {
        int side = Math.Min(width, height);
        if (side < 60 || bgra.Length < width * height * 4)
        {
            return false;
        }
        // The white patch the middle of the picture is in, no bigger than
        // such a triangle gets: one that goes on is only a white picture.
        int reach = Math.Max(5, (int)(side * 0.14));
        int left = width / 2 - reach;
        int top = height / 2 - reach;
        int span = reach * 2 + 1;
        var patch = new bool[span * span];
        var next = new Stack<int>();
        int middle = reach * span + reach;
        if (!IsWhite(bgra, width, width / 2, height / 2))
        {
            return false;
        }
        patch[middle] = true;
        next.Push(middle);
        int count = 0, minX = span, maxX = 0, minY = span, maxY = 0;
        while (next.Count > 0)
        {
            int at = next.Pop();
            int x = at % span;
            int y = at / span;
            if (x == 0 || y == 0 || x == span - 1 || y == span - 1)
            {
                return false;
            }
            count++;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
            foreach (int beside in (ReadOnlySpan<int>)[at - 1, at + 1, at - span, at + span])
            {
                if (!patch[beside] && IsWhite(bgra, width, left + beside % span, top + beside / span))
                {
                    patch[beside] = true;
                    next.Push(beside);
                }
            }
        }
        // As big as the buttons are, nearly as wide as tall, about the middle.
        int wide = maxX - minX + 1;
        int tall = maxY - minY + 1;
        if (tall < side * 0.05 || tall < 5 || (double)wide / tall is < 0.7 or > 1.15
            || Math.Abs((minX + maxX) / 2.0 - reach) > side * 0.03 + 1
            || Math.Abs((minY + maxY) / 2.0 - reach) > side * 0.02 + 1)
        {
            return false;
        }
        // And a triangle pointing right: how much of it and of a true one
        // is both's.
        int both = 0, ideal = 0;
        for (int y = 0; y < tall; y++)
        {
            for (int x = 0; x < wide; x++)
            {
                bool inside = Math.Abs((y + 0.5) / tall - 0.5) <= (1 - (x + 0.5) / wide) / 2 + 0.06;
                ideal += inside ? 1 : 0;
                both += inside && patch[(minY + y) * span + minX + x] ? 1 : 0;
            }
        }
        return both >= Alike * (ideal + count - both);
    }

    /// <summary>How alike the two must be, from 0 to 1.</summary>
    internal const double Alike = 0.8;

    private static bool IsWhite(ReadOnlySpan<byte> bgra, int width, int x, int y)
    {
        int at = (y * width + x) * 4;
        return bgra[at] >= White && bgra[at + 1] >= White && bgra[at + 2] >= White;
    }
}
