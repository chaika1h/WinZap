using System.Globalization;
using System.Text.RegularExpressions;

namespace WinZap;

/// <summary>
/// The word after a number. Where the code says one and many apart ("1 file",
/// "{0} files") most languages have what they need, but Russian has a word for
/// 2, another for 5, and at 21 the first again; and where it doesn't, English
/// needs two itself. A translation writes them all in the place of the word,
/// with the number they go by: "{0} {0:file|files}",
/// "{0} {0:файл|файла|файлов}". Each number in a sentence has its own.
/// </summary>
internal static partial class Strings
{
    [GeneratedRegex(@"\{([0-9]+):([^{}|]*(?:\|[^{}|]*)+)\}")]
    private static partial Regex Forms();

    /// <summary>A translation with its values in it.</summary>
    private static string Filled(string shape, object?[] values)
    {
        if (shape.Contains('|'))
        {
            shape = Forms().Replace(shape, found =>
            {
                string[] forms = found.Groups[2].Value.Split('|');
                int at = int.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture);
                // One that isn't a number: as many.
                return at < values.Length && Number(values[at]) is long number
                    ? forms[Math.Min(FormOf(Current, number), forms.Length - 1)]
                    : forms[^1];
            });
        }
        return string.Format(CultureInfo.CurrentCulture, shape, values);
    }

    /// <summary>A notice of the engine's has its numbers as text.</summary>
    private static long? Number(object? value) => value switch
    {
        int number => number,
        long number => number,
        uint number => number,
        ulong number => (long)Math.Min(number, long.MaxValue),
        string text when long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long number) => number,
        _ => null,
    };

    /// <summary>Which of a language's forms a number takes, from the first, as
    /// Unicode CLDR has them for whole numbers.</summary>
    internal static int FormOf(string language, long number)
    {
        long one = number % 10, ten = number % 100;
        bool teen = ten is >= 11 and <= 19;
        return language switch
        {
            // 1, 21, 31 - 2 to 4, 22 to 24 - 5 to 20, 25 to 30.
            "ru" or "uk" or "be" or "sr" or "hr" or "bs" => one == 1 && !teen ? 0 : one is >= 2 and <= 4 && !teen ? 1 : 2,
            // Only 1 - 2 to 4, 22 to 24 - the rest, 21 too.
            "pl" => number == 1 ? 0 : one is >= 2 and <= 4 && !teen ? 1 : 2,
            // Only 1 - only 2 to 4 - the rest.
            "cs" or "sk" => number == 1 ? 0 : number is >= 2 and <= 4 ? 1 : 2,
            // Only 1 - 0, 2 to 19, 101 to 119 - 20 to 100.
            "ro" => number == 1 ? 0 : number == 0 || ten is >= 1 and <= 19 ? 1 : 2,
            // 1, 21 - 2 to 9, 22 to 29 - 0, 10 to 20, 30.
            "lt" => one == 1 && !teen ? 0 : one >= 2 && !teen ? 1 : 2,
            // 1, 101 - 2, 102 - 3 and 4, 103 - the rest.
            "sl" => ten == 1 ? 0 : ten == 2 ? 1 : ten is 3 or 4 ? 2 : 3,
            // 0 too.
            "fr" or "pt" => number is 0 or 1 ? 0 : 1,
            _ => number == 1 ? 0 : 1,
        };
    }
}
