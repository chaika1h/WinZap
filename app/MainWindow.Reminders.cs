using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Per-message reminders ("Remind me"): lets the user schedule a reminder on
/// any message, checks due reminders on a lightweight timer and on wake from
/// sleep, posts a native Windows notification, and jumps straight to that
/// message when clicked.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _reminderTimer;
    private (string ChatId, string MessageId)? _pendingReminderJump;

    private void StartReminders()
    {
        if (_reminderTimer is not null)
        {
            return;
        }
        _reminderTimer = new DispatcherTimer { Interval = ReminderTimerInterval() };
        _reminderTimer.Tick += (_, _) =>
        {
            CheckClockJump();
            CheckDueReminders();
            SyncReminderTimerInterval();
        };
        _reminderTimer.Start();
        CheckDueReminders();
    }

    private TimeSpan ReminderTimerInterval() =>
        _settings.Reminders.Count > 0 ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(60);

    private void SyncReminderTimerInterval()
    {
        if (_reminderTimer is null)
        {
            return;
        }
        TimeSpan desired = ReminderTimerInterval();
        if (_reminderTimer.Interval != desired)
        {
            _reminderTimer.Interval = desired;
        }
    }

    private void StopReminders()
    {
        _reminderTimer?.Stop();
    }

    private void CheckDueReminders()
    {
        if (_quitting || _locked || _settings.Reminders.Count == 0)
        {
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<ReminderItem> due = _settings.Reminders.Where(r => r.DueAtUnix <= now).OrderBy(r => r.DueAtUnix).ToList();
        if (due.Count == 0)
        {
            return;
        }
        foreach (ReminderItem item in due)
        {
            _settings.Reminders.Remove(item);
        }
        _settings.Save();
        SyncReminderTimerInterval();

        foreach (ReminderItem item in due)
        {
            bool redact = !_settings.NotificationPreview || _lockedIds.Contains(item.ChatId);
            string title = redact
                ? "WinZap"
                : (item.ChatName.Length > 0
                    ? Strings.F($"Reminder · {item.ChatName}")
                    : Strings.T("Reminder"));
            string preview = redact
                ? Strings.T("Reminder")
                : (item.Preview.Length > 0 ? item.Preview : Strings.T("Open message"));
            string avatar = redact
                ? ""
                : NotificationPicture(item.ChatId, item.ChatName, item.ChatId.EndsWith("@g.us", StringComparison.Ordinal),
                    _allChats.FirstOrDefault(c => c.Id == item.ChatId)?.AvatarPath ?? "");
            bool shown = Notifier.ShowReminder(item.ChatId, item.MessageId, title, preview, avatar);
            if (!shown && AppWindow.IsVisible)
            {
                string capturedChat = item.ChatId;
                string capturedMsg = item.MessageId;
                Toast($"{title}: {preview}", ToastKind.Info, Strings.T("Open"), () => OpenReminderMessage(capturedChat, capturedMsg));
            }
        }
    }

    private void OpenReminderMessage(string chatId, string messageId)
    {
        ShowFromBackground();
        if (_allChats.Count == 0 || _locked)
        {
            _pendingReminderJump = (chatId, messageId);
            return;
        }
        _pendingReminderJump = null;
        if (_open?.Id != chatId)
        {
            OpenChatById(chatId);
        }
        if (messageId.Length > 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_open?.Id == chatId)
                {
                    JumpToMessage(messageId);
                }
            });
        }
    }

    private void RetryPendingReminderJump()
    {
        if (_pendingReminderJump is { } pending && _allChats.Count > 0 && !_locked)
        {
            _pendingReminderJump = null;
            OpenReminderMessage(pending.ChatId, pending.MessageId);
        }
    }

    private void ClearRemindersOnLogout()
    {
        if (_settings.Reminders.Count > 0)
        {
            _settings.Reminders.Clear();
            _settings.Save();
        }
        _pendingReminderJump = null;
    }

    private async Task ShowReminderPickerAsync(MessageItem message)
    {
        string chatName = _allChats.FirstOrDefault(c => c.Id == message.Chat)?.Name
            ?? (_open?.Id == message.Chat ? _open.Name : "");
        string preview = ReminderSnippet(message);
        ReminderItem? existing = _settings.Reminders.FirstOrDefault(r => r.ChatId == message.Chat && r.MessageId == message.Id);

        DateTimeOffset now = DateTimeOffset.Now;
        DateTimeOffset tomorrowNine = new(now.Date.AddDays(1).AddHours(9), now.Offset);
        DateTimeOffset defaultCustom = now.AddHours(1);

        var body = new StackPanel { Spacing = 10 };
        if (preview.Length > 0)
        {
            body.Children.Add(new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
                Child = new TextBlock
                {
                    Text = preview,
                    MaxLines = 2,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                    Style = Res<Style>("CaptionTextBlockStyle"),
                },
            });
        }

        ContentDialog? dialog = null;
        DateTimeOffset? chosen = null;
        bool removeExisting = false;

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
                chosen = when;
                dialog?.Hide();
            };
            return btn;
        }

        body.Children.Add(QuickButton(Strings.T("In 15 minutes"), now.AddMinutes(15).ToString("t"), now.AddMinutes(15)));
        body.Children.Add(QuickButton(Strings.T("In 1 hour"), now.AddHours(1).ToString("t"), now.AddHours(1)));
        body.Children.Add(QuickButton(Strings.T("In 3 hours"), now.AddHours(3).ToString("t"), now.AddHours(3)));
        body.Children.Add(QuickButton(Strings.T("Tomorrow at 9:00 AM"), $"{tomorrowNine:ddd} {tomorrowNine:t}", tomorrowNine));

        var customHeader = new TextBlock
        {
            Text = Strings.T("Custom date and time"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            Margin = new Thickness(0, 6, 0, 0),
        };
        (FrameworkElement When, Func<DateTime> At) custom = DayAndHour(
            (existing is not null ? DateTimeOffset.FromUnixTimeSeconds(existing.DueAtUnix).ToLocalTime() : defaultCustom).DateTime);
        body.Children.Add(customHeader);
        body.Children.Add(custom.When);

        if (existing is not null)
        {
            DateTimeOffset currentDue = DateTimeOffset.FromUnixTimeSeconds(existing.DueAtUnix).ToLocalTime();
            var existingRow = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
            existingRow.Children.Add(new TextBlock
            {
                Text = Strings.F($"Current reminder: {currentDue:g}"),
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            });
            var removeBtn = new Button
            {
                Content = Strings.T("Remove reminder"),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            removeBtn.Click += (_, _) =>
            {
                removeExisting = true;
                dialog?.Hide();
            };
            existingRow.Children.Add(removeBtn);
            body.Children.Add(existingRow);
        }

        dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Remind me"),
            Content = body,
            PrimaryButtonText = Strings.T("Set reminder"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        ContentDialogResult result = await HeadedDialog.AskAsync(dialog);
        if (removeExisting && existing is not null)
        {
            _settings.Reminders.Remove(existing);
            _settings.Save();
            SyncReminderTimerInterval();
            Toast(Strings.T("Reminder removed."), ToastKind.Info);
            return;
        }
        if (chosen is null && result == ContentDialogResult.Primary)
        {
            DateTime local = custom.At();
            chosen = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            if (chosen <= DateTimeOffset.Now)
            {
                Toast(Strings.T("Choose a time in the future."), ToastKind.Error);
                return;
            }
        }
        if (chosen is not DateTimeOffset dueAt)
        {
            return;
        }
        if (existing is not null)
        {
            _settings.Reminders.Remove(existing);
        }
        _settings.Reminders.Add(new ReminderItem
        {
            Id = Guid.NewGuid().ToString("N"),
            ChatId = message.Chat,
            ChatName = chatName,
            MessageId = message.Id,
            Preview = preview,
            DueAtUnix = dueAt.ToUnixTimeSeconds(),
        });
        _settings.Save();
        SyncReminderTimerInterval();
        Toast(Strings.F($"Reminder set for {dueAt.ToLocalTime():g}"), ToastKind.Success);
    }

    private async Task ShowRemindersDialogAsync()
    {
        var list = new StackPanel { Spacing = 8, MinWidth = 360 };
        ContentDialog? dialog = null;

        void Render()
        {
            list.Children.Clear();
            List<ReminderItem> upcoming = _settings.Reminders.Where(r => !HiddenChat(r.ChatId)).OrderBy(r => r.DueAtUnix).ToList();
            if (upcoming.Count == 0)
            {
                list.Children.Add(new TextBlock
                {
                    Text = Strings.T("No upcoming reminders. Right-click any message and choose Remind me."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                });
                return;
            }
            foreach (ReminderItem item in upcoming)
            {
                DateTimeOffset due = DateTimeOffset.FromUnixTimeSeconds(item.DueAtUnix).ToLocalTime();
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new StackPanel { Spacing = 2 };
                text.Children.Add(new TextBlock
                {
                    Text = item.ChatName.Length > 0 ? $"{item.ChatName} · {due:g}" : $"{due:g}",
                    Style = Res<Style>("BodyStrongTextBlockStyle"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (item.Preview.Length > 0)
                {
                    text.Children.Add(new TextBlock
                    {
                        Text = item.Preview,
                        MaxLines = 1,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Style = Res<Style>("CaptionTextBlockStyle"),
                        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                    });
                }
                row.Children.Add(text);

                var openBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE8A7", FontSize = 13 },
                    Padding = new Thickness(8),
                };
                ToolTipService.SetToolTip(openBtn, Strings.T("Open message"));
                openBtn.Click += (_, _) =>
                {
                    dialog?.Hide();
                    OpenReminderMessage(item.ChatId, item.MessageId);
                };
                Grid.SetColumn(openBtn, 1);
                row.Children.Add(openBtn);

                var delBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE74D", FontSize = 13 },
                    Padding = new Thickness(8),
                };
                ToolTipService.SetToolTip(delBtn, Strings.T("Remove reminder"));
                delBtn.Click += (_, _) =>
                {
                    _settings.Reminders.Remove(item);
                    _settings.Save();
                    Render();
                };
                Grid.SetColumn(delBtn, 2);
                row.Children.Add(delBtn);

                list.Children.Add(new Border
                {
                    Padding = new Thickness(10, 8, 10, 8),
                    CornerRadius = new CornerRadius(6),
                    Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    Child = row,
                });
            }
        }

        Render();
        dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Upcoming reminders"),
            Content = new ScrollViewer { Content = list, MaxHeight = 360 },
            CloseButtonText = Strings.T("Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        await HeadedDialog.AskAsync(dialog);
    }

    private static string ReminderSnippet(MessageItem message)
    {
        string raw = message.Kind == "text"
            ? message.Text
            : message.Caption.Length > 0
                ? message.Caption
                : message.FileName.Length > 0
                    ? message.FileName
                    : message.Summary;
        string cleaned = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return cleaned.Length > 140 ? cleaned[..140] + "…" : cleaned;
    }

    /// <summary>A day and an hour side by side, and what is picked in them.</summary>
    private static (FrameworkElement When, Func<DateTime> At) DayAndHour(DateTime from)
    {
        var day = new DayPick(Strings.T("Day"), from);
        day.Show(from);
        var hour = new HourPick(Strings.T("Time"), (int)from.TimeOfDay.TotalMinutes);
        return (InfoPieces.TwoEnds(8, day.View, hour.View), () => day.Day.AddMinutes(hour.Minutes));
    }
}
