using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A message's menu: the quick reactions on top, then what is used most
/// (Reply, Copy, Forward, Star) side by side, the rest in rows, and last, in
/// red, Report and Delete. Also the pinned-message bar,
/// selecting several messages, and what deleting or starring changes.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>More emoji, behind the pill's "+".</summary>
    private static readonly string[] MoreReactions =
    [
        "😀", "😁", "🤣", "😊", "😍", "🥰", "😘", "😎", "🤩", "🥳", "😏", "🤔",
        "🙄", "😴", "😅", "😭", "😡", "🤯", "😱", "🥺", "🤗", "🤝", "👏", "🙌",
        "💪", "👀", "🔥", "✨", "💯", "🎉", "💔", "❤️‍🔥", "💙", "💚", "💛", "🖤",
        "👎", "👌", "✌️", "🤞", "🫡", "🙈", "🌹", "☕", "🍀", "⚽", "✅", "❌",
    ];

    private Border _pinnedBar = null!;
    private TextBlock _historyBanner = null!;
    private TextBlock _pinnedText = null!;
    private string _pinnedId = "";

    private Grid _selectBar = null!;
    /// <summary>The card the message box stands on (StyleComposerBar).</summary>
    private Border? _composerCard;
    private TextBlock _selectCount = null!;
    private bool _selecting;

    /// <summary>Messages can be deleted for everyone for about two and a
    /// half days, as on the phone.</summary>
    private const long RevokeWindowSeconds = 60 * 60 * 60;

    private void BuildMessageMenu()
    {
        // The pinned message, between the header and the messages.
        _pinnedText = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var pinnedLabel = new TextBlock
        {
            Text = Strings.T("Pinned message"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
        };
        var pinnedGrid = new Grid { ColumnSpacing = 12 };
        pinnedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pinnedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pinnedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pinnedGrid.Children.Add(new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var pinnedWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        pinnedWords.Children.Add(pinnedLabel);
        pinnedWords.Children.Add(_pinnedText);
        Grid.SetColumn(pinnedWords, 1);
        pinnedGrid.Children.Add(pinnedWords);
        var unpin = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 14 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
        };
        ToolTipService.SetToolTip(unpin, Strings.T("Unpin"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(unpin, Strings.T("Unpin"));
        unpin.Click += (_, _) =>
        {
            if (_open is not null && _pinnedId.Length > 0)
            {
                Engine.PinMessage(_open.Id, _pinnedId, 0);
            }
        };
        Grid.SetColumn(unpin, 2);
        pinnedGrid.Children.Add(unpin);
        _pinnedBar = new Border
        {
            Padding = new Thickness(20, 6, 8, 6),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Visibility = Visibility.Collapsed,
            Child = pinnedGrid,
        };
        ToolTipService.SetToolTip(_pinnedBar, Strings.T("Go to the pinned message"));
        Cursors.Clickable(_pinnedBar);
        _pinnedBar.Tapped += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source && IsInside(source, unpin))
            {
                return;
            }
            JumpToMessage(_pinnedId);
        };
        InsertConversationRow(_pinnedBar, 1);
        // While the phone is asked for older messages.
        _historyBanner = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 6),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        InsertConversationRow(_historyBanner, 2);

        // Selecting several messages: this bar takes the message box's place.
        _selectBar = new Grid { Padding = new Thickness(12, 10, 16, 14), ColumnSpacing = 4, Visibility = Visibility.Collapsed };
        _selectBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _selectBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int column = 0; column < 4; column++)
        {
            _selectBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        AddBarButton(_selectBar, 0, "", Strings.T("Cancel selection (Esc)"), EndSelect);
        _selectCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Style = Res<Style>("BodyStrongTextBlockStyle") };
        Grid.SetColumn(_selectCount, 1);
        _selectBar.Children.Add(_selectCount);
        AddBarButton(_selectBar, 2, "", Strings.T("Copy"), () => CopyMessages(Selected()));
        AddBarButton(_selectBar, 3, "", Strings.T("Star"), () =>
        {
            List<MessageItem> chosen = Selected().Where(item => !item.IsRevoked).ToList();
            bool star = chosen.Any(item => !item.Starred);
            foreach (MessageItem message in chosen)
            {
                Engine.Star(message.Chat, message.Id, star);
            }
            EndSelect();
        });
        AddBarButton(_selectBar, 4, Glyphs.Forward, Strings.T("Forward"), async () =>
        {
            List<MessageItem> chosen = Selected().Where(item => !item.IsRevoked && item.Kind != "call").ToList();
            if (chosen.Count > 0)
            {
                await ForwardAsync(chosen);
                EndSelect();
            }
        });
        AddBarButton(_selectBar, 5, "", Strings.T("Delete"), async () =>
        {
            if (await DeleteAsync(Selected()))
            {
                EndSelect();
            }
        });
        Grid.SetRow(_selectBar, Grid.GetRow(ComposerArea));
        ConversationView.Children.Add(_selectBar);
        // The rows' checkboxes in the open chat's own colour, as its photos'
        // are (PhotoPick.cs); the rows' own ground is in the list's XAML.
        MessageList.Resources["ListViewItemCheckBoxSelectedBrush"] = ChatAccent.Fill;
        MessageList.Resources["ListViewItemCheckBoxSelectedPointerOverBrush"] = ChatAccent.FillHover;
        MessageList.Resources["ListViewItemCheckBoxSelectedPressedBrush"] = ChatAccent.FillPressed;
        MessageList.SelectionChanged += (_, args) =>
        {
            if (_selecting)
            {
                PicksSelectionChanged(args);
                UpdateSelectCount();
            }
        };
    }

    /// <summary>Puts a bar in the chat's own grid at <paramref name="row"/>,
    /// moving what was there and below down one.</summary>
    private void InsertConversationRow(FrameworkElement element, int row)
    {
        foreach (FrameworkElement child in ConversationView.Children.OfType<FrameworkElement>())
        {
            int at = Grid.GetRow(child);
            if (at >= row)
            {
                Grid.SetRow(child, at + 1);
            }
        }
        ConversationView.RowDefinitions.Insert(row, new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(element, row);
        ConversationView.Children.Add(element);
    }

    private static void AddBarButton(Grid bar, int column, string glyph, string tip, Action action)
    {
        Button button = IconButton(glyph, tip, action, 16);
        button.Padding = new Thickness(10);
        Grid.SetColumn(button, column);
        bar.Children.Add(button);
    }

    // --- the menu --------------------------------------------------------------

    /// <summary>The flyout's own frame is see-through: the pill and the menu
    /// draw their own, apart, as in WhatsApp.</summary>
    private static Style ClearPresenter()
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(0)));
        style.Setters.Add(new Setter(FlyoutPresenter.IsDefaultShadowEnabledProperty, false));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 640.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 900.0));
        return style;
    }

    /// <summary>The quick reactions in a pill of their own (a thread's ☺).</summary>
    private Border ReactionPill(MessageItem message, Action done) =>
        FloatingCard(QuickRow(message, done, QuickCell), 20, shadow: false);

    private void ShowMoreReactions(MessageItem message, FrameworkElement anchor, Action done, Action<Flyout>? opened = null)
    {
        var flyout = new Flyout();
        var root = new StackPanel { Spacing = 8, Width = 336 };
        var search = new TextBox { PlaceholderText = Strings.T("Search emoji") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, Strings.T("Search emoji"));
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 8, ItemWidth = 40, ItemHeight = 40 };
        var scroll = new ScrollViewer
        {
            Content = grid,
            MaxHeight = 260,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        void Fill(string query)
        {
            grid.Children.Clear();
            IEnumerable<string> list;
            if (_emojiCodes.Count == 0)
            {
                list = MoreReactions;
            }
            else if (string.IsNullOrWhiteSpace(query))
            {
                var seen = new HashSet<string>();
                list = _settings.RecentEmoji
                    .Concat(MoreReactions)
                    .Concat(_emojiCodes.Select(e => e.Emoji))
                    .Select(PreferredEmoji)
                    .Where(seen.Add)
                    .Take(240);
            }
            else
            {
                list = EmojisFor(query)
                    .Select(found => PreferredEmoji(found.Emoji))
                    .Distinct()
                    .Take(160);
            }
            foreach (string raw in list)
            {
                string emoji = PreferredEmoji(raw);
                var button = new Button
                {
                    Content = new TextBlock { Text = emoji, FontSize = 18 },
                    Padding = new Thickness(0),
                    Width = 38,
                    Height = 38,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                };
                if (EmojiName(emoji) is string label)
                {
                    ToolTipService.SetToolTip(button, label);
                }
                Cursors.Hand(button);
                MenuHover(button);
                button.CornerRadius = new CornerRadius(999);
                button.Click += (_, _) =>
                {
                    React(message, emoji);
                    _settings.RecentEmoji.Remove(emoji);
                    _settings.RecentEmoji.Insert(0, emoji);
                    if (_settings.RecentEmoji.Count > RecentLimit)
                    {
                        _settings.RecentEmoji.RemoveRange(RecentLimit, _settings.RecentEmoji.Count - RecentLimit);
                    }
                    _settings.Save();
                    flyout.Hide();
                    done();
                };
                grid.Children.Add(button);
            }
        }

        search.TextChanged += (_, _) => Fill(search.Text);
        Fill("");
        root.Children.Add(search);
        root.Children.Add(scroll);
        flyout.Content = root;
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        opened?.Invoke(flyout);
        flyout.ShowAt(anchor);
    }

    /// <summary>Right-click, the bar's ⋯, or the menu key on a message.</summary>
    private void ShowMessageMenu(MessageItem message, FrameworkElement target, Point? at)
    {
        if (_selecting)
        {
            return;
        }
        // Kept inside the window: a menu in a window of its own (not
        // constrained) loses its rows' hover and the hand pointer.
        var flyout = new Flyout { FlyoutPresenterStyle = ClearPresenter() };
        HoldHover(message, flyout, "menu");
        // The most used side by side on top, the others in rows under them,
        // and last, in red, what can't be taken back.
        var top = new List<Button>();
        var items = new StackPanel();
        var last = new StackPanel();
        void Deed(string glyph, string text, Action action) => top.Add(MenuDeed(flyout, glyph, text, action));
        void Item(string glyph, string text, Action action) => items.Children.Add(MenuRow(flyout, glyph, text, action));
        void Grave(string glyph, string text, Action action) => last.Children.Add(MenuRow(flyout, glyph, text, action, InfoPieces.Danger));

        bool inGroup = message.Chat.EndsWith("@g.us", StringComparison.Ordinal);
        bool someoneElse = !message.FromMe && message.SenderId.Length > 0;
        bool status = message.Chat == StatusChat;
        IReadOnlyList<MessageItem> parts = message.IsAlbum ? message.AlbumItems : new[] { message };
        List<MessageItem> failed = parts.Where(part => part is { Pending: true, Failed: true }).ToList();
        // Not WhatsApp's yet, so there is little to do with it.
        bool going = parts.All(part => part.Pending);
        if (failed.Count > 0)
        {
            Item("\uE72C", Strings.T("Send again"), () => failed.ForEach(part => Engine.Resend(part.Id)));
        }
        if (going)
        {
            if (message.Kind == "text")
            {
                Item("\uE8C8", Strings.T("Copy"), () => CopyText(message.Text));
            }
            Grave("\uE74D", Strings.T("Delete"), () =>
            {
                foreach (MessageItem part in parts.ToArray())
                {
                    Engine.DeleteMessage(part.Chat, part.Id, false);
                }
            });
        }
        if (!message.IsRevoked && !going)
        {
            Deed("", Strings.T("Reply"), () => StartReply(message));
            if (!status && message.CanEdit && _open?.Id == message.Chat)
            {
                Item("\uE70F", Strings.T("Edit"), () => StartEdit(message));
            }
            // Part of a discussion (it answers one, or is answered): its thread.
            if (message.Replies > 0 || message.QuoteId.Length > 0)
            {
                Item("\uE8F2", Strings.T("View thread"), () => ShowThread(message));
            }
            if (inGroup && someoneElse)
            {
                string name = message.SenderName.Length > 0 ? message.SenderName : message.SenderId.Split('@')[0];
                Item("\uE77B", Strings.T("Reply privately"), () => ReplyPrivately(message));
                Item("", Strings.F($"Message {name}"), () => OpenChatById(message.SenderId, name));
            }
            // A card's words (a contact's name, a poll's question and
            // options), not the details kept with it.
            string copy = message.Kind is "text" || message.CardShown
                ? message.Text
                : message.IsSpoken && message.VoiceTranscript.Length > 0
                    ? message.VoiceTranscript
                    : message.Caption;
            if (message.IsSpoken && !message.IsViewOnce)
            {
                Item("\uE8D2", Strings.T("Transcribe"), () => TranscribeVoice(message));
            }
            if (message.IsPicture)
            {
                // A photo or sticker: the picture itself, as WhatsApp copies it.
                Deed("", Strings.T("Copy"), () => WithMedia(message, path => CopyMediaAsync(message, path)));
            }
            else if (copy.Length > 0)
            {
                Deed("", Strings.T("Copy"), () => CopyText(copy));
            }
            // A view once message has nothing here to forward, and a call
            // isn't a message to begin with.
            if (!message.IsViewOnce && message.Kind != "call")
            {
                // An album: all its photos, not only the first.
                Deed(Glyphs.Forward, Strings.T("Forward"), () => _ = ForwardAsync(message.IsAlbum ? message.AlbumItems : new[] { message }));
            }
            if (!status)
            {
                bool pinned = _pinnedId == message.Id;
                Item(pinned ? "" : "", pinned ? Strings.T("Unpin") : Strings.T("Pin"), () =>
                {
                    if (pinned)
                    {
                        Engine.PinMessage(message.Chat, message.Id, 0);
                    }
                    else
                    {
                        _ = PinAsync(message);
                    }
                });
                Deed(message.Starred ? "" : "", message.Starred ? Strings.T("Unstar") : Strings.T("Star"), () =>
                {
                    bool star = !message.Starred;
                    foreach (MessageItem photo in message.IsAlbum ? message.AlbumItems : new[] { message })
                    {
                        Engine.Star(photo.Chat, photo.Id, star);
                    }
                });
                Item("\uE823", Strings.T("Remind me"), () => _ = ShowReminderPickerAsync(message));
                // In a chat whose messages disappear: Keep, as WhatsApp's.
                if (!message.IsRevoked && (message.Kept || _allChats.FirstOrDefault(chat => chat.Id == message.Chat) is { Ephemeral: > 0 }))
                {
                    Item("\uE8A4", message.Kept ? Strings.T("Unkeep") : Strings.T("Keep"),
                        () => Engine.KeepMessage(message.Chat, message.Id, !message.Kept));
                }
            }
            if (message.HasReceipts && !status)
            {
                Item("", Strings.T("Message info"), () => ShowMessageInfo(message));
            }
        }
        if (!status && !going)
        {
            Item("", Strings.T("Select"), () => StartSelect(message));
            if (HasMedia(message) && !message.IsRevoked)
            {
                // The file itself, as WhatsApp's menu offers it.
                Item("\uE896", Strings.T("Save as"), () => WithMedia(message, path => SaveMediaAsAsync(message, path)));
                Item("\uE72D", Strings.T("Share"), () => WithMedia(message, ShareMediaAsync));
                Item("\uE8A7", Strings.T("Open with"), () => WithMedia(message, OpenWithAsync));
            }
            // Someone else's message can be reported, as WhatsApp's.
            if (!message.FromMe && !message.IsRevoked && (Chats.FirstOrDefault(chat => chat.Id == message.Chat) ?? _open) is ChatItem where && where.Id == message.Chat)
            {
                if (inGroup)
                {
                    Grave("\uE7BA", Strings.T("Report to admins"), () => Engine.ReportToAdmins(message.Chat, message.Id));
                }
                Grave(ReportGlyph, Strings.T("Report"), () => _ = ReportAsync(where, message));
            }
            Grave("", Strings.T("Delete"), () => _ = DeleteAsync(message.IsAlbum ? message.AlbumItems : new[] { message }));
        }
        var card = new StackPanel { Width = 276, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        void Part(FrameworkElement part)
        {
            if (card.Children.Count > 0)
            {
                card.Children.Add(MenuSeparator());
            }
            card.Children.Add(part);
        }
        if (CanReact(message) && !message.IsRevoked && !going)
        {
            Part(QuickRow(message, () => flyout.Hide()));
        }
        if (top.Count > 0)
        {
            var deeds = new Grid { ColumnSpacing = 2 };
            foreach (Button deed in top)
            {
                Grid.SetColumn(deed, deeds.ColumnDefinitions.Count);
                deeds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                deeds.Children.Add(deed);
            }
            Part(deeds);
        }
        foreach (StackPanel rows in new[] { items, last })
        {
            if (rows.Children.Count > 0)
            {
                Part(rows);
            }
        }
        flyout.Content = FloatingCard(card, 8);
        var options = new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        if (at is Point point)
        {
            options.Position = point;
        }
        flyout.ShowAt(target, options);
    }

    /// <summary>One of a menu's most used, beside the others: its icon over its words.</summary>
    private static Button MenuDeed(Flyout flyout, string glyph, string text, Action action)
    {
        var face = new StackPanel { Spacing = 5 };
        FontIcon icon = Glyphs.Fix(new FontIcon { Glyph = glyph, FontSize = 17 });
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        face.Children.Add(icon);
        face.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            LineHeight = 15,
            MaxLines = 2,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
        });
        var button = new Button
        {
            Content = face,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(2, 9, 2, 7),
            MinWidth = 0,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        Cursors.Hand(button);
        MenuHover(button);
        button.Click += (_, _) =>
        {
            flyout.Hide();
            action();
        };
        return button;
    }

    /// <summary>One row of a menu card: an icon and its words.</summary>
    /// <param name="ink">Its colour, when it isn't the words' own.</param>
    private static Button MenuRow(Flyout flyout, string glyph, string text, Action action, Brush? ink = null)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        FontIcon icon = Glyphs.Fix(new FontIcon { Glyph = glyph, FontSize = 16 });
        row.Children.Add(icon);
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        if (ink is not null)
        {
            icon.Foreground = label.Foreground = ink;
        }
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 8, 16, 8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        Cursors.Hand(button);
        MenuHover(button);
        button.Click += (_, _) =>
        {
            flyout.Hide();
            action();
        };
        return button;
    }

    private static Border MenuSeparator() => new()
    {
        Height = 1,
        Margin = new Thickness(-4, 4, -4, 4),
        Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
    };

    /// <summary>Right-click beside the messages, not on one: what WhatsApp
    /// offers there.</summary>
    private void ShowChatMenu(FrameworkElement target, Point? at)
    {
        if (_open is null || _selecting)
        {
            return;
        }
        // Kept inside the window: a menu in a window of its own (not
        // constrained) loses its rows' hover and the hand pointer.
        var flyout = new Flyout { FlyoutPresenterStyle = ClearPresenter() };
        var items = new StackPanel { MinWidth = 220, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        items.Children.Add(MenuRow(flyout, "\uE73A", Strings.T("Select messages"), () => StartSelect(null)));
        items.Children.Add(MenuRow(flyout, "\uE711", Strings.T("Close chat"), () =>
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }));
        flyout.Content = FloatingCard(items, 8);
        var options = new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        if (at is Point point)
        {
            options.Position = point;
        }
        flyout.ShowAt(target, options);
    }

    /// <summary>Opens the chat with the message's author, replying to it there.</summary>
    private void ReplyPrivately(MessageItem message)
    {
        string name = message.SenderName.Length > 0 ? message.SenderName : message.SenderId.Split('@')[0];
        OpenChatById(message.SenderId, name);
        if (_open?.Id == message.SenderId)
        {
            string group = Chats.FirstOrDefault(chat => chat.Id == message.Chat)?.Name
                ?? _allChats.FirstOrDefault(chat => chat.Id == message.Chat)?.Name ?? Strings.T("Group");
            StartReply(message, $"{name} · {group}");
        }
    }

    /// <summary>How long a pin lasts, asked as WhatsApp does: 24 hours,
    /// 7 days or Always.</summary>
    private async Task PinAsync(MessageItem message)
    {
        var choices = new RadioButtons
        {
            ItemsSource = new[] { Strings.T("24 hours"), Strings.T("7 days"), Strings.T("Always") },
            SelectedIndex = 1,
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(choices);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Choose how long your pin lasts"),
            Content = content,
            PrimaryButtonText = Strings.T("Pin"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            // Always: the engine's mark for a pin with no end.
            uint days = choices.SelectedIndex switch { 0 => 1, 2 => uint.MaxValue, _ => 7 };
            Engine.PinMessage(message.Chat, message.Id, days);
        }
    }

    /// <summary>Asks: for me, or (our recent ones) for everyone. True when
    /// something was deleted.</summary>
    private async Task<bool> DeleteAsync(IReadOnlyList<MessageItem> messages)
    {
        if (messages.Count == 0)
        {
            return false;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool isGroupAdmin = _open is { IsGroup: true, IsAdmin: true };
        bool everyone = messages.All(message =>
            !message.IsRevoked && (
                (message.FromMe && now - message.Ts < RevokeWindowSeconds)
                || (isGroupAdmin && message.Chat == _open!.Id)));
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = messages.Count == 1 ? Strings.T("Delete message?") : Strings.F($"Delete {messages.Count} messages?"),
            Content = everyone ? null : Strings.T("It will be deleted here and on your other devices."),
            PrimaryButtonText = everyone ? Strings.T("Delete for everyone") : Strings.T("Delete for me"),
            SecondaryButtonText = everyone ? Strings.T("Delete for me") : "",
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        ContentDialogResult result = await HeadedDialog.AskAsync(dialog);
        bool forEveryone = everyone && result == ContentDialogResult.Primary;
        bool forMe = everyone ? result == ContentDialogResult.Secondary : result == ContentDialogResult.Primary;
        if (!forEveryone && !forMe)
        {
            return false;
        }
        foreach (MessageItem message in messages)
        {
            Engine.DeleteMessage(message.Chat, message.Id, forEveryone);
        }
        return true;
    }

    private static void CopyMessages(IReadOnlyList<MessageItem> messages)
    {
        if (messages.Count == 1)
        {
            string only = messages[0].Kind == "text" || messages[0].CardShown ? messages[0].Text : messages[0].Caption;
            CopyText(only.Length > 0 ? only : messages[0].Summary);
            return;
        }
        // As WhatsApp copies several: "[12:16] Name: text", oldest first.
        CopyText(string.Join(Environment.NewLine, messages.OrderBy(message => message.Ts).Select(message =>
            $"[{Format.When(message.Ts)}] {(message.FromMe ? Strings.T("You") : message.SenderName.Length > 0 ? message.SenderName : "")}: {message.Summary}")));
    }

    // --- selecting -------------------------------------------------------------

    /// <summary>What is selected, oldest first: an album's photos that are
    /// ticked, each as itself (not the album's first photo for them all).</summary>
    private List<MessageItem> Selected() => MessageList.SelectedItems.OfType<MessageItem>()
        .SelectMany(item => item.IsAlbum ? item.AlbumItems.Where(photo => photo.AlbumPicked) : new[] { item })
        .OrderBy(item => item.Ts)
        .ToList();

    private void StartSelect(MessageItem? first)
    {
        HideReactBar();
        _selecting = true;
        SetPicking(true);
        MessageList.SelectionMode = ListViewSelectionMode.Multiple;
        if (first is not null)
        {
            MessageList.SelectedItems.Add(first);
        }
        UpdateSelectCount();
        ComposerArea.Visibility = Visibility.Collapsed;
        if (_readOnlyBar is not null)
        {
            _readOnlyBar.Visibility = Visibility.Collapsed;
        }
        _selectBar.Visibility = Visibility.Visible;
        Motion.SlideUp(_selectBar, distance: 10, milliseconds: 150);
    }

    private void EndSelect()
    {
        if (!_selecting)
        {
            return;
        }
        _selecting = false;
        MessageList.SelectionMode = ListViewSelectionMode.None;
        SetPicking(false);
        // The bar gives its place back at once, never fading over the
        // message box: the box showed through it, and the row kept the bar's
        // height until it had gone, the messages then dropping while their
        // ticks were still sliding away.
        Motion.Cancel(_selectBar);
        _selectBar.Visibility = Visibility.Collapsed;
        ComposerArea.Visibility = ComposerVisibilityFor(_open);
        if (_open is not null)
        {
            ApplyCommunityChat(_open);
            ScheduleComposerFocusRestore();
        }
        if (ComposerArea.Visibility == Visibility.Visible)
        {
            // Their cards are one size, in one place: the card stays, and
            // only what is in it fades in.
            foreach (FrameworkElement child in ComposerArea.Children.OfType<FrameworkElement>())
            {
                if (!ReferenceEquals(child, _composerCard) && child.Visibility == Visibility.Visible)
                {
                    Motion.FadeIn(child);
                }
            }
        }
    }

    // --- what the engine reports -----------------------------------------------

    private static MessageItem RebuildAlbum(List<MessageItem> items)
    {
        MessageItem lead = items[0];
        if (items.Count >= 2)
        {
            lead.SetAlbum(items);
        }
        else
        {
            lead.ClearAlbum();
        }
        return lead;
    }

    private void MessageActionEvent(string type, JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        switch (type)
        {
            case "revoked":
            {
                string id = json.GetProperty("id").GetString() ?? "";
                string text = json.GetProperty("text").GetString() ?? "";
                for (int index = 0; index < Messages.Count; index++)
                {
                    MessageItem current = Messages[index];
                    if (current.Chat == chat && current.Id == id)
                    {
                        if (current.IsAlbum)
                        {
                            MessageItem leadCopy = current.AlbumItems[0];
                            List<MessageItem> remaining = current.AlbumItems.Where(c => c.Id != id).ToList();
                            current.ClearAlbum();
                            if (remaining.Count > 0)
                            {
                                Messages[index] = RebuildAlbum(remaining);
                                Messages.Insert(index, MessageItem.RevokedCopy(leadCopy, text));
                            }
                            else
                            {
                                Messages[index] = MessageItem.RevokedCopy(current, text);
                            }
                        }
                        else
                        {
                            Messages[index] = MessageItem.RevokedCopy(current, text);
                        }
                        break;
                    }
                    if (current.IsAlbum && current.AlbumItems.Any(c => c.Chat == chat && c.Id == id))
                    {
                        MessageItem? revokedChild = current.AlbumItems.FirstOrDefault(c => c.Id == id);
                        List<MessageItem> remaining = current.AlbumItems.Where(c => c.Id != id).ToList();
                        Messages[index] = RebuildAlbum(remaining);
                        if (revokedChild is not null)
                        {
                            Messages.Insert(index + 1, MessageItem.RevokedCopy(revokedChild, text));
                        }
                        break;
                    }
                }
                KeptChatDeleted(chat, id, text);
                ForgetTranscripts(chat, new[] { id });
                ThreadChanged(chat, id);
                break;
            }
            case "edited":
            {
                // Its bubble again, as it is now (the list's day and run
                // marks are put back as for any change to it).
                string id = json.GetProperty("id").GetString() ?? "";
                bool isGroup = chat.EndsWith("@g.us", StringComparison.Ordinal);
                for (int index = 0; index < Messages.Count; index++)
                {
                    MessageItem current = Messages[index];
                    if (current.Chat == chat && current.Id == id && !current.IsAlbum)
                    {
                        Messages[index] = MessageItem.From(json.GetProperty("message"), isGroup);
                    }
                    else if (current.IsAlbum && current.AlbumItems.Any(c => c.Chat == chat && c.Id == id))
                    {
                        List<MessageItem> updated = current.AlbumItems
                            .Select(c => c.Chat == chat && c.Id == id ? MessageItem.From(json.GetProperty("message"), isGroup) : c)
                            .ToList();
                        if (!ReferenceEquals(updated[0], current))
                        {
                            current.ClearAlbum();
                        }
                        Messages[index] = RebuildAlbum(updated);
                    }
                }
                ThreadChanged(chat, id);
                break;
            }
            case "deleted":
            {
                string id = json.GetProperty("id").GetString() ?? "";
                for (int index = 0; index < Messages.Count; index++)
                {
                    MessageItem current = Messages[index];
                    if (current.Chat == chat && current.Id == id && !current.IsAlbum)
                    {
                        Messages.RemoveAt(index);
                        break;
                    }
                    if (current.IsAlbum && current.AlbumItems.Any(c => c.Chat == chat && c.Id == id))
                    {
                        List<MessageItem> remaining = current.AlbumItems.Where(c => c.Id != id).ToList();
                        if (remaining.Count == 0 || !ReferenceEquals(remaining[0], current))
                        {
                            current.ClearAlbum();
                        }
                        if (remaining.Count > 0)
                        {
                            Messages[index] = RebuildAlbum(remaining);
                        }
                        else
                        {
                            Messages.RemoveAt(index);
                        }
                        break;
                    }
                }
                // Deleted on the phone while this chat was kept, not open.
                KeptChatDeleted(chat, id, null);
                ForgetTranscripts(chat, new[] { id });
                ThreadForgets(chat, [id]);
                break;
            }
            case "kept_in_chat":
            {
                string id = json.GetProperty("id").GetString() ?? "";
                bool kept = json.GetProperty("kept").GetBoolean();
                foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id).Concat(ThreadCopies(chat, id)))
                {
                    message.Kept = kept;
                }
                break;
            }
            case "starred":
            {
                string id = json.GetProperty("id").GetString() ?? "";
                bool starred = json.GetProperty("starred").GetBoolean();
                foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id).Concat(ThreadCopies(chat, id)))
                {
                    message.Starred = starred;
                }
                StarredChanged(chat, id, starred);
                break;
            }
            case "pinned_message":
                if (_open?.Id != chat)
                {
                    break;
                }
                if (json.GetProperty("message") is { ValueKind: JsonValueKind.Object } pinned)
                {
                    MessageItem item = MessageItem.From(pinned, _open.IsGroup);
                    _pinnedId = item.Id;
                    string who = item.FromMe ? Strings.T("You") : item.SenderName;
                    _pinnedText.Text = item.Kind == "missing"
                        ? Strings.T("Click to go to the message")
                        : (_open.IsGroup && who.Length > 0 ? who + ": " : "") + item.Summary;
                    _pinnedBar.Visibility = Visibility.Visible;
                }
                else
                {
                    _pinnedId = "";
                    _pinnedBar.Visibility = Visibility.Collapsed;
                }
                break;
        }
    }
}
