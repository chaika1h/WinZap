using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// The camera's picture, live and the way a mirror shows us: to take a photo
/// by, or to see that it works. It is a call's camera (<see cref="CallCamera"/>)
/// with nobody at the other end, drawn frame by frame: Windows' own player,
/// which showed it before, stayed black now and then and told nobody.
/// </summary>
internal sealed class CameraView : IDisposable
{
    /// <summary>The opening or closing under way: the next one waits for it,
    /// or it would find the camera taken, by us.</summary>
    private static Task _busy = Task.CompletedTask;

    /// <summary>Done once the camera is let go of: a call waits for it too.</summary>
    public static Task Idle => _busy;

    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private CallCamera? _camera;
    private CallWindow.Drawn? _frame;
    private int _waits;

    public Image Picture { get; } = new() { Stretch = Stretch.UniformToFill };

    private CameraView()
    {
    }

    /// <summary>Opens it; there is a picture then. Null when it was no longer
    /// wanted by the time it could open.</summary>
    /// <param name="device">Windows' id for it; empty for its default.</param>
    /// <param name="wanted">Asked before and after.</param>
    /// <param name="lost">Told when it stops by itself: unplugged, say.</param>
    public static async Task<CameraView?> OpenAsync(string device, CameraUse use, Func<bool> wanted, Action lost)
    {
        Task before = _busy;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _busy = done.Task;
        try
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (!wanted())
            {
                return null;
            }
            var view = new CameraView();
            CallCamera camera = await CallCamera.OpenAsync(device, view.Mirrored, () => view._queue.TryEnqueue(() =>
            {
                if (view._camera is not null)
                {
                    lost();
                }
            }), use);
            if (!wanted())
            {
                await camera.CloseAsync();
                return null;
            }
            view._camera = camera;
            view.Draw();
            return view;
        }
        finally
        {
            done.SetResult();
        }
    }

    /// <summary>A photo, the right way round.</summary>
    public async Task TakeAsync(StorageFile file)
    {
        if (_camera?.Capture is { } capture)
        {
            try
            {
                await capture.CapturePhotoToStorageFileAsync(ImageEncodingProperties.CreateJpeg(), file);
                return;
            }
            catch (Exception error)
            {
                // Seen along with another app, it may take none.
                CrashLog.Write("taking a photo with the camera", error);
            }
        }
        await KeepFrameAsync(file);
    }

    /// <summary>The frame on screen as the photo, turned back from how a
    /// mirror shows it.</summary>
    private async Task KeepFrameAsync(StorageFile file)
    {
        if (_frame is null)
        {
            throw new InvalidOperationException("The camera has given no picture.");
        }
        byte[] pixels = _frame.Pixels.ToArray();
        int width = _frame.Width, height = _frame.Height;
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        stream.Size = 0;
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        encoder.BitmapTransform.Flip = BitmapFlip.Horizontal;
        await encoder.FlushAsync();
    }

    /// <summary>A frame is there, told on a thread of Windows' own: one of
    /// them waits to be drawn at a time.</summary>
    private void Mirrored()
    {
        if (Interlocked.Exchange(ref _waits, 1) == 0 && !_queue.TryEnqueue(Draw))
        {
            Volatile.Write(ref _waits, 0);
        }
    }

    private void Draw()
    {
        Volatile.Write(ref _waits, 0);
        if (_camera is null)
        {
            return;
        }
        (byte[] pixels, int width, int height) = _camera.Mirror();
        if (width == 0 || height == 0 || pixels.Length != width * height * 4)
        {
            return;
        }
        if (_frame is null || _frame.Width != width || _frame.Height != height)
        {
            _frame = new CallWindow.Drawn(width, height);
        }
        Span<byte> to = _frame.Pixels;
        if (to.Length == pixels.Length)
        {
            pixels.CopyTo(to);
            _frame.ShowIn(Picture);
        }
    }

    public void Dispose()
    {
        if (_camera is { } camera)
        {
            _camera = null;
            _busy = CloseAsync(_busy, camera);
        }
    }

    private static async Task CloseAsync(Task before, CallCamera camera)
    {
        await camera.CloseAsync();
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
