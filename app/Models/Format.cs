namespace WinZap;

internal static class Format
{
    /// <summary>A moment by this computer's clock.</summary>
    public static DateTime Local(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;

    public static string Clock(long seconds) =>
        seconds <= 0 ? "" : Local(seconds).ToString("t");

    /// <summary>The time today, the weekday this week, else the date.</summary>
    public static string ListTime(long seconds)
    {
        if (seconds <= 0)
        {
            return "";
        }
        DateTime when = Local(seconds);
        DateTime today = DateTime.Today;
        if (when.Date == today)
        {
            return when.ToString("t");
        }
        return (today - when.Date).TotalDays < 7 ? when.ToString("ddd") : when.ToString("d");
    }

    /// <summary>The label over a day's first message, as WhatsApp's.</summary>
    public static string DayLabel(long seconds)
    {
        DateTime day = Local(seconds).Date;
        DateTime today = DateTime.Today;
        if (day == today)
        {
            return Strings.T("Today");
        }
        if (day == today.AddDays(-1))
        {
            return Strings.T("Yesterday");
        }
        if ((today - day).TotalDays < 7)
        {
            return day.ToString("dddd");
        }
        return day.ToString("d");
    }

    /// <summary>A month that something happened in: "May 2023", and in
    /// Turkish with the ending the year's last word takes ("Mayıs 2023’te").</summary>
    public static string InMonth(long seconds)
    {
        DateTime when = Local(seconds);
        string month = when.ToString(Strings.Dates("MMMM yyyy"));
        if (Strings.Current != "tr")
        {
            return month;
        }
        string ending = (when.Year % 10) switch
        {
            3 or 4 or 5 => "te",
            6 or 9 => "da",
            0 when when.Year / 10 % 10 is 1 or 3 => "da",
            _ => "de",
        };
        return $"{month}’{ending}";
    }

    /// <summary>"23 Dec", with the year when it isn't this one.</summary>
    public static string ShortDay(long seconds)
    {
        DateTime when = Local(seconds);
        return when.ToString(Strings.Dates(when.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy"));
    }

    /// <summary>Today or yesterday: the time alone says when.</summary>
    public static bool JustNow(long seconds) => Local(seconds).Date >= DateTime.Today.AddDays(-1);

    /// <summary>"1:05" for a call's length.</summary>
    public static string Duration(long seconds) =>
        seconds >= 3600
            ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss")
            : TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");

    /// <summary>A call's length as WhatsApp says it: "45 sec", "12 min",
    /// "1 hr 5 min".</summary>
    public static string CallLength(long seconds) => seconds switch
    {
        <= 0 => "",
        < 60 => Strings.F($"{seconds} sec"),
        < 3600 => Strings.F($"{seconds / 60} min"),
        _ when seconds % 3600 / 60 == 0 => Strings.F($"{seconds / 3600} hr"),
        _ => Strings.F($"{seconds / 3600} hr {seconds % 3600 / 60} min"),
    };

    /// <summary>The day and time, for lists of past things.</summary>
    public static string When(long seconds)
    {
        if (seconds <= 0)
        {
            return "";
        }
        DateTime when = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
        return when.Date == DateTime.Today ? when.ToString("t") : when.ToString("g");
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB",
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => Strings.F($"{bytes} bytes"),
    };

    public static string OneLine(string text) =>
        text.ReplaceLineEndings(" ");
}
