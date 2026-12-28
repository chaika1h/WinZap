using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// A message's thread, beside the chat: the message a discussion started
/// from, then every reply to it, and replies to those, each under what it
/// answers (MainWindow.ThreadTree.cs), as the archive has them. WinZap's own
/// view of WhatsApp's replies: nothing is sent, the others see their replies
/// as ever. A message's pill ("3 replies") or its menu opens it. A box along
/// the foot answers the thread, or one of its messages
/// (MainWindow.ThreadComposer.cs).
/// </summary>
public sealed partial class MainWindow
{
    private Border? _threadPane;
    private StackPanel _threadRows = null!;
    private ScrollViewer _threadScroll = null!;
    private TextBlock _threadCount = null!;
    /// <summary>Who is in it, along its head.</summary>
    private Border _threadPeople = null!;
    /// <summary>Grey lines where the thread will be, while it is read.</summary>
    private StackPanel _threadLoading = null!;
    private Storyboard? _threadPulse;
    private string _threadChat = "";
    private string _threadFor = "";
    private readonly HashSet<string> _threadIds = [];
    private DispatcherTimer? _threadRefresh;
    private bool _threadWaiting;

    private bool ThreadShown => _threadPane is { Visibility: Visibility.Visible };

    private void BuildThreadPane()
    {
        Button close = IconButton("\uE711", Strings.T("Close (Esc)"), HideThreadPane, 14);
        close.Width = 36;
        close.Height = 36;
        close.Padding = new Thickness(0);
        close.CornerRadius = new CornerRadius(6);
        _threadCount = InfoPieces.Words("", 12.5, second: true);
        TextBlock title = InfoPieces.Words(Strings.T("Thread"), 15, strong: true);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, _threadCount } };
        _threadPeople = new Border { VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var header = new Grid { Height = 58, ColumnSpacing = 8, Padding = new Thickness(8, 0, 18, 0), Children = { close, titles, _threadPeople } };
        foreach (GridLength width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        Grid.SetColumn(titles, 1);
        Grid.SetColumn(_threadPeople, 2);

        // No gap between rows: the tree's lines run on from one to the next.
        _threadRows = new StackPanel { Padding = new Thickness(14, 2, 14, 14) };
        _threadScroll = new ScrollViewer { Content = _threadRows };
        _threadLoading = ThreadSkeleton();
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(header);
        FrameworkElement foot = BuildThreadFoot();
        // The people an "@" may mean, over the messages, just above the box.
        Border mentions = _threadMention.Card;
        Canvas.SetZIndex(mentions, 50);
        foreach ((FrameworkElement part, int row) in new (FrameworkElement, int)[] { (_threadScroll, 1), (_threadLoading, 1), (mentions, 1), (foot, 2) })
        {
            Grid.SetRow(part, row);
            layout.Children.Add(part);
        }
        _threadPane = SidePane(layout);
    }

    /// <summary>The theme or the chat's colours changed: our own voice
    /// messages and cards are on our bubble's colour as it was when their
    /// rows were made, so they are made again.</summary>
    private void RepaintThread()
    {
        _threadMade.Clear();
        _threadStart = null;
        if (!ThreadShown || _threadIds.Count == 0)
        {
            return;
        }
        RenderThread(first: false);
        ShowThreadAnswering(atOnce: true);
    }

    /// <summary>Logged out: nothing of it stays.</summary>
    private void ClearThreadOnLogout()
    {
        if (_threadPane is not null)
        {
            HideThreadPane();
            EmptyThread();
            _threadChat = _threadFor = "";
        }
        _threadDrafts.Clear();
    }

    /// <summary>Out of sight: the thread's rows go, its drafts stay.</summary>
    private void DropThread()
    {
        if (_threadPane is null)
        {
            return;
        }
        HideThreadPane();
        Motion.Cancel(_threadPane);
        _threadPane.Visibility = Visibility.Collapsed;
        EmptyThread();
        _threadChat = _threadFor = "";
    }

    private void EmptyThread()
    {
        LeaveThreadDraft();
        _threadRows.Children.Clear();
        _threadLines.Clear();
        _threadMade.Clear();
        _threadStart = null;
        _threadPointed = null;
        _threadIds.Clear();
        _threadItems = [];
        _threadRoot = "";
        _threadCollapsed.Clear();
        _threadFollowSent = false;
        _threadCount.Text = "";
        _threadPeople.Child = null;
        EmptyThreadBox();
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
        if (another)
        {
            LeaveThreadDraft();
        }
        _threadChat = _open.Id;
        _threadFor = message.Id;
        CloseSidePanes(keep: _threadPane);
        if (another)
        {
            EmptyThread();
            ThreadWaits(true);
        }
        _threadSeek = true;
        // Said before the thread is here: a box that went away once it came
        // would move everything.
        ShowThreadFoot();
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
        ThreadWaits(false);
        _threadMention.Hide();
        if (ReferenceEquals(_emojiTarget, _threadBox))
        {
            _emojiTarget = null;
        }
        Motion.SlideOut(_threadPane!);
        ScheduleComposerFocusRestore();
    }

    /// <summary>"6 replies · 4 people", and who they are.</summary>
    private void ShowThreadHead()
    {
        int replies = Math.Max(0, _threadItems.Count - (_threadPartial ? 0 : 1));
        MessageItem[] people = _threadItems.DistinctBy(item => ThreadWriter(item).Id).ToArray();
        string said = replies == 1 ? Strings.T("1 reply") : Strings.F($"{replies} replies");
        if (people.Length > 1)
        {
            said += " \u00B7 " + Strings.F($"{people.Length} people");
        }
        _threadCount.Text = said;
        _threadPeople.Child = people.Length > 1
            ? InfoPieces.Few(people.Take(4).Select(item => (FrameworkElement)ThreadFace(item, 26)).ToArray(), 26)
            : null;
        ToolTipService.SetToolTip(_threadPeople, string.Join(", ", people.Select(item => ThreadWriter(item).Name)));
    }

    // --- waiting ------------------------------------------------------------------------

    /// <summary>The thread is being read from the archive, or is here. It is
    /// there in a moment, mostly: the grey lines come only when it isn't, and
    /// the box, where there is one, keeps its place and takes nothing until
    /// it is known what it answers.</summary>
    private async void ThreadWaits(bool waiting)
    {
        _threadWaiting = waiting;
        _threadBox.IsReadOnly = waiting;
        _threadCard.IsHitTestVisible = !waiting;
        if (!waiting)
        {
            _threadCard.Opacity = 1;
            _threadPulse?.Stop();
            _threadPulse = null;
            _threadLoading.Visibility = Visibility.Collapsed;
            return;
        }
        string asked = _threadFor;
        await Task.Delay(150);
        if (!_threadWaiting || asked != _threadFor || _threadPulse is not null)
        {
            return;
        }
        _threadCard.Opacity = 0.5;
        _threadLoading.Visibility = Visibility.Visible;
        _threadLoading.Opacity = 1;
        _threadPulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        if (Motion.Enabled)
        {
            _threadPulse.Children.Add(Motion.Tween(_threadLoading, "Opacity", 1, 0.45, 700, Motion.EasyEase));
            _threadPulse.Begin();
        }
    }

    /// <summary>A card and three answers, as grey lines.</summary>
    private static StackPanel ThreadSkeleton()
    {
        Brush? grey = Res<Brush>("ControlAltFillColorTertiaryBrush");
        Border Line(double part, double above) => new()
        {
            Height = 11,
            Width = part,
            Margin = new Thickness(0, above, 0, 0),
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = grey,
        };
        var all = new StackPanel { Padding = new Thickness(14, 2, 14, 14), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(all, Strings.T("Loading…"));
        all.Children.Add(InfoPieces.Card(new Thickness(12, 14, 12, 14), Line(130, 0), Line(320, 12), Line(230, 8)));
        foreach ((double name, double words) in new[] { (110.0, 270.0), (90.0, 190.0), (125.0, 290.0) })
        {
            var row = new Grid { ColumnSpacing = 10, Margin = new Thickness(ThreadRow.Side, 16, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new Border
            {
                Width = ThreadRow.Face,
                Height = ThreadRow.Face,
                CornerRadius = new CornerRadius(ThreadRow.Face / 2),
                VerticalAlignment = VerticalAlignment.Top,
                Background = grey,
            });
            var lines = new StackPanel { Children = { Line(name, 0), Line(words, 9) } };
            Grid.SetColumn(lines, 1);
            row.Children.Add(lines);
            all.Children.Add(row);
        }
        return all;
    }

    // --- what happens meanwhile -----------------------------------------------------------

    /// <summary>The thread's own copies of a message, for what changes on it.</summary>
    private IEnumerable<MessageItem> ThreadCopies(string chat, string id) =>
        chat == _threadChat && _threadIds.Contains(id) ? _threadItems.Where(item => item.Id == id) : [];

    /// <summary>A message of the open chat, new or told of again (sent, here
    /// after waiting): in the thread it answers it takes its place at once.</summary>
    private void ThreadHears(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "", id = json.GetProperty("id").GetString() ?? "";
        if (chat != _threadChat || _threadIds.Count == 0)
        {
            return;
        }
        bool isGroup = chat.EndsWith("@g.us", StringComparison.Ordinal);
        int at = _threadItems.FindIndex(item => item.Id == id);
        if (at >= 0)
        {
            if (!_threadItems[at].Refresh(json))
            {
                _threadItems[at] = MessageItem.From(json.Clone(), isGroup);
                ShowThreadAgain();
            }
            return;
        }
        if (_threadIds.Contains(json.GetProperty("quote_id").GetString() ?? ""))
        {
            _threadItems.Add(MessageItem.From(json.Clone(), isGroup));
            _threadIds.Add(id);
            ShowThreadAgain([id]);
        }
    }

    /// <summary>Messages gone from the chat (deleted here, their time up, one
    /// of ours that couldn't be sent): gone from the thread.</summary>
    private void ThreadForgets(string chat, ICollection<string> ids)
    {
        if (chat != _threadChat || _threadItems.RemoveAll(item => ids.Contains(item.Id)) == 0)
        {
            return;
        }
        foreach (string id in ids)
        {
            _threadIds.Remove(id);
            _threadMade.Remove(id);
        }
        if (ids.Contains(_threadRoot) || _threadIds.Count == 0)
        {
            // Nothing holds it together any more.
            HideThreadPane();
            EmptyThread();
            return;
        }
        ShowThreadAgain();
    }

    /// <summary>A message edited or deleted for everyone: the thread is read
    /// again, once for several.</summary>
    private void ThreadChanged(string chat, string id)
    {
        if (!ThreadShown || chat != _threadChat || !_threadIds.Contains(id))
        {
            return;
        }
        if (_threadRefresh is null)
        {
            _threadRefresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _threadRefresh.Tick += (_, _) =>
            {
                _threadRefresh.Stop();
                if (ThreadShown && _threadChat.Length > 0)
                {
                    Engine.GetThread(_threadChat, _threadFor);
                }
            };
        }
        _threadRefresh.Stop();
        _threadRefresh.Start();
    }

    private void ShowThreadAgain(HashSet<string>? grow = null)
    {
        if (!ThreadShown)
        {
            return;
        }
        ShowThreadHead();
        ThreadAnswerable(first: false);
        RenderThread(first: false, grow);
    }

    /// <summary>"↪ Ali: see you at eight, then": what a reply answers, in
    /// one line, its writer and the start of its words.</summary>
    private static TextBlock AnswersLine(MessageItem answers)
    {
        string who = answers.FromMe ? Strings.T("You") : answers.SenderName;
        (string glyph, string words) = answers.SummaryLine;
        var line = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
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

    /// <summary>A new message in the open chat: the thread it joins counts it,
    /// on the message the thread starts from, as far up as the chat shows.</summary>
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
            start.Answered(message.FromMe
                ? new Replier("", "You", Mine: true)
                : new Replier(
                    message.SenderId.Length > 0 ? message.SenderId : message.Chat,
                    message.SenderName.Length > 0 ? message.SenderName : _open?.Name ?? "", Mine: false));
        }
    }

    /// <summary>A name's first word ("Ada" for "Ada Deniz Kaya");
    /// a number stays whole.</summary>
    private static string FirstName(string name) =>
        name.StartsWith('+') ? name : name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
}
