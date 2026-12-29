using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The app's words in the chosen language. Text is written in English in
/// the code and looked up here: <see cref="T"/> for plain text, <see cref="F"/>
/// for text with values in it (an interpolated string, looked up by its
/// shape: "{0} selected"). A language is a table from that English to its own
/// words (Strings.Turkish.cs and the others); anything missing stays English. Text WhatsApp's
/// engine wrote into the archive in English (group notices, labels) goes
/// through <see cref="Engine"/>, and the window's own XAML through
/// <see cref="Translate"/>.
/// </summary>
internal static partial class Strings
{
    /// <summary>The choices, the first being Windows' own language.</summary>
    public static readonly (string Code, string Name)[] Languages =
    [
        ("", "System default"),
        ("en", "English"),
        ("id", "Bahasa Indonesia"),
        ("de", "Deutsch"),
        ("es", "Español"),
        ("fr", "Français"),
        ("it", "Italiano"),
        ("nl", "Nederlands"),
        ("pl", "Polski"),
        ("pt", "Português (Brasil)"),
        ("pt-PT", "Português (Portugal)"),
        ("tr", "Türkçe"),
        ("ru", "Русский"),
    ];

    /// <summary>A language's table; null for English, the code's own. Read
    /// when a language is put to use, after every table is made (the tables
    /// live in files of their own, made in no set order).</summary>
    private static Dictionary<string, string>? TableOf(string code) => code switch
    {
        "de" => German,
        "es" => Spanish,
        "fr" => French,
        "id" => Indonesian,
        "it" => Italian,
        "nl" => Dutch,
        "pl" => Polish,
        "pt" => Portuguese,
        "pt-PT" => EuropeanPortuguese,
        "ru" => Russian,
        "tr" => Turkish,
        _ => null,
    };

    /// <summary>What WhatsApp calls kinds of businesses, in a language.</summary>
    private static Dictionary<string, string>? CategoriesOf(string code) => code switch
    {
        "de" => GermanBusinessCategories,
        "es" => SpanishBusinessCategories,
        "fr" => FrenchBusinessCategories,
        "id" => IndonesianBusinessCategories,
        "it" => ItalianBusinessCategories,
        "nl" => DutchBusinessCategories,
        "pl" => PolishBusinessCategories,
        "pt" => PortugueseBusinessCategories,
        "pt-PT" => EuropeanPortugueseBusinessCategories,
        "ru" => RussianBusinessCategories,
        "tr" => TurkishBusinessCategories,
        _ => null,
    };

    /// <summary>Where a language's days, months and numbers are taken from.</summary>
    private static string CultureOf(string code) => code switch
    {
        "de" => "de-DE",
        "es" => "es-ES",
        "fr" => "fr-FR",
        "id" => "id-ID",
        "it" => "it-IT",
        "nl" => "nl-NL",
        "pl" => "pl-PL",
        "pt" => "pt-BR",
        "pt-PT" => "pt-PT",
        "ru" => "ru-RU",
        "tr" => "tr-TR",
        _ => "en-US",
    };

    /// <summary>A date's pattern as it is written here: "d MMMM yyyy" is "5
    /// May 2023", "5. Mai 2023" and "5 de mayo de 2023".</summary>
    public static string Dates(string pattern) => Current switch
    {
        "de" => pattern.Replace("d M", "d. M"),
        "es" or "pt" or "pt-PT" => pattern.Replace("d MMMM", "d 'de' MMMM").Replace("MMMM yyyy", "MMMM 'de' yyyy"),
        _ => pattern,
    };

    /// <summary>A day in full, as it is said here: "Monday, 28 December",
    /// "lundi 28 décembre", "28 Aralık Pazartesi".</summary>
    public static string Day(DateTime day, bool year)
    {
        string date = Dates(year ? "d MMMM yyyy" : "d MMMM");
        return day.ToString(Current switch
        {
            "tr" => $"{date} dddd",
            "fr" or "it" or "nl" => $"dddd {date}",
            _ => $"dddd, {date}",
        });
    }

    /// <summary>A word that begins a line where it stands alone, for within one.</summary>
    public static string Within(string word) => word.Length == 0 ? word : char.ToLower(word[0], CultureInfo.CurrentCulture) + word[1..];

    private static bool Known(string code) => Languages.Any(language => language.Code == code && code.Length > 0);

    /// <summary>The language there is for one of Windows': a country's own
    /// ("pt-PT", "zh-Hant") before the one it is a kind of; "" for none.</summary>
    private static string Nearest(CultureInfo culture)
    {
        while (culture.Name.Length > 0 && !Known(culture.Name))
        {
            culture = culture.Parent;
        }
        return culture.Name;
    }

