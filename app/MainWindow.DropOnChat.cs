using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace WinZap;

/// <summary>
/// Files dropped on a chat in the list: that chat opens, with the files in
/// its send preview. Held at the list's top or bottom, the list goes on that
/// way, to the chats further along.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The row the files are over, lit as under the pointer (which
    /// tells no row of itself while something is dragged).</summary>
    private ListViewItem? _dropRow;
    /// <summary>Goes while the files are held at one of the list's ends.</summary>
    private DispatcherQueueTimer? _dropScroll;
    /// <summary>How high in the list they are.</summary>
    private double _dropAt;

    /// <summary>How near the list's top or bottom the list goes on.</summary>
    private const double DropEdge = 44;

    private void TakeDropsOnChats()
    {
        ChatList.AllowDrop = true;
        ChatList.DragOver += (_, args) =>
        {
            if (_selectingChats || !args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }
            _dropAt = args.GetPosition(ChatList).Y;
            LightDropRow();
            ScrollWhileDragged();
            if (_dropRow is not null && ChatList.ItemFromContainer(_dropRow) is ChatItem chat)
            {
                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = Strings.F($"Send to {chat.Name}");
            }
        };
        ChatList.DragLeave += (_, _) => LeaveDropRow();
        ChatList.Drop += async (_, args) =>
        {
            DragOperationDeferral deferral = args.GetDeferral();
            try
            {
                ChatItem? chat = _dropRow is null ? null : ChatList.ItemFromContainer(_dropRow) as ChatItem;
                LeaveDropRow();
                if (chat is null || _locked)
                {
                    return;
                }
                if (chat != _open)
                {
                    OpenChatById(chat.Id, chat.Name);
                    if (_open != chat)
                    {
                        OpenConversation(chat);
                    }
                }
                if (_open == chat)
                {
                    await TakeAsync(args.DataView);
                }
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    /// <summary>The row of a chat we may write in that the files are over is
    /// lit, and no other.</summary>
    private void LightDropRow()
    {
        ListViewItem? row = ChatRowAt(_dropAt);
        if (row is not null && (ChatList.ItemFromContainer(row) is not ChatItem chat || ComposerVisibilityFor(chat) != Visibility.Visible))
        {
            row = null;
        }
        if (row == _dropRow)
        {
            return;
        }
        Light(_dropRow, false);
        _dropRow = row;
        Light(row, true);

        static void Light(ListViewItem? row, bool on)
        {
            if (row is not null)
            {
                VisualStateManager.GoToState(row, row.IsSelected ? on ? "PointerOverSelected" : "Selected" : on ? "PointerOver" : "Normal", false);
            }
        }
    }

    private void LeaveDropRow()
    {
        _dropScroll?.Stop();
        _dropAt = -1;
        LightDropRow();
    }

    /// <summary>The row at this height of the list; null between two, or
    /// under the last.</summary>
    private ListViewItem? ChatRowAt(double height)
    {
        if (ChatList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0)
        {
            return null;
        }
        for (int i = panel.FirstVisibleIndex; i <= panel.LastVisibleIndex; i++)
        {
            if (ChatList.ContainerFromIndex(i) is ListViewItem row
                && height - row.TransformToVisual(ChatList).TransformPoint(default).Y is >= 0 and double into
                && into < row.ActualHeight)
            {
                return row;
            }
        }
        return null;
    }

    private void ScrollWhileDragged()
    {
        if (DropSpeed() == 0)
        {
            _dropScroll?.Stop();
            return;
        }
        if (_dropScroll is null)
        {
            _dropScroll = DispatcherQueue.CreateTimer();
            _dropScroll.Interval = TimeSpan.FromMilliseconds(16);
            _dropScroll.Tick += (timer, _) =>
            {
                double speed = DropSpeed();
                if (speed == 0 || _chatScroll is not ScrollViewer scroll)
                {
                    timer.Stop();
                    return;
                }
                scroll.ChangeView(null, scroll.VerticalOffset + speed, null, disableAnimation: true);
                LightDropRow();
            };
        }
        if (!_dropScroll.IsRunning)
        {
            _dropScroll.Start();
        }
    }

    /// <summary>Pixels a step, up or down; the nearer the end, the more.</summary>
    private double DropSpeed()
    {
        double below = ChatList.ActualHeight - _dropAt;
        return _dropAt < 0 ? 0
            : _dropAt < DropEdge ? -(DropEdge - _dropAt) / 3
            : below < DropEdge ? (DropEdge - Math.Max(0, below)) / 3
            : 0;
    }
}
