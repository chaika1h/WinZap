using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    private Fold? _scheduledBar;
    private TextBlock? _scheduledBarText;
    private Button? _scheduledChip;
    /// <summary>Whose the bar was last told of.</summary>
    private string _scheduledBarChat = "";

    /// <summary>What is planned for the open chat, over the message box: in a
    /// row of its own, under the pill that says who types.</summary>
    private void BuildScheduledBar()
    {
        _scheduledBarText = InfoPieces.Words("", 13);
        FrameworkElement sign = FluentIcons.Make(FluentIcons.SendClock, 17, Res<Brush>("AccentTextFillColorPrimaryBrush"));
        Grid inside = InfoPieces.Columns(10, (sign, false), (_scheduledBarText, true),
            (FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 12, Res<Brush>("TextFillColorSecondaryBrush")), false));
        inside.Padding = new Thickness(12, 0, 12, 0);
        Button chip = _scheduledChip = InfoPieces.Quiet(inside, 32, null, () =>
        {
            if (_open is { } chat)
            {
                _ = ShowScheduledMessagesDialogAsync(chat.Id);
            }
        });
        chip.CornerRadius = new CornerRadius(16);
        chip.VerticalContentAlignment = VerticalAlignment.Stretch;
        var ground = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            // As far in as the message box and that pill.
            Margin = new Thickness(16, 4, 16, 0),
            CornerRadius = new CornerRadius(17),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = chip,
        };
        Theme.Changed += () => ground.Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush");
        _scheduledBar = new Fold(ground);
        InsertConversationRow(_scheduledBar.Room, Grid.GetRow(ComposerArea));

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
        SyncAgenda();
    }

    private void UpdateScheduledBanner()
    {
        ShowWaiting();
        if (_scheduledBar is null || _scheduledBarText is null)
        {
            return;
        }
        string chat = _open?.Id ?? "";
        // With another chat it is there from the start, or isn't.
        bool atOnce = chat != _scheduledBarChat;
        _scheduledBarChat = chat;
        List<ScheduledMessage> planned = _settings.ScheduledMessages.Where(m => m.ChatId == chat).ToList();
        if (chat.Length == 0 || planned.Count == 0)
        {
            _scheduledBar.Close(atOnce);
            return;
        }
        long first = planned.Min(m => m.SendAtUnix);
        string when = WhenNext(first, within: true);
        string told = planned.Count == 1 ? Strings.F($"1 message scheduled, {when}") : Strings.F($"{planned.Count} messages scheduled, the first {when}");
        if (_scheduledBarText.Text != told)
        {
            _scheduledBarText.Text = told;
            AutomationProperties.SetName(_scheduledChip!, told);
            if (!atOnce && _scheduledBar.IsOpen)
            {
                Motion.FadeIn(_scheduledBarText, 0.35);
            }
        }
        _scheduledBar.Open(atOnce);
    }

    private void ScheduledChanged()
    {
        _settings.Save();
        SyncScheduledTimerInterval();
        UpdateScheduledBanner();
    }

    private void CheckDueScheduledMessages()
    {
        if (_quitting || !_engineConnected || _settings.DndMode || _settings.ScheduledMessages.Count == 0)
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
        ScheduledChanged();
        SyncAgenda(due[0].Id);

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
        if (AppWindow is not null && AppWindow.IsVisible && _online && !_locked && !HiddenChat(item.ChatId))
        {
            string target = item.ChatName.Length > 0 ? item.ChatName : item.ChatId;
            Toast(Strings.F($"Sent scheduled message to {target}"), ToastKind.Success);
        }
    }

    private void ScheduledMessages_Click(object sender, RoutedEventArgs e) =>
        _ = ShowScheduledMessagesDialogAsync(null);

    /// <summary>What is in the box, or something else, to be sent to a chat
    /// later.</summary>
    private Task ShowScheduleMessageDialogAsync(ChatItem chat)
    {
        bool here = _open?.Id == chat.Id;
        MessageItem? answers = here ? _replyTo : null;
        return AskScheduleAsync(new ScheduledMessage
        {
            ChatId = chat.Id,
            ChatName = chat.Name,
            Text = here ? Composer.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim() : "",
            ReplyToId = answers?.Id ?? "",
            ReplyQuoteChat = answers is not null && answers.Chat != chat.Id ? answers.Chat : "",
            ReplyPreview = answers is null ? "" : ReminderSnippet(answers),
        }, existing: null);
    }

    /// <param name="existing">One planned already: its words and its time are
    /// changed, or it isn't sent after all.</param>
    private async Task AskScheduleAsync(ScheduledMessage planned, ScheduledMessage? existing)
    {
        // What was typed in the box, with whom "@" names in it.
        bool fromBox = existing is null && planned.Text.Length > 0;
        (string typed, List<(string Label, string Id)> names) = existing is null ? (planned.Text, []) : AsTyped(existing);
        SendDialog? dialog = null;
        WhenPick when = null!;
        DateTimeOffset? taken = null;
        bool drop = false;

        var box = new TextBox { PlaceholderText = Strings.T("Type a message"), Text = typed, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(box, Strings.T("Message"));
        var nothing = new Grid();
        Border field = PanelSearch.Field(box, first: nothing, empties: false);
        nothing.Margin = new Thickness(12, 0, 0, 0);
        field.Height = double.NaN;
        field.MinHeight = 84;
        box.MaxHeight = 160;
        box.FontSize = 14.5;
        box.VerticalAlignment = box.VerticalContentAlignment = VerticalAlignment.Top;
        box.Padding = new Thickness(0, 10, 10, 10);
        bool Said() => box.Text.Trim().Length > 0;

        when = new WhenPick(existing is null ? DateTime.Now.AddHours(1) : Format.Local(existing.SendAtUnix), at =>
        {
            if (!Said())
            {
                return;
            }
            taken = at;
            dialog!.Done();
        }, () =>
        {
            bool footed = when.Own || existing is not null;
            if (dialog!.Footed != footed)
            {
                dialog.Footed = footed;
            }
            dialog.Check();
        });
        when.Allow(Said(), still: true);
        box.TextChanged += (_, _) =>
        {
            when.Allow(Said());
            dialog?.Check();
        };

        var body = new StackPanel { Spacing = 10 };
        Brush? second = Res<Brush>("TextFillColorSecondaryBrush");
        if (planned.ReplyPreview.Length > 0)
        {
            Grid answer = InfoPieces.Columns(8, (FluentIcons.Make(FluentIcons.Reply, 15, second), false), (InfoPieces.Words(planned.ReplyPreview, 13, second: true), true));
            answer.Padding = new Thickness(2, 0, 2, 0);
            AutomationProperties.SetName(answer, Strings.F($"Replying to: {planned.ReplyPreview}"));
            body.Children.Add(answer);
        }
        body.Children.Add(field);
        if (existing is not null)
        {
            body.Children.Add(SetAlready(FluentIcons.SendClock, WhenNext(existing.SendAtUnix), Strings.T("Delete"), () =>
            {
                drop = true;
                dialog!.Done();
            }));
            body.Children.Add(OtherTime());
        }
        body.Children.Add(when.View);
        TextBlock hint = InfoPieces.Words(Strings.T("WinZap has to be open and connected then."), 12.5, second: true);
        hint.TextWrapping = TextWrapping.Wrap;
        Grid limit = InfoPieces.Columns(8, (FluentIcons.Make(FluentIcons.Info, 16, second), false), (hint, true));
        limit.Padding = new Thickness(2, 0, 2, 0);
        body.Children.Add(limit);

        string name = CallName(planned.ChatId, planned.ChatName);
        dialog = new SendDialog(Content.XamlRoot, Strings.T("Schedule message"), body, (CallAvatar(planned.ChatId, name, 20), name),
            () => !Said() ? Strings.T("Type a message first.") : when.Own && when.Passed ? Strings.T("This time has passed") : "",
            wide: 420, footed: existing is not null, does: existing is null ? Strings.T("Schedule") : Strings.T("Save"))
        {
            First = box,
        };
        box.SelectionStart = box.Text.Length;
        if (!await dialog.AskAsync())
        {
            return;
        }
        if (existing is not null && !_settings.ScheduledMessages.Contains(existing))
        {
            Toast(Strings.T("It has been sent already."), ToastKind.Info);
            return;
        }
        if (drop)
        {
            DropScheduled(existing!);
            Toast(Strings.T("Scheduled message deleted."), ToastKind.Info, Strings.T("Undo"), () => PutScheduledBack(existing!));
            return;
        }

        string text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        List<string> mentions = [];
        if (existing is not null)
        {
            (text, mentions) = ResolveMentions(text, _allChats.FirstOrDefault(c => c.Id == planned.ChatId), names);
            // Who everybody is may not be known here now, as it was then.
            if (EveryoneTag().IsMatch(text))
            {
                mentions = mentions.Union(existing.Mentions).ToList();
            }
        }
        else if (fromBox && _open?.Id == planned.ChatId)
        {
            (text, mentions) = WithMentions(text);
            Composer.Text = "";
            DropDraft(_open.Id);
            CancelReply();
        }

        ScheduledMessage kept = existing ?? planned;
        kept.Text = text;
        kept.Mentions = mentions;
        if (existing is null)
        {
            planned.Id = Guid.NewGuid().ToString("N");
            _settings.ScheduledMessages.Add(planned);
        }
        if (taken is not null || when.Own || existing is null)
        {
            DateTime at = taken is DateTimeOffset exact ? exact.LocalDateTime : when.At;
            kept.SendAtUnix = taken is DateTimeOffset exactUnix ? exactUnix.ToUnixTimeSeconds() : EventMaker.Seconds(when.At);
            Toast(Strings.F($"Scheduled for {at:g}"), ToastKind.Success);
        }
        ScheduledChanged();
    }

    /// <summary>A planned message as it was typed: who it mentions by name,
    /// in the place of their numbers.</summary>
    private (string Text, List<(string Label, string Id)> Names) AsTyped(ScheduledMessage item)
    {
        string text = item.Text;
        var names = new List<(string, string)>();
        _mentionMembers.TryGetValue(item.ChatId, out List<(string Id, string Name, string Number)>? members);
        foreach (string id in item.Mentions)
        {
            string number = "@" + id.Split('@')[0];
            // "@all" mentions everybody, and stays as it is.
            if (!text.Contains(number, StringComparison.Ordinal))
            {
                continue;
            }
            string known = members?.Find(member => member.Id == id).Name ?? "";
            string name = known.Length > 0 ? known : CallName(id, "");
            text = text.Replace(number, "@" + name, StringComparison.Ordinal);
            names.Add((name, id));
        }
        return (text, names);
    }

    private void DropScheduled(ScheduledMessage item, bool sent = false)
    {
        _settings.ScheduledMessages.Remove(item);
        ScheduledChanged();
        SyncAgenda(sent ? item.Id : "");
    }

    private void PutScheduledBack(ScheduledMessage item)
    {
        _settings.ScheduledMessages.Add(item);
        ScheduledChanged();
        SyncAgenda();
    }

    /// <summary>What is planned, for one chat or for all.</summary>
    private Task ShowScheduledMessagesDialogAsync(string? only)
    {
        ScheduledMessage? of = only is null ? null : _settings.ScheduledMessages.Find(m => m.ChatId == only);
        ChatItem? target = only is null ? _open : _allChats.FirstOrDefault(c => c.Id == only) ?? (_open?.Id == only ? _open : null);
        string whose = only is null ? "" : CallName(only, target?.Name ?? of?.ChatName ?? "");
        (string, Func<Task<bool>>)? fresh = target is null ? null : (Strings.T("Schedule new…"), async () =>
        {
            await ShowScheduleMessageDialogAsync(target);
            return false;
        });
        return ShowAgendaAsync(
            Strings.T("Scheduled messages"), only is null ? null : (() => CallAvatar(only, whose, 20), whose),
            (FluentIcons.SendClock, Strings.T("No scheduled messages"), Strings.T("Write a message, then right-click Send")),
            then => _settings.ScheduledMessages.Where(item => only is null ? !HiddenChat(item.ChatId) : item.ChatId == only).Select(item =>
            {
                string name = CallName(item.ChatId, item.ChatName);
                return new AgendaRow(item.Id, Format.Local(item.SendAtUnix), only is null ? () => CallAvatar(item.ChatId, name, 40) : null,
                    only is null ? name : "", only is null ? Format.OneLine(AsTyped(item).Text) : AsTyped(item).Text, Answer: item.ReplyToId.Length > 0,
                    () => then(async () =>
                    {
                        await AskScheduleAsync(item, item);
                        return true;
                    }),
                    [
                        (FluentIcons.Send, Strings.T("Send now"), () =>
                        {
                            if (!_engineConnected || _settings.DndMode)
                            {
                                _agenda?.Say(Strings.T("Connect to WhatsApp first to send."));
                                return;
                            }
                            DropScheduled(item, sent: true);
                            DispatchScheduledMessage(item);
                        }),
                        (FluentIcons.Delete, Strings.T("Delete"), () =>
                        {
                            DropScheduled(item);
                            _agenda?.Offer(Strings.T("Scheduled message deleted."), () => PutScheduledBack(item));
                        }),
                    ]);
            }).ToList(), fresh);
    }
}