    /// <summary>Windows' language, as a two-letter code. Read once, as WinZap
    /// starts: with another language chosen, <see cref="Use"/> puts that one
    /// in the place this is read from.</summary>
    public static string SystemLanguage { get; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    /// <summary>How Windows writes dates and times (its regional format,
    /// with what was changed in it), read before a language takes its place.</summary>
    private static readonly DateTimeFormatInfo s_windowsDates = CultureInfo.CurrentCulture.DateTimeFormat;

    /// <summary>The language in use, set once at start.</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>The same without its country, as servers know languages.</summary>
    public static string WithoutCountry => Current.Split('-')[0];

    private static Dictionary<string, string>? _table;

    /// <summary>Puts a language to use ("" for Windows' own). The names of
    /// days and months, and numbers, follow it when it isn't Windows' own;
    /// the clock, short dates and the week's first day stay as Windows has
    /// them.</summary>
    public static void Use(string code)
    {
        string wanted = Known(code) ? code : code.Length > 0 ? "" : Nearest(CultureInfo.CurrentUICulture);
        Current = wanted.Length > 0 ? wanted : "en";
        _table = TableOf(Current);
        if (code.Length > 0 && Nearest(CultureInfo.CurrentUICulture) != Current)
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo(CultureOf(Current)).Clone();
            // Dates of another calendar can't be written by this one's.
            if (s_windowsDates.Calendar is GregorianCalendar)
            {
                DateTimeFormatInfo dates = culture.DateTimeFormat;
                dates.ShortDatePattern = s_windowsDates.ShortDatePattern;
                dates.DateSeparator = s_windowsDates.DateSeparator;
                dates.FirstDayOfWeek = s_windowsDates.FirstDayOfWeek;
                dates.ShortTimePattern = s_windowsDates.ShortTimePattern;
                dates.LongTimePattern = s_windowsDates.LongTimePattern;
                dates.TimeSeparator = s_windowsDates.TimeSeparator;
                dates.AMDesignator = s_windowsDates.AMDesignator;
                dates.PMDesignator = s_windowsDates.PMDesignator;
            }
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
    }

    /// <summary>A language's name in itself ("Türkçe"), or its code.</summary>
    public static string Name(string code)
    {
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(code);
            return culture.TextInfo.ToTitleCase(culture.NativeName);
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    /// <summary>The English <paramref name="text"/> in the language in use.</summary>
    public static string T(string text) =>
        _table is not null && text is not null && _table.TryGetValue(text, out string? words) ? words : text!;

    /// <summary>The same for an English word that is said another way in its
    /// place here ("Video", as one of two ways to call): looked up with
    /// where it stands ("Video|call") first.</summary>
    public static string T(string text, string place) =>
        _table is not null && _table.TryGetValue($"{text}|{place}", out string? words) ? words : T(text);

    /// <summary>A WhatsApp Business category name (returned in English by the
    /// server) in the language in use, matched case-insensitively.</summary>
    public static string BusinessCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || CategoriesOf(Current) is not { } categories)
        {
            return category;
        }
        string trimmed = category.Trim();
        return categories.TryGetValue(trimmed, out string? mapped) ? mapped : T(trimmed);
    }

    /// <summary>Text with values in it, looked up by its shape ("{0} selected")
    /// and filled in again.</summary>
    public static string F(FormattableString text)
    {
        if (!(_table ?? English).TryGetValue(text.Format, out string? shape))
        {
            return text.ToString(CultureInfo.CurrentCulture);
        }
        try
        {
            return Filled(shape, text.GetArguments());
        }
        catch (FormatException)
        {
            return text.ToString(CultureInfo.CurrentCulture);
        }
    }

    // --- what the engine wrote in English --------------------------------------

    /// <summary>The engine's names for us in the language in use: "You",
    /// "@name (You)", and a group's members ending in ", You".</summary>
    public static string Us(string name)
    {
        if (name == "You")
        {
            return T("You");
        }
        if (name.EndsWith(" (You)", StringComparison.Ordinal))
        {
            return F($"{name[..^6]} (You)");
        }
        if (name.EndsWith(", You", StringComparison.Ordinal))
        {
            return name[..^3] + T("You");
        }
        return name;
    }

