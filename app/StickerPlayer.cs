using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// The video a sticker is being made of, over and over between the two
/// moments picked, or still at one of them while they are dragged. It is
/// asked for one place at a time (<see cref="Seeker"/>), so the picture
/// follows the hand instead of catching up with where it was.
/// </summary>
internal sealed partial class StickerPlayer : IDisposable
{
    private readonly StickerTrim _trim;
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private readonly MediaSource _source;
    private readonly MediaPlayer _player;
    private readonly Seeker _seek;
    private bool _over;

    /// <param name="trim">What is taken of it, and where it is, is shown there.</param>
    public StickerPlayer(StickerSource video, StickerTrim trim, bool loud)
    {
        _trim = trim;
        _source = MediaSource.CreateFromStorageFile(video.File);
        _player = new MediaPlayer { AutoPlay = true, IsMuted = !loud, Source = _source };
        // Not in Windows' own media controls, nor paused by a media key.
        _player.CommandManager.IsEnabled = false;
        _seek = new Seeker(_player);
        // At the video's own end it stops; unless it was sent back already.
        _player.MediaEnded += (_, _) => _queue.TryEnqueue(() =>
        {
            if (!_seek.Busy)
            {
                Again();
            }
        });
        View = new MediaPlayerElement { AreTransportControlsEnabled = false, Stretch = Stretch.Fill, IsHitTestVisible = false };
        View.SetMediaPlayer(_player);
        CompositionTarget.Rendering += Step;
    }

    public MediaPlayerElement View { get; }

    /// <summary>Paused by whoever watches, not by a drag.</summary>
    public bool Paused { get; private set; }

    public void Loud(bool on) => _player.IsMuted = !on;

    public void Toggle()
    {
        Paused = !Paused;
        if (Paused)
        {
            _player.Pause();
        }
        else
        {
            _player.Play();
        }
        _trim.Playing(!Paused);
    }

    /// <summary>A moment to show, still.</summary>
    public void Show(double seconds)
    {
        _player.Pause();
        _seek.To(seconds);
    }

    /// <summary>From the start of what is taken, unless it was paused.</summary>
    public void Again()
    {
        if (_over || _trim.Dragging)
        {
            return;
        }
        _seek.To(_trim.Start);
        if (!Paused)
        {
            _player.Play();
        }
    }

    private void Step(object? sender, object args)
    {
        if (_trim.Dragging || _seek.Busy)
        {
            return;
        }
        double at = _player.PlaybackSession.Position.TotalSeconds;
        if (at >= _trim.End - 0.03 || at < _trim.Start - 0.15)
        {
            Again();
            at = _trim.Start;
        }
        _trim.At(at);
    }

    public void Dispose()
    {
        if (_over)
        {
            return;
        }
        _over = true;
        CompositionTarget.Rendering -= Step;
        _seek.Forget();
        View.SetMediaPlayer(null);
        _player.Pause();
        _player.Source = null;
        _player.Dispose();
        _source.Dispose();
    }
}
