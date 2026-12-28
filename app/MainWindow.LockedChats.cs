using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// Locked chats, as WhatsApp's: kept out of the chat list, the counts, the
/// search and the pickers, and under Locked chats in the sidebar, which
/// opens with the app lock's PIN (WhatsApp asks for its secret code,
/// which stays on the phone). Their notifications say nothing of them.
/// Locking or unlocking one here does it on the phone too.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Locked chats shown, until WinZap locks or the list is left.</summary>
    private bool _lockedOpen;

    /// <summary>The locked chats' ids, for the checks made often.</summary>
    private HashSet<string> _lockedIds = new();

    /// <summary>Hidden from view: a locked chat while Locked chats is shut.</summary>
    private bool HiddenChat(string id) => !_lockedOpen && _lockedIds.Contains(id);

    /// <summary>The sidebar's Locked chats, only while a chat is locked; the
    /// list left when none is any more.</summary>
    private void ShowLockedEntry()
    {
        _lockedIds = _allChats.Where(chat => chat.Locked).Select(chat => chat.Id).ToHashSet();
        if (_navItems.TryGetValue("locked", out NavigationViewItem? item))
        {
            item.Visibility = _lockedIds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_lockedIds.Count == 0 && _listMode == "locked")
        {
            ShutLockedChats();
        }
    }

    /// <summary>Opens Locked chats once the PIN is given (straight
    /// away without an app lock), then <paramref name="then"/>, or the list.</summary>
    private async Task OpenLockedAsync(Action? then)
    {
        if (!_lockedOpen && AppLockOn && !await CheckPasswordAsync(Strings.T("Locked chats")))
        {
            return;
        }
        _lockedOpen = true;
        if (then is not null)
        {
            then();
            return;
        }
        Select("locked");
        ShowPage("locked");
    }

    /// <summary>Locked chats closed again (WinZap locked): back to Chats.</summary>
    private void ShutLockedChats()
    {
        _lockedOpen = false;
        if (_voiceFor is { } voice && _lockedIds.Contains(voice.Chat))
        {
            StopVoice(keepTime: true);
        }
        if (_noteFor is { } note && _lockedIds.Contains(note.Chat))
        {
            StopNote();
        }
        if (_soundFor is { } sound && _lockedIds.Contains(sound.Chat))
        {
            StopStickerSound();
        }
        if (_listMode == "locked")
        {
            Select("chats");
            ShowPage("chats");
        }
        else if (_open is not null && _lockedIds.Contains(_open.Id))
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }
    }

    private MenuFlyoutItem LockItem(ChatItem chat) => chat.Locked
        ? MenuItem(Strings.T("Unlock chat"), "", () => Engine.LockChat(chat.Id, false))
        : MenuItem(Strings.T("Lock chat"), "", () => _ = LockChatAsync(chat));

    /// <summary>Locks a chat. Without an app lock, says first that anyone at
    /// this computer could still open it, and how to stop that.</summary>
    private async Task LockChatAsync(ChatItem chat)
    {
        if (!AppLockOn)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = Theme.Current,
                Title = Strings.T("Lock this chat?"),
                Content = new TextBlock
                {
                    Text = Strings.T("It moves to Locked chats, on your phone too. Turn on App lock in Settings, Privacy to need a PIN to open it here."),
                    TextWrapping = TextWrapping.Wrap,
                    Width = 340,
                },
                PrimaryButtonText = Strings.T("Lock chat"),
                CloseButtonText = Strings.T("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await HeadedDialog.AskAsync(dialog) != ContentDialogResult.Primary)
            {
                return;
            }
        }
        // Out of sight at once, as WhatsApp's.
        if (_open?.Id == chat.Id && !_lockedOpen)
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }
        Engine.LockChat(chat.Id, true);
    }
}
