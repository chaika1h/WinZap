using System.Globalization;
using System.Text.RegularExpressions;

namespace WinZap;

internal static partial class Strings
{
    /// <summary>What the engine says, in English, of something that was done
    /// or wasn't (its "notice" and "error" events, a backup's outcome), as they
    /// are written there: a number stands for what changes, a name or a
    /// reason. One the engine says and that isn't here stays English.</summary>
    private static readonly string[] Sayings =
    [
        "A contact needs a name",
        "A group needs a name",
        "A poll needs a question and at least two options",
        "About not changed: {0}",
        "An event needs a name",
        "Another WhatsApp Web session replaced this one",
        "Answer not sent: {0}",
        "Backup password cannot be empty.",
        "Chat not cleared on the phone: {0}",
        "Chat not deleted on the phone: {0}",
        "Contact not saved on the phone: {0}",
        "Contact not sent: {0}",
        "Could not change the archive: {0}",
        "Could not change the list: {0}",
        "Could not change the lock: {0}",
        "Could not change the mute: {0}",
        "Could not change the pin: {0}",
        "Could not clear media cache: {0}",
        "Could not compact database: {0}",
        "Could not create backup folder: {0}",
        "Could not delete the list: {0}",
        "Could not draw the pairing code",
        "Could not export archive snapshot: {0}",
        "Could not make the list: {0}",
        "Could not open the session: {0}",
        "Could not read backup file: {0}",
        "Could not read the chat: {0}",
        "Could not read the chats: {0}",
        "Could not read the thread: {0}",
        "Could not rename the list: {0}",
        "Could not restore archive backup: {0}",
        "Could not save backup file: {0}",
        "Could not start WhatsApp: {0}",
        "Could not write backup file: {0}",
        "Couldn't add +{0}: their privacy settings may only allow an invite",
        "Couldn't add the groups: {0}",
        "Couldn't add to the call: {0}",
        "Couldn't ask your phone for older messages: {0}",
        "Couldn't block: {0}",
        "Couldn't change approval setting: {0}",
        "Couldn't change raised hand: {0}",
        "Couldn't change {0} in this group: {1}",
        "Couldn't create the community: {0}",
        "Couldn't create the group: {0}",
        "Couldn't exit the community: {0}",
        "Couldn't get the invite link: {0}",
        "Couldn't join the group: {0}",
        "Couldn't leave the group: {0}",
        "Couldn't ring them again: {0}",
        "Couldn't unblock: {0}",
        "Couldn't update join request: {0}",
        "Couldn't update waiting room: {0}",
        "Delete not sent: {0}",
        "Disappearing messages not changed: {0}",
        "Event not sent: {0}",
        "Group added to the community",
        "Group description not changed: {0}",
        "Group icon removed",
        "Group icon updated",
        "Group name not changed: {0}",
        "Group not created: {0}",
        "Group picture not changed: {0}",
        "Group setting not changed: {0}",
        "Keep not sent: {0}",
        "Link previews not changed: {0}",
        "Linked. Loading your chats",
        "Location coordinates are out of range",
        "Location not sent: {0}",
        "Media not loaded: {0}",
        "Member tag not saved: {0}",
        "Member tag removed",
        "Member tag saved",
        "Members not added: {0}",
        "Message not edited: {0}",
        "Message not forwarded: {0}",
        "Message not sent: {0}",
        "Name not changed: {0}",
        "Not connected to WhatsApp",
        "Not marked on the phone: {0}",
        "Not sent: {0}",
        "Picture not changed: {0}",
        "Picture not read: {0}",
        "Pin not sent: {0}",
        "Poll not sent: {0}",
        "Privacy not changed: {0}",
        "Reaction not sent: {0}",
        "Report not sent: {0}",
        "Reported to group admins",
        "Request approved",
        "Request declined",
        "Search failed: {0}",
        "Star not saved: {0}",
        "Sticker not sent: {0}",
        "That button can't be answered here",
        "That GIF can't be sent again",
        "That isn't a phone number",
        "That message isn't here any more",
        "That sticker can't be sent",
        "That sticker can't be sent again",
        "That sticker isn't on this computer any more",
        "The WhatsApp engine stopped after a bug. Restart WinZap; details are in engine-crash.log.",
        "There is nothing in this chat to report",
        "This backup file is damaged.",
        "This chat has no usable WhatsApp id",
        "This event can't be answered here",
        "This file is not a valid WinZap backup.",
        "This message can't be edited",
        "This message can't be forwarded yet",
        "This poll can't be voted in here",
        "Timer not changed: {0}",
        "Unsupported backup version ({0}).",
        "Use at least {0} characters.",
        "Username not looked up: {0}",
        "Vote not sent: {0}",
        "WhatsApp didn't add {0} of the groups",
        "WhatsApp didn't let you change {0} in this group",
        "WhatsApp has temporarily blocked this account ({0})",
        "WhatsApp rejected this version of the app",
        "WinZap hit a bug ({0} at {1}). Details are in engine-crash.log.",
        "Wrong backup password or damaged backup file.",
        "{0} groups added to the community",
        "{0} is no longer an admin",
        "{0} is now an admin",
        "{0} removed",
    ];

    private static (Regex Heard, string Shape)[]? _sayings;

    /// <summary>One of them in the language in use, with its names and reasons
    /// as they were.</summary>
    public static string Said(string text)
    {
        if (_table is null || text.Length == 0)
        {
            return text;
        }
        if (_table.TryGetValue(text, out string? words))
        {
            return words;
        }
        _sayings ??= Sayings.Where(shape => shape.Contains("{0}", StringComparison.Ordinal))
            .Select(shape => (new Regex("^" + Regex.Escape(shape).Replace("\\{0}", "(.+?)").Replace("\\{1}", "(.+)") + "$",
                RegexOptions.Singleline | RegexOptions.CultureInvariant), shape))
            .ToArray();
        foreach ((Regex heard, string shape) in _sayings)
        {
            if (_table.TryGetValue(shape, out string? told) && heard.Match(text) is { Success: true } match)
            {
                return string.Format(CultureInfo.CurrentCulture, told, match.Groups.Values.Skip(1).Select(group => (object)group.Value).ToArray());
            }
        }
        return text;
    }
}
