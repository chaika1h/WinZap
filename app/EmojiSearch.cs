namespace WinZap;

/// <summary>
/// Finds emoji by what is typed: their shortcodes, and their names and
/// keywords in English and in the language in use (Unicode's CLDR lists, in
/// Assets/Emoji). The word typed is looked for whole first, then at the start
/// of a shortcode, name or keyword, then at the start of a word in one; never
/// inside a word ("sad" isn't found in "işadamı"). Among those found alike,
/// the ones used lately come first, then the ones most people use.
/// </summary>
internal sealed class EmojiSearch
{
    /// <summary>The emoji people send most, the most sent first. The rest
    /// keep Unicode's order after them.</summary>
    private static readonly string[] Favourites = (
        "😂 ❤️ 🤣 👍 😭 🙏 😘 🥰 😍 😊 🎉 😁 💕 🥺 😅 🔥 ☺️ 🤦 🤷 🙄 😆 🤗 😉 🎂 🤔 👏 🙂 😳 🥳 😎 👌 💜 😔 💪 ✨ 💖 👀 😋 😏 😢 " +
        "👉 💗 😩 💯 🌹 💞 🎈 💙 😃 😡 💐 😜 🙈 🤞 😄 🤤 🙌 🤪 ❣️ 😀 🇹🇷 💋 💀 👇 💔 😌 💓 🤩 🙃 😬 😱 😴 🤭 😐 🌞 😒 😇 🌸 😈 🎶 " +
        "✌️ 🎊 🥵 😞 💚 ☀️ 🖤 💰 😚 👑 🎁 💥 🙋 ☹️ 😑 🥴 👈 💩 ✅ 👋 🤮 😤 🤢 🎵 💛 😕 🤝 👊 🫶 🫡 😮 😯 🤯 🥶 😷 🤒").Split(' ');

    /// <summary>An emoji's shortcodes, and all its names and keywords, each
    /// set in one text: "|heart|red heart|", ready to be searched. A flag's
    /// "bayrak: Türkiye" is two, its country as good as a name.</summary>
    private readonly record struct Entry(string Emoji, string Codes, string Words, int Favourite);

    private readonly Entry[] _entries;
    private readonly Func<string, string> _plain;

    /// <param name="emoji">Every emoji, in order, with its name and shortcodes.</param>
    /// <param name="files">The languages' lists (<see cref="Lines"/>); one that isn't there is left out.</param>
    /// <param name="plain">Takes case and accents off, one letter for one.</param>
    public EmojiSearch(IReadOnlyList<(string Emoji, string Name, string[] Codes)> emoji, IEnumerable<string> files, Func<string, string> plain)
    {
        _plain = plain;
        var favourites = new Dictionary<string, int>();
        for (int i = 0; i < Favourites.Length; i++)
        {
            favourites.TryAdd(Bare(Favourites[i]), i);
        }
        var listed = new Dictionary<string, string>();
        foreach (string file in files)
        {
            foreach ((string key, string name, string keywords) in Lines(file))
            {
                listed[key] = listed.GetValueOrDefault(key, "") + name + "|" + keywords + "|";
            }
        }
        _entries = emoji.Select(entry =>
        {
            string key = Bare(entry.Emoji);
            return new Entry(
                key,
                Joined(entry.Codes),
                Joined((entry.Name + "|" + listed.GetValueOrDefault(key, "")).Split('|')),
                favourites.GetValueOrDefault(key, int.MaxValue));
        }).ToArray();
    }

    /// <summary>An emoji without the emoji-style mark (U+FE0F), which lists
    /// give or leave out as they please.</summary>
    public static string Bare(string emoji) => emoji.Replace("\uFE0F", "");

    /// <summary>Where a language's list is.</summary>
    public static string NamesFile(string language) => Path.Combine(AppContext.BaseDirectory, "Assets", "Emoji", language + ".tsv");

    /// <summary>A language's list: "emoji, name, keyword|keyword…" a line,
    /// with tabs between; nothing when there is none.</summary>
    public static IEnumerable<(string Key, string Name, string Keywords)> Lines(string file)
    {
        if (!File.Exists(file))
        {
            yield break;
        }
        foreach (string line in File.ReadLines(file))
        {
            string[] parts = line.Split('\t');
            if (parts.Length >= 3 && !line.StartsWith('#'))
            {
                yield return (Bare(parts[0]), parts[1], parts[2]);
            }
        }
    }

    /// <summary>The emoji a search finds, best first, as their places in the
    /// list given. Several words ("mutlu yüz") are looked for as they stand,
    /// then each on its own.</summary>
    /// <param name="recent">The emoji used lately, the last one first.</param>
    public List<int> Find(string typed, IEnumerable<string> recent)
    {
        string query = Spaced(_plain(typed.Trim(' ', ':')));
        if (query.Length == 0)
        {
            return new List<int>();
        }
        var used = new Dictionary<string, int>();
        foreach (string emoji in recent)
        {
            used.TryAdd(Bare(emoji), used.Count);
        }
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Pattern whole = new(query);
        Pattern[] each = words.Length > 1 ? words.Select(word => new Pattern(word)).ToArray() : [];
        var found = new List<(int Rank, int Used, int Favourite, int Place)>();
        for (int i = 0; i < _entries.Length; i++)
        {
            Entry entry = _entries[i];
            int last = used.GetValueOrDefault(entry.Emoji, int.MaxValue);
            bool common = last != int.MaxValue || entry.Favourite != int.MaxValue;
            int? rank = Rank(entry, whole, common);
            if (rank is null && each.Length > 0 && each.All(word => Rank(entry, word, common) is not null))
            {
                rank = 6;
            }
            if (rank is int at)
            {
                found.Add((at, last, entry.Favourite, i));
            }
        }
        found.Sort();
        return found.ConvertAll(match => match.Place);
    }

    /// <summary>What is looked for, with the marks that say where: a whole
    /// one, one's start, a word's start.</summary>
    private readonly struct Pattern(string query)
    {
        public readonly string Whole = "|" + query + "|";
        public readonly string Start = "|" + query;
        public readonly string Word = " " + query;
    }

    /// <summary>How well an emoji matches; the lower, the better. The word
    /// itself first: of a common emoji (its shortcode, then its name or a
    /// keyword), then of a rare one, so ":ok" gives 👌 before 🆗.</summary>
    private static int? Rank(in Entry entry, in Pattern query, bool common)
    {
        if (entry.Codes.Contains(query.Whole, StringComparison.Ordinal))
        {
            return common ? 0 : 2;
        }
        if (entry.Words.Contains(query.Whole, StringComparison.Ordinal))
        {
            return common ? 1 : 3;
        }
        if (entry.Codes.Contains(query.Start, StringComparison.Ordinal) || entry.Words.Contains(query.Start, StringComparison.Ordinal))
        {
            return 4;
        }
        return entry.Codes.Contains(query.Word, StringComparison.Ordinal) || entry.Words.Contains(query.Word, StringComparison.Ordinal) ? 5 : null;
    }

    private string Joined(IEnumerable<string> terms) =>
        "|" + string.Join('|', terms.SelectMany(term => term.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(term => Spaced(_plain(term))).Distinct()) + "|";

    /// <summary>"broken_heart" as "broken heart", so its words are found too;
    /// "-1" stays as it is.</summary>
    private static string Spaced(string text) =>
        text.StartsWith('-') ? text : text.Replace('_', ' ').Replace('-', ' ');
}
