using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Settings' Privacy page: who sees what of us, who can reach us and whom we
/// blocked, what messages give away, and what is kept to this computer (the
/// app lock). WhatsApp holds most of it: it is asked for as the page opens,
/// and the page shows what it says.
/// </summary>
public sealed partial class MainWindow
{
    // What WhatsApp last said of our settings.
    private Dictionary<string, string> _privacy = new();

    /// <summary>The people we blocked, from the last "blocked_people" event:
    /// an id, a name (or none) and a number (or none that is known).</summary>
    private List<(string Id, string Name, string Number)> _blocked = [];
    private bool _blockedKnown;
    /// <summary>All of them are listed, not only the first few.</summary>
    private bool _blockedWhole;

    /// <summary>A "My contacts except…" list asked for, waiting for its answer.</summary>
    private string? _listAsked;
    private TaskCompletionSource<(string Dhash, List<string> People)?>? _listArrived;

    private static string PrivacyLabel(string value) => value switch
    {
        "all" => Strings.T("Everyone"),
        "contacts" => Strings.T("My contacts"),
        "contact_blacklist" => Strings.T("My contacts except…"),
        "none" => Strings.T("Nobody"),
        "match_last_seen" => Strings.T("Same as last seen"),
        _ => "",
    };

    private static readonly int[] DefaultTimers = [0, 86400, 7 * 86400, 90 * 86400];

    private string Privacy(string category, string unsaid = "") => _privacy.GetValueOrDefault(category, unsaid);

    /// <summary>Shown at once, and WhatsApp told; what it holds then comes back.</summary>
    private void SetPrivacy(string category, string value)
    {
        _privacy[category] = value;
        Engine.SetPrivacy(category, value);
    }

    // --- the page ---------------------------------------------------------------

    private void BuildPrivacyPage(SettingsPage page)
    {
        // Fresh from WhatsApp each time; the page fills in as they come.
        Engine.GetPrivacy();
        Engine.GetBlocked();
        _blockedWhole = false;

        FrameworkElement Who(string id, string category, params string[] values) => page.Pick(id,
            () => values.Select(value => (value, PrivacyLabel(value))).ToList(), () => Privacy(category), value =>
            {
                if (value == "contact_blacklist")
                {
                    _ = ExceptAsync(category);
                }
                else
                {
                    SetPrivacy(category, value);
                }
            }, opens: "contact_blacklist");
        TextBlock status = InfoPieces.Words("", 13.5, second: true);
        page.Follow(() => status.Text = StatusAudienceLabel());
        page.Card("see",
            Who("last", "last", "all", "contacts", "contact_blacklist", "none"),
            Who("online", "online", "all", "match_last_seen"),
            Who("photo", "profile", "all", "contacts", "contact_blacklist", "none"),
            Who("aboutseen", "status", "all", "contacts", "contact_blacklist", "none"),
            page.Row("status", status).View,
            SettingsPage.Foot(Strings.T("If you hide your last seen or when you're online, you can't see others' either.")));

        page.Card("reach",
            Who("groups", "groupadd", "all", "contacts", "contact_blacklist"),
            page.Switch("callers", () => Privacy("calladd") == "known", on => SetPrivacy("calladd", on ? "known" : "all")),
            page.Switch("flood", () => Privacy("messages") == "contacts", on => SetPrivacy("messages", on ? "contacts" : "all")),
            page.Opens("blocked", BlockedList(page), value: () => _blockedKnown && _blocked.Count > 0 ? _blocked.Count.ToString() : ""));

        page.Card("messages",
            page.Switch("receipts", () => Privacy("readreceipts", "all") != "none", on => SetPrivacy("readreceipts", on ? "all" : "none")),
            page.Segments("timer", new[] { Strings.T("Off"), Strings.T("24 hours"), Strings.T("7 days"), Strings.T("90 days") },
                () => int.TryParse(Privacy("default_timer", "0"), out int seconds) ? Array.IndexOf(DefaultTimers, seconds) : 0,
                which =>
                {
                    _privacy["default_timer"] = DefaultTimers[which].ToString();
                    Engine.SetDefaultTimer(DefaultTimers[which]);
                }),
            page.Switch("previews", () => Privacy("linkpreviews", "on") != "off", on =>
            {
                _privacy["linkpreviews"] = on ? "on" : "off";
                Engine.SetLinkPreviewsOff(!on);
            }),
            page.Switch("maps", () => _settings.MapPictures, on => _settings.MapPictures = on));

        FrameworkElement[] here = AppLockRows(page);
        page.Card("here", here.Append(page.Switch("codes", () => _settings.SecurityNotifications, on =>
        {
            _settings.SecurityNotifications = on;
            Engine.SetSecurityNotices(on);
        })).ToArray());
    }

