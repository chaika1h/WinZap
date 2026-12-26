using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinZap;

/// <summary>What a WhatsApp link asks for.</summary>
/// <param name="Kind">"chat" (a number, maybe with a message to start
/// with), "share" (a message to start with, no number: a chat is chosen),
/// "invite" (a group's invite), "open" (a chat named by its id, in
/// <c>Code</c>, as a link of another shape may carry it), or "web" (one
/// WinZap leaves to the browser: a channel, a business's short link).</param>
internal sealed record WhatsAppLink(string Kind, string Phone, string Text, string Code, string Raw);

/// <summary>
/// WhatsApp's links open in WinZap, as in WhatsApp: "whatsapp:" links (what
/// a wa.me or api.whatsapp.com page opens with its "Continue to chat"), and
/// the web forms of them clicked in WinZap itself. WinZap tells Windows it
/// opens "whatsapp:" links (for this user, no administrator needed), and
/// shows in Settings, Apps, Default apps among the apps that can.
/// </summary>
internal static partial class WhatsAppLinks
{
    private const string Scheme = "whatsapp";
    private const string ProgId = "WinZap.whatsapp";
    private const string CapabilitiesKey = @"Software\WinZap\Capabilities";

    /// <summary>The first argument that is a WhatsApp link (or any
    /// "whatsapp:" one, kept to be logged), if any.</summary>
    public static string? Find(IEnumerable<string> args) =>
        args.Select(arg => arg.Trim().Trim('"')).FirstOrDefault(arg =>
            arg.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase) || Parse(arg) is not null);

    private static readonly object LogLock = new();

    private const string LogHead = "Links WinZap was handed: their shape, without what was in them.";

    /// <summary>Every link WinZap was handed, in links.log beside the
    /// engine's log: what Windows and the browsers send, to read when one
    /// doesn't open as it should. Only its shape: never a number, a message
    /// or an invite's code. The last hundred are kept.</summary>
    public static void Log(string how, string link)
    {
        lock (LogLock)
        {
            try
            {
                string file = Path.Combine(App.DataDir, "links.log");
                List<string> lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new();
                // One from before 0.15 had the links whole: begun anew.
                lines = lines.FirstOrDefault() == LogHead ? lines.Skip(1).TakeLast(99).Prepend(LogHead).ToList() : new() { LogHead };
                WhatsAppLink? parsed = Parse(link);
                lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {how}: {Shape(link)} -> {parsed?.Kind ?? "not a WhatsApp link"}");
                Directory.CreateDirectory(App.DataDir);
                File.WriteAllLines(file, lines);
            }
            catch (Exception)
            {
                // Nowhere to write it.
            }
        }
    }

    /// <summary>"whatsapp://send?phone=…&amp;text=…".</summary>
    private static string Shape(string link)
    {
        if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out Uri? uri) || uri.IsFile)
        {
            return "(not a link)";
        }
        string query = string.Join('&', Query(uri.Query).Keys.Take(12).Select(key => $"{(key.Length > 24 || key.Any(char.IsDigit) ? "…" : key)}=…"));
        return $"{uri.Scheme}://{uri.Host}{(uri.AbsolutePath.Length > 1 ? "/…" : "")}{(query.Length > 0 ? "?" + query : "")}";
    }

    /// <summary>A WhatsApp link read, or null when it isn't one.</summary>
    public static WhatsAppLink? Parse(string text)
    {
        text = text.Trim();
        if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }
        string scheme = uri.Scheme.ToLowerInvariant();
        string host = uri.Host.ToLowerInvariant();
        string[] path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        Dictionary<string, string> query = Query(uri.Query);
        string Get(string key) => query.TryGetValue(key, out string? value) ? value : "";

        if (scheme == Scheme)
        {
            // whatsapp://send?phone=…&text=…, whatsapp://chat?code=…
            string what = host.Length > 0 ? host : path.FirstOrDefault() ?? "";
            WhatsAppLink? known = what switch
            {
                "send" => Chat(Get("phone"), Get("text"), text),
                "chat" when Get("code").Length > 0 => new WhatsAppLink("invite", "", "", Get("code"), text),
                "chat" => Chat(Get("phone"), Get("text"), text),
                // Windows' resume from the phone: whatsapp://chatOpen/?lid=…
                // (a group's id, or a person's private id, bare), &me=…
                "chatopen" => Opened(Get("lid").Length > 0 ? Get("lid") : Get("jid"), text),
                "newchat" => new WhatsAppLink("newchat", "", "", "", text),
                _ => null,
            };
            // Another shape (as Windows' resume from the phone may send):
            // a chat's id or a number anywhere in it opens that chat.
            return known ?? Named(text) ?? new WhatsAppLink("web", "", "", "", text);
        }
        if (scheme is not ("https" or "http"))
        {
            return null;
        }
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }
        switch (host)
        {
            case "wa.me":
                if (path.Length == 0)
                {
                    return Chat("", Get("text"), text);
                }
                // wa.me/message/… (a business's short link), wa.me/qr/…: the browser's.
                if (path[0] is "message" or "qr" or "c")
                {
                    return new WhatsAppLink("web", "", "", "", text);
                }
                return Chat(path[0], Get("text"), text);
            case "api.whatsapp.com":
            case "web.whatsapp.com":
                if (path.FirstOrDefault() == "accept" && Get("code").Length > 0)
                {
                    return new WhatsAppLink("invite", "", "", Get("code"), text);
                }
                if (path.FirstOrDefault() == "send")
                {
                    return Chat(Get("phone"), Get("text"), text);
                }
                return null;
            case "chat.whatsapp.com":
            {
                // chat.whatsapp.com/CODE or chat.whatsapp.com/invite/CODE
                string code = path.Length > 1 && path[0] == "invite" ? path[1] : path.FirstOrDefault() ?? "";
                return code.Length > 0 ? new WhatsAppLink("invite", "", "", code, text) : null;
            }
            case "whatsapp.com":
                return path.FirstOrDefault() == "channel" ? new WhatsAppLink("web", "", "", "", text) : null;
            default:
                return null;
        }
    }

    /// <summary>The chat a resume link names: a whole id as it is, a bare
    /// number as a person's private id (how the phone names them there).</summary>
    private static WhatsAppLink? Opened(string id, string raw)
    {
        id = id.Trim();
        if (id.Contains('@'))
        {
            return Named(id) is { Kind: "open" } named ? named with { Raw = raw } : null;
        }
        string digits = new(id.Where(char.IsAsciiDigit).ToArray());
        return digits.Length >= 6 ? new WhatsAppLink("open", "", "", digits + "@lid", raw) : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(\d{6,}(?:-\d+)?)@(s\.whatsapp\.net|c\.us|g\.us|lid)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex JidPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:^|[?&/])(?:phone|number)=\+?(\d{7,15})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex PhonePattern();

    /// <summary>A chat named anywhere in a link: by its id (a person's
    /// number, a group's or a private id, as WhatsApp writes them), else by
    /// a phone number given as one.</summary>
    private static WhatsAppLink? Named(string link)
    {
        string text;
        try
        {
            text = Uri.UnescapeDataString(link);
        }
        catch (UriFormatException)
        {
            text = link;
        }
        System.Text.RegularExpressions.Match id = JidPattern().Match(text);
        if (id.Success)
        {
            string server = id.Groups[2].Value.ToLowerInvariant() is "c.us" ? "s.whatsapp.net" : id.Groups[2].Value.ToLowerInvariant();
            return new WhatsAppLink("open", "", "", $"{id.Groups[1].Value}@{server}", link);
        }
        System.Text.RegularExpressions.Match phone = PhonePattern().Match(text);
        return phone.Success ? new WhatsAppLink("chat", phone.Groups[1].Value, "", "", link) : null;
    }

    /// <summary>A chat with a number (its digits only), or a message to
    /// share when there is no number.</summary>
    private static WhatsAppLink? Chat(string phone, string text, string raw)
    {
        string digits = new(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length >= 7)
        {
            return new WhatsAppLink("chat", digits, text, "", raw);
        }
        return text.Length > 0 ? new WhatsAppLink("share", "", text, "", raw) : null;
    }

    /// <summary>A link's query, unescaped ("+" a space, as browsers send it).</summary>
    private static Dictionary<string, string> Query(string query)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=');
            string key = equals < 0 ? pair : pair[..equals];
            string value = equals < 0 ? "" : pair[(equals + 1)..];
            try
            {
                found[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                // A broken escape: the value left out.
            }
        }
        return found;
    }

    // --- Windows: WinZap opens "whatsapp:" links ---------------------------------------

    /// <summary>Tells Windows (for this user) that WinZap opens "whatsapp:"
    /// links, from where it runs now. Done at each start: a WinZap moved or
    /// rebuilt elsewhere is the one opened.</summary>
    public static void Register(string exe)
    {
        string command = $"\"{exe}\" \"%1\"";
        string icon = $"\"{exe}\",0";
        using (RegistryKey scheme = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}"))
        {
            scheme.SetValue("", "URL:WhatsApp");
            scheme.SetValue("URL Protocol", "");
            using RegistryKey schemeIcon = scheme.CreateSubKey("DefaultIcon");
            schemeIcon.SetValue("", icon);
            using RegistryKey open = scheme.CreateSubKey(@"shell\open\command");
            open.SetValue("", command);
        }
        // How Windows names and lists it (Default apps, and "open with").
        using (RegistryKey prog = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            prog.SetValue("", "WhatsApp link");
            prog.SetValue("URL Protocol", "");
            using RegistryKey application = prog.CreateSubKey("Application");
            application.SetValue("ApplicationName", "WinZap");
            application.SetValue("ApplicationIcon", icon);
            using RegistryKey progIcon = prog.CreateSubKey("DefaultIcon");
            progIcon.SetValue("", icon);
            using RegistryKey open = prog.CreateSubKey(@"shell\open\command");
            open.SetValue("", command);
        }
        using (RegistryKey capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationName", "WinZap");
            capabilities.SetValue("ApplicationDescription", "WhatsApp for Windows");
            capabilities.SetValue("ApplicationIcon", icon);
            using RegistryKey urls = capabilities.CreateSubKey("URLAssociations");
            urls.SetValue(Scheme, ProgId);
        }
        using (RegistryKey registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
        {
            registered.SetValue("WinZap", CapabilitiesKey);
        }
        // Explorer and the browsers see it at once.
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    // --- a link clicked while WinZap runs ------------------------------------------------

    /// <summary>Where a second WinZap leaves the link it was started with,
    /// for the running one (which it then wakes and exits).</summary>
    private static string HandoffFile => Path.Combine(App.DataDir, "link-handoff.txt");

    public static void HandOff(string link)
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            File.WriteAllText(HandoffFile, link);
        }
        catch (Exception)
        {
            // Not written: the running WinZap only comes to the front.
        }
    }

    /// <summary>The link a second WinZap left, if fresh; taken once.</summary>
    public static string? TakeHandoff()
    {
        try
        {
            var file = new FileInfo(HandoffFile);
            if (!file.Exists)
            {
                return null;
            }
            string link = File.ReadAllText(file.FullName);
            bool fresh = DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromSeconds(30);
            file.Delete();
            return fresh && link.Length > 0 ? link : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
