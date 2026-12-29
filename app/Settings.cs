using System.Text.Json;

namespace WinZap;

/// <summary>The app's own preferences, sealed for this Windows user in settings.dat in the data folder.</summary>
public sealed class Settings
{
    /// <summary>Closing the window keeps WinZap in the tray.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>When WinZap starts with Windows, keep it hidden in the system tray.</summary>
    public bool StartInTray { get; set; }

    /// <summary>Out of sight (in the tray, minimized a while), WinZap runs
    /// in Windows' efficiency mode and lets go of what only the window needs.</summary>
    public bool BackgroundEfficiency { get; set; } = true;

    /// <summary>New messages pop up while the chat is not on screen.</summary>
    public bool Notifications { get; set; } = true;

    /// <summary>Quick global mute toggled from the system tray without losing
    /// per-chat or message/group notification preferences.</summary>
    public bool MuteAllNotifications { get; set; }

    /// <summary>Internal Do Not Disturb mode: pauses the WhatsApp connection
    /// and silences notifications while keeping the local archive readable.</summary>
    public bool DndMode { get; set; }

    /// <summary>Chats pinned locally beyond WhatsApp's 3-chat server pin limit (chat id -> unix timestamp).</summary>
    public Dictionary<string, long> LocalPins { get; set; } = new();

    /// <summary>Notifications show who wrote and what; off, only that
    /// there is a new message.</summary>
    public bool NotificationPreview { get; set; } = true;

    /// <summary>Photos and stickers download as they come on screen, as
    /// WhatsApp's media auto-download; off, they download when opened.</summary>
    public bool AutoDownloadPhotos { get; set; } = true;

    /// <summary>Settings > Chats > Download by themselves, past photos (voice
    /// messages always come by themselves).</summary>
    public bool AutoDownloadAudio { get; set; } = true;
    public bool AutoDownloadVideos { get; set; } = true;
    public bool AutoDownloadDocuments { get; set; } = true;

    /// <summary>"light", "dark", or "system" (Windows' own, followed live).</summary>
    public string Theme { get; set; } = "system";

    /// <summary>Photos sent in HD (up to 4096 pixels) instead of standard (1600).</summary>
    public bool HdPhotos { get; set; }

    public bool SpellCheck { get; set; } = true;
    /// <summary>BCP-47 tags checked together for cross-language spell check (empty = all installed Windows languages).</summary>
    public List<string> SpellCheckLanguages { get; set; } = new();
    public bool ReplaceWithEmoji { get; set; } = true;
    public bool EnterSends { get; set; } = true;

    /// <summary>Default chat theme: our bubbles' colour and the wallpaper
    /// (empty: the accent, no wallpaper), and WhatsApp's doodles over it.</summary>
    public string ChatBubble { get; set; } = "";
    public string Wallpaper { get; set; } = "";
    public string WallpaperImage { get; set; } = "";
    public int WallpaperDim { get; set; }
    public bool Doodles { get; set; }

    /// <summary>Settings > Appearance: "" WhatsApp's green, "accent"
    /// the Windows accent, "chat" the default chat theme's colour, or a
    /// colour ("#RRGGBB").</summary>
    public string AppColour { get; set; } = "";

    /// <summary>Colours picked in Windows' colour picker, newest first (the
    /// colour pickers' Recent colours).</summary>
    public List<string> RecentColours { get; set; } = new();

    /// <summary>Per-chat theme overrides (bubble color, wallpaper, doodles), by chat id.</summary>
    public Dictionary<string, ChatThemeOverride> ChatThemes { get; set; } = new();

    /// <summary>Preferred skin-tone variant for skin-tone-capable emoji, keyed by base emoji.</summary>
    public Dictionary<string, string> EmojiSkinTones { get; set; } = new();

    /// <summary>Notifications make a sound (the one chosen below).</summary>
    public bool NotificationSound { get; set; } = true;

    /// <summary>When a notification's banner shows, as WhatsApp asks:
    /// "always", "never", or "open" (only while WinZap's window is open).</summary>
    public string NotificationBanner { get; set; } = "always";

    /// <summary>Quiet while the phone is in use: a notification waits a
    /// moment and doesn't come if its chat is read on the phone meanwhile;
    /// for a minute after the phone reads or sends, they come silently.</summary>
    public bool QuietWhilePhoneInUse { get; set; } = true;

