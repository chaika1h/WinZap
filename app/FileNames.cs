using System.Text;

namespace WinZap;

/// <summary>File names as people wrote them.</summary>
internal static class FileNames
{
    private static readonly Encoding? Dos = Load();

    private static Encoding? Load()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(437, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>A name a zip tool read in DOS's code page instead of UTF-8
    /// ("FI╠çNAL" for "FİNAL", box-drawing letters where Turkish ones were)
    /// put right; any other name as it is.</summary>
    public static string Repair(string name)
    {
        // The marks that turn text around go: "photogpj.exe" with one in it
        // shows as "photoexe.jpg".
        name = Bare(name);
        if (Dos is null || !name.Any(letter => letter is >= '\u2500' and <= '\u259F'))
        {
            return name;
        }
        try
        {
            // Again: such a mark may have been among the box-drawing letters.
            return Bare(Strict.GetString(Dos.GetBytes(name)).Normalize(NormalizationForm.FormC));
        }
        catch (Exception)
        {
            return name;
        }
    }

    private static bool Turns(char letter) =>
        letter is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    private static string Bare(string name) => name.Any(Turns) ? string.Concat(name.Where(letter => !Turns(letter))) : name;

    /// <summary>A name somebody else gave a file, as one it can be saved under:
    /// nothing in it is a folder, a device of Windows' ("CON") or a hidden
    /// part of another file ("a.txt:b"), and it ends as Windows would end it.</summary>
    /// <param name="name">Its extension with it.</param>
    /// <param name="otherwise">What it is called when nothing is left.</param>
    public static string Safe(string name, string otherwise, int longest = 120)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        string clean = string.Concat(Bare(name).Select(letter => bad.Contains(letter) || char.IsControl(letter) || letter is ':' or '/' or '\\' ? '_' : letter));
        clean = clean.TrimStart().TrimEnd(' ', '.', '\u00A0');
        string kind = Path.GetExtension(clean), stem = Path.GetFileNameWithoutExtension(clean);
        if (kind.Length > 20)
        {
            // Not a kind: a dot in the words.
            (kind, stem) = ("", clean);
        }
        if (stem.Length > longest)
        {
            int cut = char.IsHighSurrogate(stem[longest - 1]) ? longest - 1 : longest;
            stem = stem[..cut];
        }
        stem = stem.TrimEnd(' ', '.', '\u00A0');
        if (stem.Length == 0)
        {
            if (kind.Length > 1)
            {
                // ".gitignore" is all of its name.
                return kind;
            }
            stem = otherwise;
        }
        // Windows reads the name up to its first dot.
        string first = stem.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (first is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (first.Length == 4 && (first.StartsWith("COM", StringComparison.Ordinal) || first.StartsWith("LPT", StringComparison.Ordinal))
                && first[3] is (>= '0' and <= '9') or '¹' or '²' or '³'))
        {
            stem = "_" + stem;
        }
        return stem + kind;
    }

    /// <summary>Whether a document's caption only says its file's name again
    /// (case, spaces, underscores and the extension aside).</summary>
    public static bool SameName(string caption, string fileName)
    {
        static string Bare(string text)
        {
            string without = Path.GetExtension(text).Length is > 1 and <= 6 ? Path.GetFileNameWithoutExtension(text) : text;
            var bare = new StringBuilder(without.Length);
            foreach (char letter in without.Normalize(NormalizationForm.FormC))
            {
                if (char.IsLetterOrDigit(letter))
                {
                    bare.Append(char.ToLowerInvariant(letter));
                }
            }
            return bare.ToString();
        }
        string a = Bare(caption);
        return a.Length > 0 && a == Bare(fileName);
    }
}
