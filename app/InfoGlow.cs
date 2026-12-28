using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace WinZap;

/// <summary>
/// The light at the top of an info pane: the colours of the picture under it,
/// blurred past telling and fading out downwards. Made once, very small, off
/// the window's thread, and stretched over the pane, which smooths it
/// further. Without a picture, its default one's colour.
/// </summary>
internal static class InfoGlow
{
    /// <summary>How tall it is on the pane.</summary>
    public const double Height = 330;

    /// <summary>Its pixels, and as many more round them for the blur to
    /// take from, so that the picture's edges don't show.</summary>
    private const int Wide = 56, Tall = 44, Round = 7;
    private const int Reach = 6;
    /// <summary>How much livelier than the picture: a blur dulls colours.</summary>
    private const float Lively = 1.3f;
    /// <summary>Where it starts to fade, of its height.</summary>
    private const float Whole = 0.25f;
    private const int Channels = 3;
    private const int Kept = 48;

    /// <summary>Those made lately, by their picture (and when it was
    /// written): going back to somebody, theirs is there at once.</summary>
    private static readonly Dictionary<string, WriteableBitmap> Made = new();
    private static readonly Queue<string> Order = new();

    private static string KeyOf(string path) => $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}";

    /// <summary>A picture's glow, if it was made already.</summary>
    public static WriteableBitmap? Known(string path) => Made.GetValueOrDefault(KeyOf(path));

    /// <summary>A picture's glow; null when Windows can't read it.</summary>
    public static async Task<WriteableBitmap?> Of(string path)
    {
        string key = KeyOf(path);
        if (Made.TryGetValue(key, out WriteableBitmap? made))
        {
            return made;
        }
        byte[]? pixels = await Task.Run(async () =>
        {
            try
            {
                return await DrawAsync(await File.ReadAllBytesAsync(path), Fade);
            }
            catch (Exception)
            {
                return null;
            }
        });
        return pixels is null ? null : Keep(key, pixels);
    }

    /// <summary>How much of the window's own ground a photo's light leaves,
    /// and how light or dark it may be at most, for the words on it.</summary>
    private const float Behindness = 0.4f, LightestInDark = 120, DarkestInLight = 165;

    /// <summary>A photo's light over a whole window, behind it: the same all
    /// the way down, and in either theme no nearer to the words' own colour
    /// than they can be read on. Null when Windows can't read the picture.</summary>
    public static async Task<WriteableBitmap?> Behind(string name, byte[] picture, bool dark)
    {
        string key = $"{(dark ? "dark" : "light")}|{name}";
        if (Made.TryGetValue(key, out WriteableBitmap? made))
        {
            return made;
        }
        byte[]? pixels = await Task.Run(() => DrawAsync(picture, (light, across, round) => Even(light, across, round, dark)));
        return pixels is null ? null : Keep(key, pixels);
    }

    /// <summary>One colour's.</summary>
    public static WriteableBitmap Of(Color colour)
    {
        string key = colour.ToString();
        if (Made.TryGetValue(key, out WriteableBitmap? made))
        {
            return made;
        }
        var light = new float[Wide * Tall * Channels];
        for (int at = 0; at < light.Length; at += Channels)
        {
            (light[at], light[at + 1], light[at + 2]) = (colour.B, colour.G, colour.R);
        }
        return Keep(key, Fade(light, Wide, 0));
    }

    /// <summary>A light of one colour, strongest a little over the middle and
    /// gone towards the edges.</summary>
    public static Microsoft.UI.Xaml.Media.RadialGradientBrush Light(Color tone, byte strength)
    {
        var middle = new Windows.Foundation.Point(0.5, 0.36);
        return new Microsoft.UI.Xaml.Media.RadialGradientBrush
        {
            Center = middle,
            GradientOrigin = middle,
            RadiusX = 0.65,
            RadiusY = 0.47,
            GradientStops =
            {
                new Microsoft.UI.Xaml.Media.GradientStop { Color = Color.FromArgb(strength, tone.R, tone.G, tone.B), Offset = 0 },
                new Microsoft.UI.Xaml.Media.GradientStop { Color = Color.FromArgb(0, tone.R, tone.G, tone.B), Offset = 1 },
            },
        };
    }

    /// <summary>A picture's glow as one colour: the light round it where there
    /// is no room for all of them.</summary>
    public static async Task<Color?> Tone(string path)
    {
        if (await Of(path) is not { } glow)
        {
            return null;
        }
        byte[] pixels = glow.PixelBuffer.ToArray();
        // Those at the top, which don't fade yet.
        int whole = (int)(Tall * Whole) * Wide;
        long red = 0, green = 0, blue = 0;
        for (int at = 0; at < whole * 4; at += 4)
        {
            (blue, green, red) = (blue + pixels[at], green + pixels[at + 1], red + pixels[at + 2]);
        }
        return Color.FromArgb(0xFF, (byte)(red / whole), (byte)(green / whole), (byte)(blue / whole));
    }

    private static WriteableBitmap Keep(string key, byte[] pixels)
    {
        var bitmap = new WriteableBitmap(Wide, Tall);
        pixels.CopyTo(0, bitmap.PixelBuffer, 0, pixels.Length);
        bitmap.Invalidate();
        if (Made.TryAdd(key, bitmap))
        {
            Order.Enqueue(key);
            if (Order.Count > Kept)
            {
                Made.Remove(Order.Dequeue());
            }
        }
        return bitmap;
    }

    /// <summary>Out of sight: every cached glow let go, drawn again as needed.</summary>
    public static void Clear()
    {
        Made.Clear();
        Order.Clear();
    }

    /// <param name="paint">What is made of the blurred picture's colours.</param>
    private static async Task<byte[]?> DrawAsync(byte[] file, Func<float[], int, int, byte[]> paint)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(file.AsBuffer());
            stream.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            // Over all of it, the picture's middle.
            const int across = Wide + (2 * Round), down = Tall + (2 * Round);
            double scale = Math.Max((double)across / decoder.PixelWidth, (double)down / decoder.PixelHeight);
            uint width = (uint)Math.Max(across, Math.Round(decoder.PixelWidth * scale));
            uint height = (uint)Math.Max(down, Math.Round(decoder.PixelHeight * scale));
            PixelDataProvider small = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform
                {
                    ScaledWidth = width,
                    ScaledHeight = height,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds { X = (width - across) / 2, Y = (height - down) / 2, Width = across, Height = down },
                },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            byte[] picture = small.DetachPixelData();
            var light = new float[across * down * Channels];
            for (int from = 0, to = 0; to < light.Length; from += 4, to += Channels)
            {
                for (int channel = 0; channel < Channels; channel++)
                {
                    light[to + channel] = picture[from + channel];
                }
            }
            PictureGlow.Soften(light, new float[light.Length], across, down, Channels, Reach);
            return paint(light, across, Round);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The middle of it, livelier, the same amount of it all over.</summary>
    private static byte[] Even(float[] light, int across, int round, bool dark)
    {
        var pixels = new byte[Wide * Tall * 4];
        for (int y = 0; y < Tall; y++)
        {
            for (int x = 0; x < Wide; x++)
            {
                int from = (((y + round) * across) + x + round) * Channels, to = ((y * Wide) + x) * 4;
                float grey = (0.0722f * light[from]) + (0.7152f * light[from + 1]) + (0.2126f * light[from + 2]);
                float wanted = dark ? Math.Min(grey, LightestInDark) : Math.Max(grey, DarkestInLight);
                for (int channel = 0; channel < Channels; channel++)
                {
                    float value = Math.Clamp(wanted + ((light[from + channel] - grey) * Lively), 0, 255);
                    pixels[to + channel] = (byte)((value * Behindness) + 0.5f);
                }
                pixels[to + 3] = (byte)((255 * Behindness) + 0.5f);
            }
        }
        return pixels;
    }

    /// <summary>The middle of it, livelier, and less of it the lower.</summary>
    private static byte[] Fade(float[] light, int across, int round)
    {
        var pixels = new byte[Wide * Tall * 4];
        for (int y = 0; y < Tall; y++)
        {
            float seen = Math.Clamp((1 - (y / (Tall - 1f))) / (1 - Whole), 0, 1);
            for (int x = 0; x < Wide; x++)
            {
                int from = (((y + round) * across) + x + round) * Channels, to = ((y * Wide) + x) * 4;
                float grey = (0.0722f * light[from]) + (0.7152f * light[from + 1]) + (0.2126f * light[from + 2]);
                for (int channel = 0; channel < Channels; channel++)
                {
                    // Premultiplied: no colour is more than its pixel's alpha.
                    float value = Math.Clamp(grey + ((light[from + channel] - grey) * Lively), 0, 255);
                    pixels[to + channel] = (byte)((value * seen) + 0.5f);
                }
                pixels[to + 3] = (byte)((255 * seen) + 0.5f);
            }
        }
        return pixels;
    }
}
