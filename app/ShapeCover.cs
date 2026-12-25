using System.Globalization;

namespace WinZap;

/// <summary>
/// An icon's shape as how much of each pixel it covers, for the pictures
/// Windows shows outside the window (a notification's, the Jump List's),
/// which are made as files, without XAML and off the UI thread. It reads the
/// path data the icons here are written in: absolute commands, circles as
/// arcs, filled by the nonzero rule.
/// </summary>
internal static class ShapeCover
{
    /// <summary>Lines looked at in each row of pixels.</summary>
    private const int Fine = 8;

    /// <param name="share">How much of the side the icon's own grid of 24 takes, in the middle.</param>
    public static float[] Of(string shape, int side, double share)
    {
        List<(double X1, double Y1, double X2, double Y2)> edges = Edges(shape);
        double scale = side * share / 24, at = side * (1 - share) / 2;
        var cover = new float[side * side];
        var crossed = new List<(double X, int Way)>();
        for (int line = 0; line < side * Fine; line++)
        {
            double y = (((line + 0.5) / Fine) - at) / scale;
            crossed.Clear();
            foreach ((double x1, double y1, double x2, double y2) in edges)
            {
                if (y1 <= y != y2 <= y)
                {
                    crossed.Add((((x1 + ((y - y1) / (y2 - y1) * (x2 - x1))) * scale) + at, y2 > y1 ? 1 : -1));
                }
            }
            crossed.Sort((one, other) => one.X.CompareTo(other.X));
            int inside = 0;
            for (int i = 0; i + 1 < crossed.Count; i++)
            {
                inside += crossed[i].Way;
                if (inside != 0)
                {
                    Add(cover, side, line / Fine, crossed[i].X, crossed[i + 1].X);
                }
            }
        }
        return cover;
    }

    private static void Add(float[] cover, int side, int row, double from, double to)
    {
        from = Math.Max(0, from);
        to = Math.Min(side, to);
        for (int x = (int)from; x < to; x++)
        {
            cover[(row * side) + x] += (float)((Math.Min(to, x + 1) - Math.Max(from, x)) / Fine);
        }
    }

    // --- its outline, in straight pieces ---------------------------------------

    private static List<(double, double, double, double)> Edges(string shape)
    {
        var edges = new List<(double, double, double, double)>();
        double x = 0, y = 0, startX = 0, startY = 0;
        void To(double nextX, double nextY)
        {
            edges.Add((x, y, nextX, nextY));
            (x, y) = (nextX, nextY);
        }
        // Closed whether it says so or not: it is filled.
        void Close() => To(startX, startY);
        int at = 0;
        char command = ' ';
        while (Next(shape, ref at, ref command))
        {
            double N(ref int from) => Number(shape, ref from);
            switch (command)
            {
                case 'F':
                    N(ref at);
                    break;
                case 'M':
                    Close();
                    (x, y) = (startX, startY) = (N(ref at), N(ref at));
                    // More points after it are lines.
                    command = 'L';
                    break;
                case 'L':
                    To(N(ref at), N(ref at));
                    break;
                case 'H':
                    To(N(ref at), y);
                    break;
                case 'V':
                    To(x, N(ref at));
                    break;
                case 'Z':
                    Close();
                    break;
                case 'Q':
                {
                    (double x1, double y1, double x2, double y2) = (N(ref at), N(ref at), N(ref at), N(ref at));
                    Curve(x, y, x + ((x1 - x) * 2 / 3), y + ((y1 - y) * 2 / 3), x2 + ((x1 - x2) * 2 / 3), y2 + ((y1 - y2) * 2 / 3), x2, y2, To);
                    break;
                }
                case 'C':
                {
                    (double x1, double y1, double x2, double y2) = (N(ref at), N(ref at), N(ref at), N(ref at));
                    Curve(x, y, x1, y1, x2, y2, N(ref at), N(ref at), To);
                    break;
                }
                case 'A':
                {
                    double radius = N(ref at);
                    N(ref at); // Circles only: the other radius is the same,
                    N(ref at); // and turning it changes nothing.
                    bool large = N(ref at) != 0, onward = N(ref at) != 0;
                    Arc(x, y, radius, large, onward, N(ref at), N(ref at), To);
                    break;
                }
                default:
                    throw new FormatException($"'{command}' in a shape");
            }
        }
        Close();
        return edges;
    }

    private static void Curve(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, Action<double, double> to)
    {
        const int pieces = 12;
        for (int i = 1; i <= pieces; i++)
        {
            double t = (double)i / pieces, u = 1 - t;
            to((u * u * u * x0) + (3 * u * u * t * x1) + (3 * u * t * t * x2) + (t * t * t * x3),
                (u * u * u * y0) + (3 * u * u * t * y1) + (3 * u * t * t * y2) + (t * t * t * y3));
        }
    }

    private static void Arc(double x0, double y0, double radius, bool large, bool onward, double x1, double y1, Action<double, double> to)
    {
        double dx = x1 - x0, dy = y1 - y0, apart = Math.Sqrt((dx * dx) + (dy * dy));
        if (apart < 1e-9)
        {
            return;
        }
        // Too small to reach, it is as large as it takes.
        radius = Math.Max(radius, apart / 2);
        double off = Math.Sqrt(Math.Max(0, (radius * radius) - (apart * apart / 4))) * (large == onward ? -1 : 1);
        double middleX = ((x0 + x1) / 2) - (dy / apart * off), middleY = ((y0 + y1) / 2) + (dx / apart * off);
        double from = Math.Atan2(y0 - middleY, x0 - middleX), turn = Math.Atan2(y1 - middleY, x1 - middleX) - from;
        if (onward && turn < 0)
        {
            turn += 2 * Math.PI;
        }
        else if (!onward && turn > 0)
        {
            turn -= 2 * Math.PI;
        }
        int pieces = Math.Max(2, (int)Math.Ceiling(Math.Abs(turn) / 0.2));
        for (int i = 1; i < pieces; i++)
        {
            double angle = from + (turn * i / pieces);
            to(middleX + (radius * Math.Cos(angle)), middleY + (radius * Math.Sin(angle)));
        }
        to(x1, y1);
    }

    /// <summary>On to the next command, or to more numbers for the same one.</summary>
    private static bool Next(string shape, ref int at, ref char command)
    {
        while (at < shape.Length && shape[at] is ' ' or ',')
        {
            at++;
        }
        if (at >= shape.Length)
        {
            return false;
        }
        if (char.IsAsciiLetter(shape[at]))
        {
            command = shape[at++];
        }
        return true;
    }

    private static double Number(string shape, ref int at)
    {
        while (shape[at] is ' ' or ',')
        {
            at++;
        }
        int from = at;
        while (at < shape.Length && (char.IsAsciiDigit(shape[at]) || shape[at] is '.' or '-'))
        {
            at++;
        }
        return double.Parse(shape.AsSpan(from, at - from), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
