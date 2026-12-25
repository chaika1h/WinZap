using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Settings > Privacy, as WhatsApp's: who sees our last seen, picture, about
/// and statuses; read receipts; the default disappearing messages timer;
/// groups, calls, blocked contacts and app lock, each on its own page; and
/// the advanced switches.
/// </summary>
public sealed partial class MainWindow
{
    private const string UnknownMessagesHelp = "https://faq.whatsapp.com/3379690015658337";
    private const string ProtectIpHelp = "https://faq.whatsapp.com/2635108359972899";
    private const string LinkPreviewsHelp = "https://faq.whatsapp.com/445453537819972";
    private const string SilenceCallersHelp = "https://faq.whatsapp.com/1238612517047244";
    private const string DisappearingHelp = "https://faq.whatsapp.com/673193694148537";
    private const string AppLockHelp = "https://faq.whatsapp.com/1726618467788240";

    /// <summary>The people we blocked, from the last "blocked_people" event.</summary>
    private List<(string Id, string Name)> _blocked = [];
    private bool _blockedKnown;

    /// <summary>A "My contacts except…" list asked for, waiting for its answer.</summary>
    private string? _listAsked;
    private TaskCompletionSource<(string Dhash, List<string> People)>? _listArrived;

    /// <summary>The open page shows privacy settings: it is drawn again
    /// when they arrive.</summary>
    private bool _settingsLive;
    private Action<StackPanel>? _settingsBuild;

    private static string PrivacyLabel(string value) => value switch
    {
        "all" => Strings.T("Everyone"),
        "contacts" => Strings.T("My contacts"),
        "contact_blacklist" => Strings.T("My contacts except…"),
        "none" => Strings.T("Nobody"),
        "match_last_seen" => Strings.T("Same as last seen"),
        _ => "",
    };

    private static readonly (int Seconds, string Label)[] DefaultTimers =
        [(0, Strings.T("Off")), (86400, Strings.T("24 hours")), (7 * 86400, Strings.T("7 days")), (90 * 86400, Strings.T("90 days"))];

    private static string TimerLabel(string seconds) =>
        int.TryParse(seconds, out int value)
            ? DefaultTimers.FirstOrDefault(timer => timer.Seconds == value).Label ?? $"{value / 86400} days"
            : Strings.T("Off");

    // --- the page ---------------------------------------------------------------

