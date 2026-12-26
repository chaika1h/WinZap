using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// Settings: on the left its pages, always there, under a search that finds a
/// single setting on any of them; on the right the page picked, all of it in
/// cards, with no page under a page. What the pages say is in
/// <see cref="SettingsIndex"/>, what they are made of in
/// <see cref="SettingsPage"/>; each is built in a file of its own.
/// </summary>
public sealed partial class MainWindow
{
    private Grid _settingsLayout = null!;
    private Grid _settingsList = null!;
    private TextBox _settingsSearch = null!;
    private StackPanel _settingsParts = null!;
    private StackPanel _settingsFound = null!;
    private KeptRows _settingsFoundRows = null!;
    private ScrollViewer _settingsListScroll = null!;
    private readonly List<PickRow> _settingsRows = new();
    /// <summary>Beside "About": a new version is ready.</summary>
    private Border _settingsNews = null!;

    private FrameworkElement _settingsSide = null!;
    private StackPanel _settingsTop = null!;
    private Grid _settingsHolder = null!;
    private ScrollViewer _settingsScroll = null!;
    private Button _settingsBack = null!;

    /// <summary>The page that is open while Settings is.</summary>
    private SettingsPage? _settingsPage;
    /// <summary>Which one that is, or will be when Settings is come back to.</summary>
    private string _settingsKey = SettingsIndex.General;
    /// <summary>A page was asked for: a narrow window, which has room for one
    /// of the two, shows it and not the list.</summary>
    private bool _settingsPicked;

    // --- its frame ---------------------------------------------------------------

