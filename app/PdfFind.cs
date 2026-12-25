using System.Globalization;
using System.Text;

namespace WinZap;

/// <summary>
/// Finding words in a PDF's text as a reader does, forgiving how the file
/// wrote them: case, accents and the Turkish dotless and dotted i aside
/// ("dunya" finds "dünya", "istanbul" "İstanbul"); spaces, line ends and
/// PDFium's marks aside (a phrase found across a line, a word split by a
/// hyphen at a line's end found whole, words drawn apart without a space
/// found with one); ligatures as their letters ("ﬁ" as "fi"). The text is
/// folded once, each folded letter knowing which of the page's letters it
/// came from, so what is found is marked where it is.
/// </summary>
internal static class PdfFind
{
    /// <summary>A page's text folded, and for each folded letter, the
    /// page's letter it came from.</summary>
    internal sealed record Folded(string Text, int[] From);

    public static Folded FoldPage(string text)
    {
        var folded = new StringBuilder(text.Length);
        var from = new List<int>(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            int before = folded.Length;
            Fold(text[index], folded);
            for (int added = before; added < folded.Length; added++)
            {
                from.Add(index);
            }
        }
        return new Folded(folded.ToString(), from.ToArray());
    }

    public static string FoldQuery(string query)
    {
        var folded = new StringBuilder(query.Length);
        foreach (char letter in query)
        {
            Fold(letter, folded);
        }
        return folded.ToString();
    }

    /// <summary>Every place a folded query is on a folded page: the page's
    /// letters it covers, start and length.</summary>
    public static IEnumerable<(int Start, int Length)> Find(Folded page, string query)
    {
        if (query.Length == 0)
        {
            yield break;
        }
        for (int at = page.Text.IndexOf(query, StringComparison.Ordinal); at >= 0;
             at = page.Text.IndexOf(query, at + query.Length, StringComparison.Ordinal))
        {
            int start = page.From[at];
            int end = page.From[at + query.Length - 1] + 1;
            yield return (start, end - start);
        }
    }

    /// <summary>One letter as looked for: nothing for a space, a line's end
    /// or a mark PDFium adds (U+0002 where a word was split at a line's end);
    /// a ligature as its letters; else lower case, without its accents.</summary>
    private static void Fold(char letter, StringBuilder into)
    {
        if (char.IsWhiteSpace(letter) || char.IsControl(letter) || IsHidden(letter))
        {
            return;
        }
        switch (letter)
        {
            case '\uFB00': into.Append("ff"); return;
            case '\uFB01': into.Append("fi"); return;
            case '\uFB02': into.Append("fl"); return;
            case '\uFB03': into.Append("ffi"); return;
            case '\uFB04': into.Append("ffl"); return;
            case '\uFB05' or '\uFB06': into.Append("st"); return;
            case 'ß': into.Append("ss"); return;
            case 'æ' or 'Æ': into.Append("ae"); return;
            case 'œ' or 'Œ': into.Append("oe"); return;
            // Quotes and dashes as typed on a keyboard.
            case '‘' or '’' or '‚' or '′': into.Append('\''); return;
            case '“' or '”' or '„' or '″': into.Append('"'); return;
            case '‐' or '‑' or '‒' or '–' or '—' or '−': into.Append('-'); return;
        }
        char lower = char.ToLowerInvariant(letter);
        if (lower is 'ı' or 'İ')
        {
            into.Append('i');
            return;
        }
        if (lower < 0x80)
        {
            into.Append(lower);
            return;
        }
        // Its accents let go of: "ü" as "u", "ş" as "s", "é" as "e".
        string parts = lower.ToString().Normalize(NormalizationForm.FormD);
        bool any = false;
        foreach (char part in parts)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
            {
                into.Append(part);
                any = true;
            }
        }
        if (!any)
        {
            into.Append(lower);
        }
    }

    /// <summary>Letters that show as nothing (a soft hyphen, the joiners,
    /// PDFium's place-holders).</summary>
    private static bool IsHidden(char letter) =>
        letter is '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' or '\uFFFE' or '\uFFFF';

    /// <summary>Text as copied: PDFium's marks out (a word split at a line's
    /// end joined again), its unknown letters as spaces.</summary>
    public static string Clean(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (char letter in text)
        {
            if (letter is '\r' or '\n' or '\t')
            {
                clean.Append(letter);
            }
            else if (letter == '\uFFFD')
            {
                clean.Append(' ');
            }
            else if (!char.IsControl(letter) && !IsHidden(letter))
            {
                clean.Append(letter);
            }
        }
        return clean.ToString();
    }
}
