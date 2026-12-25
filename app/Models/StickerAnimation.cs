using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace WinZap;

/// <summary>
/// An animated sticker, played as WhatsApp plays it: once through, stopping
/// on its last frame. Windows shows at most an animated WebP's first frame,
/// so the engine's libwebp decodes the frames (wz_anim_*, core/src/anim.rs)
/// on a background thread, one at a time as each is due, already at the size
/// the sticker is drawn at, into the one bitmap on screen: a playing sticker
/// holds a frame, never all of them.
/// </summary>
internal sealed partial class StickerAnimation
{
    [LibraryImport("winzap_core", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr wz_anim_open(string path, uint side, out uint width, out uint height);

    [LibraryImport("winzap_core")]
    private static unsafe partial int wz_anim_next(IntPtr anim, byte* pixels, nuint len);

    [LibraryImport("winzap_core")]
    private static partial void wz_anim_close(IntPtr anim);

    /// <summary>A frame running this late is shown at once, and the next
    /// ones are timed from it, rather than rushed through to catch up.</summary>
    private static readonly TimeSpan TooLate = TimeSpan.FromMilliseconds(250);

    private readonly int _side;
    private readonly Action<ImageSource> _show;
    private WriteableBitmap? _bitmap;
    private CancellationTokenSource? _run;

    /// <param name="path">The sticker's file.</param>
    /// <param name="side">The most pixels across or down it is drawn at.</param>
    /// <param name="show">Puts the frames' bitmap on the bubble.</param>
    public StickerAnimation(string path, int side, Action<ImageSource> show)
    {
        Path = path;
        _side = Math.Max(1, side);
        _show = show;
    }

    public string Path { get; }

    /// <summary>Playing through, now.</summary>
    public bool Playing { get; private set; }

    /// <summary>A frame is on its bitmap (or on its way).</summary>
    public bool Started => _bitmap is not null || _run is not null;

    /// <summary>Whether the file is an animated WebP: an extended ("VP8X")
    /// header with its animation flag. Reads its first bytes only.</summary>
    public static bool IsAnimated(string path)
    {
        try
        {
            Span<byte> head = stackalloc byte[21];
            using FileStream file = File.OpenRead(path);
            if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length)
            {
                return false;
            }
            return head[..4].SequenceEqual("RIFF"u8)
                && head[8..12].SequenceEqual("WEBP"u8)
                && head[12..16].SequenceEqual("VP8X"u8)
                && (head[20] & 0x02) != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>How many frames an animated WebP has, told by its chunks.</summary>
    public static int FramesIn(string path)
    {
        int count = 0;
        try
        {
            using FileStream file = File.OpenRead(path);
            Span<byte> chunk = stackalloc byte[8];
            for (long at = 12; at + 8 <= file.Length;)
            {
                file.Position = at;
                file.ReadExactly(chunk);
                if (chunk[..4].SequenceEqual("ANMF"u8))
                {
                    count++;
                }
                // Each is padded to an even length.
                long length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
                at += 8 + length + (length & 1);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // What was counted so far.
        }
        return count;
    }

    /// <summary>The size of an animated WebP's frames; null when the engine
    /// can't read it.</summary>
    public static (int Width, int Height)? SizeOf(string path)
    {
        IntPtr anim = wz_anim_open(path, uint.MaxValue, out uint width, out uint height);
        if (anim == IntPtr.Zero)
        {
            return null;
        }
        wz_anim_close(anim);
        return ((int)width, (int)height);
    }

    /// <summary>All its frames at their full size, one after the other: the
    /// pixels (premultiplied BGRA, the same array each time), the size and
    /// how long it shows, until <paramref name="more"/> has enough.</summary>
    public static void Read(string path, Func<byte[], int, int, int, bool> more)
    {
        IntPtr anim = wz_anim_open(path, uint.MaxValue, out uint width, out uint height);
        if (anim == IntPtr.Zero)
        {
            return;
        }
        try
        {
            var pixels = new byte[checked((int)(width * height * 4))];
            int lasts;
            while ((lasts = NextFrame(anim, pixels)) > 0 && more(pixels, (int)width, (int)height, lasts))
            {
            }
        }
        finally
        {
            wz_anim_close(anim);
        }
    }

    /// <summary>Its first frame, still, until it plays.</summary>
    public void ShowStill()
    {
        if (!Started)
        {
            Run(play: false);
        }
    }

    /// <summary>A play-through got to its last frame (not stopped first).</summary>
    public event Action? Ended;

    /// <summary>Plays it once through from the start; nothing while it plays.</summary>
    public void Play()
    {
        if (!Playing)
        {
            Run(play: true);
        }
    }

    /// <summary>Plays it once through from the start, even while it plays
    /// (a sound sticker's sound began).</summary>
    public void Restart() => Run(play: true);

    /// <summary>Stops, and lets its bitmap go (the bubble is far from the screen).</summary>
    public void Release()
    {
        _run?.Cancel();
        _run = null;
        Playing = false;
        _bitmap = null;
    }

    private async void Run(bool play)
    {
        _run?.Cancel();
        var run = new CancellationTokenSource();
        _run = run;
        Playing = play;
        DispatcherQueue queue = DispatcherQueue.GetForCurrentThread();
        string path = Path;
        uint side = (uint)_side;
        bool stopped = false;
        try
        {
            await Task.Run(() => DecodeAsync(path, side, play, queue, run), run.Token);
        }
        catch (OperationCanceledException)
        {
            // Stopped, or another run took over.
            stopped = true;
        }
        bool ended = play && !stopped && ReferenceEquals(_run, run);
        if (ReferenceEquals(_run, run))
        {
            _run = null;
            Playing = false;
        }
        run.Dispose();
        if (ended)
        {
            Ended?.Invoke();
        }
    }

    /// <summary>On a background thread: each frame decoded, held until it is
    /// due, then drawn on the UI thread (the next is decoded once it is).</summary>
    private async Task DecodeAsync(string path, uint side, bool play, DispatcherQueue queue, CancellationTokenSource run)
    {
        CancellationToken stop = run.Token;
        IntPtr anim = wz_anim_open(path, side, out uint width, out uint height);
        if (anim == IntPtr.Zero)
        {
            return;
        }
        try
        {
            var pixels = new byte[checked((int)(width * height * 4))];
            long due = Stopwatch.GetTimestamp();
            while (!stop.IsCancellationRequested)
            {
                int lasts = NextFrame(anim, pixels);
                if (lasts <= 0)
                {
                    break;
                }
                TimeSpan wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, stop);
                }
                else if (-wait > TooLate)
                {
                    due = Stopwatch.GetTimestamp();
                }
                var drawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!queue.TryEnqueue(() =>
                    {
                        if (!stop.IsCancellationRequested)
                        {
                            Draw(pixels, (int)width, (int)height);
                        }
                        drawn.TrySetResult();
                    }))
                {
                    break;
                }
                await drawn.Task.WaitAsync(stop);
                if (!play)
                {
                    break;
                }
                due += lasts * Stopwatch.Frequency / 1000;
            }
        }
        finally
        {
            wz_anim_close(anim);
        }
    }

    private static unsafe int NextFrame(IntPtr anim, byte[] pixels)
    {
        fixed (byte* at = pixels)
        {
            return wz_anim_next(anim, at, (nuint)pixels.Length);
        }
    }

    /// <summary>On the UI thread: the frame onto the bitmap on screen.</summary>
    private void Draw(byte[] pixels, int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height);
        }
        pixels.CopyTo(0, _bitmap.PixelBuffer, 0, pixels.Length);
        _bitmap.Invalidate();
        _show(_bitmap);
    }
}
