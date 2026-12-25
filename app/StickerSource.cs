using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>What a sticker is made from.</summary>
internal enum StickerSourceKind
{
    Photo,
    Gif,
    /// <summary>An animated WebP, which only the engine can play.</summary>
    Webp,
    Video,
}

/// <summary>
/// A file picked to make a sticker from: what it is, its size (upright),
/// a video's length, and a few blurred pixels of it for what is behind it.
/// </summary>
internal sealed class StickerSource
{
    private static readonly string[] Videos = [".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv"];

    /// <summary>The blurred colours' size, in pixels, and how far each pass
    /// of the blur reaches in them: stretched over the stage, that smooths
    /// them further.</summary>
    private const int Across = 48, Down = 30, Reach = 2;
    private const int Channels = 4;

    private StickerSource(StorageFile file, StickerSourceKind kind) => (File, Kind) = (file, kind);

    public StorageFile File { get; }

    public StickerSourceKind Kind { get; }

    public double Width { get; private set; }

    public double Height { get; private set; }

    /// <summary>A video's length.</summary>
    public double Seconds { get; private set; }

    /// <summary>A video with a sound.</summary>
    public bool Sound { get; private set; }

    /// <summary>A part of it is see-through: it has a shape of its own.</summary>
    public bool SeeThrough { get; private set; }

    /// <summary>Its colours, blurred; null if they couldn't be told.</summary>
    public WriteableBitmap? Colours { get; private set; }

    /// <summary>Reads what a file is. Throws, with words for the reader,
    /// when no sticker can be made from it.</summary>
    public static async Task<StickerSource> OpenAsync(StorageFile file)
    {
        try
        {
            return Videos.Contains(System.IO.Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase)
                ? await VideoAsync(file)
                : await PictureAsync(file);
        }
        catch (Exception error) when (error is not StickerSourceException)
        {
            throw new StickerSourceException(Strings.F($"That file can't be made into a sticker: {error.Message}"));
        }
    }

    private static async Task<StickerSource> VideoAsync(StorageFile file)
    {
        MediaClip clip = await MediaClip.CreateFromFileAsync(file);
        var source = new StickerSource(file, StickerSourceKind.Video)
        {
            Seconds = clip.OriginalDuration.TotalSeconds,
            Sound = clip.EmbeddedAudioTracks.Count > 0,
        };
        if (source.Seconds < 0.2)
        {
            throw new StickerSourceException(Strings.T("That video is too short to make into a sticker."));
        }
        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        using ImageStream first = await composition.GetThumbnailAsync(TimeSpan.Zero, 512, 0, VideoFramePrecision.NearestFrame);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(first);
        (source.Width, source.Height) = (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
        await source.BlurAsync(decoder);
        return source;
    }

    private static async Task<StickerSource> PictureAsync(StorageFile file)
    {
        using IRandomAccessStream stream = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        StickerSource source;
        if (StickerAnimation.IsAnimated(file.Path) && StickerAnimation.SizeOf(file.Path) is (int width, int height))
        {
            source = new StickerSource(file, StickerSourceKind.Webp) { Width = width, Height = height };
        }
        else if (decoder.FrameCount > 1 && decoder.DecoderInformation?.CodecId == BitmapDecoder.GifDecoderId)
        {
            (int across, int down) = await StickerMaker.GifSizeAsync(decoder);
            source = new StickerSource(file, StickerSourceKind.Gif) { Width = across, Height = down };
        }
        else
        {
            source = new StickerSource(file, StickerSourceKind.Photo) { Width = decoder.OrientedPixelWidth, Height = decoder.OrientedPixelHeight };
        }
        if (source.Width < 1 || source.Height < 1)
        {
            throw new InvalidOperationException("Empty image.");
        }
        await source.BlurAsync(decoder);
        return source;
    }

    /// <summary>A photo to show, upright, no larger than it is seen at its
    /// closest: <paramref name="side"/> pixels for its shorter side.</summary>
    public async Task<WriteableBitmap> PhotoAsync(double side)
    {
        using IRandomAccessStream stream = await File.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        double scale = Math.Min(1, Math.Min(side / Math.Min(Width, Height), 4096 / Math.Max(Width, Height)));
        (byte[] pixels, int width, int height) = await StickerMaker.PixelsAsync(decoder, scale);
        return Bitmap(pixels, width, height);
    }

    private static WriteableBitmap Bitmap(byte[] pixels, int width, int height)
    {
        var bitmap = new WriteableBitmap(width, height);
        pixels.CopyTo(0, bitmap.PixelBuffer, 0, pixels.Length);
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>A few pixels of it: what they tell of the whole, and,
    /// blurred, what is behind it.</summary>
    private async Task BlurAsync(BitmapDecoder decoder)
    {
        try
        {
            double width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;
            double scale = Math.Max(Across / width, Down / height);
            (byte[] picture, int wide, int high) = await StickerMaker.PixelsAsync(decoder, scale);
            int clear = 0;
            for (int alpha = Channels - 1; alpha < picture.Length; alpha += Channels)
            {
                clear += picture[alpha] < 200 ? 1 : 0;
            }
            // Not for a screenshot of a window, whose corners are round.
            SeeThrough = clear > wide * high / 50;
            int left = Math.Max(0, (wide - Across) / 2), top = Math.Max(0, (high - Down) / 2);
            var light = new float[Across * Down * Channels];
            for (int y = 0; y < Down; y++)
            {
                for (int x = 0; x < Across; x++)
                {
                    int from = ((Math.Min(high - 1, y + top) * wide) + Math.Min(wide - 1, x + left)) * Channels;
                    int to = ((y * Across) + x) * Channels;
                    for (int channel = 0; channel < Channels; channel++)
                    {
                        light[to + channel] = picture[from + channel];
                    }
                }
            }
            PictureGlow.Soften(light, new float[light.Length], Across, Down, Channels, Reach);
            Colours = Bitmap(Array.ConvertAll(light, value => (byte)(Math.Clamp(value, 0, 255) + 0.5f)), Across, Down);
        }
        catch (Exception)
        {
            // Only what is behind the picture.
        }
    }
}

/// <summary>A file no sticker can be made from; its message is for the reader.</summary>
internal sealed class StickerSourceException(string message) : Exception(message);
