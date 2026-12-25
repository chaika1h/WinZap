using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A business's card in its info: that it is one, what it says of itself,
/// when it is open, and its websites, email and address, as WhatsApp's
/// contact info shows them.
/// </summary>
public sealed partial class MainWindow
{
    private Border BusinessCard(JsonElement business, bool verified)
    {
        TextBlock kind = InfoPieces.Words(Strings.T(verified ? "This is an official business account." : "This is a business account."), 14);
        kind.TextWrapping = TextWrapping.Wrap;
        Grid head = InfoPieces.Columns(12, (verified ? VerifiedBadge(18) : FluentIcons.Make(FluentIcons.Shop, 18), false), (kind, true));
        head.MinHeight = 42;
        Border card = InfoPieces.Card(new Thickness(4), head);
        var rows = (StackPanel)card.Child;
        if (Text(business, "description") is { Length: > 0 } description)
        {
            rows.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 13.5,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Margin = new Thickness(10, 2, 10, 8),
            });
        }
        if (business.TryGetProperty("hours", out JsonElement hours) && hours.ValueKind == JsonValueKind.Object)
        {
            AddBusinessHours(rows, hours);
        }
        if (business.TryGetProperty("websites", out JsonElement websites) && websites.ValueKind == JsonValueKind.Array)
        {
            foreach (string site in websites.EnumerateArray().Select(site => site.GetString() ?? "").Where(site => site.Length > 0))
            {
                rows.Children.Add(BusinessRow(FluentIcons.Globe, site, null, () =>
                {
                    string address = site.Contains("://", StringComparison.Ordinal) ? site : "https://" + site;
                    if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
                    {
                        ExternalLinks.Open(uri);
                    }
                }));
            }
        }
        foreach ((string key, string icon) in new[] { ("email", FluentIcons.Mail), ("address", FluentIcons.Location) })
        {
            if (Text(business, key) is { Length: > 0 } value)
            {
                rows.Children.Add(BusinessRow(icon, value, Strings.T("Copy"), () =>
                {
                    CopyText(value);
                    Toast(Strings.T("Text copied"));
                }));
            }
        }
        return card;
    }

    /// <summary>One way to reach a business: as tall as its words need.</summary>
    /// <param name="copy">Pressed, it is copied: says so, and shows it.
    /// Without, it is a link.</param>
    private static Button BusinessRow(string icon, string text, string? copy, Action click)
    {
        TextBlock words = InfoPieces.Words(text, 14);
        words.TextWrapping = TextWrapping.Wrap;
        if (copy is null)
        {
            words.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
        }
        FrameworkElement mark = FluentIcons.Make(icon, 18);
        Grid cells = copy is null
            ? InfoPieces.Columns(12, (mark, false), (words, true))
            : InfoPieces.Columns(12, (mark, false), (words, true),
                (FluentIcons.MakeSmall(FluentIcons.Small.Copy, 14, Res<Brush>("TextFillColorSecondaryBrush")), false));
        cells.Padding = new Thickness(10, 9, 10, 9);
        Button row = InfoPieces.Row(cells, double.NaN, click);
        row.MinHeight = 42;
        if (copy is not null)
        {
            ToolTipService.SetToolTip(row, copy);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, text);
        return row;
    }

    private sealed record HourRule(string Day, string Mode, int? Open, int? Close);

    private static readonly (string Key, DayOfWeek Dow, string Label)[] BusinessWeekDays =
    [
        ("mon", DayOfWeek.Monday, "Monday"),
        ("tue", DayOfWeek.Tuesday, "Tuesday"),
        ("wed", DayOfWeek.Wednesday, "Wednesday"),
        ("thu", DayOfWeek.Thursday, "Thursday"),
        ("fri", DayOfWeek.Friday, "Friday"),
        ("sat", DayOfWeek.Saturday, "Saturday"),
        ("sun", DayOfWeek.Sunday, "Sunday"),
    ];

    private static string FormatHourMinute(int minutes)
    {
        int clamped = Math.Clamp(minutes, 0, 1440);
        int h = (clamped / 60) % 24;
        int m = clamped % 60;
        return $"{h:00}:{m:00}";
    }

    private static string DescribeDayHours(List<HourRule> rules)
    {
        if (rules.Count == 0)
        {
            return Strings.T("Closed");
        }
        if (rules.Any(r => r.Mode == "open_24h"))
        {
            return Strings.T("Open 24 hours");
        }
        if (rules.Any(r => r.Mode == "appointment_only"))
        {
            return Strings.T("By appointment only");
        }
        var ranges = rules
            .Where(r => r.Mode == "specific_hours" && r.Open.HasValue && r.Close.HasValue)
            .OrderBy(r => r.Open!.Value)
            .Select(r => $"{FormatHourMinute(r.Open!.Value)} – {FormatHourMinute(r.Close!.Value)}")
            .ToList();
        return ranges.Count > 0 ? string.Join(", ", ranges) : Strings.T("Closed");
    }

    /// <summary>Whether it is open now and until when today; pressed, the
    /// whole week's.</summary>
    private static void AddBusinessHours(StackPanel rows, JsonElement hours)
    {
        if (!hours.TryGetProperty("entries", out JsonElement rawEntries) || rawEntries.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        var rules = new List<HourRule>();
        foreach (JsonElement item in rawEntries.EnumerateArray())
        {
            string day = Text(item, "day");
            string mode = Text(item, "mode");
            if (day.Length == 0 || mode.Length == 0)
            {
                continue;
            }
            int? open = item.TryGetProperty("open", out JsonElement o) && o.TryGetInt32(out int ov) ? ov : null;
            int? close = item.TryGetProperty("close", out JsonElement c) && c.TryGetInt32(out int cv) ? cv : null;
            rules.Add(new HourRule(day, mode, open, close));
        }
        if (rules.Count == 0)
        {
            return;
        }

        TimeZoneInfo tz = TimeZoneInfo.Local;
        string tzName = Text(hours, "timezone");
        if (tzName.Length > 0)
        {
            try
            {
                tz = TimeZoneInfo.FindSystemTimeZoneById(tzName);
            }
            catch (Exception)
            {
                // Unknown timezone identifier: fall back to the user's local time.
            }
        }
        DateTime nowBiz = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
        int nowMinutes = nowBiz.Hour * 60 + nowBiz.Minute;
        string todayKey = BusinessWeekDays.First(d => d.Dow == nowBiz.DayOfWeek).Key;
        var todayRules = rules.Where(r => r.Day == todayKey).ToList();

        // A day's hours can go on past midnight (20:00 to 02:00, or all day,
        // 00:00 to 00:00): then their end is the next day's.
        string yesterdayKey = BusinessWeekDays.First(d => d.Dow == nowBiz.AddDays(-1).DayOfWeek).Key;
        bool isOpenNow = rules.Any(r => r is { Mode: "specific_hours", Open: int from, Close: int to }
            && (r.Day == todayKey ? nowMinutes >= from && (to <= from || nowMinutes < to)
                : r.Day == yesterdayKey && to <= from && nowMinutes < to));
        string statusText;
        string todaySummary = "";
        if (todayRules.Any(r => r.Mode == "open_24h"))
        {
            isOpenNow = true;
            statusText = Strings.T("Open 24 hours");
        }
        else if (!isOpenNow && todayRules.Any(r => r.Mode == "appointment_only"))
        {
            statusText = Strings.T("By appointment only");
        }
        else
        {
            var specific = todayRules
                .Where(r => r.Mode == "specific_hours" && r.Open.HasValue && r.Close.HasValue)
                .OrderBy(r => r.Open!.Value)
                .ToList();
            statusText = Strings.T(isOpenNow ? "Open now" : "Closed now");
            if (specific.Count > 0)
            {
                todaySummary = string.Join(", ", specific.Select(r => $"{FormatHourMinute(r.Open!.Value)} – {FormatHourMinute(r.Close!.Value)}"));
            }
        }

        var now = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap };
        now.Inlines.Add(new Run
        {
            Text = statusText,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res<Brush>(isOpenNow ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
        });
        if (todaySummary.Length > 0)
        {
            now.Inlines.Add(new Run { Text = " · " + todaySummary, Foreground = Res<Brush>("TextFillColorSecondaryBrush") });
        }
        // Under the words, not under the clock.
        var week = new StackPanel { Spacing = 5, Margin = new Thickness(40, 2, 12, 8), Visibility = Visibility.Collapsed };
        foreach ((string key, DayOfWeek _, string label) in BusinessWeekDays)
        {
            bool isToday = key == todayKey;
            TextBlock time = InfoPieces.Words(DescribeDayHours(rules.Where(r => r.Day == key).ToList()), 13, second: !isToday, strong: isToday);
            // Hours in two parts can take more than one line.
            time.TextWrapping = TextWrapping.Wrap;
            time.TextAlignment = TextAlignment.Right;
            time.MaxWidth = 190;
            TextBlock name = InfoPieces.Words(Strings.T(label), 13, second: !isToday, strong: isToday);
            name.VerticalAlignment = VerticalAlignment.Top;
            week.Children.Add(InfoPieces.TwoEnds(12, name, time));
        }
        FrameworkElement chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14, Res<Brush>("TextFillColorSecondaryBrush"));
        var turn = new RotateTransform();
        chevron.RenderTransform = turn;
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        Grid cells = InfoPieces.Columns(12, (FluentIcons.Make(FluentIcons.Clock, 18), false), (now, true), (chevron, false));
        cells.Padding = new Thickness(10, 9, 10, 9);
        Button row = InfoPieces.Row(cells, double.NaN, () =>
        {
            bool open = week.Visibility == Visibility.Collapsed;
            Motion.Reflow(week, () => week.Visibility = open ? Visibility.Visible : Visibility.Collapsed, open ? () => new[] { week } : null);
            Motion.Turn(turn, open ? 180 : 0);
        });
        row.MinHeight = 42;
        ToolTipService.SetToolTip(row, Strings.T("Business hours"));
        rows.Children.Add(row);
        rows.Children.Add(week);
    }
}
