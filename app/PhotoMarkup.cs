namespace WinZap;

internal readonly record struct MarkupPoint(double X, double Y);

internal sealed record MarkupStroke(List<MarkupPoint> Points, byte R, byte G, byte B, byte A, double ThicknessRatio);

internal readonly record struct MarkupRect(double X, double Y, double W, double H);

/// <summary>
/// Pure-C# BGRA8 pixel baking for Quick Photo Markup in the attach tray:
/// mosaic-pixelates blur/redact boxes, rasterizes alpha-blended freehand draw
/// and highlighter strokes, and crops to the chosen sub-rectangle.
/// All coordinates are normalized to [0..1] of the source image.
/// </summary>
internal static class PhotoMarkup
{
    public static (byte[] Pixels, int Width, int Height) Bake(
        byte[] sourceBgra,
        int width,
        int height,
        IReadOnlyList<MarkupStroke> strokes,
        IReadOnlyList<MarkupRect> blurs,
        MarkupRect? crop)
    {
        if (width <= 0 || height <= 0 || sourceBgra.Length < width * height * 4)
        {
            return (sourceBgra, width, height);
        }

        byte[] buf = new byte[width * height * 4];
        Buffer.BlockCopy(sourceBgra, 0, buf, 0, buf.Length);

        foreach (MarkupRect rect in blurs)
        {
            ApplyMosaic(buf, width, height, rect);
        }

        int longSide = Math.Max(width, height);
        foreach (MarkupStroke stroke in strokes)
        {
            if (stroke.Points.Count == 0)
            {
                continue;
            }
            double radius = Math.Max(1.5, stroke.ThicknessRatio * longSide * 0.5);
            DrawStroke(buf, width, height, stroke, radius);
        }

        if (crop is MarkupRect c && c.W > 0.02 && c.H > 0.02)
        {
            int cx = Math.Clamp((int)Math.Round(c.X * width), 0, Math.Max(0, width - 1));
            int cy = Math.Clamp((int)Math.Round(c.Y * height), 0, Math.Max(0, height - 1));
            int cw = Math.Clamp((int)Math.Round(c.W * width), 16, width - cx);
            int ch = Math.Clamp((int)Math.Round(c.H * height), 16, height - cy);
            if (cw > 0 && ch > 0 && (cx > 0 || cy > 0 || cw < width || ch < height))
            {
                byte[] cropped = new byte[cw * ch * 4];
                int rowBytes = cw * 4;
                for (int row = 0; row < ch; row++)
                {
                    Buffer.BlockCopy(buf, ((cy + row) * width + cx) * 4, cropped, row * rowBytes, rowBytes);
                }
                return (cropped, cw, ch);
            }
        }

        return (buf, width, height);
    }

    private static void ApplyMosaic(byte[] buf, int width, int height, MarkupRect rect)
    {
        int x0 = Math.Clamp((int)Math.Floor(rect.X * width), 0, width);
        int y0 = Math.Clamp((int)Math.Floor(rect.Y * height), 0, height);
        int x1 = Math.Clamp((int)Math.Ceiling((rect.X + rect.W) * width), 0, width);
        int y1 = Math.Clamp((int)Math.Ceiling((rect.Y + rect.H) * height), 0, height);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        // As large a part of the photo at any size: in HD the same number of
        // pixels would leave more of what is hidden to be read.
        int block = Math.Max(10, Math.Max(width, height) / 48);
        for (int by = y0; by < y1; by += block)
        {
            int byEnd = Math.Min(by + block, y1);
            for (int bx = x0; bx < x1; bx += block)
            {
                int bxEnd = Math.Min(bx + block, x1);
                long sb = 0, sg = 0, sr = 0, sa = 0, count = 0;
                for (int y = by; y < byEnd; y++)
                {
                    int rowOffset = y * width * 4;
                    for (int x = bx; x < bxEnd; x++)
                    {
                        int at = rowOffset + x * 4;
                        sb += buf[at];
                        sg += buf[at + 1];
                        sr += buf[at + 2];
                        sa += buf[at + 3];
                        count++;
                    }
                }
                if (count == 0)
                {
                    continue;
                }
                byte ab = (byte)(sb / count);
                byte ag = (byte)(sg / count);
                byte ar = (byte)(sr / count);
                byte aa = (byte)(sa / count);
                for (int y = by; y < byEnd; y++)
                {
                    int rowOffset = y * width * 4;
                    for (int x = bx; x < bxEnd; x++)
                    {
                        int at = rowOffset + x * 4;
                        buf[at] = ab;
                        buf[at + 1] = ag;
                        buf[at + 2] = ar;
                        buf[at + 3] = aa;
                    }
                }
            }
        }
    }

