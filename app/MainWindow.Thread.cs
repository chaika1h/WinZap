using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A message's thread, beside the chat: the message a discussion started
/// from, then every reply to it, and replies to those, each under what it
/// answers (indented, a line joining them), as the archive has them. WinZap's
/// own view of WhatsApp's replies: nothing is sent, the others see their
/// replies as ever. A message's pill ("3 replies") or its menu opens it; a
/// row goes to its message in the chat. A box along the foot answers in the
/// thread: its newest message, or the one whose reply button was clicked.
/// </summary>
public sealed partial class MainWindow
{
    private Border? _threadPane;
    private StackPanel _threadRows = null!;
    private ScrollViewer _threadScroll = null!;
    private TextBlock _threadCount = null!;
    private ProgressRing _threadLoading = null!;
    private string _threadChat = "";
    private string _threadFor = "";
    private readonly HashSet<string> _threadIds = [];
    private DispatcherTimer? _threadRefresh;
    /// <summary>The reply box along the foot, and what it answers.</summary>
    private Grid _threadComposer = null!;
    private TextBox _threadBox = null!;
    private Border _threadAnswering = null!;
    private Button _threadAnsweringClear = null!;
    /// <summary>The message a row's reply button chose; else the newest.</summary>
    private MessageItem? _threadReplyTo;
    private MessageItem? _threadNewest;
    /// <summary>A reply sent from the box: shown when the thread comes again.</summary>
    private bool _threadFollowSent;

    private bool ThreadShown => _threadPane is { Visibility: Visibility.Visible };

