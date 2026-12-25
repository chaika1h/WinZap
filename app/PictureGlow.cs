namespace WinZap;

/// <summary>
/// What goes round a video call's picture in a window of another shape: the
/// picture's own colours, blurred past telling and darkened, in place of
/// black bars. Made very small (it is stretched over the window, which
/// smooths it further), so it costs next to nothing beside decoding the
/// frame; and each follows the last a part of the way, so it drifts with the
/// picture and doesn't flicker with it.
/// </summary>
internal sealed class PictureGlow
{
    /// <summary>Its longer side, in pixels.</summary>
    private const int Side = 64;
    /// <summary>How far each of the blur's passes reaches.</summary>
    private const int Reach = 4;
    /// <summary>Three of them, one over the other, are as good as a true
    /// (Gaussian) blur.</summary>
    private const int Passes = 3;
    /// <summary>How much of the picture's light is left.</summary>
    private const float Light = 0.55f;
    /// <summary>How far it goes towards each new frame.</summary>
    private const float Follow = 0.25f;
    /// <summary>Samples taken along each side of what one of its pixels covers.</summary>
    private const int Samples = 4;
    private const int Channels = 3;

    private readonly float[] _shown;
    private readonly float[] _now;
    private readonly float[] _next;
    private bool _any;

    public PictureGlow(int pictureWidth, int pictureHeight)
    {
        double scale = (double)Side / Math.Max(pictureWidth, pictureHeight);
        Width = Math.Max(1, (int)Math.Round(pictureWidth * scale));
        Height = Math.Max(1, (int)Math.Round(pictureHeight * scale));
        int size = Width * Height * Channels;
        _shown = new float[size];
        _now = new float[size];
        _next = new float[size];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>From a frame (four bytes a pixel: blue, green, red, alpha)
    /// into a bitmap of its own size, in the same form.</summary>
    public void Draw(ReadOnlySpan<byte> frame, int frameWidth, int frameHeight, Span<byte> into)
    {
        if (frame.Length < frameWidth * frameHeight * 4 || into.Length < Width * Height * 4)
        {
            return;
        }
        Shrink(frame, frameWidth, frameHeight);
        Soften(_now, _next, Width, Height, Channels, Reach);
        float follow = _any ? Follow : 1;
        _any = true;
        for (int from = 0, to = 0; from < _shown.Length; from += Channels, to += 4)
        {
            for (int channel = 0; channel < Channels; channel++)
            {
                float value = _shown[from + channel] += (_now[from + channel] - _shown[from + channel]) * follow;
                into[to + channel] = (byte)((value * Light) + 0.5f);
            }
            into[to + 3] = 255;
        }
    }

    /// <summary>The frame in its size: each pixel the mean of a few points
    /// spread over what it covers.</summary>
    private void Shrink(ReadOnlySpan<byte> frame, int frameWidth, int frameHeight)
    {
        int at = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++, at += Channels)
            {
                int blue = 0, green = 0, red = 0;
                for (int down = 0; down < Samples; down++)
                {
                    int row = ((((y * Samples) + down) * 2) + 1) * frameHeight / (Height * Samples * 2);
                    for (int along = 0; along < Samples; along++)
                    {
                        int column = ((((x * Samples) + along) * 2) + 1) * frameWidth / (Width * Samples * 2);
                        int pixel = ((row * frameWidth) + column) * 4;
                        blue += frame[pixel];
                        green += frame[pixel + 1];
                        red += frame[pixel + 2];
                    }
                }
                _now[at] = blue / (float)(Samples * Samples);
                _now[at + 1] = green / (float)(Samples * Samples);
                _now[at + 2] = red / (float)(Samples * Samples);
            }
        }
    }

    /// <summary>A picture (so many numbers a pixel) blurred where it is,
    /// with another of its size to work in.</summary>
    internal static void Soften(float[] picture, float[] spare, int width, int height, int channels, int reach)
    {
        for (int pass = 0; pass < Passes; pass++)
        {
            // Along the rows, then down the columns.
            Blur(picture, spare, lines: height, line: width * channels, length: width, step: channels, channels, reach);
            Blur(spare, picture, lines: width, line: channels, length: height, step: width * channels, channels, reach);
        }
    }

    /// <summary>Each pixel the mean of its neighbours along the line, the
    /// line's ends going on as they are.</summary>
    private static void Blur(float[] from, float[] into, int lines, int line, int length, int step, int channels, int reach)
    {
        float share = 1f / ((2 * reach) + 1);
        for (int index = 0; index < lines; index++)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                int start = (index * line) + channel;
                float sum = 0;
                for (int near = -reach; near <= reach; near++)
                {
                    sum += from[start + (Math.Clamp(near, 0, length - 1) * step)];
                }
                for (int at = 0; at < length; at++)
                {
                    into[start + (at * step)] = sum * share;
                    sum += from[start + (Math.Min(at + reach + 1, length - 1) * step)]
                        - from[start + (Math.Max(at - reach, 0) * step)];
                }
            }
        }
    }
}
