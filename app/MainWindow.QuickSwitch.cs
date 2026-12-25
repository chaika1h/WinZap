using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// Instant keyboard-first Quick Chat Switcher (Ctrl+K): filters all chats and
/// groups by name or number with Up/Down/Enter navigation, in the window
/// people are picked in everywhere (<see cref="PeopleWindow"/>).
/// </summary>
public sealed partial class MainWindow
{
    private bool _quickSwitchOpen;

    private async Task ShowQuickSwitcherAsync()
    {
        if (_quickSwitchOpen || _locked || ChatView.Visibility != Visibility.Visible || _allChats.Count == 0)
        {
            return;
        }
        _quickSwitchOpen = true;
        try
        {
            PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
            {
                Title = Strings.T("Quick switch chat"),
                Hint = Strings.T("Jump to a chat or group…"),
                Many = false,
                Lit = true,
                Rows = query => MatchingChats(query)
                    .Select(chat => new PersonRow(chat.Id, chat.Name, chat.IsGroup, Under: chat.LastText, Verified: chat.Verified, Count: chat.Unread))
                    .ToList(),
            });
            if (answer is not null && _allChats.FirstOrDefault(chat => chat.Id == answer.People[0].Id) is ChatItem picked)
            {
                if (Chats.Contains(picked))
                {
                    ChatList.SelectedItem = picked;
                    ChatList.ScrollIntoView(picked);
                }
                OpenConversation(picked);
            }
        }
        finally
        {
            _quickSwitchOpen = false;
        }
    }

    /// <summary>The chats a word finds, the best match first; without one,
    /// all of them as they are in the list, the unread ones first.</summary>
    private IEnumerable<ChatItem> MatchingChats(string query)
    {
        IEnumerable<ChatItem> chats = _allChats.Where(chat => !chat.Locked);
        return query.Length > 0
            ? chats
                .Select(chat => (Chat: chat, Score: QuickMatchScore(chat, query)))
                .Where(pair => pair.Score > 0)
                .OrderByDescending(pair => pair.Score)
                .ThenByDescending(pair => pair.Chat.Pinned)
                .ThenByDescending(pair => pair.Chat.Unread > 0)
                .Select(pair => pair.Chat)
            : chats
                .OrderByDescending(chat => chat.Unread > 0)
                .ThenByDescending(chat => chat.Pinned);
    }

    private static int QuickMatchScore(ChatItem chat, string query)
    {
        if (chat.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }
        if (chat.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 80;
        }
        int idx = chat.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx > 0)
        {
            // Word-boundary match ranks above mid-word match.
            return char.IsWhiteSpace(chat.Name[idx - 1]) ? 65 : 45;
        }
        if (chat.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 25;
        }
        return 0;
    }
}
