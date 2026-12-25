namespace WinZap;

/// <summary>
/// Where a playing video is, frame by frame. The player tells its position
/// only a few times a second: a line drawn from that moves in steps, long
/// ones on a short video. Between two of its answers this goes on at the
/// speed it plays at, and after a jump it stands where it was sent until
/// the player has got there.
/// </summary>
internal sealed class Playhead
{
    /// <summary>Behind by less than this, the player is only late to say:
    /// the line doesn't step back for it.</summary>
    private const double Late = 0.35;
    /// <summary>How long it goes on by itself with no word from the player.</summary>
    private const double Alone = 0.3;
    private const double SeekWait = 0.6;

    private double _told, _from, _at, _target;
    private double _since = -1, _seekUntil = -1;

    /// <summary>Another video: from its start.</summary>
    public void Reset()
    {
        _told = _from = _at = 0;
        _since = _seekUntil = -1;
    }

    /// <summary>Sent to a place, in seconds, by hand.</summary>
    public void Seek(double seconds, double now)
    {
        _target = _at = seconds;
        _seekUntil = now + SeekWait;
        _since = -1;
    }

    /// <summary>Where to draw it: from what the player says, its length,
    /// the speed, whether it plays, and the time now, all in seconds.</summary>
    public double At(double told, double length, double rate, bool playing, double now)
    {
        if (_seekUntil >= 0)
        {
            if (now < _seekUntil && Math.Abs(told - _target) > 0.25)
            {
                return _at = Math.Clamp(_target, 0, length);
            }
            _seekUntil = -1;
            _since = -1;
        }
        if (!playing)
        {
            _since = -1;
            return _at = Math.Clamp(told, 0, length);
        }
        if (_since < 0 || Math.Abs(told - _told) > 0.0005)
        {
            bool late = _since >= 0 && told < _at && _at - told < Late;
            _told = told;
            _from = late ? _at : told;
            _since = now;
        }
        return _at = Math.Clamp(_from + Math.Min(now - _since, Alone) * rate, 0, length);
    }
}
