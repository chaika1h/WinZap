namespace WinZap;

/// <summary>Where one photo or card of a gallery is, and what decides it.</summary>
internal class GalleryBox
{
    /// <summary>A photo's width for its height; how high a card has to be.</summary>
    public double Ratio = 1, High;
    public double X, Y, Width, Height;
}

/// <summary>What stands under one heading, and where that is.</summary>
internal class GalleryGroup<T> where T : GalleryBox
{
    public readonly List<T> Boxes = new();
    public double X, Y, Width;
    /// <summary>Where each row starts, as last laid out, and the count after
    /// the last one; empty when the group isn't rows of its own.</summary>
    public readonly List<int> Rows = new();
}

/// <summary>What a gallery is laid out by: the window's, or a chat's pane;
/// how high a row of photos is, and into how many columns cards go at most.</summary>
internal sealed record GalleryShape(double Tall, double Most, int Docs, int Links)
{
    /// <summary>A photo's row in the window: how high it should be, and at most.</summary>
    public static readonly GalleryShape Window = new(184, 232, 2, 3);
    public static readonly GalleryShape Pane = new(118, 168, 1, 1);
}

/// <summary>
/// The arithmetic of a gallery (MediaGallery): photos in rows as wide as the
/// page, each in its own shape; cards in columns. A stretch of time with too
/// few to fill a row has the next ones beside it, each under its own heading,
/// so that a day with one photo doesn't leave the rest of its row empty.
/// </summary>
internal static class GalleryLayout
{
    /// <summary>From a heading's top to what is under it.</summary>
    public const double Head = 36;
    public const double PhotoGap = 6, CardGap = 10;
    /// <summary>Between one stretch and the next: down, and side by side.</summary>
    private const double Below = 20, Beside = 26;
    /// <summary>A photo's shape is kept, within these.</summary>
    private const double Narrowest = 0.6, Widest = 1.9;
    /// <summary>How many photos are put into rows at a time.</summary>
    private const int Batch = 60;

    /// <summary>A photo's shape, for its row; a square, when it isn't known.</summary>
    public static double RatioOf(int width, int height) =>
        width > 0 && height > 0 ? Math.Clamp((double)width / height, Narrowest, Widest) : 1;

    /// <summary>Photos: where each goes, and how high it all is.</summary>
    public static double Photos<T>(IReadOnlyList<GalleryGroup<T>> groups, double width, GalleryShape shape) where T : GalleryBox
    {
        double y = 0;
        for (int at = 0; at < groups.Count;)
        {
            GalleryGroup<T> group = groups[at];
            (double shapes, double gaps) = Sum(group.Boxes, 0, group.Boxes.Count);
            if (shapes * shape.Most + gaps >= width)
            {
                y = Rows(group, y, width, shape) + Below;
                at++;
                continue;
            }
            // Too few to fill a row: the ones after it beside it, while they fit.
            group.Rows.Clear();
            int run = 1;
            for (; at + run < groups.Count; run++)
            {
                List<T> next = groups[at + run].Boxes;
                (double more, double between) = Sum(next, 0, next.Count);
                if ((shapes + more) * shape.Tall * 0.82 + gaps + Beside + between > width)
                {
                    break;
                }
                shapes += more;
                gaps += Beside + between;
            }
            double high = Math.Min(shape.Most, (width - gaps) / shapes);
            double x = 0;
            for (int one = at; one < at + run; one++)
            {
                GalleryGroup<T> beside = groups[one];
                beside.Rows.Clear();
                (beside.X, beside.Y) = (x, y);
                Row(beside.Boxes, 0, beside.Boxes.Count, x, y + Head, high);
                (double own, double between) = Sum(beside.Boxes, 0, beside.Boxes.Count);
                beside.Width = own * high + between;
                x += beside.Width + Beside;
            }
            // Alone, its heading has the page to itself.
            if (run == 1)
            {
                group.Width = width;
            }
            y += Head + high + Below;
            at += run;
        }
        return y;
    }

    private static (double Shapes, double Gaps) Sum<T>(List<T> boxes, int from, int to) where T : GalleryBox
    {
        double shapes = 0;
        for (int index = from; index < to; index++)
        {
            shapes += boxes[index].Ratio;
        }
        return (shapes, PhotoGap * Math.Max(0, to - from - 1));
    }

    private static void Row<T>(List<T> boxes, int from, int to, double x, double y, double high) where T : GalleryBox
    {
        for (int index = from; index < to; index++)
        {
            T box = boxes[index];
            (box.X, box.Y, box.Width, box.Height) = (x, y, box.Ratio * high, high);
            x += box.Width + PhotoGap;
        }
    }

