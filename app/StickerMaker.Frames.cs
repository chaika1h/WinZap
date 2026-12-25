using System.Buffers.Binary;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// The sticker maker's other half: the picture, GIF or video drawn into the
/// square frames in the shape chosen, and the video's sound cut out, that
/// the engine encodes. None of it needs the window's thread.
/// </summary>
internal sealed partial class StickerMaker
{
    /// <summary>Draws pictures into the sticker's square, cut to its shape.</summary>
    private sealed class Cutter : IDisposable
    {
        private readonly StickerCrop _crop;
        private readonly CanvasRenderTarget _square;
        private readonly CanvasGeometry? _shape;

        public Cutter(StickerCrop crop)
        {
            _crop = crop;
            Device = new CanvasDevice();
            _square = new CanvasRenderTarget(Device, StickerSide, StickerSide, 96);
            float corner = (float)(StickerCrop.Corner(crop.Shape) * StickerSide);
            _shape = corner > 0
                ? CanvasGeometry.CreateRoundedRectangle(Device, 0, 0, StickerSide, StickerSide, corner, corner)
                : null;
        }

        public CanvasDevice Device { get; }

        /// <summary>The sticker of one picture, as straight RGBA.</summary>
        public byte[] Cut(CanvasBitmap picture)
        {
            double width = picture.SizeInPixels.Width, height = picture.SizeInPixels.Height;
            Rect from = _crop.From(width, height), to = _crop.To(width, height, StickerSide);
            using (CanvasDrawingSession drawing = _square.CreateDrawingSession())
            {
                drawing.Clear(Microsoft.UI.Colors.Transparent);
                using CanvasActiveLayer? shaped = _shape is null ? null : drawing.CreateLayer(1, _shape);
                drawing.DrawImage(picture, to, from, 1, CanvasImageInterpolation.HighQualityCubic);
            }
            return PremultipliedBgraToStraightRgba(_square.GetPixelBytes());
        }

        /// <summary>The same from its pixels (premultiplied BGRA).</summary>
        public byte[] Cut(byte[] pixels, int width, int height)
        {
            using CanvasBitmap picture = CanvasBitmap.CreateFromBytes(
                Device, pixels, width, height, DirectXPixelFormat.B8G8R8A8UIntNormalized);
            return Cut(picture);
        }

        public void Dispose()
        {
            _shape?.Dispose();
            _square.Dispose();
            Device.Dispose();
        }
    }

    /// <summary>The longest side a photo is decoded at.</summary>
    private const double LongestDecoded = 8192;

    /// <summary>A picture's pixels (premultiplied BGRA), upright, at a part
    /// of its size.</summary>
    internal static async Task<(byte[] Pixels, int Width, int Height)> PixelsAsync(IBitmapFrame frame, double scale)
    {
        // Scaled first and turned the way it was taken then, so its size is
        // told as it lies in the file: told upright, a photo taken on its
        // side came out squeezed.
        uint width = (uint)Math.Max(1, Math.Round(frame.PixelWidth * scale));
        uint height = (uint)Math.Max(1, Math.Round(frame.PixelHeight * scale));
        PixelDataProvider pixels = await frame.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        bool turned = frame.PixelWidth != frame.OrientedPixelWidth;
        return (pixels.DetachPixelData(), (int)(turned ? height : width), (int)(turned ? width : height));
    }

    private static async Task<string> BuildStillStickerFramesAsync(StorageFile file, StickerCrop crop)
    {
        using IRandomAccessStream stream = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        double width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;
        Rect taken = crop.From(width, height);
        // Twice what the sticker needs of it: a phone's whole photo is a
        // hundred times that.
        double scale = Math.Min(1, 2.0 * StickerSide / Math.Max(taken.Width, taken.Height));
        scale = Math.Min(scale, LongestDecoded / Math.Max(width, height));
        (byte[] pixels, int across, int down) = await PixelsAsync(decoder, scale);
        using var cutter = new Cutter(crop);
        return await WriteWzsfFileAsync([(100u, cutter.Cut(pixels, across, down))]);
    }

    /// <summary>A moving sticker is over after this long.</summary>
    private const long LongestMs = 10_000;

