namespace WinZap;

/// <summary>
/// Chats opened lately stay in memory as they were left: going back to one
/// shows it at once, without asking the engine and waiting, and the engine's
/// newest messages then only put in what changed meanwhile (new messages,
/// ticks, reactions). Their
/// pictures are let go with the others far from the screen
/// (MainWindow.Memory.cs), so keeping them costs little.
/// </summary>
public sealed partial class MainWindow
{
    private const int ChatsKept = 8;

    /// <summary>How many of a chat's newest messages are kept.</summary>
    private const int MessagesKept = 160;

    private sealed record KeptChat(List<MessageItem> Messages, bool MoreOlder);

    private readonly Dictionary<string, KeptChat> _keptChats = new();
    private readonly LinkedList<string> _keptOrder = new();

    /// <summary>The open chat is left: kept as it is, unless it shows an
    /// older stretch (it opens at its end again).</summary>
    private void KeepChat()
    {
        if (_open is null)
        {
            return;
        }
        _unreadTimer?.Stop();
        string id = _open.Id;
        ForgetChat(id);
        // Nor one left before its messages came (only what arrived meanwhile).
        if (_rowsHeld || _moreNewer || _jumpTo is not null || Messages.Count == 0)
        {
            return;
        }
        int skip = Math.Max(0, Messages.Count - MessagesKept);
        _keptChats[id] = new KeptChat(Messages.Skip(skip).ToList(), _moreOlder || skip > 0);
        _keptOrder.AddLast(id);
        while (_keptOrder.Count > ChatsKept && _keptOrder.First is LinkedListNode<string> oldest)
        {
            _keptChats.Remove(oldest.Value);
            _keptOrder.RemoveFirst();
        }
    }

    private void ForgetChat(string id)
    {
        if (_keptChats.Remove(id))
        {
            _keptOrder.Remove(id);
        }
    }

    /// <summary>A kept chat, taken out to be shown.</summary>
    private KeptChat? TakeKeptChat(string id)
    {
        if (!_keptChats.TryGetValue(id, out KeptChat? kept))
        {
            return null;
        }
        ForgetChat(id);
        // Read when it was left: the unread pill doesn't come back with it.
        // (Taken off here, not then: its rows are in sight a moment longer.)
        foreach (MessageItem message in kept.Messages)
        {
            message.UnreadAbove = "";
            message.UnreadFading = false;
        }
        return kept;
    }

    /// <summary>A message deleted in a kept chat (for everyone: its
    /// <paramref name="revoked"/> line takes its place; for us: it goes), so
    /// it isn't there when the chat is opened again.</summary>
    private void KeptChatDeleted(string chat, string id, string? revoked)
    {
        if (!_keptChats.TryGetValue(chat, out KeptChat? kept))
        {
            return;
        }
        int index = kept.Messages.FindIndex(message => message.Id == id);
        if (index < 0)
        {
            return;
        }
        if (revoked is null)
        {
            kept.Messages.RemoveAt(index);
        }
        else
        {
            kept.Messages[index] = MessageItem.RevokedCopy(kept.Messages[index], revoked);
        }
    }

    /// <summary>A message for a chat that isn't open: a kept one takes it,
    /// so it is there when the chat is opened again.</summary>
    private void KeptChatMessage(string chat, System.Text.Json.JsonElement json)
    {
        if (!_keptChats.TryGetValue(chat, out KeptChat? kept))
        {
            return;
        }
        string id = json.GetProperty("id").GetString() ?? "";
        int existingIndex = kept.Messages.FindIndex(message =>
            message.Id == id || (message.IsAlbum && message.AlbumItems.Any(child => child.Id == id)));
        if (existingIndex >= 0)
        {
            MessageItem existing = kept.Messages[existingIndex];
            if (existing.Id == id)
            {
                if (existing.Pending && !existing.Refresh(json))
                {
                    MessageItem confirmed = MessageItem.From(json, chat.EndsWith("@g.us", StringComparison.Ordinal), lazy: true);
                    confirmed.ShowSender = existing.ShowSender;
                    kept.Messages[existingIndex] = confirmed;
                }
            }
            else if (existing.IsAlbum)
            {
                MessageItem? child = existing.AlbumItems.FirstOrDefault(item => item.Id == id);
                if (child is not null && child.Pending)
                {
                    child.Refresh(json);
                }
            }
            return;
        }
        kept.Messages.Add(MessageItem.From(json, chat.EndsWith("@g.us", StringComparison.Ordinal), lazy: true));
        if (kept.Messages.Count > MessagesKept)
        {
            kept.Messages.RemoveAt(0);
            _keptChats[chat] = kept with { MoreOlder = true };
        }
    }

    /// <summary>Cached messages matching a media event in a chat kept in memory.</summary>
    private IEnumerable<MessageItem> KeptChatItems(string chat, string id)
    {
        if (!_keptChats.TryGetValue(chat, out KeptChat? kept))
        {
            yield break;
        }
        foreach (MessageItem message in kept.Messages)
        {
            if (message.Id == id)
            {
                yield return message;
            }
            else if (message.IsAlbum)
            {
                foreach (MessageItem child in message.AlbumItems)
                {
                    if (child.Id == id)
                    {
                        yield return child;
                    }
                }
            }
        }
    }
}
