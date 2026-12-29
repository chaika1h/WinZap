using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// A GIF (WhatsApp sends one as a short video) playing silent and looped,
/// drawn frame by frame into an <see cref="Image"/> with Win2D, as the video
/// notes are: a MediaPlayerElement in a chat's rows draws nothing, so the
/// preview stood still. Made on the window's thread; frames are drawn there,
/// while MediaPlayer creation, playback toggles and disposal run on a
/// background thread so Media Foundation never stalls the UI STA thread or
/// pumps COM messages inside a XAML layout pass.
/// </summary>
internal sealed class GifFrames : IDisposable
{
    private readonly Image _view;
    private readonly DispatcherQueue _queue;
    private readonly object _mediaLock = new();
    private volatile MediaPlayer? _player;
    private MediaSource? _source;
    private CanvasDevice _device;
    private CanvasRenderTarget? _frame;
    private CanvasImageSource? _picture;
    private int _queued;
    private int _syncQueued;
    private int _consecutiveErrors;
    private volatile bool _paused;
    private volatile bool _disposed;
    private bool _shown;

    /// <summary>Its first frame is on screen (the preview under it can go).</summary>
    public event Action? Shown;

    /// <summary>Starting playback failed off-thread so the host should release this slot.</summary>
    public event Action? Failed;

    /// <summary>Throws when Win2D won't start (the caller plays it another way).</summary>
    public GifFrames(string path, Image view, bool startPaused = false)
    {
        _view = view;
        _queue = view.DispatcherQueue;
        _device = CanvasDevice.GetSharedDevice();
        _paused = startPaused;
        _ = Task.Run(() => StartPlayer(path));
    }

    private void StartPlayer(string path)
    {
        bool failed = false;
        lock (_mediaLock)
        {
            if (_disposed)
            {
                return;
            }
            MediaPlayer? player = null;
            MediaSource? source = null;
            try
            {
                player = new MediaPlayer
                {
                    IsLoopingEnabled = true,
                    IsMuted = true,
                    AutoPlay = false,
                    IsVideoFrameServerEnabled = true,
                };
                // Not one of Windows' media sessions (its volume flyout, the lock screen).
                player.CommandManager.IsEnabled = false;
                source = MediaSource.CreateFromUri(new Uri(path));
                _player = player;
                _source = source;
                player.VideoFrameAvailable += OnFrame;
                player.Source = source;
                if (!_disposed && !_paused)
                {
                    player.Play();
                }
            }
            catch (Exception)
            {
                _player = null;
                _source = null;
                TearDown(player, source, OnFrame);
                failed = !_disposed;
            }
        }
        if (failed)
        {
            _queue.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    Failed?.Invoke();
                }
            });
        }
    }

    public void Pause()
    {
        if (_disposed || _paused)
        {
            return;
        }
        _paused = true;
        SyncPlayback();
    }

    public void Play()
    {
        if (_disposed || !_paused)
        {
            return;
        }
        _paused = false;
        _consecutiveErrors = 0;
        SyncPlayback();
    }

    private void SyncPlayback()
    {
        if (Interlocked.Exchange(ref _syncQueued, 1) != 0)
        {
            return;
        }
        _ = Task.Run(() =>
        {
            lock (_mediaLock)
            {
                Interlocked.Exchange(ref _syncQueued, 0);
                if (_disposed || _player is not MediaPlayer player)
                {
                    return;
                }
                try
                {
                    if (_paused)
                    {
                        player.Pause();
                    }
                    else
                    {
                        player.Play();
                    }
                }
                catch (Exception)
                {
                }
            }
        });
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
        MediaPlayer? player = _player;
        if (_disposed || _paused || player is null)
        {
            return;
        }
        try
        {
            MediaPlaybackSession session = player.PlaybackSession;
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
            player.CopyFrameToVideoSurface(_frame);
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
            // lost (sleep/wake, driver reset), tell Win2D to discard the dead shared
            // device before grabbing a fresh one.
            _frame?.Dispose();
            _frame = null;
            _picture = null;
            if (_device.IsDeviceLost(error.HResult))
            {
                try
                {
                    _device.RaiseDeviceLost();
                }
                catch (Exception)
                {
                }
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
        _view.Source = null;
        _frame?.Dispose();
        _frame = null;
        _picture = null;
        // Tear down MediaPlayer off the UI STA thread so Media Foundation
        // never blocks scrolling or pumps COM messages during XAML layout.
        _ = Task.Run(() =>
        {
            lock (_mediaLock)
            {
                MediaPlayer? player = _player;
                MediaSource? source = _source;
                _player = null;
                _source = null;
                TearDown(player, source, OnFrame);
            }
        });
    }

    private static void TearDown(MediaPlayer? player, MediaSource? source, TypedEventHandler<MediaPlayer, object> handler)
    {
        if (player is not null)
        {
            try
            {
                player.VideoFrameAvailable -= handler;
            }
            catch (Exception)
            {
            }
            try
            {
                player.Pause();
            }
            catch (Exception)
            {
            }
            try
            {
                player.Source = null;
            }
            catch (Exception)
            {
            }
            try
            {
                player.Dispose();
            }
            catch (Exception)
            {
            }
        }
        if (source is not null)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}