    /// <summary>The taskbar's unread count: "always" or "never" ("open"
    /// is as always: hidden in the tray there is no taskbar button).</summary>
    public string NotificationBadge { get; set; } = "always";

    /// <summary>Groups' messages notify (people's: <see cref="Notifications"/>).</summary>
    public bool GroupNotifications { get; set; } = true;

    /// <summary>Someone reacting to our message notifies, in a person's chat
    /// and in a group's; off, as WhatsApp starts.</summary>
    public bool ReactionNotifications { get; set; }
    public bool GroupReactionNotifications { get; set; }

    /// <summary>The sound for people's messages and for groups': "default"
    /// (Windows Notify Messaging for messages, Message Nudge for groups),
    /// another Windows system sound, "file:&lt;path&gt;", "winzap", or "none".</summary>
    public string MessageSound { get; set; } = "default";
    public string GroupSound { get; set; } = "default";

    /// <summary>The ringtone for incoming calls: "ring-01" to "ring-10"
    /// (Windows' Ring01–Ring10), "ringin", "file:&lt;path&gt;", "winzap", or "none".</summary>
    public string Ringtone { get; set; } = "ring-01";

    /// <summary>The microphone voice messages are recorded with; empty for
    /// Windows' default.</summary>
    public string Microphone { get; set; } = "";

    /// <summary>The camera a profile photo is taken with, and the speakers
    /// voice messages and notification sounds play on; empty for Windows'
    /// default.</summary>
    public string Camera { get; set; } = "";

    /// <summary>Whether video calls may use Cisco's OpenH264, downloaded for
    /// them. Off, calls have voice only.</summary>
    public bool VideoCodec { get; set; } = true;
    public string Speaker { get; set; } = "";

    /// <summary>Saved /shortcut quick replies (key without leading "/", e.g. "addr" -> address text).</summary>
    public Dictionary<string, string> QuickReplies { get; set; } = new();

    /// <summary>The GIPHY key the GIF panel searches with (free from
    /// developers.giphy.com); empty: GIFs from the chats only.</summary>
    public string GiphyKey { get; set; } = "";

    /// <summary>Emoji used lately, newest first, for the panel's first row.</summary>
    public List<string> RecentEmoji { get; set; } = new();

    /// <summary>The chats last opened from search results, newest first.</summary>
    public List<string> RecentSearches { get; set; } = new();

    /// <summary>When the last of the calls was that had come as they were
    /// looked at (Unix seconds).</summary>
    public long CallsSeenAt { get; set; }

    /// <summary>Whose missed calls were taken off those to be returned, and
    /// when the last of them was (Unix seconds): one after that is told of
    /// again.</summary>
    public Dictionary<string, long> CallsLetGo { get; set; } = new();

    /// <summary>The places last sent as a location, newest first.</summary>
    public List<SentPlace> SentPlaces { get; set; } = new();
    /// <summary>A place that is sent has the map round it, asked of OpenStreetMap.</summary>
    public bool MapPictures { get; set; } = true;

    /// <summary>What was last searched for in each chat, newest first.</summary>
    public Dictionary<string, List<string>> FindWords { get; set; } = new();

