using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace WinZap;

/// <summary>What the others see of us in a video call: our camera
/// (<see cref="CallCamera"/>), or our screen (<see cref="ScreenShare"/>). The
/// engine gets its frames; the window, a small one of each.</summary>
internal interface IOwnPicture
{
    /// <summary>Whether the small picture is looked at: when it isn't, none
    /// is made.</summary>
    bool Watched { get; set; }

    /// <summary>It is for a tile, not for the corner.</summary>
    bool Larger { get; set; }

    /// <summary>The newest small picture (BGRA), for as long as the next one
    /// isn't asked for; its size is 0 before the first.</summary>
    (byte[] Pixels, int Width, int Height) Mirror();

    Task CloseAsync();
}

/// <summary>
/// A screen or a window of ours, shared in a video call: Windows gives a
/// picture of it whenever something on it changes. The newest is
/// taken so many times a second, made as large as a call sends it, and handed
/// to the engine (core/src/camera.rs). One that stands still is handed over
/// again now and then: a phone that lost some of it gets it whole that way.
/// </summary>
internal sealed class ScreenShare : IOwnPicture
{
    /// <summary>The most a call sends of a screen, either way
    /// (core/src/engine/call_camera.rs).</summary>
    private const int Long = 1920;
    private const int Short = 1080;
    /// <summary>How often it is looked at: as often as a call sends one.</summary>
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1.0 / 15);
    /// <summary>One that stands still is given again after this long.</summary>
    private const int Again = 250;
    /// <summary>A window that is being made larger or smaller is sent at the
    /// size it had till it has kept its new one for so long: a new size is a
    /// picture begun anew for whoever sees it.</summary>
    private const int Settled = 300;
    /// <summary>The corner's picture is about this wide, and a group's tile's,
    /// as the camera's are.</summary>
    private const int CornerWide = 400;
    private const int TileWide = 640;
    /// <summary>So many times in a row that it can't be drawn: it never will.</summary>
    private const int Hopeless = 10;

    private readonly GraphicsCaptureItem _item;
    private readonly Action _mirrored;
    private readonly Action<bool> _lost;
    /// <summary>Its own: a drawing here never waits for one of the window's.</summary>
    private readonly CanvasDevice _device = new();
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly CancellationTokenSource _over = new();
    private readonly Task _looks;

    /// <summary>Held while the newest frame is put here, or drawn.</summary>
    private readonly Lock _gate = new();
    private Direct3D11CaptureFrame? _newest;
    private bool _fresh;
    private SizeInt32 _poolSize;
    /// <summary>What is shared is this large, and since when.</summary>
    private SizeInt32 _content;
    private long _contentSince;

    // What is sent, and the small one of it; only the looking's own thread
    // has to do with them.
    private CanvasRenderTarget? _whole;
    private Windows.Storage.Streams.Buffer? _pixels;
    /// <summary>What was drawn last isn't in them yet.</summary>
    private bool _unread;
    private long _given;
    private CanvasRenderTarget? _small;
    private Windows.Storage.Streams.Buffer? _smallPixels;
    private bool _smallDue;
    private int _failed;

    private readonly Lock _latest = new();
    private byte[] _mirror = Array.Empty<byte>();
    private byte[] _drawing = Array.Empty<byte>();
    private int _mirrorWidth;
    private int _mirrorHeight;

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

    /// <summary>Whether this Windows can: what gives frames on a thread of
    /// their own is there since its version 1903.</summary>
    public static bool IsPossible => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && GraphicsCaptureSession.IsSupported();

    // Windows' own way to what is shared of a desktop app: by its handle.
    private static readonly Guid ItemsFactory = new(0x3628E81B, 0x3CAC, 0x4C60, 0xB7, 0xF4, 0x23, 0xCE, 0x0E, 0x0C, 0x33, 0x56);
    private static readonly Guid Item = new(0x79C3F95B, 0x31F7, 0x4EC2, 0xA4, 0x64, 0x63, 0x2E, 0xF5, 0xD3, 0x07, 0x60);

    /// <summary>What was picked of our own list, for Windows to give pictures
    /// of. Fails when it is gone by now.</summary>
    public static unsafe GraphicsCaptureItem ItemOf(ShareSource source)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        IntPtr text = 0, factory = 0, item = 0;
        try
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out text));
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, in ItemsFactory, out factory));
            // After IUnknown's three methods: one for a window, one for a screen.
            void* make = (*(void***)factory)[source.IsScreen ? 4 : 3];
            Guid what = Item;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)make)(factory, source.Handle, &what, &item));
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            foreach (IntPtr held in new[] { item, factory })
            {
                if (held != 0)
                {
                    Marshal.Release(held);
                }
            }
            _ = WindowsDeleteString(text);
        }
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string text, int length, out IntPtr made);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr text);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr name, in Guid what, out IntPtr factory);

    /// <param name="item">What was picked.</param>
    /// <param name="mirrored">Told, on another thread, of each small picture (<see cref="Mirror"/>).</param>
    /// <param name="lost">Told, on another thread, when it stops by itself:
    /// true when what is shared was closed, false when it can't be seen any
    /// more.</param>
    public ScreenShare(GraphicsCaptureItem item, Action mirrored, Action<bool> lost)
    {
        _item = item;
        _mirrored = mirrored;
        _lost = lost;
        _poolSize = _content = item.Size;
        try
        {
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, _poolSize);
            _pool.FrameArrived += FrameArrived;
            _session = _pool.CreateCaptureSession(item);
            _item.Closed += ItemClosed;
            _session.StartCapture();
        }
        catch (Exception)
        {
            _item.Closed -= ItemClosed;
            _session?.Dispose();
            _pool?.Dispose();
            _device.Dispose();
            throw;
        }
        _looks = Task.Run(LookAsync);
    }

    /// <summary>No longer: Windows' own mark round it goes, too. Each of its
    /// parts by itself: with the graphics device lost, one may fail, and the
    /// others are to go all the same.</summary>
    public async Task CloseAsync()
    {
        _over.Cancel();
        Let(() => _item.Closed -= ItemClosed);
        Let(() => _pool.FrameArrived -= FrameArrived);
        await _looks;
        lock (_gate)
        {
            Let(() => _newest?.Dispose());
            _newest = null;
            Let(_session.Dispose);
            Let(_pool.Dispose);
        }
        Let(() => _whole?.Dispose());
        Let(() => _small?.Dispose());
        Let(_device.Dispose);
    }

    private static void Let(Action go)
    {
        try
        {
            go();
        }
        catch (Exception)
        {
            // Gone already.
        }
    }

    private void ItemClosed(GraphicsCaptureItem item, object args) => Lost(closed: true);

    private void Lost(bool closed)
    {
        try
        {
            _lost(closed);
        }
        catch (Exception error)
        {
            // On a thread that has no use for it.
            CrashLog.Write("telling that the screen is no longer shared", error);
        }
    }

    /// <summary>On a thread of Windows' own, as often as the screen changes:
    /// only the newest is kept, for the next look at it.</summary>
    private void FrameArrived(Direct3D11CaptureFramePool pool, object args)
    {
        try
        {
            lock (_gate)
            {
                if (_over.IsCancellationRequested || pool.TryGetNextFrame() is not { } frame)
                {
                    return;
                }
                _newest?.Dispose();
                _newest = frame;
                _fresh = true;
                SizeInt32 size = frame.ContentSize;
                if (size != _content)
                {
                    _content = size;
                    _contentSince = Environment.TickCount64;
                }
            }
        }
        catch (Exception)
        {
            // Closed meanwhile; or the next one is told of.
        }
    }

    private async Task LookAsync()
    {
        using var timer = new PeriodicTimer(Step);
        try
        {
            while (await timer.WaitForNextTickAsync(_over.Token).ConfigureAwait(false))
            {
                try
                {
                    Look();
                    _failed = 0;
                }
                catch (Exception error)
                {
                    if (++_failed == Hopeless)
                    {
                        CrashLog.Write("sharing the screen in a call", error);
                        Lost(closed: false);
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed.
        }
    }

    /// <summary>What there is to see now, drawn and given to the engine; or
    /// what was, again.</summary>
    private void Look()
    {
        if (_device.GetDeviceLostReason() != 0)
        {
            // Else what was last seen would be given for ever.
            throw new InvalidOperationException("The graphics device was lost.");
        }
        long now = Environment.TickCount64;
        lock (_gate)
        {
            DrawWhole(now);
        }
        if (_whole is not { } whole)
        {
            return;
        }
        bool drawn = _unread;
        if (drawn)
        {
            _pixels = Read(whole, _pixels);
            _unread = false;
            _smallDue = true;
        }
        int width = (int)whole.SizeInPixels.Width, height = (int)whole.SizeInPixels.Height;
        // Else they are of the size before: this one couldn't be drawn yet.
        bool whose = _pixels is not null && _pixels.Length == (long)width * height * 4;
        if (whose && (drawn || now - _given >= Again))
        {
            _given = now;
            Give(_pixels!, width, height);
        }
        if (_watched)
        {
            DrawSmall(whole);
        }
    }

    /// <summary>The newest frame, at the size that is sent, if there is a new
    /// one.</summary>
    private void DrawWhole(long now)
    {
        if (_newest is not { } frame || _content.Width < 2 || _content.Height < 2)
        {
            return;
        }
        (int width, int height) = ScreenFit.Sent(_content.Width, _content.Height, Long, Short);
        bool other = _whole is null || _whole.SizeInPixels.Width != width || _whole.SizeInPixels.Height != height;
        if (_whole is null || (other && now - _contentSince >= Settled))
        {
            CanvasRenderTarget? before = _whole;
            _whole = new CanvasRenderTarget(_device, width, height, 96);
            _fresh = true;
            before?.Dispose();
        }
        if (!_fresh)
        {
            return;
        }
        using (CanvasBitmap seen = CanvasBitmap.CreateFromDirect3D11Surface(_device, frame.Surface))
        using (CanvasDrawingSession draw = _whole.CreateDrawingSession())
        {
            // Of a window made larger just now there is only so much.
            double wide = Math.Min(_content.Width, seen.SizeInPixels.Width), high = Math.Min(_content.Height, seen.SizeInPixels.Height);
            draw.Clear(Colors.Black);
            draw.DrawImage(seen, ScreenFit.In(wide, high, _whole.Size.Width, _whole.Size.Height), new Rect(0, 0, wide, high), 1,
                CanvasImageInterpolation.HighQualityCubic);
        }
        _fresh = false;
        _unread = true;
        if (_poolSize != _content)
        {
            // It comes whole from the next frame on, which is there at once.
            _newest = null;
            frame.Dispose();
            _pool.Recreate(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, _content);
            _poolSize = _content;
        }
    }

    /// <summary>The small one, if what is sent is another than it was drawn
    /// from, or it is to be larger.</summary>
    private void DrawSmall(CanvasRenderTarget whole)
    {
        double wide = whole.Size.Width, high = whole.Size.Height;
        double scale = Math.Min(1, (_larger ? TileWide : CornerWide) / Math.Max(wide, high));
        int width = Math.Max(1, (int)Math.Round(wide * scale)), height = Math.Max(1, (int)Math.Round(high * scale));
        if (_small is null || _small.SizeInPixels.Width != width || _small.SizeInPixels.Height != height)
        {
            CanvasRenderTarget? before = _small;
            _small = new CanvasRenderTarget(_device, width, height, 96);
            _smallDue = true;
            before?.Dispose();
        }
        if (!_smallDue)
        {
            return;
        }
        using (CanvasDrawingSession draw = _small.CreateDrawingSession())
        {
            draw.DrawImage(whole, new Rect(0, 0, width, height), whole.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
        }
        _smallPixels = Read(_small, _smallPixels);
        _smallDue = false;
        lock (_latest)
        {
            _mirrorWidth = width;
            _mirrorHeight = height;
            if (_mirror.Length != width * height * 4)
            {
                _mirror = new byte[width * height * 4];
            }
            _smallPixels.CopyTo(_mirror);
        }
        _mirrored();
    }

    /// <summary>A drawing's pixels (BGRA), in the buffer those of the last one
    /// were in, if it is as large.</summary>
    private static Windows.Storage.Streams.Buffer Read(CanvasRenderTarget from, Windows.Storage.Streams.Buffer? into)
    {
        uint size = from.SizeInPixels.Width * from.SizeInPixels.Height * 4;
        if (into is null || into.Capacity != size)
        {
            into = new Windows.Storage.Streams.Buffer(size) { Length = size };
        }
        from.GetPixelBytes(into);
        return into;
    }

    private static unsafe void Give(Windows.Storage.Streams.Buffer pixels, int width, int height)
    {
        if (WindowsRuntimeMarshal.TryGetDataUnsafe(pixels, out IntPtr start) && pixels.Length >= (long)width * height * 4)
        {
            Engine.ScreenFrame((byte*)start, width * 4, width, height);
            // Its bytes are there for as long as it is.
            GC.KeepAlive(pixels);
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

/// <summary>How large a shared screen is sent. Only sums.</summary>
internal static class ScreenFit
{
    /// <summary>As large as it is, or as fits in the most there is, whichever
    /// way it stands; both even, as a video's must be.</summary>
    public static (int Width, int Height) Sent(int width, int height, int most, int least)
    {
        double scale = Math.Min(1, Math.Min((double)most / Math.Max(width, height), (double)least / Math.Min(width, height)));
        static int Even(double size) => Math.Max(4, (int)Math.Round(size / 2) * 2);
        return (Math.Min(most, Even(width * scale)), Math.Min(most, Even(height * scale)));
    }

    /// <summary>All of it, in the middle of a place of another shape.</summary>
    public static Rect In(double width, double height, double placeWidth, double placeHeight)
    {
        double scale = Math.Min(placeWidth / width, placeHeight / height);
        double wide = width * scale, high = height * scale;
        // Rounding makes the place's shape a hair other than its own: filled.
        if (placeWidth - wide < 2)
        {
            wide = placeWidth;
        }
        if (placeHeight - high < 2)
        {
            high = placeHeight;
        }
        return new Rect((placeWidth - wide) / 2, (placeHeight - high) / 2, wide, high);
    }
}
