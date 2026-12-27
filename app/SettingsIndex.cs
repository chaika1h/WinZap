namespace WinZap;

/// <summary>A setting's words: its name, what it does, and what else it may be
/// looked for by.</summary>
internal sealed record SettingWords(string Id, string Name, string Under = "", string Find = "");

/// <summary>A card of settings on a page.</summary>
internal sealed record SettingsCard(string Id, string Name, SettingWords[] Settings);

/// <summary>A page of Settings.</summary>
internal sealed record SettingsPart(string Key, string Name, string Icon, SettingsCard[] Cards);

/// <summary>
/// Every page of Settings, its cards and what is on them, in words. The pages
/// take their words from here and so does the search, which finds a setting
/// on a page that hasn't been opened.
/// </summary>
internal static class SettingsIndex
{
    public const string Me = "me", General = "general", Look = "look", Chats = "chats", Notifications = "notifications",
        Devices = "devices", Privacy = "privacy", Storage = "storage", Keys = "keys", About = "about";

    public static readonly SettingsPart[] Parts =
    [
        new(Me, Strings.T("Profile and account"), "",
        [
            new("seen", Strings.T("What others see"),
            [
                new("name", Strings.T("Name"), Strings.T("People who haven't saved your number see this name.")),
                new("about", Strings.T("About"), Strings.T("Stays until you change it."), Strings.T("status emoji")),
                new("username", Strings.T("Username"), Strings.T("You can change it on your phone.")),
                new("phone", Strings.T("Phone"), "", Strings.T("number")),
            ]),
            new("account", Strings.T("Account"),
            [
                new("report", Strings.T("Account info report"), Strings.T("You request it on your phone. It's ready in about 3 days.")),
                new("delete", Strings.T("I want to delete my account")),
                new("logout", Strings.T("Log out of this computer"), Strings.T("It will be unlinked from your phone. To link it again, you'll scan a QR code."), Strings.T("sign out unlink")),
            ]),
        ]),
        new(General, Strings.T("General"), FluentIcons.Options,
        [
            new("start", Strings.T("Start and close"),
            [
                new("startup", Strings.T("Start with Windows"), "", Strings.T("startup sign in")),
                new("hidden", Strings.T("Start without opening the window"), Strings.T("It stays in the tray, next to the clock."), Strings.T("tray")),
                new("tray", Strings.T("Keep running when closed"), Strings.T("You still get notifications."), Strings.T("tray")),
                new("saver", Strings.T("Use fewer resources in the background"), Strings.T("Uses less memory and battery. Notifications aren't affected."), Strings.T("efficiency")),
            ]),
            new("language", Strings.T("Language and size"),
            [
                new("language", Strings.T("Language"), "", Strings.T("english turkish")),
                new("size", Strings.T("Size"), Strings.T("Ctrl + and Ctrl − do the same."), Strings.T("text zoom scale large small")),
            ]),
            new("windows", "Windows",
            [
                new("sendto", Strings.T("Show in File Explorer's \"Send to\" menu"), Strings.T("Right-click a file and choose WinZap.")),
                new("hotkey", Strings.T("Show and hide from anywhere"), Strings.T("Works while you are in another app too."), Strings.T("shortcut key")),
            ]),
        ]),
        new(Look, Strings.T("Appearance"), FluentIcons.Brush,
        [
            new("theme", Strings.T("Theme"), [new("theme", Strings.T("Theme"), "", Strings.T("dark light night mode"))]),
            new("colour", Strings.T("WinZap's color"), [new("colour", Strings.T("WinZap's color"), "", Strings.T("accent buttons"))]),
            new("chattheme", Strings.T("Chat theme"),
            [
                new("chattheme", Strings.T("Chat theme"), "", Strings.T("background")),
                new("bubble", Strings.T("Your bubble's color")),
                new("paper", Strings.T("Wallpaper"), "", Strings.T("background picture")),
                new("doodles", Strings.T("Pattern on the wallpaper"), "", Strings.T("doodles")),
            ]),
        ]),
        new(Chats, Strings.T("Chats"), FluentIcons.Chat,
        [
            new("typing", Strings.T("Typing"),
            [
                new("enter", Strings.T("Send with Enter"), Strings.T("When off, Enter starts a new line.")),
                new("emoji", Strings.T("Turn text into emoji"), Strings.T(":) becomes a smiling face.")),
                new("spelling", Strings.T("Spell check")),
                new("spelllanguages", Strings.T("Languages checked"), Strings.T("The ones installed in Windows. A word that is correct in any of them is accepted."), Strings.T("spell check")),
                new("quick", Strings.T("Quick replies"), Strings.T("A shortcut typed after / in a chat becomes the text saved for it.")),
            ]),
            new("files", Strings.T("Photos and files"),
            [
                new("quality", Strings.T("Upload quality"), "", Strings.T("hd photos")),
                new("download", Strings.T("Download automatically"), Strings.T("Videos and documents over 16 MB wait for a click. Voice messages always download."), Strings.T("auto-download media")),
            ]),
            new("gif", Strings.T("GIF search"), [new("giphy", Strings.T("GIPHY key"), "", "gif api")]),
        ]),
        new(Notifications, Strings.T("Notifications"), FluentIcons.Bell,
        [
            new("notify", Strings.T("Notification"),
            [
                new("when", Strings.T("Show notifications"), "", Strings.T("banner")),
                new("badge", Strings.T("Unread count on the taskbar"), "", Strings.T("badge")),
                new("preview", Strings.T("Show the message text"), Strings.T("When off, notifications only say that a message arrived."), Strings.T("preview")),
                new("onphone", Strings.T("Quiet while I'm on my phone"), Strings.T("You aren't notified here of what you read on your phone.")),
            ]),
            new("what", Strings.T("What to notify about"), [new("what", Strings.T("Notifications for people and groups"), "", Strings.T("message group reaction sound"))]),
            new("calls", Strings.T("Calls and reminders"),
            [
                new("ringtone", Strings.T("Ringtone"), "", Strings.T("call sound")),
                new("reminders", Strings.T("Upcoming reminders")),
            ]),
        ]),
        new(Devices, Strings.T("Video and audio"), FluentIcons.Video,
        [
            new("camera", Strings.T("Camera"), [new("camera", Strings.T("Camera"), "", Strings.T("picture video"))]),
            new("sound", Strings.T("Sound"),
            [
                new("microphone", Strings.T("Microphone"), Strings.T("Speak: if the bars move, your microphone works."), Strings.T("headset")),
                new("speaker", Strings.T("Speakers"), "", Strings.T("headphones")),
            ]),
            new("videocalls", Strings.T("Video calls"), [new("codec", MainWindow.VideoCodecCredit, Strings.T("Encodes and decodes the video; comes from Cisco (450 KB). When off, calls are voice only."), "codec")]),
            new("transcribe", Strings.T("Voice messages as text"),
            [
                new("autotext", Strings.T("Turn into text as they arrive"), Strings.T("A chat's own menu turns it on or off for that chat."), Strings.T("transcription")),
                new("transcribe", Strings.T("Languages for turning voice messages into text"), "", Strings.T("transcription")),
            ]),
        ]),
        new(Privacy, Strings.T("Privacy"), FluentIcons.Lock,
        [
            new("see", Strings.T("Who can see"),
            [
                new("last", Strings.T("Last seen")),
                new("online", Strings.T("When I'm online")),
                new("photo", Strings.T("Profile photo")),
                new("aboutseen", Strings.T("About")),
                new("status", Strings.T("Status"), Strings.T("You can change it on your phone.")),
            ]),
            new("reach", Strings.T("Who can reach me"),
            [
                new("groups", Strings.T("Who can add me to groups"), Strings.T("An admin who can't add you can send you an invite.")),
                new("callers", Strings.T("Silence callers I don't know"), Strings.T("They are still listed in Calls.")),
                new("flood", Strings.T("Block a flood of messages from people I don't know"), "", "spam"),
                new("blocked", Strings.T("Blocked people"), "", Strings.T("block unblock")),
            ]),
            new("messages", Strings.T("Messages"),
            [
                new("receipts", Strings.T("Read receipts"), Strings.T("When off, you won't see others' either. In groups they are always sent."), Strings.T("blue ticks")),
                new("timer", Strings.T("Disappearing messages in new chats"), Strings.T("The chats you have don't change.")),
                new("previews", Strings.T("Link previews"), Strings.T("When off, WinZap never contacts the site of a link you share.")),
            ]),
            new("here", Strings.T("On this computer"),
            [
                new("lock", Strings.T("App lock"), Strings.T("WinZap opens with a password, and Ctrl + Alt + L locks it at once. No notifications come while it is locked."), Strings.T("password")),
                new("lockafter", Strings.T("Lock automatically")),
                new("lockpassword", Strings.T("Password"), "", Strings.T("app lock")),
                new("codes", Strings.T("Tell me when a security code changes"), Strings.T("Happens when someone changes phones or reinstalls WhatsApp."), Strings.T("encryption")),
            ]),
        ]),
        new(Storage, Strings.T("Storage and backup"), FluentIcons.Drive,
        [
            new("room", Strings.T("Free up space"),
            [
                new("clear", Strings.T("Delete downloaded media"), Strings.T("Messages stay, and the files can be downloaded again."), Strings.T("disk space clean")),
                new("compact", Strings.T("Compact the message archive"), Strings.T("Frees up the space left by deleted messages."), "vacuum"),
            ]),
            new("bychat", Strings.T("Chats that take the most space"), []),
            new("largest", Strings.T("Largest files"), []),
            new("backup", Strings.T("Backup"),
            [
                new("backup", Strings.T("Back up with a password"), Strings.T("Keeps your message history in a single file."), Strings.T("export")),
                new("restore", Strings.T("Restore from a backup"), Strings.T("When you move to a new computer or reinstall Windows."), Strings.T("import")),
            ]),
        ]),
        new(Keys, Strings.T("Shortcuts"), FluentIcons.Keyboard,
        [
            new("around", Strings.T("Navigation"),
            [
                new("k-switch", Strings.T("Jump to a chat")),
                new("k-new", Strings.T("New chat")),
                new("k-next", Strings.T("Next chat")),
                new("k-before", Strings.T("Previous chat")),
                new("k-close", Strings.T("Close what's open")),
                new("k-lock", Strings.T("Lock WinZap")),
            ]),
            new("inchat", Strings.T("In an open chat"),
            [
                new("k-find", Strings.T("Search the chat")),
                new("k-unread", Strings.T("Mark as unread")),
                new("k-pin", Strings.T("Pin or unpin")),
                new("k-reply", Strings.T("Reply to a message")),
                new("k-menu", Strings.T("A message's or chat's menu")),
                new("k-scroll", Strings.T("Scroll fast")),
                new("k-pictures", Strings.T("Previous and next picture")),
            ]),
            new("writing", Strings.T("While typing"),
            [
                new("k-edit", Strings.T("Edit your last message")),
                new("k-later", Strings.T("Send later")),
                new("k-paste", Strings.T("Paste a picture")),
                new("k-bold", Strings.T("Bold")),
                new("k-italic", Strings.T("Italic")),
                new("k-strike", Strings.T("Strikethrough")),
                new("k-mono", Strings.T("Monospace")),
            ]),
        ]),
        new(About, Strings.T("About WinZap"), FluentIcons.Info,
        [
            new("version", Strings.T("Version"), [new("version", Strings.T("Updates"), "", Strings.T("version"))]),
            new("trouble", Strings.T("If something goes wrong"),
            [
                new("data", Strings.T("Open the data folder"), Strings.T("engine.log, crash.log and links.log say what happened."), Strings.T("log")),
                new("problem", Strings.T("Report a problem"), Strings.T("On GitHub, where everyone can read it."), Strings.T("github bug issue")),
                new("help", Strings.T("WhatsApp Help Center"), "", Strings.T("help questions")),
                new("contact", Strings.T("Contact WhatsApp"), Strings.T("For questions about WhatsApp itself."), Strings.T("help support")),
            ]),
            new("legal", Strings.T("Legal"),
            [
                new("source", Strings.T("Source code"), Strings.T("On GitHub, under the MIT License."), Strings.T("github")),
                new("licenses", Strings.T("Open source licenses")),
                new("terms", Strings.T("WhatsApp's terms and privacy policy")),
            ]),
        ]),
    ];

