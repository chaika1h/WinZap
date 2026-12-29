using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// Search: the box over the chat list finds chats by name and messages in
/// every chat, voice messages by their transcripts. (In one chat:
/// MainWindow.ChatFind.cs.)
/// </summary>
public sealed partial class MainWindow
{
    private TextBox _searchBox = null!;
    /// <summary>The box with its magnifier and cross.</summary>
    private Border _searchField = null!;
    private ListView _searchResults = null!;
    private DispatcherTimer _searchTimer = null!;

    /// <summary>How many messages a search lists.</summary>
    private const int SearchLimit = 200;

    private void BuildSearch()
    {
        // Over the chat list, above its tabs.
        _searchBox = new TextBox { PlaceholderText = Strings.T("Search chats and messages") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_searchBox, Strings.T("Search chats and messages"));
        _searchBox.TextChanged += (_, _) => SearchTyped();
        // Asked for before the first letter: the names are found with it.
        _searchBox.GotFocus += (_, _) => AskContactsOnce();
        _searchBox.PreviewKeyDown += SearchKey;
        _searchField = PanelSearch.Field(_searchBox);
        _searchField.Margin = new Thickness(16, 0, 16, 2);
        // Under the list's header.
        InsertListRow(1, _searchField);

        BuildSearchResults();
        BuildRecentSearches();
        BuildFindBar();
    }

