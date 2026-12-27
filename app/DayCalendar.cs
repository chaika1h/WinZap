using System.Globalization;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The calendar a chat goes to a day by: in its search, and under a day's
/// label in the chat. Days with messages have the accent behind them, the
/// more the more was said, and the others can't be clicked; it goes no
/// further back than the chat, and no further on than today. The month's
/// name opens the year. As high in every month, so nothing under it moves.
/// </summary>
internal sealed class DayCalendar
{
    private const double Circle = 36, DaysHigh = 240, NamesHigh = 26;
    /// <summary>Many messages for a day, in a month with no day of more.</summary>
    private const double Many = 12;

    private readonly Action<long[]> _ask;
    private readonly Action<DateTime> _pick;
    private readonly TextBlock _title, _tip;
    private readonly FrameworkElement _open;
    private readonly Button _back, _next;
    private readonly Grid _days, _months;
    private readonly FrameworkElement _daysPart, _legend;
    private readonly List<Day> _cells = new();
    private readonly List<(Button View, Border Ground, TextBlock Name)> _monthCells = new();
    private readonly Dictionary<DateTime, int[]> _counts = new();
    private DateTime _month = MonthOf(DateTime.Today);
    /// <summary>The month the chat begins in, once that is known.</summary>
    private DateTime? _first;
    private bool _year;

    public StackPanel View { get; }

