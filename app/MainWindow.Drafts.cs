namespace WinZap;

/// <summary>
/// Drafts, as WhatsApp's: what is typed in a chat and not sent stays with
/// that chat when another opens (its "@" mentions too), comes back into the
/// box when it opens again, and shows in the chat list meanwhile as
/// "Draft: …"; kept when WinZap closes. Before, the box kept its words
/// whichever chat opened, so they could go to the wrong one.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The open chat is left: what is in the box becomes its draft
    /// (or its draft goes, when the box is empty). Not an edit's words.</summary>
    private void LeaveDraft()
    {
        if (_open is null || _editing is not null)
        {
            return;
        }
        string id = _open.Id;
        string text = Composer.Text;
        bool had = _settings.Drafts.ContainsKey(id);
        if (text.Trim().Length == 0)
        {
            _settings.Drafts.Remove(id);
            _settings.DraftMentions.Remove(id);
            if (!had)
            {
                return;
            }
        }
        else
        {
            _settings.Drafts[id] = text;
            _settings.DraftMentions[id] = _composeMentions.Select(mention => mention.Label + "\u0001" + mention.Id).ToList();
        }
        _settings.Save();
        _open.Draft = _settings.Drafts.GetValueOrDefault(id, "");
    }

    /// <summary>A chat opens: its draft comes back into the box (an empty box
    /// when it has none), and leaves the chat list.</summary>
    private void TakeDraft(ChatItem chat)
    {
        string text = _settings.Drafts.GetValueOrDefault(chat.Id, "");
        _composerPlaced = text;
        Composer.Text = text;
        Composer.SelectionStart = text.Length;
        _composeMentions.Clear();
        if (_settings.DraftMentions.TryGetValue(chat.Id, out List<string>? mentions))
        {
            foreach (string mention in mentions)
            {
                string[] parts = mention.Split('\u0001');
                if (parts.Length == 2)
                {
                    _composeMentions.Add((parts[0], parts[1]));
                }
            }
        }
        chat.Draft = "";
    }

    /// <summary>Logged out: what was typed, looked for and chosen for a chat
    /// isn't the next account's. Quick replies stay: they were written here,
    /// for any chat, and are kept nowhere else.</summary>
    private void ClearWordsOnLogout()
    {
        _settings.Drafts.Clear();
        _settings.DraftMentions.Clear();
        _settings.FindWords.Clear();
        _settings.RecentSearches.Clear();
        _settings.ChatThemes.Clear();
        _settings.SilentChats.Clear();
        _settings.TranscribedChats.Clear();
        _settings.UntranscribedChats.Clear();
        _settings.FoldedCommunities.Clear();
        _settings.DismissedDescriptions.Clear();
        _settings.CallsSeenAt = 0;
        _settings.CallsLetGo.Clear();
        _settings.Save();
    }

    /// <summary>Sent: the chat's draft is done with.</summary>
    private void DropDraft(string chat)
    {
        bool had = _settings.Drafts.Remove(chat);
        had |= _settings.DraftMentions.Remove(chat);
        if (had)
        {
            _settings.Save();
        }
    }

    /// <summary>The chat list (re)made: each chat but the open one shows its draft.</summary>
    private void ShowDrafts()
    {
        foreach (ChatItem chat in _allChats)
        {
            chat.Draft = ReferenceEquals(chat, _open) || chat.Id == _open?.Id ? "" : _settings.Drafts.GetValueOrDefault(chat.Id, "");
        }
    }
}