    /// <summary>The arrows go through what was found, Enter opens it (the
    /// first, with none gone to), and Esc puts the list back.</summary>
    private void SearchKey(object sender, KeyRoutedEventArgs args)
    {
        switch (args.Key)
        {
            case VirtualKey.Escape:
                ClearSearch();
                HideRecentSearches();
                break;
            case VirtualKey.Down when _searchResults.Visibility == Visibility.Visible:
                _foundRows.Step(+1);
                break;
            case VirtualKey.Up when _searchResults.Visibility == Visibility.Visible:
                _foundRows.Step(-1);
                break;
            case VirtualKey.Enter when _searchResults.Visibility == Visibility.Visible && _foundRows.Open():
                break;
            case VirtualKey.Enter when _searchNumber.Is == NumberIs.Found:
                OpenChatById(_searchNumber.Id, NumberName(_searchNumber.Id));
                break;
            case VirtualKey.Enter:
                RunSearch();
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    /// <summary>Puts a part of the chat list's side in a row of its own at
    /// <paramref name="row"/>: the rows from there down move one lower.</summary>
    private void InsertListRow(int row, FrameworkElement part)
    {
        foreach (FrameworkElement child in ChatListPane.Children.OfType<FrameworkElement>())
        {
            int at = Grid.GetRow(child);
            if (at >= row)
            {
                Grid.SetRow(child, at + 1);
            }
        }
        ChatListPane.RowDefinitions.Insert(row, new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(part, row);
        ChatListPane.Children.Add(part);
    }

    private bool _searchAskedContacts;

    /// <summary>A chat opened from the results: kept among the recent searches.</summary>
    private void OpenFoundChat(string id, string name)
    {
        RememberSearch(id);
        OpenChatById(id, name);
    }

    // --- matching names as WhatsApp does -------------------------------------------

    /// <summary>One letter, plain: lower case, without its accent (ş→s, ı→i,
    /// Ö→o), so "musa" finds "Musa" and "Muşa". One letter in, one out, so a
    /// match's place is the same in the name.</summary>
    private static char Fold(char letter)
    {
        if (letter is 'ı' or 'İ' or 'I')
        {
            return 'i';
        }
        if (char.IsSurrogate(letter) || letter < 0x80)
        {
            // Half of an emoji, or plain ASCII: nothing to take off.
            return char.ToLowerInvariant(letter);
        }
        switch (char.ToLowerInvariant(letter))
        {
            // Letters of their own to Unicode, not an l, a d and an o with a
            // stroke; typed as those all the same.
            case 'ł':
                return 'l';
            case 'đ':
                return 'd';
            case 'ø':
                return 'o';
        }
        string plain = char.ToString(char.ToLowerInvariant(letter)).Normalize(System.Text.NormalizationForm.FormD);
        return plain.Length > 0 && char.IsLetterOrDigit(plain[0]) ? plain[0] : char.ToLowerInvariant(letter);
    }

    internal static string Fold(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (int i = 0; i < source.Length; i++)
        {
            span[i] = Fold(source[i]);
        }
    });

    /// <summary>Names folded before: every one of them is looked at for each
    /// letter typed. (On the window's thread only.)</summary>
    private static readonly Dictionary<string, string> FoldedNames = new();

    private static string FoldName(string name)
    {
        if (!FoldedNames.TryGetValue(name, out string? folded))
        {
            if (FoldedNames.Count >= 20_000)
            {
                FoldedNames.Clear();
            }
            FoldedNames[name] = folded = Fold(name);
        }
        return folded;
    }

    /// <summary>Whether a name has what is looked for anywhere in it, accents
    /// and capitals aside. (On the window's thread only.)</summary>
    internal static bool NameHas(string name, string wanted) => FoldName(name).Contains(Fold(wanted), StringComparison.Ordinal);

    /// <summary>Where each of the query's words starts a word of the name
    /// (start, length), as WhatsApp matches names; null when one doesn't.</summary>
    private static List<(int Start, int Length)>? NameMatch(string name, string query)
    {
        string folded = FoldName(name);
        var spans = new List<(int, int)>();
        foreach (string word in Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = -1;
            for (int i = folded.IndexOf(word, StringComparison.Ordinal); i >= 0; i = folded.IndexOf(word, i + 1, StringComparison.Ordinal))
            {
                if ((i == 0 || !char.IsLetterOrDigit(folded[i - 1])) && !spans.Any(span => span.Item1 == i))
                {
                    at = i;
                    break;
                }
            }
            if (at < 0)
            {
                return null;
            }
            spans.Add((at, word.Length));
        }
        return spans.Count > 0 ? spans : null;
    }

    private static bool PersonMatches(string id, string name, string query) =>
        NameMatch(name, query) is not null || Phone.Holds(id, query);

    /// <summary>The people a query finds (chats and contacts), for the groups
    /// shared with them.</summary>
    private List<string> SearchPeople(string query) => _allChats
        .Where(chat => chat.Kind == "person" && chat.Id != _me && !HiddenChat(chat.Id) && PersonMatches(chat.Id, chat.Name, query))
        .Select(chat => chat.Id)
        .Concat(_contacts.Where(contact => contact.Id != _me && !HiddenChat(contact.Id) && PersonMatches(contact.Id, contact.Name, query)).Select(contact => contact.Id))
        .Distinct()
        .Take(50)
        .ToList();

    /// <summary>The name, with the parts the query matched in bold and green.</summary>
    private static void AddNameHighlighted(TextBlock block, string text, string query)
    {
        AddPickedOut(block, text, (NameMatch(text, query) ?? []).OrderBy(span => span.Start));
    }

    /// <summary>Everywhere the engine's search finds the query in a text
    /// (start, length), compared as it does (`Wanted` in store.rs): a letter
    /// asked for without an accent is found with any, one with its accent is
    /// only that one ("öldü" isn't in "oldu").</summary>
    private static List<(int Start, int Length)> TextMatches(string text, string query)
    {
        var spans = new List<(int, int)>();
        (string wanted, List<char> asked, _) = Letters(query);
        (string searched, List<char> there, List<int> places) = Letters(text);
        places.Add(text.Length);
        for (int at = 0; wanted.Length > 0 && (at = searched.IndexOf(wanted, at, StringComparison.Ordinal)) >= 0;)
        {
            bool all = true;
            for (int i = 0; all && i < wanted.Length; i++)
            {
                all = asked[i] == wanted[i] || asked[i] == there[at + i]
                    || (there[at + i] != searched[at + i] && (asked[i] == AccentApart || there[at + i] == AccentApart));
            }
            if (all)
            {
                spans.Add((places[at], places[at + wanted.Length] - places[at]));
            }
            at += all ? wanted.Length : 1;
        }
        return spans;
    }

    /// <summary>In place of a letter whose accent is written after it: which
    /// accent isn't looked at.</summary>
    private const char AccentApart = '\u0301';

    /// <summary>A text's letters in lower case, without their accents and with
    /// them, and where in the text each is. The Turkish dotless and dotted i
    /// are one.</summary>
    private static (string Plain, List<char> Written, List<int> Places) Letters(string text)
    {
        var plain = new System.Text.StringBuilder(text.Length);
        var written = new List<char>(text.Length);
        var places = new List<int>(text.Length + 1);
        for (int i = 0; i < text.Length; i++)
        {
            char letter = text[i];
            if (letter is >= '\u0300' and <= '\u036F')
            {
                if (written.Count > 0)
                {
                    written[^1] = AccentApart;
                }
                continue;
            }
            char lower = letter is 'ı' or 'İ' or 'I' ? 'i' : char.ToLowerInvariant(letter), folded = Fold(letter);
            // Another alphabet's letters keep their accents, as in the engine.
            plain.Append(folded < 0x80 ? folded : lower);
            written.Add(lower);
            places.Add(i);
        }
        return (plain.ToString(), written, places);
    }

    /// <summary>The words around a match, so it shows in one line.</summary>
    private static string Snippet(string text, string query)
    {
        text = text.ReplaceLineEndings(" ");
        int start = SnippetStart(text, TextMatches(text, query) is [var first, ..] ? first.Start : -1);
        return start == 0 ? text : "…" + text[start..];
    }

    /// <summary>Where to start showing a text whose match is at <paramref name="at"/>.</summary>
    private static int SnippetStart(string text, int at)
    {
        if (at <= 30)
        {
            return 0;
        }
        int start = text.LastIndexOf(' ', at - 20);
        return start < 0 ? at - 20 : start + 1;
    }

    /// <summary>A chat being opened to go to one of its messages.</summary>
    private bool _openingToJump;

    /// <summary>A message from the search: its chat, scrolled to it.</summary>
    private void OpenMessage(string chat, string id, string name)
    {
        if (_open?.Id == chat)
        {
            JumpToMessage(id);
            return;
        }
        // Not shown at its newest messages on the way.
        _openingToJump = true;
        try
        {
            OpenChatById(chat, name);
        }
        finally
        {
            _openingToJump = false;
        }
        if (_open?.Id == chat)
        {
            // Done when the chat's messages arrive.
            _jumpTo = id;
        }
    }

    /// <summary>The "message_at" event: the day picked in the calendar.</summary>
    private void MessageAtArrived(JsonElement json)
    {
        if (_open?.Id != json.GetProperty("chat").GetString())
        {
            return;
        }
        string id = json.GetProperty("id").GetString() ?? "";
        if (id.Length == 0)
        {
            Toast(Strings.T("There are no messages in this chat on this computer yet."), ToastKind.Info);
            return;
        }
        JumpToMessage(id);
    }

    /// <summary>The "search_results" event, for the chat list or a chat.</summary>
    private void SearchResultsArrived(JsonElement json)
    {
        string query = json.GetProperty("query").GetString() ?? "", kind = json.GetProperty("kind").GetString() ?? "";
        if (json.GetProperty("chat").ValueKind == JsonValueKind.String)
        {
            string chat = json.GetProperty("chat").GetString() ?? "";
            // Not an answer to what was asked before the last filter, nor one
            // that comes as the pane is on its way out.
            string sender = json.GetProperty("sender").GetString() ?? "";
            long from = json.GetProperty("from_ts") is { ValueKind: JsonValueKind.Number } since ? since.GetInt64() : 0;
            string only = json.GetProperty("only").GetString() ?? "";
            if (_findOpen && _open?.Id == chat && (query, kind, sender, from, only) == (_findQuery, _findKind, _findSender, _findFrom, _findOnly))
            {
                ShowFindResults(query, json.GetProperty("hits").EnumerateArray().ToList());
            }
            return;
        }
        FoundInAllChats(query, kind, json);
    }

    /// <summary>The text, with every match in bold and the accent colour.</summary>
    private static void AddHighlighted(TextBlock block, string text, string query) =>
        AddPickedOut(block, text, TextMatches(text, query));
}
