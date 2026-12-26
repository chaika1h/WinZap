using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Answering in a thread without leaving it: the chat's own kind of message
/// box along the thread pane's foot. It answers the message the thread started
/// from, or the one whose reply button was clicked, shown over the words as in
/// the chat, a cross going back to the thread. What it sends is an ordinary
/// WhatsApp reply, in the chat as any other; the thread shows it where it went.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The box, and what stands in its place where only admins write.</summary>
    private Border _threadCard = null!, _threadClosed = null!;
    private TextBox _threadBox = null!;
    private MentionPicker _threadMention = null!;
    private List<(string Label, string Id)> _threadMentions = [];
    /// <summary>The message being answered, over the words.</summary>
    private QuoteView _threadAnswer = null!;
    private Fold _threadAnswerFold = null!;
    private Button _threadAnswerNone = null!;
    /// <summary>The message a row's reply button chose; else the thread's start.</summary>
    private MessageItem? _threadReplyTo;
    /// <summary>A reply sent from the box: shown when it comes.</summary>
    private bool _threadFollowSent;
    /// <summary>What was typed in other threads and not sent, by the chat and
    /// the message each starts from; kept while WinZap runs.</summary>
    private readonly Dictionary<(string Chat, string Root), (string Text, List<(string Label, string Id)> Mentions, string Answers)> _threadDrafts = [];

    private bool ThreadCanWrite => _threadCard.Visibility == Visibility.Visible;

    private Grid BuildThreadFoot()
    {
        _threadBox = new TextBox
        {
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            MaxHeight = 120,
            PlaceholderText = Strings.T("Reply to the thread"),
        };
        WithoutFrame(_threadBox);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_threadBox, Strings.T("Reply to the thread"));
        _threadMention = new MentionPicker(this, _threadBox, () => _open?.Id == _threadChat ? _open : null, () => _threadWaiting ? null : _threadMentions);
        _threadBox.PreviewKeyDown += (_, args) =>
        {
            if (_threadMention.Key(args.Key))
            {
                args.Handled = true;
            }
            else if (args.Key == Windows.System.VirtualKey.Enter && EnterMeansSend())
            {
                args.Handled = true;
                SendInThread();
            }
        };
        Button emoji = null!;
        emoji = InfoPieces.Quiet(PanelIcons.Make(PanelIcons.Smile, 20), 34, Strings.T("Emoji"), () => OpenEmojiPickerFor(emoji, _threadBox));
        emoji.Width = 34;
        emoji.VerticalAlignment = VerticalAlignment.Bottom;
        var send = new Button
        {
            Style = Res<Style>("AccentButtonStyle"),
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(17),
            VerticalAlignment = VerticalAlignment.Bottom,
            AllowFocusOnInteraction = false,
            Content = new FontIcon { Glyph = "\uE724", FontSize = 16 },
        };
        InChatColour(send);
        ToolTipService.SetToolTip(send, Strings.T("Send"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(send, Strings.T("Send"));
        send.Click += (_, _) => SendInThread();
        var write = new Grid { ColumnSpacing = 2, Children = { emoji, _threadBox, send } };
        foreach (GridLength width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            write.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        Grid.SetColumn(_threadBox, 1);
        Grid.SetColumn(send, 2);

        _threadAnswer = new QuoteView(() => true);
        Cursors.Clickable(_threadAnswer.Root);
        _threadAnswer.Root.Tapped += (_, _) =>
        {
            if (ThreadTarget() is MessageItem answered)
            {
                JumpToMessage(answered.Id);
            }
        };
        _threadAnswerNone = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Reply to the thread"), () => AnswerInThread(null), 32, 32, 15);
        Grid answered = InfoPieces.TwoEnds(4, _threadAnswer.Root, _threadAnswerNone);
        answered.Margin = new Thickness(0, 0, 0, 4);
        _threadAnswerFold = new Fold(answered);

        // As the chat's own message box, on a solid ground: the pane may lie
        // on acrylic itself.
        _threadCard = new Border
        {
            Margin = new Thickness(10, 4, 10, 10),
            Padding = new Thickness(5, 3, 4, 3),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Res<Brush>("SolidBackgroundFillColorQuarternaryBrush"),
            BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush"),
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
            Child = new StackPanel { Children = { _threadAnswerFold.Room, write } },
        };
        TextBlock closed = InfoPieces.Words(Strings.T("Only admins can write in this group"), 13, second: true);
        closed.TextWrapping = TextWrapping.Wrap;
        closed.HorizontalAlignment = HorizontalAlignment.Center;
        _threadClosed = new Border
        {
            Padding = new Thickness(16, 12, 16, 14),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            Child = closed,
        };
        return new Grid { Children = { _threadCard, _threadClosed } };
    }

    /// <summary>Where the chat can't be written in (an announcement group),
    /// the thread can't be answered either.</summary>
    private void ShowThreadFoot()
    {
        _threadCard.Visibility = ComposerVisibilityFor(_open);
        _threadClosed.Visibility = ThreadCanWrite ? Visibility.Collapsed : Visibility.Visible;
        if (ThreadCanWrite)
        {
            _threadMention.Prepare();
        }
    }

    // --- what it answers --------------------------------------------------------------

    /// <summary>What an answer to the thread itself answers: its start, or
    /// the newest message when that was deleted.</summary>
    private MessageItem? ThreadTarget()
    {
        if (_threadReplyTo is not null)
        {
            return _threadReplyTo;
        }
        MessageItem? start = _threadItems.FirstOrDefault(item => item.Id == _threadRoot);
        return start is { IsRevoked: false } ? start : _threadItems.Where(item => !item.IsRevoked).MaxBy(item => item.Ts);
    }

    /// <summary>The thread came, or changed: the one chosen to answer, as it
    /// is now (none, once it was deleted), and what was typed here before.</summary>
    private void ThreadAnswerable(bool first)
    {
        if (first && _threadBox.Text.Length == 0 && _threadDrafts.TryGetValue((_threadChat, _threadRoot), out var left))
        {
            _threadMentions = left.Mentions;
            _threadBox.Text = left.Text;
            _threadBox.SelectionStart = left.Text.Length;
            _threadReplyTo = _threadItems.FirstOrDefault(item => item.Id == left.Answers);
        }
        _threadReplyTo = _threadReplyTo is MessageItem chosen ? _threadItems.FirstOrDefault(item => item.Id == chosen.Id && !item.IsRevoked) : null;
        ShowThreadAnswering(atOnce: first);
    }

    /// <summary>What the box answers, over the words when it isn't simply
    /// the thread.</summary>
    private void ShowThreadAnswering(bool atOnce = false)
    {
        MessageItem? target = ThreadTarget();
        if (target is null || (_threadReplyTo is null && target.Id == _threadRoot))
        {
            _threadAnswerFold.Close(atOnce);
            return;
        }
        SayReply(_threadAnswer, target, target.FromMe ? Strings.T("You") : ThreadWriter(target).Name);
        _threadAnswer.Colour(target.FromMe ? ChatAccent.Text : target.SenderBrush, Theme.Brush("TextFillColorSecondaryBrush"));
        // Back to the thread itself: not once its start is gone.
        _threadAnswerNone.Visibility = _threadReplyTo is not null ? Visibility.Visible : Visibility.Collapsed;
        _threadAnswerFold.Open(atOnce);
    }

    /// <summary>A row's reply button: the box answers that one.</summary>
    private void ReplyInThread(MessageItem item) => AnswerInThread(item.Id == _threadRoot ? null : item);

    private void AnswerInThread(MessageItem? item)
    {
        _threadReplyTo = item;
        ShowThreadAnswering();
        _threadBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Esc with the thread open: first the list of people, then the
    /// message chosen to answer; false once only the pane is left to close.</summary>
    private bool ThreadEscape()
    {
        if (_threadMention.Open)
        {
            _threadMention.Dismiss();
            return true;
        }
        if (_threadReplyTo is null)
        {
            return false;
        }
        AnswerInThread(null);
        return true;
    }

    // --- its words ----------------------------------------------------------------------

    private void EmptyThreadBox()
    {
        _threadBox.Text = "";
        _threadMentions = [];
        _threadReplyTo = null;
        _threadAnswerFold.Close(atOnce: true);
    }

    /// <summary>Another thread opens: what was typed in this one stays its own.</summary>
    private void LeaveThreadDraft()
    {
        if (_threadRoot.Length == 0)
        {
            return;
        }
        (string, string) thread = (_threadChat, _threadRoot);
        if (_threadBox.Text.Trim().Length == 0)
        {
            _threadDrafts.Remove(thread);
        }
        else
        {
            _threadDrafts[thread] = (_threadBox.Text, _threadMentions, _threadReplyTo?.Id ?? "");
        }
    }

    private void SendInThread()
    {
        string text = _threadBox.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0 || _locked || _threadWaiting || !ThreadCanWrite || _open is null || _open.Id != _threadChat || ThreadTarget() is not MessageItem target)
        {
            return;
        }
        // "@Name"s picked from the list go as WhatsApp's mentions.
        (text, List<string> mentions) = ResolveMentions(text, _open, _threadMentions);
        _threadFollowSent = true;
        Engine.SendText(_threadChat, text, target.Id, null, mentions);
        _threadDrafts.Remove((_threadChat, _threadRoot));
        _threadBox.Text = "";
        _threadMentions = [];
        // The next one answers the thread again.
        AnswerInThread(null);
    }
}
