using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// An event being made: its name beside a leaf of the calendar with its day,
/// when it begins (and ends, if that is said), where, and whether those who
/// come can bring somebody.
/// </summary>
internal sealed class EventMaker
{
    /// <summary>What WhatsApp takes.</summary>
    private const int LongestName = 100, LongestAbout = 2048, LongestPlace = 200;
    private const int Evening = 20 * 60, Day = 24 * 60;

    private readonly Action _changed;
    private readonly TextBox _name, _about, _place;
    private readonly ToggleSwitch _guests;
    private readonly TextBlock _leafMonth, _leafDay, _late, _lasts;
    private readonly DayPick _day, _endDay;
    private readonly HourPick _hour, _endHour;
    private readonly List<(Chip Chip, Func<bool> On)> _quick = new();
    private readonly FrameworkElement _noEnd, _hasEnd;
    private DateTime _start;
    private DateTime? _end;

    public StackPanel View { get; }

    public TextBox First => _name;

    public string Name => _name.Text.Trim();

    public string About => _about.Text.Trim();

    public string Place => _place.Text.Trim();

    public bool Guests => _guests.IsOn;

    public DateTime Start => _start;

    public DateTime? End => _end;

    /// <param name="changed">Told of every change (<see cref="Lacks"/>).</param>
    public EventMaker(Action changed)
    {
        _changed = changed;
        // From the next full hour.
        DateTime now = DateTime.Now;
        _start = now.Date.AddHours(now.Hour + 1);

        _leafMonth = InfoPieces.Words("", 11, strong: true);
        _leafMonth.Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush");
        _leafDay = InfoPieces.Words("", 22, strong: true);
        _leafMonth.HorizontalAlignment = _leafDay.HorizontalAlignment = HorizontalAlignment.Center;
        _leafDay.VerticalAlignment = VerticalAlignment.Center;
        var top = new Border { Height = 19, Background = Theme.Brush("AccentFillColorDefaultBrush"), Child = _leafMonth };
        var number = new Grid { Children = { _leafDay } };
        Grid.SetRow(number, 1);
        var leaf = new Border
        {
            Width = 54,
            Height = 58,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            BorderBrush = PanelSearch.Line,
            Background = PanelSearch.Ground,
            Child = new Grid
            {
                RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } },
                Children = { top, number },
            },
        };
        _name = new TextBox { PlaceholderText = Strings.T("Event name"), MaxLength = LongestName };
        Border name = Plain(_name);
        name.Height = 58;
        name.CornerRadius = new CornerRadius(9);
        _name.FontSize = 17;
        _name.TextChanged += (_, _) => _changed();
        Grid.SetColumn(name, 1);
        var head = new Grid
        {
            ColumnSpacing = 13,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { leaf, name },
        };

        // The day alone, at the hour it is on; this evening has its own.
        var quick = new FlowRow { Margin = new Thickness(0, 14, 0, 9) };
        void Quick(string words, Func<DateTime> to)
        {
            var chip = new Chip(words, () => From(to()));
            quick.Children.Add(chip.View);
            _quick.Add((chip, () => _start == to()));
        }
        DateTime today = DateTime.Today, tomorrow = today.AddDays(1), saturday = today.AddDays(2);
        while (saturday.DayOfWeek != DayOfWeek.Saturday)
        {
            saturday = saturday.AddDays(1);
        }
        if (now < today.AddMinutes(Evening))
        {
            Quick(Strings.T("This evening"), () => today.AddMinutes(Evening));
        }
        Quick(Strings.T("Tomorrow"), () => tomorrow + _start.TimeOfDay);
        Quick(Strings.T("Next Saturday"), () => saturday + _start.TimeOfDay);

        _day = new DayPick(Strings.T("Day"), _start) { Picked = day => From(day + _start.TimeOfDay) };
        _hour = new HourPick(Strings.T("Start time"), 0)
        {
            Picked = minutes => From(_start.Date.AddMinutes(minutes)),
            Typed = minutes => From(_start.Date.AddMinutes(minutes)),
        };
        Grid begins = InfoPieces.TwoEnds(8, _day.View, _hour.View);
        _late = InfoPieces.Words(Strings.T("This time has passed"), 12.5);
        _late.Foreground = InfoPieces.Danger;
        _late.Margin = new Thickness(2, 7, 2, 0);

        // When it ends: not said until it is asked for.
        Button add = InfoPieces.Quiet(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                FluentIcons.Make(FluentIcons.Plus, 16, Theme.Brush("AccentTextFillColorPrimaryBrush")),
                new TextBlock { Text = Strings.T("Add an end time"), FontSize = 13.5, Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center },
            },
        }, 34, null, () =>
        {
            Until(_start.AddHours(2));
            _endHour!.Ask();
        });
        add.Padding = new Thickness(8, 0, 12, 0);
        add.Margin = new Thickness(-4, 0, 0, 0);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(add, Strings.T("Add an end time"));
        _noEnd = add;
        _lasts = InfoPieces.Words("", 12.5, second: true);
        _endDay = new DayPick(Strings.T("End day"), _start)
        {
            Says = day => (day - _start.Date).Days switch
            {
                0 => Strings.T("Same day"),
                1 => Strings.T("Next day"),
                _ => day.ToString(Strings.Dates("d MMM ddd")),
            },
            Picked = day => Until(day + (_end ?? _start).TimeOfDay),
        };
        _endHour = new HourPick(Strings.T("End time"), 0, listWide: 224)
        {
            Offers = Ends,
            Picked = minutes => Until(_start.Date.AddMinutes(minutes)),
            // The next time it is that hour, unless a later day was picked.
            Typed = minutes =>
            {
                DateTime day = (_end ?? _start).Date, at = _start.Date.AddMinutes(minutes);
                Until(day > _start.Date.AddDays(1) ? day.AddMinutes(minutes) : at > _start ? at : at.AddDays(1));
            },
        };
        _endHour.View.Width = 112;
        var words = new StackPanel { Children = { InfoPieces.Words(Strings.T("Ends"), 14), _lasts } };
        _endDay.View.Width = 136;
        Grid ends = InfoPieces.Columns(8, (words, true), (_endDay.View, false), (_endHour.View, false),
            (InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Remove the end time"), () => Until(null), width: 30, height: 32, size: 14, second: true), false));
        ends.Padding = new Thickness(2, 0, 0, 0);
        _hasEnd = ends;
        var end = new Grid { MinHeight = 40, Margin = new Thickness(0, 8, 0, 8), Children = { _noEnd, _hasEnd } };

        _place = new TextBox { PlaceholderText = Strings.T("Where (optional)"), MaxLength = LongestPlace };
        AutomationProperties.SetName(_place, _place.PlaceholderText);
        Border where = PanelSearch.Field(_place, first: FluentIcons.Make(FluentIcons.Location, 17, Theme.Brush("TextFillColorSecondaryBrush")));
        _about = new TextBox { PlaceholderText = Strings.T("Description (optional)"), MaxLength = LongestAbout, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(_about, _about.PlaceholderText);
        FrameworkElement lines = FluentIcons.Make(FluentIcons.Text, 17, Theme.Brush("TextFillColorSecondaryBrush"));
        Border about = PanelSearch.Field(_about, first: lines, empties: false);
        // One line high, and as many as are written, to a point.
        about.Height = double.NaN;
        about.MinHeight = 36;
        _about.MaxHeight = 118;
        lines.VerticalAlignment = VerticalAlignment.Top;
        lines.Margin = new Thickness(10, 9, 10, 0);

        _guests = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        TextBlock bring = InfoPieces.Words(Strings.T("Guests can bring someone"), 14);
        AutomationProperties.SetName(_guests, bring.Text);
        Grid guests = InfoPieces.TwoEnds(16, bring, _guests);
        guests.MinHeight = 40;
        guests.Margin = new Thickness(0, 10, 0, 0);

        View = new StackPanel
        {
            Children = { head, quick, begins, _late, end, new StackPanel { Spacing = 8, Children = { where, about } }, guests },
        };
        Fill(still: true);
    }

    private static Border Plain(TextBox box)
    {
        AutomationProperties.SetName(box, box.PlaceholderText);
        var nothing = new Grid();
        Border field = PanelSearch.Field(box, first: nothing);
        nothing.Margin = new Thickness(13, 0, 0, 0);
        return field;
    }

    /// <summary>What is missing before it can be sent, in a few words.</summary>
    public string Lacks() =>
        Name.Length == 0 ? Strings.T("Give the event a name")
        : _start <= DateTime.Now ? Strings.T("The start time has passed")
        : _end <= _start ? Strings.T("It ends before it starts")
        : "";

    /// <summary>A time by this computer's clock, as WhatsApp keeps it.</summary>
    public static long Seconds(DateTime local) => new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUnixTimeSeconds();

    /// <summary>It begins then; it goes on as long as it did.</summary>
    private void From(DateTime start)
    {
        if (_end is { } end)
        {
            _end = start + (end - _start);
        }
        _start = start;
        Fill();
        _changed();
    }

    private void Until(DateTime? end)
    {
        _end = end;
        Fill();
        _changed();
    }

    /// <summary>The half hours after it begins, each with how long it goes on
    /// then; on a later day, all of that day's.</summary>
    private List<(int Minutes, string Beside)> Ends()
    {
        int begins = (int)_start.TimeOfDay.TotalMinutes, days = ((_end ?? _start).Date - _start.Date).Days;
        IEnumerable<int> times = days > 1
            ? Enumerable.Range(0, 48).Select(half => (days * Day) + (half * 30))
            : Enumerable.Range(1, 48).Select(half => begins + (half * 30));
        return times.Select(minutes =>
        {
            string lasts = Length(TimeSpan.FromMinutes(minutes - begins));
            return (minutes, days <= 1 && minutes >= Day ? $"{lasts}, {Strings.T("Next day").ToLower(CultureInfo.CurrentCulture)}" : lasts);
        }).ToList();
    }

    /// <summary>"2 h 30 min", "3 days 2 h".</summary>
    internal static string Length(TimeSpan time)
    {
        var parts = new List<string>();
        if (time.Days > 0)
        {
            parts.Add(time.Days == 1 ? Strings.T("1 day") : Strings.F($"{time.Days} days"));
        }
        if (time.Hours > 0)
        {
            parts.Add(Strings.F($"{time.Hours} h"));
        }
        if (time.Minutes > 0 && time.Days == 0)
        {
            parts.Add(Strings.F($"{time.Minutes} min"));
        }
        return string.Join(' ', parts);
    }

    private void Fill(bool still = false)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        _leafMonth.Text = culture.DateTimeFormat.GetAbbreviatedMonthName(_start.Month).TrimEnd('.').ToUpper(culture);
        _leafDay.Text = _start.Day.ToString(culture);
        _day.Show(_start);
        _hour.Show((int)_start.TimeOfDay.TotalMinutes);
        _late.Visibility = _start <= DateTime.Now ? Visibility.Visible : Visibility.Collapsed;
        foreach ((Chip chip, Func<bool> on) in _quick)
        {
            chip.Set(on(), still);
        }
        bool ends = _end is not null;
        _noEnd.Visibility = ends ? Visibility.Collapsed : Visibility.Visible;
        _hasEnd.Visibility = ends ? Visibility.Visible : Visibility.Collapsed;
        if (_end is { } end)
        {
            _endDay.Earliest = _start.Date;
            _endDay.Show(end);
            _endHour.Show(((end.Date - _start.Date).Days * Day) + (int)end.TimeOfDay.TotalMinutes);
            _lasts.Text = end > _start ? Length(end - _start) : "";
            _lasts.Visibility = _lasts.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