    private void BuildThreadPane()
    {
        Button close = IconButton("", Strings.T("Close (Esc)"), HideThreadPane, 14);
        close.Width = 36;
        close.Height = 36;
        close.Padding = new Thickness(0);
        close.CornerRadius = new CornerRadius(6);
        var title = new TextBlock
        {
            Text = Strings.T("Thread"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            FontSize = 15,
            TextLineBounds = TextLineBounds.Tight,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _threadCount = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 1, 0, 0),
        };
        var titles = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(title);
        titles.Children.Add(_threadCount);
        var header = new Grid { ColumnSpacing = 6, Padding = new Thickness(8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(close);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        // No gap between rows: the tree's lines run on from one to the next.
        _threadRows = new StackPanel { Spacing = 0, Padding = new Thickness(12, 4, 12, 16) };
        _threadScroll = new ScrollViewer { Content = _threadRows };
        _threadLoading = new ProgressRing
        {
            Width = 32,
            Height = 32,
            IsActive = false,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 48, 0, 0),
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(header);
        Grid.SetRow(_threadScroll, 1);
        layout.Children.Add(_threadScroll);
        Grid.SetRow(_threadLoading, 1);
        layout.Children.Add(_threadLoading);
        _threadComposer = BuildThreadComposer();
        Grid.SetRow(_threadComposer, 2);
        layout.Children.Add(_threadComposer);
        _threadPane = SidePane(layout);
    }

    /// <summary>The thread a message is in, beside the chat.</summary>
    private void ShowThread(MessageItem message)
    {
        if (_open is null || message.Id.Length == 0)
        {
            return;
        }
        if (_threadPane is null)
        {
            BuildThreadPane();
        }
        bool another = _threadChat != _open.Id || !_threadIds.Contains(message.Id);
        _threadChat = _open.Id;
        _threadFor = message.Id;
        CloseSidePanes(keep: _threadPane);
        if (another)
        {
            _threadRows.Children.Clear();
            _threadIds.Clear();
            _threadReplyTo = null;
            _threadNewest = null;
            _threadCollapsed.Clear();
            _threadBox.Text = "";
            _threadCount.Text = "";
            _threadLoading.Visibility = Visibility.Visible;
            _threadLoading.IsActive = true;
        }
        // Where the chat can't be written in (an announcement group), the
        // thread can't be answered either.
        _threadComposer.Visibility = ComposerVisibilityFor(_open);
        ShowSidePane(_threadPane!);
        Engine.GetThread(_threadChat, _threadFor);
    }

    private void HideThreadPane()
    {
        if (!ThreadShown)
        {
            return;
        }
        _threadRefresh?.Stop();
        _threadLoading.IsActive = false;
        Motion.SlideOut(_threadPane!);
        ScheduleComposerFocusRestore();
    }

    /// <summary>A message of the thread: its picture and name, its reply
    /// button, then its bubble (the tree sets it in, ThreadLined).</summary>
    private FrameworkElement ThreadCard(MessageItem item, bool asked, MessageItem? answers)
    {
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        string who = item.FromMe ? Strings.T("You") : item.SenderName.Length > 0 ? item.SenderName : _open?.Name ?? "";
        string pictureId = item.FromMe ? _me : item.SenderId.Length > 0 ? item.SenderId : item.Chat;
        PersonPicture face = Picture(pictureId, who, false, 20);
        face.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(face);
        var name = new TextBlock
        {
            Text = who,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = item.FromMe ? Res<Brush>("TextFillColorPrimaryBrush") : item.SenderBrush,
            Style = Res<Style>("CaptionTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        top.Children.Add(name);
        // Its time is on its bubble, the day above the rows. Its reply
        // button: the box below answers this one.
        Button reply = IconButton("", Strings.T("Reply"), () => ReplyInThread(item), 12);
        reply.Width = 28;
        reply.Height = 28;
        reply.Padding = new Thickness(0);
        reply.CornerRadius = new CornerRadius(4);
        reply.Visibility = _threadComposer.Visibility;
        Grid.SetColumn(reply, 2);
        top.Children.Add(reply);

        // What it answers shows above it in the tree: the bubble without
        // its quote; a picture no taller than the talk around it needs.
        FrameworkElement bubble = InfoBubble(item, withQuote: false, tallest: ThreadPictureTallest);
        // Every bubble under its name, ours too: a thread is read down one
        // edge, as a side pane's talk is.
        bubble.HorizontalAlignment = HorizontalAlignment.Left;
        bubble.Margin = new Thickness(28, 4, 0, 0);

        var body = new StackPanel { Spacing = 0 };
        body.Children.Add(top);
        if (answers is not null)
        {
            body.Children.Add(AnswersLine(answers));
        }
        body.Children.Add(bubble);

        var card = new Border
        {
            Child = body,
            Padding = new Thickness(8, 6, 8, 8),
            CornerRadius = new CornerRadius(8),
            Background = asked ? Res<Brush>("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        if (!asked)
        {
            card.PointerEntered += (_, _) => card.Background = Res<Brush>("SubtleFillColorTertiaryBrush");
            card.PointerExited += (_, _) => card.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        Cursors.Clickable(card);
        ToolTipService.SetToolTip(card, Strings.T("Go to message"));
        card.Tapped += (_, args) =>
        {
            if (FromButton(args.OriginalSource, card))
            {
                return;
            }
            JumpToMessage(item.Id);
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"{who}, {Format.Clock(item.Ts)}: {item.BodyText}");
        return card;
    }

    /// <summary>A thread's pictures, at most this tall.</summary>
    private const double ThreadPictureTallest = 160;

    /// <summary>"↪ Ali: see you at eight, then": what a reply answers, in
    /// one line, its writer and the start of its words.</summary>
    private static FrameworkElement AnswersLine(MessageItem answers, bool indent = true)
    {
        string who = answers.FromMe ? Strings.T("You") : answers.SenderName.Length > 0 ? answers.SenderName : "";
        (string glyph, string words) = answers.SummaryLine;
        var line = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            // Under the name, where the bubble starts; above the box, at its edge.
            Margin = new Thickness(indent ? 28 : 0, 2, 0, 0),
        };
        // The space after an icon is its own.
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = KindGlyphs.ReplyTo, FontFamily = Res<FontFamily>("WinZapIcons"), FontSize = 13 });
        if (who.Length > 0)
        {
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = who, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ": " });
        }
        if (glyph.Length > 0)
        {
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = glyph, FontFamily = Res<FontFamily>("WinZapIcons"), FontSize = 13 });
        }
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Format.OneLine(words) });
        return line;
    }

    /// <summary>A new message in the open chat: the thread it joins counts
    /// it (on the message the thread starts from, as far up as the chat
    /// shows), and an open thread it joins shows it.</summary>
    private void ThreadReplyArrived(MessageItem message)
    {
        if (message.QuoteId.Length == 0)
        {
            return;
        }
        var shownById = new Dictionary<string, MessageItem>();
        foreach (MessageItem shown in Messages)
        {
            shownById.TryAdd(shown.Id, shown);
        }
        MessageItem? start = null;
        var seen = new HashSet<string>();
        for (string up = message.QuoteId; up.Length > 0 && seen.Add(up) && shownById.TryGetValue(up, out MessageItem? parent); up = parent.QuoteId)
        {
            start = parent;
        }
        // The thread's first message: one answering nothing, or already
        // counted as one (what it answers isn't kept).
        if (start is not null && (start.QuoteId.Length == 0 || start.Replies > 0))
        {
            start.Replies++;
            start.LastReplyBy = message.FromMe ? "You" : FirstName(message.SenderName.Length > 0 ? message.SenderName : _open?.Name ?? "");
        }
        if (ThreadShown && message.Chat == _threadChat && _threadIds.Contains(message.QuoteId))
        {
            // A burst of replies asks once.
            _threadRefresh ??= NewThreadRefresh();
            _threadRefresh.Stop();
            _threadRefresh.Start();
        }
    }

    /// <summary>A name's first word ("Ada" for "Ada Deniz Kaya");
    /// a number stays whole.</summary>
    private static string FirstName(string name) =>
        name.StartsWith('+') ? name : name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;

    private DispatcherTimer NewThreadRefresh()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ThreadShown && _threadChat.Length > 0)
            {
                Engine.GetThread(_threadChat, _threadFor);
            }
        };
        return timer;
    }
}
