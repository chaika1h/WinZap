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
        /// <summary>What it is, as the chips tell them apart: "media", "link",
        /// "document", "voice", or empty.</summary>
        public required string Sort { get; init; }
        /// <summary>As a search's result is, for what both show alike.</summary>
        public required FindHit Hit { get; init; }
        /// <summary>The first address in its words.</summary>
        public string? Link { get; init; }
        public string Key => $"{Chat} {Id}";
        /// <summary>Made when first asked for, then kept.</summary>
        public MessageItem? Item { get; set; }
    }

    /// <summary>A list of starred messages: the page's (every chat) or the
    /// pane's (one chat).</summary>
    private sealed class StarredView
    {
        public required TextBox Search { get; init; }
        /// <summary>The search and the chips under it.</summary>
        public required StackPanel Finds { get; init; }
        public required FlowRow Chips { get; init; }
        public required RowList Rows { get; init; }
        public required FoundPictures Pictures { get; init; }
        public required ProgressRing Loading { get; init; }
        public required StackPanel Empty { get; init; }
        public required Grid EmptyIcon { get; init; }
        public required TextBlock EmptyTitle { get; init; }
        public required TextBlock EmptyBody { get; init; }
        public required MenuFlyoutItem UnstarAll { get; init; }
        /// <summary>In the pane beside its chat, whose name isn't said again.</summary>
        public required bool Pane { get; init; }
        /// <summary>The sort chosen ("" for all), and those there are chips of.</summary>
        public string Sort { get; set; } = "";
        public List<(string Sort, Chip Chip)> Sorts { get; } = [];
        /// <summary>The chat it shows ("" for every chat).</summary>
        public string Chat { get; set; } = "";
        public List<StarredEntry> All { get; set; } = [];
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
        Button back = IconButton(FluentIcons.Back, Strings.T("Back to the chat's info (Esc)"), () => HideStarredPane(backToInfo: true), 18);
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

        var unstarAll = new MenuFlyoutItem { Text = Strings.T("Unstar all"), Icon = FluentIcons.ForMenu(FluentIcons.StarOff) };
        var menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        menu.Items.Add(unstarAll);
        Button more = IconButton(FluentIcons.More, Strings.T("More options"), () => { }, 18);
        more.Width = pane ? 36 : 40;
        more.Height = pane ? 36 : 40;
        more.Padding = new Thickness(0);
        more.CornerRadius = new CornerRadius(6);
        more.Flyout = menu;
        Grid.SetColumn(more, header.ColumnDefinitions.Count - 1);
        header.Children.Add(more);
        layout.Children.Add(header);

        var search = new TextBox { PlaceholderText = Strings.T("Search starred messages") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, Strings.T("Search starred messages"));
        var chips = new FlowRow { Margin = new Thickness(0, 6, 0, 0) };
        var finds = new StackPanel { Margin = pane ? new Thickness(16, 0, 16, 4) : new Thickness(12, 0, 12, 4), Children = { PanelSearch.Field(search), chips } };
        Grid.SetRow(finds, 1);
        layout.Children.Add(finds);

        var rows = new RowList(marks: false, bare: true);
        rows.View.Padding = new Thickness(pane ? 8 : 4, 0, pane ? 8 : 4, 16);
        rows.View.Resources["ListViewItemCornerRadius"] = new CornerRadius(8);
        Grid.SetRow(rows.View, 2);
        layout.Children.Add(rows.View);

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

        var emptyIcon = new Grid { Height = 44, HorizontalAlignment = HorizontalAlignment.Center };
        TextBlock emptyTitle = InfoPieces.Words("", 14.5, strong: true);
        emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        emptyTitle.Margin = new Thickness(0, 14, 0, 0);
        TextBlock emptyBody = InfoPieces.Words("", 13, second: true);
        emptyBody.HorizontalAlignment = HorizontalAlignment.Center;
        emptyBody.TextAlignment = TextAlignment.Center;
        emptyBody.TextWrapping = TextWrapping.Wrap;
        emptyBody.LineHeight = 19;
        emptyBody.MaxWidth = 260;
        emptyBody.Margin = new Thickness(0, 4, 0, 0);
        var empty = new StackPanel
        {
            Padding = new Thickness(24, 0, 24, 80),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Children = { emptyIcon, emptyTitle, emptyBody },
        };
        Grid.SetRow(empty, 2);
        layout.Children.Add(empty);

        var view = new StarredView
        {
            Search = search,
            Finds = finds,
            Chips = chips,
            Rows = rows,
            Pictures = new FoundPictures(this, pane ? "starred pane" : "starred"),
            Pane = pane,
            Loading = loading,
            Empty = empty,
            EmptyIcon = emptyIcon,
            EmptyTitle = emptyTitle,
            EmptyBody = emptyBody,
            UnstarAll = unstarAll,
        };
        search.TextChanged += (_, _) => ShowStarredEntries(view);
        search.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && search.Text.Length > 0)
            {
                search.Text = "";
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
        EmptyStarred(_starredAll);
        _starredAll.Loading.IsActive = false;
    }

    /// <summary>Nothing in it, until it is read again.</summary>
    private static void EmptyStarred(StarredView view)
    {
        view.All = [];
        view.Sort = "";
        view.Loaded = false;
        view.Rows.Show([]);
        view.Pictures.Clear();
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
            EmptyStarred(_starredOne);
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
        EmptyStarred(_starredOne);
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
        Engine.GetStarred(chat, _lockedOpen);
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
        string kind = message.GetProperty("kind").GetString() ?? "";
        string? link = LinkPattern().Match(kind == "text" ? text : caption) is { Success: true } address ? address.Value : null;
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
            Words = Fold($"{text} {caption} {file} {who} {chatName}"),
            Sort = kind switch
            {
                "image" or "video" or "ptv" or "sticker" => "media",
                "document" => "document",
                "audio" => "voice",
                _ => link is null ? "" : "link",
            },
            Link = kind == "text" ? link : null,
            Hit = HitOf(message, chat, chatName) with { Text = caption.Length > 0 ? caption : kind == "document" ? file : kind == "text" ? text : kind },
        };
    }

    /// <summary>The ones the search and the chosen chip let through (and not a
    /// locked chat's while Locked chats is shut), day by day and then month by
    /// month, or why there are none.</summary>
    private void ShowStarredEntries(StarredView view)
    {
        string query = view.Search.Text.Trim();
        string[] words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<StarredEntry> visible = view.All.Where(entry => !HiddenChat(entry.Chat)).ToList();
        ShowStarredSorts(view, visible);
        List<StarredEntry> found = visible
            .Where(entry => (view.Sort.Length == 0 || entry.Sort == view.Sort) && words.All(entry.Words.Contains)).ToList();
        var rows = new List<ListRow>();
        foreach (IGrouping<string, StarredEntry> part in found.GroupBy(StarredPart))
        {
            rows.Add(new ListRow("part " + part.Key, "", () => StarredHead(part.Key), name: part.Key));
            rows.AddRange(part.Select(entry => StarredRow(view, entry, query)));
        }
        view.Rows.Show(rows);
        view.Pictures.KeepOnly(found.Select(entry => (entry.Chat, entry.Id)));
        view.UnstarAll.IsEnabled = visible.Count > 0;
        ShowStarredNone(view, none: view.Loaded && found.Count == 0, nothingAtAll: visible.Count == 0);
    }

    private static readonly (string Sort, string Name)[] StarredSorts = [("media", "Media"), ("link", "Links"), ("document", "Documents"), ("voice", "Audio")];

    /// <summary>A chip for each sort there is one of, where there is more than
    /// one sort.</summary>
    private void ShowStarredSorts(StarredView view, List<StarredEntry> visible)
    {
        List<(string Sort, string Name)> there = StarredSorts.Where(sort => visible.Any(entry => entry.Sort == sort.Sort)).ToList();
        if (visible.All(entry => entry.Sort == there.FirstOrDefault().Sort))
        {
            there.Clear();
        }
        if (there.Count > 0)
        {
            there.Insert(0, ("", "All"));
        }
        if (there.All(sort => sort.Sort != view.Sort))
        {
            view.Sort = "";
        }
        if (!there.Select(sort => sort.Sort).SequenceEqual(view.Sorts.Select(sort => sort.Sort)))
        {
            view.Sorts.Clear();
            view.Chips.Children.Clear();
            foreach ((string sort, string name) in there)
            {
                var chip = new Chip(Strings.T(name), () =>
                {
                    view.Sort = sort;
                    ShowStarredEntries(view);
                    view.Rows.ToTop();
                });
                chip.Set(sort == view.Sort, still: true);
                chip.View.Margin = new Thickness(0, 2, 0, 2);
                view.Sorts.Add((sort, chip));
                view.Chips.Children.Add(chip.View);
            }
        }
        foreach ((string sort, Chip chip) in view.Sorts)
        {
            chip.Set(sort == view.Sort);
        }
        view.Chips.Visibility = there.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Where it stands: today, yesterday, or its month.</summary>
    private static string StarredPart(StarredEntry entry)
    {
        DateTime day = DayCalendar.LocalDay(entry.Ts);
        return day == DateTime.Today ? Strings.T("Today")
            : day == DateTime.Today.AddDays(-1) ? Strings.T("Yesterday")
            : day.ToString(Strings.Dates("MMMM yyyy"));
    }

    private static FrameworkElement StarredHead(string name)
    {
        TextBlock heading = InfoPieces.Words(name, 12.5, second: true, strong: true);
        heading.Margin = new Thickness(12, 10, 12, 6);
        return heading;
    }

    private void ShowStarredNone(StarredView view, bool none, bool nothingAtAll)
    {
        bool was = view.Empty.Visibility == Visibility.Visible && view.EmptyBody.Visibility == Visibility.Visible == nothingAtAll;
        view.Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        view.Rows.View.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        view.Finds.Visibility = nothingAtAll && view.Loaded ? Visibility.Collapsed : Visibility.Visible;
        if (!none || was)
        {
            return;
        }
        view.EmptyIcon.Children.Clear();
        view.EmptyIcon.Children.Add(nothingAtAll ? DrawnStar() : FluentIcons.Make(FluentIcons.Search, 30, Res<Brush>("TextFillColorSecondaryBrush")));
        view.EmptyTitle.Text = nothingAtAll ? Strings.T("No starred messages") : Strings.T("Nothing found.");
        view.EmptyBody.Text = nothingAtAll ? Strings.T("Star a message from its menu to find it here.") : "";
        view.EmptyBody.Visibility = nothingAtAll ? Visibility.Visible : Visibility.Collapsed;
        Motion.SlideUp(view.Empty);
    }

    /// <summary>A star that is drawn in one line as it comes.</summary>
    private static Microsoft.UI.Xaml.Shapes.Path DrawnStar()
    {
        // The line round it, in its own thicknesses.
        const double around = 48;
        var star = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = ShapeOf("M22,5.9 L27,16.1 L38.1,17.7 L30,25.6 L32,36.8 L22,31.4 L12,36.8 L14,25.6 L5.9,17.7 L17,16.1 Z"),
            Width = 44,
            Height = 44,
            Stroke = Res<Brush>("TextFillColorSecondaryBrush"),
            StrokeThickness = 2.4,
            StrokeLineJoin = PenLineJoin.Round,
        };
        if (Motion.Enabled)
        {
            star.StrokeDashArray = new DoubleCollection { around, around };
            var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            story.Children.Add(Motion.Tween(star, "StrokeDashOffset", around, 0, 900, Motion.DecelerateMax, layout: true));
            story.Completed += (_, _) =>
            {
                story.Stop();
                star.StrokeDashArray = null;
            };
            star.Loaded += (_, _) => story.Begin();
        }
        return star;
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
                DropStarred(view, chat, id);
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

    /// <summary>It leaves the list: its row closes up, and its day's
    /// heading with it if it was the last there.</summary>
    private void DropStarred(StarredView view, string chat, string id)
    {
        if (view.All.Find(entry => entry.Chat == chat && entry.Id == id) is not StarredEntry gone)
        {
            return;
        }
        view.All.Remove(gone);
        var keys = new HashSet<string> { gone.Key };
        string part = StarredPart(gone);
        if (!view.All.Any(entry => StarredPart(entry) == part && !HiddenChat(entry.Chat) && (view.Sort.Length == 0 || entry.Sort == view.Sort)))
        {
            keys.Add("part " + part);
        }
        view.Rows.Close(keys, () => ShowStarredEntries(view));
    }

    private void RefreshStarred(object? sender, object args)
    {
        _starredRefresh?.Stop();
        if (_starredPageOpen)
        {
            Engine.GetStarred("", _lockedOpen);
        }
        if (_starredPane.Visibility == Visibility.Visible)
        {
            Engine.GetStarred(_starredOne.Chat, _lockedOpen);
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

    /// <summary>A star's colour where it can be taken away.</summary>
    private static readonly SolidColorBrush StarGold = Theme.Paired(Windows.UI.Color.FromArgb(0xFF, 0xB7, 0x7A, 0x00), Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xC9, 0x4D));

    private ListRow StarredRow(StarredView view, StarredEntry entry, string query)
    {
        DateTime day = DayCalendar.LocalDay(entry.Ts);
        string when = day >= DateTime.Today.AddDays(-1) ? Format.Clock(entry.Ts) : day.ToString(Strings.Dates("d MMM"));
        // In the pane, a group's name would only repeat the pane's chat.
        string where = view.Pane && entry.IsGroup ? "" : entry.Where;
        return new ListRow(entry.Key, string.Join('\n', query, when, entry.Who, where, entry.Hit.Text, entry.Sort),
            () => MakeStarredRow(view, entry, where, when, query), () => OpenStarred(entry),
            $"{(where.Length > 0 ? $"{entry.Who} ▸ {where}" : entry.Who)}, {when}: {entry.Hit.Text}");
    }

    /// <summary>Who sent it to where and when, what it says, and its picture
    /// at the end. Pointed at, its star is in the time's place.</summary>
    private Grid MakeStarredRow(StarredView view, StarredEntry entry, string where, string when, string query)
    {
        PersonPicture face = Picture(entry.PictureId, entry.Who, false, 40);
        face.VerticalAlignment = VerticalAlignment.Top;
        face.Margin = new Thickness(0, 0, 13, 0);
        TextBlock who = InfoPieces.Words("", 14);
        who.Inlines.Add(new Run { Text = entry.Who, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (where.Length > 0)
        {
            who.Inlines.Add(new Run { Text = "  ›  " + where, Foreground = Res<Brush>("TextFillColorSecondaryBrush") });
        }
        ToolTipService.SetToolTip(who, where.Length > 0 ? $"{entry.Who} ▸ {where}" : entry.Who);
        TextBlock time = InfoPieces.Words(when, 12.5, second: true);
        time.Margin = new Thickness(8, 0, 0, 0);
        FrameworkElement said = entry.Sort == "voice" ? StarredVoice(entry) : StarredWords(entry, query);
        said.Margin = new Thickness(0, 2, 0, 0);
        var row = new Grid { Padding = new Thickness(12, 10, 12, 11), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { face, who, time, said } };
        foreach (GridLength width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRowSpan(face, 2);
        Grid.SetColumn(who, 1);
        Grid.SetColumn(time, 2);
        Grid.SetRow(said, 1);
        Grid.SetColumn(said, 1);
        Grid.SetColumnSpan(said, 2);
        if (entry.Sort != "document" && FindTileOf(view.Pictures, entry.Chat, entry.Hit, entry.Link, 52) is FrameworkElement tile)
        {
            tile.VerticalAlignment = VerticalAlignment.Top;
            tile.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(tile, 3);
            Grid.SetRowSpan(tile, 2);
            row.Children.Add(tile);
        }
        RowTools.Give(row, time, () =>
        {
            FrameworkElement star = FluentIcons.MakeFilled(FluentIcons.Filled.Star, 17, StarGold);
            Button take = InfoPieces.Quiet(star, 26, Strings.T("Unstar"), () => Motion.LetFall(star, () => Unstar(entry)));
            take.Width = 30;
            take.Margin = new Thickness(0, -4, -6, -4);
            return take;
        });
        row.ContextFlyout = StarredRowMenu(entry);
        return row;
    }

    /// <summary>Its words, two lines of them, after the icon of what it is
    /// when no picture says that.</summary>
    private static FrameworkElement StarredWords(StarredEntry entry, string query)
    {
        var said = new TextBlock
        {
            FontSize = 14,
            LineHeight = 20,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        string under = "";
        if (entry.Hit.Pictured || entry.Hit.Kind == "text")
        {
            AddFoundWords(said, entry.Hit with { Status = 0 }, query);
            under = entry.Link is { } link ? LinkHost(link) : "";
        }
        else
        {
            (string glyph, string words) = (entry.Item ??= MessageItem.From(entry.Json, entry.IsGroup)).SummaryLine;
            if (glyph.Length > 0)
            {
                said.Inlines.Add(new Run { Text = glyph, FontFamily = Res<FontFamily>("WinZapIcons"), Foreground = Theme.Brush("TextFillColorSecondaryBrush") });
            }
            AddHighlighted(said, Snippet(words, query), query);
            under = entry.Hit.Kind == "document" ? DocumentOf(entry.Hit).DocDetail : "";
        }
        MarkFound(said);
        return under.Length == 0 ? said : new StackPanel { Spacing = 1, Children = { said, InfoPieces.Words(under, 12.5, second: true) } };
    }

    /// <summary>A voice message, to be listened to there: on its bubble's
    /// colour, which its own are made for.</summary>
    private Border StarredVoice(StarredEntry entry)
    {
        MessageItem message = entry.Item ??= MessageItem.From(entry.Json, entry.IsGroup);
        Border button = VoicePlayButton(message, 30);
        button.VerticalAlignment = VerticalAlignment.Center;
        var wave = new Grid { Height = 28, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Waveform.SetMessage(wave, message);
        TextBlock length = InfoPieces.Words(message.VoiceTime, 12);
        length.Foreground = message.FromMe ? MessageItem.OwnBubbleSubtleBrush : Res<Brush>("TextFillColorSecondaryBrush");
        WhileShown(length, message, name =>
        {
            if (name is "" or nameof(MessageItem.VoiceTime))
            {
                length.Text = message.VoiceTime;
            }
        });
        Grid inside = InfoPieces.Columns(10, (button, false), (new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { wave, length } }, true));
        inside.Padding = new Thickness(0);
        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 4, 12, 6),
            CornerRadius = new CornerRadius(8),
            Background = message.FromMe ? MessageItem.OwnBubbleBrush : MessageItem.IncomingBubbleBrush,
            Child = inside,
        };
    }

    /// <summary>One star taken away here; Undo gives it back.</summary>
    private void Unstar(StarredEntry entry)
    {
        foreach (StarredView view in new[] { _starredAll, _starredOne })
        {
            DropStarred(view, entry.Chat, entry.Id);
        }
        Engine.Star(entry.Chat, entry.Id, false);
        Toast(Strings.T("Unstarred."), ToastKind.Success, Strings.T("Undo"), () => Engine.Star(entry.Chat, entry.Id, true));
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
        menu.Items.Add(MenuItem(Strings.T("Go to message"), FluentIcons.ToChat, () => OpenStarred(entry)));
        menu.Items.Add(MenuItem(Strings.T("Unstar"), FluentIcons.StarOff, () => Unstar(entry)));
        return menu;
    }
}
