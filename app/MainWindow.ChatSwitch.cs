using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// From one chat to the next without an empty chat between them. The list
/// shows <see cref="ShownMessages"/>, which follow <see cref="Messages"/>:
/// opening a chat, the messages are the new chat's at once, but the rows of
/// the one being left stay in sight until the new ones are here, then all
/// change in one go.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The rows in the list: the open chat's messages, or for a
    /// moment still those of the chat just left (<see cref="_rowsHeld"/>).</summary>
    public ObservableCollection<MessageItem> ShownMessages { get; } = new();

    /// <summary>The list still shows the chat being left. Where its rows
    /// stand says nothing about the open chat's messages.</summary>
    private bool _rowsHeld;

    /// <summary>The longest the chat being left stays in sight, its messages
    /// under another chat's name, should the engine take its time.</summary>
    private const double HoldMs = 250;

    /// <summary>The chat on screen is being left: its rows stay until
    /// <see cref="ShowRows"/>, only to look at.</summary>
    private void HoldRows()
    {
        _rowsHeld = true;
        MessageList.IsHitTestVisible = false;
    }

    /// <summary>The open chat's messages in the list, in place of the ones
    /// held. With their days and the chat's own colours already, not a frame
    /// later, which changed the rows' heights under way.</summary>
    private void ShowRows()
    {
        if (!_rowsHeld)
        {
            return;
        }
        _rowsHeld = false;
        MessageList.IsHitTestVisible = true;
        if (_hiddenFor >= 0)
        {
            // Out of sight until they sit at the newest message.
            MessageList.Opacity = 0;
        }
        UpdateDays();
        ApplyChatTheme();
        SettleTypingRoom();
        StopRowSlide();
        GifPlayer.LetGo();
        FollowingRows.CatchUp(ShownMessages, Messages);
        InvalidateNearRows();
        RestartSettling();
    }

    /// <summary>The rows just put in, laid out right now rather than at the
    /// next frame, and shown if they are at their end already: the chat left
    /// is still on screen meanwhile, so nothing empty is seen. Otherwise
    /// <see cref="SettleTick"/> goes on with it, frame by frame.</summary>
    private void SettleNow()
    {
        if (!_settling || _rowsHeld || _hiddenFor != _settleFor || _jumpTo is not null || _openingToJump || Messages.Count == 0
            || _messageScroll is not ScrollViewer scroll || MessageList.ItemsPanelRoot is not ItemsStackPanel panel)
        {
            return;
        }
        for (int pass = 0; pass < 3; pass++)
        {
            MessageList.UpdateLayout();
            if (RowsAtEnd(scroll, panel) is not null)
            {
                StopSettling();
                ShowMessages(_settleFor);
                return;
            }
            KeepAtEnd(scroll);
        }
    }

    /// <summary>Where the first row on screen and the last one of all stand,
    /// when the list is at its end, the last row's foot at the bottom of it;
    /// null when it isn't there yet.</summary>
    private (int First, double FirstTop, double LastTop)? RowsAtEnd(ScrollViewer scroll, ItemsStackPanel panel)
    {
        int last = Messages.Count - 1;
        // Not past its end either: it can stand where a longer chat before
        // it was read, this one's rows then all above the screen.
        if (last < 0 || panel.LastVisibleIndex < last || Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset) > 1
            || MessageList.ContainerFromIndex(last) is not ListViewItem { ActualHeight: > 0 } lastRow
            || TopOf(lastRow) is not double lastTop)
        {
            return null;
        }
        double foot = lastTop + lastRow.ActualHeight;
        if (foot > scroll.ViewportHeight + 1 || foot < scroll.ViewportHeight - EndSlack - _typingRoom)
        {
            return null;
        }
        int first = Math.Clamp(panel.FirstVisibleIndex, 0, last);
        return MessageList.ContainerFromIndex(first) is ListViewItem firstRow && TopOf(firstRow) is double firstTop
            ? (first, firstTop, lastTop)
            : null;
    }
}
