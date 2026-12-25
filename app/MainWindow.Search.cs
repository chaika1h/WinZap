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

    /// <summary>A number typed: the contacts and chats whose number holds it.</summary>
    private static bool NumberMatch(string id, string query)
    {
        string digits = new(query.Where(char.IsAsciiDigit).ToArray());
        return digits.Length >= 3 && digits.Length == query.Count(c => !" +()-".Contains(c))
            && id.Split('@')[0].Contains(digits, StringComparison.Ordinal);
    }

    private bool PersonMatches(string id, string name, string query) =>
        NameMatch(name, query) is not null || (id.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) && NumberMatch(id, query));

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

    /// <summary>A text as the engine's search compares it: in lower case, the
    /// Turkish dotless and dotted i as one. One letter in, one out.</summary>
    private static string Searchable(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (int i = 0; i < source.Length; i++)
        {
            span[i] = source[i] is 'ı' or 'İ' or 'I' ? 'i' : char.ToLowerInvariant(source[i]);
        }
    });

    /// <summary>The words around a match, so it shows in one line.</summary>
    private static string Snippet(string text, string query)
    {
        text = text.ReplaceLineEndings(" ");
        int start = SnippetStart(text, Searchable(text).IndexOf(Searchable(query), StringComparison.Ordinal));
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
            if (_findOpen && _open?.Id == chat && (query, kind, sender, from) == (_findQuery, _findKind, _findSender, _findFrom))
            {
                ShowFindResults(query, json.GetProperty("hits").EnumerateArray().ToList());
            }
            return;
        }
        FoundInAllChats(query, kind, json);
    }

    /// <summary>The text, with every match in bold and the accent colour.</summary>
    private static void AddHighlighted(TextBlock block, string text, string query)
    {
        string searched = Searchable(text);
        string wanted = Searchable(query);
        int at = 0;
        while (query.Length > 0)
        {
            int found = searched.IndexOf(wanted, at, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }
            if (found > at)
            {
                block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text[at..found] });
            }
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = text.Substring(found, query.Length),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            });
            at = found + query.Length;
        }
        if (at < text.Length)
        {
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text[at..] });
        }
    }
}
