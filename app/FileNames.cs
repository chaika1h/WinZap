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
        if (Dos is null || !name.Any(letter => letter is >= '\u2500' and <= '\u259F'))
        {
            return name;
        }
        try
        {
            return Strict.GetString(Dos.GetBytes(name)).Normalize(NormalizationForm.FormC);
        }
        catch (Exception)
        {
            return name;
        }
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
