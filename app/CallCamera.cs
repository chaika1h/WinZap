using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace WinZap;

/// <summary>
/// Our camera, for a video call: opened with the size nearest to what a call
/// sends, its frames handed to the engine as they come (NV12, which makes a
/// picture of them: core/src/camera.rs), and a small one of each kept for the
/// window's corner, the way a mirror shows us. Frames come on a thread of
/// Windows' own.
/// </summary>
internal sealed class CallCamera : IOwnPicture
{
    /// <summary>The most a call sends (core/src/engine/call_camera.rs).</summary>
    private const int Wide = 1280;
    private const int High = 720;
    /// <summary>The corner's picture is about this wide: sharp enough on a
    /// screen at 200 %; a group's tile, which may be larger, takes more.</summary>
    private const int MirrorWide = 400;
    private const int TileWide = 640;
    /// <summary>So many frames in a row that can't be read: none will be.</summary>
    private const int Hopeless = 10;

    private readonly Action _mirrored;
    private readonly Action _lost;
    /// <summary>What is done with each frame: one of it for all of them.</summary>
    private readonly CameraBitmap.Reading _give;
    private readonly Lock _latest = new();
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private byte[] _mirror = Array.Empty<byte>();
    private byte[] _drawing = Array.Empty<byte>();
    private int _mirrorWidth;
    private int _mirrorHeight;
    /// <summary>Frames in a row that couldn't be read.</summary>
    private int _unread;

    private volatile bool _watched = true;
    private volatile bool _larger;

    public bool Watched
    {
        get => _watched;
        set => _watched = value;
    }

    public bool Larger
    {
        get => _larger;
        set => _larger = value;
    }

    private unsafe CallCamera(Action mirrored, Action lost)
    {
        _give = Give;
        _mirrored = mirrored;
        _lost = lost;
    }

    /// <summary>Opens the camera picked in Settings, or Windows' own choice
    /// when there is none (or it isn't there any more).</summary>
    /// <param name="device">Windows' id for it; empty for its default.</param>
    /// <param name="mirrored">Told, on another thread, of each small picture (<see cref="Mirror"/>).</param>
    /// <param name="lost">Told, on another thread, when it stops by itself: unplugged, say.</param>
    public static async Task<CallCamera> OpenAsync(string device, Action mirrored, Action lost)
    {
        var camera = new CallCamera(mirrored, lost);
        var tries = new List<(string Device, MediaCaptureSharingMode Mode)>();
        foreach (string which in device.Length > 0 ? new[] { device, "" } : new[] { "" })
        {
            tries.Add((which, MediaCaptureSharingMode.ExclusiveControl));
            // Another app has it: seen along with it, at the size that one chose.
            tries.Add((which, MediaCaptureSharingMode.SharedReadOnly));
        }
        Exception? first = null;
        foreach ((string id, MediaCaptureSharingMode mode) in tries)
        {
            try
            {
                await camera.StartAsync(id, mode);
                return camera;
            }
            catch (UnauthorizedAccessException)
            {
                // Windows' own no: the same for any of them.
                await camera.CloseAsync();
                throw;
            }
            catch (Exception error)
            {
                first ??= error;
                await camera.CloseAsync();
            }
        }
        throw first!;
    }

