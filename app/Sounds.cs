using System.Globalization;
using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// Windows' own notification sounds and ringtones, read directly from
/// %SystemRoot%\Media at run time (never bundled in the repo), plus optional
/// user-picked audio files copied into App.DataDir\sounds. On Windows 11,
/// when WinZap is in Dark theme and a calmer Dark Mode variant exists under
/// Media\dm\, that file is played automatically.
/// </summary>
internal static class Sounds
{
    public const string CustomPrefix = "file:";
    public const long MaxCustomBytes = 20L * 1024 * 1024;
    public static readonly string[] CustomExtensions = [".wav", ".mp3", ".m4a", ".wma", ".ogg", ".flac", ".aac"];

    private const string MessagingFile = "Windows Notify Messaging.wav";
    private const string NudgeFile = "Windows Message Nudge.wav";

    private static readonly (string Key, string File, string Label, bool DarkMode)[] ExtraNotifications =
    [
        ("system", "Windows Notify System Generic.wav", "System Notification", true),
        ("email", "Windows Notify Email.wav", "Mail", true),
        ("calendar", "Windows Notify Calendar.wav", "Calendar", true),
        ("proximity", "Windows Proximity Notification.wav", "Proximity", false),
        ("background", "Windows Background.wav", "Soft Chime", true),
        ("chimes", "chimes.wav", "Chimes", false),
    ];

    /// <summary>Folder inside App.DataDir holding user-picked custom sounds so
    /// moving or deleting the original file does not break them.</summary>
    public static string CustomDir => Path.Combine(App.DataDir, "sounds");

