using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// When to be reminded, or when a message is to go: the usual times, each
/// taken with one press, and under them a day and a time of one's own, which
/// come out when they are asked for.
/// </summary>
internal sealed class WhenPick
{
    private const double RowHigh = 42;

    /// <summary>How long a time that was taken is seen ticked before its
    /// window goes.</summary>
    private const int TickedMs = 280;

    private readonly Action<DateTimeOffset> _taken;
    private readonly Action _changed;
    private readonly StackPanel _rows = new() { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
    private readonly List<(TextBlock Hour, Func<DateTimeOffset> At)> _usual = new();
    private readonly List<Button> _buttons = new();
    private readonly DayPick _day;
    private readonly HourPick _hour;
    private readonly Fold _own;
    private readonly RotateTransform _turn = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _done, _risen;

    public Border View { get; }

    /// <summary>What the keyboard is on first.</summary>
    public Control First => _buttons[0];

    /// <summary>A day and a time of one's own are being picked.</summary>
    public bool Own => _own.IsOpen;

    /// <summary>The day and the time picked there.</summary>
    public DateTime At => _day.Day.AddMinutes(_hour.Minutes);

    public bool Passed => At <= DateTime.Now;

    /// <param name="from">What one's own is at to begin with.</param>
    /// <param name="taken">One of the usual times was.</param>
    /// <param name="changed">Told when one's own is asked for, or is another.</param>
    public WhenPick(DateTime from, Action<DateTimeOffset> taken, Action changed)
    {
        _taken = taken;
        _changed = changed;
        Usual(FluentIcons.Clock, Strings.T("In 15 minutes"), () => DateTimeOffset.Now.AddMinutes(15));
        Usual(FluentIcons.Clock, Strings.T("In 1 hour"), () => DateTimeOffset.Now.AddHours(1));
        Usual(FluentIcons.Clock, Strings.T("In 3 hours"), () => DateTimeOffset.Now.AddHours(3));
        Usual(FluentIcons.Sunrise, Strings.T("Tomorrow morning"), () =>
        {
            DateTime morning = DateTime.Today.AddDays(1).AddHours(9);
            return new DateTimeOffset(morning, TimeZoneInfo.Local.GetUtcOffset(morning));
        });
        FrameworkElement chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 13, Theme.Brush("TextFillColorSecondaryBrush"));
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        chevron.RenderTransform = _turn;
        Line(FluentIcons.Calendar, Strings.T("Pick a day and time"), chevron, Turn);

        _day = new DayPick(Strings.T("Day"), from) { Picked = _ => _changed() };
        _day.Show(from);
        _hour = new HourPick(Strings.T("Time"), (int)from.TimeOfDay.TotalMinutes) { Picked = _ => _changed(), Typed = _ => _changed() };
        Grid own = InfoPieces.TwoEnds(8, _day.View, _hour.View);
        own.Margin = new Thickness(8, 4, 8, 8);
        _own = new Fold(own);
        View = InfoPieces.Card(new Thickness(4), _rows, _own.Room);
        ShowHours();

        // The hours beside them are those of now, however long it is open.
        _clock.Tick += (_, _) =>
        {
            ShowHours();
            _changed();
        };
        View.Loaded += (_, _) =>
        {
            _clock.Start();
            if (!_risen)
            {
                _risen = true;
                for (int at = 0; at < _buttons.Count; at++)
                {
                    Motion.Rise(_buttons[at], at);
                }
            }
        };
        View.Unloaded += (_, _) => _clock.Stop();
    }

    /// <summary>Whether a time can be taken: not for a message that has no
    /// words yet.</summary>
    /// <param name="still">As it stands from the start, not a change to see.</param>
    public void Allow(bool on, bool still = false)
    {
        double seen = on ? 1 : 0.45;
        if (_buttons[0].IsEnabled == on && _rows.Opacity == seen)
        {
            return;
        }
        foreach (Button button in _buttons)
        {
            button.IsEnabled = on;
        }
        if (still || !Motion.Enabled)
        {
            _rows.Opacity = seen;
            return;
        }
        Motion.Fade(_rows, seen, Motion.Fast, Motion.EasyEase);
    }

    private void ShowHours()
    {
        foreach ((TextBlock hour, Func<DateTimeOffset> at) in _usual)
        {
            string now = at().LocalDateTime.ToString("t");
            if (hour.Text != now)
            {
                hour.Text = now;
            }
        }
    }

    private void Usual(string icon, string name, Func<DateTimeOffset> at)
    {
        TextBlock hour = InfoPieces.Words("", 13.5, second: true);
        hour.HorizontalAlignment = HorizontalAlignment.Right;
        FrameworkElement tick = FluentIcons.MakeSmall(FluentIcons.Small.Tick, 16, Theme.Brush("AccentTextFillColorPrimaryBrush"));
        tick.HorizontalAlignment = HorizontalAlignment.Right;
        tick.Visibility = Visibility.Collapsed;
        Border lit = null!;
        lit = Line(icon, name, new Grid { Children = { hour, tick } }, () => _ = TakeAsync(at(), hour, tick, lit));
        _usual.Add((hour, at));
    }

    /// <summary>A row of them.</summary>
    /// <returns>What is behind it, to light it with.</returns>
    private Border Line(string icon, string name, FrameworkElement end, Action click)
    {
        Grid inside = InfoPieces.Columns(13, (FluentIcons.Make(icon, 18, Theme.Brush("TextFillColorSecondaryBrush")), false),
            (InfoPieces.Words(name, 14), true), (end, false));
        inside.Padding = new Thickness(12, 0, 13, 0);
        var lit = new Border { Background = AccentTint.Found, CornerRadius = new CornerRadius(6), Opacity = 0, IsHitTestVisible = false };
        Button button = InfoPieces.Row(new Grid { Children = { lit, inside } }, RowHigh, click);
        button.CornerRadius = new CornerRadius(6);
        AutomationProperties.SetName(button, name);
        _buttons.Add(button);
        _rows.Children.Add(button);
        return lit;
    }

    private async Task TakeAsync(DateTimeOffset at, TextBlock hour, FrameworkElement tick, Border lit)
    {
        if (_done || !_buttons[0].IsEnabled)
        {
            return;
        }
        _done = true;
        if (Motion.Enabled)
        {
            hour.Opacity = 0;
            lit.Opacity = 1;
            tick.Visibility = Visibility.Visible;
            Motion.Draw(tick, 16);
            await Task.Delay(TickedMs);
            // Closed meanwhile, or disallowed while waiting (e.g. text cleared):
            if (!View.IsLoaded || !_buttons[0].IsEnabled)
            {
                _done = false;
                hour.Opacity = 1;
                lit.Opacity = 0;
                tick.Visibility = Visibility.Collapsed;
                return;
            }
        }
        _taken(at);
    }

    private void Turn()
    {
        if (_own.IsOpen)
        {
            _own.Close();
        }
        else
        {
            _own.Open();
            _ = SeenAsync();
        }
        Motion.Turn(_turn, _own.IsOpen ? 180 : 0);
        _changed();
    }

    /// <summary>In a low window it comes out under the edge: it is scrolled to.</summary>
    private async Task SeenAsync()
    {
        await Task.Delay(Motion.Normal + 50);
        if (View.IsLoaded && _own.IsOpen)
        {
            _day.View.StartBringIntoView();
        }
    }
}