    /// <param name="ask">How many messages there are between each two of
    /// these times is wanted: <see cref="Arrived"/>.</param>
    /// <param name="pick">A day was clicked.</param>
    public DayCalendar(Action<long[]> ask, Action<DateTime> pick)
    {
        _ask = ask;
        _pick = pick;
        _title = InfoPieces.Words("", 14.5, strong: true);
        _open = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 13, Theme.Brush("TextFillColorSecondaryBrush"));
        _open.CenterPoint = new Vector3(6.5f, 6.5f, 0);
        if (Motion.Enabled)
        {
            _open.RotationTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        }
        Button title = InfoPieces.Quiet(
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _title, _open } },
            30, Strings.T("Pick a month"), () => Year(!_year));
        title.Padding = new Thickness(8, 0, 8, 0);
        title.Margin = new Thickness(-8, 0, 0, 0);
        title.HorizontalAlignment = HorizontalAlignment.Left;
        _back = Step(FluentIcons.Small.ChevronLeft, Strings.T("Previous"), -1);
        _next = Step(FluentIcons.Small.ChevronRight, Strings.T("Next"), +1);
        Grid head = InfoPieces.TwoEnds(8, title, new StackPanel { Orientation = Orientation.Horizontal, Children = { _back, _next } });
        head.Height = 36;

        DateTimeFormatInfo words = CultureInfo.CurrentCulture.DateTimeFormat;
        var names = new Grid { Height = NamesHigh };
        _days = new Grid { Height = DaysHigh };
        for (int column = 0; column < 7; column++)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock name = InfoPieces.Words(words.ShortestDayNames[((int)words.FirstDayOfWeek + column) % 7], 11.5, second: true);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(name, column);
            names.Children.Add(name);
        }
        for (int at = 0; at < 31; at++)
        {
            var cell = new Day(at + 1, Pointed, day => _pick(day));
            _cells.Add(cell);
            _days.Children.Add(cell.View);
        }
        _daysPart = new StackPanel { Children = { names, _days } };

        _months = new Grid { ColumnSpacing = 6, RowSpacing = 6, Padding = new Thickness(0, 10, 0, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        for (int at = 0; at < 12; at++)
        {
            if (at < 4)
            {
                _months.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            if (at % 4 == 0)
            {
                _months.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            _months.Children.Add(Month(at));
        }

        _tip = InfoPieces.Words("", 12, second: true);
        _tip.Visibility = Visibility.Collapsed;
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { InfoPieces.Words(Strings.T("Few"), 12, second: true) } };
        for (int level = 1; level <= AccentTint.HeatLevels; level++)
        {
            legend.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(5.5), Background = AccentTint.Heat(level), VerticalAlignment = VerticalAlignment.Center });
        }
        legend.Children.Add(InfoPieces.Words(Strings.T("Many messages"), 12, second: true));
        _legend = legend;

        View = new StackPanel
        {
            Children =
            {
                head,
                new Grid { Height = NamesHigh + DaysHigh, Children = { _daysPart, _months } },
                new Grid { Height = 28, Children = { _legend, _tip } },
            },
        };
    }

    /// <summary>Another chat, or the same again: nothing is known of it.</summary>
    /// <param name="day">Its month is shown.</param>
    public void Start(DateTime day)
    {
        _counts.Clear();
        _first = null;
        Year(false);
        Go(MonthOf(day), way: 0);
    }

    /// <summary>What was asked for: the days from <paramref name="from"/>, and
    /// when the chat begins (0 with no message in it).</summary>
    public void Arrived(long from, int[] counts, long first)
    {
        DateTime month = MonthOf(LocalDay(from));
        _counts[month] = counts;
        _first = first > 0 ? MonthOf(LocalDay(first)) : null;
        Fill();
    }

    /// <summary>When a day starts by the computer's clock.</summary>
    public static long StartOf(DateTime day) => new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day)).ToUnixTimeSeconds();

    public static DateTime LocalDay(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.Date;

    private static DateTime MonthOf(DateTime day) => new(day.Year, day.Month, 1);

    // --- going about ----------------------------------------------------------------

    private Button Step(string icon, string name, int way)
    {
        Button button = InfoPieces.Quiet(FluentIcons.MakeSmall(icon, 15, Theme.Brush("TextFillColorPrimaryBrush")), 28, name, () =>
        {
            if (_year)
            {
                _month = Held(_month.AddYears(way));
                Fill();
                Motion.Turn(_months, way);
            }
            else
            {
                Go(_month.AddMonths(way), way);
            }
        });
        button.Width = 32;
        return button;
    }

    private void Go(DateTime month, int way)
    {
        _month = month;
        int days = DateTime.DaysInMonth(month.Year, month.Month);
        _ask(Enumerable.Range(0, days + 1).Select(day => StartOf(month.AddDays(day))).ToArray());
        Point(null);
        Fill();
        if (way != 0)
        {
            Motion.Turn(_days, way);
        }
    }

    /// <summary>Between the chat's first month and this one.</summary>
    private DateTime Held(DateTime month)
    {
        DateTime now = MonthOf(DateTime.Today), first = _first ?? now;
        return month > now ? now : month < first ? first : month;
    }

    private void Year(bool on)
    {
        if (_year == on)
        {
            return;
        }
        _year = on;
        _open.Rotation = on ? 180 : 0;
        _daysPart.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _months.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Fill();
        Motion.FadeIn(on ? _months : _daysPart);
    }

    // --- what is seen ----------------------------------------------------------------

    private void Fill()
    {
        DateTime now = MonthOf(DateTime.Today), first = _first ?? now;
        _title.Text = _month.ToString(Strings.Dates(_year ? "yyyy" : "MMMM yyyy"));
        Can(_back, _year ? _month.Year > first.Year : _month > first);
        Can(_next, _year ? _month.Year < now.Year : _month < now);
        if (_year)
        {
            for (int at = 0; at < 12; at++)
            {
                (Button view, Border ground, TextBlock name) = _monthCells[at];
                var month = new DateTime(_month.Year, at + 1, 1);
                view.IsEnabled = month >= first && month <= now;
                // The one it is on; this one, when that is another, in the
                // accent's own ink.
                bool current = month == _month;
                ground.Background = Theme.Brush(current ? "AccentFillColorDefaultBrush" : "SubtleFillColorSecondaryBrush");
                ground.Opacity = view.IsEnabled ? 1 : 0;
                name.Foreground = Theme.Brush(!view.IsEnabled ? "TextFillColorDisabledBrush"
                    : current ? "TextOnAccentFillColorPrimaryBrush" : month == now ? "AccentTextFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
            }
            return;
        }
        int lead = ((int)_month.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        int days = DateTime.DaysInMonth(_month.Year, _month.Month), weeks = (lead + days + 6) / 7;
        if (_days.RowDefinitions.Count != weeks)
        {
            _days.RowDefinitions.Clear();
            for (int week = 0; week < weeks; week++)
            {
                _days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            }
        }
        int[]? counts = _counts.GetValueOrDefault(_month);
        double most = Math.Max(counts is { Length: > 0 } ? counts.Max() : 0, Many);
        for (int at = 0; at < _cells.Count; at++)
        {
            Day cell = _cells[at];
            cell.View.Visibility = at < days ? Visibility.Visible : Visibility.Collapsed;
            if (at >= days)
            {
                continue;
            }
            Grid.SetColumn(cell.View, (lead + at) % 7);
            Grid.SetRow(cell.View, (lead + at) / 7);
            int count = counts is not null && at < counts.Length ? counts[at] : 0;
            int level = count == 0 ? 0 : Math.Clamp((int)Math.Ceiling(count / most * AccentTint.HeatLevels), 1, AccentTint.HeatLevels);
            cell.Show(_month.AddDays(at), count, level);
        }
    }

    private static void Can(Button button, bool can)
    {
        button.IsEnabled = can;
        button.Opacity = can ? 1 : 0.35;
    }

    private void Pointed(Day cell, bool on) => Point(on ? cell : null);

    /// <summary>How much was said on the day pointed at, in the legend's place.</summary>
    private void Point(Day? cell)
    {
        _tip.Text = cell?.Said ?? "";
        _tip.Visibility = cell is null ? Visibility.Collapsed : Visibility.Visible;
        _legend.Visibility = cell is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private Button Month(int at)
    {
        TextBlock name = InfoPieces.Words(CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(at + 1), 13.5);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var ground = new Border { CornerRadius = new CornerRadius(6) };
        Button view = InfoPieces.Row(new Grid { Children = { ground, name } }, 56, () =>
        {
            DateTime month = new(_month.Year, at + 1, 1);
            Year(false);
            Go(month, way: 0);
        });
        AutomationProperties.SetName(view, name.Text);
        Grid.SetColumn(view, at % 4);
        Grid.SetRow(view, at / 4);
        _monthCells.Add((view, ground, name));
        return view;
    }

    /// <summary>One day: a circle, its number, and a ring under the pointer.</summary>
    private sealed class Day
    {
        private readonly Border _heat, _ring;
        private readonly TextBlock _number;
        private DateTime _day;

        public Button View { get; }

        /// <summary>"18 December Friday · 42 messages".</summary>
        public string Said { get; private set; } = "";

        public Day(int number, Action<Day, bool> pointed, Action<DateTime> click)
        {
            _heat = new Border { CornerRadius = new CornerRadius(Circle / 2) };
            _ring = new Border
            {
                CornerRadius = new CornerRadius(Circle / 2),
                BorderThickness = new Thickness(1.5),
                BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
                Opacity = 0,
            };
            _number = InfoPieces.Words(number.ToString(), 13.5);
            _number.HorizontalAlignment = HorizontalAlignment.Center;
            var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            View = new Button
            {
                Width = Circle,
                Height = Circle,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(Circle / 2),
                Background = clear,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new Grid { Width = Circle, Height = Circle, Children = { _heat, _ring, _number } },
            };
            foreach (string state in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBackgroundDisabled" })
            {
                View.Resources[state] = clear;
            }
            if (Motion.Enabled)
            {
                _heat.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
                _ring.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) };
            }
            Cursors.Hand(View);
            void Over(bool on)
            {
                _ring.Opacity = on ? 1 : 0;
                pointed(this, on);
            }
            View.PointerEntered += (_, _) => Over(true);
            View.PointerExited += (_, _) => Over(false);
            View.PointerCanceled += (_, _) => Over(false);
            View.GotFocus += (_, _) => pointed(this, true);
            View.LostFocus += (_, _) => pointed(this, false);
            View.Click += (_, _) => click(_day);
        }

        public void Show(DateTime day, int count, int level)
        {
            _day = day;
            bool today = day == DateTime.Today;
            _heat.Opacity = level > 0 ? 1 : 0;
            if (level > 0)
            {
                _heat.Background = today ? Theme.Brush("AccentFillColorDefaultBrush") : AccentTint.Heat(level);
            }
            _number.Foreground = Theme.Brush(level == 0 ? today ? "AccentTextFillColorPrimaryBrush" : "TextFillColorDisabledBrush"
                : today ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
            _number.FontWeight = today ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            View.IsEnabled = count > 0;
            Said = $"{day.ToString(Strings.Dates("d MMMM dddd"))} · " + (count == 1 ? Strings.T("1 message") : Strings.F($"{count} messages"));
            AutomationProperties.SetName(View, Said);
        }
    }
}