    private void BuildPrivacySection(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(PrivacyHeading(Strings.T("Who can see my personal info")));
        body.Children.Add(PrivacyRow(Strings.T("Last seen and online"), PrivacyLabel(_privacy.GetValueOrDefault("last", "")),
            () => OpenPrivacyPage(Strings.T("Last seen and online"), BuildLastSeenPage)));
        body.Children.Add(PrivacyRow(Strings.T("Profile picture"), PrivacyLabel(_privacy.GetValueOrDefault("profile", "")),
            () => OpenPrivacyPage(Strings.T("Profile picture"), page => BuildWhoPage(page, "profile", Strings.T("Who can see my profile picture")))));
        body.Children.Add(PrivacyRow(Strings.T("About"), PrivacyLabel(_privacy.GetValueOrDefault("status", "")),
            () => OpenPrivacyPage(Strings.T("About"), page => BuildWhoPage(page, "status", Strings.T("Who can see my About")))));
        body.Children.Add(PrivacyRow(Strings.T("Status"), StatusAudienceLabel(),
            () => OpenPrivacyPage(Strings.T("Status privacy"), BuildStatusPrivacyPage)));
        body.Children.Add(PrivacySwitch(Strings.T("Read receipts"),
            Strings.T("If turned off, you won't send or receive read receipts. Read receipts are always sent for group chats."), null,
            _privacy.GetValueOrDefault("readreceipts", "all") != "none",
            on => Engine.SetPrivacy("readreceipts", on ? "all" : "none")));

        body.Children.Add(PrivacyHeading(Strings.T("Disappearing messages")));
        body.Children.Add(PrivacyRow(Strings.T("Default message timer"), TimerLabel(_privacy.GetValueOrDefault("default_timer", "0")),
            () => OpenPrivacyPage(Strings.T("Default message timer"), BuildTimerPage)));
        body.Children.Add(new Border { Height = 12 });
        body.Children.Add(PrivacyRow(Strings.T("Groups"), PrivacyLabel(_privacy.GetValueOrDefault("groupadd", "")),
            () => OpenPrivacyPage(Strings.T("Groups"), BuildGroupsPage)));
        body.Children.Add(PrivacyRow(Strings.T("Calls"), "", () => OpenPrivacyPage(Strings.T("Calls"), BuildCallsPage)));
        body.Children.Add(PrivacyRow(Strings.T("Blocked contacts"), _blockedKnown ? _blocked.Count.ToString() : "",
            () => OpenPrivacyPage(Strings.T("Blocked contacts"), BuildBlockedPage)));
        body.Children.Add(PrivacyRow(Strings.T("App lock"), Strings.T("Require password to unlock WhatsApp"),
            () => OpenPrivacyPage(Strings.T("App lock"), BuildAppLockPage)));

        body.Children.Add(PrivacyHeading(Strings.T("Advanced")));
        body.Children.Add(PrivacySwitch(Strings.T("Block unknown account messages"),
            Strings.T("To protect your account and improve device performance, WhatsApp will block messages from unknown accounts if they exceed a certain volume."),
            UnknownMessagesHelp,
            _privacy.GetValueOrDefault("messages", "all") == "contacts",
            on => Engine.SetPrivacy("messages", on ? "contacts" : "all")));
        body.Children.Add(PrivacySwitch(Strings.T("Protect IP address in calls"),
            Strings.T("Calls in WinZap are always securely relayed through WhatsApp servers to protect your IP address."),
            ProtectIpHelp,
            true,
            _ => { },
            enabled: false));
        body.Children.Add(PrivacySwitch(Strings.T("Turn off link previews"),
            Strings.T("To help protect your IP address from being inferred by third-party websites, previews for the links you share in chats will no longer be generated."),
            LinkPreviewsHelp,
            _privacy.GetValueOrDefault("linkpreviews", "on") == "off",
            on => Engine.SetLinkPreviewsOff(on)));
    }

    /// <summary>A page under Privacy: Back returns to Privacy.</summary>
    private void OpenPrivacyPage(string title, Action<StackPanel> build) =>
        OpenSettingsPage(title, build, () => OpenSettingsPage(Strings.T("Privacy"), BuildPrivacySection));

    private string StatusAudienceLabel() => _privacy.GetValueOrDefault("statusaudience", "") switch
    {
        "contacts" => Strings.T("My contacts"),
        "except" => int.TryParse(_privacy.GetValueOrDefault("statusaudience_count", "0"), out int n) && n > 0
            ? $"{n} contact{(n == 1 ? "" : "s")} excluded"
            : Strings.T("My contacts except…"),
        "only" => int.TryParse(_privacy.GetValueOrDefault("statusaudience_count", "0"), out int m) && m > 0
            ? $"{m} contact{(m == 1 ? "" : "s")} selected"
            : Strings.T("Only share with…"),
        _ => "",
    };

    // --- the pages under it -----------------------------------------------------