    /// <summary>One group in rows across the page; how far down it goes.
    /// Those laid out before stay as they were when more photos come after
    /// them (only the last is made again), so nothing on screen moves.</summary>
    private static double Rows<T>(GalleryGroup<T> group, double y, double width, GalleryShape shape) where T : GalleryBox
    {
        List<T> boxes = group.Boxes;
        List<int> rows = group.Rows;
        if (rows.Count > 0 && rows[^1] != boxes.Count)
        {
            // The count at its end, and the last row's start.
            rows.RemoveAt(rows.Count - 1);
        }
        else if (rows.Count == 0)
        {
            rows.Add(0);
        }
        while (rows[^1] < boxes.Count)
        {
            int from = rows[^1], to = Math.Min(boxes.Count, from + Batch);
            List<int> starts = Split(boxes, from, to, width, shape.Tall);
            // The last row of a batch waits for what comes after it.
            int whole = to < boxes.Count && starts.Count > 1 ? starts.Count - 1 : starts.Count;
            for (int row = 1; row < whole; row++)
            {
                rows.Add(starts[row]);
            }
            rows.Add(whole < starts.Count ? starts[whole] : to);
        }
        (group.X, group.Y, group.Width) = (0, y, width);
        y += Head;
        for (int row = 0; row + 1 < rows.Count; row++)
        {
            (double shapes, double gaps) = Sum(boxes, rows[row], rows[row + 1]);
            double high = Math.Min(shape.Most * 1.15, (width - gaps) / shapes);
            Row(boxes, rows[row], rows[row + 1], 0, y, high);
            y += high + PhotoGap;
        }
        return y - PhotoGap;
    }

    /// <summary>Where the rows of these photos start: of all the ways to
    /// break them into as many rows as they need, the one that leaves the
    /// rows most alike in height.</summary>
    private static List<int> Split<T>(List<T> boxes, int from, int to, double width, double tall) where T : GalleryBox
    {
        int count = to - from;
        (double shapes, double gaps) = Sum(boxes, from, to);
        int rows = Math.Clamp((int)Math.Round((shapes * tall + gaps) / width), 1, count);
        var before = new double[count + 1];
        for (int index = 0; index < count; index++)
        {
            before[index + 1] = before[index] + boxes[from + index].Ratio;
        }
        double each = shapes / rows;
        var best = new double[rows + 1, count + 1];
        var start = new int[rows + 1, count + 1];
        for (int end = 1; end <= count; end++)
        {
            best[0, end] = double.PositiveInfinity;
        }
        for (int row = 1; row <= rows; row++)
        {
            for (int end = 0; end <= count; end++)
            {
                best[row, end] = double.PositiveInfinity;
                for (int first = row - 1; first < end; first++)
                {
                    double off = before[end] - before[first] - each;
                    double sum = best[row - 1, first] + off * off;
                    if (sum < best[row, end])
                    {
                        best[row, end] = sum;
                        start[row, end] = first;
                    }
                }
            }
        }
        var starts = new List<int>();
        for (int row = rows, end = count; row > 0; row--)
        {
            end = start[row, end];
            starts.Insert(0, from + end);
        }
        return starts;
    }

    /// <summary>How many columns of cards: as many as are wanted, or as fit
    /// with none narrower than this.</summary>
    public static int Columns(double width, int most, double narrowest) =>
        Math.Clamp((int)((width + CardGap) / (narrowest + CardGap)), 1, most);

    /// <summary>Cards in columns, a row as high as the highest in it.</summary>
    public static double Cards<T>(IReadOnlyList<GalleryGroup<T>> groups, double width, int columns) where T : GalleryBox
    {
        double wide = (width - CardGap * (columns - 1)) / columns;
        double y = 0;
        for (int at = 0; at < groups.Count;)
        {
            // Beside it, the ones after it while all of them fit on one row.
            int run = 1, used = groups[at].Boxes.Count;
            while (at + run < groups.Count && used + groups[at + run].Boxes.Count <= columns)
            {
                used += groups[at + run].Boxes.Count;
                run++;
            }
            double low = y;
            if (run == 1)
            {
                GalleryGroup<T> group = groups[at];
                (group.X, group.Y, group.Width) = (0, y, width);
                low = y + Head;
                for (int row = 0; row < group.Boxes.Count; row += columns)
                {
                    List<T> cards = group.Boxes.GetRange(row, Math.Min(columns, group.Boxes.Count - row));
                    double high = cards.Max(card => card.High);
                    for (int column = 0; column < cards.Count; column++)
                    {
                        T card = cards[column];
                        (card.X, card.Y, card.Width, card.Height) = (column * (wide + CardGap), low, wide, high);
                    }
                    low += high + CardGap;
                }
                low -= CardGap;
            }
            else
            {
                double high = groups.Skip(at).Take(run).Max(group => group.Boxes.Max(card => card.High));
                int column = 0;
                foreach (GalleryGroup<T> group in groups.Skip(at).Take(run))
                {
                    (group.X, group.Y) = (column * (wide + CardGap), y);
                    group.Width = group.Boxes.Count * (wide + CardGap) - CardGap;
                    foreach (T card in group.Boxes)
                    {
                        (card.X, card.Y, card.Width, card.Height) = (column * (wide + CardGap), y + Head, wide, high);
                        column++;
                    }
                }
                low = y + Head + high;
            }
            y = low + Below;
            at += run;
        }
        return y;
    }
}
