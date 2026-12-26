using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Reactions: the chips under bubbles, who gave them, and giving our own from
/// the right-click menu, the media viewer, or the ☺ on the bar that shows
/// beside a bubble under the pointer (HoverBar.cs).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>WhatsApp's six quick reactions.</summary>
    private static readonly string[] QuickReactions = ["👍", "❤️", "😂", "😮", "😢", "🙏"];


    /// <summary>The containers the hover row listens to already.</summary>
    private readonly ConditionalWeakTable<ListViewItem, object> _hoverWired = new();

    /// <summary>Our reaction to a message; the same emoji again takes it back.</summary>
    private static void React(MessageItem message, string emoji) =>
        Engine.React(message.Chat, message.Id, message.MyReaction == emoji ? "" : emoji);

    private bool CanReact(MessageItem message) =>
        message.Chat != StatusChat;

    /// <summary>The "reactions" event.</summary>
    private void ReactionsArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        string id = json.GetProperty("id").GetString() ?? "";
        JsonElement reactions = json.GetProperty("reactions");
        foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id).Concat(ThreadCopies(chat, id)))
        {
            message.SetReactions(reactions);
        }
        ReactionDetailsChanged(chat, id);
    }

    /// <summary>The emoji row and "+" picker as a flyout, for the media viewer's button.</summary>
    private Flyout ReactFlyout(Func<MessageItem?> message)
    {
        var flyout = new Flyout();
        flyout.Opening += (_, _) =>
        {
            MessageItem? target = message();
            if (target is null)
            {
                flyout.Content = null;
                return;
            }
            flyout.Content = QuickRow(target, () => flyout.Hide(), QuickCell);
        };
        return flyout;
    }

    /// <summary>How wide each of the quick reactions is, where they aren't
    /// spread over a card.</summary>
    private const double QuickCell = 36;

    /// <summary>The quick reactions and "+", ours among them filled.</summary>
    /// <param name="cell">Each one's width; 0, all of them over the width there is.</param>
    /// <param name="opened">Told of the "+"'s own flyout as it opens.</param>
    private Grid QuickRow(MessageItem message, Action picked, double cell = 0, Action<Flyout>? opened = null)
    {
        var row = new Grid();
        void Add(Button button, string tip)
        {
            button.Height = 32;
            button.Padding = new Thickness(0);
            button.MinWidth = 0;
            button.BorderThickness = new Thickness(0);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            // Written on, the message box keeps the keyboard.
            button.AllowFocusOnInteraction = false;
            ToolTipService.SetToolTip(button, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
            Cursors.Hand(button);
            MenuHover(button);
            // An emoji: a round fill under it, not a row's.
            button.CornerRadius = new CornerRadius(16);
            Grid.SetColumn(button, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = cell > 0 ? new GridLength(cell) : new GridLength(1, GridUnitType.Star) });
            row.Children.Add(button);
        }
        foreach (string rawEmoji in QuickReactions)
        {
            string emoji = PreferredEmoji(rawEmoji);
            bool ours = message.MyReaction == emoji;
            var button = new Button
            {
                Content = new TextBlock { Text = emoji, FontSize = 18 },
                Background = ours ? Res<Brush>("SubtleFillColorTertiaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            Add(button, ours ? Strings.T("Remove your reaction") : Strings.F($"React {emoji}"));
            button.Click += (_, _) =>
            {
                React(message, emoji);
                picked();
            };
        }
        var more = new Button
        {
            Content = new FontIcon { Glyph = "\uE710", FontSize = 14 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        Add(more, Strings.T("More reactions"));
        more.Click += (_, _) => ShowMoreReactions(message, more, picked, opened);
        return row;
    }

    /// <summary>The element tagged <paramref name="tag"/> that holds
    /// <paramref name="source"/>, inside its bubble.</summary>
    private static FrameworkElement? Tagged(object source, string tag)
    {
        for (var node = source as DependencyObject; node is not null and not ListViewItem; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement element && element.Tag as string == tag)
            {
                return element;
            }
        }
        return null;
    }

    private static FrameworkElement? ReactionChip(object source) => Tagged(source, "reactions");

    // --- the bar that shows with the pointer over a message ----------------------
    // It is part of the bubble's own template, so it moves with it (HoverBar.cs).

    private MessageItem? _hovered;
    /// <summary>The message whose menu or ☺ flyout is open: its bar stays
    /// shown, while the others still follow the pointer.</summary>
    private MessageItem? _held;
    private Flyout? _heldFlyout;
    /// <summary>"menu" (the ⋯ or a right-click) or "react" (the ☺).</summary>
    private string _heldKind = "";
    /// <summary>The flyout last put away, and when: a press on the messages
    /// reaches them as the flyout goes.</summary>
    private (MessageItem Message, string Kind, long At)? _heldClosing;
    /// <summary>The flyout the last press on the messages put away.</summary>
    private (MessageItem Message, string Kind)? _pressClosed;

    private void WireReactionHover(ListViewItem container)
    {
        if (_hoverWired.TryGetValue(container, out _))
        {
            return;
        }
        _hoverWired.Add(container, new object());
        container.PointerEntered += (_, _) =>
        {
            if (!_selecting && !_rowsMoving && container.Content is MessageItem message)
            {
                SetHovered(message);
            }
        };
        container.PointerExited += (_, _) =>
        {
            if (ReferenceEquals(container.Content, _hovered))
            {
                SetHovered(null);
            }
        };
    }

    /// <summary>Where the pointer is over the messages, in the list; null
    /// away from them.</summary>
    private Windows.Foundation.Point? _pointerAt;

    /// <summary>A row says when the pointer comes to it, not that it is still
    /// there once a scroll has put its bar away: that is told here, by the
    /// next move on it or (HoverUnderPointer) once the list is at rest.</summary>
    private void FollowPointer()
    {
        MessageList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
        {
            if (args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch)
            {
                return;
            }
            _pointerAt = args.GetCurrentPoint(MessageList).Position;
            if (_hovered is null && !_rowsMoving)
            {
                HoverUnderPointer();
            }
        }), true);
        MessageList.PointerExited += (_, _) => _pointerAt = null;
        MessageList.PointerCanceled += (_, _) => _pointerAt = null;
    }

    // --- while the list moves -------------------------------------------------------
    //
    // Rows pass under a pointer that stays where it is. None of them gets a
    // bar, and which one is under it is looked for once, when the list is at
    // rest: a wheel's glide ends anew with every frame of it, and each time
    // all the rows on screen were asked where they are.

    /// <summary>Still for this long, the list is at rest.</summary>
    private const int RestMs = 100;

    private bool _rowsMoving;
    private long _rowsMovedAt;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _restTimer;

    private void RowsMoved()
    {
        _rowsMovedAt = Environment.TickCount64;
        if (_rowsMoving)
        {
            return;
        }
        _rowsMoving = true;
        HideReactBar();
        if (_restTimer is null)
        {
            _restTimer = DispatcherQueue.CreateTimer();
            _restTimer.Interval = TimeSpan.FromMilliseconds(RestMs / 2);
            _restTimer.Tick += (_, _) =>
            {
                if (_wheelAnimating || _manipulating || Environment.TickCount64 - _rowsMovedAt < RestMs)
                {
                    return;
                }
                _restTimer.Stop();
                _rowsMoving = false;
                ScrollWatch.Rested();
                HoverUnderPointer();
            };
        }
        _restTimer.Start();
    }

    private void HoverUnderPointer()
    {
        if (_selecting || _pointerAt is not { } at || MessageList.ItemsPanelRoot is not ItemsStackPanel rows || rows.FirstVisibleIndex < 0)
        {
            return;
        }
        for (int index = rows.FirstVisibleIndex; index <= rows.LastVisibleIndex; index++)
        {
            if (MessageList.ContainerFromIndex(index) is not ListViewItem { Content: MessageItem message } row)
            {
                continue;
            }
            double top = row.TransformToVisual(MessageList).TransformPoint(default).Y;
            if (at.Y >= top && at.Y < top + row.ActualHeight)
            {
                SetHovered(message);
                return;
            }
        }
    }

    private void SetHovered(MessageItem? message)
    {
        if (ReferenceEquals(_hovered, message))
        {
            return;
        }
        if (_hovered is not null && !ReferenceEquals(_hovered, _held))
        {
            _hovered.Hovered = false;
        }
        _hovered = message;
        if (message is not null)
        {
            message.Hovered = true;
        }
    }

    /// <summary>A flyout from a message (its ⋯, its ☺, a right-click): the
    /// message keeps its bar while it is open. The pointer still reaches
    /// the other messages through the flyout's light-dismiss layer, as in
    /// WhatsApp: they show theirs on hover, and a click on another ⋯ (or a
    /// right-click) puts this one away and opens that message's.</summary>
    private void HoldHover(MessageItem message, Flyout flyout, string kind)
    {
        if (_held is not null && !ReferenceEquals(_held, message) && !ReferenceEquals(_held, _hovered))
        {
            _held.Hovered = false;
        }
        _held = message;
        _heldFlyout = flyout;
        _heldKind = kind;
        message.Hovered = true;
        flyout.OverlayInputPassThroughElement = MessageList;
        flyout.Closing += (_, _) => _heldClosing = (message, kind, Environment.TickCount64);
        flyout.Closed += (_, _) => ReleaseHover(flyout);
    }

    private void ReleaseHover(Flyout flyout)
    {
        // A newer message's flyout may already hold the buttons.
        if (!ReferenceEquals(_heldFlyout, flyout))
        {
            return;
        }
        MessageItem? held = _held;
        _held = null;
        _heldFlyout = null;
        if (held is not null && !ReferenceEquals(held, _hovered))
        {
            held.Hovered = false;
        }
    }

    /// <summary>Scrolling the chat puts a message's flyout away: it would
    /// otherwise stay where it was while its message moves on.</summary>
    private void CloseHeldFlyout() => _heldFlyout?.Hide();

    /// <summary>A press on the messages while a message's flyout is open, or
    /// as that same press puts it away: see PressOnlyClosedMenu.</summary>
    private void MessagePressed(object sender, PointerRoutedEventArgs args)
    {
        RecordTilePress(args);
        _pressClosed = _held is MessageItem held
            ? (held, _heldKind)
            : _heldClosing is { } closing && Environment.TickCount64 - closing.At < 300
                ? (closing.Message, closing.Kind)
                : null;
    }

    /// <summary>Whether a tap on the messages only put an open flyout away, as
    /// a click outside a menu does, and opens nothing (a picture, a link).
    /// Another message's ⋯ or ☺ still opens its own, and a bar's reply still
    /// answers; the ⋯ or ☺ whose flyout it was closes it, as a second click on WhatsApp's does.</summary>
    private bool PressOnlyClosedMenu(MessageItem message, string? part)
    {
        if (_pressClosed is not { } closed)
        {
            return false;
        }
        _pressClosed = null;
        if (part == "reply")
        {
            return false;
        }
        if (part is not ("menu" or "react"))
        {
            return true;
        }
        return ReferenceEquals(closed.Message, message) && closed.Kind == part;
    }

    /// <summary>Hides the bar (a scroll, another chat, the viewer).</summary>
    private void HideReactBar() => SetHovered(null);
}
