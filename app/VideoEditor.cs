using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.Effects;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace WinZap;

internal sealed record RenderedVideo(
    string Path,
    uint Width,
    uint Height,
    uint DurationSeconds,
    double ExactDurationSeconds,
    long FileSize,
    string Thumb,
    BitmapImage? Preview);

/// <summary>
/// Native Windows Media Foundation video trimmer &amp; lightweight editor for the
/// media send window: extracts filmstrip thumbnails and renders frame-accurate
/// trimmed, muted, rotated, or GIF-ready MP4 clips via <see cref="MediaComposition"/>
/// without any external binaries.
/// </summary>
internal static class VideoEditor
{
    public const double MinTrimSeconds = 0.5;
    public const double MaxGifSeconds = 6.0;
    private const uint MaxVideoSide = 1920;
    private const uint MaxGifSide = 640;
    // 4 Mbps at 720p, scaled with pixel count (8 Mbps at 1080p).
    private const double VideoBitsPerPixel = 4_000_000.0 / (1280 * 720);
    private const uint MinVideoBitrate = 1_500_000;
    private const uint MaxVideoBitrate = 8_000_000;
    private const uint MaxGifBitrate = 1_200_000;
    private const uint EstimatedAudioBitrate = 128_000;
    private const uint ThumbSide = 96;

