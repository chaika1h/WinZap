using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// The thread drawn as a tree, as a page of comments is: the message it
/// started from on a card, the answers to it one under the other, and an
/// answer to an answer set in under that one, a line down from its picture
/// curving into each. Four steps in at most; deeper ones stay at the fourth,
/// saying what they answer. The line folds a message's replies away and who
/// wrote them stays in their place; a click there opens them again: they
/// shrink away and fade, or grow open and fade in, as an expander's content
/// does; a reply that comes while it is open grows into its place the same way.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>One message where the tree draws it.</summary>
    private sealed class ThreadNode(MessageItem item)
    {
        public MessageItem Item { get; } = item;
        /// <summary>How far in it is drawn (at most ThreadDeepest).</summary>
        public int Depth { get; set; }
        /// <summary>What it is drawn under: what it answers, or past the
        /// deepest step, the message at the step above.</summary>
        public ThreadNode? Parent { get; set; }
        /// <summary>What it answers, when that isn't what it is drawn under.</summary>
        public MessageItem? Answers { get; set; }
        public List<ThreadNode> Kids { get; } = [];
        public bool IsLast => Parent is null || ReferenceEquals(Parent.Kids[^1], this);
    }

    private const int ThreadDeepest = 4;
    /// <summary>One step in.</summary>
    private const double ThreadGutter = 30;
    /// <summary>Where, in a step, the line runs (its left edge, 2 wide):
    /// under the middle of the picture of the message above.</summary>
    private const double ThreadLineX = ThreadRow.Side + (ThreadRow.Face / 2) - 1;
    /// <summary>The middle of a row's picture, from the row's top.</summary>
    private const double ThreadFaceMid = ThreadRow.Above + (ThreadRow.Face / 2);

    /// <summary>The tree's lines: solid, as they meet and cross, which a
    /// see-through colour would show.</summary>
    private static readonly SolidColorBrush ThreadLine = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0xD6, 0xD3, 0xD1), Windows.UI.Color.FromArgb(0xFF, 0x50, 0x4D, 0x4B));

    private List<MessageItem> _threadItems = [];
    private string _threadRoot = "";
    private string _threadAsked = "";
    private bool _threadPartial;
    /// <summary>Just opened from a message, which is to be seen.</summary>
    private bool _threadSeek;
    /// <summary>Messages whose replies are folded away, in the thread shown.</summary>
    private readonly HashSet<string> _threadCollapsed = [];
    /// <summary>The rows made, by their message, for the next time the thread
    /// is drawn; and the card of the one it started from.</summary>
    private readonly Dictionary<string, ThreadRow> _threadMade = [];
    private (MessageItem Item, Border Card)? _threadStart;
    /// <summary>Each row as it stands among the lines, and whose it is.</summary>
    private readonly List<(string Owner, FrameworkElement Line)> _threadLines = [];
    /// <summary>Replies shrinking away: a second press waits for them.</summary>
    private bool _threadFolding;

    /// <summary>The "thread" event: the thread asked for.</summary>
    private void ThreadArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        string asked = json.GetProperty("id").GetString() ?? "";
        if (!ThreadShown || chat != _threadChat || asked != _threadFor)
        {
            return;
        }
        bool isGroup = chat.EndsWith("@g.us", StringComparison.Ordinal);
        // One shown already takes what changed on it; one edited or deleted
        // since comes as another.
        Dictionary<string, MessageItem> kept = _threadItems.DistinctBy(item => item.Id).ToDictionary(item => item.Id);
        bool first = _threadIds.Count == 0;
        var items = new List<MessageItem>();
        foreach (JsonElement each in json.GetProperty("messages").EnumerateArray())
        {
            items.Add(!first && kept.TryGetValue(each.GetProperty("id").GetString() ?? "", out MessageItem? known) && known.Refresh(each)
                ? known
                : MessageItem.From(each.Clone(), isGroup));
        }
        // One of ours still on its way isn't in the archive yet.
        items.AddRange(_threadItems.Where(item => item.Pending && !items.Exists(other => other.Id == item.Id)).ToArray());
        _threadItems = items;
        _threadRoot = json.GetProperty("root").GetString() ?? "";
        _threadAsked = asked;
        _threadPartial = json.TryGetProperty("partial", out JsonElement missing) && missing.ValueKind == JsonValueKind.True;

        // What is new since the thread was last drawn grows into its place.
        HashSet<string>? fresh = first ? null : items.Select(item => item.Id).Where(id => !_threadIds.Contains(id)).ToHashSet();
        _threadIds.Clear();
        foreach (MessageItem item in items)
        {
            _threadIds.Add(item.Id);
        }
        foreach (string gone in _threadMade.Where(made => !items.Contains(made.Value.Item)).Select(made => made.Key).ToArray())
        {
            _threadMade.Remove(gone);
        }
        ThreadWaits(false);
        ShowThreadHead();
        ThreadAnswerable(first);
        if (_threadSeek)
        {
            // The one it was opened from, out of any folded replies it is in.
            var up = new HashSet<string>();
            for (string id = asked; id.Length > 0 && up.Add(id); id = items.Find(item => item.Id == id)?.QuoteId ?? "")
            {
                _threadCollapsed.Remove(id);
            }
        }
        RenderThread(first, grow: fresh);
    }

    /// <summary>The answers, in the order they read: each message, then its
    /// replies in the order they came, each followed by its own. The one the
    /// thread started from isn't among them unless what it answers is
    /// missing, and with it the start.</summary>
    private List<ThreadNode> ThreadTree()
    {
        var byId = new Dictionary<string, MessageItem>();
        foreach (MessageItem item in _threadItems)
        {
            byId.TryAdd(item.Id, item);
        }
        var children = new Dictionary<string, List<MessageItem>>();
        var tops = new List<MessageItem>();
        foreach (MessageItem item in _threadItems)
        {
            bool answersStart = !_threadPartial && item.QuoteId == _threadRoot;
            if (item.Id == _threadRoot && !_threadPartial)
            {
                continue;
            }
            if (item.Id != _threadRoot && !answersStart && item.QuoteId.Length > 0 && item.QuoteId != item.Id && byId.ContainsKey(item.QuoteId))
            {
                if (!children.TryGetValue(item.QuoteId, out List<MessageItem>? under))
                {
                    children[item.QuoteId] = under = [];
                }
                under.Add(item);
            }
            else
            {
                tops.Add(item);
            }
        }
        var nodes = new List<ThreadNode>();
        // The message at each step on the way down to the one being placed.
        var path = new List<ThreadNode>();
        var placed = new HashSet<string>();
        void Walk(MessageItem item, int depth)
        {
            if (!placed.Add(item.Id))
            {
                return;
            }
            var node = new ThreadNode(item) { Depth = Math.Min(depth, ThreadDeepest) };
            if (depth > 0)
            {
                ThreadNode answered = path[depth - 1];
                node.Parent = depth <= ThreadDeepest ? answered : path[ThreadDeepest - 1];
                if (!ReferenceEquals(node.Parent, answered))
                {
                    node.Answers = answered.Item;
                }
                node.Parent.Kids.Add(node);
            }
            while (path.Count <= depth)
            {
                path.Add(node);
            }
            path[depth] = node;
            nodes.Add(node);
            if (children.TryGetValue(item.Id, out List<MessageItem>? under))
            {
                foreach (MessageItem child in under)
                {
                    Walk(child, depth + 1);
                }
            }
        }
        foreach (MessageItem top in tops)
        {
            Walk(top, 0);
        }
        return nodes;
    }

    /// <summary>The rows again, from the thread kept: when it comes, and
    /// when a message's replies are folded or opened.</summary>
    private void RenderThread(bool first, HashSet<string>? grow = null, string folded = "")
    {
        double keep = _threadScroll.VerticalOffset;
        foreach (Grid line in _threadLines.Select(line => line.Line).OfType<Grid>())
        {
            // The rows let go of, to go into the lines drawn now.
            line.Children.Clear();
        }
        _threadRows.Children.Clear();
        _threadLines.Clear();
        long above = 0;
        if (_threadPartial)
        {
            _threadRows.Children.Add(ThreadStartGone());
        }
        else if (_threadItems.FirstOrDefault(item => item.Id == _threadRoot) is MessageItem start)
        {
            if (_threadStart is not { } made || !ReferenceEquals(made.Item, start))
            {
                _threadStart = made = (start, ThreadStartCard(start));
            }
            _threadRows.Children.Add(made.Card);
            above = start.Ts;
        }
        _threadRows.Children.Add(new Border { Height = 8 });
        MessageItem? sent = _threadFollowSent ? _threadItems.Where(item => item.FromMe).MaxBy(item => item.Ts) : null;
        ThreadRow? sentRow = null, askedRow = null;
        Button? foldedUnder = null;
        foreach (ThreadNode node in ThreadTree())
        {
            if (FoldedAway(node))
            {
                continue;
            }
            if (!_threadMade.TryGetValue(node.Item.Id, out ThreadRow? row) || !ReferenceEquals(row.Item, node.Item))
            {
                _threadMade[node.Item.Id] = row = new ThreadRow(this, node.Item);
            }
            // The day only where it isn't that of the row above.
            DateTime day = DayCalendar.LocalDay(node.Item.Ts);
            bool another = day != (above > 0 ? DayCalendar.LocalDay(above) : DateTime.Today);
            above = node.Item.Ts;
            row.Place(another ? Format.DayLabel(node.Item.Ts) : "", node.Answers);
            bool isFolded = node.Kids.Count > 0 && _threadCollapsed.Contains(node.Item.Id);
            Button? under = row.Fold(isFolded ? Under(node).ConvertAll(reply => reply.Item) : null, () => ToggleFold(node.Item.Id));
            Grid line = ThreadLined(node, row.View, folds: node.Kids.Count > 0 && !isFolded);
            if (node.Item.Id == _threadAsked)
            {
                askedRow = row;
            }
            if (ReferenceEquals(node.Item, sent))
            {
                sentRow = row;
            }
            if (node.Item.Id == folded)
            {
                foldedUnder = under;
            }
            _threadRows.Children.Add(line);
            _threadLines.Add((node.Item.Id, line));
        }
        if (grow is { Count: > 0 })
        {
            GrowRows(_threadLines.Where(line => grow.Contains(line.Owner)).Select(line => line.Line).ToList());
        }
        if (foldedUnder is not null)
        {
            // Where the replies were, who wrote them.
            foldedUnder.Opacity = 0;
            Motion.Fade(foldedUnder, 1, Motion.Normal, Motion.DecelerateMid);
        }
        if (sentRow is not null)
        {
            // Our answer from the box, where it went in the thread (it grows
            // into its place with the others new since, above).
            _threadFollowSent = false;
            SeeThreadRow(sentRow, 0.7, glide: true);
            sentRow.Light();
        }
        else if (first || _threadSeek)
        {
            if (first)
            {
                Motion.SlideUp(_threadRows, distance: 12, milliseconds: Motion.Normal);
            }
            if (askedRow is not null)
            {
                // Opened from an answer: that one in view.
                SeeThreadRow(askedRow, 0.3, glide: !first);
                askedRow.Light();
            }
            else
            {
                _threadScroll.ChangeView(null, 0, null, first);
            }
        }
        else
        {
            // Again (a reply came, replies folded): where the reader was.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                _threadScroll.ChangeView(null, keep, null, true));
        }
        _threadSeek = false;
    }

    private void SeeThreadRow(ThreadRow row, double at, bool glide) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            row.View.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = at, AnimationDesired = glide && Motion.Enabled }));

    /// <summary>In the place of the message a thread started from, when the
    /// archive doesn't have it.</summary>
    private static Border ThreadStartGone() => new()
    {
        Padding = new Thickness(12),
        CornerRadius = new CornerRadius(8),
        Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
        Child = InfoPieces.Columns(10,
            (FluentIcons.Make(FluentIcons.History, 20, Res<Brush>("TextFillColorSecondaryBrush")), false),
            (new TextBlock
            {
                Text = Strings.T("The start of this thread isn't on this computer."),
                FontSize = 13,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
            }, true)),
    };

    /// <summary>Whether a message it is drawn under has its replies folded away.</summary>
    private bool FoldedAway(ThreadNode node)
    {
        for (ThreadNode? up = node.Parent; up is not null; up = up.Parent)
        {
            if (_threadCollapsed.Contains(up.Item.Id))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Every message drawn under one, however far down.</summary>
    private static List<ThreadNode> Under(ThreadNode node)
    {
        var under = new List<ThreadNode>();
        foreach (ThreadNode kid in node.Kids)
        {
            under.Add(kid);
            under.AddRange(Under(kid));
        }
        return under;
    }

    /// <summary>For each step in, whether a line runs down through this
    /// row there: on to a later reply of the message at that step.</summary>
    private static List<bool> Continues(ThreadNode node)
    {
        var path = new List<ThreadNode>();
        for (ThreadNode? up = node; up is not null; up = up.Parent)
        {
            path.Insert(0, up);
        }
        // path[k] is the message at step k; the line at step j leads on
        // from path[j] when path[j + 1] isn't its last reply.
        var through = new List<bool>();
        for (int j = 0; j < node.Depth; j++)
        {
            through.Add(j + 1 < path.Count && !path[j + 1].IsLast);
        }
        return through;
    }

    /// <summary>A row with its steps in front: each step a line running
    /// through, or not; the last one curving into the row's picture. With
    /// replies shown under it, a line down from the picture to them, which
    /// folds them.</summary>
    private Grid ThreadLined(ThreadNode node, FrameworkElement content, bool folds)
    {
        List<bool> through = Continues(node);
        var row = new Grid();
        for (int j = 0; j < through.Count; j++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ThreadGutter) });
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int j = 0; j < through.Count; j++)
        {
            var step = new Grid { IsHitTestVisible = false };
            if (through[j])
            {
                step.Children.Add(new Rectangle
                {
                    Width = 2,
                    Fill = ThreadLine,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(ThreadLineX, 0, 0, 0),
                });
            }
            if (j == through.Count - 1)
            {
                // Down from the message above, then round into the picture.
                // On a canvas, so it may reach past the step into the row.
                var canvas = new Canvas();
                canvas.Children.Add(Elbow());
                step.Children.Add(canvas);
            }
            Grid.SetColumn(step, j);
            row.Children.Add(step);
        }
        Grid.SetColumn(content, through.Count);
        row.Children.Add(content);
        if (folds)
        {
            Button spine = FoldSpine(node.Item.Id);
            Grid.SetColumn(spine, through.Count);
            row.Children.Add(spine);
        }
        return row;
    }

    /// <summary>└, rounded: from the step's top down to the middle of the
    /// row's picture, then right, nearly to it.</summary>
    private static Path Elbow()
    {
        const double radius = 9, x = ThreadLineX + 1;
        var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(x, 0), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(x, ThreadFaceMid - radius) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Windows.Foundation.Point(x + radius, ThreadFaceMid),
            Size = new Windows.Foundation.Size(radius, radius),
            SweepDirection = SweepDirection.Counterclockwise,
        });
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(ThreadGutter + ThreadRow.Side - 2, ThreadFaceMid) });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Path { Data = geometry, Stroke = ThreadLine, StrokeThickness = 2, IsHitTestVisible = false };
    }

    /// <summary>The line from a message's picture down to its replies, with a
    /// minus at its foot: all of it folds them away.</summary>
    private Button FoldSpine(string id)
    {
        Brush? ink = Res<Brush>("TextFillColorSecondaryBrush"), ground = Res<Brush>("SolidBackgroundFillColorTertiaryBrush");
        Brush? stroke = Res<Brush>("TextFillColorTertiaryBrush");
        var line = new Rectangle { Width = 2, Fill = ThreadLine, HorizontalAlignment = HorizontalAlignment.Center };
        FrameworkElement minus = FluentIcons.Make(FluentIcons.Minus, 10, 20, ink, out Path shape);
        var circle = new Border
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = stroke,
            Background = ground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = minus,
        };
        var spine = new Button
        {
            Width = ThreadRow.Face,
            MinWidth = 0,
            MinHeight = 0,
            Margin = new Thickness(ThreadRow.Side, ThreadRow.Above + ThreadRow.Face + 2, 0, 0),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            AllowFocusOnInteraction = false,
            Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { line, circle } },
        };
        foreach (string state in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
        {
            spine.Resources[state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        spine.PointerEntered += (_, _) =>
        {
            line.Fill = circle.Background = circle.BorderBrush = ChatAccent.Fill;
            shape.Fill = Res<Brush>("TextOnAccentFillColorPrimaryBrush");
        };
        spine.PointerExited += (_, _) =>
        {
            line.Fill = ThreadLine;
            circle.Background = ground;
            circle.BorderBrush = stroke;
            shape.Fill = ink;
        };
        string tip = Strings.T("Hide replies");
        ToolTipService.SetToolTip(spine, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(spine, tip);
        spine.Click += (_, _) => ToggleFold(id);
        return Cursors.Hand(spine);
    }

    /// <summary>A message's replies folded away (shrinking, fading, then who
    /// wrote them in their place) or opened again (growing open).</summary>
    private void ToggleFold(string id)
    {
        if (_threadFolding || ThreadTree().FirstOrDefault(node => node.Item.Id == id) is not ThreadNode start)
        {
            return;
        }
        HashSet<string> under = Under(start).Select(node => node.Item.Id).ToHashSet();
        if (_threadCollapsed.Remove(id))
        {
            RenderThread(first: false, grow: under);
            return;
        }
        List<FrameworkElement> going = _threadLines.Where(line => under.Contains(line.Owner)).Select(line => line.Line).ToList();
        if (going.Count == 0 || !Motion.Enabled)
        {
            _threadCollapsed.Add(id);
            RenderThread(first: false, folded: id);
            return;
        }
        _threadFolding = true;
        var storyboard = new Storyboard();
        foreach (FrameworkElement row in going)
        {
            double height = row.ActualHeight;
            row.Height = height;
            storyboard.Children.Add(Motion.Tween(row, "Height", height, 0, Motion.Normal, Motion.EasyEase, layout: true));
            storyboard.Children.Add(Motion.Tween(row, "Opacity", 1, 0, Motion.Fast, Motion.AccelerateMid));
        }
        storyboard.Completed += (_, _) =>
        {
            _threadFolding = false;
            // Another thread was opened meanwhile.
            if (!_threadIds.Contains(id))
            {
                return;
            }
            _threadCollapsed.Add(id);
            RenderThread(first: false, folded: id);
        };
        storyboard.Begin();
    }

    /// <summary>Rows growing open from nothing to their height, each fading in
    /// a moment after the one above: replies opened, or new ones come.</summary>
    private void GrowRows(List<FrameworkElement> rows)
    {
        double width = Math.Max(0, _threadRows.ActualWidth - _threadRows.Padding.Left - _threadRows.Padding.Right);
        if (rows.Count == 0 || width <= 0 || !Motion.Enabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        for (int index = 0; index < rows.Count; index++)
        {
            FrameworkElement row = rows[index];
            row.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            double height = row.DesiredSize.Height;
            row.Height = 0;
            row.Opacity = 0;
            storyboard.Children.Add(Motion.Tween(row, "Height", 0, height, Motion.Gentle, Motion.DecelerateMid, layout: true));
            var fade = Motion.Tween(row, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMid);
            fade.BeginTime = TimeSpan.FromMilliseconds(40 + Math.Min(index, 6) * 25);
            storyboard.Children.Add(fade);
        }
        storyboard.Completed += (_, _) =>
        {
            // Their own sizes again (a picture still to come may change it),
            // set before the animation lets go, so nothing jumps.
            foreach (FrameworkElement row in rows)
            {
                row.ClearValue(FrameworkElement.HeightProperty);
                row.Opacity = 1;
            }
            storyboard.Stop();
        };
        storyboard.Begin();
    }
}
