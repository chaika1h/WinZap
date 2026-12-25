using Microsoft.UI.Dispatching;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// Sends a player to places in what it plays, one at a time: the next once
/// it has got there. Asked for every place a hand drags over, it would still
/// be catching up with where the hand was; this way it shows where it is.
/// </summary>
internal sealed class Seeker
{
    /// <summary>A place not reached in this long isn't waited for.</summary>
    private const long Patience = 600;

    private readonly MediaPlayer _player;
    private double? _next;
    private long _askedAt;
    private bool _asked;

    /// <summary>Made on the window's thread, and used on it.</summary>
    public Seeker(MediaPlayer player)
    {
        _player = player;
        DispatcherQueue queue = DispatcherQueue.GetForCurrentThread();
        player.PlaybackSession.SeekCompleted += (_, _) => queue.TryEnqueue(Arrived);
    }

    /// <summary>On its way: where the player says it is, is where it was.</summary>
    public bool Busy => _asked && Environment.TickCount64 - _askedAt < Patience;

    public void To(double seconds)
    {
        if (Busy)
        {
            _next = seconds;
            return;
        }
        _next = null;
        _asked = true;
        _askedAt = Environment.TickCount64;
        _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Another thing plays now, or nothing: no place in the last.</summary>
    public void Forget()
    {
        _asked = false;
        _next = null;
    }

    private void Arrived()
    {
        _asked = false;
        if (_next is double next)
        {
            To(next);
        }
    }
}

internal static class MediaLength
{
    /// <summary>How long what plays is; nothing while that isn't known: until
    /// it is, Windows may say it is as long as can be, and no part of that is
    /// a time.</summary>
    public static TimeSpan Length(this MediaPlaybackSession session) =>
        session.NaturalDuration is TimeSpan length && length > TimeSpan.Zero && length < TimeSpan.MaxValue ? length : TimeSpan.Zero;
}