    /// <summary>Extracts evenly spaced preview frames across <paramref name="file"/>
    /// for the trim timeline filmstrip.</summary>
    /// <summary>A video's first frame, as the player first shows it, as a
    /// JPEG stream; null when it can't be had.</summary>
    public static async Task<IRandomAccessStream?> FirstFrameAsync(StorageFile file, int width)
    {
        try
        {
            MediaClip clip = await MediaClip.CreateFromFileAsync(file);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            return await composition.GetThumbnailAsync(TimeSpan.Zero, width, 0, VideoFramePrecision.NearestFrame);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static async Task<List<BitmapImage>> ExtractFilmstripAsync(
        StorageFile file,
        int frameCount,
        int frameWidth,
        CancellationToken ct)
    {
        var result = new List<BitmapImage>(frameCount);
        if (frameCount <= 0)
        {
            return result;
        }
        MediaClip clip = await MediaClip.CreateFromFileAsync(file);
        ct.ThrowIfCancellationRequested();

        double totalSec = clip.OriginalDuration.TotalSeconds;
        if (totalSec <= 0.05)
        {
            return result;
        }

        var composition = new MediaComposition();
        composition.Clips.Add(clip);

        var times = new List<TimeSpan>(frameCount);
        double maxSample = Math.Max(0, totalSec - 0.05);
        for (int i = 0; i < frameCount; i++)
        {
            // Sample the middle of each filmstrip column so a frame sits under
            // the timeline position it represents.
            double frac = (i + 0.5) / frameCount;
            times.Add(TimeSpan.FromSeconds(Math.Min(frac * totalSec, maxSample)));
        }

        // At the keyframe nearest each moment: no decoding forward from it to
        // the exact frame, many times quicker (the strip took seconds); a
        // short video's keyframes are too far apart for that, so exactly.
        IReadOnlyList<ImageStream> streams = await composition.GetThumbnailsAsync(
            times,
            frameWidth,
            0,
            totalSec > 8 ? VideoFramePrecision.NearestKeyFrame : VideoFramePrecision.NearestFrame);

        try
        {
            foreach (ImageStream frame in streams)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                try
                {
                    var bmp = new BitmapImage();
                    frame.Seek(0);
                    await bmp.SetSourceAsync(frame);
                    result.Add(bmp);
                }
                catch (Exception)
                {
                    // Skip individual corrupt frames.
                }
            }
        }
        finally
        {
            foreach (ImageStream frame in streams)
            {
                frame.Dispose();
            }
        }
        return result;
    }

    /// <summary>Renders a trimmed / muted / rotated / GIF-ready MP4 into
    /// <paramref name="outboxDir"/> with frame-accurate trimming and live progress.</summary>
    public static async Task<RenderedVideo?> RenderAsync(
        StorageFile sourceFile,
        string outboxDir,
        double trimStartSec,
        double trimEndSec,
        bool mute,
        bool asGif,
        int rotationDegrees,
        Action<double>? onProgress,
        CancellationToken ct)
    {
        MediaClip clip = await MediaClip.CreateFromFileAsync(sourceFile);
        ct.ThrowIfCancellationRequested();

        TimeSpan original = clip.OriginalDuration;
        double totalSec = original.TotalSeconds;
        if (totalSec <= 0.05)
        {
            return null;
        }

        double minSpan = Math.Min(MinTrimSeconds, totalSec);
        double startSec = Math.Clamp(trimStartSec, 0, Math.Max(0, totalSec - minSpan));
        double endSec = Math.Clamp(trimEndSec, Math.Min(totalSec, startSec + minSpan), totalSec);

        TimeSpan start = TimeSpan.FromSeconds(startSec);
        TimeSpan trimFromEnd = original - TimeSpan.FromSeconds(endSec);
        if (trimFromEnd < TimeSpan.Zero)
        {
            trimFromEnd = TimeSpan.Zero;
        }

        clip.TrimTimeFromStart = start;
        clip.TrimTimeFromEnd = trimFromEnd;

        if (mute || asGif)
        {
            clip.Volume = 0;
        }

        int normRot = ((rotationDegrees % 360) + 360) % 360;
        if (normRot != 0)
        {
            var effect = new VideoTransformEffectDefinition
            {
                Rotation = normRot switch
                {
                    90 => MediaRotation.Clockwise90Degrees,
                    180 => MediaRotation.Clockwise180Degrees,
                    270 => MediaRotation.Clockwise270Degrees,
                    _ => MediaRotation.None,
                },
            };
            clip.VideoEffectDefinitions.Add(effect);
        }

        var composition = new MediaComposition();
        composition.Clips.Add(clip);

        MediaEncodingProfile profile = composition.CreateDefaultEncodingProfile();
        if (profile.Video is null)
        {
            profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        }

        uint srcW = profile.Video.Width;
        uint srcH = profile.Video.Height;
        if (srcW == 0 || srcH == 0)
        {
            VideoEncodingProperties clipProps = clip.GetVideoEncodingProperties();
            srcW = clipProps.Width;
            srcH = clipProps.Height;
        }
        if (srcW == 0 || srcH == 0)
        {
            srcW = 1280;
            srcH = 720;
        }
        if (normRot is 90 or 270)
        {
            (srcW, srcH) = (srcH, srcW);
        }

        uint maxSide = asGif ? MaxGifSide : MaxVideoSide;
        (uint outW, uint outH) = FitEven(srcW, srcH, maxSide);
        profile.Video.Width = outW;
        profile.Video.Height = outH;

        uint maxBitrate = BitrateCap(outW, outH, asGif);
        if (profile.Video.Bitrate == 0 || profile.Video.Bitrate > maxBitrate)
        {
            profile.Video.Bitrate = maxBitrate;
        }

        Directory.CreateDirectory(outboxDir);
        string outPath = Path.Combine(outboxDir, Guid.NewGuid().ToString("N") + ".mp4");
        await File.WriteAllBytesAsync(outPath, Array.Empty<byte>(), ct);

        try
        {
            StorageFile outFile = await StorageFile.GetFileFromPathAsync(outPath);
            Windows.Foundation.IAsyncOperationWithProgress<TranscodeFailureReason, double> op =
                composition.RenderToFileAsync(outFile, MediaTrimmingPreference.Precise, profile);
            if (onProgress is not null)
            {
                op.Progress = (_, percent) => onProgress(Math.Clamp(percent, 0, 100));
            }
            using CancellationTokenRegistration reg = ct.Register(() => op.Cancel());
            TranscodeFailureReason reason = await op;
            ct.ThrowIfCancellationRequested();

            if (reason != TranscodeFailureReason.None)
            {
                TryDeleteFile(outPath);
                throw new InvalidOperationException($"Video render failed ({reason}).");
            }

            long fileSize = new FileInfo(outPath).Length;
            double exactDuration = Math.Max(0.1, endSec - startSec);
            uint durationSeconds = (uint)Math.Max(1, Math.Round(exactDuration));
            (string thumb, BitmapImage? preview) = await ExtractPreviewAsync(outFile);
            // Cancelled while the preview was extracted: the catch below deletes the file.
            ct.ThrowIfCancellationRequested();
            return new RenderedVideo(outPath, outW, outH, durationSeconds, exactDuration, fileSize, thumb, preview);
        }
        catch (Exception)
        {
            TryDeleteFile(outPath);
            throw;
        }
    }

    /// <summary>Extracts a fresh thumbnail (base64 JPEG for WhatsApp) and preview
    /// bitmap from the start of a rendered video file. Decodes the first frame
    /// directly; the shell thumbnail is only a fallback, since it can be missing
    /// or stale for a file that was just written.</summary>
    public static async Task<(string Thumb, BitmapImage? Preview)> ExtractPreviewAsync(StorageFile file)
    {
        try
        {
            MediaClip clip = await MediaClip.CreateFromFileAsync(file);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            using ImageStream frame = await composition.GetThumbnailAsync(
                TimeSpan.Zero, 640, 0, VideoFramePrecision.NearestFrame);
            if (frame is not null)
            {
                (string thumb, BitmapImage? preview) = await EncodePreviewAsync(frame);
                if (thumb.Length > 0)
                {
                    return (thumb, preview);
                }
            }
        }
        catch (Exception)
        {
            // Fall back to the shell thumbnail below.
        }
        try
        {
            using StorageItemThumbnail shell = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 640);
            return shell is null ? ("", null) : await EncodePreviewAsync(shell);
        }
        catch (Exception)
        {
            return ("", null);
        }
    }

