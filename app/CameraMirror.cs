namespace WinZap;

/// <summary>A camera's frame made small and turned left to right, as a mirror
/// shows us: the picture in the corner of a video call. The other side gets
/// it the right way round, so that what is written can be read.</summary>
internal static class CameraMirror
{
    /// <param name="light">The frame's light, a byte for each pixel.</param>
    /// <param name="lightStride">How long its rows are.</param>
    /// <param name="colours">Its colours, two bytes for every two by two pixels.</param>
    /// <param name="coloursStride">How long their rows are.</param>
    /// <param name="step">How many pixels, each way, become one.</param>
    /// <param name="width">The small picture's.</param>
    /// <param name="height">The small picture's.</param>
    /// <param name="to">Its pixels, BGRA.</param>
    public static void Draw(ReadOnlySpan<byte> light, int lightStride, ReadOnlySpan<byte> colours, int coloursStride,
        int step, int width, int height, Span<byte> to)
    {
        // Four of the pixels that become one are enough: a quarter and three
        // quarters of the way, both ways.
        int one = step / 4, other = step - 1 - one;
        for (int y = 0; y < height; y++)
        {
            int top = y * step;
            ReadOnlySpan<byte> upper = light.Slice((top + one) * lightStride, width * step);
            ReadOnlySpan<byte> lower = light.Slice((top + other) * lightStride, width * step);
            ReadOnlySpan<byte> colour = colours.Slice((top + (step / 2)) / 2 * coloursStride, ((width * step) + 1) / 2 * 2);
            Span<byte> row = to.Slice(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                int left = x * step;
                int bright = (upper[left + one] + upper[left + other] + lower[left + one] + lower[left + other] + 2) >> 2;
                int pair = (left + (step / 2)) / 2 * 2;
                int u = colour[pair] - 128, v = colour[pair + 1] - 128;
                // As the engine reads the other side's (BT.601, video range).
                int lit = 298 * (bright - 16);
                int at = (width - 1 - x) * 4;
                row[at] = Shade(lit + (516 * u));
                row[at + 1] = Shade(lit - (100 * u) - (208 * v));
                row[at + 2] = Shade(lit + (409 * v));
                row[at + 3] = 0xFF;
            }
        }
    }

    private static byte Shade(int colour) => (byte)Math.Clamp((colour + 128) >> 8, 0, 255);
}
