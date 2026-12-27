using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A day still to come, picked from a month that opens under it. (Windows' own
/// box for this keeps to the colours of the theme WinZap started in, and to
/// Windows' accent; the calendar a chat goes back in, <see cref="DayCalendar"/>,
/// has the days already gone.)
/// </summary>
internal sealed class DayPick
{
    private const double Circle = 36;
    private const int Cells = 42;

    private readonly string _name;
    private readonly TextBlock _words, _title;
    private readonly Flyout _open;
    private readonly Button _back;
    private readonly Grid _days;
    private readonly List<(Button View, Border Ground, Border Ring, TextBlock Number)> _cells = new();
    private DateTime _month;

    public Button View { get; }

    public DateTime Day { get; private set; }

    /// <summary>The first day that can be picked; earlier ones are faint.</summary>
    public DateTime Earliest { get; set; } = DateTime.Today;

    /// <summary>How the day is called, when not simply by its date.</summary>
    public Func<DateTime, string> Says { get; init; } = Said;

    /// <summary>Another was picked.</summary>
    public Action<DateTime>? Picked { get; init; }

    /// <param name="name">What day it is, for a screen reader.</param>
    public DayPick(string name, DateTime day)
    {
        _name = name;
        Day = day.Date;
        _words = InfoPieces.Words("", 14);
        FrameworkElement sign = FluentIcons.Make(FluentIcons.Calendar, 17, Theme.Brush("TextFillColorSecondaryBrush"));
        FrameworkElement more = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 12, Theme.Brush("TextFillColorSecondaryBrush"));
        Grid inside = InfoPieces.Columns(9, (sign, false), (_words, true), (more, false));
        inside.Padding = new Thickness(11, 0, 11, 0);
        View = new Button
        {
            Height = 36,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = inside,
        };
        Cursors.Hand(View);

        _title = InfoPieces.Words("", 14.5, strong: true);
        _back = Step(FluentIcons.Small.ChevronLeft, Strings.T("Previous"), -1);
        Grid head = InfoPieces.TwoEnds(8, _title, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _back, Step(FluentIcons.Small.ChevronRight, Strings.T("Next"), +1) },
        });
        head.Height = 36;
        head.Padding = new Thickness(8, 0, 0, 0);
        DateTimeFormatInfo words = CultureInfo.CurrentCulture.DateTimeFormat;
        var names = new Grid { Height = 26 };
        // The arrow keys go about in it, and Tab past it.
        _days = new Grid { RowSpacing = 2, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled, TabFocusNavigation = KeyboardNavigationMode.Once };
        for (int column = 0; column < 7; column++)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock short_ = InfoPieces.Words(words.ShortestDayNames[((int)words.FirstDayOfWeek + column) % 7], 11.5, second: true);
            short_.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(short_, column);
            names.Children.Add(short_);
        }
        for (int at = 0; at < Cells; at++)
        {
            if (at % 7 == 0)
            {
                _days.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            Cell(at);
        }
        _open = new Flyout
        {
            Content = new StackPanel { Width = 276, Children = { head, names, _days } },
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = MainWindow.PanelSurface(8, 12),
        };
        _open.Opened += (_, _) => _cells[At(Day)].View.Focus(FocusState.Programmatic);
        View.Click += (_, _) =>
        {
            _month = new DateTime(Day.Year, Day.Month, 1);
            Fill();
            _open.ShowAt(View);
        };
    }

    /// <summary>"Today", "Tomorrow", else "28 December Monday", with the year
    /// when it is another.</summary>
    public static string Said(DateTime day) =>
        day == DateTime.Today ? Strings.T("Today")
        : day == DateTime.Today.AddDays(1) ? Strings.T("Tomorrow")
        : day.ToString(day.Year == DateTime.Today.Year ? "d MMMM dddd" : "d MMMM yyyy dddd");

    public void Show(DateTime day)
    {
        Day = day.Date;
        _words.Text = Says(Day);
        AutomationProperties.SetName(View, $"{_name}: {Day.ToString(Strings.Dates("d MMMM yyyy dddd"))}");
    }

    private Button Step(string icon, string name, int way)
    {
        Button button = InfoPieces.Quiet(FluentIcons.MakeSmall(icon, 15, Theme.Brush("TextFillColorPrimaryBrush")), 28, name, () =>
        {
            _month = _month.AddMonths(way);
            Fill();
            Motion.Turn(_days, way);
        });
        button.Width = 32;
        return button;
    }

    /// <summary>Which cell the month begins with: some of the one before are seen.</summary>
    private DateTime From => _month.AddDays(-(((int)_month.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7));

    private int At(DateTime day) => Math.Clamp((day - From).Days, 0, Cells - 1);

    private void Cell(int at)
    {
        var ground = new Border { CornerRadius = new CornerRadius(Circle / 2), Background = Theme.Brush("AccentFillColorDefaultBrush"), Opacity = 0 };
        var ring = new Border
        {
            CornerRadius = new CornerRadius(Circle / 2),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
        };
        TextBlock number = InfoPieces.Words("", 13.5);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        Button view = InfoPieces.Quiet(new Grid { Width = Circle, Height = Circle, Children = { ground, ring, number } }, Circle, null, () =>
        {
            DateTime day = From.AddDays(at);
            _open.Hide();
            if (day != Day)
            {
                Show(day);
                Picked?.Invoke(day);
            }
        });
        view.Width = Circle;
        view.CornerRadius = new CornerRadius(Circle / 2);
        view.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(view, at % 7);
        Grid.SetRow(view, at / 7);
        _days.Children.Add(view);
        _cells.Add((view, ground, ring, number));
    }

    private void Fill()
    {
        _title.Text = _month.ToString(Strings.Dates("MMMM yyyy"));
        _back.IsEnabled = _month > Earliest;
        _back.Opacity = _back.IsEnabled ? 1 : 0.35;
        DateTime day = From;
        foreach ((Button view, Border ground, Border ring, TextBlock number) in _cells)
        {
            bool can = day >= Earliest.Date, chosen = day == Day;
            number.Text = day.Day.ToString(CultureInfo.CurrentCulture);
            number.FontWeight = chosen ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            number.Foreground = Theme.Brush(chosen ? "TextOnAccentFillColorPrimaryBrush"
                : !can ? "TextFillColorDisabledBrush"
                : day.Month == _month.Month ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            ground.Opacity = chosen ? 1 : 0;
            ring.Opacity = day == DateTime.Today && !chosen ? 1 : 0;
            view.IsEnabled = can;
            AutomationProperties.SetName(view, day.ToString(Strings.Dates("d MMMM yyyy dddd")));
            day = day.AddDays(1);
        }
    }
}
