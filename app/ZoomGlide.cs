using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A zoom that glides: each notch of the wheel moves where it is going, and
/// what is shown follows a part of the way each frame, as the messages do
/// under the wheel. Used by the photo viewer and a call's picture.
/// </summary>
internal sealed class ZoomGlide(Action<ZoomSpot> put)
{
    /// <summary>How fast it closes in, as an exponent of the seconds.</summary>
    private const double Rate = 16;
    /// <summary>One notch of the wheel, and one press of + or -.</summary>
    private const double Notch = 1.25;
    public const double Step = 1.5;
    /// <summary>A double click.</summary>
    public const double Tapped = 2.5;

    private long _at;

    /// <summary>What is on screen.</summary>
    public ZoomSpot Shown { get; private set; } = ZoomSpot.Whole;

    /// <summary>Where it is going (or stands).</summary>
    public ZoomSpot Going { get; private set; } = ZoomSpot.Whole;

    public bool Moving { get; private set; }

    /// <summary>How much closer a turn of the wheel goes: 120 a notch, and
    /// a few at a time from a touchpad.</summary>
    public static double Turned(int wheel) => Math.Pow(Notch, wheel / 120.0);

    /// <summary>There at once, for good: what is on its way stops.</summary>
    public void Set(ZoomSpot spot)
    {
        Stop();
        Shown = spot;
        Going = spot;
        put(spot);
    }

    /// <summary>There in a glide.</summary>
    public void To(ZoomSpot spot)
    {
        if (!Motion.Enabled || Shown.Near(spot))
        {
            Set(spot);
            return;
        }
        Going = spot;
        if (!Moving)
        {
            Moving = true;
            _at = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += Tick;
        }
    }

    /// <summary>Both what is shown and where it goes, changed alike: moved
    /// under the pointer, or kept within another size.</summary>
    public void Both(Func<ZoomSpot, ZoomSpot> change)
    {
        Shown = change(Shown);
        Going = change(Going);
        put(Shown);
    }

    /// <summary>It stays where it is now, to be moved by something else;
    /// <paramref name="shown"/> is where that has left it.</summary>
    public void Stop(ZoomSpot? shown = null)
    {
        if (Moving)
        {
            Moving = false;
            CompositionTarget.Rendering -= Tick;
        }
        Shown = shown ?? Shown;
        Going = Shown;
    }

    private void Tick(object? sender, object args)
    {
        long now = Stopwatch.GetTimestamp();
        double passed = Math.Clamp((now - _at) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _at = now;
        ZoomSpot next = Shown.Towards(Going, 1 - Math.Exp(-Rate * passed));
        if (next.Near(Going))
        {
            Set(Going);
            return;
        }
        Shown = next;
        put(next);
    }
}
