using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Scheduled messages: queue a message to send automatically at a chosen date
/// and time while WinZap is open and connected. Accessible by right-clicking
/// the Send button, pressing Ctrl+Shift+Enter in the composer, or opening
/// "Scheduled messages" from the chat / main menu.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _scheduledTimer;
    private Border? _scheduledBar;
    private TextBlock? _scheduledBarText;

    private void BuildScheduledBar()
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new FontIcon
        {
            Glyph = "\uE823",
            FontSize = 14,
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        _scheduledBarText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(_scheduledBarText, 1);
        row.Children.Add(_scheduledBarText);

        var manage = new Button
        {
            Content = Strings.T("Manage"),
            Padding = new Thickness(10, 3, 10, 4),
            FontSize = 12,
            CornerRadius = new CornerRadius(12),
            VerticalAlignment = VerticalAlignment.Center,
        };
        manage.Click += (_, _) =>
        {
            if (_open is { } chat)
            {
                _ = ShowScheduledMessagesDialogAsync(chat.Id);
            }
        };
        Grid.SetColumn(manage, 2);
        row.Children.Add(manage);

        _scheduledBar = new Border
        {
            Margin = new Thickness(20, 4, 20, 0),
            Padding = new Thickness(12, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = row,
        };
        InsertConversationRow(_scheduledBar, Grid.GetRow(ComposerArea));

        // Right-clicking SendButton offers "Schedule message…" right where the user sends.
        SendButton.AddHandler(UIElement.ContextRequestedEvent,
            new Windows.Foundation.TypedEventHandler<UIElement, ContextRequestedEventArgs>(SendButton_ContextRequested), true);
        ToolTipService.SetToolTip(SendButton, Strings.T("Send (Enter) · Right-click to schedule"));
    }

    private void SendButton_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (_open is null)
        {
            return;
        }
        args.Handled = true;
        var menu = WindowMenu();
        menu.Items.Add(MenuItem(Strings.T("Schedule message…"), "\uE823", () => _ = ShowScheduleMessageDialogAsync(_open)));
        int count = _settings.ScheduledMessages.Count(m => m.ChatId == _open.Id);
        if (count > 0)
        {
            menu.Items.Add(MenuItem(
                count == 1 ? Strings.T("View 1 scheduled message") : Strings.F($"View {count} scheduled messages"),
                "\uE8FD",
                () => _ = ShowScheduledMessagesDialogAsync(_open.Id)));
        }
        menu.ShowAt(SendButton);
    }

    private void StartScheduledMessages()
    {
        if (_scheduledTimer is not null)
        {
            return;
        }
        _scheduledTimer = new DispatcherTimer { Interval = ScheduledTimerInterval() };
        _scheduledTimer.Tick += (_, _) =>
        {
            CheckDueScheduledMessages();
            SyncScheduledTimerInterval();
        };
        _scheduledTimer.Start();
        CheckDueScheduledMessages();
    }

    private TimeSpan ScheduledTimerInterval() =>
        _settings.ScheduledMessages.Count > 0 ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(60);

    private void SyncScheduledTimerInterval()
    {
        if (_scheduledTimer is null)
        {
            return;
        }
        TimeSpan desired = ScheduledTimerInterval();
        if (_scheduledTimer.Interval != desired)
        {
            _scheduledTimer.Interval = desired;
        }
    }

    private void StopScheduledMessages()
    {
        _scheduledTimer?.Stop();
    }

    private void ClearScheduledOnLogout()
    {
        if (_settings.ScheduledMessages.Count > 0)
        {
            _settings.ScheduledMessages.Clear();
            _settings.Save();
        }
        UpdateScheduledBanner();
    }

    private void UpdateScheduledBanner()
    {
        ShowWaiting();
        if (_scheduledBar is null || _scheduledBarText is null)
        {
            return;
        }
        if (_open is null)
        {
            _scheduledBar.Visibility = Visibility.Collapsed;
            return;
        }
        List<ScheduledMessage> forChat = _settings.ScheduledMessages
            .Where(m => m.ChatId == _open.Id)
            .OrderBy(m => m.SendAtUnix)
            .ToList();
        if (forChat.Count == 0)
        {
            _scheduledBar.Visibility = Visibility.Collapsed;
            return;
        }
        DateTimeOffset next = DateTimeOffset.FromUnixTimeSeconds(forChat[0].SendAtUnix).ToLocalTime();
        _scheduledBarText.Text = forChat.Count == 1
            ? Strings.F($"1 scheduled message · next at {next:g}")
            : Strings.F($"{forChat.Count} scheduled messages · next at {next:g}");
        _scheduledBar.Visibility = Visibility.Visible;
    }

    private void CheckDueScheduledMessages()
    {
        if (_quitting || _locked || !_engineConnected || _settings.DndMode || _settings.ScheduledMessages.Count == 0)
        {
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<ScheduledMessage> due = _settings.ScheduledMessages
            .Where(m => m.SendAtUnix <= now)
            .OrderBy(m => m.SendAtUnix)
            .ToList();
        if (due.Count == 0)
        {
            return;
        }
        foreach (ScheduledMessage item in due)
        {
            _settings.ScheduledMessages.Remove(item);
        }
        _settings.Save();
        SyncScheduledTimerInterval();
        UpdateScheduledBanner();

        foreach (ScheduledMessage item in due)
        {
            DispatchScheduledMessage(item);
        }
    }

    private void DispatchScheduledMessage(ScheduledMessage item)
    {
        Engine.SendText(
            item.ChatId,
            item.Text,
            item.ReplyToId.Length > 0 ? item.ReplyToId : null,
            item.ReplyQuoteChat.Length > 0 ? item.ReplyQuoteChat : null,
            item.Mentions.Count > 0 ? item.Mentions : null);
        if (AppWindow is not null && AppWindow.IsVisible)
        {
            string target = item.ChatName.Length > 0 ? item.ChatName : item.ChatId;
            Toast(Strings.F($"Sent scheduled message to {target}"), ToastKind.Success);
        }
    }

    private void ScheduledMessages_Click(object sender, RoutedEventArgs e) =>
        _ = ShowScheduledMessagesDialogAsync(null);

    /// <summary>Dialog to schedule the current composer text (or a new message) for a chosen date/time.</summary>
    private async Task ShowScheduleMessageDialogAsync(ChatItem chat)
    {
        string rawComposer = _open?.Id == chat.Id
            ? Composer.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim()
            : "";
        bool tookFromComposer = rawComposer.Length > 0;
        string replyId = _open?.Id == chat.Id && _replyTo is not null ? _replyTo.Id : "";
        string replyQuoteChat = _open?.Id == chat.Id && _replyTo is not null && _replyTo.Chat != chat.Id ? _replyTo.Chat : "";
        string replyPreview = _open?.Id == chat.Id && _replyTo is not null ? ReminderSnippet(_replyTo) : "";

        DateTimeOffset now = DateTimeOffset.Now;
        DateTimeOffset tomorrowNine = new(now.Date.AddDays(1).AddHours(9), now.Offset);
        DateTimeOffset defaultCustom = now.AddHours(1);

        var textBox = new TextBox
        {
            Header = Strings.T("Message"),
            PlaceholderText = Strings.T("Type a message"),
            Text = rawComposer,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 68,
            MaxHeight = 140,
        };

        var body = new StackPanel { Spacing = 10, Width = 380 };
        body.Children.Add(textBox);

        if (replyPreview.Length > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Strings.F($"Replying to: {replyPreview}"),
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        ContentDialog? dialog = null;
        DateTimeOffset? chosen = null;

        Button QuickButton(string label, string detail, DateTimeOffset when)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var right = new TextBlock
            {
                Text = detail,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                Style = Res<Style>("CaptionTextBlockStyle"),
            };
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            var btn = new Button
            {
                Content = grid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
            };
            btn.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(textBox.Text))
                {
                    Toast(Strings.T("Type a message first."), ToastKind.Info);
                    return;
                }
                chosen = when;
                dialog?.Hide();
            };
            return btn;
        }

        body.Children.Add(QuickButton(Strings.T("In 15 minutes"), now.AddMinutes(15).ToString("t"), now.AddMinutes(15)));
        body.Children.Add(QuickButton(Strings.T("In 1 hour"), now.AddHours(1).ToString("t"), now.AddHours(1)));
        body.Children.Add(QuickButton(Strings.T("In 3 hours"), now.AddHours(3).ToString("t"), now.AddHours(3)));
        body.Children.Add(QuickButton(Strings.T("Tomorrow at 9:00 AM"), tomorrowNine.ToString("ddd t"), tomorrowNine));

        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Custom date and time"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            Margin = new Thickness(0, 4, 0, 0),
        });
        var datePicker = new CalendarDatePicker
        {
            Date = defaultCustom,
            MinDate = now.Date,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var timePicker = new TimePicker
        {
            Time = defaultCustom.TimeOfDay,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        body.Children.Add(datePicker);
        body.Children.Add(timePicker);
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Sends automatically at the chosen time while WinZap is open and connected."),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        });

        dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Schedule message · {chat.Name}"),
            Content = new ScrollViewer { Content = body, MaxHeight = 520 },
            PrimaryButtonText = Strings.T("Schedule"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = textBox.Text.Trim().Length > 0,
        };
        textBox.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = textBox.Text.Trim().Length > 0;

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (datePicker.Date is not DateTimeOffset pickedDate)
            {
                return;
            }
            DateTime local = pickedDate.Date + timePicker.Time;
            chosen = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        if (chosen is not DateTimeOffset sendAt)
        {
            return;
        }
        string messageText = textBox.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (messageText.Length == 0)
        {
            return;
        }
        if (sendAt <= DateTimeOffset.Now.AddSeconds(10))
        {
            Toast(Strings.T("Choose a time in the future."), ToastKind.Info);
            return;
        }

        List<string> mentions = [];
        if (tookFromComposer && _open?.Id == chat.Id)
        {
            (messageText, mentions) = WithMentions(messageText);
            Composer.Text = "";
            DropDraft(_open.Id);
            CancelReply();
        }

        _settings.ScheduledMessages.Add(new ScheduledMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            ChatId = chat.Id,
            ChatName = chat.Name,
            Text = messageText,
            ReplyToId = replyId,
            ReplyQuoteChat = replyQuoteChat,
            ReplyPreview = replyPreview,
            Mentions = mentions,
            SendAtUnix = sendAt.ToUnixTimeSeconds(),
        });
        _settings.Save();
        SyncScheduledTimerInterval();
        UpdateScheduledBanner();
        Toast(Strings.F($"Scheduled for {sendAt:g}"), ToastKind.Success);
    }

    /// <summary>Lists queued scheduled messages (for one chat or all chats) with Send now and Delete controls.</summary>
    private async Task ShowScheduledMessagesDialogAsync(string? filterChatId)
    {
        var listPanel = new StackPanel { Spacing = 8, Width = 420 };
        ContentDialog? dialog = null;

        void Populate()
        {
            listPanel.Children.Clear();
            List<ScheduledMessage> items = _settings.ScheduledMessages
                .Where(m => filterChatId is null || m.ChatId == filterChatId)
                .OrderBy(m => m.SendAtUnix)
                .ToList();
            if (items.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = Strings.T("No scheduled messages."),
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                    Margin = new Thickness(0, 12, 0, 12),
                });
                return;
            }
            foreach (ScheduledMessage item in items)
            {
                DateTimeOffset when = DateTimeOffset.FromUnixTimeSeconds(item.SendAtUnix).ToLocalTime();
                var card = new StackPanel { Spacing = 6 };
                var header = new Grid { ColumnSpacing = 8 };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                string title = filterChatId is null
                    ? (item.ChatName.Length > 0 ? item.ChatName : item.ChatId)
                    : when.ToString("g");
                header.Children.Add(new TextBlock
                {
                    Text = title,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (filterChatId is null)
                {
                    var stamp = new TextBlock
                    {
                        Text = when.ToString("g"),
                        Style = Res<Style>("CaptionTextBlockStyle"),
                        Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(stamp, 1);
                    header.Children.Add(stamp);
                }
                card.Children.Add(header);
                card.Children.Add(new TextBlock
                {
                    Text = item.Text,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                });
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                ScheduledMessage captured = item;
                var sendNow = new Button
                {
                    Content = Strings.T("Send now"),
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 12,
                };
                sendNow.Click += (_, _) =>
                {
                    if (!_engineConnected || _settings.DndMode)
                    {
                        Toast(Strings.T("Connect to WhatsApp first to send."), ToastKind.Info);
                        return;
                    }
                    _settings.ScheduledMessages.Remove(captured);
                    _settings.Save();
                    SyncScheduledTimerInterval();
                    UpdateScheduledBanner();
                    DispatchScheduledMessage(captured);
                    Populate();
                };
                var remove = new Button
                {
                    Content = Strings.T("Delete"),
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 12,
                };
                remove.Click += (_, _) =>
                {
                    _settings.ScheduledMessages.Remove(captured);
                    _settings.Save();
                    SyncScheduledTimerInterval();
                    UpdateScheduledBanner();
                    Populate();
                };
                actions.Children.Add(sendNow);
                actions.Children.Add(remove);
                card.Children.Add(actions);

                listPanel.Children.Add(new Border
                {
                    Padding = new Thickness(12, 10, 12, 10),
                    CornerRadius = new CornerRadius(8),
                    Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    Child = card,
                });
            }
        }

        Populate();
        ChatItem? targetChat = filterChatId is not null
            ? _allChats.FirstOrDefault(c => c.Id == filterChatId) ?? (_open?.Id == filterChatId ? _open : null)
            : _open;

        dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Scheduled messages"),
            Content = new ScrollViewer { Content = listPanel, MaxHeight = 440 },
            PrimaryButtonText = targetChat is not null ? Strings.T("Schedule new…") : "",
            CloseButtonText = Strings.T("Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && targetChat is not null)
        {
            await ShowScheduleMessageDialogAsync(targetChat);
        }
    }
}
