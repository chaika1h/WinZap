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
/// words (Strings.Turkish.cs); anything missing stays English. Text WhatsApp's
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
        ("tr", "Türkçe"),
    ];

    /// <summary>A language's table; null for English, the code's own. Read
    /// when a language is put to use, after every table is made (the tables
    /// live in files of their own, made in no set order).</summary>
    private static Dictionary<string, string>? TableOf(string code) => code switch
    {
        "tr" => Turkish,
        _ => null,
    };

    private static bool Known(string code) => Languages.Any(language => language.Code == code && code.Length > 0);

    /// <summary>Windows' language, as a two-letter code. Read once, as WinZap
    /// starts: with another language chosen, <see cref="Use"/> puts that one
    /// in the place this is read from.</summary>
    public static string SystemLanguage { get; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    /// <summary>How Windows writes dates and times (its regional format,
    /// with what was changed in it), read before a language takes its place.</summary>
    private static readonly DateTimeFormatInfo s_windowsDates = CultureInfo.CurrentCulture.DateTimeFormat;

    /// <summary>The language in use, set once at start.</summary>
    public static string Current { get; private set; } = "en";

    private static Dictionary<string, string>? _table;

    /// <summary>Puts a language to use ("" for Windows' own). The names of
    /// days and months, and numbers, follow it when it isn't Windows' own;
    /// the clock, short dates and the week's first day stay as Windows has
    /// them.</summary>
    public static void Use(string code)
    {
        string wanted = code.Length > 0 ? code : SystemLanguage;
        Current = Known(wanted) ? wanted : "en";
        _table = TableOf(Current);
        if (code.Length > 0 && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != Current)
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo(Current == "tr" ? "tr-TR" : "en-US").Clone();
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
        if (string.IsNullOrWhiteSpace(category) || Current != "tr")
        {
            return category;
        }
        string trimmed = category.Trim();
        return TurkishBusinessCategories.TryGetValue(trimmed, out string? mapped) ? mapped : T(trimmed);
    }

    /// <summary>Text with values in it, looked up by its shape ("{0} selected")
    /// and filled in again.</summary>
    public static string F(FormattableString text)
    {
        if (_table is null || !_table.TryGetValue(text.Format, out string? shape))
        {
            return text.ToString(CultureInfo.CurrentCulture);
        }
        try
        {
            return string.Format(CultureInfo.CurrentCulture, shape, text.GetArguments());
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

    private static readonly (Regex English, string Turkish)[] TurkishNotices =
    [
        (new(@"^You turned on disappearing messages\. New messages will disappear from this chat (\d+) days after they're sent, except when kept\.$"), "Süreli mesajları etkinleştirdiniz. Tutulmadığı takdirde yeni mesajlar gönderildikten $1 gün sonra bu sohbetten kaybolacak."),
        (new(@"^You turned on disappearing messages\. New messages will disappear from this chat (\d+) hours after they're sent, except when kept\.$"), "Süreli mesajları etkinleştirdiniz. Tutulmadığı takdirde yeni mesajlar gönderildikten $1 saat sonra bu sohbetten kaybolacak."),
        (new(@"^You turned on disappearing messages\. New messages will disappear from this chat (\d+) minutes after they're sent, except when kept\.$"), "Süreli mesajları etkinleştirdiniz. Tutulmadığı takdirde yeni mesajlar gönderildikten $1 dakika sonra bu sohbetten kaybolacak."),
        (new(@"^An admin turned on disappearing messages\. New messages will disappear from this chat (\d+) days after they're sent, except when kept\.$"), "Bir yönetici süreli mesajları etkinleştirdi. Tutulmadığı takdirde yeni mesajlar gönderildikten $1 gün sonra bu sohbetten kaybolacak."),
        (new(@"^An admin turned on disappearing messages\. New messages will disappear from this chat (\d+) hours after they're sent, except when kept\.$"), "Bir yönetici süreli mesajları etkinleştirdi. Tutulmadığı takdirde yeni mesajlar gönderildikten $1 saat sonra bu sohbetten kaybolacak."),
        (new(@"^An admin turned on disappearing messages\. New messages will disappear from this chat (\d+) minutes after they're sent, except when kept\.$"), "Bir yönetici süreli mesajları etkinleştirdi. Tutulmadığı takdirde yeni mesajlar gönderildikten $1 dakika sonra bu sohbetten kaybolacak."),
        (new(@"^(.+) turned on disappearing messages\. New messages will disappear from this chat (\d+) days after they're sent, except when kept\.$"), "$1 süreli mesajları etkinleştirdi. Tutulmadığı takdirde yeni mesajlar gönderildikten $2 gün sonra bu sohbetten kaybolacak."),
        (new(@"^(.+) turned on disappearing messages\. New messages will disappear from this chat (\d+) hours after they're sent, except when kept\.$"), "$1 süreli mesajları etkinleştirdi. Tutulmadığı takdirde yeni mesajlar gönderildikten $2 saat sonra bu sohbetten kaybolacak."),
        (new(@"^(.+) turned on disappearing messages\. New messages will disappear from this chat (\d+) minutes after they're sent, except when kept\.$"), "$1 süreli mesajları etkinleştirdi. Tutulmadığı takdirde yeni mesajlar gönderildikten $2 dakika sonra bu sohbetten kaybolacak."),
        (new(@"^You turned off disappearing messages\.$"), "Süreli mesajları kapattınız."),
        (new(@"^An admin turned off disappearing messages\.$"), "Bir yönetici süreli mesajları kapattı."),
        (new(@"^(.+) turned off disappearing messages\.$"), "$1 süreli mesajları kapattı."),
        (new(@"^You created group ""(.+)""$"), "\"$1\" grubunu oluşturdunuz"),
        (new(@"^(.+) created group ""(.+)""$"), "$1, \"$2\" grubunu oluşturdu"),
        (new(@"^You changed the group name to ""(.+)""$"), "Grup adını \"$1\" olarak değiştirdiniz"),
        (new(@"^(.+) changed the group name to ""(.+)""$"), "$1, grup adını \"$2\" olarak değiştirdi"),
        (new(@"^You changed this group's icon$"), "Bu grubun simgesini değiştirdiniz"),
        (new(@"^(.+) changed this group's icon$"), "$1 bu grubun simgesini değiştirdi"),
        (new(@"^You changed the group description$"), "Grup açıklamasını değiştirdiniz"),
        (new(@"^(.+) changed the group description$"), "$1 grup açıklamasını değiştirdi"),
        (new(@"^(.+) added (.+) and You$"), "$1, $2 kişisini ve sizi ekledi"),
        (new(@"^You added (.+)$"), "$1 kişisini eklediniz"),
        (new(@"^(.+) added You$"), "$1 sizi ekledi"),
        (new(@"^(.+) added (.+)$"), "$1, $2 kişisini ekledi"),
        (new(@"^(.+) and You joined using this group's invite link$"), "$1 ve siz bu grubun davet bağlantısıyla katıldınız"),
        (new(@"^(.+) and You joined from the community$"), "$1 ve siz topluluk üzerinden katıldınız"),
        (new(@"^(.+) and You joined$"), "$1 ve siz katıldınız"),
        (new(@"^You joined using this group's invite link$"), "Bu grubun davet bağlantısıyla katıldınız"),
        (new(@"^(.+) joined using this group's invite link$"), "$1 bu grubun davet bağlantısıyla katıldı"),
        (new(@"^You joined from the community$"), "Topluluk üzerinden katıldınız"),
        (new(@"^(.+) joined from the community$"), "$1 topluluk üzerinden katıldı"),
        (new(@"^You joined$"), "Katıldınız"),
        (new(@"^(.+) joined$"), "$1 katıldı"),
        (new(@"^(.+) removed (.+) and You$"), "$1, $2 kişisini ve sizi çıkardı"),
        (new(@"^You removed (.+)$"), "$1 kişisini çıkardınız"),
        (new(@"^(.+) removed You$"), "$1 sizi çıkardı"),
        (new(@"^(.+) removed (.+)$"), "$1, $2 kişisini çıkardı"),
        (new(@"^You left$"), "Ayrıldınız"),
        (new(@"^(.+) left$"), "$1 ayrıldı"),
        (new(@"^(.+) is now an admin$"), "$1 artık yönetici"),
        (new(@"^(.+) is no longer an admin$"), "$1 artık yönetici değil"),
        (new(@"^You pinned a message$"), "Bir mesajı sabitlediniz"),
        (new(@"^(.+) pinned a message$"), "$1 bir mesajı sabitledi"),
        (new(@"^(.+) changed their phone number$"), "$1 telefon numarasını değiştirdi"),
        (new(@"^Your security code with (.+) changed\. Click to learn more\.$"), "$1 ile güvenlik kodunuz değişti. Daha fazla bilgi için tıklayın."),
        (new(@"^Group · (\d+) members$"), "Grup · $1 üye"),
    ];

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
    private static readonly (Regex English, string Turkish)[] TurkishAlbums = new (Regex, string)[]
    {
        (new("^\U0001F4F7 ([0-9]+) photos?$"), "\U0001F4F7 $1 fotoğraf"),
        (new("^\U0001F4F7 ([0-9]+) photos?, ([0-9]+) videos?$"), "\U0001F4F7 $1 fotoğraf, $2 video"),
        (new("^\U0001F3A5 ([0-9]+) videos?$"), "\U0001F3A5 $1 video"),
    };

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
        if (Current == "tr")
        {
            foreach ((Regex english, string turkish) in TurkishAlbums)
            {
                if (english.IsMatch(text))
                {
                    return english.Replace(text, turkish);
                }
            }
            foreach ((string label, string turkish) in new[]
            {
                ("\U0001F3A4 Voice message", "\U0001F3A4 Sesli mesaj"),
                ("\U0001F3A5 Video message", "\U0001F3A5 Görüntülü mesaj"),
                ("\U0001F4F7 Photo ", "\U0001F4F7 Fotoğraf "),
                ("\U0001F3A5 Video ", "\U0001F3A5 Video "),
            })
            {
                if (text.StartsWith(label, StringComparison.Ordinal))
                {
                    return turkish + text[label.Length..];
                }
            }
        }
        return text;
    }

    /// <summary>What the engine wrote in English that is nobody's words (a
    /// group's notices, "You deleted this message"), in the language in use.
    /// A message's own goes by its kind (<see cref="Line"/>).</summary>
    public static string Engine(string text)
    {
        if (_table is null || text.Length == 0)
        {
            return text;
        }
        if (_table.TryGetValue(text, out string? words))
        {
            return words;
        }
        if (Current == "tr")
        {
            foreach ((Regex english, string turkish) in TurkishNotices)
            {
                if (english.IsMatch(text))
                {
                    return JoinedInTurkish(english.Replace(text, turkish));
                }
            }
        }
        return CardLabel(text);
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

    /// <summary>The "and" between people as "ve"; a group's name, in quotes,
    /// keeps its own.</summary>
    private static string JoinedInTurkish(string notice)
    {
        int from = notice.IndexOf('"'), to = notice.LastIndexOf('"');
        return from < 0 || to == from
            ? notice.Replace(" and ", " ve ")
            : notice[..from].Replace(" and ", " ve ") + notice[from..to] + notice[to..].Replace(" and ", " ve ");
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
