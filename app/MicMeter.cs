using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Capture;

namespace WinZap;

/// <summary>
/// How loud the microphone is now, as a row of bars, to see that one is heard.
/// It listens only while it is looked at; what it hears goes into a file that
/// is thrown away, a new one every minute.
/// </summary>
internal sealed class MicMeter
{
    private const int Bars = 14;
    private const double Rest = 0.25;
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(90), Each = TimeSpan.FromMinutes(1);

    private readonly Func<string> _microphone;
    private readonly Action<bool> _heard;
    private readonly Border[] _bars = new Border[Bars];
    private bool _wanted, _running;
    private double _level;

    public StackPanel View { get; }

    /// <param name="microphone">The one chosen; asked while it listens, too.</param>
    /// <param name="heard">Told whether it could be listened to.</param>
    public MicMeter(Func<string> microphone, Action<bool> heard)
    {
        _microphone = microphone;
        _heard = heard;
        View = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        for (int index = 0; index < Bars; index++)
        {
            _bars[index] = new Border
            {
                Width = 3,
                Height = 14,
                CornerRadius = new CornerRadius(1.5),
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                Opacity = Rest,
            };
            View.Children.Add(_bars[index]);
        }
    }

    /// <summary>It is looked at, or no longer.</summary>
    public void Hear(bool on)
    {
        _wanted = on;
        if (on && !_running)
        {
            _ = RunAsync();
        }
    }

    private async Task RunAsync()
    {
        _running = true;
        try
        {
            while (_wanted)
            {
                await ListenAsync();
                _heard(true);
            }
        }
        catch (Exception)
        {
            // Not allowed, or gone: asked again when it is next looked at.
            _wanted = false;
            _heard(false);
        }
        finally
        {
            _running = false;
            Show(0);
        }
    }

    private async Task ListenAsync()
    {
        string microphone = _microphone();
        string path = Path.Combine(Path.GetTempPath(), $"WinZap level {Guid.NewGuid():N}.wav");
        try
        {
            using var capture = new MediaCapture();
            await MainWindow.RecordToAsync(capture, microphone, path);
            _heard(true);
            try
            {
                DateTime until = DateTime.UtcNow + Each;
                while (_wanted && microphone == _microphone() && DateTime.UtcNow < until)
                {
                    await Task.Delay(Look);
                    Show(MainWindow.SampleWavTailLoudness(path));
                }
            }
            finally
            {
                try
                {
                    await capture.StopRecordAsync();
                }
                catch (Exception)
                {
                    // It stopped by itself: unplugged.
                }
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>As ears hear it, by steps of loudness: speech fills most of
    /// the bars, a quiet room one or two. Up at once, down a little slower.</summary>
    private void Show(double loudness)
    {
        double decibels = loudness < 1 ? -90 : 20 * Math.Log10(loudness / 32768);
        double level = Math.Clamp((decibels + 58) / 44, 0, 1);
        _level = _wanted ? Math.Max(level, _level * 0.72) : 0;
        int lit = (int)Math.Round(_level * Bars);
        for (int index = 0; index < Bars; index++)
        {
            _bars[index].Opacity = index < lit ? 1 : Rest;
        }
    }
}