    private string StatusAudienceLabel()
    {
        int.TryParse(Privacy("statusaudience_count", "0"), out int many);
        return Privacy("statusaudience") switch
        {
            "contacts" => Strings.T("My contacts"),
            "except" => many > 0 ? Strings.F($"{many} people excluded") : Strings.T("My contacts except…"),
            "only" => many > 0 ? Strings.F($"{many} people") : Strings.T("Only some"),
            _ => "",
        };
    }

    // --- whom we blocked ---------------------------------------------------------------

    /// <summary>What opens under their row: the first few, the rest when asked
    /// for, and a button to block somebody else.</summary>
    private FrameworkElement BlockedList(SettingsPage page)
    {
        const int few = 4;
        var list = new StackPanel();
        var rows = new KeptRows(list);
        Button more = null!;
        var buttons = SettingsPage.Side(8, more = SettingsPage.Word("", () =>
        {
            _blockedWhole = true;
            page.Ask();
        }), SettingsPage.Word(Strings.T("Block someone…"), () => _ = AddBlockedAsync()));
        buttons.Margin = new Thickness(16, 6, 16, 12);
        page.Follow(() =>
        {
            bool whole = _blockedWhole || _blocked.Count <= few + 1;
            List<ListRow> shown = _blocked.Take(whole ? int.MaxValue : few)
                .Select(person => new ListRow(person.Id, $"{person.Name}\n{person.Number}\n{PictureStamp(person.Id)}", () => BlockedRow(page, person))).ToList();
            if (_blocked.Count == 0)
            {
                string none = _blockedKnown ? Strings.T("Nobody is blocked.") : Strings.T("Loading…");
                shown.Add(new ListRow("none", none, () =>
                {
                    TextBlock words = InfoPieces.Words(none, 13.5, second: true);
                    words.Margin = new Thickness(16, 4, 16, 6);
                    return words;
                }));
            }
            rows.Show(shown);
            more.Visibility = whole ? Visibility.Collapsed : Visibility.Visible;
            more.Content = Strings.F($"{_blocked.Count - few} more people");
        });
        return new StackPanel { Children = { list, buttons } };
    }

    private FrameworkElement BlockedRow(SettingsPage page, (string Id, string Name, string Number) person)
    {
        string number = person.Number.Length > 0 ? person.Number : Strings.T("Number hidden");
        string name = person.Name.Length > 0 ? person.Name : number;
        Grid row = InfoPieces.Person(CallAvatar(person.Id, person.Name, 32), InfoPieces.Words(name, 14),
            name == number ? null : InfoPieces.Words(number, 12.5, second: true),
            SettingsPage.Word(Strings.T("Unblock"), () =>
            {
                Engine.Block(person.Id, false);
                _blocked.RemoveAll(each => each.Id == person.Id);
                page.Ask();
            }));
        row.Margin = new Thickness(6, 0, 6, 0);
        row.Height = 48;
        return row;
    }

    private void BlockedArrived(JsonElement json)
    {
        _blocked = json.GetProperty("people").EnumerateArray()
            .Select(person => (person.GetProperty("id").GetString() ?? "", person.GetProperty("name").GetString() ?? "", Phone.Format(person.GetProperty("number").GetString() ?? "")))
            .ToList();
        _blockedKnown = true;
        SettingsChanged();
    }

