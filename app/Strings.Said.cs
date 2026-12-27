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
        "An event needs a name",
        "Another WhatsApp Web session replaced this one",
        "Couldn't add +{0}: their privacy settings may only allow an invite",
        "Couldn't add the groups: {0}",
        "Couldn't add the members: {0}",
        "Couldn't add to the call: {0}",
        "Couldn't answer the join request: {0}",
        "Couldn't archive or unarchive the chat: {0}",
        "Couldn't ask your phone for older messages: {0}",
        "Couldn't block: {0}",
        "Couldn't change disappearing messages: {0}",
        "Couldn't change link previews: {0}",
        "Couldn't change the approval setting: {0}",
        "Couldn't change the group description: {0}",
        "Couldn't change the group name: {0}",
        "Couldn't change the group picture: {0}",
        "Couldn't change the group setting: {0}",
        "Couldn't change the list: {0}",
        "Couldn't change the picture: {0}",
        "Couldn't change the privacy setting: {0}",
        "Couldn't change the timer: {0}",
        "Couldn't change your About: {0}",
        "Couldn't change your name: {0}",
        "Couldn't change {0} in this group: {1}",
        "Couldn't clear the chat on your phone: {0}",
        "Couldn't compact the message archive: {0}",
        "Couldn't copy the message archive: {0}",
        "Couldn't create the backup folder: {0}",
        "Couldn't create the community: {0}",
        "Couldn't create the group: {0}",
        "Couldn't create the list: {0}",
        "Couldn't delete the chat on your phone: {0}",
        "Couldn't delete the downloaded media: {0}",
        "Couldn't delete the list: {0}",
        "Couldn't delete the message: {0}",
        "Couldn't draw the pairing code",
        "Couldn't edit the message: {0}",
        "Couldn't exit the community: {0}",
        "Couldn't forward the message: {0}",
        "Couldn't get the invite link: {0}",
        "Couldn't join the group: {0}",
        "Couldn't keep or unkeep the message: {0}",
        "Couldn't leave the group: {0}",
        "Couldn't load the media: {0}",
        "Couldn't lock or unlock the chat: {0}",
        "Couldn't look up the username: {0}",
        "Couldn't mark the chat on your phone: {0}",
        "Couldn't mute or unmute the chat: {0}",
        "Couldn't open the session: {0}",
        "Couldn't pin or unpin the chat: {0}",
        "Couldn't pin or unpin the message: {0}",
        "Couldn't raise or lower your hand: {0}",
        "Couldn't read the backup file: {0}",
        "Couldn't read the chat: {0}",
        "Couldn't read the chats: {0}",
        "Couldn't read the picture: {0}",
        "Couldn't read the thread: {0}",
        "Couldn't rename the list: {0}",
        "Couldn't restore the backup: {0}",
        "Couldn't ring them again: {0}",
        "Couldn't save the backup file: {0}",
        "Couldn't save the contact on your phone: {0}",
        "Couldn't save the member tag: {0}",
        "Couldn't send it: {0}",
        "Couldn't send the answer: {0}",
        "Couldn't send the contact: {0}",
        "Couldn't send the event: {0}",
        "Couldn't send the location: {0}",
        "Couldn't send the message: {0}",
        "Couldn't send the poll: {0}",
        "Couldn't send the reaction: {0}",
        "Couldn't send the report: {0}",
        "Couldn't send the sticker: {0}",
        "Couldn't send the vote: {0}",
        "Couldn't star or unstar the message: {0}",
        "Couldn't start WhatsApp: {0}",
        "Couldn't unblock: {0}",
        "Couldn't update the waiting room: {0}",
        "Couldn't write the backup file: {0}",
        "Group added to the community",
        "Group icon removed",
        "Group icon updated",
        "Linked. Loading your chats",
        "Location coordinates are out of range",
        "Member tag removed",
        "Member tag saved",
        "Not connected to WhatsApp",
        "Reported to group admins",
        "Request approved",
        "Request declined",
        "Search failed: {0}",
        "That button can't be used here",
        "That GIF can't be sent again",
        "That isn't a phone number",
        "That message isn't here anymore",
        "That sticker can't be sent again",
        "That sticker can't be sent",
        "That sticker isn't on this computer anymore",
        "The backup password can't be empty.",
        "The WhatsApp engine stopped after a bug. Restart WinZap; details are in engine-crash.log.",
        "There is nothing in this chat to report",
        "This backup file is damaged.",
        "This chat has no usable WhatsApp ID",
        "This file is not a valid WinZap backup.",
        "This message can't be edited",
        "This message can't be forwarded yet",
        "Unsupported backup version ({0}).",
        "Use at least {0} characters.",
        "WhatsApp didn't add {0} of the groups",
        "WhatsApp didn't let you change {0} in this group",
        "WhatsApp has temporarily blocked this account ({0})",
        "WhatsApp rejected this version of the app",
        "WinZap hit a bug ({0} at {1}). Details are in engine-crash.log.",
        "Wrong backup password or damaged backup file.",
        "You can't respond to this event here",
        "You can't vote in this poll here",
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