    /// <summary>How large everything in the window is drawn: 1 is as Windows
    /// draws it, 1.25 a quarter larger.</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Where the window was left, in screen pixels (0 wide: never
    /// moved yet), and whether it was maximized.</summary>
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>How wide the list on the left is (chats, calls, status,
    /// settings), as dragged at its edge.</summary>
    public double ListWidth { get; set; } = 380;

    /// <summary>The app's language, as a code ("en", "tr"); empty for
    /// Windows' own.</summary>
    public string Language { get; set; } = App.Demo ? "en" : "";

    /// <summary>Chats whose notifications make no sound (their Notification
    /// settings' sound set to None).</summary>
    public List<string> SilentChats { get; set; } = new();

    /// <summary>Where voice messages are transcribed as they come: "" in the
    /// chats chosen for it, "people" in personal chats, "all" in every one.</summary>
    public string TranscribeIn { get; set; } = "";

    /// <summary>Chats they are transcribed in whatever that says.</summary>
    public List<string> TranscribedChats { get; set; } = new();

    /// <summary>And those they aren't in.</summary>
    public List<string> UntranscribedChats { get; set; } = new();

    /// <summary>Communities whose groups are folded away in their list.</summary>
    public List<string> FoldedCommunities { get; set; } = new();

    /// <summary>Community groups whose description bar was put away.</summary>
    public List<string> DismissedDescriptions { get; set; } = new();

    /// <summary>What was typed in a chat and not sent, by chat; and the
    /// people "@" mentions in it ("label\u0001id").</summary>
    public Dictionary<string, string> Drafts { get; set; } = new();
    public Dictionary<string, List<string>> DraftMentions { get; set; } = new();

    /// <summary>WhatsApp's "Show security notifications on this computer":
    /// a line in a chat when the contact's security code changes. Off, as
    /// WhatsApp's is until turned on.</summary>
    public bool SecurityNotifications { get; set; }

    /// <summary>App lock: the PIN's salt and hash (PBKDF2), empty when app
    /// lock is off.</summary>
    public string AppLockHash { get; set; } = "";

    /// <summary>It is a PIN; false for a password chosen before there were
    /// PINs, which goes on opening WinZap until it is changed.</summary>
    public bool AppLockIsPin { get; set; }

    /// <summary>Windows Hello opens it too.</summary>
    public bool AppLockHello { get; set; }

    /// <summary>How many wrong ones came one after another, and until when
    /// (Unix seconds) no other is taken: kept, so that starting WinZap again
    /// doesn't begin the count anew.</summary>
    public int AppLockMisses { get; set; }
    public long AppLockWaitsUntil { get; set; }

    /// <summary>App lock locks by itself after this many minutes away
    /// (WhatsApp: 1, 15, 60 or 480).</summary>
    public int AppLockMinutes { get; set; } = 15;

    /// <summary>Global Windows show/hide shortcut (e.g. "Ctrl+Alt+W"); empty to disable.</summary>
    public string GlobalHotKey { get; set; } = "Ctrl+Alt+W";

    /// <summary>Keep a "WinZap" entry in Windows Explorer's "Send to" menu.</summary>
    public bool SendToExplorer { get; set; } = true;

    /// <summary>Executable path last registered in Explorer's SendTo folder so we only
    /// refresh the shortcut when WinZap is installed or moved.</summary>
    public string SendToRegisteredExe { get; set; } = "";

    /// <summary>Upcoming message reminders (sealed at rest in settings.dat).</summary>
    public List<ReminderItem> Reminders { get; set; } = new();

    /// <summary>With the app lock on: those on Windows' list, for them to be
    /// there again after WinZap was locked.</summary>
    public List<ReminderItem> RemindersShown { get; set; } = new();

    /// <summary>Messages scheduled to send automatically at a future time while WinZap is open.</summary>
    public List<ScheduledMessage> ScheduledMessages { get; set; } = new();

    /// <summary>A backup by itself every week, where to, and its password.</summary>
    public bool AutoBackup { get; set; }
    public string BackupFolder { get; set; } = "";
    public string BackupPassword { get; set; } = "";
    /// <summary>The backups made by itself since WhatsApp was linked, the
    /// oldest first: these alone are deleted for newer ones.</summary>
    public List<string> BackupsMade { get; set; } = new();
    public long LastBackupAt { get; set; }
    /// <summary>Why the last one wasn't made; empty when it was.</summary>
    public string BackupProblem { get; set; } = "";

    /// <summary>The settings, sealed for this Windows user (they hold drafts,
    /// the backups' password and the GIPHY key); settings.json is the plain
    /// file from before.</summary>
    private static string FilePath => Path.Combine(App.DataDir, "settings.dat");
    private static string PlainPath => Path.Combine(App.DataDir, "settings.json");

    /// <summary>Puts the chosen language to use, once, at start.</summary>
    public Settings UseLanguage()
    {
        Strings.Use(Language);
        return this;
    }

    /// <summary>The settings there are couldn't be read this time, so WinZap
    /// has begun with its own.</summary>
    public static bool Unreadable { get; private set; }

    public static Settings Load()
    {
        if (!Unreadable)
        {
            if (File.Exists(FilePath))
            {
                if (Kept() is Settings kept)
                {
                    return kept;
                }
                // Drafts, what is planned and the app lock are in there: it is
                // not written over, whatever kept it from being read.
                Unreadable = true;
            }
            else if (File.Exists(PlainPath))
            {
                try
                {
                    // From before: sealed from now on, the plain file gone.
                    Settings old = JsonSerializer.Deserialize(File.ReadAllText(PlainPath), SettingsJson.Default.Settings) ?? new Settings();
                    if (old.Save())
                    {
                        File.Delete(PlainPath);
                    }
                    return old;
                }
                catch (Exception error)
                {
                    CrashLog.Write("loading settings", error);
                }
            }
        }
        return new Settings();
    }

    /// <summary>The settings on disk; null when they can't be read, tried for
    /// a second: another program may have the file open.</summary>
    private static Settings? Kept()
    {
        for (int turn = 0; ; turn++)
        {
            try
            {
                if (Sealed.Open(File.ReadAllBytes(FilePath)) is byte[] json)
                {
                    return JsonSerializer.Deserialize(json, SettingsJson.Default.Settings);
                }
                if (turn == 5)
                {
                    CrashLog.WriteMessage("loading settings", "Windows didn't unseal them");
                    return null;
                }
            }
            catch (Exception error)
            {
                if (turn == 5 || error is JsonException)
                {
                    CrashLog.Write("loading settings", error);
                    return null;
                }
            }
            Thread.Sleep(200);
        }
    }

    /// <summary>Those that couldn't be read put by, once, before the first
    /// ones are written; false when they can't be.</summary>
    private static bool PutBy()
    {
        if (!Unreadable || !File.Exists(FilePath))
        {
            return true;
        }
        try
        {
            File.Move(FilePath, $"{FilePath}.unreadable-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
            return true;
        }
        catch (Exception error)
        {
            CrashLog.Write("putting unreadable settings by", error);
            return false;
        }
    }

    /// <summary>Saved, sealed; false when it couldn't be (the choice still
    /// holds until WinZap closes).</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            if (Sealed.Seal(JsonSerializer.SerializeToUtf8Bytes(this, SettingsJson.Default.Settings)) is not byte[] sealedBytes
                || !PutBy())
            {
                return false;
            }
            Unreadable = false;
            // Written whole, on the disk, then put in place: a crash or a
            // power cut meanwhile leaves the last good settings, not half of
            // new ones.
            string partial = FilePath + ".new";
            using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(sealedBytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(partial, FilePath, overwrite: true);
            return true;
        }
        catch (Exception error)
        {
            CrashLog.Write("saving settings", error);
            return false;
        }
    }
}

