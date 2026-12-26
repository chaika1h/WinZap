using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// A narrow window (snapped to a side of the screen), as WhatsApp's: too
/// narrow for the chat list and the open chat side by side, it shows one at
/// a time. The list fills the window; a chat opened from it fills the window
/// instead, with a back arrow in its header to the list. Wide again, they
/// are side by side as before.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The chat header's back arrow, shown only when narrow.</summary>
    private Button? _chatBack;

    /// <summary>Whether the list and the chat are shown one at a time.</summary>
    private bool _narrow;

    /// <summary>Narrower than the list's least width and the chat's least
    /// room beside it.</summary>
    private bool TooNarrowForBoth =>
        Root.ActualWidth > 0 && Root.ActualWidth - _nav.CompactPaneLength < MinListWidth + MinBeside;

    /// <summary>Sets out the Chats section for the window's width and whether
    /// a chat is open.</summary>
    private void ApplyNarrowLayout()
    {
        if (ChatView.ColumnDefinitions.Count < 2)
        {
            return;
        }
        bool narrow = TooNarrowForBoth;
        bool chatOpen = narrow && _open is not null;
        // Communities has its own list there, and a page of its own beside it.
        bool communities = _listMode == "communities" && _communityPane is not null;
        bool chatShown = chatOpen || (narrow && communities && _communityPagePicked);
        ColumnDefinition list = ChatView.ColumnDefinitions[0];
        ColumnDefinition chat = ChatView.ColumnDefinitions[1];
        if (!narrow)
        {
            if (_narrow)
            {
                list.Width = new GridLength(_listShown);
                chat.Width = new GridLength(1, GridUnitType.Star);
                ChatListPane.Visibility = Visibility.Visible;
                ChatColumn.Visibility = Visibility.Visible;
            }
        }
        else if (chatShown)
        {
            list.Width = new GridLength(0);
            chat.Width = new GridLength(1, GridUnitType.Star);
            ChatListPane.Visibility = Visibility.Collapsed;
            ChatColumn.Visibility = Visibility.Visible;
        }
        else
        {
            list.Width = new GridLength(1, GridUnitType.Star);
            chat.Width = new GridLength(0);
            ChatListPane.Visibility = Visibility.Visible;
            ChatColumn.Visibility = Visibility.Collapsed;
        }
        // Starred messages has the list's place while open.
        if (_starredPageOpen)
        {
            ChatListPane.Visibility = Visibility.Collapsed;
        }
        if (communities && (narrow || _narrow))
        {
            _communityPane!.Visibility = chatShown ? Visibility.Collapsed : Visibility.Visible;
            ChatListPane.Visibility = Visibility.Collapsed;
        }
        if (_communityPageBack is not null)
        {
            _communityPageBack.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        }
        _narrow = narrow;
        // The resizing edge means nothing with one pane.
        foreach (Border grip in _listGrips)
        {
            if (ReferenceEquals(grip.Parent, ChatView))
            {
                grip.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        if (_chatBack is not null)
        {
            _chatBack.Visibility = chatOpen ? Visibility.Visible : Visibility.Collapsed;
            ChatHeader.Padding = new Thickness(chatOpen ? 4 : 16, 8, 8, 8);
        }
        LayOutSettings();
    }

    /// <summary>The back arrow: the chat closes and the list shows again.</summary>
    private void BackToChatList()
    {
        // Unselected, so picking the same chat again opens it.
        ChatList.SelectedItem = null;
        CloseChat();
    }
}
