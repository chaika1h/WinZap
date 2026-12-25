using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// Emoji suggestions as the message is typed: ":" (at the start or after a
/// non-alphanumeric character) and two or more letters bring up to six emoji
/// above the message bar, each with its name and shortcode — matching WhatsApp
/// Desktop so bare ":" and emoticons like ":D" or ":-D" never hijack Enter.
/// "@" brings up a group's people the same way, "/" the quick replies.
/// Up and Down pick, Enter or Tab put it in, Escape closes; typing goes on in
/// the message box all the while.
/// </summary>
public sealed partial class MainWindow
{
    private const int SuggestLimit = 6;

    /// <summary>What the list offers: emoji for ":", people for "@", quick replies for "/".</summary>
    private enum Suggesting { None, Emoji, People, Replies }

    /// <summary>Every emoji in order, with its name (lower case) and shortcodes.</summary>
    private List<(string Emoji, string Name, string[] Codes)> _emojiCodes = new();
    private SuggestList? _suggest;
    private Suggesting _suggesting;
    private List<(string Emoji, string Code, string Name)> _suggestions = new();
    /// <summary>What those were found for: one letter typed is told of twice
    /// (the text, then the caret), and looked for once.</summary>
    private string? _suggestQuery;
    /// <summary>Where the ":" is, and the caret, while suggesting.</summary>
    private (int Start, int End)? _suggestFor;
    /// <summary>A ":" closed with Escape: not offered again until another.</summary>
    private int _suggestDismissed = -1;
    private bool _suggestAsked;
    private List<(string Id, string Name, string Number)> _mentionFound = new();
    private List<(string Key, string Text)> _quickReplyFound = new();
    /// <summary>Each group's members for "@", as the engine listed them.</summary>
    private readonly Dictionary<string, List<(string Id, string Name, string Number)>> _mentionMembers = new();
    private readonly HashSet<string> _mentionAsked = new();
    /// <summary>The people picked into the message being written: the name
    /// shown after "@", and who it is.</summary>
    private readonly List<(string Label, string Id)> _composeMentions = new();
    /// <summary>Re-runs the media send caption's "@" mention popup when group members arrive.</summary>
    private Action? _mediaMentionRefresh;

