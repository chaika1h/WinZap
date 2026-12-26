using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A word double-clicked in selectable text, the button kept down: dragging
/// on selects word by word (after three clicks, paragraph by paragraph), as
/// in Word, Edge or any reader. WinUI's own TextBlock selects the word and
/// stops there, however far the pointer goes.
/// </summary>
internal static class WordDrag
{
    private sealed class State
    {
        public long LastPress;
        public Point LastAt;
        public int Clicks;
        public bool Dragging;
        public bool Paragraphs;
        /// <summary>The word (or paragraph) clicked: letters from, to.</summary>
        public int AnchorStart;
        public int AnchorEnd;
        /// <summary>The text's letters and where each sits in it; character boxes
        /// are measured lazily so double-clicking a very long message never stalls.</summary>
        public readonly List<(int Offset, char Letter)> Letters = [];
        public Rect?[] Boxes = [];
        public (int Start, int End) Shown = (-1, -1);
        public bool Queued;
    }

    private static readonly ConditionalWeakTable<TextBlock, State> States = new();

    /// <summary>The double-click drag given to a selectable text (once: false
    /// when it has it already).</summary>
    public static bool Attach(TextBlock block)
    {
        if (States.TryGetValue(block, out _))
        {
            return false;
        }
        var state = new State();
        States.Add(block, state);
        // Heard handled or not: the text's own selecting handles them first.
        block.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) => Pressed(block, state, args)), true);
        block.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) => Moved(block, state, args)), true);
        block.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => state.Dragging = false), true);
        block.PointerCaptureLost += (_, args) =>
        {
            if (!args.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
            {
                state.Dragging = false;
            }
        };
        return true;
    }

    private static void Pressed(TextBlock block, State state, PointerRoutedEventArgs args)
    {
        PointerPoint point = args.GetCurrentPoint(block);
        state.Dragging = false;
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch || !point.Properties.IsLeftButtonPressed)
        {
            state.Clicks = 0;
            return;
        }
        long now = Environment.TickCount64;
        bool again = now - state.LastPress < 500
            && Math.Abs(point.Position.X - state.LastAt.X) < 4 && Math.Abs(point.Position.Y - state.LastAt.Y) < 4;
        state.Clicks = again ? Math.Min(state.Clicks + 1, 3) : 1;
        state.LastPress = now;
        state.LastAt = point.Position;
        if (state.Clicks < 2 || !block.IsTextSelectionEnabled)
        {
            return;
        }
        Read(block, state);
        int at = Nearest(block, state, point.Position);
        if (at < 0)
        {
            return;
        }
        state.Paragraphs = state.Clicks == 3;
        (state.AnchorStart, state.AnchorEnd) = Around(state, at, state.Paragraphs);
        state.Dragging = true;
        state.Shown = (-1, -1);
        block.CapturePointer(args.Pointer);
        Show(block, state, state.AnchorStart, state.AnchorEnd);
    }

    private static void Moved(TextBlock block, State state, PointerRoutedEventArgs args)
    {
        if (!state.Dragging)
        {
            return;
        }
        PointerPoint point = args.GetCurrentPoint(block);
        if (!point.Properties.IsLeftButtonPressed)
        {
            state.Dragging = false;
            return;
        }
        int at = Nearest(block, state, point.Position);
        if (at < 0)
        {
            return;
        }
        // From the word clicked to the whole word the pointer is on, either way.
        (int start, int end) = Around(state, at, state.Paragraphs);
        Show(block, state, Math.Min(start, state.AnchorStart), Math.Max(end, state.AnchorEnd));
        args.Handled = true;
    }

    /// <summary>The selection set to letters from, to, once WinUI's own
    /// handling of the same press or move is done (it would set its own).</summary>
    private static void Show(TextBlock block, State state, int start, int end)
    {
        state.Shown = (start, end);
        if (state.Queued)
        {
            return;
        }
        state.Queued = true;
        block.DispatcherQueue.TryEnqueue(() =>
        {
            state.Queued = false;
            (int from, int to) = state.Shown;
            if (from < 0 || to <= from || to > state.Letters.Count)
            {
                return;
            }
            try
            {
                TextPointer first = At(block, state.Letters[from].Offset);
                TextPointer last = At(block, state.Letters[to - 1].Offset + 1);
                block.Select(first, last);
            }
            catch (Exception)
            {
                // The text changed under it (a bubble reused): nothing to do.
            }
        });
    }

    private static TextPointer At(TextBlock block, int offset) =>
        block.ContentStart.GetPositionAtOffset(offset - block.ContentStart.Offset, LogicalDirection.Forward);

    /// <summary>The text's letters (its runs, links and line breaks), each
    /// with where it sits in the text. Boxes are queried lazily on demand.</summary>
    private static void Read(TextBlock block, State state)
    {
        state.Letters.Clear();
        void Walk(InlineCollection inlines)
        {
            foreach (Inline inline in inlines)
            {
                switch (inline)
                {
                    case Run run:
                        int start = run.ContentStart.Offset;
                        string text = run.Text ?? "";
                        // The spaces kept for the time are no words.
                        if (TimeRoom.Is(text))
                        {
                            break;
                        }
                        for (int index = 0; index < text.Length; index++)
                        {
                            state.Letters.Add((start + index, text[index]));
                        }
                        break;
                    case Span span:
                        Walk(span.Inlines);
                        break;
                    case LineBreak lineBreak:
                        state.Letters.Add((lineBreak.ContentStart.Offset, '\n'));
                        break;
                    case InlineUIContainer container:
                        state.Letters.Add((container.ContentStart.Offset, '\uFFFC'));
                        break;
                }
            }
        }
        Walk(block.Inlines);
        state.Boxes = new Rect?[state.Letters.Count];
    }

    private static Rect BoxOf(TextBlock block, State state, int index)
    {
        if (state.Boxes[index] is Rect cached)
        {
            return cached;
        }
        Rect box;
        try
        {
            box = At(block, state.Letters[index].Offset).GetCharacterRect(LogicalDirection.Forward);
        }
        catch (Exception)
        {
            box = Rect.Empty;
        }
        state.Boxes[index] = box;
        return box;
    }

    /// <summary>The letter nearest a point: the one under it, else the
    /// nearest on its line (up and down weigh more).</summary>
    private static int Nearest(TextBlock block, State state, Point point)
    {
        int count = state.Letters.Count;
        if (count == 0)
        {
            return -1;
        }
        if (count <= 256)
        {
            return NearestInRange(block, state, point, 0, count - 1);
        }
        // Long message: binary search vertically (lines are ordered top-to-bottom),
        // then scan only the band around the pointer's line.
        int lo = 0;
        int hi = count - 1;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            Rect box = ValidBoxNear(block, state, mid, lo, hi);
            if (box.IsEmpty || box.Height <= 0)
            {
                break;
            }
            if (box.Bottom < point.Y)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        int from = lo;
        while (from > 0)
        {
            from--;
            Rect box = BoxOf(block, state, from);
            if (!box.IsEmpty && box.Height > 0 && box.Bottom < point.Y - 40)
            {
                break;
            }
        }
        int to = lo;
        while (to < count - 1)
        {
            to++;
            Rect box = BoxOf(block, state, to);
            if (!box.IsEmpty && box.Height > 0 && box.Top > point.Y + 40)
            {
                break;
            }
        }
        int found = NearestInRange(block, state, point, from, to);
        return found >= 0 ? found : NearestInRange(block, state, point, 0, count - 1);
    }

    private static Rect ValidBoxNear(TextBlock block, State state, int index, int lo, int hi)
    {
        Rect box = BoxOf(block, state, index);
        if (!box.IsEmpty && box.Height > 0)
        {
            return box;
        }
        for (int step = 1; step <= 16; step++)
        {
            if (index + step <= hi)
            {
                box = BoxOf(block, state, index + step);
                if (!box.IsEmpty && box.Height > 0)
                {
                    return box;
                }
            }
            if (index - step >= lo)
            {
                box = BoxOf(block, state, index - step);
                if (!box.IsEmpty && box.Height > 0)
                {
                    return box;
                }
            }
        }
        return Rect.Empty;
    }

    private static int NearestInRange(TextBlock block, State state, Point point, int from, int to)
    {
        int best = -1;
        double bestScore = double.MaxValue;
        for (int index = from; index <= to; index++)
        {
            Rect box = BoxOf(block, state, index);
            if (box.IsEmpty || box.Height <= 0)
            {
                continue;
            }
            double dx = point.X < box.Left ? box.Left - point.X : point.X > box.Right ? point.X - box.Right : 0;
            double dy = point.Y < box.Top ? box.Top - point.Y : point.Y > box.Bottom ? point.Y - box.Bottom : 0;
            double score = dy * 4 + dx;
            if (score < bestScore)
            {
                bestScore = score;
                best = index;
                if (score == 0)
                {
                    break;
                }
            }
        }
        return best;
    }

    /// <summary>The word (or paragraph) a letter is in: letters from, to.</summary>
    private static (int Start, int End) Around(State state, int at, bool paragraphs)
    {
        var letters = state.Letters;
        bool Inside(char letter) => paragraphs
            ? letter != '\n'
            : char.IsLetterOrDigit(letter) || letter is '\'' or '’' or '_' || char.IsSurrogate(letter);
        if (!Inside(letters[at].Letter))
        {
            return (at, at + 1);
        }
        int start = at;
        int end = at + 1;
        while (start > 0 && Inside(letters[start - 1].Letter))
        {
            start--;
        }
        while (end < letters.Count && Inside(letters[end].Letter))
        {
            end++;
        }
        return (start, end);
    }
}
