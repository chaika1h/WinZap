using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
        RemindersChanged();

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
            bool shown = Notifier.ShowReminder(item.ChatId, item.MessageId, title, preview, avatar, quiet: item.Shown);
            if (shown && AppLockOn)
            {
                _settings.RemindersShown.Add(item);
            }
            if (!shown && AppWindow.IsVisible)
            {
                string capturedChat = item.ChatId;
                string capturedMsg = item.MessageId;
                Toast($"{title}: {preview}", ToastKind.Info, Strings.T("Open"), () => OpenReminderMessage(capturedChat, capturedMsg));
            }
        }
        if (_settings.RemindersShown.Count > 0)
        {
            _settings.Save();
        }
    }

    /// <summary>WinZap is locked: the reminders on Windows' list say who
    /// wrote and what, and go from it. Those nobody clicked or closed are due
    /// again, so they are back there once it is unlocked.</summary>
    private async Task HideRemindersAsync()
    {
        HashSet<string>? there = await Notifier.TakeRemindersAsync();
        if (_quitting || _settings.RemindersShown.Count == 0)
        {
            return;
        }
        foreach (ReminderItem item in _settings.RemindersShown)
        {
            if ((there is null || there.Contains(Notifier.ReminderTag(item.ChatId, item.MessageId)))
                && !_settings.Reminders.Any(r => r.ChatId == item.ChatId && r.MessageId == item.MessageId))
            {
                item.Shown = true;
                _settings.Reminders.Add(item);
            }
        }
        _settings.RemindersShown.Clear();
        RemindersChanged();
        // Unlocked by now, maybe.
        CheckDueReminders();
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
        if (_settings.Reminders.Count > 0 || _settings.RemindersShown.Count > 0)
        {
            _settings.Reminders.Clear();
            _settings.RemindersShown.Clear();
            _settings.Save();
        }
        _pendingReminderJump = null;
        SyncAgenda();
    }

    private Task ShowReminderPickerAsync(MessageItem message)
    {
        string chat = _allChats.FirstOrDefault(c => c.Id == message.Chat)?.Name ?? (_open?.Id == message.Chat ? _open.Name : "");
        return AskReminderAsync(new ReminderItem
        {
            ChatId = message.Chat,
            ChatName = chat,
            MessageId = message.Id,
            Sender = message.FromMe ? Strings.T("You") : message.SenderTitle.Length > 0 ? message.SenderTitle : chat,
            Preview = ReminderSnippet(message),
        });
    }

    /// <summary>When to be reminded of a message; or, reminded of it already,
    /// when else, or not at all.</summary>
    private async Task AskReminderAsync(ReminderItem about)
    {
        ReminderItem? existing = _settings.Reminders.FirstOrDefault(r => r.ChatId == about.ChatId && r.MessageId == about.MessageId);
        SendDialog? dialog = null;
        WhenPick when = null!;
        DateTimeOffset? taken = null;
        bool drop = false;
        when = new WhenPick(existing is null ? DateTime.Now.AddHours(1) : Format.Local(existing.DueAtUnix), at =>
        {
            taken = at;
            dialog!.Done();
        }, () =>
        {
            if (dialog!.Footed != when.Own)
            {
                dialog.Footed = when.Own;
            }
            dialog.Check();
        });

        TextBlock said = InfoPieces.Words(about.Preview, 13.5);
        said.TextWrapping = TextWrapping.Wrap;
        said.MaxLines = 2;
        var quote = new StackPanel { Spacing = 1 };
        if (about.Sender.Length > 0)
        {
            TextBlock who = InfoPieces.Words(about.Sender, 12.5, strong: true);
            who.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
            quote.Children.Add(who);
        }
        quote.Children.Add(said);
        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new Border { Padding = new Thickness(13, 9, 13, 10), CornerRadius = new CornerRadius(8), Background = Res<Brush>("SubtleFillColorSecondaryBrush"), Child = quote },
            },
        };
        if (existing is not null)
        {
            body.Children.Add(SetAlready(FluentIcons.Bell, WhenNext(existing.DueAtUnix), Strings.T("Remove", "reminder"), () =>
            {
                drop = true;
                dialog!.Done();
            }));
            body.Children.Add(OtherTime());
        }
        body.Children.Add(when.View);

        string name = CallName(about.ChatId, about.ChatName);
        dialog = new SendDialog(Content.XamlRoot, Strings.T("Remind me"), body, (CallAvatar(about.ChatId, name, 20), name),
            () => when.Own && when.Passed ? Strings.T("This time has passed") : "", wide: 420, footed: false, does: Strings.T("Remind me"))
        {
            First = when.First,
        };
        if (!await dialog.AskAsync())
        {
            return;
        }
        if (existing is not null)
        {
            _settings.Reminders.Remove(existing);
        }
        if (drop)
        {
            RemindersChanged();
            Toast(Strings.T("Reminder removed."), ToastKind.Info, Strings.T("Undo"), () =>
            {
                _settings.Reminders.Add(existing!);
                RemindersChanged();
            });
            return;
        }
        DateTime at = taken is DateTimeOffset exact ? exact.LocalDateTime : when.At;
        about.Id = Guid.NewGuid().ToString("N");
        about.DueAtUnix = taken is DateTimeOffset exactUnix ? exactUnix.ToUnixTimeSeconds() : EventMaker.Seconds(when.At);
        _settings.Reminders.Add(about);
        RemindersChanged();
        Toast(Strings.F($"Reminder set for {at:g}"), ToastKind.Success);
    }

    private void RemindersChanged()
    {
        _settings.Save();
        SyncReminderTimerInterval();
        SyncAgenda();
    }

    /// <summary>What is set already, in a window that asks for the time: when
    /// it is, and to have it no more.</summary>
    private static Border SetAlready(string icon, string when, string word, Action drop)
    {
        Brush? accent = Res<Brush>("AccentTextFillColorPrimaryBrush");
        TextBlock name = InfoPieces.Words(word, 13.5);
        name.Foreground = accent;
        Button button = InfoPieces.Quiet(name, 34, null, drop);
        button.Padding = new Thickness(12, 0, 12, 0);
        AutomationProperties.SetName(button, word);
        Grid inside = InfoPieces.Columns(12, (FluentIcons.Make(icon, 19, accent), false), (InfoPieces.Words(when, 14, strong: true), true), (button, false));
        inside.Padding = new Thickness(13, 0, 6, 0);
        return new Border { Height = 46, CornerRadius = new CornerRadius(8), Background = AccentTint.Found, Child = inside };
    }

    private static TextBlock OtherTime()
    {
        TextBlock words = InfoPieces.Words(Strings.T("Another time"), 12.5, second: true, strong: true);
        words.Margin = new Thickness(2, 2, 0, 0);
        return words;
    }

    private Task ShowRemindersDialogAsync() => ShowAgendaAsync(
        Strings.T("Upcoming reminders"), null,
        (FluentIcons.Bell, Strings.T("No upcoming reminders"), Strings.T("Right-click a message and choose Remind me")),
        then => _settings.Reminders.Where(item => !HiddenChat(item.ChatId)).Select(item =>
        {
            string name = CallName(item.ChatId, item.ChatName);
            bool group = item.ChatId.EndsWith("@g.us", StringComparison.Ordinal);
            return new AgendaRow(item.Id, Format.Local(item.DueAtUnix), () => CallAvatar(item.ChatId, name, 40), name,
                group && item.Sender.Length > 0 ? $"{item.Sender}: {item.Preview}" : item.Preview, Answer: false,
                () => then(() =>
                {
                    OpenReminderMessage(item.ChatId, item.MessageId);
                    return Task.FromResult(false);
                }),
                [
                    (FluentIcons.CalendarEdit, Strings.T("Change the time"), () => then(async () =>
                    {
                        await AskReminderAsync(new ReminderItem { ChatId = item.ChatId, ChatName = item.ChatName, MessageId = item.MessageId, Sender = item.Sender, Preview = item.Preview });
                        return true;
                    })),
                    (FluentIcons.Delete, Strings.T("Remove reminder"), () =>
                    {
                        _settings.Reminders.Remove(item);
                        RemindersChanged();
                        _agenda?.Offer(Strings.T("Reminder removed."), () =>
                        {
                            _settings.Reminders.Add(item);
                            RemindersChanged();
                        });
                    }),
                ]);
        }).ToList());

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
}