    private void BuildEmojiSuggestions()
    {
        _suggest = new SuggestList(_ => PickSuggestion());
        // Over the bottom of the chat, just above the message bar.
        Grid.SetRow(_suggest.Card, Grid.GetRow(MessageList));
        Canvas.SetZIndex(_suggest.Card, 50);
        ConversationView.Children.Add(_suggest.Card);
        Composer.TextChanged += (_, _) => UpdateEmojiSuggestions();
        Composer.SelectionChanged += (_, _) => UpdateEmojiSuggestions();

        Composer.LostFocus += (_, _) =>
        {
            // A click on a suggestion may take the focus first: closed a moment
            // after, unless it is that, or the focus came back.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (Composer.FocusState == FocusState.Unfocused && _suggest is not { Pressed: true })
                {
                    HideEmojiSuggestions();
                }
            });
        };
    }

    /// <summary>The ":query" the caret is at the end of: from the ":" (at the
    /// start or after anything but a letter or digit) through the caret, with
    /// at least two shortcode characters so bare ":" and emoticons like ":D"
    /// or ":-D" don't open the suggestion list.</summary>
    private static (int Start, string Query)? ActiveEmojiQuery(string text, int caret)
    {
        if (caret < 3 || caret > text.Length)
        {
            return null;
        }
        int at = caret - 1;
        while (at >= 0 && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '-' or '+'))
        {
            at--;
        }
        if (at < 0 || text[at] != ':' || (at > 0 && char.IsLetterOrDigit(text[at - 1])))
        {
            return null;
        }
        string query = text[(at + 1)..caret];
        if (query.Length < 2 || query[0] == '-')
        {
            return null;
        }
        // Don't pop up suggestions on repeated-letter emoticons like ":DD", ":DDD", ":pp", ":oo".
        char first = char.ToLowerInvariant(query[0]);
        if (first is 'd' or 'p' or 'o' or 's' or 'x' or 'v' && query.All(c => char.ToLowerInvariant(c) == first))
        {
            return null;
        }
        return (at, query);
    }

    // --- finding emoji --------------------------------------------------------------

    private Task<EmojiSearch>? _emojiFinder;
    private string _emojiFinderFor = "";

    /// <summary>The emoji search, over the list the engine sent and the names
    /// in English and the language in use. Made off the window's thread, as
    /// soon as the emoji come: it takes long enough to be felt while typing.</summary>
    private Task<EmojiSearch> EmojiFinder()
    {
        if (_emojiFinder is null || _emojiFinderFor != Strings.Current)
        {
            _emojiFinderFor = Strings.Current;
            List<(string Emoji, string Name, string[] Codes)> emoji = _emojiCodes;
            string[] files = new[] { "en", Strings.Current }.Distinct().Select(EmojiNamesFile).ToArray();
            _emojiFinder = Task.Run(() => new EmojiSearch(emoji, files, Fold));
        }
        return _emojiFinder;
    }

    private static string EmojiNamesFile(string language) => AssetPath(Path.Combine("Emoji", language + ".tsv"));

    /// <summary>The emoji a search finds, best first, each with its name and
    /// shortcodes: one search for the ":" list, the emoji panel, the
    /// reactions, the About picker and the stickers.</summary>
    private IEnumerable<(string Emoji, string Name, string[] Codes)> EmojisFor(string query) =>
        EmojiFinder().Result
            .Find(query, _settings.RecentEmoji.Select(emoji => _emojiBase.GetValueOrDefault(emoji, emoji)))
            .Select(place => _emojiCodes[place]);

    /// <summary>The emoji came, or came again: found by what they are called
    /// from now on, and offered for the ":" already typed.</summary>
    private void EmojiListed()
    {
        _emojiFinder = null;
        _suggestQuery = null;
        EmojiFinder().ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (Composer.FocusState != FocusState.Unfocused)
            {
                UpdateEmojiSuggestions();
            }
        }), TaskScheduler.Default);
    }

    private Dictionary<string, string>? _emojiLocal;
    private string _emojiLocalFor = "";

    /// <summary>An emoji's name in the language in use, from
    /// Assets/Emoji/&lt;language&gt;.tsv (null in English, whose names the
    /// engine sends, or for one not listed).</summary>
    private string? LocalEmojiName(string emoji)
    {
        if (_emojiLocalFor != Strings.Current)
        {
            _emojiLocalFor = Strings.Current;
            _emojiLocal = null;
            if (Strings.Current != "en")
            {
                _emojiLocal = new Dictionary<string, string>();
                foreach ((string key, string name, _) in EmojiSearch.Lines(EmojiNamesFile(Strings.Current)))
                {
                    _emojiLocal[key] = name;
                }
            }
        }
        return _emojiLocal?.GetValueOrDefault(EmojiSearch.Bare(emoji)) is { Length: > 0 } found ? found : null;
    }

    private (string Emoji, string Code, string Name) Suggestion((string Emoji, string Name, string[] Codes) emoji) =>
        (PreferredEmoji(emoji.Emoji), ":" + (emoji.Codes.FirstOrDefault() ?? emoji.Name.Replace(' ', '_').Replace('-', '_')) + ":",
            LocalEmojiName(emoji.Emoji) ?? emoji.Name);

    /// <summary>The "@query" the caret is at the end of, in a group: from the
    /// "@" (at the start or after anything but a letter or digit) through
    /// the caret, on one line.</summary>
    private static (int Start, string Query)? ActiveMention(string text, int caret)
    {
        if (caret < 1 || caret > text.Length)
        {
            return null;
        }
        int at = text.LastIndexOf('@', caret - 1);
        if (at < 0 || (at > 0 && char.IsLetterOrDigit(text[at - 1])))
        {
            return null;
        }
        string query = text[(at + 1)..caret];
        // A name has a space or two in it at most; a line break ends it.
        if (query.Contains('\n') || query.Contains('\r') || query.Count(c => c == ' ') > 2)
        {
            return null;
        }
        return (at, query);
    }

    /// <summary>The "/query" the caret is at the end of: "/" at start or after
    /// whitespace (never mid-URL), followed by letters, digits, "_", or "-".</summary>
    private static (int Start, string Query)? ActiveQuickReply(string text, int caret)
    {
        if (caret < 1 || caret > text.Length)
        {
            return null;
        }
        int at = caret - 1;
        while (at >= 0 && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '-'))
        {
            at--;
        }
        if (at < 0 || text[at] != '/' || (at > 0 && !char.IsWhiteSpace(text[at - 1])))
        {
            return null;
        }
        return (at, text[(at + 1)..caret]);
    }

    /// <summary>Whether the "@" at <paramref name="at"/> is a name already
    /// picked ("@Ali " as it went in), which isn't asked about again; a longer
    /// one that starts as it does ("@Alican") is.</summary>
    private static bool AlreadyPicked(string text, int at, List<(string Label, string Id)> mentions) =>
        mentions.Any(picked =>
        {
            int after = at + 1 + picked.Label.Length;
            return string.CompareOrdinal(text, at + 1, picked.Label, 0, picked.Label.Length) == 0
                && (after >= text.Length || !char.IsLetterOrDigit(text[after]));
        });

    private void UpdateEmojiSuggestions()
    {
        if (_suggest is null)
        {
            return;
        }
        string text = Composer.Text;
        int caret = Composer.SelectionLength == 0 ? Composer.SelectionStart : -1;
        (int Start, string Query)? mention = _open is { IsGroup: true } ? ActiveMention(text, caret) : null;
        (int Start, string Query)? quickReply = _settings.QuickReplies.Count > 0 ? ActiveQuickReply(text, caret) : null;
        if (mention is (int pickedAt, _) && AlreadyPicked(text, pickedAt, _composeMentions))
        {
            mention = null;
        }
        if (_suggestDismissed >= 0
            && mention?.Start != _suggestDismissed
            && quickReply?.Start != _suggestDismissed
            && ActiveEmojiQuery(text, caret)?.Start != _suggestDismissed)
        {
            // Away from the one closed with Escape: the next one is offered.
            _suggestDismissed = -1;
        }
        if (_open is { IsGroup: true } group && mention is (int mentionAt, string who) && mentionAt != _suggestDismissed)
        {
            List<(string Id, string Name, string Number)>? people = MatchMentionMembers(group, who);
            if (people is null || people.Count == 0)
            {
                HideEmojiSuggestions();
                return;
            }
            _mentionFound = people;
            Suggest(Suggesting.People, mentionAt, caret, people.ConvertAll(person => person.Id), at => MentionRow(group, people[at], who));
            return;
        }

        if (quickReply is (int slashAt, string slashQuery) && slashAt != _suggestDismissed)
        {
            string q = slashQuery.ToLowerInvariant();
            List<(string Key, string Text)> replies = _settings.QuickReplies
                .Select(pair => (Key: pair.Key, Text: pair.Value, Score: QuickReplyScore(pair.Key, pair.Value, q)))
                .Where(item => item.Score is not null)
                .OrderBy(item => item.Score)
                .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .Take(SuggestLimit)
                .Select(item => (item.Key, item.Text))
                .ToList();
            if (replies.Count == 0)
            {
                HideEmojiSuggestions();
                return;
            }
            _quickReplyFound = replies;
            Suggest(Suggesting.Replies, slashAt, caret, replies.ConvertAll(reply => reply.Key), at => ReplyRow(replies[at], slashQuery));
            return;
        }

        if (ActiveEmojiQuery(text, caret) is not (int start, string query) || start == _suggestDismissed)
        {
            HideEmojiSuggestions();
            return;
        }
        if (_emojiCodes.Count == 0 || !EmojiFinder().IsCompleted)
        {
            // The list comes with the panel's emoji: asked for once, and back
            // here when it is ready to be searched (EmojiListed).
            if (_emojiCodes.Count == 0 && !_suggestAsked)
            {
                _suggestAsked = true;
                Engine.GetEmoji();
            }
            HideEmojiSuggestions();
            return;
        }
        if (_suggesting == Suggesting.Emoji && query == _suggestQuery && _suggestFor?.Start == start)
        {
            _suggestFor = (start, caret);
            return;
        }
        List<(string Emoji, string Code, string Name)> found = EmojisFor(query).Take(SuggestLimit).Select(Suggestion).ToList();
        if (found.Count == 0)
        {
            HideEmojiSuggestions();
            return;
        }
        _suggestions = found;
        _suggestQuery = query;
        Suggest(Suggesting.Emoji, start, caret, found.ConvertAll(emoji => emoji.Emoji), at => EmojiRow(found[at], query));
    }

    /// <summary>The list up with these, over the character they are for.</summary>
    private void Suggest(Suggesting what, int start, int caret, List<string> keys, Func<int, SuggestRow> row)
    {
        _suggesting = what;
        _suggestFor = (start, caret);
        _suggest?.Show(what.ToString(), keys, row, Composer, start);
    }

    private static int? QuickReplyScore(string key, string value, string query)
    {
        if (query.Length == 0)
        {
            return 0;
        }
        string k = key.ToLowerInvariant();
        if (k == query)
        {
            return 0;
        }
        if (k.StartsWith(query, StringComparison.Ordinal))
        {
            return 1;
        }
        if (k.Contains(query, StringComparison.Ordinal))
        {
            return 2;
        }
        return value.Contains(query, StringComparison.OrdinalIgnoreCase) ? 3 : null;
    }

    private void HideEmojiSuggestions()
    {
        _suggestFor = null;
        _suggesting = Suggesting.None;
        _suggestQuery = null;
        _suggestions = new();
        _mentionFound = new();
        _quickReplyFound = new();
        _suggest?.Hide();
    }

    /// <summary>An emoji's row: its name, what was typed of it picked out, and
    /// its shortcode at the far side.</summary>
    private static SuggestRow EmojiRow((string Emoji, string Code, string Name) emoji, string query) => new(
        () => new TextBlock
        {
            Text = emoji.Emoji,
            FontSize = 22,
            Width = 28,
            TextAlignment = TextAlignment.Center,
            FontFamily = Res<FontFamily>("EmojiFontFamily") ?? new FontFamily("Segoe UI Emoji"),
            VerticalAlignment = VerticalAlignment.Center,
        },
        emoji.Name,
        NameMatch(emoji.Name, query),
        emoji.Code);

    /// <summary>A quick reply's row: its key, and the start of what it says.</summary>
    private static SuggestRow ReplyRow((string Key, string Text) reply, string query)
    {
        int at = query.Length > 0 ? reply.Key.IndexOf(query, StringComparison.OrdinalIgnoreCase) : -1;
        return new SuggestRow(null, "/" + reply.Key, at < 0 ? null : new[] { (at + 1, query.Length) }, Format.OneLine(reply.Text), Follows: true);
    }

    private void PickSuggestion()
    {
        switch (_suggesting)
        {
            case Suggesting.Emoji:
                PickEmojiSuggestion();
                break;
            case Suggesting.People:
                PickMention();
                break;
            case Suggesting.Replies:
                PickQuickReply();
                break;
        }
    }

    /// <summary>The ":query" replaced by the picked emoji, the caret after it.</summary>
    private void PickEmojiSuggestion()
    {
        if (_suggestFor is not (int start, int end) || _suggest?.Selected is not int at || at >= _suggestions.Count)
        {
            return;
        }
        string emoji = _suggestions[at].Emoji;
        string text = Composer.Text;
        end = Math.Clamp(end, start, text.Length);
        HideEmojiSuggestions();
        Composer.Text = text[..start] + emoji + text[end..];
        Composer.SelectionStart = start + emoji.Length;
        Composer.SelectionLength = 0;
        Composer.Focus(FocusState.Programmatic);
        _settings.RecentEmoji.Remove(emoji);
        _settings.RecentEmoji.Insert(0, emoji);
        if (_settings.RecentEmoji.Count > RecentLimit)
        {
            _settings.RecentEmoji.RemoveRange(RecentLimit, _settings.RecentEmoji.Count - RecentLimit);
        }
        _settings.Save();
    }

    /// <summary>Keys in the message box while suggesting; true when taken.</summary>
    private bool EmojiSuggestionKey(VirtualKey key)
    {
        if (_suggestFor is not (int start, _) || _suggest is not { Open: true } list)
        {
            return false;
        }
        switch (key)
        {
            case VirtualKey.Down:
                list.Move(1);
                return true;
            case VirtualKey.Up:
                list.Move(-1);
                return true;
            case VirtualKey.Enter:
            case VirtualKey.Tab:
                PickSuggestion();
                return true;
            case VirtualKey.Escape:
                _suggestDismissed = start;
                HideEmojiSuggestions();
                return true;
            default:
                return false;
        }
    }

    private void PickQuickReply()
    {
        if (_suggestFor is not (int start, int end) || _suggest?.Selected is not int at || at >= _quickReplyFound.Count)
        {
            return;
        }
        string snippet = _quickReplyFound[at].Text;
        string text = Composer.Text;
        end = Math.Clamp(end, start, text.Length);
        HideEmojiSuggestions();
        Composer.Text = text[..start] + snippet + text[end..];
        Composer.SelectionStart = start + snippet.Length;
        Composer.SelectionLength = 0;
        Composer.Focus(FocusState.Programmatic);
    }

    // --- "@" mentions ----------------------------------------------------------------

    /// <summary>The "mention_members" event: a group's people for "@".</summary>
    private void MentionMembersArrived(System.Text.Json.JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        _mentionMembers[chat] = json.GetProperty("members").EnumerateArray()
            .Select(member => (
                member.GetProperty("id").GetString() ?? "",
                member.GetProperty("name").GetString() ?? "",
                member.TryGetProperty("number", out System.Text.Json.JsonElement number) ? number.GetString() ?? "" : ""))
            .Where(member => member.Item1.Length > 0)
            .ToList();
        _mentionAsked.Remove(chat);
        // Asked for by a group call (whom it rings).
        GroupCallMembersArrived(chat, _mentionMembers[chat]);
        _membersArrived?.Invoke();
        if (_open?.Id == chat)
        {
            UpdateEmojiSuggestions();
            _mediaMentionRefresh?.Invoke();
        }
    }

    /// <summary>Group members matching <paramref name="who"/> for "@", requesting
    /// the roster from the engine on first use (returns null while loading).</summary>
    private List<(string Id, string Name, string Number)>? MatchMentionMembers(ChatItem? group, string who)
    {
        if (group is not { IsGroup: true })
        {
            return null;
        }
        if (!_mentionMembers.TryGetValue(group.Id, out List<(string Id, string Name, string Number)>? members))
        {
            if (_mentionAsked.Add(group.Id))
            {
                Engine.MentionMembers(group.Id);
            }
            return null;
        }
        string trimmed = who.Trim();
        string digits = new(who.Where(char.IsAsciiDigit).ToArray());
        List<(string Id, string Name, string Number)> people = members
            .Where(member => trimmed.Length == 0
                || NameMatch(member.Name.TrimStart('~'), trimmed) is not null
                || (digits.Length >= 3 && member.Number.Contains(digits, StringComparison.Ordinal)))
            .ToList();
        // @all first: everyone in the group is mentioned.
        if (EveryoneMatches(trimmed))
        {
            people.Insert(0, (EveryoneId, "all", ""));
        }
        return people;
    }

    /// <summary>Somebody's row: their picture, their name, and their number at
    /// the far side when they aren't saved. "@all" is everyone, and how many
    /// that tells.</summary>
    private SuggestRow MentionRow(ChatItem group, (string Id, string Name, string Number) person, string who)
    {
        if (person.Id == EveryoneId)
        {
            int others = _mentionMembers.TryGetValue(group.Id, out List<(string Id, string Name, string Number)>? members)
                ? members.Count(member => member.Id != _me)
                : 0;
            string everyone = Strings.T("Everyone");
            return new SuggestRow(
                () => new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = Res<Brush>("AccentFillColorDefaultBrush"),
                    Child = new FontIcon { Glyph = "\uE716", FontSize = 14, Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush") },
                },
                everyone,
                NameMatch(everyone, who),
                string.Format(Strings.T("Notifies {0} people"), others));
        }
        return new SuggestRow(
            () => Picture(person.Id, person.Name.TrimStart('~'), false, 28),
            person.Name,
            NameMatch(person.Name, who),
            person.Number.Length > 0 && !person.Name.StartsWith('+') ? Phone.Format(person.Number) : "");
    }

    /// <summary>"@query" becomes "@Name ", kept to be sent as WhatsApp sends
    /// a mention ("@" and the number, and who it is beside the text).</summary>
    private void PickMention()
    {
        if (_suggestFor is not (int start, int end) || _suggest?.Selected is not int at || at >= _mentionFound.Count)
        {
            return;
        }
        (string id, string name, _) = _mentionFound[at];
        string label = name.TrimStart('~');
        string text = Composer.Text;
        end = Math.Clamp(end, start, text.Length);
        HideEmojiSuggestions();
        string inserted = "@" + label + " ";
        Composer.Text = text[..start] + inserted + text[end..];
        Composer.SelectionStart = start + inserted.Length;
        Composer.SelectionLength = 0;
        Composer.Focus(FocusState.Programmatic);
        _composeMentions.RemoveAll(mention => mention.Id == id);
        _composeMentions.Add((label, id));
    }

    /// <summary>Replaces each picked "@Name" in <paramref name="text"/> with
    /// "@" and the member's number (or private id) as WhatsApp expects, and
    /// collects the mentioned JIDs (including everyone on "@all").</summary>
    private (string Text, List<string> Mentions) ResolveMentions(
        string text,
        ChatItem? chat,
        IReadOnlyList<(string Label, string Id)> picked)
    {
        var mentioned = new List<string>();
        // "@all" in a group (picked or typed): everyone in it is mentioned,
        // so each is told as a mention is; the words stay "@all".
        if (chat is { IsGroup: true } && EveryoneTag().IsMatch(text)
            && _mentionMembers.TryGetValue(chat.Id, out List<(string Id, string Name, string Number)>? members))
        {
            mentioned.AddRange(members.Select(member => member.Id).Where(id => id != _me));
        }
        // Longer names first, so "@Ali Veli" isn't taken as "@Ali".
        foreach ((string label, string id) in picked.OrderByDescending(mention => mention.Label.Length))
        {
            if (id == EveryoneId)
            {
                continue;
            }
            string token = "@" + label;
            string user = id.Split('@')[0];
            string replacement = "@" + user;
            int searchFrom = 0;
            bool matched = false;
            while (searchFrom < text.Length)
            {
                int at = text.IndexOf(token, searchFrom, StringComparison.Ordinal);
                if (at < 0)
                {
                    break;
                }
                text = text[..at] + replacement + text[(at + token.Length)..];
                searchFrom = at + replacement.Length;
                matched = true;
            }
            if (matched)
            {
                mentioned.Add(id);
            }
        }
        return (text, mentioned.Distinct().ToList());
    }

    /// <summary>The text to send: each "@Name" picked becomes "@" and their
    /// number (or private id), as WhatsApp writes it; and who is mentioned.</summary>
    private (string Text, List<string> Mentions) WithMentions(string text)
    {
        (string resolved, List<string> mentioned) = ResolveMentions(text, _open, _composeMentions);
        _composeMentions.Clear();
        return (resolved, mentioned);
    }

    /// <summary>The mention list's "@all" row.</summary>
    private const string EveryoneId = "@all";

    /// <summary>"@all", a word of its own (not "@allison").</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\p{L}\p{N}_])@all(?![\p{L}\p{N}_])", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex EveryoneTag();

    /// <summary>What's typed after "@" could be "all" (or the language's "everyone").</summary>
    private static bool EveryoneMatches(string typed) =>
        "all".StartsWith(typed, StringComparison.OrdinalIgnoreCase)
        || (typed.Length > 0 && Strings.T("everyone").StartsWith(typed, StringComparison.CurrentCultureIgnoreCase));
}
