namespace WinZap;

/// <summary>
/// Finding words in what a voice message says, as heard rather than as
/// written: case, accents and the Turkish dotless and dotted i aside
/// ("istanbul" finds "İstanbul"), and the punctuation between the words too,
/// which the speech model puts in by itself ("yarın saat" finds "yarın, saat").
/// </summary>
internal static class SpokenSearch
{
    /// <summary>Whether the text has the query's words, one after the other.</summary>
    public static bool Has(string text, string query)
    {
        string[] words = Words(query);
        return words.Length > 0 && Next(MainWindow.Fold(text), words, 0) is not null;
    }

    /// <summary>Everywhere in the text the query's words are, one after the
    /// other (start, length).</summary>
    public static List<(int Start, int Length)> Matches(string text, string query)
    {
        var spans = new List<(int, int)>();
        string[] words = Words(query);
        if (words.Length == 0)
        {
            return spans;
        }
        // One letter in, one out: a match's place is the same in the text.
        string folded = MainWindow.Fold(text);
        int at = 0;
        while (Next(folded, words, at) is (int start, int end))
        {
            spans.Add((start, end - start));
            at = end;
        }
        return spans;
    }

    private static (int Start, int End)? Next(string folded, string[] words, int from)
    {
        for (int start = folded.IndexOf(words[0], from, StringComparison.Ordinal);
            start >= 0;
            start = folded.IndexOf(words[0], start + 1, StringComparison.Ordinal))
        {
            int end = start + words[0].Length;
            bool all = true;
            foreach (string word in words.AsSpan(1))
            {
                int next = end;
                while (next < folded.Length && !char.IsLetterOrDigit(folded[next]))
                {
                    next++;
                }
                if (next == end || string.CompareOrdinal(folded, next, word, 0, word.Length) != 0)
                {
                    all = false;
                    break;
                }
                end = next + word.Length;
            }
            if (all)
            {
                return (start, end);
            }
        }
        return null;
    }

    /// <summary>The query's words, folded, without what stands between them.</summary>
    private static string[] Words(string query) =>
        string.Create(query.Length, MainWindow.Fold(query), (span, folded) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = char.IsLetterOrDigit(folded[i]) ? folded[i] : ' ';
            }
        }).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
