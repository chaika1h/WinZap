using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// What a search of the chats lists, as it is typed: the chats and people it
/// names, then the messages, those of a chat together on a card of its own.
/// The names come with each letter; the messages, from the engine, when the
/// typing rests a moment. The list isn't emptied on the way: a row found
/// again stays where it is, with only the letters matched picked out anew,
/// and the messages of the last answer that have the new words too stay until
/// the next one comes. Only the rows on screen are made (<see cref="RowList"/>).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The typing rests this long before the messages are searched.</summary>
    private const int SearchRestMs = 120;
    /// <summary>No sign of looking until it takes this long.</summary>
    private const int SearchingSignMs = 400;
    /// <summary>An answer this late isn't waited for any more.</summary>
    private const int SearchAnswerMs = 3000;
    /// <summary>A chat's messages on its card; the rest are shown in the chat,
    /// by its own search.</summary>
    private const int LinesOnCard = 3;

    /// <summary>What can be searched for alone: the tabs over what was found.</summary>
    private static readonly (string Key, string Name)[] FoundKinds =
    [
        (FoundKindMark, "All"), (FoundKindMark + "chats", "Chats"), (FoundKindMark + "messages", "Messages"),
        (FoundKindMark + "media", "Media"), (FoundKindMark + "document", "Documents"),
    ];

    /// <summary>A tab's key that is one of those, not a filter's.</summary>
    private const string FoundKindMark = "found:";

    private string _foundKind = FoundKindMark;

    /// <summary>What the engine is asked for: names alone it needn't tell of.</summary>
    private string EngineKind => _foundKind[FoundKindMark.Length..] is "media" or "document" ? _foundKind[FoundKindMark.Length..] : "";

    private sealed record FoundMessage(string Chat, string Name, FindHit Hit);

    private sealed record FoundGroup(string Id, string Name, string Person, string Who, long Ts);

    private RowList _foundRows = null!;
    private FoundPictures _foundPictures = null!;
    /// <summary>What the rows on screen are of.</summary>
    private string _foundShownFor = "";

    /// <summary>The engine's last answer, and what it was asked.</summary>
    private List<FoundMessage> _foundMessages = [];
    private List<FoundGroup> _foundGroups = [];
    private (string Query, string Kind)? _foundFor;

    /// <summary>What the engine is looking for now; null when nothing.</summary>
    private (string Query, string Kind)? _searchAsked;
    private long _searchAskedAt;
    /// <summary>Something else was typed meanwhile.</summary>
    private bool _searchAskAgain;
    private DispatcherTimer _searchingSign = null!;

    /// <summary>Whose the number in the box is, when it is one.</summary>
    private NumberAsk _searchNumber = null!;

    private void BuildSearchResults()
    {
        _searchNumber = NewNumberAsk(() =>
        {
            if (SearchQuery is { Length: > 0 } query)
            {
                ShowFound(query);
            }
        });
        // The results take the chat list's place while there is a query.
        _foundPictures = new FoundPictures(this, "found");
        _foundRows = new RowList(marks: true, bare: true);
        _searchResults = _foundRows.View;
        _searchResults.Visibility = Visibility.Collapsed;
        // WinUI lights a row 4 in from its edges: as far in as a chat's is.
        _searchResults.Padding = new Thickness(4, 0, 4, 16);
        _searchResults.Resources["ListViewItemCornerRadius"] = new CornerRadius(8);
        Grid.SetRow(_searchResults, Grid.GetRow(ChatList));
        ChatListPane.Children.Add(_searchResults);

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchRestMs) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            AskForMessages();
        };
        _searchingSign = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchingSignMs) };
        _searchingSign.Tick += (_, _) =>
        {
            _searchingSign.Stop();
            if (SearchQuery is { Length: > 0 } query && _foundFor != (query, EngineKind))
            {
                ShowFoundRows(query, new List<ListRow> { FoundHeading("Searching…") });
            }
        };
    }

    /// <summary>What was typed as last looked at.</summary>
    private string _searchTyped = "";

    private string SearchQuery => _searchBox.Text.Trim();

    /// <summary>The box's text changed: the names now, the messages when the
    /// typing rests.</summary>
    private void SearchTyped()
    {
        string query = SearchQuery;
        if (query == _searchTyped)
        {
            return;
        }
        bool began = _searchTyped.Length == 0;
        _searchTyped = query;
        _searchTimer.Stop();
        if (query.Length == 0)
        {
            EndSearch();
            // Emptied again: the recent searches come back.
            ShowRecentSearches();
            return;
        }
        if (began)
        {
            ShowListTabs();
        }
        HideRecentSearches();
        AskContactsOnce();
        _searchNumber.Type(Phone.Typed(query) ? query : "", tell: false);
        ShowFound(query);
        _searchTimer.Start();
    }

    /// <summary>The box emptied by us (Esc), not by typing.</summary>
    private void ClearSearch()
    {
        _searchTyped = "";
        _searchBox.Text = "";
        EndSearch();
    }

    /// <summary>The address book, once: the people found need it.</summary>
    private void AskContactsOnce()
    {
        if (!_searchAskedContacts)
        {
            _searchAskedContacts = true;
            Engine.GetContacts();
        }
    }

    /// <summary>What is in the box, searched: the names now, the messages
    /// once the engine has them.</summary>
    private void RunSearch()
    {
        if (SearchQuery.Length == 0)
        {
            EndSearch();
            return;
        }
        AskContactsOnce();
        ShowFound(SearchQuery);
        AskForMessages();
    }

    /// <summary>Another of the tabs over what was found; the one there
    /// already goes back to its top.</summary>
    private void PickFoundKind(string kind)
    {
        if (_foundKind == kind)
        {
            _foundRows.ToTop();
            return;
        }
        _foundKind = kind;
        ShowListTabs();
        string query = SearchQuery;
        ShowFound(query);
        if (_foundFor != (query, EngineKind))
        {
            AskForMessages();
        }
        Motion.TakePlace(_searchResults);
    }

    /// <summary>One search at a time: what was typed while the engine looked
    /// is searched after it, and only the last of it.</summary>
    private void AskForMessages()
    {
        _searchTimer.Stop();
        string query = SearchQuery, kind = EngineKind;
        if (query.Length == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        if (_searchAsked is not null && now - _searchAskedAt < SearchAnswerMs)
        {
            _searchAskAgain = true;
            return;
        }
        _searchAskAgain = false;
        _searchAsked = (query, kind);
        _searchAskedAt = now;
        Engine.Search(query, null, SearchLimit, SearchPeople(query), kind: kind);
    }

    /// <summary>The engine's answer for the chat list's search.</summary>
    private void FoundInAllChats(string query, string kind, JsonElement json)
    {
        if (_searchAsked == (query, kind))
        {
            _searchAsked = null;
            if (_searchAskAgain && (SearchQuery, EngineKind) != (query, kind))
            {
                AskForMessages();
            }
            _searchAskAgain = false;
        }
        // More letters since: those of these messages that have them too
        // already show. Something else altogether: not these.
        string typed = SearchQuery;
        if (typed.Length == 0 || kind != EngineKind || !typed.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _foundFor = (query, kind);
        // By the names the list has: our own chat's is ours there.
        Dictionary<string, string> names = _allChats.ToDictionary(chat => chat.Id, chat => chat.Name);
        _foundMessages = json.GetProperty("hits").EnumerateArray().Select(hit =>
        {
            string chat = hit.GetProperty("chat").GetString() ?? "";
            string name = names.GetValueOrDefault(chat) ?? hit.GetProperty("chat_name").GetString() ?? "";
            return new FoundMessage(chat, name, HitOf(hit, chat, name));
        }).ToList();
        _foundGroups = !json.TryGetProperty("common", out JsonElement common) ? [] : common.EnumerateArray().Select(group =>
        {
            string person = group.GetProperty("person").GetString() ?? "";
            string who = _contacts.FirstOrDefault(contact => contact.Id == person).Name
                ?? _allChats.FirstOrDefault(chat => chat.Id == person)?.Name ?? Phone.Name(person);
            return new FoundGroup(group.GetProperty("group").GetString() ?? "", group.GetProperty("name").GetString() ?? "",
                person, who, group.GetProperty("ts").GetInt64());
        }).ToList();
        ShowFound(typed);
    }

    /// <summary>The search over: the chat list back, where it stood.</summary>
    private void EndSearch()
    {
        _searchTimer.Stop();
        _searchingSign.Stop();
        _searchNumber.Forget();
        _searchAskAgain = false;
        _foundFor = null;
        _foundMessages = [];
        _foundGroups = [];
        _foundKind = FoundKindMark;
        _foundShownFor = "";
        _foundRows.Marked = null;
        _foundRows.Show(Array.Empty<ListRow>());
        _foundPictures.Clear();
        ShowListTabs();
        if (_searchResults.Visibility == Visibility.Visible)
        {
            Motion.Cancel(_searchResults);
            _searchResults.Visibility = Visibility.Collapsed;
            ChatList.Visibility = Visibility.Visible;
            Motion.FadeIn(ChatList, from: 0.3);
        }
    }

    /// <summary>The chats whose name matches and the people not among them,
    /// the groups in common with the people found, then the messages.</summary>
    private void ShowFound(string query)
    {
        bool answered = _foundFor == (query, EngineKind);
        string kind = _foundKind[FoundKindMark.Length..];
        var rows = new List<ListRow>();
        if (kind is "" or "chats")
        {
            ListNames(rows, query, answered);
        }
        if (kind != "chats")
        {
            // A locked chat's messages aren't found, as WhatsApp's.
            List<FoundMessage> messages = _foundMessages
                .Where(message => !HiddenChat(message.Chat) && (answered || HasQuery(message.Hit, query))
                    && (kind == "media" ? message.Hit.Pictured : kind != "document" || message.Hit.Kind == "document"))
                .ToList();
            _foundPictures.KeepOnly(messages.Select(message => (message.Chat, message.Hit.Id)));
            if (messages.Count > 0)
            {
                ListMessages(rows, messages, query, kind);
            }
        }
        if (rows.Count == 0 && !answered && !(kind == "chats" && _foundFor is not null))
        {
            // Nothing yet: what is on the screen stays there meanwhile, and
            // the list says it is looking only if that takes a while.
            if (!_searchingSign.IsEnabled)
            {
                _searchingSign.Start();
            }
            return;
        }
        _searchingSign.Stop();
        if (rows.Count == 0)
        {
            rows.Add(new ListRow("nothing", query, () => NothingFound(query)));
        }
        ShowFoundRows(query, rows);
    }

    private static bool HasQuery(FindHit hit, string query) => hit.Match
        ? SpokenSearch.Has(hit.Spoken ?? "", query)
        : Searchable(hit.Text).Contains(Searchable(query), StringComparison.Ordinal);

    /// <summary>These rows in the list, at its top for a new search; the
    /// messages that come after the names leave it where it is.</summary>
    private void ShowFoundRows(string query, List<ListRow> rows)
    {
        string what = _foundKind + "\n" + query;
        bool another = what != _foundShownFor;
        if (another)
        {
            _foundShownFor = what;
            _foundRows.Marked = null;
        }
        _foundRows.Show(rows);
        if (another)
        {
            _foundRows.ToTop();
        }
        if (_searchResults.Visibility != Visibility.Visible)
        {
            Motion.Cancel(ChatList);
            _searchResults.Visibility = Visibility.Visible;
            ChatList.Visibility = Visibility.Collapsed;
            Motion.FadeIn(_searchResults, from: 0.3);
        }
    }

    // --- chats and people ----------------------------------------------------------

    private void ListNames(List<ListRow> rows, string query, bool answered)
    {
        List<ChatItem> chats = _allChats
            .Where(chat => !HiddenChat(chat.Id) && PersonMatches(chat.Id, chat.Name, query))
            .OrderByDescending(chat => chat.LastTs)
            .Take(30)
            .ToList();
        HashSet<string> listed = chats.Select(chat => chat.Id).ToHashSet();
        var contacts = _contacts
            .Where(contact => contact.Id != _me && !listed.Contains(contact.Id) && !HiddenChat(contact.Id) && PersonMatches(contact.Id, contact.Name, query))
            .OrderBy(contact => contact.Name, NameOrder)
            .Take(30)
            .ToList();
        // A whole number that none of them has: whose it is.
        if (_searchNumber.Is != NumberIs.Unfinished && _searchNumber.Digits + "@s.whatsapp.net" is var typed
            && !listed.Contains(typed) && !contacts.Any(contact => contact.Id == typed))
        {
            NumberRow(rows, query, _searchNumber);
        }
        if (chats.Count + contacts.Count > 0)
        {
            rows.Add(FoundHeading("Chats and contacts"));
            rows.AddRange(chats.Select(chat => FoundChat(chat, query)));
            rows.AddRange(contacts.Select(contact => FoundRow("contact " + contact.Id, contact.Id, contact.Name, false, query,
                Strings.T("In your contacts, no chat yet"), verified: IsVerifiedChat(contact.Id))));
        }
        List<FoundGroup> groups = _foundGroups
            .Where(group => !listed.Contains(group.Id) && !HiddenChat(group.Id) && (answered || PersonMatches(group.Person, group.Who, query)))
            .ToList();
        if (groups.Count > 0)
        {
            rows.Add(FoundHeading("Groups in common"));
            rows.AddRange(groups.Select(group => FoundRow("group " + group.Id, group.Id, group.Name, true, query,
                // Whose name was found, not the group's.
                under: group.Who, line: (block, words) => SayInCommon(block, group.Who, words),
                time: group.Ts > 0 ? Format.ListTime(group.Ts) : "", named: false)));
        }
    }

    private ListRow FoundChat(ChatItem chat, string query)
    {
        // A community's group, as WhatsApp's search shows it: the
        // community over its name, their two pictures stacked.
        // Those we left among them, as the engine still knows their community.
        (string community, string communityName) = chat.IsGroup && !IsAnnouncement(chat.Id) ? CommunityLink(chat.Id) : ("", "");
        return FoundRow("chat " + chat.Id, chat.Id, chat.Name, chat.IsGroup, query, chat.LastWriterText + chat.LastText,
            time: Format.ListTime(chat.LastTs), verified: chat.Verified, community: communityName.Length > 0 ? community : "", over: communityName);
    }

    /// <summary>"Ayşe is also in this group", her name as it matched.</summary>
    private static void SayInCommon(TextBlock block, string who, string query)
    {
        string[] parts = Strings.F($"{"\u0000"} is also in this group").Split('\u0000');
        block.Inlines.Add(new Run { Text = parts[0] });
        AddNameHighlighted(block, who, query);
        block.Inlines.Add(new Run { Text = parts.Length > 1 ? parts[1] : "" });
    }

    /// <summary>A chat or a person: the face, the name with what matched in
    /// it, and a line under it.</summary>
    /// <param name="line">Writes that line for a query, in place of <paramref name="under"/>.</param>
    /// <param name="named">It was found by its name.</param>
    private ListRow FoundRow(string key, string id, string name, bool group, string query, string under, Action<TextBlock, string>? line = null,
        string time = "", bool verified = false, bool named = true, string community = "", string over = "")
    {
        TextBlock? title = null, second = null;
        return new ListRow(key, string.Join('\n', name, under, time, over, verified), () =>
        {
            title = InfoPieces.Words(name, 14.5);
            second = InfoPieces.Words(under, 12.5, second: true);
            var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            if (over.Length > 0)
            {
                // The community a group is in, over its name.
                words.Children.Add(InfoPieces.Words(over, 12, second: true));
            }
            words.Children.Add(NameWithBadge(title, verified && community.Length == 0, 14));
            words.Children.Add(second);
            FrameworkElement face = community.Length > 0 ? StackedAvatar(community, id) : Picture(id, name, group, 40);
            TextBlock when = InfoPieces.Words(time, 12, second: true);
            when.Margin = new Thickness(0, 0, 0, 18);
            Grid row = InfoPieces.Columns(12, (new Grid { Width = 48, Children = { face } }, false), (words, true), (when, false));
            row.Padding = new Thickness(16, 4, 16, 4);
            row.MinHeight = 54;
            return row;
        }, () =>
        {
            _foundRows.Marked = key;
            OpenFoundChat(id, name);
        }, name, words: query, say: words =>
        {
            if (named)
            {
                Say(title, block => AddNameHighlighted(block, name, words));
            }
            if (line is not null)
            {
                Say(second, block => line(block, words));
            }
        });
    }

    /// <summary>A text written anew, what was picked out in it with the accent
    /// behind it.</summary>
    private static void Say(TextBlock? block, Action<TextBlock> write)
    {
        if (block is not null)
        {
            block.Inlines.Clear();
            block.TextHighlighters.Clear();
            write(block);
            MarkFound(block);
        }
    }

    private static ListRow FoundHeading(string text, string right = "") =>
        new("heading " + text, right, () =>
        {
            Grid heading = ListHeading(text, right: right.Length > 0 ? InfoPieces.Words(right, 12.5, second: true) : null);
            heading.Padding = new Thickness(16, 4, 16, 0);
            return heading;
        }, name: Strings.T(text));

    // --- messages ------------------------------------------------------------------------

    /// <summary>The messages, newest first, those of a chat together: its
    /// face and name once, over the newest few of them.</summary>
    private void ListMessages(List<ListRow> rows, List<FoundMessage> messages, string query, string kind)
    {
        // The engine tells of so many: there may be more then, in any chat.
        bool all = _foundMessages.Count < SearchLimit;
        string total = all ? messages.Count == 1 ? Strings.T("1 result") : Strings.F($"{messages.Count} results") : Strings.F($"{messages.Count}+ results");
        rows.Add(FoundHeading(kind switch { "media" => "Media", "document" => "Documents", _ => "Messages" }, total));
        foreach (IGrouping<string, FoundMessage> chat in messages.GroupBy(message => message.Chat))
        {
            List<FoundMessage> found = chat.ToList();
            int more = found.Count - LinesOnCard;
            // One more is no longer than the row that tells of it.
            more = more == 1 ? 0 : Math.Max(0, more);
            string id = chat.Key, name = found[0].Name;
            rows.Add(new ListRow("gap " + id, "", () => new Border { Height = 6 }));
            rows.Add(CardHead(id, name, found.Count == 1 ? "" : Strings.F($"{found.Count} messages")));
            List<FoundMessage> shown = more > 0 ? found.Take(LinesOnCard).ToList() : found;
            for (int index = 0; index < shown.Count; index++)
            {
                rows.Add(CardLine(id, name, shown[index].Hit, query, last: more == 0 && index == shown.Count - 1));
            }
            if (more > 0)
            {
                rows.Add(CardMore(id, name, more, query, kind is "media" or "document" ? kind : ""));
            }
        }
    }

    /// <summary>A piece of a card that is several rows of the list, one under
    /// the other: its first has the rounded top, its last the rounded foot.</summary>
    private static Border CardPiece(FrameworkElement inside, bool first = false, bool last = false) => new()
    {
        Margin = new Thickness(4, 0, 4, 0),
        BorderBrush = Theme.Brush("CardStrokeColorDefaultSolidBrush"),
        BorderThickness = new Thickness(1, first ? 1 : 0, 1, last ? 1 : 0),
        CornerRadius = new CornerRadius(first ? 8 : 0, first ? 8 : 0, last ? 8 : 0, last ? 8 : 0),
        Child = inside,
    };

    private ListRow CardHead(string chat, string name, string count)
    {
        string key = "card " + chat;
        return new ListRow(key, name + "\n" + count, () =>
        {
            Grid head = InfoPieces.Columns(10, (Picture(chat, name, IsGroupId(chat), 28), false), (InfoPieces.Words(name, 14, strong: true), true),
                (InfoPieces.Words(count, 12, second: true), false));
            head.Height = 42;
            head.Padding = new Thickness(12, 2, 12, 0);
            return CardPiece(head, first: true);
        }, () =>
        {
            _foundRows.Marked = key;
            OpenFoundChat(chat, name);
        }, name);
    }

    private static bool IsGroupId(string id) => id.EndsWith("@g.us", StringComparison.Ordinal);

    /// <summary>One message: its picture under the chat's face, who wrote it
    /// and what it says, and when.</summary>
    private ListRow CardLine(string chat, string name, FindHit hit, string query, bool last)
    {
        string key = $"message {chat} {hit.Id}", when = Format.ListTime(hit.Ts);
        // Between two, only what we wrote needs saying.
        string who = hit.Mine || IsGroupId(chat) ? hit.Who + ": " : "";
        TextBlock? said = null;
        return new ListRow(key, string.Join('\n', last, when, who, hit.Text, hit.Spoken, hit.Match, hit.Status, hit.Kind, hit.Duration, hit.FileSize), () =>
        {
            said = new TextBlock
            {
                FontSize = 13.5,
                LineHeight = 19,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            TextBlock time = InfoPieces.Words(when, 12, second: true);
            time.VerticalAlignment = VerticalAlignment.Top;
            time.Margin = new Thickness(0, 1, 0, 0);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { said } };
            string? link = LinkPattern().Match(hit.Text) is { Success: true } address ? address.Value : null;
            string under = hit.Kind == "document" ? DocumentOf(hit).DocDetail : "";
            if (under.Length > 0)
            {
                words.Children.Add(InfoPieces.Words(under, 12, second: true));
            }
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 7, 12, 8), Children = { words, time } };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(words, 1);
            Grid.SetColumn(time, 2);
            if (FindTileOf(_foundPictures, chat, hit, link, 32) is FrameworkElement tile)
            {
                tile.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(tile);
            }
            return CardPiece(row, last: last);
        }, () =>
        {
            _foundRows.Marked = key;
            RememberSearch(chat);
            OpenMessage(chat, hit.Id, name);
        }, $"{name}, {who}{(hit.Match ? hit.Spoken : hit.Text)}, {when}", words: query, say: words => Say(said, block =>
        {
            if (who.Length > 0)
            {
                block.Inlines.Add(new Run { Text = who, Foreground = Theme.Brush("TextFillColorSecondaryBrush") });
            }
            AddFoundWords(block, hit, words);
        }));
    }

    /// <summary>How many more a chat has: they are gone through in the chat,
    /// by its own search with the same words.</summary>
    private ListRow CardMore(string chat, string name, int more, string query, string kind)
    {
        string key = "more " + chat, told = Strings.F($"{more} more in the chat");
        return new ListRow(key, told, () =>
        {
            TextBlock words = InfoPieces.Words(told, 13);
            words.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
            Grid row = InfoPieces.TwoEnds(8, words, FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, Theme.Brush("AccentTextFillColorPrimaryBrush")));
            row.Height = 36;
            row.Padding = new Thickness(50, 0, 12, 2);
            return CardPiece(row, last: true);
        }, () =>
        {
            _foundRows.Marked = key;
            FindInChat(chat, name, query, kind);
        }, told);
    }

    private static StackPanel NothingFound(string query)
    {
        TextBlock Line(TextBlock words)
        {
            words.TextWrapping = TextWrapping.Wrap;
            words.TextAlignment = TextAlignment.Center;
            words.HorizontalAlignment = HorizontalAlignment.Center;
            return words;
        }
        FrameworkElement magnifier = FluentIcons.Make(FluentIcons.Search, 28, Theme.Brush("TextFillColorSecondaryBrush"));
        magnifier.Margin = new Thickness(0, 0, 0, 6);
        magnifier.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(32, 90, 32, 0),
            Children =
            {
                magnifier,
                Line(InfoPieces.Words(Strings.F($"“{query}” wasn't found"), 14.5, strong: true)),
                Line(InfoPieces.Words(Strings.T("Not found in any name or message here. Older messages may be on your phone."), 13, second: true)),
            },
        };
    }
}
