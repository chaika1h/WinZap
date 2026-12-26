namespace WinZap;

/// <summary>
/// The icon for what a message is (a photo, a call, a location…), from our own
/// icon font (WinZapIcons, App.xaml; made by tools\icon-font.py): one set of
/// line icons wherever a message is told in a line (the chat list, a quote, the
/// reply bar). The engine's labels for some kinds start with an emoji
/// ("\U0001F4DE Voice call", "\U0001F4CD Location"), which showed in colour beside the line
/// icons of the others; here that emoji gives its icon and is taken off.
/// </summary>
internal static class KindGlyphs
{
    public const string Photo = "\uE010";
    public const string Video = "\uE011";
    public const string Voice = "\uE012";
    public const string Document = "\uE013";
    public const string Sticker = "\uE014";
    public const string ViewOnce = "\uE015";
    public const string Deleted = "\uE016";
    public const string Gif = "\uE017";
    public const string Location = "\uE018";
    public const string Contact = "\uE019";
    public const string Group = "\uE01A";
    public const string Poll = "\uE01B";
    public const string Event = "\uE01C";
    public const string Mention = "\uE01D";
    public const string Phone = "\uE01E";
    public const string CallOut = "\uE01F";
    public const string CallIn = "\uE020";
    public const string CallMissed = "\uE021";
    public const string VideoCallOut = "\uE022";
    public const string VideoCallIn = "\uE023";
    /// <summary>The reply arrow (a thread's "answers" line).</summary>
    public const string ReplyTo = "\uE024";
    /// <summary>What a chat is, at the end of its row.</summary>
    public const string Pin = "\uE025";
    public const string Muted = "\uE026";
    /// <summary>A shop's: a product or its catalog, an order, a payment, a
    /// form filled in, an invoice.</summary>
    public const string Shop = "\uE027";
    public const string Cart = "\uE028";
    public const string Payment = "\uE029";
    public const string Form = "\uE02A";
    public const string Receipt = "\uE02B";
    /// <summary>Our own last message, before its words in the chat list: sent,
    /// and delivered (blue once read).</summary>
    public const string ListSent = "\uE004";
    public const string ListDelivered = "\uE005";

    /// <summary>The emoji the engine's labels start with, before a space.</summary>
    private static readonly string[] Leads =
    [
        "\U0001F4DE", "\U0001F4F9", "\U0001F4CD", "\U0001F464", "\U0001F465", "\U0001F4C5",
        "\U0001F4CA", "\U0001F4F7", "\U0001F3A5", "\U0001F3A4", "\U0001F4C4", "@",
        "\U0001F6CD", "\U0001F6D2", "\U0001F4B3", "\U0001F9FE", "\U0001F4CB", "\U0001F9E9",
    ];

    /// <summary>Kinds whose words the engine writes, a label among them.</summary>
    private static bool Labelled(string kind) =>
        kind is "call" or "location" or "contact" or "poll" or "event" or "invite" or "card" or "product" or "order" or "phone";

    /// <summary>The icon an engine label stands for (<paramref name="raw"/>,
    /// as the engine wrote it, in English), or "" for none: a call's by its
    /// direction (ours went out) or as missed.</summary>
    public static string ForLabel(string kind, string raw, bool fromMe)
    {
        if (!Labelled(kind))
        {
            return "";
        }
        static bool Starts(string text, string with) => text.StartsWith(with, StringComparison.Ordinal);
        return raw switch
        {
            _ when Starts(raw, "\U0001F4DE Missed") => CallMissed,
            _ when Starts(raw, "\U0001F4F9 Missed") => VideoCallIn,
            _ when Starts(raw, "\U0001F4DE Voice call") => fromMe ? CallOut : CallIn,
            _ when Starts(raw, "\U0001F4F9 Video call") => fromMe ? VideoCallOut : VideoCallIn,
            _ when Starts(raw, "\U0001F4DE ") => Phone,
            _ when Starts(raw, "\U0001F4F9 ") => Video,
            _ when Starts(raw, "\U0001F4CD ") => Location,
            _ when Starts(raw, "\U0001F464 ") => Contact,
            _ when Starts(raw, "\U0001F465 ") => Group,
            _ when Starts(raw, "\U0001F4C5 ") => Event,
            _ when Starts(raw, "\U0001F4CA ") => Poll,
            _ when Starts(raw, "@ ") => Mention,
            _ when Starts(raw, "\U0001F6CD ") => Shop,
            _ when Starts(raw, "\U0001F6D2 ") => Cart,
            _ when Starts(raw, "\U0001F4B3 ") => Payment,
            _ when Starts(raw, "\U0001F9FE ") => Receipt,
            _ when Starts(raw, "\U0001F4CB ") => Form,
            _ when Starts(raw, "\U0001F9E9 ") => Sticker,
            _ => kind switch
            {
                "location" => Location,
                "contact" => Contact,
                "poll" => Poll,
                "event" => Event,
                "invite" => Group,
                "call" => Phone,
                _ => "",
            },
        };
    }

    /// <summary>The icon of a quoted message the engine wrote the label of
    /// (a call, an invite, an ask), its kind not given: by its exact words,
    /// so someone's own text that starts with the same emoji keeps it.</summary>
    public static string ForQuote(string raw)
    {
        static bool Starts(string text, string with) => text.StartsWith(with, StringComparison.Ordinal);
        return raw switch
        {
            _ when Starts(raw, "\U0001F4DE Missed voice call") => CallMissed,
            _ when Starts(raw, "\U0001F4F9 Missed video call") => VideoCallIn,
            _ when Starts(raw, "\U0001F4DE Voice call") => Phone,
            _ when Starts(raw, "\U0001F4DE Voice chat") => Phone,
            _ when Starts(raw, "\U0001F4F9 Video call") => Video,
            _ when Starts(raw, "\U0001F4DE Asked for your phone number") => Phone,
            _ when Starts(raw, "\U0001F465 WhatsApp group invite") => Group,
            _ when Starts(raw, "\U0001F4C5 Scheduled call") => Event,
            _ when Starts(raw, "@ Mentioned you in their status") => Mention,
            _ => "",
        };
    }

    /// <summary>A label without the emoji it starts with (the icon shows
    /// instead); any other text as it is.</summary>
    public static string StripLead(string text)
    {
        foreach (string lead in Leads)
        {
            if (text.Length > lead.Length && text.StartsWith(lead, StringComparison.Ordinal) && text[lead.Length] == ' ')
            {
                return text[(lead.Length + 1)..];
            }
        }
        return text;
    }
}