    /// <summary>A GIF's frames. The file holds only what changes from one to
    /// the next, and where: each is drawn over those before it here, as
    /// whoever shows a GIF has to.</summary>
    private static async Task<string> BuildGifStickerFramesAsync(StorageFile file, StickerCrop crop)
    {
        using IRandomAccessStream stream = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        (int width, int height) = await GifSizeAsync(decoder);
        uint count = decoder.FrameCount;
        uint stride = (count + StickerMakerMaxGifFrames - 1) / StickerMakerMaxGifFrames;
        var frames = new List<(uint DurationMs, byte[] Rgba)>((int)Math.Min(count, StickerMakerMaxGifFrames));
        using var cutter = new Cutter(crop);
        var canvas = new byte[width * height * 4];
        byte[]? before = null;
        long total = 0;
        for (uint index = 0; index < count && total < LongestMs; index++)
        {
            BitmapFrame frame = await decoder.GetFrameAsync(index);
            GifFrame told = await GifFrameAsync(frame);
            if (told.Then == GifThen.Before)
            {
                before = (byte[])canvas.Clone();
            }
            (byte[] pixels, int across, int down) = await PixelsAsync(frame, 1);
            Over(canvas, width, height, pixels, told.Left, told.Top, across, down);
            if (index % stride == 0)
            {
                frames.Add((told.Ms, cutter.Cut(canvas, width, height)));
            }
            else
            {
                // Left out: the one before it stays for its time as well.
                (uint shown, byte[] kept) = frames[^1];
                frames[^1] = (shown + told.Ms, kept);
            }
            total += told.Ms;
            if (told.Then == GifThen.Before && before is not null)
            {
                canvas = before;
                before = null;
            }
            else if (told.Then == GifThen.Clear)
            {
                Over(canvas, width, height, null, told.Left, told.Top, across, down);
            }
        }
        if (frames.Count == 0)
        {
            throw new InvalidOperationException("No frames decoded.");
        }
        return await WriteWzsfFileAsync(frames);
    }

    /// <summary>What a GIF does with a frame once its time is over.</summary>
    private enum GifThen
    {
        Stay,
        Clear,
        Before,
    }

    private readonly record struct GifFrame(int Left, int Top, uint Ms, GifThen Then);

    /// <summary>One frame onto the canvas where it belongs: its pixels that
    /// aren't see-through, or with none given, its place cleared.</summary>
    private static void Over(byte[] canvas, int width, int height, byte[]? pixels, int left, int top, int across, int down)
    {
        for (int y = Math.Max(0, -top); y < down && y + top < height; y++)
        {
            for (int x = Math.Max(0, -left); x < across && x + left < width; x++)
            {
                int from = ((y * across) + x) * 4, to = (((y + top) * width) + x + left) * 4;
                if (pixels is null)
                {
                    canvas.AsSpan(to, 4).Clear();
                }
                else if (pixels[from + 3] != 0)
                {
                    pixels.AsSpan(from, 4).CopyTo(canvas.AsSpan(to, 4));
                }
            }
        }
    }