    private void BuildLastSeenPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        AddChoices(body, "last", Strings.T("Who can see my last seen"), ["all", "contacts", "contact_blacklist", "none"]);
        body.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(12, 16, 12, 0),
            Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
        });
        AddChoices(body, "online", Strings.T("Who can see when I'm online"), ["all", "match_last_seen"]);
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 16, 12, 0),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Style = Res<Style>("CaptionTextBlockStyle"),
        };
        note.Inlines.Add(new Run { Text = Strings.T("If you don't share when you were ") });
        note.Inlines.Add(new Run { Text = Strings.T("last seen"), FontWeight = FontWeights.SemiBold });
        note.Inlines.Add(new Run { Text = Strings.T(" or ") });
        note.Inlines.Add(new Run { Text = Strings.T("online"), FontWeight = FontWeights.SemiBold });
        note.Inlines.Add(new Run { Text = Strings.T(", you won't be able to see when other people were last seen or online.") });
        body.Children.Add(note);
    }

    private void BuildWhoPage(StackPanel body, string category, string heading)
    {
        _settingsLive = true;
        body.Spacing = 0;
        AddChoices(body, category, heading, ["all", "contacts", "contact_blacklist", "none"]);
    }

    private void BuildGroupsPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        AddChoices(body, "groupadd", Strings.T("Who can add me to groups"), ["all", "contacts", "contact_blacklist"]);
        body.Children.Add(PrivacyNote(Strings.T("Admins who can't add you to a group will have the option of inviting you privately instead.")));
        body.Children.Add(PrivacyNote(Strings.T("This setting doesn't apply to community announcement groups. If you're added to a community, ") +
            Strings.T("you'll always be added to a community announcement group.")));
    }

    /// <summary>WhatsApp's status audience. It is synced from the phone;
    /// a linked computer can't change it here yet.</summary>
    private void BuildStatusPrivacyPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(PrivacyHeading(Strings.T("Who can see my statuses on WhatsApp")));
        string current = _privacy.GetValueOrDefault("statusaudience", "");
        foreach ((string value, string title, string detail) in new[]
        {
            ("contacts", Strings.T("My contacts"), Strings.T("Share with all of your contacts")),
            ("except", Strings.T("My contacts except…"), Strings.T("Share with your contacts except people you select")),
            ("only", Strings.T("Only share with…"), Strings.T("Only share with selected contacts")),
        })
        {
            Grid row = ChoiceRow("statusaudience", title, detail, current == value, null);
            body.Children.Add(row);
        }
        body.Children.Add(PrivacyNote(current.Length == 0
            ? Strings.T("Your phone hasn't told this computer yet who your statuses go to.")
            : Strings.T("WinZap can't change this yet: on your phone, open Updates, then More options > Status privacy.")));
    }

    private void BuildTimerPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        var heading = PrivacyHeading(Strings.T("Start new chats with disappearing messages"));
        heading.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
        body.Children.Add(heading);
        int.TryParse(_privacy.GetValueOrDefault("default_timer", "0"), out int current);
        foreach ((int seconds, string label) in DefaultTimers)
        {
            int chosen = seconds;
            body.Children.Add(ChoiceRow("timer", label, "", current == seconds, () =>
            {
                _privacy["default_timer"] = chosen.ToString();
                Engine.SetDefaultTimer(chosen);
            }));
        }
        body.Children.Add(PrivacyNote(Strings.T("When turned on, all new individual chats will start with disappearing messages set to the duration you select. ") +
            Strings.T("This setting will not affect your existing chats.")));
        body.Children.Add(new HyperlinkButton
        {
            Content = new TextBlock { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold },
            NavigateUri = new Uri(DisappearingHelp),
            Padding = new Thickness(0),
            Margin = new Thickness(12, 8, 0, 0),
        });
    }

    private void BuildCallsPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(PrivacySwitch(Strings.T("Silence unknown callers"),
            Strings.T("Calls from unknown numbers will be silenced. They will still be shown in the Calls tab and in your notifications."), SilenceCallersHelp,
            _privacy.GetValueOrDefault("calladd", "all") == "known",
            on => Engine.SetPrivacy("calladd", on ? "known" : "all")));
    }

    private void BuildBlockedPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        if (!_blockedKnown)
        {
            Engine.GetBlocked();
        }
        body.Children.Add(NavRow("", Strings.T("Add blocked contact"), "", () => _ = AddBlockedAsync()));
        foreach ((string id, string name) in _blocked)
        {
            body.Children.Add(BlockedRow(id, name));
        }
        body.Children.Add(PrivacyNote(!_blockedKnown
            ? Strings.T("Loading…")
            : _blocked.Count == 0
                ? Strings.T("Nobody is blocked.")
                : Strings.T("Blocked contacts will no longer be able to call you or send you messages.")));
    }

    private FrameworkElement BlockedRow(string id, string name)
    {
        var row = new Grid { ColumnSpacing = 14, Padding = new Thickness(12, 8, 8, 8), CornerRadius = new CornerRadius(6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Picture(id, name, false, 40));
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        string number = Phone.Format(id);
        bool named = name.Length > 0 && name != id && name != number;
        lines.Children.Add(new TextBlock { Text = named ? name : number, TextTrimming = TextTrimming.CharacterEllipsis });
        if (named && number.Length > 0)
        {
            lines.Children.Add(new TextBlock
            {
                Text = number,
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        Grid.SetColumn(lines, 1);
        row.Children.Add(lines);
        Button unblock = IconButton("", Strings.F($"Unblock {(named ? name : number)}"), () =>
        {
            Engine.Block(id, false);
            _blocked.RemoveAll(person => person.Id == id);
            RefreshSettingsPage();
        }, 14);
        unblock.Opacity = 0;
        Grid.SetColumn(unblock, 2);
        row.Children.Add(unblock);
        Hover(row, () => unblock.Opacity = 1, () => unblock.Opacity = 0);
        return row;
    }

    private async Task AddBlockedAsync()
    {
        PersonRow? chat = await PickChatAsync(Strings.T("Add blocked contact"), Strings.T("Click whom to block"), peopleOnly: true);
        if (chat is null)
        {
            return;
        }
        Engine.Block(chat.Id, true);
        if (_blocked.All(person => person.Id != chat.Id))
        {
            _blocked.Add((chat.Id, chat.Name));
        }
        RefreshSettingsPage();
    }

    // --- the parts --------------------------------------------------------------

    private TextBlock PrivacyHeading(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        Style = Res<Style>("CaptionTextBlockStyle"),
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Margin = new Thickness(12, 18, 12, 8),
    };

    private TextBlock PrivacyNote(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = Res<Style>("CaptionTextBlockStyle"),
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Margin = new Thickness(12, 16, 12, 0),
    };

    /// <summary>A row opening a page: its name, its value under it, and a
    /// chevron.</summary>
    private Grid PrivacyRow(string title, string value, Action open)
    {
        var row = new Grid { Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(6), ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title });
        if (value.Length > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = value,
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        row.Children.Add(text);
        var chevron = new FontIcon
        {
            Glyph = "",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        Grid.SetColumn(chevron, 1);
        row.Children.Add(chevron);
        Hover(row);
        Cursors.Clickable(row);
        row.Tapped += (_, _) => open();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
        return row;
    }

    /// <summary>A switch with its name, what it does and (if any) a Learn
    /// more link in the words.</summary>
    private Grid PrivacySwitch(string title, string detail, string? learnMore, bool on, Action<bool> changed, bool enabled = true)
    {
        var row = new Grid { Padding = new Thickness(12, 10, 12, 10), ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        var words = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        words.Inlines.Add(new Run { Text = detail });
        if (learnMore is not null)
        {
            words.Inlines.Add(new Run { Text = " " });
            var link = new Hyperlink { NavigateUri = new Uri(learnMore), UnderlineStyle = UnderlineStyle.None };
            link.Inlines.Add(new Run { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold });
            words.Inlines.Add(link);
        }
        // No line under the title when there are no words for it: the title
        // alone stays in the middle of the row, level with the switch.
        if (detail.Length > 0 || learnMore is not null)
        {
            text.Children.Add(words);
        }
        row.Children.Add(text);
        var toggle = new ToggleSwitch { IsOn = on, IsEnabled = enabled, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, title);
        toggle.Toggled += (_, _) =>
        {
            changed(toggle.IsOn);
            _settings.Save();
        };
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return row;
    }

    /// <summary>A heading and its choices, for a privacy category; "My
    /// contacts except…" asks who.</summary>
    private void AddChoices(StackPanel body, string category, string heading, string[] values)
    {
        body.Children.Add(PrivacyHeading(heading));
        string current = _privacy.GetValueOrDefault(category, "");
        foreach (string value in values)
        {
            string chosen = value;
            body.Children.Add(ChoiceRow(category, PrivacyLabel(value), "", current == value, () =>
            {
                if (chosen == "contact_blacklist")
                {
                    _ = ExceptAsync(category);
                    return;
                }
                if (_privacy.GetValueOrDefault(category, "") != chosen)
                {
                    _privacy[category] = chosen;
                    Engine.SetPrivacy(category, chosen);
                }
            }));
        }
    }

    /// <summary>A radio choice filling the row, lit under the pointer;
    /// without <paramref name="choose"/> it only shows the setting.</summary>
    private Grid ChoiceRow(string group, string title, string detail, bool selected, Action? choose)
    {
        var row = new Grid { Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(6) };
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title });
        if (detail.Length > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = detail,
                TextWrapping = TextWrapping.Wrap,
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        var radio = new RadioButton
        {
            GroupName = "privacy-" + group,
            IsChecked = selected,
            Content = content,
            IsHitTestVisible = false,
            IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        row.Children.Add(radio);
        if (choose is null)
        {
            radio.IsEnabled = selected;
            return row;
        }
        Hover(row);
        Cursors.Clickable(row);
        row.Tapped += (_, _) =>
        {
            radio.IsChecked = true;
            choose();
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
        return row;
    }

    /// <summary>The subtle fill under the pointer that WhatsApp's rows have.</summary>
    private void Hover(Grid row, Action? entered = null, Action? exited = null)
    {
        row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // Fading in and out, as WinUI's own list items do.
        row.BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(100) };
        row.PointerEntered += (_, _) =>
        {
            row.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
            entered?.Invoke();
        };
        row.PointerExited += (_, _) =>
        {
            row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            exited?.Invoke();
        };
    }

    // --- "My contacts except…" --------------------------------------------------

    private async Task ExceptAsync(string category)
    {
        _listAsked = category;
        _listArrived = new TaskCompletionSource<(string, List<string>)>();
        Engine.GetPrivacyList(category);
        Task<(string Dhash, List<string> People)> asked = _listArrived.Task;
        (string dhash, List<string> excluded) = await Task.WhenAny(asked, Task.Delay(8000)) == asked
            ? asked.Result
            : ("", []);
        _listAsked = null;
        var before = excluded.ToHashSet();
        HashSet<string>? chosen = await PickPeopleAsync(Strings.T("Exclude contacts"), before);
        if (chosen is null)
        {
            // Cancelled: the page shows what is set again.
            RefreshSettingsPage();
            return;
        }
        _privacy[category] = "contact_blacklist";
        Engine.SetPrivacyExcept(category, dhash, chosen.Except(before).ToList(), before.Except(chosen).ToList());
        RefreshSettingsPage();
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
                before.Insert(0, Heading(Strings.T("Left out")));
            }
            return before.Concat(ByLetter(others)).ToList();
        }
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = title,
            Told = count => count == 0 ? Strings.T("Nobody is left out") : Strings.F($"{count} people are left out"),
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
        _listArrived.TrySetResult((json.GetProperty("dhash").GetString() ?? "", people));
    }

    /// <summary>The open page drawn again with what is known now, where it
    /// stands; nothing when the open page doesn't show privacy.</summary>
    private void RefreshSettingsPage()
    {
        if (!_settingsLive || _settingsBuild is null || _settingsPage.Visibility != Visibility.Visible)
        {
            return;
        }
        ReleaseCanvases(_settingsPageBody);
        _settingsPageBody.Children.Clear();
        _settingsPageBody.Spacing = 12;
        _settingsBuild(_settingsPageBody);
    }
}
