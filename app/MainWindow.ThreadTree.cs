using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// The thread drawn as a tree, as Reddit draws its comments: each reply set
/// in under the message it answers, a line down from that one's picture
/// curving into each reply's. Five steps in at most; deeper replies stay at
/// the fifth, saying what they answer. A circle on a message's line folds
/// its replies away ("+ 3 more replies"), and opens them again: they shrink
/// away and fade, or grow open and fade in, as an expander's content does;
/// a reply that comes while it is open grows into its place the same way.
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

    private const int ThreadDeepest = 5;
    /// <summary>One step in: a picture's width and the gap after it.</summary>
    private const double ThreadGutter = 28;
    /// <summary>Where, in a step, the line runs (its left edge, 2 wide):
    /// under the middle of the picture of the message above.</summary>
    private const double ThreadLineX = 17;
    /// <summary>The middle of a row's picture, from the row's top.</summary>
    private const double ThreadAvatarMid = 20;
    /// <summary>A row's card is set in this far before its picture.</summary>
    private const double ThreadCardPad = 8;

    private List<MessageItem> _threadItems = [];
    private string _threadRoot = "";
    private string _threadAsked = "";
    private bool _threadPartial;
    /// <summary>Messages whose replies are folded away, in the thread shown.</summary>
    private readonly HashSet<string> _threadCollapsed = [];
    /// <summary>Each row shown and the message it is for (a day label: the
    /// message under it; "+ more": "+" and the folded message's id).</summary>
    private readonly List<(string Owner, FrameworkElement Row)> _threadRowOwners = [];
    /// <summary>Each message's fold circle, for its pop when pressed.</summary>
    private readonly Dictionary<string, Button> _threadFolds = new();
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
        _threadLoading.IsActive = false;
        _threadLoading.Visibility = Visibility.Collapsed;
        bool isGroup = chat.EndsWith("@g.us", StringComparison.Ordinal);
        var items = new List<MessageItem>();
        foreach (JsonElement each in json.GetProperty("messages").EnumerateArray())
        {
            items.Add(MessageItem.From(each.Clone(), isGroup));
        }
        _threadItems = items;
        _threadRoot = json.GetProperty("root").GetString() ?? "";
        _threadAsked = asked;
        _threadPartial = json.TryGetProperty("partial", out JsonElement missing) && missing.ValueKind == JsonValueKind.True;

        // What is new since the thread was last drawn grows into its place.
        HashSet<string>? fresh = _threadIds.Count > 0
            ? items.Select(item => item.Id).Where(id => !_threadIds.Contains(id)).ToHashSet()
            : null;
        _threadIds.Clear();
        foreach (MessageItem item in items)
        {
            _threadIds.Add(item.Id);
        }
        _threadNewest = items.Where(item => !item.IsRevoked).MaxBy(item => item.Ts);
        // The one chosen to answer, as it is now (or gone, when it was deleted).
        _threadReplyTo = _threadReplyTo is MessageItem chosen ? items.FirstOrDefault(item => item.Id == chosen.Id && !item.IsRevoked) : null;
        ShowThreadAnswering();
        int replies = Math.Max(0, items.Count - 1);
        _threadCount.Text = replies == 1 ? Strings.T("1 reply") : Strings.F($"{replies} replies");
        RenderThread(arrived: true, grow: fresh);
    }

    /// <summary>The tree, in the order it reads: each message, then its
    /// replies in the order they came, each followed by its own.</summary>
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
            if (item.Id != _threadRoot && item.QuoteId.Length > 0 && item.QuoteId != item.Id && byId.ContainsKey(item.QuoteId))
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
    private void RenderThread(bool arrived, HashSet<string>? grow = null, string folded = "", string popped = "")
    {
        List<ThreadNode> nodes = ThreadTree();
        double keep = _threadScroll.VerticalOffset;
        bool first = arrived && _threadRows.Children.Count == 0;
        _threadRows.Children.Clear();
        _threadRowOwners.Clear();
        _threadFolds.Clear();
        if (_threadPartial)
        {
            _threadRows.Children.Add(new TextBlock
            {
                Text = Strings.T("The start of this thread isn't on this computer."),
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 4, 4, 8),
            });
        }
        Brush? line = Res<Brush>("TextFillColorDisabledBrush");
        FrameworkElement? askedRow = null;
        FrameworkElement? sentRow = null;
        MessageItem? sent = _threadFollowSent ? _threadItems.Where(item => item.FromMe).MaxBy(item => item.Ts) : null;
        string day = "";
        foreach (ThreadNode node in nodes)
        {
            if (FoldedAway(node))
            {
                continue;
            }
            // The day once, above the first row, and again where it changes
            // (each bubble keeps only its time); the lines run past it.
            string itemDay = Format.DayLabel(node.Item.Ts);
            if (itemDay != day)
            {
                day = itemDay;
                List<bool> through = Continues(node);
                if (through.Count > 0)
                {
                    through[^1] = true;
                }
                FrameworkElement dayRow = ThreadLined(through, elbow: false, ThreadDay(itemDay), line);
                _threadRows.Children.Add(dayRow);
                _threadRowOwners.Add((node.Item.Id, dayRow));
            }
            bool isFolded = node.Kids.Count > 0 && _threadCollapsed.Contains(node.Item.Id);
            FrameworkElement card = ThreadCard(node.Item, node.Item.Id == _threadAsked, node.Answers);
            FrameworkElement row = ThreadLined(Continues(node), elbow: node.Depth > 0, card, line,
                spine: node.Kids.Count > 0 ? node : null, folded: isFolded);
            if (node.Item.Id == _threadAsked)
            {
                askedRow = row;
            }
            if (ReferenceEquals(node.Item, sent))
            {
                sentRow = row;
            }
            _threadRows.Children.Add(row);
            _threadRowOwners.Add((node.Item.Id, row));
            if (isFolded)
            {
                // "+ 3 more replies", where they were.
                List<bool> under = Continues(node);
                under.Add(false);
                FrameworkElement more = ThreadLined(under, elbow: true, MoreReplies(node), line);
                _threadRows.Children.Add(more);
                _threadRowOwners.Add(("+" + node.Item.Id, more));
            }
        }
        if (grow is { Count: > 0 })
        {
            // A reply still folded inside grows with its "+ more" row too.
            GrowRows(_threadRowOwners
                .Where(owned => grow.Contains(owned.Owner) || (owned.Owner.StartsWith('+') && grow.Contains(owned.Owner[1..])))
                .Select(owned => owned.Row)
                .ToList());
        }
        if (folded.Length > 0 && _threadRowOwners.FirstOrDefault(owned => owned.Owner == "+" + folded).Row is FrameworkElement moreRow)
        {
            // Where the replies were, "+ 3 more replies" fading in.
            moreRow.Opacity = 0;
            Motion.Fade(moreRow, 1, Motion.Normal, Motion.DecelerateMid);
        }
        if (popped.Length > 0 && _threadFolds.TryGetValue(popped, out Button? circle))
        {
            Motion.PopIn(circle);
        }
        if (sentRow is not null)
        {
            // Our reply from the box, where it went in the thread.
            _threadFollowSent = false;
            // (It grows into its place with the others new since, above.)
            FrameworkElement target = sentRow;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.7, AnimationDesired = true }));
        }
        else if (first && askedRow is not null)
        {
            // Opened from a message: it in view, as the thread comes in.
            FrameworkElement target = askedRow;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = false }));
            Motion.SlideUp(_threadRows, distance: 12, milliseconds: Motion.Normal);
        }
        else if (!first)
        {
            // Again (a reply came, replies folded): where the reader was.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                _threadScroll.ChangeView(null, keep, null, true));
        }
    }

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
    /// <paramref name="spine"/>, a line down from the picture to its replies
    /// and the circle that folds them.</summary>
    private FrameworkElement ThreadLined(List<bool> through, bool elbow, FrameworkElement content, Brush? line,
        ThreadNode? spine = null, bool folded = false)
    {
        var row = new Grid();
        for (int j = 0; j < through.Count; j++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ThreadGutter) });
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(content, through.Count);
        row.Children.Add(content);
        for (int j = 0; j < through.Count; j++)
        {
            var step = new Grid { IsHitTestVisible = false };
            if (through[j])
            {
                step.Children.Add(new Rectangle
                {
                    Width = 2,
                    Fill = line,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(ThreadLineX, 0, 0, 0),
                });
            }
            if (elbow && j == through.Count - 1)
            {
                // Down from the message above, then round into the picture.
                // On a canvas, so it may reach past the step into the row.
                var canvas = new Canvas();
                canvas.Children.Add(Elbow(line));
                step.Children.Add(canvas);
            }
            Grid.SetColumn(step, j);
            row.Children.Add(step);
        }
        if (spine is not null)
        {
            // From under the picture to the row's foot, where its replies' lines go on.
            var down = new Rectangle
            {
                Width = 2,
                Fill = line,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(ThreadLineX, ThreadAvatarMid + 10, 0, 0),
            };
            Grid.SetColumn(down, through.Count);
            row.Children.Add(down);
            Button fold = FoldButton(spine, folded);
            Grid.SetColumn(fold, through.Count);
            row.Children.Add(fold);
        }
        return row;
    }

    /// <summary>└, rounded: from the step's top down to the middle of the
    /// row's picture, then right into it.</summary>
    private static Path Elbow(Brush? line)
    {
        const double radius = 8;
        double x = ThreadLineX + 1;
        var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(x, 0), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(x, ThreadAvatarMid - radius) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Windows.Foundation.Point(x + radius, ThreadAvatarMid),
            Size = new Windows.Foundation.Size(radius, radius),
            SweepDirection = SweepDirection.Counterclockwise,
        });
        figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(ThreadGutter + ThreadCardPad, ThreadAvatarMid) });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Path { Data = geometry, Stroke = line, StrokeThickness = 2, IsHitTestVisible = false };
    }

    /// <summary>The circle on a message's line: its replies folded away, or back.</summary>
    private Button FoldButton(ThreadNode node, bool folded)
    {
        var button = new Button
        {
            Width = 18,
            Height = 18,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("TextFillColorDisabledBrush"),
            Background = Res<Brush>("ControlSolidFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(ThreadLineX + 1 - 9, 0, 0, 6),
            Content = new FontIcon { Glyph = folded ? "\uE710" : "\uE738", FontSize = 8 },
        };
        string tip = folded ? Strings.T("Show replies") : Strings.T("Hide replies");
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        Cursors.Hand(button);
        button.Click += (_, _) => ToggleFold(node.Item.Id);
        _threadFolds[node.Item.Id] = button;
        return button;
    }

    /// <summary>A message's replies folded away (shrinking, fading, then
    /// "+ 3 more replies" in their place) or opened again (growing open).</summary>
    private void ToggleFold(string id)
    {
        if (_threadFolding)
        {
            return;
        }
        HashSet<string> under = ThreadDescendants(id);
        if (_threadCollapsed.Remove(id))
        {
            RenderThread(arrived: false, grow: under, popped: id);
            return;
        }
        List<FrameworkElement> going = _threadRowOwners
            .Where(owned => under.Contains(owned.Owner) || owned.Owner.StartsWith('+') && under.Contains(owned.Owner[1..]))
            .Select(owned => owned.Row)
            .ToList();
        if (going.Count == 0)
        {
            _threadCollapsed.Add(id);
            RenderThread(arrived: false, folded: id, popped: id);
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
            _threadCollapsed.Add(id);
            RenderThread(arrived: false, folded: id, popped: id);
        };
        storyboard.Begin();
    }

    /// <summary>Every message drawn under one, however far down.</summary>
    private HashSet<string> ThreadDescendants(string id)
    {
        var under = new HashSet<string>();
        if (ThreadTree().FirstOrDefault(node => node.Item.Id == id) is not ThreadNode start)
        {
            return under;
        }
        var pending = new Stack<ThreadNode>(start.Kids);
        while (pending.Count > 0)
        {
            ThreadNode next = pending.Pop();
            under.Add(next.Item.Id);
            foreach (ThreadNode kid in next.Kids)
            {
                pending.Push(kid);
            }
        }
        return under;
    }

    /// <summary>Rows growing open from nothing to their height, each fading in
    /// a moment after the one above: replies opened, or new ones come.</summary>
    private void GrowRows(List<FrameworkElement> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }
        double width = Math.Max(0, _threadRows.ActualWidth - _threadRows.Padding.Left - _threadRows.Padding.Right);
        if (width <= 0)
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

    /// <summary>"+ 3 more replies": a folded message's replies, to open again.</summary>
    private FrameworkElement MoreReplies(ThreadNode node)
    {
        int hidden = 0;
        var pending = new Stack<ThreadNode>(node.Kids);
        while (pending.Count > 0)
        {
            ThreadNode next = pending.Pop();
            hidden++;
            foreach (ThreadNode kid in next.Kids)
            {
                pending.Push(kid);
            }
        }
        string text = hidden == 1 ? Strings.T("1 more reply") : Strings.F($"{hidden} more replies");
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        face.Children.Add(new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("TextFillColorDisabledBrush"),
            Child = new FontIcon { Glyph = "\uE710", FontSize = 9 },
        });
        face.Children.Add(new TextBlock
        {
            Text = text,
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = node.Item.AccentTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var button = new Button
        {
            Content = face,
            Padding = new Thickness(ThreadCardPad, ThreadAvatarMid - 10, 8, 8),
            MinWidth = 0,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        Cursors.Hand(button);
        MenuHover(button);
        button.Click += (_, _) => ToggleFold(node.Item.Id);
        return button;
    }
}