    private static readonly Dictionary<string, SettingWords> Words =
        Parts.SelectMany(part => part.Cards).SelectMany(card => card.Settings).ToDictionary(setting => setting.Id);

    public static SettingWords Of(string id) => Words[id];

    public static SettingsPart Part(string key) => Parts.First(part => part.Key == key);

    public static string Card(string part, string card) => Part(part).Cards.First(each => each.Id == card).Name;

    /// <summary>What the search finds: pages, and settings each with where
    /// it is. A name that has the words comes before one found by what else
    /// it may be looked for by.</summary>
    public static List<(SettingsPart Part, SettingsCard? Card, SettingWords? Setting)> Search(string query)
    {
        string[] asked = MainWindow.Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<(int Order, SettingsPart Part, SettingsCard? Card, SettingWords? Setting)>();
        // Each word asked for is the start of one of these.
        bool Has(string words)
        {
            string folded = " " + MainWindow.Fold(words);
            return asked.All(word => folded.Contains(" " + word, StringComparison.Ordinal));
        }
        foreach (SettingsPart part in Parts)
        {
            if (Has(part.Name))
            {
                found.Add((0, part, null, null));
            }
            foreach (SettingsCard card in part.Cards)
            {
                foreach (SettingWords setting in card.Settings)
                {
                    if (Has(setting.Name))
                    {
                        found.Add((1, part, card, setting));
                    }
                    else if (Has($"{setting.Name} {setting.Under} {setting.Find} {card.Name}"))
                    {
                        found.Add((2, part, card, setting));
                    }
                }
            }
        }
        return asked.Length == 0 ? new() : found.OrderBy(each => each.Order).Select(each => (each.Part, each.Card, each.Setting)).Take(14).ToList();
    }
}
