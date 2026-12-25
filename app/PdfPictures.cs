using System.Text;

namespace WinZap;

/// <summary>A part of a page: its sides as parts of the page's width and
/// height (0 to 1, from its top left as shown).</summary>
internal readonly record struct PdfArea(float Left, float Top, float Right, float Bottom)
{
    public static readonly PdfArea Page = new(0, 0, 1, 1);

    public float Width => Right - Left;
    public float Height => Bottom - Top;
    public float MiddleX => (Left + Right) / 2;
    public float MiddleY => (Top + Bottom) / 2;

    public bool Has(float x, float y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

    public bool SharesColumn(PdfArea other) => Left < other.Right && other.Left < Right;

    public PdfArea And(PdfArea other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
        Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public PdfArea Grown(float by) => new(Math.Max(0, Left - by), Math.Max(0, Top - by),
        Math.Min(1, Right + by), Math.Min(1, Bottom + by));
}

/// <summary>A word OCR read, and where on the page.</summary>
internal readonly record struct PdfWord(string Text, PdfArea Box);

/// <summary>
/// A page's text that is in its pictures: which pictures have words nobody
/// can select yet (a workbook's solutions pasted in as pictures between a
/// header and a footer that are text; a scan somebody stamped a line on),
/// and what OCR read in them put in with the page's own text, where it
/// belongs in reading order.
/// </summary>
internal static class PdfPictures
{
    /// <summary>A page's edge at its top and bottom, where headers, footers
    /// and stamps are: text there says nothing of a picture under it.</summary>
    private const float Edge = 0.08f;

    /// <summary>A picture with this many of the page's own letters over it
    /// has been read (a scan with its text laid under it), or is there for
    /// its looks (a slide's background).</summary>
    private const int ReadLetters = 40;

    /// <summary>Pictures smaller than this part of the page, all together,
    /// are a logo or a line, not worth reading.</summary>
    private const float Little = 0.015f;

    /// <summary>A letter there is, not a space or one the file doesn't say.</summary>
    private static bool Readable(string text, float[] boxes, int index) =>
        !float.IsNaN(boxes[index * 4]) && !char.IsWhiteSpace(text[index]) && text[index] != '\uFFFD';

    private static PdfArea BoxOf(float[] boxes, int index) =>
        new(boxes[index * 4], boxes[index * 4 + 1], boxes[index * 4 + 2], boxes[index * 4 + 3]);

    /// <summary>A page's text, knowing where the page has words that aren't
    /// in it: all over when there is no text to speak of, else in the
    /// pictures no text is over, those above one another as one.</summary>
    public static PdfText Look(string text, float[] boxes, List<PdfArea> pictures)
    {
        var letters = new List<PdfArea>();
        for (int index = 0; index < text.Length; index++)
        {
            if (Readable(text, boxes, index))
            {
                letters.Add(BoxOf(boxes, index));
            }
        }
        if (letters.Count < 2)
        {
            // What OCR reads is all of it.
            return new PdfText("", []) { Unread = new[] { PdfArea.Page } };
        }
        letters.RemoveAll(letter => letter.MiddleY is < Edge or > 1 - Edge);
        var columns = new List<PdfArea>();
        float size = 0;
        foreach (PdfArea picture in pictures)
        {
            if (letters.Where(letter => picture.Has(letter.MiddleX, letter.MiddleY)).Take(ReadLetters).Count() == ReadLetters)
            {
                continue;
            }
            size += picture.Width * picture.Height;
            // One with those above and under it, and with what that reaches.
            PdfArea column = picture;
            for (int other = columns.FindIndex(column.SharesColumn); other >= 0; other = columns.FindIndex(column.SharesColumn))
            {
                column = column.And(columns[other]);
                columns.RemoveAt(other);
            }
            columns.Add(column);
        }
        columns.RemoveAll(column => size < Little || column.Width < 0.01f || column.Height < 0.01f);
        return new PdfText(text, boxes) { Unread = columns.OrderBy(column => column.Left).ToArray() };
    }

    /// <summary>The page's text with the lines OCR read in one of its unread
    /// areas, each under the last of the page's own lines above it there
    /// (words the page has as text aside); and where each of the page's
    /// letters went, for what is selected or found, and where what ended
    /// before each now ends.</summary>
    public static (PdfText Text, int[] Moved, int[] Ends) With(PdfText page, PdfArea area, List<List<PdfWord>> read)
    {
        string text = page.Text;
        float[] boxes = page.Boxes;
        var known = new List<PdfArea>();
        var lines = new List<(int Start, int End, PdfArea Box)>();
        for (int start = 0; start < text.Length;)
        {
            int end = text.IndexOf('\n', start) + 1;
            end = end == 0 ? text.Length : end;
            PdfArea? line = null;
            for (int index = start; index < end; index++)
            {
                if (Readable(text, boxes, index))
                {
                    PdfArea letter = BoxOf(boxes, index);
                    line = line?.And(letter) ?? letter;
                    if (area.Has(letter.MiddleX, letter.MiddleY))
                    {
                        known.Add(letter);
                    }
                }
            }
            if (line is PdfArea box && box.SharesColumn(area))
            {
                lines.Add((start, end, box));
            }
            start = end;
        }

        var added = new List<(int At, List<PdfWord> Words)>();
        foreach (List<PdfWord> line in read)
        {
            List<PdfWord> words = line.Where(word => word.Text.Length > 0
                && area.Has(word.Box.MiddleX, word.Box.MiddleY)
                && !known.Any(letter => word.Box.Has(letter.MiddleX, letter.MiddleY))).ToList();
            if (words.Count == 0)
            {
                continue;
            }
            float middle = words.Average(word => word.Box.MiddleY);
            int above = lines.FindLastIndex(own => own.Box.MiddleY < middle);
            int at = above >= 0 ? lines[above].End : lines.Count > 0 ? lines[0].Start : text.Length;
            added.Add((at, words));
        }

        var letters = new StringBuilder(text.Length + 1024);
        var places = new List<float>(boxes.Length + 4096);
        int[] moved = new int[text.Length + 1];
        int[] ends = new int[text.Length + 1];
        void Add(char letter, float left, float top, float right, float bottom)
        {
            letters.Append(letter);
            places.Add(left);
            places.Add(top);
            places.Add(right);
            places.Add(bottom);
        }
        void EndLine()
        {
            if (letters.Length > 0 && letters[^1] != '\n')
            {
                Add('\r', float.NaN, float.NaN, float.NaN, float.NaN);
                Add('\n', float.NaN, float.NaN, float.NaN, float.NaN);
            }
        }
        ILookup<int, List<PdfWord>> under = added.ToLookup(line => line.At, line => line.Words);
        for (int index = 0; index <= text.Length; index++)
        {
            bool here = false;
            ends[index] = letters.Length;
            foreach (List<PdfWord> words in under[index])
            {
                here = true;
                EndLine();
                PdfArea? before = null;
                foreach ((string word, PdfArea box) in words)
                {
                    if (before is PdfArea last)
                    {
                        // The space between: from one word's end to the next's start.
                        Add(' ', last.Right, Math.Min(last.Top, box.Top), Math.Max(last.Right + 0.0005f, box.Left), Math.Max(last.Bottom, box.Bottom));
                    }
                    // Each letter a share of its word's place.
                    for (int at = 0; at < word.Length; at++)
                    {
                        Add(word[at], box.Left + box.Width * at / word.Length, box.Top,
                            box.Left + box.Width * (at + 1) / word.Length, box.Bottom);
                    }
                    before = box;
                }
            }
            if (here && index < text.Length)
            {
                EndLine();
            }
            moved[index] = letters.Length;
            if (index < text.Length)
            {
                Add(text[index], boxes[index * 4], boxes[index * 4 + 1], boxes[index * 4 + 2], boxes[index * 4 + 3]);
            }
        }
        PdfArea[] left = page.Unread.Where(other => other != area).ToArray();
        return (new PdfText(letters.ToString(), places.ToArray()) { Unread = left }, moved, ends);
    }
}
