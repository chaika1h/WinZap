using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// What WinZap opens with, while no chat is open: a few things to start, and
/// what was left half done, to go back to: messages waiting for their time,
/// calls not returned, and drafts.
/// </summary>
public sealed partial class MainWindow
{
    private StartSide? _startSide;
    private WaitCard _waiting = null!;

    private void BuildStartSide()
    {
        _waiting = new WaitCard(Strings.T("Unfinished"));
        _startSide = new StartSide(_waiting.View,
            new InfoTile(FluentIcons.ChatAdd, Strings.T("New chat"), () => ShowNewChat(NewChatButton)),
            new InfoTile(FluentIcons.PeopleAdd, Strings.T("New group"), () => _ = NewGroupAsync()),
            new InfoTile(FluentIcons.Number, Strings.T("Text a number"), () => _ = MessageNumberAsync()),
            new InfoTile(FluentIcons.FileUp, Strings.T("Send a file"), () => _ = SendFileAsync()));
        ChatColumn.Children.Add(_startSide.View);
        // Shown with the empty text, in its place (the Communities section
        // has its own, and hears when that text comes and goes).
        EmptyText.Text = "";
        UpdateCommunityEmpty();
    }

    /// <summary>What was left unfinished, as it is now, while it is on screen.</summary>
    private void ShowWaiting()
    {
        const int most = 5;
        if (_startSide is not { View.Visibility: Visibility.Visible } side)
        {
            return;
        }
        List<ListRow> planned = _settings.ScheduledMessages
            .Where(message => !HiddenChat(message.ChatId))
            .OrderBy(message => message.SendAtUnix)
            .Select(message => WaitingChat("scheduled " + message.Id, message.ChatId, message.ChatName,
                Strings.F($"Will be sent {WhenNext(message.SendAtUnix)}: {Format.OneLine(AsTyped(message).Text)}")))
            .ToList();
        List<ListRow> calls = UnreturnedCalls().Select(theirs => MissedWaits(theirs, side, _waiting, () =>
        {
            if (theirs[0].People.Length == 0)
            {
                OpenChatById(theirs[0].Peer, CallTitle(theirs[0]));
                return;
            }
            Select("calls");
            ShowCallInfo(theirs[0], null);
        })).ToList();
        List<ListRow> drafts = _allChats
            .Where(chat => chat.Draft.Length > 0 && !HiddenChat(chat.Id))
            .OrderByDescending(chat => chat.LastTs)
            .Select(chat => WaitingChat("draft " + chat.Id, chat.Id, chat.Name, chat.DraftLabel + Format.OneLine(chat.Draft)))
            .ToList();
        // One of each in turn, for as long as there is room: with only one
        // kind of them, it has all of it.
        var kinds = new[] { planned, calls, drafts };
        var taken = new int[kinds.Length];
        for (int turn = 0, room = most; room > 0 && turn < most; turn++)
        {
            for (int kind = 0; kind < kinds.Length && room > 0; kind++)
            {
                if (turn < kinds[kind].Count)
                {
                    taken[kind]++;
                    room--;
                }
            }
        }
        _waiting.Show(kinds.SelectMany((kind, at) => kind.Take(taken[at])).ToList(), kinds.SelectMany(kind => kind).ToList());
    }

    private ListRow WaitingChat(string key, string id, string given, string line)
    {
        string name = CallName(id, given);
        return new ListRow(key, $"{name}\n{line}\n{PictureStamp(id)}",
            () => WaitRow(CallAvatar(id, name, InfoPieces.Face), name, line, null, () => OpenChatById(id, name)), name: name);
    }

    /// <summary>A time to come: the hour, and the day when it isn't today.</summary>
    /// <param name="within">In the middle of a line.</param>
    private static string WhenNext(long seconds, bool within = false)
    {
        string time = Format.Clock(seconds);
        DateTime day = Day(seconds);
        return day <= DateTime.Today ? time
            : day == DateTime.Today.AddDays(1) ? $"{(within ? Strings.Within(Strings.T("Tomorrow")) : Strings.T("Tomorrow"))} {time}"
            : $"{Format.ShortDay(seconds)} {time}";
    }

    /// <summary>Which chat, then which file: it goes there.</summary>
    private async Task SendFileAsync()
    {
        PersonRow? chat = await PickChatAsync(Strings.T("Send a file"), Strings.T("Click who to send it to, then choose the file"));
        if (chat is null)
        {
            return;
        }
        OpenChatById(chat.Id, chat.Name);
        if (_open?.Id == chat.Id)
        {
            await PickAsync(photos: false);
        }
    }
}
