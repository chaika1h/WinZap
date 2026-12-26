using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// An hour of the day: typed as one likes ("1945", "19.45", "9"), or picked
/// from the half hours in the list that opens under it, at the one it is on.
/// </summary>
internal sealed partial class HourPick
{
    private const double RowHigh = 34, ListHigh = 228;
    private const int Half = 30, Day = 24 * 60;

    private readonly TextBox _box;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll;
    private readonly Flyout _open;

    public Border View { get; }

    /// <summary>What is shown, in minutes from midnight; past 24 hours, it is
    /// on the day after.</summary>
    public int Minutes { get; private set; }

    /// <summary>What the list offers, each with a word beside it ("2 h").</summary>
    public Func<IReadOnlyList<(int Minutes, string Beside)>> Offers { get; init; } = () =>
        Enumerable.Range(0, Day / Half).Select(at => (at * Half, "")).ToList();

    /// <summary>One of the list was picked.</summary>
    public Action<int>? Picked { get; init; }

    /// <summary>One was typed: a time of the day, whichever day it is on.</summary>
    public Action<int>? Typed { get; init; }

    /// <param name="name">What time it is, for a screen reader.</param>
    /// <param name="listWide">How wide its list is, with words beside the hours.</param>
    public HourPick(string name, int minutes, double listWide = 128)
    {
        _box = new TextBox { MaxLength = 8 };
        AutomationProperties.SetName(_box, name);
        ToolTipService.SetToolTip(_box, Strings.T("Type it, or pick it from the list"));
        Button more = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 12, Theme.Brush("TextFillColorSecondaryBrush")), 28, Strings.T("Pick a time"), Turn);
        more.Width = 28;
        more.IsTabStop = false;
        View = PanelSearch.Field(_box, more, FluentIcons.Make(FluentIcons.Clock, 17, Theme.Brush("TextFillColorSecondaryBrush")), empties: false);
        View.Width = 128;
        more.Margin = new Thickness(0, 0, 3, 0);

        _scroll = new ScrollViewer { Content = _rows, Width = listWide, Height = ListHigh, Padding = new Thickness(4) };
        _open = new Flyout { Content = _scroll, FlyoutPresenterStyle = MainWindow.PanelSurface(8, 0) };
        Show(minutes);

        _box.GotFocus += (_, _) => _box.SelectAll();
        // The text box keeps a tap to itself.
        _box.AddHandler(UIElement.TappedEvent, new Microsoft.UI.Xaml.Input.TappedEventHandler((_, _) =>
        {
            _box.SelectAll();
            Open();
        }), true);
        _box.TextChanged += (_, _) =>
        {
            if (_open.IsOpen && _box.Text != Clock(Minutes))
            {
                _open.Hide();
            }
        };
        _box.LostFocus += (_, _) => Take();
        _box.PreviewKeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                // Typed, it is taken; the next one is the dialog's.
                case VirtualKey.Enter:
                    args.Handled = Take() || _open.IsOpen;
                    _open.Hide();
                    break;
                case VirtualKey.Escape when _open.IsOpen:
                    _open.Hide();
                    args.Handled = true;
                    break;
                case VirtualKey.Down:
                    Go(+1);
                    args.Handled = true;
                    break;
                case VirtualKey.Up:
                    Go(-1);
                    args.Handled = true;
                    break;
            }
        };
    }

    public void Show(int minutes)
    {
        Minutes = minutes;
        _box.Text = Clock(minutes);
    }

    /// <summary>It is asked for: the typing goes there, and its list opens.</summary>
    public void Ask()
    {
        View.UpdateLayout();
        _box.Focus(FocusState.Programmatic);
        Open();
    }

    private static string Clock(int minutes) => DateTime.Today.AddMinutes(minutes % Day).ToString("t");

    [GeneratedRegex(@"^\s*(\d{1,2})\s*[.:,]?\s*(\d{2})?\s*$")]
    private static partial Regex Digits();

    /// <summary>What was typed as a time of the day, if it is one.</summary>
    public static int? Read(string text)
    {
        if (Digits().Match(text) is { Success: true } match)
        {
            int hour = int.Parse(match.Groups[1].ValueSpan), minute = match.Groups[2].Success ? int.Parse(match.Groups[2].ValueSpan) : 0;
            return hour < 24 && minute < 60 ? (hour * 60) + minute : null;
        }
        // "7 pm", where hours are told so.
        return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out DateTime when)
            ? (int)when.TimeOfDay.TotalMinutes : null;
    }

    /// <summary>What was typed counts now; what is no time goes back to what
    /// it was. False when nothing was typed.</summary>
    private bool Take()
    {
        if (_box.Text == Clock(Minutes))
        {
            return false;
        }
        int? typed = Read(_box.Text);
        Show(typed ?? Minutes);
        if (typed is { } now)
        {
            Typed?.Invoke(now);
        }
        return true;
    }

    /// <summary>To the next of the list, or the one before.</summary>
    private void Go(int way)
    {
        Take();
        IReadOnlyList<(int Minutes, string Beside)> all = Offers();
        int next = way > 0 ? all.ToList().FindIndex(offer => offer.Minutes > Minutes) : all.ToList().FindLastIndex(offer => offer.Minutes < Minutes);
        if (next >= 0)
        {
            Pick(all[next].Minutes);
            if (_open.IsOpen)
            {
                Fill();
            }
        }
    }

    private void Pick(int minutes)
    {
        Show(minutes);
        Picked?.Invoke(minutes);
    }

    private void Turn()
    {
        if (_open.IsOpen)
        {
            _open.Hide();
        }
        else
        {
            Open();
        }
    }

    /// <summary>The list, with the typing left in the box.</summary>
    private void Open()
    {
        Take();
        Fill();
        _open.ShowAt(View, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
    }

    private void Fill()
    {
        _rows.Children.Clear();
        int at = 0, near = 0;
        foreach ((int minutes, string beside) in Offers())
        {
            bool on = minutes == Minutes;
            if (minutes <= Minutes)
            {
                near = at;
            }
            Grid inside = InfoPieces.Columns(10, (InfoPieces.Words(Clock(minutes), 14, strong: on), true), (InfoPieces.Words(beside, 12.5, second: true), false));
            var soft = new Border { CornerRadius = new CornerRadius(5), Background = Theme.Brush("AccentFillColorDefaultBrush"), Opacity = on ? 0.16 : 0 };
            Button row = InfoPieces.Row(new Grid { Children = { soft, inside } }, RowHigh, () =>
            {
                _open.Hide();
                Pick(minutes);
            });
            // The arrow keys in the box go through them.
            row.IsTabStop = false;
            AutomationProperties.SetName(row, beside.Length > 0 ? $"{Clock(minutes)}, {beside}" : Clock(minutes));
            _rows.Children.Add(row);
            at++;
        }
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, Math.Max(0, (near - 2) * RowHigh), null, disableAnimation: true);
        // Not laid out yet, the first time: once it is.
        double to = Math.Max(0, (near - 2) * RowHigh);
        _scroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _scroll.ChangeView(null, to, null, disableAnimation: true));
    }
}
