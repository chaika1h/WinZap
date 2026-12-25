using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// The light a sticker casts on the ground of its card: its own colours,
/// blurred past telling. Made once, very small, off the window's thread, and
/// stretched over the card, which smooths it further: a true blur of that
/// size would be worked out again for every frame of the sticker over it.
/// </summary>
internal static class StickerGlow
{
    /// <summary>Its pixels across the card.</summary>
    private const int Wide = 40;
    /// <summary>How far each pass of the blur reaches, in them.</summary>
    private const int Reach = 5;
    /// <summary>How much livelier than the picture: a blur dulls colours.</summary>
    private const float Lively = 1.5f;
    private const int Channels = 4;

    /// <summary>For a card of this shape, from a picture's file; null when
    /// it isn't a picture Windows can read.</summary>
    public static async Task<WriteableBitmap?> Of(byte[] file, double cardWidth, double cardHeight)
    {
        int tall = Math.Clamp((int)Math.Round(Wide * cardHeight / cardWidth), 8, Wide * 3);
        byte[]? pixels = await Task.Run(() => DrawAsync(file, tall));
        if (pixels is null)
        {
            return null;
        }
        var bitmap = new WriteableBitmap(Wide, tall);
        pixels.CopyTo(0, bitmap.PixelBuffer, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    private static async Task<byte[]?> DrawAsync(byte[] file, int tall)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(file.AsBuffer());
            stream.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            // A little wider than the card and not quite its height, all of
            // that covered.
            double across = Wide * 1.2, down = tall * 0.86;
            double scale = Math.Max(across / decoder.PixelWidth, down / decoder.PixelHeight);
            int width = Math.Max(1, (int)Math.Round(decoder.PixelWidth * scale));
            int height = Math.Max(1, (int)Math.Round(decoder.PixelHeight * scale));
            // Of a very wide or a very tall one, only the part that is used.
            (int top, int bottom) = ((int)Math.Round(tall * 0.06), (int)Math.Round(tall * 0.92));
            (int wide, int high) = (Math.Min(width, Wide), Math.Min(height, bottom - top));
            PixelDataProvider small = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform
                {
                    ScaledWidth = (uint)width,
                    ScaledHeight = (uint)height,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds { X = (uint)(width - wide) / 2, Y = (uint)(height - high) / 2, Width = (uint)wide, Height = (uint)high },
                },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return Cast(small.DetachPixelData(), wide, high, tall, top, bottom);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The small picture in the middle of the card's own few
    /// pixels, from one row to another, then blurred.</summary>
    private static byte[] Cast(byte[] picture, int width, int height, int tall, int top, int bottom)
    {
        var light = new float[Wide * tall * Channels];
        int left = (Wide - width) / 2;
        int up = ((top + bottom) - height) / 2;
        for (int y = Math.Max(top, up); y < Math.Min(bottom, up + height); y++)
        {
            for (int x = Math.Max(0, left); x < Math.Min(Wide, left + width); x++)
            {
                int from = (((y - up) * width) + (x - left)) * Channels, to = ((y * Wide) + x) * Channels;
                for (int channel = 0; channel < Channels; channel++)
                {
                    light[to + channel] = picture[from + channel];
                }
            }
        }
        PictureGlow.Soften(light, new float[light.Length], Wide, tall, Channels, Reach);
        var pixels = new byte[light.Length];
        for (int at = 0; at < light.Length; at += Channels)
        {
            // The blur's sums end a hair under nothing where nothing was.
            float alpha = Math.Clamp(light[at + 3], 0, 255);
            float grey = (0.0722f * light[at]) + (0.7152f * light[at + 1]) + (0.2126f * light[at + 2]);
            for (int channel = 0; channel < 3; channel++)
            {
                // Premultiplied: no colour is more than its pixel's alpha.
                pixels[at + channel] = (byte)(Math.Clamp(grey + ((light[at + channel] - grey) * Lively), 0, alpha) + 0.5f);
            }
            pixels[at + 3] = (byte)(alpha + 0.5f);
        }
        return pixels;
    }
}
