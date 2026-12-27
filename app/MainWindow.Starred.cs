using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Starred messages, as WhatsApp's. From the chat list's menu, every chat's,
/// in the list's place (a message clicked opens its chat beside it, and the
/// list of stars stays); from a chat's info, that chat's alone, in the pane
/// beside the chat, with a way back to the info. Each shows who sent it to
/// where and when, over the message as its bubble; a search narrows them.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>One starred message: the message as the chat shows it, and
    /// what the line over it says.</summary>
    private sealed partial class StarredEntry
    {
        public required JsonElement Json { get; init; }
        public required string Chat { get; init; }
        public required string Id { get; init; }
        public required string ChatName { get; init; }
        /// <summary>Whose picture goes by it: ours, the sender's, or the chat's.</summary>
        public required string PictureId { get; init; }
        public required string Who { get; init; }
        /// <summary>The chat it went to, as the line says it ("" for none).</summary>
        public required string Where { get; init; }
        public required bool IsGroup { get; init; }
        public required long Ts { get; init; }
        /// <summary>What a search looks in, lower case.</summary>
        public required string Words { get; init; }
        /// <summary>Made when first shown, then kept.</summary>
        public MessageItem? Item { get; set; }
    }

    /// <summary>A list of starred messages: the page's (every chat) or the
    /// pane's (one chat).</summary>
    private sealed class StarredView
    {
        public required AutoSuggestBox Search { get; init; }
        public required ListView List { get; init; }
        public required ProgressRing Loading { get; init; }
        public required StackPanel Empty { get; init; }
        public required Border EmptyIcon { get; init; }
        public required TextBlock EmptyTitle { get; init; }
        public required TextBlock EmptyBody { get; init; }
        public required MenuFlyoutItem UnstarAll { get; init; }
        /// <summary>The chat it shows ("" for every chat).</summary>
        public string Chat { get; set; } = "";
        public List<StarredEntry> All { get; set; } = [];
        public ObservableCollection<StarredEntry> Shown { get; set; } = [];
        public bool Loaded { get; set; }
    }

    private StarredView _starredAll = null!;
    private StarredView _starredOne = null!;
    private Grid _starredPage = null!;
    private Border _starredPane = null!;
    private TextBlock _starredPaneTitle = null!;
    private bool _starredPageOpen;
    /// <summary>Set while a message from the page opens: the list it is in
    /// shows underneath, and the page stays.</summary>
    private bool _starredKeepPage;
    private DispatcherTimer? _starredRefresh;

    private void BuildStarred()
    {
        // The page, in the chat list's place.
        Grid pageHeader = SectionHeader(back: true);
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageHeader.Children.Add(SectionBack(Strings.T("Back"), CloseStarredPage));
        TextBlock pageTitle = SectionTitle(Strings.T("Starred messages"));
        Grid.SetColumn(pageTitle, 1);
        pageHeader.Children.Add(pageTitle);
        _starredAll = BuildStarredView(pageHeader, pane: false, out _starredPage);
        _starredPage.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_starredPage, Grid.GetColumn(ChatListPane));
        ChatView.Children.Add(_starredPage);

        // The pane, beside the chat, from its info.
        Button back = IconButton("\uE72B", Strings.T("Back to the chat's info (Esc)"), () => HideStarredPane(backToInfo: true), 15);
        back.Width = 36;
        back.Height = 36;
        back.Padding = new Thickness(0);
        back.CornerRadius = new CornerRadius(6);
        _starredPaneTitle = new TextBlock
        {
            Text = Strings.T("Starred messages"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            FontSize = 15,
            TextLineBounds = TextLineBounds.Tight,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var paneHeader = new Grid { ColumnSpacing = 6, Padding = new Thickness(8, 8, 8, 8) };
        paneHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        paneHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        paneHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        paneHeader.Children.Add(back);
        Grid.SetColumn(_starredPaneTitle, 1);
        paneHeader.Children.Add(_starredPaneTitle);
        _starredOne = BuildStarredView(paneHeader, pane: true, out Grid paneLayout);
        _starredPane = SidePane(paneLayout);
    }

    /// <summary>A header (with room for "More" in its last column), the
    /// search, and the list, its spinner and its empty state.</summary>
    private StarredView BuildStarredView(Grid header, bool pane, out Grid layout)
    {
        layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var unstarAll = new MenuFlyoutItem { Text = Strings.T("Unstar all"), Icon = new FontIcon { Glyph = "\uE8D9" } };
        var menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        menu.Items.Add(unstarAll);
        Button more = IconButton("\uE712", Strings.T("More options"), () => { }, 16);
        more.Width = pane ? 36 : 40;
        more.Height = pane ? 36 : 40;
        more.Padding = new Thickness(0);
        more.CornerRadius = new CornerRadius(6);
        more.Flyout = menu;
        Grid.SetColumn(more, header.ColumnDefinitions.Count - 1);
        header.Children.Add(more);
        layout.Children.Add(header);

        var search = new AutoSuggestBox
        {
            PlaceholderText = Strings.T("Search starred messages"),
            QueryIcon = new SymbolIcon(Symbol.Find),
            Margin = pane ? new Thickness(16, 0, 16, 8) : new Thickness(12, 0, 12, 8),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, Strings.T("Search starred messages"));
        Grid.SetRow(search, 1);
        layout.Children.Add(search);

        var item = new Style(typeof(ListViewItem));
        item.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        item.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        item.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            Padding = new Thickness(pane ? 8 : 4, 0, pane ? 8 : 4, 16),
            ItemContainerStyle = item,
            ItemTemplate = Xaml.Load<DataTemplate>(
                "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></DataTemplate>"),
        };
        Grid.SetRow(list, 2);
        layout.Children.Add(list);

        var loading = new ProgressRing
        {
            Width = 32,
            Height = 32,
            IsActive = false,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 48, 0, 0),
        };
        Grid.SetRow(loading, 2);
        layout.Children.Add(loading);

        // As Fluent's empty states: an icon, a title, a line under it.
        var emptyIcon = new Border
        {
            Width = 72,
            Height = 72,
            CornerRadius = new CornerRadius(36),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE735",
                FontSize = 30,
                Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
            },
        };
        var emptyTitle = new TextBlock
        {
            Style = Res<Style>("SubtitleTextBlockStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var emptyBody = new TextBlock
        {
            Style = Res<Style>("BodyTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 300,
        };
        var empty = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Children = { emptyIcon, emptyTitle, emptyBody },
        };
        Grid.SetRow(empty, 2);
        layout.Children.Add(empty);

        var view = new StarredView
        {
            Search = search,
            List = list,
            Loading = loading,
            Empty = empty,
            EmptyIcon = emptyIcon,
            EmptyTitle = emptyTitle,
            EmptyBody = emptyBody,
            UnstarAll = unstarAll,
        };
        list.ItemsSource = view.Shown;
        list.ContainerContentChanging += (_, args) =>
        {
            if (!args.InRecycleQueue && args.Item is StarredEntry entry && args.ItemContainer.ContentTemplateRoot is Grid cell)
            {
                FillStarredRow(cell, entry, pane);
            }
        };
        list.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is StarredEntry entry)
            {
                OpenStarred(entry);
            }
        };
        search.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                ShowStarredEntries(view);
            }
        };
        search.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && search.Text.Length > 0)
            {
                search.Text = "";
                ShowStarredEntries(view);
                args.Handled = true;
            }
        };
        unstarAll.Click += (_, _) => _ = UnstarAllAsync(view);
        return view;
    }

    // --- opening and closing ------------------------------------------------------

    private void Starred_Click(object sender, RoutedEventArgs e) => ShowStarredPage();

    /// <summary>Every chat's starred messages, in the chat list's place.</summary>
    private void ShowStarredPage()
    {
        if (!_starredPageOpen)
        {
            _starredPageOpen = true;
            ChatListPane.Visibility = Visibility.Collapsed;
            _starredPage.Visibility = Visibility.Visible;
            Motion.DrillIn(_starredPage);
            _starredAll.Search.Text = "";
        }
        LoadStarred(_starredAll, "");
    }

    /// <summary>Back to the chat list (the chat open beside it stays).</summary>
    private void CloseStarredPage()
    {
        if (!_starredPageOpen)
        {
            return;
        }
        _starredPageOpen = false;
        _starredPage.Visibility = Visibility.Collapsed;
        ChatListPane.Visibility = Visibility.Visible;
        // Narrow, with a chat open: the chat keeps the window.
        ApplyNarrowLayout();
        if (ChatListPane.Visibility == Visibility.Visible)
        {
            Motion.TakePlace(ChatListPane);
        }
        // Not held for nothing while shut.
        _starredAll.All = [];
        _starredAll.Shown.Clear();
        _starredAll.Loaded = false;
        _starredAll.Loading.IsActive = false;
    }

    /// <summary>One chat's starred messages, in the pane beside it.</summary>
    private void ShowStarredPane(string chat, string name)
    {
        LeaveInfo();
        _starredPaneTitle.Text = Strings.T("Starred messages");
        ToolTipService.SetToolTip(_starredPaneTitle, name.Length > 0 ? name : null);
        CloseSidePanes(keep: _starredPane);
        if (_starredOne.Chat != chat)
        {
            _starredOne.All = [];
            _starredOne.Shown.Clear();
            _starredOne.Loaded = false;
        }
        _starredOne.Search.Text = "";
        ShowSidePane(_starredPane);
        LoadStarred(_starredOne, chat);
    }

    private void HideStarredPane(bool backToInfo)
    {
        if (_starredPane.Visibility != Visibility.Visible)
        {
            return;
        }
        string chatId = _starredOne.Chat;
        _starredOne.All = [];
        _starredOne.Shown.Clear();
        _starredOne.Loaded = false;
        _starredOne.Loading.IsActive = false;
        Motion.SlideOut(_starredPane);
        if (!backToInfo || !ReturnToInfo(chatId))
        {
            ScheduleComposerFocusRestore();
        }
    }

    /// <summary>Asked of the engine: the spinner only while there is
    /// nothing to show yet.</summary>
    private void LoadStarred(StarredView view, string chat)
    {
        view.Chat = chat;
        if (!view.Loaded)
        {
            view.Empty.Visibility = Visibility.Collapsed;
            view.Loading.Visibility = Visibility.Visible;
            view.Loading.IsActive = true;
        }
        Engine.GetStarred(chat);
    }

    /// <summary>A message from the list: its chat opens there (the page
    /// stays, in place of the list).</summary>
    private void OpenStarred(StarredEntry entry)
    {
        _starredKeepPage = true;
        try
        {
            OpenMessage(entry.Chat, entry.Id, entry.ChatName);
        }
        finally
        {
            _starredKeepPage = false;
        }
    }

    // --- what the engine sends ------------------------------------------------------

    /// <summary>The "starred_messages" event: a chat's (or every chat's).</summary>
    private void StarredArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        var names = new Dictionary<string, string>();
        if (json.TryGetProperty("chat_names", out JsonElement given) && given.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty name in given.EnumerateObject())
            {
                names[name.Name] = name.Value.GetString() ?? "";
            }
        }
        StarredView? view = chat.Length == 0
            ? (_starredPageOpen ? _starredAll : null)
            : (_starredPane.Visibility == Visibility.Visible && _starredOne.Chat == chat ? _starredOne : null);
        if (view is null)
        {
            return;
        }
        // Already shown ones keep what they made (their pictures).
        var shown = new Dictionary<(string, string), StarredEntry>(view.All.Count);
        foreach (StarredEntry existing in view.All)
        {
            shown.TryAdd((existing.Chat, existing.Id), existing);
        }
        var entries = new List<StarredEntry>();
        foreach (JsonElement message in json.GetProperty("messages").EnumerateArray())
        {
            StarredEntry entry = StarredEntryFrom(message.Clone(), names);
            if (shown.TryGetValue((entry.Chat, entry.Id), out StarredEntry? kept))
            {
                entry.Item = kept.Item;
            }
            entries.Add(entry);
        }
        view.All = entries;
        view.Loaded = true;
        view.Loading.IsActive = false;
        view.Loading.Visibility = Visibility.Collapsed;
        ShowStarredEntries(view);
    }

    private StarredEntry StarredEntryFrom(JsonElement message, Dictionary<string, string> names)
    {
        string chat = message.GetProperty("chat").GetString() ?? "";
        string sender = message.GetProperty("sender").GetString() ?? "";
        bool fromMe = message.GetProperty("from_me").GetBoolean();
        ChatItem? item = _allChats.FirstOrDefault(candidate => candidate.Id == chat);
        string chatName = item?.Name is { Length: > 0 } listed ? listed
            : names.TryGetValue(chat, out string? named) && named.Length > 0 ? named
            : chat.Split('@')[0];
        bool isGroup = item?.IsGroup ?? chat.EndsWith("@g.us", StringComparison.Ordinal);
        bool self = IsSelf(chat);
        string senderName = message.GetProperty("sender_name").GetString() ?? "";
        // As WhatsApp says it: who sent it, then where it went ("You" for
        // a person's message to us).
        string who = fromMe ? Strings.T("You") : senderName.Length > 0 ? senderName : chatName;
        string where = self ? "" : isGroup ? chatName : fromMe ? chatName : Strings.T("You");
        string text = message.GetProperty("text").GetString() ?? "";
        string caption = message.GetProperty("caption").GetString() ?? "";
        string file = message.GetProperty("file_name").GetString() ?? "";
        return new StarredEntry
        {
            Json = message,
            Chat = chat,
            Id = message.GetProperty("id").GetString() ?? "",
            ChatName = chatName,
            PictureId = fromMe ? _me : isGroup && sender.Length > 0 ? sender : chat,
            Who = who,
            Where = where,
            IsGroup = isGroup,
            Ts = message.GetProperty("ts").GetInt64(),
            Words = $"{text} {caption} {file} {who} {chatName}".ToLowerInvariant(),
        };
    }

    /// <summary>The ones the search lets through (and not a locked chat's
    /// while Locked chats is shut), or why there are none.</summary>
    private void ShowStarredEntries(StarredView view)
    {
        string[] words = view.Search.Text.Trim().ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<StarredEntry> visible = view.All.Where(entry => !HiddenChat(entry.Chat)).ToList();
        view.Shown = new ObservableCollection<StarredEntry>(
            visible.Where(entry => words.All(entry.Words.Contains)));
        view.List.ItemsSource = view.Shown;
        view.UnstarAll.IsEnabled = visible.Count > 0;
        UpdateStarredEmpty(view, nothingAtAll: visible.Count == 0);
    }

    private static void UpdateStarredEmpty(StarredView view, bool nothingAtAll)
    {
        bool none = view.Loaded && view.Shown.Count == 0;
        view.Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        view.List.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        if (!none)
        {
            return;
        }
        view.EmptyIcon.Visibility = nothingAtAll ? Visibility.Visible : Visibility.Collapsed;
        view.EmptyTitle.Text = nothingAtAll ? Strings.T("No starred messages") : Strings.T("Nothing found.");
        view.EmptyBody.Text = nothingAtAll ? Strings.T("Star a message from its menu to find it here.") : "";
        view.EmptyBody.Visibility = nothingAtAll ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A message starred or unstarred (here, on the phone, or by
    /// the first sync): an unstarred one leaves the lists at once; a newly
    /// starred one comes in with the lists read again.</summary>
    private void StarredChanged(string chat, string id, bool starred)
    {
        CountStarredSoon(chat);
        foreach (StarredView view in new[] { _starredAll, _starredOne })
        {
            if (!view.Loaded)
            {
                continue;
            }
            if (!starred)
            {
                view.All.RemoveAll(entry => entry.Chat == chat && entry.Id == id);
                if (view.Shown.FirstOrDefault(entry => entry.Chat == chat && entry.Id == id) is StarredEntry gone)
                {
                    view.Shown.Remove(gone);
                }
                view.UnstarAll.IsEnabled = view.All.Any(entry => !HiddenChat(entry.Chat));
                UpdateStarredEmpty(view, nothingAtAll: !view.UnstarAll.IsEnabled);
            }
            else if (view.Chat.Length == 0 || view.Chat == chat)
            {
                // A whole sync's stars come one by one: read once they settle.
                _starredRefresh ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _starredRefresh.Tick -= RefreshStarred;
                _starredRefresh.Tick += RefreshStarred;
                _starredRefresh.Stop();
                _starredRefresh.Start();
            }
        }
    }

    private void RefreshStarred(object? sender, object args)
    {
        _starredRefresh?.Stop();
        if (_starredPageOpen)
        {
            Engine.GetStarred("");
        }
        if (_starredPane.Visibility == Visibility.Visible)
        {
            Engine.GetStarred(_starredOne.Chat);
        }
    }

    /// <summary>Unstar all, as WhatsApp's: asked first.</summary>
    private async Task UnstarAllAsync(StarredView view)
    {
        List<StarredEntry> all = view.All.Where(entry => !HiddenChat(entry.Chat)).ToList();
        if (all.Count == 0 || Content?.XamlRoot is not XamlRoot xamlRoot
            || VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(popup => popup.Child is ContentDialog))
        {
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = Theme.Current,
            Title = view.Chat.Length == 0 ? Strings.T("Unstar all messages?") : Strings.T("Unstar all messages in this chat?"),
            Content = new TextBlock
            {
                Text = Strings.T("The messages stay in their chats; only their stars are removed."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Unstar all"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }
        foreach (StarredEntry entry in all)
        {
            Engine.Star(entry.Chat, entry.Id, false);
        }
        Toast(Strings.T("Unstarred."), ToastKind.Success);
    }

    // --- a row ------------------------------------------------------------------------

    /// <summary>Who sent it to where and when, then the message as its
    /// bubble (ours on the right, in our colour).</summary>
    private void FillStarredRow(Grid cell, StarredEntry entry, bool pane)
    {
        cell.Children.Clear();
        cell.RowDefinitions.Clear();
        cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        PersonPicture face = Picture(entry.PictureId, entry.Who, false, 24);
        face.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(face);

        var line = new TextBlock
        {
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Style = Res<Style>("BodyTextBlockStyle"),
        };
        line.Inlines.Add(new Run { Text = entry.Who, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        // In the pane, a group's name would only repeat the pane's chat.
        string where = pane && entry.IsGroup ? "" : entry.Where;
        if (where.Length > 0)
        {
            line.Inlines.Add(new Run { Text = "  ▸  ", Foreground = Res<Brush>("TextFillColorTertiaryBrush"), FontSize = 11 });
            line.Inlines.Add(new Run { Text = where });
        }
        Grid.SetColumn(line, 1);
        top.Children.Add(line);
        ToolTipService.SetToolTip(line, where.Length > 0 ? $"{entry.Who} ▸ {where}" : entry.Who);

        var when = new TextBlock
        {
            Text = Format.ListTime(entry.Ts),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(when, 2);
        top.Children.Add(when);
        var chevron = new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 10,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(chevron, 3);
        top.Children.Add(chevron);
        cell.Children.Add(top);

        entry.Item ??= MessageItem.From(entry.Json, entry.IsGroup);
        FetchStarredMedia(entry.Item);
        FrameworkElement bubble = InfoBubble(entry.Item);
        bubble.Margin = entry.Item.FromMe ? new Thickness(48, 6, 0, 2) : new Thickness(32, 6, 16, 2);
        Grid.SetRow(bubble, 1);
        cell.Children.Add(bubble);

        cell.ContextFlyout = StarredRowMenu(entry);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell,
            $"{(where.Length > 0 ? $"{entry.Who} ▸ {where}" : entry.Who)}, {Format.ListTime(entry.Ts)}: {entry.Item.BodyText}");
    }

    /// <summary>A row on screen brings its photo or video as the chat would
    /// (Settings > Chats > Download by themselves), or a video's preview.</summary>
    private void FetchStarredMedia(MessageItem message)
    {
        if (!(message.IsPicture || message.IsVideo) || message.MediaPath.Length > 0 || message.Unavailable.Length > 0)
        {
            return;
        }
        if (message.IsVideo && !AutoDownloads(message))
        {
            if (!message.HasPreview && !message.ThumbRequested)
            {
                message.ThumbRequested = true;
                Engine.GetThumb(message.Chat, message.Id);
            }
            return;
        }
        if (!message.MediaRequested && AutoDownloads(message))
        {
            message.MediaRequested = true;
            message.IsDownloading = true;
            Engine.GetMedia(message.Chat, message.Id, auto: true);
        }
    }

    /// <summary>The starred messages shown, in either view, that are this one.</summary>
    private IEnumerable<MessageItem> StarredItems(string chat, string id) =>
        new[] { _starredAll, _starredOne }
            .SelectMany(view => view.All)
            .Where(entry => entry.Chat == chat && entry.Id == id && entry.Item is not null)
            .Select(entry => entry.Item!);

    private void StarredMediaArrived(string chat, string id, string path)
    {
        foreach (MessageItem message in StarredItems(chat, id))
        {
            message.MediaArrived(path);
        }
    }

    private void StarredMediaFailed(string chat, string id, string why)
    {
        foreach (MessageItem message in StarredItems(chat, id))
        {
            MarkUnavailable(message, why);
        }
    }

    private MenuFlyout StarredRowMenu(StarredEntry entry)
    {
        var menu = WindowMenu();
        menu.Items.Add(MenuItem(Strings.T("Go to message"), "\uE8A7", () => OpenStarred(entry)));
        menu.Items.Add(MenuItem(Strings.T("Unstar"), "\uE8D9", () =>
        {
            Engine.Star(entry.Chat, entry.Id, false);
            Toast(Strings.T("Unstarred."), ToastKind.Success);
        }));
        return menu;
    }
}