    private async Task AddBlockedAsync()
    {
        PersonRow? chat = await PickChatAsync(Strings.T("Block someone"), Strings.T("Click who to block"), peopleOnly: true);
        if (chat is null)
        {
            return;
        }
        Engine.Block(chat.Id, true);
        if (_blocked.All(person => person.Id != chat.Id))
        {
            _blocked.Add((chat.Id, chat.Name, chat.Id.EndsWith("@lid", StringComparison.Ordinal) ? "" : Phone.Format(chat.Id)));
        }
        SettingsChanged();
    }

    // --- "My contacts except…" --------------------------------------------------

    private async Task ExceptAsync(string category)
    {
        _listAsked = category;
        _listArrived = new TaskCompletionSource<(string Dhash, List<string> People)?>();
        Engine.GetPrivacyList(category);
        Task<(string Dhash, List<string> People)?> asked = _listArrived.Task;
        (string Dhash, List<string> People)? read = await Task.WhenAny(asked, Task.Delay(8000)) == asked ? asked.Result : null;
        _listAsked = null;
        if (read is not (string dhash, List<string> excluded))
        {
            // Shown as nobody, "Done" would have made it so.
            Toast(Strings.T("Couldn't load who is excluded"), ToastKind.Error);
            return;
        }
        var before = excluded.ToHashSet();
        HashSet<string>? chosen = await PickPeopleAsync(Strings.T("Exclude contacts"), before);
        if (chosen is null)
        {
            return;
        }
        _privacy[category] = "contact_blacklist";
        Engine.SetPrivacyExcept(category, dhash, chosen.Except(before).ToList(), before.Except(chosen).ToList());
        SettingsChanged();
    }

    /// <summary>Contacts to tick, from a searchable list with pictures; null
    /// when cancelled.</summary>
    private async Task<HashSet<string>?> PickPeopleAsync(string title, HashSet<string> initially)
    {
        List<PersonRow> Rows(string query)
        {
            HashSet<string> known = _contacts.Select(contact => contact.Id).ToHashSet();
            // Those left out already come first, in the address book or not.
            List<PersonRow> before = ContactRows(query).Where(row => initially.Contains(row.Id))
                .Concat(initially.Where(id => !known.Contains(id))
                    .Select(id => new PersonRow(id, Phone.Format(id)))
                    .Where(row => Found(query, row.Id, row.Name)))
                .ToList();
            List<PersonRow> others = ContactRows(query).Where(row => !initially.Contains(row.Id)).ToList();
            if (query.Length > 0)
            {
                return before.Concat(others).ToList();
            }
            if (before.Count > 0)
            {
                before.Insert(0, Heading(Strings.T("Excluded")));
            }
            return before.Concat(ByLetter(others)).ToList();
        }
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = title,
            Told = count => count == 0 ? Strings.T("No one is excluded") : Strings.F($"{count} people are excluded"),
            Hint = Strings.T("Search name or number"),
            Rows = Rows,
            Act = _ => Strings.T("Done"),
            Least = 0,
            Tray = false,
            Chosen = initially.Select(id => new PersonRow(id, "")),
        });
        return answer?.People.Select(person => person.Id).ToHashSet();
    }

    // --- events -----------------------------------------------------------------

    private void PrivacyListArrived(JsonElement json)
    {
        string category = json.GetProperty("category").GetString() ?? "";
        if (category != _listAsked || _listArrived is null)
        {
            return;
        }
        var people = json.GetProperty("people").EnumerateArray()
            .Select(person => person.GetProperty("id").GetString() ?? "")
            .Where(id => id.Length > 0)
            .ToList();
        _listArrived.TrySetResult(json.GetProperty("read").GetBoolean() ? (json.GetProperty("dhash").GetString() ?? "", people) : null);
    }
}