    /// <summary>Resolves a file under %SystemRoot%\Media, preferring Windows 11's
    /// Media\dm\ version while WinZap is in Dark theme.</summary>
    public static string? ResolveMedia(string fileName, bool allowDarkMode = true)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return null;
        }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(windows))
        {
            return null;
        }
        string media = Path.Combine(windows, "Media");
        if (allowDarkMode && Theme.Current == ElementTheme.Dark)
        {
            string dark = Path.Combine(media, "dm", fileName);
            if (File.Exists(dark))
            {
                return dark;
            }
        }
        string light = Path.Combine(media, fileName);
        return File.Exists(light) ? light : null;
    }

    public static bool TryCustomPath(string? key, out string path)
    {
        if (key is not null && key.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            string candidate = key[CustomPrefix.Length..];
            if (candidate.Length > 0 && File.Exists(candidate))
            {
                path = candidate;
                return true;
            }
        }
        path = "";
        return false;
    }

    public static string CustomLabel(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return name.Length > 0 ? Strings.F($"Custom ({name})") : Strings.T("Custom sound");
    }

    /// <summary>Copies a user-picked audio file into App.DataDir\sounds\&lt;scope&gt;_&lt;ts&gt;\
    /// so its original filename stays readable while avoiding overwrite locks,
    /// and cleans up older copies for the same scope.</summary>
    public static string CopyCustom(string scope, string sourcePath, string fileName)
    {
        Directory.CreateDirectory(CustomDir);
        string safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "sound" + Path.GetExtension(sourcePath);
        }
        string prefix = scope + "_";
        string folder = Path.Combine(CustomDir, $"{prefix}{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        Directory.CreateDirectory(folder);
        string dest = Path.Combine(folder, safeName);
        File.Copy(sourcePath, dest, overwrite: true);
        // Best-effort cleanup of older copies for this scope.
        try
        {
            foreach (string old in Directory.GetDirectories(CustomDir, prefix + "*"))
            {
                if (!old.Equals(folder, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Directory.Delete(old, recursive: true);
                    }
                    catch (Exception)
                    {
                        // May still be held briefly by MediaPlayer.
                    }
                }
            }
        }
        catch (Exception)
        {
        }
        return CustomPrefix + dest;
    }

    /// <summary>Finds the most recently picked custom sound file for a scope
    /// ("message", "group", or "ringtone") in App.DataDir\sounds, if any.</summary>
    public static string? FindCustom(string scope)
    {
        try
        {
            if (!Directory.Exists(CustomDir))
            {
                return null;
            }
            string prefix = scope + "_";
            foreach (string folder in Directory.GetDirectories(CustomDir, prefix + "*")
                .OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                string? file = Directory.EnumerateFiles(folder).FirstOrDefault();
                if (file is not null && File.Exists(file))
                {
                    return CustomPrefix + file;
                }
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    // --- notification sounds --------------------------------------------------

    /// <summary>Notification sounds available on this PC for Messages or Groups.
    /// "default" means Messaging for people's messages and Message Nudge for groups.</summary>
    public static IEnumerable<(string Key, string Name)> NotificationChoices(bool group, string? current = null)
    {
        yield return ("none", Strings.T("None"));
        if (group)
        {
            yield return ("default", Strings.T("Message Nudge (Default)"));
            if (ResolveMedia(MessagingFile, allowDarkMode: true) is not null)
            {
                yield return ("messaging", Strings.T("Messaging"));
            }
        }
        else
        {
            yield return ("default", Strings.T("Messaging (Default)"));
            if (ResolveMedia(NudgeFile, allowDarkMode: false) is not null)
            {
                yield return ("nudge", Strings.T("Message Nudge"));
            }
        }
        foreach ((string key, string file, string label, bool dark) in ExtraNotifications)
        {
            if (ResolveMedia(file, dark) is not null)
            {
                yield return (key, Strings.T(label));
            }
        }
        yield return ("winzap", Strings.T("WinZap Tone"));
        string? custom = TryCustomPath(current, out _) ? current : FindCustom(group ? "group" : "message");
        if (TryCustomPath(custom, out string customPath))
        {
            yield return (CustomPrefix + customPath, CustomLabel(customPath));
        }
    }

    /// <summary>Maps legacy or missing notification keys (e.g. removed alert-1..10)
    /// cleanly to "default" so updates never leave a user silently muted.</summary>
    public static string NormalizeNotificationKey(string? key, bool group = false)
    {
        if (key is "none" or "default" or "winzap")
        {
            return key;
        }
        if (TryCustomPath(key, out _))
        {
            return key!;
        }
        if (group)
        {
            if (key == "nudge")
            {
                return "default";
            }
            if (key == "messaging" && ResolveMedia(MessagingFile, allowDarkMode: true) is not null)
            {
                return "messaging";
            }
        }
        else
        {
            if (key == "messaging")
            {
                return "default";
            }
            if (key == "nudge" && ResolveMedia(NudgeFile, allowDarkMode: false) is not null)
            {
                return "nudge";
            }
        }
        foreach ((string known, string file, _, bool dark) in ExtraNotifications)
        {
            if (known == key && ResolveMedia(file, dark) is not null)
            {
                return known;
            }
        }
        return "default";
    }

    /// <summary>Resolves a notification sound key to either silence, an audio file
    /// path (dark-mode aware for Windows Media), or null (meaning play the built-in
    /// synthesized chime).</summary>
    public static (bool Silent, string? Path) ResolveNotification(string? key, bool group = false)
    {
        string normalized = NormalizeNotificationKey(key, group);
        if (normalized == "none")
        {
            return (true, null);
        }
        if (normalized == "winzap")
        {
            return (false, null);
        }
        if (TryCustomPath(normalized, out string customPath))
        {
            return (false, customPath);
        }
        if (normalized == "default")
        {
            return group
                ? (false, ResolveMedia(NudgeFile, allowDarkMode: false) ?? ResolveMedia(MessagingFile, allowDarkMode: true))
                : (false, ResolveMedia(MessagingFile, allowDarkMode: true));
        }
        if (normalized == "messaging")
        {
            return (false, ResolveMedia(MessagingFile, allowDarkMode: true));
        }
        if (normalized == "nudge")
        {
            return (false, ResolveMedia(NudgeFile, allowDarkMode: false));
        }
        foreach ((string known, string file, _, bool dark) in ExtraNotifications)
        {
            if (known == normalized)
            {
                return (false, ResolveMedia(file, dark));
            }
        }
        return (false, null);
    }

    // --- incoming call ringtones ----------------------------------------------

    /// <summary>Incoming call ringtones available on this PC (Windows' Ring01–Ring10,
    /// classic Windows Ringin, WinZap's built-in ringtone, plus any custom file).</summary>
    public static IEnumerable<(string Key, string Name)> RingtoneChoices(string? current = null)
    {
        yield return ("none", Strings.T("None"));
        for (int index = 1; index <= 10; index++)
        {
            string key = $"ring-{index:00}";
            string file = $"Ring{index:00}.wav";
            if (index == 1 || ResolveMedia(file, allowDarkMode: false) is not null)
            {
                yield return (key, RingtoneLabel(index));
            }
        }
        if (ResolveMedia("Windows Ringin.wav", allowDarkMode: false) is not null)
        {
            yield return ("ringin", Strings.T("Classic Ring"));
        }
        yield return ("winzap", Strings.T("WinZap Ring"));
        string? custom = TryCustomPath(current, out _) ? current : FindCustom("ringtone");
        if (TryCustomPath(custom, out string customPath))
        {
            yield return (CustomPrefix + customPath, CustomLabel(customPath));
        }
    }

    /// <summary>Maps unknown or unavailable ringtone keys back to "ring-01".</summary>
    public static string NormalizeRingtoneKey(string? key)
    {
        if (key is "none" or "ring-01" or "winzap")
        {
            return key;
        }
        if (TryCustomPath(key, out _))
        {
            return key!;
        }
        if (key == "ringin" && ResolveMedia("Windows Ringin.wav", allowDarkMode: false) is not null)
        {
            return key;
        }
        if (TryRingNumber(key, out int number) && ResolveMedia($"Ring{number:00}.wav", allowDarkMode: false) is not null)
        {
            return $"ring-{number:00}";
        }
        return "ring-01";
    }

    /// <summary>Resolves a ringtone key to either silence, an audio file path,
    /// or null (meaning play WinZap's built-in synthesized ringtone).</summary>
    public static (bool Silent, string? Path) ResolveRingtone(string? key)
    {
        string normalized = NormalizeRingtoneKey(key);
        if (normalized == "none")
        {
            return (true, null);
        }
        if (normalized == "winzap")
        {
            return (false, null);
        }
        if (TryCustomPath(normalized, out string customPath))
        {
            return (false, customPath);
        }
        if (normalized == "ringin")
        {
            return (false, ResolveMedia("Windows Ringin.wav", allowDarkMode: false));
        }
        if (TryRingNumber(normalized, out int number))
        {
            return (false, ResolveMedia($"Ring{number:00}.wav", allowDarkMode: false));
        }
        return (false, null);
    }

    /// <summary>The display name of the chosen ringtone, for Settings > Notifications.</summary>
    public static string RingtoneName(string? key)
    {
        string normalized = NormalizeRingtoneKey(key);
        if (TryCustomPath(normalized, out string customPath))
        {
            return CustomLabel(customPath);
        }
        return normalized switch
        {
            "none" => Strings.T("None"),
            "ringin" => Strings.T("Classic Ring"),
            "winzap" => Strings.T("WinZap Ring"),
            string ring when TryRingNumber(ring, out int number) => RingtoneLabel(number),
            _ => RingtoneLabel(1),
        };
    }

    private static string RingtoneLabel(int index) => index == 1
        ? Strings.T("Ring 1 (Default)")
        : Strings.F($"Ring {index}");

    private static bool TryRingNumber(string? key, out int number)
    {
        number = 0;
        return key is not null
            && key.StartsWith("ring-", StringComparison.Ordinal)
            && int.TryParse(key.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number is >= 1 and <= 10;
    }
}