    private static async Task<(string Thumb, BitmapImage? Preview)> EncodePreviewAsync(IRandomAccessStream frame)
    {
        try
        {
            frame.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(frame);
            (uint tw, uint th) = FitSimple(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, ThumbSide);
            using var small = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet
            {
                { "ImageQuality", new BitmapTypedValue(0.6, Windows.Foundation.PropertyType.Single) },
            };
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, small, options);
            SoftwareBitmap pixels = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);
            encoder.SetSoftwareBitmap(pixels);
            encoder.BitmapTransform.ScaledWidth = tw;
            encoder.BitmapTransform.ScaledHeight = th;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            await encoder.FlushAsync();

            var bytes = new byte[(int)small.Size];
            small.Seek(0);
            using Stream read = small.AsStreamForRead();
            await read.ReadExactlyAsync(bytes);
            string thumb = Convert.ToBase64String(bytes);

            frame.Seek(0);
            var preview = new BitmapImage();
            await preview.SetSourceAsync(frame);
            return (thumb, preview);
        }
        catch (Exception)
        {
            return ("", null);
        }
    }

    /// <summary>Estimates the rendered file size: the trimmed share of the
    /// original, capped by the bitrate <see cref="RenderAsync"/> encodes at
    /// for a <paramref name="width"/>×<paramref name="height"/> source.</summary>
    public static long EstimateRenderedBytes(
        long originalBytes,
        double originalSeconds,
        double spanSeconds,
        uint width,
        uint height,
        bool mute,
        bool asGif)
    {
        double span = Math.Max(0.1, spanSeconds);
        double proportional = originalSeconds > 0.05 && originalBytes > 0
            ? originalBytes * Math.Min(1.0, span / originalSeconds)
            : double.MaxValue;
        (uint outW, uint outH) = width > 0 && height > 0
            ? FitEven(width, height, asGif ? MaxGifSide : MaxVideoSide)
            : (1280u, 720u);
        double bitsPerSecond = BitrateCap(outW, outH, asGif) + (mute || asGif ? 0 : EstimatedAudioBitrate);
        double capped = span * bitsPerSecond / 8;
        return (long)Math.Max(1024, Math.Round(Math.Min(proportional, capped)));
    }

    public static string FormatTimePrecise(double seconds)
    {
        if (seconds < 0)
        {
            seconds = 0;
        }
        int totalTenths = (int)Math.Round(seconds * 10);
        int tenths = totalTenths % 10;
        int whole = totalTenths / 10;
        int secs = whole % 60;
        int mins = (whole / 60) % 60;
        int hours = whole / 3600;
        return hours > 0
            ? $"{hours}:{mins:00}:{secs:00}.{tenths}"
            : $"{mins}:{secs:00}.{tenths}";
    }

    private static uint BitrateCap(uint width, uint height, bool asGif)
    {
        if (asGif)
        {
            return MaxGifBitrate;
        }
        double scaled = (double)width * height * VideoBitsPerPixel;
        return (uint)Math.Clamp(scaled, MinVideoBitrate, MaxVideoBitrate);
    }

    private static (uint Width, uint Height) FitEven(uint width, uint height, uint maxSide)
    {
        double scale = Math.Max(width, height) > maxSide
            ? (double)maxSide / Math.Max(width, height)
            : 1.0;
        uint w = (uint)Math.Round(width * scale);
        uint h = (uint)Math.Round(height * scale);
        // H.264 requires even dimensions.
        w = Math.Max(2u, (w + 1u) & ~1u);
        h = Math.Max(2u, (h + 1u) & ~1u);
        return (w, h);
    }

    private static (uint Width, uint Height) FitSimple(uint width, uint height, uint side)
    {
        if (width <= side && height <= side)
        {
            return (Math.Max(width, 1), Math.Max(height, 1));
        }
        double scale = Math.Min((double)side / width, (double)side / height);
        return ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup.
        }
    }
}