    /// <summary>A line in one coat: how much of each pixel it covers is
    /// worked out for all of it before any colour goes on. Laid on piece by
    /// piece, the highlighter was darker wherever two pieces met, which is
    /// all along it.</summary>
    private static void DrawStroke(byte[] buf, int width, int height, MarkupStroke stroke, double radius)
    {
        double pad = radius + 1;
        int left = Math.Clamp((int)Math.Floor((stroke.Points.Min(point => point.X) * width) - pad), 0, width - 1);
        int right = Math.Clamp((int)Math.Ceiling((stroke.Points.Max(point => point.X) * width) + pad), 0, width - 1);
        int top = Math.Clamp((int)Math.Floor((stroke.Points.Min(point => point.Y) * height) - pad), 0, height - 1);
        int bottom = Math.Clamp((int)Math.Ceiling((stroke.Points.Max(point => point.Y) * height) + pad), 0, height - 1);
        int wide = right - left + 1;
        var covered = new byte[wide * (bottom - top + 1)];

        for (int i = 0; i < Math.Max(1, stroke.Points.Count - 1); i++)
        {
            MarkupPoint from = stroke.Points[i], to = stroke.Points[Math.Min(i + 1, stroke.Points.Count - 1)];
            double x0 = from.X * width, y0 = from.Y * height;
            double dx = (to.X * width) - x0, dy = (to.Y * height) - y0;
            double lenSq = (dx * dx) + (dy * dy);
            int minX = Math.Clamp((int)Math.Floor(Math.Min(x0, x0 + dx) - pad), left, right);
            int maxX = Math.Clamp((int)Math.Ceiling(Math.Max(x0, x0 + dx) + pad), left, right);
            int minY = Math.Clamp((int)Math.Floor(Math.Min(y0, y0 + dy) - pad), top, bottom);
            int maxY = Math.Clamp((int)Math.Ceiling(Math.Max(y0, y0 + dy) + pad), top, bottom);
            for (int y = minY; y <= maxY; y++)
            {
                int row = (y - top) * wide;
                for (int x = minX; x <= maxX; x++)
                {
                    double px = x + 0.5 - x0, py = y + 0.5 - y0;
                    double t = lenSq > 1e-6 ? Math.Clamp(((px * dx) + (py * dy)) / lenSq, 0, 1) : 0;
                    double away = Math.Sqrt(((px - (t * dx)) * (px - (t * dx))) + ((py - (t * dy)) * (py - (t * dy))));
                    byte here = (byte)(Math.Clamp(radius + 0.5 - away, 0, 1) * 255);
                    if (here > covered[row + x - left])
                    {
                        covered[row + x - left] = here;
                    }
                }
            }
        }

        for (int y = top; y <= bottom; y++)
        {
            int row = (y - top) * wide;
            for (int x = left; x <= right; x++)
            {
                byte here = covered[row + x - left];
                if (here > 0)
                {
                    BlendPixel(buf, ((y * width) + x) * 4, stroke.R, stroke.G, stroke.B, stroke.A / 255.0 * (here / 255.0));
                }
            }
        }
    }

    private static void BlendPixel(byte[] buf, int at, byte r, byte g, byte b, double alpha)
    {
        if (alpha >= 0.999)
        {
            buf[at] = b;
            buf[at + 1] = g;
            buf[at + 2] = r;
            buf[at + 3] = 255;
            return;
        }
        double inv = 1.0 - alpha;
        buf[at] = (byte)Math.Clamp(Math.Round(b * alpha + buf[at] * inv), 0, 255);
        buf[at + 1] = (byte)Math.Clamp(Math.Round(g * alpha + buf[at + 1] * inv), 0, 255);
        buf[at + 2] = (byte)Math.Clamp(Math.Round(r * alpha + buf[at + 2] * inv), 0, 255);
        buf[at + 3] = 255;
    }

    /// <summary>Computes the rendered rectangle of an image using <c>Stretch.Uniform</c>
    /// inside a host container of size (<paramref name="hostW"/>, <paramref name="hostH"/>).</summary>
    public static (double Left, double Top, double Width, double Height) FittedImageRect(
        double hostW, double hostH, int imgW, int imgH)
    {
        if (hostW <= 0 || hostH <= 0 || imgW <= 0 || imgH <= 0)
        {
            return (0, 0, Math.Max(1, hostW), Math.Max(1, hostH));
        }
        double scale = Math.Min(hostW / imgW, hostH / imgH);
        double w = imgW * scale;
        double h = imgH * scale;
        return ((hostW - w) * 0.5, (hostH - h) * 0.5, w, h);
    }
}