    /// <summary>What to tell of a camera that didn't open.</summary>
    public static async Task<string> WhyAsync(Exception error)
    {
        if (error is UnauthorizedAccessException)
        {
            return Strings.T("The camera couldn't be used. In Windows Settings, Privacy & security > Camera, allow desktop apps to use it.");
        }
        try
        {
            if ((await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)).Count == 0)
            {
                return Strings.T("No camera was found.");
            }
        }
        catch (Exception)
        {
            // Not known: it is there, for all we can tell.
        }
        CrashLog.Write("opening the camera for a call", error);
        return Strings.T("The camera couldn't be opened. Another app may be using it.");
    }

    private async Task StartAsync(string device, MediaCaptureSharingMode mode)
    {
        var setup = new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Video,
            SharingMode = mode,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
        };
        if (device.Length > 0)
        {
            setup.VideoDeviceId = device;
        }
        var capture = new MediaCapture();
        _capture = capture;
        capture.Failed += (_, _) => Lost();
        await capture.InitializeAsync(setup);
        MediaFrameSource source = capture.FrameSources.Values
            .Where(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
            .OrderBy(candidate => candidate.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1)
            .FirstOrDefault() ?? throw new InvalidOperationException("The camera has no picture in colour.");
        if (mode == MediaCaptureSharingMode.ExclusiveControl && Best(source.SupportedFormats) is MediaFrameFormat format)
        {
            try
            {
                await source.SetFormatAsync(format);
            }
            catch (Exception)
            {
                // At the size it is: the engine makes it as small as is needed.
            }
        }
        try
        {
            _reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Nv12);
        }
        catch (Exception)
        {
            // As it gives them, then: made NV12 one by one.
            _reader = await capture.CreateFrameReaderAsync(source);
        }
        // The newest only: a frame we were too late for isn't shown.
        _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        _reader.FrameArrived += FrameArrived;
        MediaFrameReaderStartStatus started = await _reader.StartAsync();
        if (started != MediaFrameReaderStartStatus.Success)
        {
            throw new InvalidOperationException("The camera didn't start: " + started);
        }
    }

    /// <summary>The format nearest to what is sent: fast enough first (some
    /// give their largest picture ten times a second), then the size, then
    /// the least work to read.</summary>
    private static MediaFrameFormat? Best(IReadOnlyList<MediaFrameFormat> formats)
    {
        static double Rate(MediaFrameFormat format) =>
            format.FrameRate.Denominator == 0 ? 0 : (double)format.FrameRate.Numerator / format.FrameRate.Denominator;
        static int Work(string kind) => kind.ToUpperInvariant() switch
        {
            "NV12" => 0,
            "YUY2" => 1,
            "MJPG" => 2,
            _ => 3,
        };
        return formats
            .Where(format => format.VideoFormat is not null)
            .OrderBy(format => Rate(format) < 19 ? 1 : 0)
            .ThenBy(format => Math.Abs((format.VideoFormat.Width * (long)format.VideoFormat.Height) - (Wide * High)))
            .ThenBy(format => Math.Abs(Rate(format) - 30))
            .ThenBy(format => Work(format.Subtype))
            .FirstOrDefault();
    }

    /// <summary>Lets go of the camera (its light goes out).</summary>
    public async Task CloseAsync()
    {
        MediaFrameReader? reader = _reader;
        MediaCapture? capture = _capture;
        _reader = null;
        _capture = null;
        try
        {
            if (reader is not null)
            {
                reader.FrameArrived -= FrameArrived;
                await reader.StopAsync();
                reader.Dispose();
            }
        }
        catch (Exception)
        {
            // Unplugged: nothing left to stop.
        }
        try
        {
            capture?.Dispose();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>It stopped by itself; not while it opens (that is told by
    /// its opening) or once it is closed.</summary>
    private void Lost()
    {
        if (_reader is null)
        {
            return;
        }
        try
        {
            _lost();
        }
        catch (Exception error)
        {
            // On one of Windows' threads, which has no use for it.
            CrashLog.Write("telling that the camera stopped", error);
        }
    }

    private void FrameArrived(MediaFrameReader reader, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using MediaFrameReference? frame = reader.TryAcquireLatestFrame();
            if (frame is null)
            {
                return;
            }
            if (!CameraBitmap.Read(frame, _give))
            {
                // Not as it was asked for: made so, the slow way.
                using SoftwareBitmap? given = frame.VideoMediaFrame?.SoftwareBitmap;
                if (given is null)
                {
                    return;
                }
                using SoftwareBitmap made = SoftwareBitmap.Convert(given, BitmapPixelFormat.Nv12);
                CameraBitmap.Read(made, _give);
            }
            _unread = 0;
        }
        catch (Exception error)
        {
            if (++_unread == Hopeless)
            {
                CrashLog.Write("reading the camera's frames", error);
                Lost();
            }
        }
    }

    /// <summary>A frame, read where Windows holds it: to the engine, and
    /// small for the corner.</summary>
    private unsafe void Give(byte* start, uint length, BitmapPlaneDescription light, BitmapPlaneDescription colours, int width, int height)
    {
        width &= ~1;
        height &= ~1;
        if (width == 0 || height == 0 || light.Stride < width || colours.Stride < width
            || light.StartIndex + ((long)light.Stride * (height - 1)) + width > length
            || colours.StartIndex + ((long)colours.Stride * ((height / 2) - 1)) + width > length)
        {
            return;
        }
        Engine.CameraFrame(start + light.StartIndex, light.Stride, start + colours.StartIndex, colours.Stride, width, height);
        if (_watched)
        {
            int wide = _larger ? TileWide : MirrorWide;
            int step = Math.Max(1, (Math.Max(width, height) + (wide / 2)) / wide);
            lock (_latest)
            {
                _mirrorWidth = width / step;
                _mirrorHeight = height / step;
                int size = _mirrorWidth * _mirrorHeight * 4;
                if (_mirror.Length != size)
                {
                    _mirror = new byte[size];
                }
                CameraMirror.Draw(
                    new ReadOnlySpan<byte>(start + light.StartIndex, (int)(length - light.StartIndex)), light.Stride,
                    new ReadOnlySpan<byte>(start + colours.StartIndex, (int)(length - colours.StartIndex)), colours.Stride,
                    step, _mirrorWidth, _mirrorHeight, _mirror);
            }
            _mirrored();
        }
    }

    public (byte[] Pixels, int Width, int Height) Mirror()
    {
        lock (_latest)
        {
            if (_drawing.Length != _mirror.Length)
            {
                _drawing = new byte[_mirror.Length];
            }
            _mirror.CopyTo(_drawing, 0);
            return (_drawing, _mirrorWidth, _mirrorHeight);
        }
    }
}