    /// <summary>A group's notices and the like, as the engine writes them
    /// into the archive, looked for in this order: a number stands for what
    /// changes in one, a name or a number of days.</summary>
    private static readonly string[] Notices =
    [
        "You turned on disappearing messages. New messages will disappear from this chat {0} days after they're sent, except when kept.",
        "You turned on disappearing messages. New messages will disappear from this chat {0} hours after they're sent, except when kept.",
        "You turned on disappearing messages. New messages will disappear from this chat {0} minutes after they're sent, except when kept.",
        "An admin turned on disappearing messages. New messages will disappear from this chat {0} days after they're sent, except when kept.",
        "An admin turned on disappearing messages. New messages will disappear from this chat {0} hours after they're sent, except when kept.",
        "An admin turned on disappearing messages. New messages will disappear from this chat {0} minutes after they're sent, except when kept.",
        "{0} turned on disappearing messages. New messages will disappear from this chat {1} days after they're sent, except when kept.",
        "{0} turned on disappearing messages. New messages will disappear from this chat {1} hours after they're sent, except when kept.",
        "{0} turned on disappearing messages. New messages will disappear from this chat {1} minutes after they're sent, except when kept.",
        "You turned off disappearing messages.",
        "An admin turned off disappearing messages.",
        "{0} turned off disappearing messages.",
        "You created group \"{0}\"",
        "{0} created group \"{1}\"",
        "You changed the group name to \"{0}\"",
        "{0} changed the group name to \"{1}\"",
        "You changed this group's icon",
        "{0} changed this group's icon",
        "You changed the group description",
        "{0} changed the group description",
        "{0} added {1} and You",
        "You added {0}",
        "{0} added You",
        "{0} added {1}",
        "{0} and You joined using this group's invite link",
        "{0} and You joined from the community",
        "{0} and You joined",
        "You joined using this group's invite link",
        "{0} joined using this group's invite link",
        "You joined from the community",
        "{0} joined from the community",
        "You joined",
        "{0} joined",
        "{0} removed {1} and You",
        "You removed {0}",
        "{0} removed You",
        "{0} removed {1}",
        "You left",
        "{0} left",
        "{0} is now an admin",
        "{0} is no longer an admin",
        "You pinned a message",
        "{0} pinned a message",
        "{0} changed their phone number",
        "Your security code with {0} changed. Click to learn more.",
        "Group · {0} members",
    ];

    private static (Regex Heard, string Shape)[]? _notices;

    /// <summary>Texts with something that changes in them, as what finds
    /// them.</summary>
    private static (Regex Heard, string Shape)[] Heard(IEnumerable<string> shapes) =>
        shapes.Where(shape => shape.Contains("{0}", StringComparison.Ordinal))
            .Select(shape => (new Regex("^" + Regex.Escape(shape).Replace("\\{0}", "(.+?)").Replace("\\{1}", "(.+)") + "$",
                RegexOptions.Singleline | RegexOptions.CultureInvariant), shape))
            .ToArray();

    /// <summary>One of those in the language in use, with its names and
    /// reasons as they were; null when it is none.</summary>
    private static string? Retold(string text, (Regex Heard, string Shape)[] among)
    {
        Dictionary<string, string> table = _table ?? English;
        foreach ((Regex heard, string shape) in among)
        {
            if (heard.Match(text) is not { Success: true } match)
            {
                continue;
            }
            // "Ada and Bora joined" takes another verb than "Ada joined" in
            // most languages; and "{0} joined" is of a number elsewhere.
            string? told = null;
            if ((match.Groups[1].Value.Contains(" and ") && table.TryGetValue(shape + "|several", out told))
                || table.TryGetValue(shape + "|notice", out told) || table.TryGetValue(shape, out told))
            {
                return Filled(told, match.Groups.Values.Skip(1).Select(group => (object)group.Value).ToArray());
            }
        }
        return null;
    }

    /// <summary>A message's words in the language in use, by its kind: those
    /// the engine wrote (a group's notice, what a photo or a call is called),
    /// never somebody's own. "i left" is a notice only when it is one.</summary>
    public static string Line(string kind, string text) => kind switch
    {
        "system" => Engine(Phone.InNotice(text)),
        "revoked" or "waiting" or "view_once" => Engine(text),
        "image" or "video" or "gif" or "ptv" or "audio" or "document" or "sticker" => MediaLabel(text),
        "call" or "location" or "contact" or "poll" or "event" or "invite" or "card" or "product" or "order" or "phone" => CardLabel(text),
        _ => text,
    };

    private static readonly HashSet<string> MediaWords = new()
    {
        "Photo", "Video", "GIF", "Video message", "Audio", "Voice message", "Sticker", "Document",
        "\U0001F4F7 Photo", "\U0001F3A5 Video", "\U0001F3A5 Video message", "\U0001F3A4 Voice message", "\U0001F4C4 Document",
    };

