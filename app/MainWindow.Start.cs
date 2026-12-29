using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Starting things: a new chat (a contact or any number) and a new group;
/// and selecting several chats.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The address book, from the last "contacts" event.</summary>
    private List<(string Id, string Name)> _contacts = [];
    /// <summary>Runs when the address book arrives, for whoever asked.</summary>
    private Action? _contactsArrived;
    /// <summary>A number asked about from New chat, waiting for its answer.</summary>
    private string? _numberAsked;

    /// <summary>The username New chat is looking up.</summary>
    private string? _usernameAsked;

    /// <summary>The account behind a username asked for its username key
    /// (theirs to give, as WhatsApp's): asked for here, then looked up again.</summary>
    private async Task AskUsernameKeyAsync(string username)
    {
        var key = new TextBox { Header = Strings.T("Username key"), MaxLength = 12 };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Message @{username}"),
            Content = new StackPanel
            {
                Spacing = 12,
                Width = 340,
                Children =
                {
                    new TextBlock { Text = Strings.F($"@{username} needs their username key to be found. Ask them for it."), TextWrapping = TextWrapping.Wrap },
                    key,
                },
            },
            PrimaryButtonText = Strings.T("Next"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary && key.Text.Trim().Length > 0)
        {
            Engine.FindUsername(username, key.Text.Trim());
        }
        else
        {
            _usernameAsked = null;
        }
    }
    /// <summary>A group made here: opened when WhatsApp confirms it.</summary>
    private bool _openCreatedGroup;

    private Grid _chatSelectBar = null!;
    private TextBlock _chatSelectCount = null!;
    private bool _selectingChats;

    private Border _syncBar = null!;
    private TextBlock _syncText = null!;
    private TextBlock _syncPercentText = null!;
    private ProgressBar _syncRecent = null!, _syncOlder = null!;
    private DispatcherTimer? _syncQuiet;
    private int _syncHigh = -1;

    /// <summary>Fluent 2 progress card under the chat list search box while
    /// the phone sends chat history after linking.</summary>
    private void BuildSyncBar()
    {
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(FluentIcons.Make(FluentIcons.History, 16, Theme.Brush("AccentTextFillColorPrimaryBrush")));
        _syncText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Theme.Brush("TextFillColorPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_syncText, 1);
        head.Children.Add(_syncText);
        _syncPercentText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_syncPercentText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(_syncPercentText, 2);
        head.Children.Add(_syncPercentText);

        // The recent messages are here within seconds, and the older ones
        // take minutes: a part each, or the bar would run and then crawl.
        _syncRecent = SyncPart();
        _syncOlder = SyncPart();
        var parts = new Grid { ColumnSpacing = 4, Children = { _syncRecent, _syncOlder } };
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        Grid.SetColumn(_syncOlder, 1);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(head);
        body.Children.Add(parts);

        _syncBar = new Border
        {
            Margin = new Thickness(16, 6, 16, 2),
            Padding = new Thickness(12, 9, 12, 11),
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = body,
        };
        ToolTipService.SetToolTip(_syncBar, Strings.T("You can close WinZap. It picks up where it left off."));
        Cursors.Clickable(_syncBar);
        _syncBar.Tapped += (_, _) => _ = SyncInfoAsync();
        // Under the search box.
        InsertListRow(Grid.GetRow(_searchField) + 1, _syncBar);
    }

    private static ProgressBar SyncPart() => new()
    {
        Height = 4,
        MinHeight = 4,
        CornerRadius = new CornerRadius(2),
        Foreground = Theme.Brush("AccentFillColorDefaultBrush"),
    };

    /// <summary>How much of all the engine tells is the recent messages'
    /// (history_target_percent in engine.rs): the rest is the older ones'.</summary>
    private const int SyncRecentShare = 35;

    private void SyncProgress(int percent, string stage = "")
    {
        // Initial bootstrap belongs to the splash screen; the chat-list card
        // tracks background history (recent -> full) monotonically from 1% to 100%.
        if (stage == "bootstrap")
        {
            return;
        }
        percent = Math.Clamp(percent, 0, 100);
        if (percent >= 100)
        {
            ResetSyncProgress();
            return;
        }
        percent = Math.Max(_syncHigh, percent);
        _syncHigh = percent;
        SyncRowProgress(percent);
        bool older = percent >= SyncRecentShare;
        _syncRecent.Value = Math.Min(100, percent * 100 / SyncRecentShare);
        _syncOlder.Value = older ? (percent - SyncRecentShare) * 100 / (100 - SyncRecentShare) : 0;
        _syncText.Text = Strings.T(older ? "Loading older messages" : "Loading recent messages");
        _syncPercentText.Text = Strings.F($"{(older ? _syncOlder : _syncRecent).Value:0}%");
        _syncBar.Visibility = Visibility.Visible;
        // The phone stops sending when it is done or goes offline: hide the
        // card cleanly if no progress arrives for 35 seconds.
        _syncQuiet ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
        _syncQuiet.Tick -= SyncWentQuiet;
        _syncQuiet.Tick += SyncWentQuiet;
        _syncQuiet.Stop();
        _syncQuiet.Start();
    }

    private void ResetSyncProgress()
    {
        _syncQuiet?.Stop();
        _syncHigh = -1;
        _syncRecent.Value = _syncOlder.Value = 0;
        _syncBar.Visibility = Visibility.Collapsed;
        SyncRowProgress(-1);
    }

    private void SyncWentQuiet(object? sender, object args) => ResetSyncProgress();

    private void BuildStart()
    {
        BuildSyncBar();
        BuildDndBar();
        BuildStartSide();
        BuildStarred();
        BuildChatSelectBar();
    }

    private void StartEvent(string type, JsonElement json)
    {
        switch (type)
        {
            case "contacts":
            {
                List<(string Id, string Name)> contacts = json.GetProperty("contacts").EnumerateArray()
                    .Select(contact => (contact.GetProperty("id").GetString() ?? "", contact.GetProperty("name").GetString() ?? ""))
                    .Where(contact => contact.Item1.Length > 0)
                    .ToList();
                // Asked for each time a list of them opens, and mostly as it was.
                if (_contacts.SequenceEqual(contacts))
                {
                    break;
                }
                _contacts = contacts;
                _contactsArrived?.Invoke();
                NumberNamesChanged();
                CallsPeopleChanged();
                // An open info says who they are, and what can be done with them.
                if (_detailsFor is string about)
                {
                    Engine.GetChatDetails(about);
                }
                if (SearchQuery.Length > 0)
                {
                    RunSearch();
                }
                break;
            }
            case "number_checked":
            {
                string number = json.GetProperty("number").GetString() ?? "";
                // Typed in the calls' box or in a dialog.
                if (NumberAnswered(number, json.GetProperty("id").GetString() ?? ""))
                {
                    break;
                }
                if (number != _numberAsked)
                {
                    break;
                }
                _numberAsked = null;
                if (json.GetProperty("id").GetString() is string id && id.Length > 0)
                {
                    OpenChatById(id, "+" + id.Split('@')[0]);
                    // Opened by a link: its message too.
                    LinkChatOpened();
                }
                else
                {
                    _linkText = null;
                    Toast(Strings.F($"{number} isn't on WhatsApp."), ToastKind.Info);
                }
                break;
            }
            case "username_found":
            {
                string username = json.GetProperty("username").GetString() ?? "";
                if (!username.Equals(_usernameAsked, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                if (json.GetProperty("id").GetString() is { Length: > 0 } found)
                {
                    _usernameAsked = null;
                    OpenChatById(found, "@" + username);
                }
                else if (json.GetProperty("key_required").GetBoolean())
                {
                    _ = AskUsernameKeyAsync(username);
                }
                else
                {
                    _usernameAsked = null;
                    Toast(Strings.F($"No one on WhatsApp has the username @{username}."), ToastKind.Info);
                }
                break;
            }
            case "group_created":
                if (_openCreatedGroup)
                {
                    _openCreatedGroup = false;
                    string made = json.GetProperty("id").GetString() ?? "";
                    if (_createdGroupPicture is Windows.Storage.StorageFile its)
                    {
                        _createdGroupPicture = null;
                        _ = SendPictureForAsync(its, made);
                    }
                    OpenChatById(made);
                }
                break;
            case "sync_progress":
            {
                int pct = json.GetProperty("percent").GetInt32();
                string stageName = json.TryGetProperty("stage", out JsonElement stage) ? stage.GetString() ?? "" : "";
                SyncProgress(pct, stageName);
                WarmUpProgress(pct, stageName);
                break;
            }
            case "starred_messages":
                StarredArrived(json);
                break;
        }
    }

    /// <summary>One chat, or somebody with none yet: a click on them is all.
    /// Null when it was closed.</summary>
    private async Task<PersonRow?> PickChatAsync(string title, string under, bool peopleOnly = false)
    {
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = title,
            Under = under,
            Hint = Strings.T("Search name or number"),
            Many = false,
            Rows = query => EveryoneRows(query, peopleOnly),
        });
        return answer?.People[0];
    }

    // --- new chat --------------------------------------------------------------

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor)
        {
            ShowNewChat(anchor);
        }
    }

    /// <summary>As WhatsApp's New chat: a search over the contacts, or for
    /// anybody by their number or username, and under it New group, New
    /// contact and New community.</summary>
    private void ShowNewChat(FrameworkElement anchor)
    {
        const string Name = "username";
        const double Side = 16;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterStyle = PanelSurface(8, 0) };
        var search = new TextBox { PlaceholderText = Strings.T("Search name or number") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, search.PlaceholderText);
        object faces = OwnListFaces();
        var list = new PeopleList(ShowListFace, many: false);
        string Query() => search.Text.Trim();
        list.Clicked += row =>
        {
            flyout.Hide();
            switch (row.Id)
            {
                case Name:
                    _usernameAsked = Query().TrimStart('@');
                    Engine.FindUsername(_usernameAsked);
                    break;
                default:
                    OpenChatById(row.Id, row.Name);
                    break;
            }
        };

        Button Deed(string icon, string words, Func<Task> action)
        {
            Button tile = new InfoTile(icon, words, () =>
            {
                flyout.Hide();
                _ = action();
            }).View;
            tile.Height = 64;
            return tile;
        }
        Grid deeds = InfoPieces.Tiles(new FrameworkElement[]
        {
            Deed(FluentIcons.PeopleAdd, Strings.T("New group"), NewGroupAsync),
            Deed(FluentIcons.PersonAdd, Strings.T("New contact"), () => AddContactAsync()),
            Deed(FluentIcons.PeopleCommunityAdd, Strings.T("New community"), () =>
            {
                // In its section: its page opens there once it is made.
                Select("communities");
                ShowNewCommunity();
                return Task.CompletedTask;
            }),
        });
        deeds.Margin = new Thickness(Side, 6, Side, 4);

        TextBlock nobody = InfoPieces.Words("", 14, second: true);
        nobody.TextWrapping = TextWrapping.Wrap;
        nobody.TextAlignment = TextAlignment.Center;
        nobody.VerticalAlignment = VerticalAlignment.Top;
        nobody.HorizontalAlignment = HorizontalAlignment.Center;
        nobody.Margin = new Thickness(30, 56, 30, 0);
        // Whose a number is, once all of it is typed, over those it is in;
        // until then only what it lacks, when it is in nobody's.
        var whose = new Grid { Margin = new Thickness(Side, 6, Side, 6) };
        NumberAsk number = null!;
        string look = "";
        void ShowWhose(bool shown)
        {
            whose.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            string now = shown ? NumberLook(number) : "";
            if (now == look)
            {
                return;
            }
            look = now;
            whose.Children.Clear();
            if (shown)
            {
                whose.Children.Add(NumberAnswer(number, act =>
                {
                    flyout.Hide();
                    act();
                }));
            }
        }
        void Fill()
        {
            string query = Query();
            bool digits = Phone.Begun(query);
            number.Type(digits ? query : "", tell: false);
            var rows = new List<PersonRow>();
            // A username, as WhatsApp's search finds people by theirs.
            string handle = query.TrimStart('@');
            if (query.StartsWith('@') && handle.Length >= 3 && handle.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'))
            {
                rows.Add(new PersonRow(Name, Strings.F($"Message @{handle}"), Icon: FluentIcons.Chat));
            }
            rows.AddRange(PeopleRows(query).Where(row => number.Is != NumberIs.Found || row.Id != number.Id));
            ShowWhose(digits && (number.Is != NumberIs.Unfinished || rows.Count == 0));
            deeds.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            nobody.Text = rows.Count > 0 || digits ? "" : query.Length > 0 ? Strings.F($"“{query}” wasn't found") : Strings.T("Nobody here yet");
            list.Show(rows, ready: query.Length > 0);
        }
        number = NewNumberAsk(Fill);
        search.TextChanged += (_, _) => Fill();
        search.PreviewKeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                case Windows.System.VirtualKey.Enter when number.Is == NumberIs.Found:
                    string id = number.Id, name = NumberName(id);
                    args.Handled = true;
                    flyout.Hide();
                    OpenChatById(id, name);
                    break;
                case Windows.System.VirtualKey.Down:
                    list.Step(+1);
                    args.Handled = true;
                    break;
                case Windows.System.VirtualKey.Up:
                    list.Step(-1);
                    args.Handled = true;
                    break;
                case Windows.System.VirtualKey.Enter:
                    args.Handled = list.PickLit();
                    break;
            }
        };
        Action arrived = Fill;
        _contactsArrived = arrived;
        flyout.Closed += (_, _) =>
        {
            // New group, opened from here, may wait for them itself by now.
            if (ReferenceEquals(_contactsArrived, arrived))
            {
                _contactsArrived = null;
            }
            DropNumberAsk(number);
            LetGoOfListFaces(faces);
        };
        Fill();
        Engine.GetContacts();

        TextBlock title = InfoPieces.Words(Strings.T("New chat"), 16, strong: true);
        title.Margin = new Thickness(Side, 14, Side, 0);
        Border field = PanelSearch.Field(search);
        field.Margin = new Thickness(Side, 10, Side, 6);
        var content = new Grid
        {
            Width = 360,
            Height = Math.Clamp((Content.XamlRoot?.Size.Height ?? 800) - 120, 320, 600),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { title, field, deeds, whose, list.View, nobody },
        };
        Grid.SetRow(field, 1);
        Grid.SetRow(deeds, 2);
        Grid.SetRow(whose, 2);
        Grid.SetRow(list.View, 3);
        Grid.SetRow(nobody, 3);
        flyout.Content = content;
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    // --- new group -------------------------------------------------------------

    private void NewGroup_Click(object sender, RoutedEventArgs e) => _ = NewGroupAsync();

    /// <summary>The picture chosen for the group being made: it can only be
    /// set once WhatsApp has made it.</summary>
    private Windows.Storage.StorageFile? _createdGroupPicture;

    /// <summary>A picture, a name and the people: WhatsApp makes the group.</summary>
    private async Task NewGroupAsync()
    {
        Windows.Storage.StorageFile? picture = null;
        PeopleWindow? window = null;
        var name = new TextBox { PlaceholderText = Strings.T("Group name"), MaxLength = 100, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, name.PlaceholderText);
        name.TextChanged += (_, _) => window?.Check();
        var camera = new Button
        {
            Width = 52,
            Height = 52,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(26),
            Content = FluentIcons.Make(FluentIcons.Camera, 22, Res<Brush>("AccentTextFillColorPrimaryBrush")),
        };
        ToolTipService.SetToolTip(camera, Strings.T("Add group photo"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(camera, Strings.T("Add group photo"));
        camera.Click += async (_, _) =>
        {
            if (await PickPictureFileAsync() is not Windows.Storage.StorageFile file)
            {
                return;
            }
            try
            {
                using Windows.Storage.Streams.IRandomAccessStream stream = await file.OpenReadAsync();
                var shown = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 156 };
                await shown.SetSourceAsync(stream);
                camera.BorderThickness = new Thickness(0);
                camera.Content = new Border
                {
                    Width = 52,
                    Height = 52,
                    CornerRadius = new CornerRadius(26),
                    Background = new ImageBrush { ImageSource = shown, Stretch = Stretch.UniformToFill },
                };
                picture = file;
            }
            catch (Exception error)
            {
                Toast(Strings.T("That picture couldn't be used: ") + error.Message, ToastKind.Error);
            }
        };
        Grid top = InfoPieces.Columns(14, (camera, false), (name, true));
        top.Padding = new Thickness(20, 12, 20, 2);
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = Strings.T("New group"),
            Hint = Strings.T("Search name or number"),
            Rows = query => PeopleRows(query),
            Act = count => count == 0 ? Strings.T("Create group") : Strings.F($"Create group · {count}"),
            Ready = () => name.Text.Trim().Length > 0,
            Top = top,
            First = name,
        }, shown => window = shown);
        if (answer is not null)
        {
            _openCreatedGroup = true;
            _createdGroupPicture = picture;
            Engine.CreateGroup(name.Text.Trim(), answer.People.Select(person => person.Id));
        }
    }

    // --- selecting chats -------------------------------------------------------

    private void SelectChats_Click(object sender, RoutedEventArgs e) => StartSelectChats();

    /// <summary>The chats "Mark all as read" reads: every unread one, archived
    /// too, but not a locked one (its messages are counted nowhere).</summary>
    private List<ChatItem> UnreadChats() =>
        _allChats.Where(chat => !chat.Locked && (chat.Unread > 0 || chat.MarkedUnread)).ToList();

    private void ChatListMenu_Opening(object? sender, object e) =>
        MarkAllReadMenuItem.IsEnabled = UnreadChats().Count > 0;

    /// <summary>Comes in as the menus of <see cref="Ui.WindowMenu"/> do.</summary>
    private void ChatListMenu_Opened(object? sender, object e) => Motion.MenuIn((MenuFlyout)sender!);

    private void MarkAllRead_Click(object sender, RoutedEventArgs e)
    {
        foreach (ChatItem chat in UnreadChats())
        {
            Engine.MarkRead(chat.Id);
            Notifier.Remove(chat.Id);
        }
    }

    private void BuildChatSelectBar()
    {
        _chatSelectBar = new Grid { Padding = new Thickness(8, 8, 8, 8), ColumnSpacing = 2, Visibility = Visibility.Collapsed };
        _chatSelectBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chatSelectBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int column = 0; column < 4; column++)
        {
            _chatSelectBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        AddBarButton(_chatSelectBar, 0, "", Strings.T("Cancel (Esc)"), EndSelectChats);
        _chatSelectCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Style = Res<Style>("BodyStrongTextBlockStyle") };
        Grid.SetColumn(_chatSelectCount, 1);
        _chatSelectBar.Children.Add(_chatSelectCount);
        AddBarButton(_chatSelectBar, 2, "", Strings.T("Mark as read"), () => ForSelectedChats(chat => MarkChatRead(chat, true)));
        AddBarButton(_chatSelectBar, 3, "", Strings.T("Pin or unpin"), () =>
        {
            bool pin = SelectedChats().Any(chat => !chat.Pinned);
            ForSelectedChats(chat => TogglePinChat(chat, pin));
        });
        AddBarButton(_chatSelectBar, 4, "", Strings.T("Mute or unmute"), () =>
        {
            bool mute = SelectedChats().Any(chat => !chat.Muted);
            ForSelectedChats(chat => Engine.MuteChat(chat.Id, mute));
        });
        AddBarButton(_chatSelectBar, 5, "", Strings.T("Archive or unarchive"), () =>
        {
            List<ChatItem> chats = SelectedChats();
            ArchiveChats(chats, chats.Any(chat => !chat.Archived));
            EndSelectChats();
        });
        ChatListPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_chatSelectBar, ChatListPane.RowDefinitions.Count - 1);
        ChatListPane.Children.Add(_chatSelectBar);
        ChatList.SelectionChanged += (_, _) =>
        {
            if (_selectingChats)
            {
                int count = ChatList.SelectedItems.Count;
                _chatSelectCount.Text = count == 0 ? Strings.T("Select chats") : count == 1 ? Strings.T("1 selected") : Strings.F($"{count} selected");
            }
        };
    }

    private List<ChatItem> SelectedChats() => ChatList.SelectedItems.OfType<ChatItem>().ToList();

    private void ForSelectedChats(Action<ChatItem> action)
    {
        foreach (ChatItem chat in SelectedChats())
        {
            action(chat);
        }
        EndSelectChats();
    }

    private void StartSelectChats()
    {
        if (_selectingChats)
        {
            return;
        }
        _selectingChats = true;
        DropQuick();
        _syncingChats = true;
        ChatList.SelectionMode = ListViewSelectionMode.Multiple;
        ChatList.SelectedItems.Clear();
        _syncingChats = false;
        _chatSelectCount.Text = Strings.T("Select chats");
        _chatSelectBar.Visibility = Visibility.Visible;
    }

    private void EndSelectChats()
    {
        if (!_selectingChats)
        {
            return;
        }
        _syncingChats = true;
        ChatList.SelectionMode = ListViewSelectionMode.Single;
        ChatList.SelectedItem = _open is not null && Chats.Contains(_open) ? _open : null;
        _syncingChats = false;
        _selectingChats = false;
        _chatSelectBar.Visibility = Visibility.Collapsed;
    }
}