    private FrameworkElement BuildProfilePage()
    {
        Notifier.Silent = !_settings.NotificationSound;
        _languageAtStart = _settings.Language;

        _settingsSearch = new TextBox { PlaceholderText = Strings.T("Search settings") };
        AutomationProperties.SetName(_settingsSearch, Strings.T("Search settings"));
        _settingsSearch.TextChanged += (_, _) => FindSettings();
        _settingsSearch.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter && FoundSettings() is { Count: > 0 } found)
            {
                args.Handled = true;
                OpenSettings(found[0].Part.Key, found[0].Setting?.Id);
            }
        };
        Border field = PanelSearch.Field(_settingsSearch);
        field.Margin = new Thickness(16, 2, 16, 0);
        Grid.SetRow(field, 1);

        _settingsParts = new StackPanel { Spacing = 2, Children = { MeRow(), SyncRow() } };
        foreach (SettingsPart part in SettingsIndex.Parts.Where(part => part.Icon.Length > 0))
        {
            _settingsParts.Children.Add(PartRow(part));
        }
        _settingsFound = new StackPanel { Spacing = 2, Visibility = Visibility.Collapsed };
        _settingsFoundRows = new KeptRows(_settingsFound);
        _settingsListScroll = new ScrollViewer
        {
            Content = new Grid { Margin = new Thickness(8, 12, 8, 16), Children = { _settingsParts, _settingsFound } },
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(_settingsListScroll, 2);

        // The title where every section has it (as the Chats list's).
        Grid header = SectionHeader();
        header.Children.Add(SectionTitle(Strings.T("Settings")));
        _settingsList = new Grid
        {
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { header, field, _settingsListScroll },
        };

        _settingsBack = SectionBack(Strings.T("Back (Esc)"), () => SettingsBack());
        _settingsBack.Visibility = Visibility.Collapsed;
        _settingsBack.Margin = new Thickness(-10, 0, 4, 0);
        _settingsTop = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        _settingsHolder = new Grid { Margin = new Thickness(24, 0, 24, 36) };
        _settingsScroll = MiddleColumn(_settingsHolder, SettingsPage.Wide);
        // What stays over it, right over it.
        _settingsHolder.SizeChanged += (_, args) => _settingsTop.Width = args.NewSize.Width;
        Grid.SetRow(_settingsScroll, 1);
        _settingsSide = Layer(new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { _settingsTop, _settingsScroll },
        });
        Grid.SetColumn(_settingsSide, 1);

        _settingsLayout = new Grid { Children = { _settingsList, _settingsSide } };
        // The same width as the chat list, resized with it.
        _settingsLayout.ColumnDefinitions.Add(ListColumn());
        _settingsLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddListGrip(_settingsLayout);
        MarkSettingsRow(still: true);
        return _settingsLayout;
    }

    /// <summary>On top: whose settings they are.</summary>
    private Grid MeRow()
    {
        string about = SettingsIndex.Part(SettingsIndex.Me).Name;
        _meAvatar = new PersonPicture { Width = 46, Height = 46 };
        _meName = InfoPieces.Words("", 15, strong: true);
        var words = new StackPanel { Children = { _meName, InfoPieces.Words(about, 12.5, second: true) } };
        Grid content = InfoPieces.Columns(13, (_meAvatar, false), (words, true));
        content.Padding = new Thickness(12, 0, 12, 0);
        var row = new PickRow(SettingsIndex.Me, about, content, 64, () => OpenSettings(SettingsIndex.Me));
        row.View.Margin = new Thickness(0, 0, 0, 6);
        _settingsRows.Add(row);
        return row.View;
    }

    private Grid PartRow(SettingsPart part)
    {
        TextBlock name = InfoPieces.Words(part.Name, 14.5);
        Grid content;
        if (part.Key == SettingsIndex.About)
        {
            _settingsNews = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = Res<Brush>("AccentFillColorDefaultBrush"),
                Visibility = _updateReady is null ? Visibility.Collapsed : Visibility.Visible,
            };
            content = InfoPieces.Columns(15, (FluentIcons.Make(part.Icon, 20), false), (name, true), (_settingsNews, false));
        }
        else
        {
            content = InfoPieces.Columns(15, (FluentIcons.Make(part.Icon, 20), false), (name, true));
        }
        content.Padding = new Thickness(14, 0, 14, 0);
        var row = new PickRow(part.Key, part.Name, content, 44, () => OpenSettings(part.Key));
        _settingsRows.Add(row);
        return row.View;
    }

    // --- older messages coming ---------------------------------------------------------

    private Button? _syncRow;
    private TextBlock? _syncRowText;
    /// <summary>How far the phone's history has come; -1 while it isn't coming.</summary>
    private int _syncPercent = -1;

    /// <summary>Under it, while older messages come from the phone: how far.</summary>
    private Button SyncRow()
    {
        _syncRowText = InfoPieces.Words("", 12.5, second: true);
        var words = new StackPanel { Children = { InfoPieces.Words(Strings.T("Syncing older messages"), 14), _syncRowText } };
        Grid content = InfoPieces.Columns(15, (FluentIcons.Make(FluentIcons.History, 20), false), (words, true));
        content.Padding = new Thickness(14, 0, 14, 0);
        _syncRow = InfoPieces.Row(content, 52, () => _ = SyncInfoAsync());
        _syncRow.CornerRadius = new CornerRadius(8);
        AutomationProperties.SetName(_syncRow, Strings.T("Syncing older messages"));
        ShowSyncRow();
        return _syncRow;
    }

    /// <summary>The history's progress (or, with -1, that it stopped).</summary>
    private void SyncRowProgress(int percent)
    {
        _syncPercent = percent is >= 0 and < 100 ? percent : -1;
        ShowSyncRow();
    }

    private void ShowSyncRow()
    {
        if (_quitting || _syncRow is null || _syncRowText is null)
        {
            return;
        }
        try
        {
            _syncRow.Visibility = _syncPercent >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_syncPercent >= 0)
            {
                _syncRowText.Text = Strings.F($"{_syncPercent}% complete");
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
    }

    private async Task SyncInfoAsync()
    {
        var body = new TextBlock
        {
            Text = Strings.T("Keep WhatsApp open on your phone while older messages sync. Check your phone to see your full chat history."),
            TextWrapping = TextWrapping.Wrap,
        };
        await HeadedDialog.AskAsync(HeadedDialog.Make(Content.XamlRoot, Strings.T("Syncing older messages"), body));
    }

    private void MarkSettingsRow(bool still = false)
    {
        foreach (PickRow row in _settingsRows)
        {
            row.Pick(row.Key == _settingsKey && !(_narrow && !_settingsPicked), still);
        }
    }

    /// <summary>In a narrow window the list or the page, one at a time; else
    /// both. A page is there only while it is seen: one of them listens to the
    /// microphone.</summary>
    private void LayOutSettings()
    {
        if (_settingsLayout is null)
        {
            // Not there yet, as WinZap starts.
            return;
        }
        bool narrow = TooNarrowForBoth, page = narrow && _settingsPicked;
        ColumnDefinition list = _settingsLayout.ColumnDefinitions[0], side = _settingsLayout.ColumnDefinitions[1];
        list.Width = !narrow ? new GridLength(_listShown) : page ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        side.Width = narrow && !page ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        _settingsList.Visibility = page ? Visibility.Collapsed : Visibility.Visible;
        _settingsSide.Visibility = narrow && !page ? Visibility.Collapsed : Visibility.Visible;
        _settingsBack.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
        foreach (Border grip in _listGrips.Where(grip => ReferenceEquals(grip.Parent, _settingsLayout)))
        {
            grip.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        }
        bool seen = _activePage == "profile" && (!narrow || page) && !_locked;
        if (!seen)
        {
            LeaveSettings();
        }
        else if (_settingsPage is null)
        {
            MakeSettingsPage(_settingsKey, come: false);
        }
        MarkSettingsRow();
    }

    // --- going about in it -------------------------------------------------------

    /// <summary>Settings is come to (from another section, or its button is
    /// clicked again while it is there).</summary>
    private void EnterSettings(bool from)
    {
        if (from)
        {
            _settingsSearch.Text = "";
        }
        _settingsPicked = false;
        // The section comes in as one: its page with it, not after it.
        LayOutSettings();
        Engine.GetProfile();
        if (_me.Length > 0)
        {
            Engine.GetAvatar(_me);
            WantHiRes(_me, _meAvatar);
        }
    }

    /// <summary>One of its pages, and on it <paramref name="setting"/>, from
    /// anywhere in WinZap.</summary>
    private void OpenSettings(string key, string? setting = null)
    {
        if (_activePage != "profile")
        {
            _settingsKey = key;
            Select("profile");
            ShowPage("profile");
        }
        _settingsPicked = true;
        if (_settingsPage?.Key != key)
        {
            MakeSettingsPage(key, come: true);
        }
        LayOutSettings();
        if (setting is not null)
        {
            SeeSetting(setting);
        }
    }

    private IEnumerable<FrameworkElement> SettingsCards() =>
        _settingsTop.Children.Concat(_settingsPage?.Body.Children ?? Enumerable.Empty<UIElement>()).OfType<FrameworkElement>();

    /// <summary>The page made, in the last one's place.</summary>
    /// <param name="come">Its cards come in one after another.</param>
    private void MakeSettingsPage(string key, bool come)
    {
        LeaveSettings();
        _settingsKey = key;
        SettingsPage page = _settingsPage = new SettingsPage(key, () => _settings.Save());
        switch (key)
        {
            case SettingsIndex.Me:
                BuildMePage(page);
                break;
            case SettingsIndex.Look:
                BuildLookPage(page);
                break;
            case SettingsIndex.Chats:
                BuildChatsPage(page);
                break;
            case SettingsIndex.Notifications:
                BuildNotificationsPage(page);
                break;
            case SettingsIndex.Devices:
                BuildDevicesPage(page);
                break;
            case SettingsIndex.Privacy:
                BuildPrivacyPage(page);
                break;
            case SettingsIndex.Storage:
                BuildStoragePage(page);
                break;
            case SettingsIndex.Keys:
                BuildKeysPage(page);
                break;
            case SettingsIndex.About:
                BuildAboutPage(page);
                break;
            default:
                BuildGeneralPage(page);
                break;
        }
        TextBlock title = InfoPieces.Words(SettingsIndex.Part(key).Name, 24, strong: true);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        var head = new Grid
        {
            MinHeight = 40,
            Margin = new Thickness(0, 14, 0, 0),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Children = { _settingsBack, title },
        };
        Grid.SetColumn(title, 1);
        if (page.Stays is { } stays)
        {
            _settingsTop.Children.Add(head);
            _settingsTop.Children.Add(stays);
            _settingsTop.Padding = new Thickness(0, 0, 0, 12);
        }
        else
        {
            _settingsTop.Padding = new Thickness(0);
            page.Body.Children.Insert(0, head);
        }
        _settingsHolder.Children.Add(page.Body);
        _settingsScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (come)
        {
            RiseIn(SettingsCards());
        }
        MarkSettingsRow();
    }

    /// <summary>The page is left, for another or for another section: what it
    /// had going stops.</summary>
    private void LeaveSettings()
    {
        if (_settingsPage is not { } page)
        {
            return;
        }
        _settingsPage = null;
        StopSoundPreview();
        page.Leave();
        ReleaseCanvases(_settingsTop);
        ReleaseCanvases(_settingsHolder);
        // The arrow is the next page's too.
        (_settingsBack.Parent as Panel)?.Children.Remove(_settingsBack);
        _settingsTop.Children.Clear();
        _settingsHolder.Children.Clear();
    }

    /// <summary>What the open page shows may have changed.</summary>
    private void SettingsChanged() => _settingsPage?.Ask();

    /// <summary>Scrolled to a setting, which is lit for a moment.</summary>
    private void SeeSetting(string id)
    {
        SettingsPage? page = _settingsPage;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (page is null || !ReferenceEquals(page, _settingsPage) || page.PlaceOf(id) is not { } place)
            {
                return;
            }
            _settingsScroll.UpdateLayout();
            // One of the page's first is seen without a move.
            double at = place.TransformToVisual(page.Body).TransformPoint(default).Y;
            double middle = Math.Max(0, at - (_settingsScroll.ViewportHeight * 0.35));
            _settingsScroll.ChangeView(null, middle, null, disableAnimation: !Motion.Enabled);
            page.RowOf(id)?.Light();
        });
    }

    /// <summary>Esc in Settings: the search is emptied, or in a narrow window
    /// the list is back.</summary>
    private bool SettingsBack()
    {
        if (_activePage != "profile")
        {
            return false;
        }
        if (_settingsSearch.Text.Length > 0 && _settingsList.Visibility == Visibility.Visible)
        {
            _settingsSearch.Text = "";
            return true;
        }
        if (!_narrow || !_settingsPicked)
        {
            return false;
        }
        _settingsPicked = false;
        LayOutSettings();
        return true;
    }

    // --- the search ----------------------------------------------------------------

    private List<(SettingsPart Part, SettingsCard? Card, SettingWords? Setting)> FoundSettings() => SettingsIndex.Search(_settingsSearch.Text.Trim());

    /// <summary>The settings that are looked for, in place of the pages.</summary>
    private void FindSettings()
    {
        bool looking = _settingsSearch.Text.Trim().Length > 0;
        _settingsParts.Visibility = looking ? Visibility.Collapsed : Visibility.Visible;
        _settingsFound.Visibility = looking ? Visibility.Visible : Visibility.Collapsed;
        List<ListRow> rows = FoundSettings().Select(found => new ListRow(
            $"{found.Part.Key} {found.Setting?.Id}", "", () => FoundRow(found.Part, found.Card, found.Setting))).ToList();
        if (looking && rows.Count == 0)
        {
            rows.Add(new ListRow("none", "", () =>
            {
                TextBlock none = InfoPieces.Words(Strings.T("No setting by that name"), 14, second: true);
                none.HorizontalAlignment = HorizontalAlignment.Center;
                none.Margin = new Thickness(24, 60, 24, 0);
                return none;
            }));
        }
        _settingsFoundRows.Show(rows);
        _settingsListScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private FrameworkElement FoundRow(SettingsPart part, SettingsCard? card, SettingWords? setting)
    {
        string name = setting?.Name ?? part.Name;
        string where = setting is null || card is null ? Strings.T("Page") : card.Name == name ? part.Name : $"{part.Name} › {card.Name}";
        FrameworkElement icon = part.Icon.Length > 0
            ? FluentIcons.Make(part.Icon, 20, Res<Brush>("TextFillColorSecondaryBrush"))
            : FluentIcons.MakeFilled(FluentIcons.Filled.Person, 20, Res<Brush>("TextFillColorSecondaryBrush"));
        var words = new StackPanel { Spacing = 1, Children = { InfoPieces.Words(name, 14), InfoPieces.Words(where, 12.5, second: true) } };
        Grid content = InfoPieces.Columns(15, (icon, false), (words, true));
        content.Padding = new Thickness(14, 0, 14, 0);
        Button row = InfoPieces.Row(content, 52, () => OpenSettings(part.Key, setting?.Id));
        row.CornerRadius = new CornerRadius(8);
        AutomationProperties.SetName(row, $"{name}, {where}");
        return row;
    }

    // --- events --------------------------------------------------------------------

    /// <summary>The "privacy", "blocked_people", "privacy_list" and "profile_saved" events.</summary>
    private void SettingsEvent(string type, JsonElement json)
    {
        switch (type)
        {
            case "privacy":
                _privacy = json.GetProperty("settings").EnumerateArray()
                    .Select(pair => (pair[0].GetString() ?? "", pair[1].GetString() ?? ""))
                    .GroupBy(pair => pair.Item1)
                    .ToDictionary(group => group.Key, group => group.Last().Item2);
                SettingsChanged();
                break;
            case "blocked_people":
                BlockedArrived(json);
                break;
            case "privacy_list":
                PrivacyListArrived(json);
                break;
            case "profile_saved":
                ProfileSaved(json.GetProperty("what").GetString() ?? "");
                break;
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T self)
        {
            yield return self;
        }
        if (root is Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                foreach (T found in FindAll<T>(child))
                {
                    yield return found;
                }
            }
        }
    }
}
