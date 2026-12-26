using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Where it is said that somebody types in the open chat, so that no message
/// is under it. At the chat's end the messages move up a line and the pill
/// (MainWindow.Typing.cs) stands in the room under them; what they sent then
/// takes that room, in the same go. Further up the chat's header says it, in
/// the place of the line under the name.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>What the list keeps clear under its last message anyway.</summary>
    private const double ListFoot = 8;

    /// <summary>The least room for the pill: its height, and the space that
    /// is under it over it too.</summary>
    private const double TypingRoomLeast = 40;

    /// <summary>How long the room stays once nobody types: who stops to think
    /// and goes on would have the chat going up and down.</summary>
    private const int TypingRoomKeptMs = 1500;

    /// <summary>The room there is now, and the one gone to.</summary>
    private double _typingRoom, _typingRoomTo;

    private double _typingRoomFrom;
    private long _typingRoomSince;
    private bool _typingRoomMoving;
    private DispatcherTimer? _typingRoomKept;

    /// <summary>Who types in the open chat, in words; empty for nobody.</summary>
    private string _typingText = "";

    /// <summary>The room for the pill, or none.</summary>
    /// <param name="still">At once: the chat opens so, or a message comes in
    /// its place.</param>
    private void MakeTypingRoom(bool wanted, bool still)
    {
        _typingRoomKept?.Stop();
        double room = 0;
        if (wanted && _typingPill is not null)
        {
            _typingPill.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            room = Math.Max(TypingRoomLeast, Math.Ceiling(_typingPill.DesiredSize.Height));
        }
        if (room == _typingRoomTo && (_typingRoomMoving ? !still : room == _typingRoom))
        {
            return;
        }
        _typingRoomTo = room;
        if (_rowsHeld)
        {
            // The rows of the chat just left are still on screen: it is for
            // those that come after them (ShowRows).
            StopTypingRoom();
            return;
        }
        // Out of sight, under what the reader is at, nothing is seen to move.
        if (still || !Motion.Enabled || !_stickToEnd || _moreNewer)
        {
            StopTypingRoom();
            GiveTypingRoom(room);
            return;
        }
        _typingRoomFrom = _typingRoom;
        _typingRoomSince = Stopwatch.GetTimestamp();
        if (!_typingRoomMoving)
        {
            _typingRoomMoving = true;
            CompositionTarget.Rendering += TypingRoomTick;
        }
    }

    /// <summary>The list, kept to its end, follows each step (ExtentChanged).</summary>
    private void TypingRoomTick(object? sender, object e)
    {
        double t = Math.Clamp(Stopwatch.GetElapsedTime(_typingRoomSince).TotalMilliseconds / Motion.Normal, 0, 1);
        if (t >= 1)
        {
            StopTypingRoom();
            GiveTypingRoom(_typingRoomTo);
            // It doesn't follow for a moment after the reader moved it.
            Ui.Later(700, ExtentChanged);
            return;
        }
        GiveTypingRoom(_typingRoomFrom + ((_typingRoomTo - _typingRoomFrom) * (1 - Math.Pow(1 - t, 3))));
    }

    private void StopTypingRoom()
    {
        if (_typingRoomMoving)
        {
            _typingRoomMoving = false;
            CompositionTarget.Rendering -= TypingRoomTick;
        }
    }

    private void GiveTypingRoom(double room)
    {
        if (room != _typingRoom)
        {
            _typingRoom = room;
            MessageList.Padding = new Thickness(ListFoot, ListFoot, ListFoot, ListFoot + room);
        }
    }

    /// <summary>The room the chat's rows, just put in, are to have.</summary>
    private void SettleTypingRoom()
    {
        if (!_typingRoomMoving)
        {
            GiveTypingRoom(_typingRoomTo);
        }
    }

    /// <summary>Nobody types any more: the room goes in a moment.</summary>
    private void LeaveTypingRoom()
    {
        if (_typingRoomTo == 0)
        {
            return;
        }
        if (_typingRoomKept is null)
        {
            _typingRoomKept = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TypingRoomKeptMs) };
            _typingRoomKept.Tick += (_, _) => MakeTypingRoom(wanted: false, still: false);
        }
        _typingRoomKept.Stop();
        _typingRoomKept.Start();
    }

    /// <summary>A message is about to be added at the end: it takes the room
    /// left by who typed, unless somebody else does.</summary>
    private void TakeTypingRoom()
    {
        if (_typingText.Length == 0)
        {
            MakeTypingRoom(wanted: false, still: true);
        }
    }

    /// <summary>The pill at the chat's end, the header's line further up. Asked
    /// again whenever the list moves.</summary>
    private void PlaceTyping(bool animate = true)
    {
        bool typing = _typingText.Length > 0;
        // (The header may not be made yet.)
        if (_communitySwitch is null || (!typing && !_typingShown && _headerTyping.Visibility == Visibility.Collapsed))
        {
            return;
        }
        // While the reader moves the list, to the point: a message is over
        // that place as soon as it leaves the end.
        bool here = typing && _stickToEnd && !_moreNewer
            && (!ReaderScrolling || _messageScroll is not ScrollViewer at || at.ScrollableHeight - at.VerticalOffset < ListFoot + 4);
        if (here && !_typingShown && _messageScroll is ScrollViewer scroll)
        {
            KeepAtEnd(scroll);
        }
        AnimateTypingBar(on: here, animate: animate);
        ShowHeaderTyping(typing && !here ? _typingText : "");
    }

    private void ShowHeaderTyping(string text)
    {
        bool on = text.Length > 0;
        if (on)
        {
            _headerTyping.Text = text;
        }
        if (on == (_headerTyping.Visibility == Visibility.Visible))
        {
            return;
        }
        _headerTyping.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _headerSubtitle.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        // In a community's chat that line is which community it is of.
        bool community = _open is ChatItem chat && CommunityOf(chat.Id).Length > 0;
        _communitySwitch.Visibility = community && !on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            Motion.FadeIn(_headerTyping);
        }
    }
}
