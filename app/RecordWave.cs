using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>
/// The sound of a voice message being recorded: the bars of a sent one
/// (<see cref="Waveform"/>), as many as fit, the newest at the right and the
/// rest of the line dotted until it is spoken through. Drawn against the
/// loudest moment so far, as the message will be once sent.
/// </summary>
internal sealed class RecordWave
{
    /// <summary>The loudness (RMS of 16-bit samples) that fills the line
    /// while nothing louder was said: quiet stays small.</summary>
    private const double Floor = 2500;
    private const int MostBars = 240;
    private const double Waiting = 0.3;

    private readonly StackPanel _row;
    /// <summary>What was heard, oldest first; no more than can be shown.</summary>
    private readonly List<double> _heard = new(MostBars + 1);
    private double _loudest;

    /// <summary>What to put on the page: takes the width it is given.</summary>
    public Grid View { get; }

    public RecordWave(Brush ink)
    {
        _row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Waveform.Gap,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        View = new Grid { Height = Waveform.WaveformHeight, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        View.Children.Add(_row);
        View.SizeChanged += (_, args) =>
        {
            int fit = BarsIn(args.NewSize.Width);
            if (fit == _row.Children.Count)
            {
                return;
            }
            while (_row.Children.Count > fit)
            {
                _row.Children.RemoveAt(_row.Children.Count - 1);
            }
            while (_row.Children.Count < fit)
            {
                Rectangle bar = Waveform.Bar(0);
                bar.Fill = ink;
                _row.Children.Add(bar);
            }
            Draw();
        };
    }

    /// <summary>How many bars fit a width.</summary>
    internal static int BarsIn(double width) =>
        Math.Clamp((int)((width + Waveform.Gap) / (Waveform.BarWidth + Waveform.Gap)), 0, MostBars);

    public void Clear()
    {
        _heard.Clear();
        _loudest = 0;
        View.Opacity = 1;
        Draw();
    }

    /// <summary>What the line shows, to be shown again later.</summary>
    public double[] Heard
    {
        get => _heard.ToArray();
        set
        {
            _heard.Clear();
            _heard.AddRange(value);
            _loudest = value.DefaultIfEmpty().Max();
            Draw();
        }
    }

    /// <summary>Paused, the line steps back.</summary>
    public bool Paused
    {
        set => View.Opacity = value ? 0.5 : 1;
    }

    /// <summary>The loudness (RMS) of the last moment.</summary>
    public void Add(double loudness)
    {
        _heard.Add(loudness);
        if (_heard.Count > MostBars)
        {
            _heard.RemoveAt(0);
        }
        _loudest = Math.Max(_loudest, loudness);
        Draw();
    }

    private void Draw()
    {
        double top = Math.Max(Floor, _loudest);
        int bars = _row.Children.Count;
        for (int index = 0; index < bars; index++)
        {
            var bar = (Rectangle)_row.Children[index];
            int at = _heard.Count - bars + index;
            bar.Height = Waveform.BarHeight(at < 0 ? 0 : _heard[at] / top);
            bar.Opacity = at < 0 ? Waiting : 1;
        }
    }
}