/// <summary>Per-chat bubble colour, wallpaper (colour or custom image) and doodles override.</summary>
public sealed class ChatThemeOverride
{
    public string Bubble { get; set; } = "";
    public string Wallpaper { get; set; } = "";
    public string WallpaperImage { get; set; } = "";
    public int WallpaperDim { get; set; }
    public bool Doodles { get; set; }
}

/// <summary>A scheduled reminder tied to a specific chat message.</summary>
public sealed class ReminderItem
{
    public string Id { get; set; } = "";
    public string ChatId { get; set; } = "";
    public string ChatName { get; set; } = "";
    public string MessageId { get; set; } = "";
    /// <summary>Who wrote it, as they were called then.</summary>
    public string Sender { get; set; } = "";
    public string Preview { get; set; } = "";
    public long DueAtUnix { get; set; }
    /// <summary>It popped up already.</summary>
    public bool Shown { get; set; }
}

/// <summary>A place that was sent, to send again.</summary>
public sealed class SentPlace
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    /// <summary>Its page on the map, when it has one.</summary>
    public string Page { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

/// <summary>A message queued to send automatically at a future time while WinZap is open.</summary>
public sealed class ScheduledMessage
{
    public string Id { get; set; } = "";
    public string ChatId { get; set; } = "";
    public string ChatName { get; set; } = "";
    public string Text { get; set; } = "";
    public string ReplyToId { get; set; } = "";
    public string ReplyQuoteChat { get; set; } = "";
    public string ReplyPreview { get; set; } = "";
    public List<string> Mentions { get; set; } = new();
    public long SendAtUnix { get; set; }
}

/// <summary>The settings' JSON read and written by code made at build time,
/// not by reflection (Native AOT).</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : System.Text.Json.Serialization.JsonSerializerContext
{
}