    /// <summary>A GIF's own size: its first frame may be smaller.</summary>
    internal static async Task<(int Width, int Height)> GifSizeAsync(BitmapDecoder decoder)
    {
        int width = Whole(await ReadAsync(decoder.BitmapContainerProperties, "/logscrdesc/Width"));
        int height = Whole(await ReadAsync(decoder.BitmapContainerProperties, "/logscrdesc/Height"));
        return width > 0 && height > 0 ? (width, height) : ((int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    private static async Task<GifFrame> GifFrameAsync(BitmapFrame frame)
    {
        BitmapPropertiesView told = frame.BitmapProperties;
        // In hundredths of a second; none or next to none is a tenth, as
        // every browser has it.
        int lasts = Whole(await ReadAsync(told, "/grctlext/Delay")) * 10;
        return new GifFrame(
            Whole(await ReadAsync(told, "/imgdesc/Left")),
            Whole(await ReadAsync(told, "/imgdesc/Top")),
            lasts <= 10 ? 100u : (uint)Math.Clamp(lasts, 20, 2000),
            Whole(await ReadAsync(told, "/grctlext/Disposal")) switch
            {
                2 => GifThen.Clear,
                3 => GifThen.Before,
                _ => GifThen.Stay,
            });
    }

    private static int Whole(object? value) => value switch
    {
        byte small => small,
        ushort large => large,
        _ => 0,
    };

    /// <summary>One thing a picture's file says of it; null if it doesn't.</summary>
    private static async Task<object?> ReadAsync(BitmapPropertiesView told, string name)
    {
        try
        {
            BitmapPropertySet found = await told.GetPropertiesAsync(new[] { name });
            return found.TryGetValue(name, out BitmapTypedValue? value) ? value?.Value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>An animated WebP's frames, which the engine decodes.</summary>
    private static async Task<string> BuildWebpStickerFramesAsync(StorageFile file, StickerCrop crop)
    {
        int count = StickerAnimation.FramesIn(file.Path);
        int stride = Math.Max(1, (count + StickerMakerMaxGifFrames - 1) / StickerMakerMaxGifFrames);
        var frames = new List<(uint DurationMs, byte[] Rgba)>();
        using var cutter = new Cutter(crop);
        long total = 0;
        int index = 0;
        StickerAnimation.Read(file.Path, (pixels, width, height, lasts) =>
        {
            uint ms = (uint)Math.Clamp(lasts, 20, 2000);
            if (index++ % stride == 0)
            {
                frames.Add((ms, cutter.Cut(pixels, width, height)));
            }
            else
            {
                (uint shown, byte[] kept) = frames[^1];
                frames[^1] = (shown + ms, kept);
            }
            total += ms;
            return total < LongestMs && frames.Count <= StickerMakerMaxGifFrames;
        });
        if (frames.Count == 0)
        {
            throw new InvalidOperationException("No frames decoded.");
        }
        return await WriteWzsfFileAsync(frames);
    }

    private static async Task<string> BuildVideoStickerFramesAsync(
        StorageFile file,
        uint sourceWidth,
        uint sourceHeight,
        double startSec,
        double durationSec,
        StickerCrop crop)
    {
        List<(uint DurationMs, byte[] Rgba)> frames = [];
        try
        {
            frames = await CaptureVideoFramesWithFrameServerAsync(
                file, sourceWidth, sourceHeight, startSec, durationSec, crop);
        }
        catch (Exception)
        {
            // Fall through to per-frame MediaComposition extraction below.
        }

        if (!HasDistinctFrames(frames))
        {
            List<(uint DurationMs, byte[] Rgba)> fallback = await CaptureVideoFramesWithCompositionAsync(
                file, sourceWidth, sourceHeight, startSec, durationSec, crop);
            if (HasDistinctFrames(fallback) || fallback.Count > frames.Count)
            {
                frames = fallback;
            }
        }

        if (frames.Count == 0)
        {
            throw new InvalidOperationException("No video frames could be extracted.");
        }
        return await WriteWzsfFileAsync(frames);
    }

    /// <summary>Decodes the trimmed video clip sequentially through MediaPlayer's
    /// frame server into a Win2D CanvasRenderTarget. Sequential playback matches
    /// the live preview decoder, avoids MediaComposition batch keyframe snapping
    /// on long-GOP MP4s, and records real frame timestamps so video stays synced
    /// with sound.</summary>
    private static async Task<List<(uint DurationMs, byte[] Rgba)>> CaptureVideoFramesWithFrameServerAsync(
        StorageFile file,
        uint fallbackWidth,
        uint fallbackHeight,
        double startSec,
        double durationSec,
        StickerCrop crop)
    {
        using var cutter = new Cutter(crop);
        CanvasDevice device = cutter.Device;
        using MediaSource mediaSource = MediaSource.CreateFromStorageFile(file);
        using var capturePlayer = new MediaPlayer
        {
            IsVideoFrameServerEnabled = true,
            IsMuted = true,
            AutoPlay = false,
        };
        capturePlayer.CommandManager.IsEnabled = false;

        var openedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnOpened(MediaPlayer s, object a) => openedTcs.TrySetResult(true);
        void OnOpenFailed(MediaPlayer s, MediaPlayerFailedEventArgs a) => openedTcs.TrySetResult(false);
        capturePlayer.MediaOpened += OnOpened;
        capturePlayer.MediaFailed += OnOpenFailed;
        try
        {
            capturePlayer.Source = mediaSource;
            Task opened = await Task.WhenAny(openedTcs.Task, Task.Delay(10_000));
            if (opened != openedTcs.Task || !openedTcs.Task.Result)
            {
                return [];
            }
        }
        finally
        {
            capturePlayer.MediaOpened -= OnOpened;
            capturePlayer.MediaFailed -= OnOpenFailed;
        }

        uint natW = capturePlayer.PlaybackSession.NaturalVideoWidth;
        uint natH = capturePlayer.PlaybackSession.NaturalVideoHeight;
        if (natW == 0 || natH == 0)
        {
            natW = fallbackWidth > 0 ? fallbackWidth : StickerSide;
            natH = fallbackHeight > 0 ? fallbackHeight : StickerSide;
        }

        // A phone's video held upright says how it lies in the file here and
        // there: the frames come as its thumbnail did, upright.
        if (natW > natH != fallbackWidth > fallbackHeight && natW != natH && fallbackWidth != fallbackHeight)
        {
            (natW, natH) = (natH, natW);
        }

        if (startSec > 0.03)
        {
            var seekTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnSeeked(MediaPlaybackSession s, object a) => seekTcs.TrySetResult(true);
            capturePlayer.PlaybackSession.SeekCompleted += OnSeeked;
            try
            {
                capturePlayer.PlaybackSession.Position = TimeSpan.FromSeconds(startSec);
                await Task.WhenAny(seekTcs.Task, Task.Delay(1_500));
            }
            finally
            {
                capturePlayer.PlaybackSession.SeekCompleted -= OnSeeked;
            }
        }

        using var rawTarget = new CanvasRenderTarget(device, natW, natH, 96);

        double endSec = startSec + durationSec;
        double stepSec = 1.0 / StickerMakerVideoFps;
        int maxFrames = Math.Clamp(
            (int)Math.Ceiling(durationSec * StickerMakerVideoFps) + 2,
            2,
            (int)(StickerTrim.Longest * StickerMakerVideoFps) + 2);
        var samples = new List<(double TimeSec, byte[] Rgba)>(maxFrames);
        var doneTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        bool closed = false;
        double nextSampleSec = startSec;

        void OnFrame(MediaPlayer sender, object args)
        {
            lock (gate)
            {
                if (closed)
                {
                    return;
                }
                double pos = sender.PlaybackSession.Position.TotalSeconds;
                if (startSec > 0.25 && pos < startSec - 0.25)
                {
                    return;
                }
                bool atEnd = pos >= endSec - 0.02;
                bool shouldSample = samples.Count == 0
                    || pos >= nextSampleSec
                    || (atEnd && pos - samples[^1].TimeSec >= stepSec * 0.4);
                if (shouldSample && samples.Count < maxFrames)
                {
                    try
                    {
                        using (device.Lock())
                        {
                            sender.CopyFrameToVideoSurface(rawTarget);
                            samples.Add((pos, cutter.Cut(rawTarget)));
                        }
                        nextSampleSec = pos + stepSec;
                    }
                    catch (Exception)
                    {
                        // Skip a transient copy error and continue capturing subsequent frames.
                    }
                }
                if (atEnd || samples.Count >= maxFrames)
                {
                    closed = true;
                    doneTcs.TrySetResult(true);
                }
            }
        }

        void OnEnded(MediaPlayer s, object a)
        {
            lock (gate)
            {
                closed = true;
                doneTcs.TrySetResult(true);
            }
        }

        void OnFailed(MediaPlayer s, MediaPlayerFailedEventArgs a)
        {
            lock (gate)
            {
                closed = true;
                doneTcs.TrySetResult(false);
            }
        }

        capturePlayer.VideoFrameAvailable += OnFrame;
        capturePlayer.MediaEnded += OnEnded;
        capturePlayer.MediaFailed += OnFailed;
        try
        {
            capturePlayer.Play();
            int timeoutMs = (int)Math.Ceiling((durationSec + 6.0) * 1000.0);
            await Task.WhenAny(doneTcs.Task, Task.Delay(timeoutMs));
        }
        finally
        {
            capturePlayer.VideoFrameAvailable -= OnFrame;
            capturePlayer.MediaEnded -= OnEnded;
            capturePlayer.MediaFailed -= OnFailed;
            lock (gate)
            {
                closed = true;
            }
            capturePlayer.Pause();
            capturePlayer.Source = null;
        }

        var frames = new List<(uint DurationMs, byte[] Rgba)>(samples.Count);
        uint defaultMs = (uint)Math.Clamp((int)Math.Round(durationSec * 1000.0 / Math.Max(1, samples.Count)), 40, 500);
        for (int i = 0; i < samples.Count; i++)
        {
            uint ms;
            if (i + 1 < samples.Count)
            {
                double delta = samples[i + 1].TimeSec - samples[i].TimeSec;
                ms = delta > 0.015 ? (uint)Math.Clamp((int)Math.Round(delta * 1000.0), 30, 500) : defaultMs;
            }
            else
            {
                double tail = endSec - samples[i].TimeSec;
                ms = tail > 0.015 ? (uint)Math.Clamp((int)Math.Round(tail * 1000.0), 30, 500) : defaultMs;
            }
            frames.Add((ms, samples[i].Rgba));
        }
        return frames;
    }

    /// <summary>Fallback frame extractor using a fresh MediaComposition queried one
    /// frame at a time, its short edge as large as the crop needs (avoiding batch
    /// GetThumbnailsAsync stalls and landscape upscaling blur).</summary>
    private static async Task<List<(uint DurationMs, byte[] Rgba)>> CaptureVideoFramesWithCompositionAsync(
        StorageFile file,
        uint sourceWidth,
        uint sourceHeight,
        double startSec,
        double durationSec,
        StickerCrop crop)
    {
        MediaClip clip = await MediaClip.CreateFromFileAsync(file);
        var composition = new MediaComposition();
        composition.Clips.Add(clip);

        int frameCount = Math.Clamp(
            (int)Math.Round(durationSec * StickerMakerVideoFps),
            2,
            (int)(StickerTrim.Longest * StickerMakerVideoFps));
        uint frameMs = (uint)Math.Clamp((int)Math.Round(durationSec * 1000.0 / frameCount), 40, 500);
        int edge = (int)Math.Min(StickerSide * (crop.Shape == StickerShape.Whole ? 1 : crop.Zoom), Math.Max(StickerSide, Math.Min(sourceWidth, sourceHeight)));
        int reqW = sourceWidth > sourceHeight ? 0 : edge;
        int reqH = sourceWidth > sourceHeight ? edge : 0;

        using var cutter = new Cutter(crop);

        var frames = new List<(uint DurationMs, byte[] Rgba)>(frameCount);
        for (int i = 0; i < frameCount; i++)
        {
            double t = startSec + (durationSec * i / frameCount);
            try
            {
                using ImageStream? img = await composition.GetThumbnailAsync(
                    TimeSpan.FromSeconds(t),
                    reqW,
                    reqH,
                    VideoFramePrecision.NearestFrame);
                if (img is null)
                {
                    continue;
                }
                img.Seek(0);
                BitmapDecoder dec = await BitmapDecoder.CreateAsync(img);
                (byte[] pixels, int across, int down) = await PixelsAsync(dec, 1);
                frames.Add((frameMs, cutter.Cut(pixels, across, down)));
            }
            catch (Exception)
            {
                // Skip unreadable frame.
            }
        }
        return frames;
    }

    private static bool HasDistinctFrames(List<(uint DurationMs, byte[] Rgba)> frames)
    {
        if (frames.Count < 2)
        {
            return false;
        }
        byte[] first = frames[0].Rgba;
        int step = Math.Max(4, (first.Length / 1024) & ~3);
        for (int f = 1; f < frames.Count; f++)
        {
            byte[] other = frames[f].Rgba;
            if (other.Length != first.Length)
            {
                return true;
            }
            for (int i = 0; i < first.Length; i += step)
            {
                if (Math.Abs(other[i] - first[i]) > 2)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static byte[] PremultipliedBgraToStraightRgba(byte[] bgra)
    {
        var rgba = new byte[bgra.Length];
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte b = bgra[i];
            byte g = bgra[i + 1];
            byte r = bgra[i + 2];
            byte a = bgra[i + 3];
            if (a == 255)
            {
                rgba[i] = r;
                rgba[i + 1] = g;
                rgba[i + 2] = b;
                rgba[i + 3] = 255;
            }
            else if (a != 0)
            {
                int half = a >> 1;
                rgba[i] = (byte)Math.Min(255, (r * 255 + half) / a);
                rgba[i + 1] = (byte)Math.Min(255, (g * 255 + half) / a);
                rgba[i + 2] = (byte)Math.Min(255, (b * 255 + half) / a);
                rgba[i + 3] = a;
            }
        }
        return rgba;
    }

    /// <summary>The sound of the part taken, which the engine encodes for a
    /// sticker with a sound; null when the video has none.</summary>
    private static async Task<string?> ExtractTrimmedWavAsync(StorageFile video, double start, double lasts)
    {
        Directory.CreateDirectory(App.Outbox);
        string wav = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".wav");
        return await VideoSound.ExtractAsync(video, wav, start, lasts) ? wav : null;
    }

    /// <summary>Writes the WZSF binary RGBA frame-sequence file read by Rust's anim::encode_custom_sticker.</summary>
    private static async Task<string> WriteWzsfFileAsync(List<(uint DurationMs, byte[] Rgba)> frames)
    {
        Directory.CreateDirectory(App.Outbox);
        string path = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".wzsf");
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        var header = new byte[16];
        header[0] = (byte)'W';
        header[1] = (byte)'Z';
        header[2] = (byte)'S';
        header[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), (uint)StickerSide);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), (uint)StickerSide);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)frames.Count);
        await file.WriteAsync(header);

        var durBuf = new byte[4];
        foreach ((uint ms, byte[] rgba) in frames)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(durBuf, ms);
            await file.WriteAsync(durBuf);
            await file.WriteAsync(rgba);
        }
        return path;
    }
}
