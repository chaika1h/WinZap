using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// A GIF (WhatsApp sends one as a short video) playing silent and looped,
/// drawn frame by frame into an <see cref="Image"/> with Win2D, as the video
/// notes are: a MediaPlayerElement in a chat's rows draws nothing, so the
/// preview stood still. Made on the window's thread; frames are drawn there.
/// </summary>
internal sealed class GifFrames : IDisposable
{
    private readonly MediaPlayer _player;
    private readonly MediaSource _source;
    private readonly Image _view;
    private readonly DispatcherQueue _queue;
    private CanvasDevice _device;
    private CanvasRenderTarget? _frame;
    private CanvasImageSource? _picture;
    private int _queued;
    private int _consecutiveErrors;
    private bool _paused;
    private bool _disposed;
    private bool _shown;

    /// <summary>Its first frame is on screen (the preview under it can go).</summary>
    public event Action? Shown;

    /// <summary>Throws when Win2D won't start (the caller plays it another way).</summary>
    public GifFrames(string path, Image view, bool startPaused = false)
    {
        _view = view;
        _queue = view.DispatcherQueue;
        _device = CanvasDevice.GetSharedDevice();
        _paused = startPaused;
        _player = new MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = !startPaused,
            IsVideoFrameServerEnabled = true,
        };
        // Not one of Windows' media sessions (its volume flyout, the lock screen).
        _player.CommandManager.IsEnabled = false;
        _player.VideoFrameAvailable += OnFrame;
        try
        {
            _source = MediaSource.CreateFromUri(new Uri(path));
            _player.Source = _source;
        }
        catch (Exception)
        {
            _player.VideoFrameAvailable -= OnFrame;
            _player.Dispose();
            throw;
        }
    }

    public void Pause()
    {
        if (_disposed || _paused)
        {
            return;
        }
        _paused = true;
        try
        {
            _player.Pause();
        }
        catch (Exception)
        {
        }
    }

    public void Play()
    {
        if (_disposed || !_paused)
        {
            return;
        }
        _paused = false;
        _consecutiveErrors = 0;
        try
        {
            _player.Play();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The most pixels a frame is drawn with, along its longer side.</summary>
    private const uint Widest = 1280;

    private void OnFrame(MediaPlayer sender, object args)
    {
        if (_disposed || _paused)
        {
            return;
        }
        // One frame waiting at a time: a busy window skips, it doesn't queue up.
        if (Interlocked.Exchange(ref _queued, 1) == 0 && !_queue.TryEnqueue(Draw))
        {
            _queued = 0;
        }
    }

    private void Draw()
    {
        Interlocked.Exchange(ref _queued, 0);
        if (_disposed || _paused)
        {
            return;
        }
        try
        {
            MediaPlaybackSession session = _player.PlaybackSession;
            uint width = session.NaturalVideoWidth;
            uint height = session.NaturalVideoHeight;
            if (width == 0 || height == 0)
            {
                return;
            }
            // A GIF is drawn small: one that says it is huge takes no more.
            double fit = Math.Min(1, (double)Widest / Math.Max(width, height));
            width = Math.Max(1, (uint)(width * fit));
            height = Math.Max(1, (uint)(height * fit));
            if (_frame is null || _frame.SizeInPixels.Width != width || _frame.SizeInPixels.Height != height)
            {
                _frame?.Dispose();
                _frame = new CanvasRenderTarget(_device, width, height, 96);
                _picture = new CanvasImageSource(_device, width, height, 96);
                _view.Source = _picture;
            }
            _player.CopyFrameToVideoSurface(_frame);
            using (CanvasDrawingSession drawing = _picture!.CreateDrawingSession(Microsoft.UI.Colors.Transparent))
            {
                drawing.DrawImage(_frame);
            }
            _consecutiveErrors = 0;
            if (!_shown)
            {
                _shown = true;
                Shown?.Invoke();
            }
        }
        catch (Exception error)
        {
            // Release the old surface before retrying; if the graphics device was
            // lost (sleep/wake, driver reset), grab the fresh shared device.
            _frame?.Dispose();
            _frame = null;
            _picture = null;
            if (_device.IsDeviceLost(error.HResult))
            {
                try
                {
                    _device = CanvasDevice.GetSharedDevice();
                }
                catch (Exception)
                {
                }
            }
            // Stop spinning if frames keep failing continuously.
            if (++_consecutiveErrors >= 5)
            {
                Pause();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _paused = true;
        _player.VideoFrameAvailable -= OnFrame;
        try
        {
            _player.Pause();
            _player.Source = null;
        }
        catch (Exception)
        {
        }
        _player.Dispose();
        _source.Dispose();
        _frame?.Dispose();
        _frame = null;
        _picture = null;
    }
}
