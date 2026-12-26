using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace WinZap;

/// <summary>A misspelled span inside the composer's text.</summary>
public readonly record struct SpellIssue(int Start, int Length, string Word);

/// <summary>An installed Windows spell-checking language.</summary>
public readonly record struct SpellLanguage(string Tag, string DisplayName);

/// <summary>
/// Native cross-language spell checker backed by Windows' built-in
/// <c>ISpellCheckerFactory</c> COM API (source-generated for Native AOT).
/// A word is accepted if ANY enabled language accepts it, and only flagged
/// when EVERY enabled language rejects it — so mixed-language messages
/// (e.g. Turkish + English in the same sentence) work cleanly without
/// bundling external dictionaries.
/// </summary>
internal sealed partial class CrossSpellChecker
{
    private static readonly Guid SpellCheckerFactoryClass = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");
    private static readonly Guid SpellCheckerFactoryInterface = new("8E018A9D-2415-4677-BF08-794EA61F94BB");
    private const uint ClsCtxInProcServer = 0x1;

    private static readonly StrategyBasedComWrappers ComWrappers = new();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, IntPtr outer, uint context, in Guid interfaceId, out IntPtr instance);

    private ISpellCheckerFactory? _factory;
    private readonly List<SpellLanguage> _available = [];
    private readonly List<(string Tag, ISpellChecker Checker)> _active = [];
    private readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);

    public bool IsReady => _factory is not null && _available.Count > 0;
    public int ActiveCount => _active.Count;

    /// <summary>The languages there are, each once whichever countries it is
    /// installed for: what it is called in itself, and the one of them that
    /// fits this computer best.</summary>
    public IReadOnlyList<(string Key, string Name, string Tag)> Languages { get; private set; } = Array.Empty<(string, string, string)>();

    public CrossSpellChecker()
    {
        Reload();
    }

    /// <summary>Re-queries Windows' installed spell-check languages (e.g. after installing
    /// a new "Basic typing" language pack in Windows Settings) without restarting WinZap.</summary>
    public void Reload()
    {
        _available.Clear();
        _active.Clear();
        _factory = null;
        Languages = Array.Empty<(string, string, string)>();
        try
        {
            int hr = CoCreateInstance(SpellCheckerFactoryClass, IntPtr.Zero, ClsCtxInProcServer, SpellCheckerFactoryInterface, out IntPtr ptr);
            if (hr != 0 || ptr == IntPtr.Zero)
            {
                return;
            }
            try
            {
                _factory = (ISpellCheckerFactory)ComWrappers.GetOrCreateObjectForComInstance(ptr, CreateObjectFlags.None);
            }
            finally
            {
                Marshal.Release(ptr);
            }
            DiscoverLanguages();
        }
        catch (Exception error)
        {
            CrashLog.Write("initializing Windows spell checker", error);
            _factory = null;
        }
    }

    private void DiscoverLanguages()
    {
        if (_factory is null)
        {
            return;
        }
        List<string> rawTags = ReadEnumStrings(_factory.GetSupportedLanguages());
        if (rawTags.Count == 0)
        {
            return;
        }

        // Expose every installed regional dictionary (e.g. en-US and en-GB) so
        // users can select their preferred variant(s) in Settings -> Chats.
        string uiTag = CultureInfo.CurrentUICulture.Name;
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string tag in rawTags)
        {
            if (seenTags.Add(tag))
            {
                _available.Add(new SpellLanguage(tag, FriendlyName(tag)));
            }
        }

        // Put the user's current UI language first, then English, then alphabetical.
        string uiPrimary = PrimarySubtag(uiTag);
        _available.Sort((a, b) =>
        {
            int rankA = a.Tag.Equals(uiTag, StringComparison.OrdinalIgnoreCase) ? 0
                : PrimarySubtag(a.Tag).Equals(uiPrimary, StringComparison.OrdinalIgnoreCase) ? 1
                : PrimarySubtag(a.Tag).Equals("en", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
            int rankB = b.Tag.Equals(uiTag, StringComparison.OrdinalIgnoreCase) ? 0
                : PrimarySubtag(b.Tag).Equals(uiPrimary, StringComparison.OrdinalIgnoreCase) ? 1
                : PrimarySubtag(b.Tag).Equals("en", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
            int cmp = rankA.CompareTo(rankB);
            return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });
        Languages = _available
            .GroupBy(lang => PrimarySubtag(lang.Tag).ToLowerInvariant())
            .Select(group => (group.Key, FriendlyName(group.Key), PickPreferredTag(group.Key, group.Select(lang => lang.Tag).ToList(), uiTag, CultureInfo.CurrentCulture.Name)))
            .ToList();
    }

    /// <summary>Activates the selected languages (empty list = one default per installed language family).</summary>
    public void Configure(IReadOnlyList<string> selectedTags)
    {
        _active.Clear();
        if (_factory is null || _available.Count == 0)
        {
            return;
        }

        IEnumerable<string> wanted;
        if (selectedTags.Count == 0)
        {
            string uiTag = CultureInfo.CurrentUICulture.Name;
            string sysTag = CultureInfo.CurrentCulture.Name;
            wanted = _available
                .GroupBy(lang => PrimarySubtag(lang.Tag), StringComparer.OrdinalIgnoreCase)
                .Select(group => PickPreferredTag(group.Key, group.Select(l => l.Tag).ToList(), uiTag, sysTag));
        }
        else
        {
            wanted = selectedTags;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string tag in wanted)
        {
            if (string.IsNullOrWhiteSpace(tag) || !seen.Add(tag))
            {
                continue;
            }
            try
            {
                if (_factory.IsSupported(tag) != 0)
                {
                    ISpellChecker checker = _factory.CreateSpellChecker(tag);
                    foreach (string word in _ignored)
                    {
                        try { checker.Ignore(word); } catch (Exception) { }
                    }
                    _active.Add((tag, checker));
                }
            }
            catch (Exception error)
            {
                CrashLog.Write($"activating spell checker for \"{tag}\"", error);
            }
        }
    }

    /// <summary>Checks <paramref name="text"/> across all active languages and returns only
    /// words rejected by EVERY active language.</summary>
    public List<SpellIssue> Check(string text, int caretIndex = -1)
    {
        if (string.IsNullOrEmpty(text) || _active.Count == 0)
        {
            return [];
        }

        var perLanguage = new List<List<(int Start, int Length)>>(_active.Count);
        foreach ((string tag, ISpellChecker checker) in _active)
        {
            List<(int Start, int Length)> spans = [];
            try
            {
                IEnumSpellingError errors = checker.Check(text);
                while (errors.Next(out ISpellingError? err) == 0 && err is not null)
                {
                    int action = err.GetCorrectiveAction();
                    if (action == 0) // CORRECTIVE_ACTION_NONE
                    {
                        continue;
                    }
                    int start = (int)err.GetStartIndex();
                    int len = (int)err.GetLength();
                    if (start >= 0 && len > 0 && start + len <= text.Length)
                    {
                        spans.Add((start, len));
                    }
                }
            }
            catch (Exception error)
            {
                // If one checker fails unexpectedly, log and skip flagging rather than producing false positives.
                CrashLog.Write($"spell checking \"{tag}\"", error);
                return [];
            }

            // If ANY active language says the whole text has zero errors, nothing is misspelled.
            if (spans.Count == 0)
            {
                return [];
            }
            perLanguage.Add(spans);
        }

        List<(int Start, int Length)> common = IntersectSpans(perLanguage);
        if (common.Count == 0)
        {
            return [];
        }

        var result = new List<SpellIssue>(common.Count);
        foreach ((int start, int length) in common)
        {
            // Don't flash red squiggles under the word the user is actively typing.
            if (caretIndex >= start && caretIndex <= start + length)
            {
                continue;
            }
            if (ShouldSkipWord(text, start, length))
            {
                continue;
            }
            string word = text.Substring(start, length);
            if (_ignored.Contains(word))
            {
                continue;
            }
            result.Add(new SpellIssue(start, length, word));
        }
        return result;
    }

    /// <summary>Returns merged replacement suggestions from all active languages,
    /// prioritizing the language that best fits the surrounding sentence.</summary>
    public List<string> Suggest(string word, string contextText = "", int maxCount = 6)
    {
        if (string.IsNullOrWhiteSpace(word) || _active.Count == 0)
        {
            return [];
        }

        // Order languages by how well they accept the surrounding message (fewer errors = higher priority).
        List<(string Tag, ISpellChecker Checker)> ordered = _active;
        if (_active.Count > 1 && contextText.Length > word.Length)
        {
            ordered = _active
                .Select(entry => (entry, errors: CountErrors(entry.Checker, contextText)))
                .OrderBy(pair => pair.errors)
                .Select(pair => pair.entry)
                .ToList();
        }

        var buckets = new List<List<string>>(ordered.Count);
        foreach ((_, ISpellChecker checker) in ordered)
        {
            try
            {
                List<string> list = ReadEnumStrings(checker.Suggest(word), maxCount);
                if (list.Count > 0)
                {
                    buckets.Add(list);
                }
            }
            catch (Exception)
            {
            }
        }

        // Interleave top candidates across languages (best-fit language gets #1 first).
        var merged = new List<string>(maxCount);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int rank = 0; merged.Count < maxCount; rank++)
        {
            bool any = false;
            foreach (List<string> bucket in buckets)
            {
                if (rank < bucket.Count)
                {
                    any = true;
                    string candidate = bucket[rank];
                    if (seen.Add(candidate))
                    {
                        merged.Add(candidate);
                        if (merged.Count >= maxCount)
                        {
                            break;
                        }
                    }
                }
            }
            if (!any)
            {
                break;
            }
        }
        return merged;
    }

    /// <summary>Adds a word to Windows' persistent user dictionary for all active languages.</summary>
    public void AddToDictionary(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return;
        }
        _ignored.Add(word);
        foreach ((_, ISpellChecker checker) in _active)
        {
            try { checker.Add(word); } catch (Exception) { }
        }
    }

    /// <summary>Ignores a word for the current WinZap session across all active languages.</summary>
    public void Ignore(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return;
        }
        _ignored.Add(word);
        foreach ((_, ISpellChecker checker) in _active)
        {
            try { checker.Ignore(word); } catch (Exception) { }
        }
    }

    /// <summary>Keeps only spans from the first list that overlap at least one error span in
    /// EVERY other language's list. Handles differing word-breakers (e.g. apostrophes like
    /// "don't" or "Türkiye'de") without false positives.</summary>
    internal static List<(int Start, int Length)> IntersectSpans(IReadOnlyList<List<(int Start, int Length)>> perLanguage)
    {
        if (perLanguage.Count == 0)
        {
            return [];
        }
        if (perLanguage.Count == 1)
        {
            return perLanguage[0];
        }
        var kept = new List<(int Start, int Length)>();
        foreach ((int start, int length) in perLanguage[0])
        {
            int end = start + length;
            bool rejectedByAll = true;
            for (int lang = 1; lang < perLanguage.Count; lang++)
            {
                bool overlaps = false;
                foreach ((int oStart, int oLen) in perLanguage[lang])
                {
                    int oEnd = oStart + oLen;
                    if (oStart < end && oEnd > start)
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (!overlaps)
                {
                    rejectedByAll = false;
                    break;
                }
            }
            if (rejectedByAll)
            {
                kept.Add((start, length));
            }
        }
        return kept;
    }

    /// <summary>Skips URLs, emails, @mentions, :shortcodes, numbers, 1-char words,
    /// and ALL-CAPS acronyms so chat messages don't get noisy false squiggles.</summary>
    internal static bool ShouldSkipWord(string text, int start, int length)
    {
        if (length <= 1 || start < 0 || start + length > text.Length)
        {
            return true;
        }

        // Expand to the full whitespace-delimited token to detect URLs, emails, @mentions, :shortcodes.
        int tokStart = start;
        while (tokStart > 0 && !char.IsWhiteSpace(text[tokStart - 1]))
        {
            tokStart--;
        }
        int tokEnd = start + length;
        while (tokEnd < text.Length && !char.IsWhiteSpace(text[tokEnd]))
        {
            tokEnd++;
        }
        ReadOnlySpan<char> token = text.AsSpan(tokStart, tokEnd - tokStart);
        if (token.Length > 0 && token[0] is '@' or ':' or '#')
        {
            return true;
        }
        if (token.Contains("://", StringComparison.Ordinal)
            || token.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            || token.Contains('@'))
        {
            return true;
        }

        // Skip tokens containing digits (versions, handles, "2x", "3rd") or ALL-CAPS acronyms ("PDF", "AOT").
        ReadOnlySpan<char> word = text.AsSpan(start, length);
        bool hasLetter = false;
        bool allUpper = true;
        foreach (char ch in word)
        {
            if (char.IsDigit(ch))
            {
                return true;
            }
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                if (!char.IsUpper(ch))
                {
                    allUpper = false;
                }
            }
        }
        return !hasLetter || allUpper;
    }

    private static int CountErrors(ISpellChecker checker, string text)
    {
        int count = 0;
        try
        {
            IEnumSpellingError errors = checker.Check(text);
            while (errors.Next(out ISpellingError? err) == 0 && err is not null)
            {
                if (err.GetCorrectiveAction() != 0)
                {
                    count++;
                }
            }
        }
        catch (Exception)
        {
            return int.MaxValue;
        }
        return count;
    }

    private static List<string> ReadEnumStrings(IEnumString enumerator, int limit = 256)
    {
        var items = new List<string>();
        while (items.Count < limit)
        {
            int hr = enumerator.Next(1, out IntPtr ptr, out uint fetched);
            if (hr != 0 || fetched == 0 || ptr == IntPtr.Zero)
            {
                break;
            }
            try
            {
                string? value = Marshal.PtrToStringUni(ptr);
                if (!string.IsNullOrEmpty(value))
                {
                    items.Add(value);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(ptr);
            }
        }
        return items;
    }

    internal static string PrimarySubtag(string tag)
    {
        int dash = tag.IndexOf('-');
        return dash > 0 ? tag[..dash] : tag;
    }

    private static string PickPreferredTag(string primary, List<string> bucket, string uiTag, string sysTag)
    {
        foreach (string preferred in new[] { uiTag, sysTag, primary.Equals("en", StringComparison.OrdinalIgnoreCase) ? "en-US" : $"{primary}-{primary.ToUpperInvariant()}" })
        {
            string? match = bucket.FirstOrDefault(tag => tag.Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }
        return bucket[0];
    }

    private static string FriendlyName(string tag)
    {
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(tag);
            string name = culture.NativeName;
            if (name.Length > 0)
            {
                // Capitalize the first character (e.g. "türkçe" -> "Türkçe").
                return char.ToUpper(name[0], culture) + name[1..];
            }
        }
        catch (Exception)
        {
        }
        return tag;
    }

    // --- Windows spellcheck.h COM interfaces (AOT-safe source-generated COM) ---

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("00000101-0000-0000-C000-000000000046")]
    internal partial interface IEnumString
    {
        [PreserveSig]
        int Next(uint celt, out IntPtr rgelt, out uint pceltFetched);

        [PreserveSig]
        int Skip(uint celt);

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int Clone(out IntPtr ppenum);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3")]
    internal partial interface ISpellingError
    {
        uint GetStartIndex();
        uint GetLength();
        int GetCorrectiveAction();
        IntPtr GetReplacement();
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
    internal partial interface IEnumSpellingError
    {
        [PreserveSig]
        int Next(out ISpellingError? value);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
    internal partial interface ISpellChecker
    {
        IntPtr GetLanguageTag();
        IEnumSpellingError Check(string text);
        IEnumString Suggest(string word);
        void Add(string word);
        void Ignore(string word);
        void AutoCorrect(string from, string to);
        byte GetOptionValue(string optionId);
        IEnumString GetOptionIds();
        IntPtr GetId();
        IntPtr GetLocalizedName();
        uint AddSpellCheckerChanged(IntPtr handler);
        void RemoveSpellCheckerChanged(uint eventCookie);
        IntPtr GetOptionDescription(string optionId);
        IEnumSpellingError ComprehensiveCheck(string text);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
    internal partial interface ISpellCheckerFactory
    {
        IEnumString GetSupportedLanguages();
        int IsSupported(string languageTag);
        ISpellChecker CreateSpellChecker(string languageTag);
    }
}
