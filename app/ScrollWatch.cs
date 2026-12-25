using System.Diagnostics;

namespace WinZap;

/// <summary>
/// How evenly the chat scrolls, measured while it does: a scroll with frames
/// that came late leaves a line in scroll.log in the data folder, with how
/// long the worst one took and what was done meanwhile (rows filled, memory
/// collected). Only numbers, nothing of the chat. It costs a clock reading a
/// frame, and writes once the scroll is over.
/// </summary>
internal static class ScrollWatch
{
    /// <summary>A frame that took longer shows as a hitch.</summary>
    private const double LateMs = 34;
    /// <summary>Longer than this, nobody was moving it.</summary>
    private const double StillMs = 400;
    /// <summary>A touchpad moves the list by itself, without the window's
    /// frames: only a frame that missed this much of the way was late.</summary>
    private const double MissedPx = 40;
    private const long MaxLogBytes = 128 * 1024;

    private static bool _on;
    private static string _how = "";
    private static long _began, _last;
    private static double _offset, _worst, _rowsWorstMs;
    private static int _frames, _late, _rows, _rowsNow, _rowsWorst;
    private static long _rowTicks;
    private static TimeSpan _paused;
    private static (int First, int Second, int Full) _collected;

    private static string FilePath => Path.Combine(App.DataDir, "scroll.log");

    /// <summary>The reader moved the list, one frame's worth.</summary>
    /// <param name="how">What moves it: wheel, touchpad, thumb.</param>
    public static void Moved(string how, double offset)
    {
        long now = Stopwatch.GetTimestamp();
        if (!_on || how != _how)
        {
            Rested();
            _on = true;
            _how = how;
            _began = now;
            (_frames, _late, _rows, _rowsWorst) = (0, 0, 0, 0);
            (_worst, _rowsWorstMs) = (0, 0);
            _paused = GC.GetTotalPauseDuration();
            _collected = Collected();
        }
        else
        {
            double took = Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
            _frames++;
            _rows += _rowsNow;
            if (took is > LateMs and < StillMs && (how != "touchpad" || Math.Abs(offset - _offset) >= MissedPx))
            {
                _late++;
                if (took > _worst)
                {
                    _worst = took;
                    _rowsWorst = _rowsNow;
                    _rowsWorstMs = _rowTicks * 1000.0 / Stopwatch.Frequency;
                }
            }
        }
        _last = now;
        _offset = offset;
        _rowsNow = 0;
        _rowTicks = 0;
    }

    /// <summary>A row was filled with a message, and how long that took here.</summary>
    public static void Row(long began)
    {
        _rowsNow++;
        _rowTicks += Stopwatch.GetTimestamp() - began;
    }

    /// <summary>The list came to rest.</summary>
    public static void Rested()
    {
        if (!_on)
        {
            return;
        }
        _on = false;
        if (_late == 0)
        {
            return;
        }
        (int first, int second, int full) = Collected();
        string line = FormattableString.Invariant(
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {_how}: {Stopwatch.GetElapsedTime(_began, _last).TotalSeconds:0.0} s, {_frames} frames, {_late} late, ")
            + FormattableString.Invariant(
            $"worst {_worst:0} ms with {_rowsWorst} rows ({_rowsWorstMs:0.0} ms), {_rows} rows in all, ")
            + FormattableString.Invariant(
            $"memory collected {first - _collected.First}/{second - _collected.Second}/{full - _collected.Full} times, {(GC.GetTotalPauseDuration() - _paused).TotalMilliseconds:0.0} ms still{Environment.NewLine}");
        _ = Task.Run(() => Write(line));
    }

    private static (int, int, int) Collected() => (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

    private static readonly object WriteLock = new();

    private static void Write(string line)
    {
        lock (WriteLock)
        {
            try
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxLogBytes)
                {
                    File.Delete(FilePath);
                }
                File.AppendAllText(FilePath, line);
            }
            catch (Exception)
            {
                // Nowhere to write it.
            }
        }
    }
}
