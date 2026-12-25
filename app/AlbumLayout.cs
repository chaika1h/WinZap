namespace WinZap;

/// <summary>Where one photo of an album stands in its bubble.</summary>
internal readonly record struct AlbumBox(double X, double Y, double Width, double Height)
{
    public double Bottom => Y + Height;
}

/// <summary>
/// How an album's photos (the first four) stand together: in their own
/// shapes, filling the bubble's width, so a tall photo isn't cut to its
/// middle. Two stand side by side, or one over the other when both are wide;
/// of three the first is the big one, beside the others or over them; more
/// are two rows of two. Only what would be too tall or too thin is cropped.
/// </summary>
internal static class AlbumLayout
{
    public const double Width = 316;
    private const double Gap = 3;

    /// <summary>The tallest a row is: alone, and with another under it.</summary>
    private const double Tallest = 340, TallestOfTwo = 210;

    /// <summary>A photo's shape (width over height) as far as it is kept:
    /// thinner or wider than these it is cropped.</summary>
    private const double Thinnest = 0.5, Widest = 2;

    /// <summary>The boxes of photos of these shapes, two to four of them.</summary>
    public static AlbumBox[] Of(IReadOnlyList<double> shapes) => shapes.Count switch
    {
        < 2 => Array.Empty<AlbumBox>(),
        2 when Math.Min(shapes[0], shapes[1]) > 1.2 => Under(Whole(shapes[0]), Whole(shapes[1])),
        2 => Row(shapes[0], shapes[1], Tallest),
        3 when shapes[0] < 1 => Beside(shapes[0], shapes[1], shapes[2]),
        3 => Under(Whole(shapes[0]), Row(shapes[1], shapes[2], TallestOfTwo)),
        _ => Under(Row(shapes[0], shapes[1], TallestOfTwo), Row(shapes[2], shapes[3], TallestOfTwo)),
    };

    /// <summary>One photo as wide as the bubble.</summary>
    private static AlbumBox[] Whole(double shape) =>
        new[] { new AlbumBox(0, 0, Width, Math.Round(Width / Math.Clamp(shape, 1.5, 2.5))) };

    /// <summary>Two side by side, as tall as each other.</summary>
    private static AlbumBox[] Row(double first, double second, double tallest)
    {
        (first, second) = (Math.Clamp(first, Thinnest, Widest), Math.Clamp(second, Thinnest, Widest));
        double room = Width - Gap;
        double height = Math.Round(Math.Min(tallest, room / (first + second)));
        double left = Math.Round(room * first / (first + second));
        return new[] { new AlbumBox(0, 0, left, height), new AlbumBox(left + Gap, 0, room - left, height) };
    }

    /// <summary>The first at the left, the two others over each other at its
    /// right, together as tall as it.</summary>
    private static AlbumBox[] Beside(double first, double second, double third)
    {
        first = Math.Max(first, Thinnest);
        // How tall each of the two is for its width.
        (second, third) = (1 / Math.Clamp(second, 0.75, Widest), 1 / Math.Clamp(third, 0.75, Widest));
        double room = Width - Gap;
        double height = Math.Round(Math.Min(Tallest, ((room * (second + third)) + Gap) / (1 + (first * (second + third)))));
        double left = Math.Round(Math.Min(height * first, Width * 0.6));
        double upper = Math.Round((height - Gap) * second / (second + third));
        return new[]
        {
            new AlbumBox(0, 0, left, height),
            new AlbumBox(left + Gap, 0, room - left, upper),
            new AlbumBox(left + Gap, upper + Gap, room - left, height - Gap - upper),
        };
    }

    /// <summary>One row over another.</summary>
    private static AlbumBox[] Under(AlbumBox[] upper, AlbumBox[] lower)
    {
        double top = upper[0].Bottom + Gap;
        return upper.Concat(lower.Select(box => box with { Y = top })).ToArray();
    }
}
