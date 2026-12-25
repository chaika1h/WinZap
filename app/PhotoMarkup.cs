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
            if (stroke.Points.Count == 1)
            {
                DrawDisc(buf, width, height, stroke.Points[0].X * width, stroke.Points[0].Y * height, radius, stroke.R, stroke.G, stroke.B, stroke.A);
                continue;
            }
            for (int i = 1; i < stroke.Points.Count; i++)
            {
                double x0 = stroke.Points[i - 1].X * width;
                double y0 = stroke.Points[i - 1].Y * height;
                double x1 = stroke.Points[i].X * width;
                double y1 = stroke.Points[i].Y * height;
                DrawSegment(buf, width, height, x0, y0, x1, y1, radius, stroke.R, stroke.G, stroke.B, stroke.A);
            }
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

        int block = Math.Clamp(Math.Max(width, height) / 48, 10, 28);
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

    private static void DrawSegment(
        byte[] buf, int width, int height,
        double x0, double y0, double x1, double y1,
        double radius, byte r, byte g, byte b, byte a)
    {
        double dx = x1 - x0;
        double dy = y1 - y0;
        double lenSq = dx * dx + dy * dy;
        double pad = radius + 1.0;

        int minX = Math.Clamp((int)Math.Floor(Math.Min(x0, x1) - pad), 0, width - 1);
        int maxX = Math.Clamp((int)Math.Ceiling(Math.Max(x0, x1) + pad), 0, width - 1);
        int minY = Math.Clamp((int)Math.Floor(Math.Min(y0, y1) - pad), 0, height - 1);
        int maxY = Math.Clamp((int)Math.Ceiling(Math.Max(y0, y1) + pad), 0, height - 1);

        for (int y = minY; y <= maxY; y++)
        {
            int rowOffset = y * width * 4;
            for (int x = minX; x <= maxX; x++)
            {
                double px = x + 0.5;
                double py = y + 0.5;
                double t = lenSq > 1e-6 ? Math.Clamp(((px - x0) * dx + (py - y0) * dy) / lenSq, 0.0, 1.0) : 0.0;
                double cx = x0 + t * dx;
                double cy = y0 + t * dy;
                double dist = Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
                double cov = Math.Clamp(radius + 0.5 - dist, 0.0, 1.0);
                if (cov <= 0)
                {
                    continue;
                }
                double alpha = (a / 255.0) * cov;
                BlendPixel(buf, rowOffset + x * 4, r, g, b, alpha);
            }
        }
    }

    private static void DrawDisc(
        byte[] buf, int width, int height,
        double cx, double cy, double radius,
        byte r, byte g, byte b, byte a)
    {
        DrawSegment(buf, width, height, cx, cy, cx, cy, radius, r, g, b, a);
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
