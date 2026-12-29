namespace WinZap;

/// <summary>
/// The app's words are English in the code; here are only those that need
/// another one beside a number that can be 1 ("1 member"), written as the
/// translations are (Strings.Counts.cs).
/// </summary>
internal static partial class Strings
{
    private static readonly Dictionary<string, string> English = new()
    {
        ["Group · {0} members"] = "Group · {0} {0:member|members}",
        ["{0} members"] = "{0} {0:member|members}",
        ["{0} · {1} members"] = "{0} · {1} {1:member|members}",
        ["Community · {0} groups"] = "Community · {0} {0:group|groups}",
        ["{0} more groups"] = "{0} more {0:group|groups}",
        ["{0} more people"] = "{0} more {0:person|people}",
        ["{0} more chats"] = "{0} more {0:chat|chats}",
        ["{0} more files"] = "{0} more {0:file|files}",
        ["{0} people"] = "{0} {0:person|people}",
        ["{0} people excluded"] = "{0} {0:person|people} excluded",
        ["{0} people are excluded"] = "{0} {0:person is|people are} excluded",
        ["Notifies {0} people"] = "Notifies {0} {0:person|people}",
        ["{0} and {1} others want to join"] = "{0} and {1} {1:other|others} want to join",
        ["{0} and {1} other contacts"] = "{0} and {1} other {1:contact|contacts}",
        ["{0} photos and videos"] = "{0} {0:photo or video|photos and videos}",
        ["{0} / {1} messages"] = "{0} / {1} {1:message|messages}",
        ["Try again in {0} seconds"] = "Try again in {0} {0:second|seconds}",
        ["{0} days"] = "{0} {0:day|days}",
        ["{0} hours"] = "{0} {0:hour|hours}",
        ["{0} bytes"] = "{0} {0:byte|bytes}",
        ["with {0:N0} downloaded files"] = "with {0:N0} downloaded {0:file|files}",
        ["Export canceled after {0} files."] = "Export canceled after {0} {0:file|files}.",
        ["Exported {0} files"] = "Exported {0} {0:file|files}",
        ["Exported {0} files ({1} skipped)"] = "Exported {0} {0:file|files} ({1} skipped)",
        ["Backup saved ({0:N0} messages across {1:N0} chats)."] = "Backup saved ({0:N0} {0:message|messages} across {1:N0} {1:chat|chats}).",
        ["Restored {0:N0} messages across {1:N0} chats."] = "Restored {0:N0} {0:message|messages} across {1:N0} {1:chat|chats}.",
        ["You'll exit the community and the {0} groups you're in. Only community admins will be told."] = "You'll exit the community and the {0} {0:group|groups} you're in. Only community admins will be told.",
        ["{0} products · {1} pieces"] = "{0} {0:product|products} · {1} {1:piece|pieces}",
    };
}