    /// <summary>An answered album's: how many photos and videos it has.</summary>
    [GeneratedRegex("^(\U0001F4F7|\U0001F3A5) (?:([0-9]+) photos?)?(?:, )?(?:([0-9]+) videos?)?$")]
    private static partial Regex AlbumLabel();

    /// <summary>Those that can have more after them: a caption, a length.</summary>
    private static readonly string[] MediaLabels =
    [
        "\U0001F3A4 Voice message", "\U0001F3A5 Video message", "\U0001F4F7 Photo", "\U0001F3A5 Video", "\U0001F4C4 Document",
    ];

    /// <summary>What a photo, a voice message... is called, with a caption or
    /// a length after it maybe ("🎤 Voice message (0:07)", "📷 Photo caption");
    /// a caption or a file's name alone as it is.</summary>
    private static string MediaLabel(string text)
    {
        if (_table is null)
        {
            return text;
        }
        if (MediaWords.Contains(text))
        {
            return T(text);
        }
        if (AlbumLabel().Match(text) is { Success: true } album && (album.Groups[2].Success || album.Groups[3].Success))
        {
            var parts = new List<string>();
            if (int.TryParse(album.Groups[2].Value, out int photos))
            {
                parts.Add(photos == 1 ? T("1 photo") : F($"{photos} photos"));
            }
            if (int.TryParse(album.Groups[3].Value, out int videos))
            {
                parts.Add(videos == 1 ? T("1 video") : F($"{videos} videos"));
            }
            return $"{album.Groups[1].Value} {string.Join(", ", parts)}";
        }
        foreach (string label in MediaLabels)
        {
            if (text.StartsWith(label + " ", StringComparison.Ordinal))
            {
                return T(label) + text[label.Length..];
            }
        }
        return text;
    }

