using Microsoft.UI.Xaml;
using Windows.Storage;

namespace WinZap;

/// <summary>
/// Handles files sent from Windows Explorer ("Send to -> WinZap"): opens a
/// chat picker (<see cref="PeopleWindow"/>) saying which files, switches to the
/// chosen chat, and drops them straight into the multi-item attachment preview
/// tray so the user can add captions, edit/crop photos, or send right away.
/// </summary>
public sealed partial class MainWindow
{
    private string[]? _sendFilesWaiting;
    private bool _sendToPickerOpen;

    /// <summary>Queues Explorer files to send once the chat list is loaded.</summary>
    public void SendFilesWhenReady(string[] paths)
    {
        if (paths.Length == 0)
        {
            return;
        }
        if (_allChats.Count == 0 || _locked)
        {
            _sendFilesWaiting = paths;
            return;
        }
        _sendFilesWaiting = null;
        _ = ShowSendToChatPickerAsync(paths);
    }

    private void RetryWaitingSendFiles()
    {
        if (_sendFilesWaiting is string[] files && _allChats.Count > 0 && !_locked)
        {
            _sendFilesWaiting = null;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = ShowSendToChatPickerAsync(files));
        }
    }

    private async Task ShowSendToChatPickerAsync(string[] paths)
    {
        if (_sendToPickerOpen || _locked)
        {
            return;
        }
        string[] existing = SendTo.FindFiles(paths);
        if (existing.Length == 0)
        {
            return;
        }
        _sendToPickerOpen = true;
        try
        {
            await HeadedDialog.NoneOpenAsync();
            if (_locked)
            {
                _sendFilesWaiting = existing;
                return;
            }
            string names = string.Join(", ", existing.Take(3).Select(Path.GetFileName))
                + (existing.Length > 3 ? "…" : "");
            string summary = existing.Length == 1
                ? Path.GetFileName(existing[0])
                : Strings.F($"{existing.Length} files: {names}");

            PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
            {
                Title = Strings.T("Send to chat"),
                Under = summary,
                Hint = Strings.T("Search a chat or group…"),
                Many = false,
                Lit = true,
                // The open chat first: it is the likeliest; skip read-only chats.
                Rows = query => (query.Length > 0
                        ? MatchingChats(query)
                        : MatchingChats(query).OrderByDescending(chat => _open is not null && chat.Id == _open.Id))
                    .Where(chat => ComposerVisibilityFor(chat) == Visibility.Visible)
                    .Select(ChatRow).ToList(),
            });
            if (_locked || answer is null || _allChats.FirstOrDefault(chat => chat.Id == answer.People[0].Id) is not ChatItem picked)
            {
                return;
            }

            OpenConversation(picked);
            var storageFiles = new List<StorageFile>(existing.Length);
            foreach (string path in existing)
            {
                try
                {
                    storageFiles.Add(await StorageFile.GetFileFromPathAsync(path));
                }
                catch (Exception error)
                {
                    CrashLog.Write("opening SendTo file", error);
                }
            }
            if (!_locked && storageFiles.Count > 0)
            {
                if (_open?.Id != picked.Id)
                {
                    OpenConversation(picked);
                }
                await SendFilesAsync(storageFiles, asPhotos: null);
            }
        }
        finally
        {
            _sendToPickerOpen = false;
        }
    }
}
