using System.Runtime.CompilerServices;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// A player's speed changed without the pop. Changing a playing
/// MediaPlayer's rate (1× to 1.5×, and back) makes Windows put its pitch-
/// keeping time-stretch into the sound's path (or take it out): what was
/// queued for the speakers is dropped and the sound starts again mid-wave,
/// a click and a moment lost. Here the sound fades out first (a few tens of
/// milliseconds, too short to notice as a fade), the rate changes in the
/// silence, and it fades back in; a voice message also goes back to where
/// it was heard to, so nothing is skipped.
/// </summary>
internal static class SmoothRate
{
    private sealed class Ramp
    {
        public int Turn;
        /// <summary>The volume to come back to while a change is under way.</summary>
        public double Volume = -1;
    }

    private static readonly ConditionalWeakTable<MediaPlayer, Ramp> Ramps = new();

    private const int FadeOutMs = 60;
    private const int FadeInMs = 110;
    private const int StepMs = 15;

    /// <summary>The player to <paramref name="rate"/>: at once when it isn't
    /// playing; else faded out, changed, faded back in. <paramref name="rewind"/>
    /// goes back to where it had been heard to (sound only: a video would
    /// stall a moment on the seek).</summary>
    public static async void Set(MediaPlayer player, double rate, bool rewind)
    {
        try
        {
            MediaPlaybackSession session = player.PlaybackSession;
            if (Math.Abs(session.PlaybackRate - rate) < 0.001)
            {
                return;
            }
            Ramp ramp = Ramps.GetValue(player, _ => new Ramp());
            int mine = ++ramp.Turn;
            if (session.PlaybackState != MediaPlaybackState.Playing)
            {
                // Paused part way through the change before: it isn't
                // finishing any more, so its volume comes back here.
                Settle(player, ramp);
                session.PlaybackRate = rate;
                return;
            }
            if (ramp.Volume < 0)
            {
                ramp.Volume = player.Volume;
            }
            double full = ramp.Volume;
            if (!await Fade(player, ramp, mine, player.Volume, 0, FadeOutMs))
            {
                return;
            }
            TimeSpan heard = session.Position;
            session.PlaybackRate = rate;
            if (rewind)
            {
                session.Position = heard;
            }
            // The sound's path set up again before it is heard.
            await Task.Delay(StepMs * 2);
            if (ramp.Turn != mine)
            {
                return;
            }
            if (await Fade(player, ramp, mine, 0, full, FadeInMs))
            {
                Settle(player, ramp);
            }
        }
        catch (Exception)
        {
            // What it played went (the message closed): only its volume is left.
            Stop(player);
        }
    }

    /// <summary>A change under way let go of (another file comes on this
    /// player): its rate isn't set any more, its volume is back.</summary>
    public static void Stop(MediaPlayer player)
    {
        if (Ramps.TryGetValue(player, out Ramp? ramp))
        {
            ramp.Turn++;
            try
            {
                Settle(player, ramp);
            }
            catch (Exception)
            {
                // The player itself went.
            }
        }
    }

    private static void Settle(MediaPlayer player, Ramp ramp)
    {
        if (ramp.Volume >= 0)
        {
            player.Volume = ramp.Volume;
            ramp.Volume = -1;
        }
    }

    /// <summary>The volume from one level to another, in steps; false when
    /// a newer change took over (it finishes the job).</summary>
    private static async Task<bool> Fade(MediaPlayer player, Ramp ramp, int mine, double from, double to, int milliseconds)
    {
        int steps = Math.Max(1, milliseconds / StepMs);
        for (int step = 1; step <= steps; step++)
        {
            if (ramp.Turn != mine)
            {
                return false;
            }
            player.Volume = from + (to - from) * step / steps;
            await Task.Delay(StepMs);
        }
        return ramp.Turn == mine;
    }
}