    /// <summary>What the engine wrote in English that is nobody's words (a
    /// group's notices, "You deleted this message"), in the language in use.
    /// A message's own goes by its kind (<see cref="Line"/>).</summary>
    public static string Engine(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }
        if (_table is null)
        {
            return Retold(text, _notices ??= Heard(Notices)) ?? text;
        }
        if (_table.TryGetValue(text, out string? words))
        {
            return words;
        }
        return Retold(text, _notices ??= Heard(Notices)) is string notice ? Joined(notice) : CardLabel(text);
    }

    /// <summary>A card the engine wrote (an invite, a call, a poll): each of
    /// its lines that is one of its words, and a label with more after it
    /// ("📞 Voice call (3:05)").</summary>
    private static string CardLabel(string text)
    {
        if (_table is null || text.Length == 0)
        {
            return text;
        }
        if (_table.TryGetValue(text, out string? words))
        {
            return words;
        }
        if (text.Contains('\n') || CardLabels.Any(label => text.StartsWith(label, StringComparison.Ordinal)))
        {
            return string.Join('\n', text.Split('\n').Select(line =>
            {
                // Only the engine's own lines: not a poll's option or a
                // caption that happens to be one of WinZap's words.
                if (CardLines.Contains(line) && _table.TryGetValue(line, out string? whole))
                {
                    return whole;
                }
                string? label = CardLabels.FirstOrDefault(label => line.StartsWith(label, StringComparison.Ordinal));
                return label is not null && _table.TryGetValue(label, out string? said) ? said + line[label.Length..] : line;
            }));
        }
        return text;
    }

    /// <summary>The "and" between people as it is said here; a group's name,
    /// in quotes, keeps its own.</summary>
    private static string Joined(string notice)
    {
        int from = notice.IndexOf('"'), to = notice.LastIndexOf('"');
        string and = T(" and ");
        return from < 0 || to == from
            ? notice.Replace(" and ", and)
            : notice[..from].Replace(" and ", and) + notice[from..to] + notice[to..].Replace(" and ", and);
    }

    /// <summary>The engine's card labels that can have more after them,
    /// longer first so "📞 Missed voice call" isn't taken as another.</summary>
    private static readonly HashSet<string> CardLines =
    [
        "Select one or more", "Canceled", "\U0001F4DE Missed voice call", "\U0001F4F9 Missed video call",
        "\U0001F4DE Voice call", "\U0001F4F9 Video call", "\U0001F4DE Voice chat", "\U0001F4C5 Scheduled call", "\U0001F465 WhatsApp group invite",
        "@ Mentioned you in their status", "\U0001F4DE Asked for your phone number", "\U0001F4CD Location", "\U0001F464 Contacts",
        "\U0001F6CD Product", "\U0001F6CD Catalog", "\U0001F6D2 Order", "\U0001F4B3 Payment request", "\U0001F4B3 Payment",
        "\U0001F4B3 Payment invitation", "\U0001F9FE Invoice", "\U0001F4CB Form sent", "\U0001F9E9 Sticker pack", "\U0001F4E3 Channel invitation",
        "This message can't be shown here",
    ];

    private static readonly string[] CardLabels =
    [
        "\U0001F4DE Missed voice call", "\U0001F4F9 Missed video call", "\U0001F4DE Voice call", "\U0001F4F9 Video call",
        "\U0001F4DE Voice chat", "\U0001F4C5 Scheduled call", "\U0001F465 WhatsApp group invite",
    ];

    // --- the window's own words (XAML) -------------------------------------------

    /// <summary>Puts the words written in XAML (and anything else built
    /// before) into the language in use: text, placeholders, tooltips,
    /// accessible names, menu items, under <paramref name="root"/>.</summary>
    public static void Translate(DependencyObject root) => Translate(root, texts: true);

    /// <summary>A list's row, or a part of one: only the tooltips and the
    /// accessible names. No row's template has words of its own to read, and
    /// what it shows may be somebody's: a message "Cancel" stays one.</summary>
    public static void TranslateRow(DependencyObject row) => Translate(row, texts: false);

    private static void Translate(DependencyObject root, bool texts)
    {
        if (_table is null)
        {
            return;
        }
        var pending = new Stack<DependencyObject>();
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        pending.Push(root);
        while (pending.Count > 0)
        {
            DependencyObject node = pending.Pop();
            if (!seen.Add(node))
            {
                continue;
            }
            TranslateMarks(node);
            if (texts)
            {
                TranslateTexts(node, pending);
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                pending.Push(VisualTreeHelper.GetChild(node, i));
            }
            switch (node)
            {
                case Panel panel:
                    foreach (UIElement child in panel.Children)
                    {
                        pending.Push(child);
                    }
                    break;
                case Border { Child: DependencyObject child }:
                    pending.Push(child);
                    break;
                case ContentControl { Content: DependencyObject content }:
                    pending.Push(content);
                    break;
                case Viewbox { Child: DependencyObject boxed }:
                    pending.Push(boxed);
                    break;
            }
        }
    }

    private static string? Words(object? value) =>
        value is string text && _table!.TryGetValue(text, out string? words) ? words : null;

    private static void TranslateMarks(DependencyObject node)
    {
        if (ToolTipService.GetToolTip(node) is string tip && Words(tip) is string tipWords)
        {
            ToolTipService.SetToolTip(node, tipWords);
        }
        if (Words(AutomationProperties.GetName(node)) is string name)
        {
            AutomationProperties.SetName(node, name);
        }
    }

    private static void TranslateTexts(DependencyObject node, Stack<DependencyObject> pending)
    {
        switch (node)
        {
            case TextBlock text:
                if (text.Inlines.Count <= 1 && Words(text.Text) is string words)
                {
                    text.Text = words;
                }
                else
                {
                    foreach (Run run in text.Inlines.OfType<Run>())
                    {
                        if (Words(run.Text) is string runWords)
                        {
                            run.Text = runWords;
                        }
                    }
                }
                break;
            case TextBox box:
                if (Words(box.PlaceholderText) is string placeholder)
                {
                    box.PlaceholderText = placeholder;
                }
                if (Words(box.Header) is string header)
                {
                    box.Header = header;
                }
                break;
            case ToggleSwitch toggle:
                if (Words(toggle.Header) is string toggleHeader)
                {
                    toggle.Header = toggleHeader;
                }
                break;
            case NavigationViewItem item:
                if (Words(item.Content) is string itemWords)
                {
                    item.Content = itemWords;
                }
                break;
            case ContentControl control:
                if (Words(control.Content) is string content)
                {
                    control.Content = content;
                }
                break;
        }
        if (node is Button { Flyout: MenuFlyout menu })
        {
            TranslateMenu(menu.Items);
        }
        if (node is UIElement { ContextFlyout: MenuFlyout context })
        {
            TranslateMenu(context.Items);
        }
        if (node is Button { Flyout: Flyout { Content: DependencyObject flyout } })
        {
            pending.Push(flyout);
        }
    }

    private static void TranslateMenu(IList<MenuFlyoutItemBase> items)
    {
        foreach (MenuFlyoutItemBase entry in items)
        {
            switch (entry)
            {
                case MenuFlyoutSubItem sub:
                    if (Words(sub.Text) is string subWords)
                    {
                        sub.Text = subWords;
                    }
                    TranslateMenu(sub.Items);
                    break;
                case MenuFlyoutItem item:
                    if (Words(item.Text) is string words)
                    {
                        item.Text = words;
                    }
                    break;
            }
        }
    }
}
