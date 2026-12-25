namespace WinZap;

/// <summary>
/// Where the people of a group call go in its window: side by side, as large
/// as their pictures can be seen, or one of them large and the others in a
/// strip beside it. Only sums; the tiles are in CallWindow.Tiles.cs.
/// </summary>
internal static class CallGrid
{
    /// <summary>A tile's place, from the upper left of what they are in.</summary>
    public readonly record struct Place(double X, double Y, double Width, double Height);

    /// <summary>The most of a picture that is cut off for it to fill its tile.</summary>
    private const double Cut = 1.0 / 3;
    /// <summary>What a photo is worth beside a picture, by the square it could fill.</summary>
    private const double PhotoWorth = 0.6;
    /// <summary>Another number of columns has to be this much better: with
    /// next to nothing in it, the fewer stay.</summary>
    private const double Better = 1.02;
    /// <summary>The strip is beside the large one in a window this much wider
    /// than high, else under it.</summary>
    private const double Wide = 1.15;

    /// <summary>A picture's size in its tile: large enough to fill it, but
    /// with no more than a third of it cut off.</summary>
    /// <param name="shape">The picture's, wide by high.</param>
    /// <param name="whole">None of it is to be cut off: a screen's, which is
    /// there to be read.</param>
    public static (double Width, double Height) Sized(double shape, double width, double height, bool whole = false)
    {
        double all = Math.Min(width / shape, height), full = Math.Max(width / shape, height);
        double high = whole ? all : Math.Min(full, all / (1 - Cut));
        return (high * shape, high);
    }

    /// <summary>All of them alike, in the number of columns that shows the
    /// most of them; a last row that isn't full is in the middle.</summary>
    /// <param name="shapes">Each picture's, wide by high; 0 for one who has none.</param>
    public static Place[] Even(IReadOnlyList<double> shapes, double width, double height, double gap)
    {
        int count = shapes.Count;
        double most = -1;
        int columns = 1, rows = Math.Max(1, count);
        double wide = 0, high = 0;
        for (int across = 1; across <= count; across++)
        {
            int down = (count + across - 1) / across;
            double w = Math.Max(1, (width - (gap * (across - 1))) / across), h = Math.Max(1, (height - (gap * (down - 1))) / down);
            double seen = 0;
            foreach (double shape in shapes)
            {
                if (shape > 0)
                {
                    (double x, double y) = Sized(shape, w, h);
                    seen += Math.Min(x, w) * Math.Min(y, h);
                }
                else
                {
                    seen += PhotoWorth * Math.Min(w, h) * Math.Min(w, h);
                }
            }
            if (seen > most * Better)
            {
                (most, columns, rows, wide, high) = (seen, across, down, w, h);
            }
        }
        var places = new Place[count];
        for (int at = 0; at < count; at++)
        {
            int row = at / columns;
            int inRow = row == rows - 1 ? count - (columns * (rows - 1)) : columns;
            double left = (width - ((inRow * wide) + ((inRow - 1) * gap))) / 2;
            places[at] = new Place(left + (at % columns * (wide + gap)), row * (high + gap), wide, high);
        }
        return places;
    }

    /// <summary>One of them large, the others in a strip; those it has no
    /// room for have no place, and a last cell for how many they are.</summary>
    public static (Place?[] Places, Place? More) Front(int count, int front, double width, double height, double gap)
    {
        var places = new Place?[count];
        int others = count - 1;
        if (others <= 0)
        {
            places[front] = new Place(0, 0, width, height);
            return (places, null);
        }
        bool beside = width > height * Wide;
        double along = beside ? height : width;
        double thick = beside ? Math.Min(190, width * 0.26) : Math.Min(130, height * 0.24);
        double each = beside ? thick * 0.6 : thick;
        int fit = Math.Max(1, (int)Math.Floor((along + gap) / (each + gap)));
        int cells = Math.Min(others, fit);
        int shown = others <= fit ? others : fit - 1;
        double size = Math.Max(1, Math.Min((along - (gap * (cells - 1))) / cells, each * 1.35));
        double from = (along - ((cells * size) + ((cells - 1) * gap))) / 2;
        Place Cell(int at)
        {
            double start = from + (at * (size + gap));
            return beside ? new Place(width - thick, start, thick, size) : new Place(start, height - thick, size, thick);
        }
        for (int at = 0, cell = 0; at < count; at++)
        {
            if (at == front)
            {
                places[at] = beside ? new Place(0, 0, Math.Max(1, width - thick - gap), height) : new Place(0, 0, width, Math.Max(1, height - thick - gap));
            }
            else if (cell++ < shown)
            {
                places[at] = Cell(cell - 1);
            }
        }
        return (places, others > fit ? Cell(shown) : null);
    }
}
