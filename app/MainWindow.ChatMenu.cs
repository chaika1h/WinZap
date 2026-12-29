using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WinZap;

/// <summary>
/// The open chat's ⋮ menu, as WhatsApp's: Add member, the chat's info,
/// Search, Select messages, Mute (for how long), Add to list, Export chat,
/// Close chat, then Clear chat and Exit group (or Archive).
/// </summary>
public sealed partial class MainWindow
{
    private void ShowChatMenu(ChatItem chat, FrameworkElement anchor)
    {
        // A community's announcements: their own menu.
        if (ShowAnnouncementMenu(chat, anchor))
        {
            return;
        }
        var menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight);
        bool group = chat.Kind == "group";
        // Only admins add members, as on the phone.
        if (group && chat.IsAdmin)
        {
            menu.Items.Add(MenuItem(Strings.T("Add member"), "", () => _ = AddMembersAsync(chat)));
        }
        menu.Items.Add(MenuItem(group ? Strings.T("Group info") : Strings.T("Contact info"), "", () => ShowDetails(chat)));
        menu.Items.Add(MenuItem(Strings.T("Search"), "", ShowFindBar));
        menu.Items.Add(MenuItem(Strings.T("Select messages"), "", () => StartSelect(null)));
        menu.Items.Add(MuteMenu(chat));
        if (chat.Id != _me)
        {
            menu.Items.Add(AutoTranscribeItem(chat));
        }
        menu.Items.Add(ListMenu(chat));
        menu.Items.Add(LockItem(chat));
        menu.Items.Add(ChatThemeItem(chat));
        menu.Items.Add(MenuItem(Strings.T("Scheduled messages"), "\uE823", () => _ = ShowScheduledMessagesDialogAsync(chat.Id)));
        menu.Items.Add(MenuItem(Strings.T("Export chat"), "", () => Engine.ExportChat(chat.Id)));
        menu.Items.Add(MenuItem(Strings.T("Export media…"), "\uE896", () => _ = ExportChatMediaAsync(chat.Id, chat.Name)));
        menu.Items.Add(IconItem(Strings.T("Close chat"), CircleX, () =>
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }));
        menu.Items.Add(new MenuFlyoutSeparator());
        if (chat.Id != _me)
        {
            menu.Items.Add(ReportItem(chat));
        }
        menu.Items.Add(ClearChatItem(chat));
        menu.Items.Add(group ? ExitGroupItem(chat) : ArchiveItem(chat));
        menu.ShowAt(anchor);
    }

    // A ring with a bar or a cross in it, as WhatsApp's Clear chat and
    // Close chat (16 by 16; the ring is the space between two circles).
    private const string Ring = "F0 M8,1 A7,7 0 1 1 7.999,1 Z M8,2.3 A5.7,5.7 0 1 0 8.001,2.3 Z ";
    private const string CircleMinus = Ring + "M4.6,7.35 H11.4 V8.65 H4.6 Z";
    private const string CircleX = Ring +
        "M5.6,4.7 L8,7.1 L10.4,4.7 L11.3,5.6 L8.9,8 L11.3,10.4 L10.4,11.3 L8,8.9 L5.6,11.3 L4.7,10.4 L7.1,8 L4.7,5.6 Z";

    /// <summary>A menu item with an icon drawn from path data.</summary>
    private static MenuFlyoutItem IconItem(string text, string pathData, Action action)
    {
        var icon = new PathIcon
        {
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), pathData),
        };
        var item = new MenuFlyoutItem { Text = text, Icon = icon };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>A chat's right-click menu in the list, as WhatsApp's: archive,
    /// mute, pin, unread, lists; then block (or exit a group), clear, delete.</summary>
    private MenuFlyout ChatListMenu(ChatItem chat)
    {
        var menu = WindowMenu();
        bool group = chat.Kind == "group";
        // Our own chat: nothing to mute, nobody to block.
        bool self = chat.Id.Equals(_me, StringComparison.Ordinal);
        menu.Items.Add(ArchiveItem(chat));
        if (!self)
        {
            menu.Items.Add(MuteMenu(chat));
            menu.Items.Add(AutoTranscribeItem(chat));
        }
        menu.Items.Add(LockItem(chat));
        string pinLabel = chat.LocalPinned
            ? Strings.T("Unpin chat (local)")
            : chat.ServerPinned ? Strings.T("Unpin chat") : Strings.T("Pin chat");
        menu.Items.Add(MenuItem(pinLabel, chat.Pinned ? "\uE77A" : "\uE718",
            () => TogglePinChat(chat)));
        bool unread = chat.IsNew;
        menu.Items.Add(MenuItem(unread ? Strings.T("Mark as read") : Strings.T("Mark as unread"), unread ? "\uE8C3" : "\uE715",
            () => MarkChatRead(chat, unread)));
        // The open chat can be closed from here too.
        if (_open?.Id == chat.Id)
        {
            menu.Items.Add(IconItem(Strings.T("Close chat"), CircleX, () =>
            {
                ChatList.SelectedItem = null;
                CloseChat();
            }));
        }
        menu.Items.Add(ListMenu(chat));
        menu.Items.Add(ChatThemeItem(chat));
        menu.Items.Add(new MenuFlyoutSeparator());
        if (group)
        {
            menu.Items.Add(ExitGroupItem(chat));
        }
        else if (!self)
        {
            menu.Items.Add(MenuItem(chat.Blocked ? Strings.T("Unblock") : Strings.T("Block"), "\uE8F8", () => _ = BlockAsync(chat)));
        }
        menu.Items.Add(ClearChatItem(chat));
        if (!group)
        {
            menu.Items.Add(MenuItem(Strings.T("Delete chat"), "\uE74D", () => _ = DeleteChatAsync(chat)));
        }
        return menu;
    }

    /// <summary>The chat's own theme: its page beside the chat (opened
    /// first, when it isn't).</summary>
    private MenuFlyoutItem ChatThemeItem(ChatItem chat) => MenuItem(Strings.T("Chat theme"), "\uE790", () =>
    {
        if (_open?.Id != chat.Id)
        {
            OpenChatById(chat.Id, chat.Name);
        }
        // After the chat has opened (opening closes what is beside it).
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_open?.Id != chat.Id)
            {
                return;
            }
            ShowDetails(chat);
            ShowChatThemePage(chat.Id);
        });
    });

    private MenuFlyoutItem ArchiveItem(ChatItem chat) =>
        MenuItem(chat.Archived ? Strings.T("Unarchive chat") : Strings.T("Archive chat"), "\uE7B8", () => ArchiveChats(new[] { chat }, !chat.Archived));

    private MenuFlyoutItem ClearChatItem(ChatItem chat) =>
        IconItem(Strings.T("Clear chat"), CircleMinus, () => _ = ClearChatAsync(chat));

    private MenuFlyoutItem ExitGroupItem(ChatItem chat) =>
        MenuItem(Strings.T("Exit group"), "\uF3B1", () => _ = LeaveGroupAsync(chat));

    private async Task BlockAsync(ChatItem chat)
    {
        if (chat.Blocked)
        {
            Engine.Block(chat.Id, false);
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Block {chat.Name}?"),
            Content = Strings.T("They won't be notified."),
            PrimaryButtonText = Strings.T("Block"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.Block(chat.Id, true);
        }
    }

    private async Task DeleteContactAsync(ChatItem chat)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Delete {chat.Name} from your contacts?"),
            Content = Strings.T("They'll be deleted on your phone too. The chat stays."),
            PrimaryButtonText = Strings.T("Delete contact"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.DeleteContact(chat.Id);
        }
    }

    private async Task DeleteChatAsync(ChatItem chat)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Delete the chat with {chat.Name}?"),
            Content = Strings.T("Its messages will be deleted here and on your phone."),
            PrimaryButtonText = Strings.T("Delete chat"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            if (_open?.Id == chat.Id)
            {
                ChatList.SelectedItem = null;
                CloseChat();
            }
            Engine.DeleteChat(chat.Id);
            ForgetFind(chat.Id);
        }
    }

    /// <summary>"Mute notifications" with how long, or "Unmute".</summary>
    private static MenuFlyoutItemBase MuteMenu(ChatItem chat)
    {
        if (chat.Muted)
        {
            return MenuItem(Strings.T("Unmute notifications"), "", () => Engine.MuteChat(chat.Id, false));
        }
        var sub = SubMenu(Strings.T("Mute notifications"), "");
        foreach ((string text, int? hours) in new (string, int?)[] { (Strings.T("8 hours"), 8), (Strings.T("1 week"), 24 * 7), (Strings.T("Always"), null) })
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => Engine.MuteFor(chat.Id, hours);
            sub.Items.Add(item);
        }
        return sub;
    }

    /// <summary>Contacts to add to a group, those in it already among them to
    /// be seen as such.</summary>
    private async Task AddMembersAsync(ChatItem chat)
    {
        if (!_mentionMembers.ContainsKey(chat.Id) && _mentionAsked.Add(chat.Id))
        {
            Engine.MentionMembers(chat.Id);
        }
        HashSet<string> Already() => _mentionMembers.TryGetValue(chat.Id, out List<(string Id, string Name, string Number)>? members)
            // By their number too: they may be listed by an id without one.
            ? members.SelectMany(member => new[] { member.Id, member.Number.TrimStart('+') + "@s.whatsapp.net" }).ToHashSet()
            : [];
        // And us, whom that list leaves out.
        int Count() => _mentionMembers.TryGetValue(chat.Id, out List<(string Id, string Name, string Number)>? members) ? members.Count + 1 : 0;
        List<PersonRow> Rows(string query)
        {
            HashSet<string> already = Already();
            List<PersonRow> rows = PeopleRows(query, person => already.Contains(person.Id)
                ? person with { Off = true, Under = Strings.T("Already a member") }
                : person);
            // A number not in the contacts can be added too.
            if (Phone.Typed(query) && Phone.International(query) is { Length: >= NumberAsk.Shortest } digits
                && digits + "@s.whatsapp.net" is var typed && !rows.Any(row => row.Id == typed))
            {
                rows.Insert(0, already.Contains(typed)
                    ? new PersonRow(typed, Phone.Format(typed), Off: true, Under: Strings.T("Already a member"))
                    : new PersonRow(typed, Phone.Format(typed)));
            }
            return rows;
        }
        PeopleAnswer? answer = await AskPeopleAsync(new PeopleAsk
        {
            Title = Strings.T("Add members"),
            About = ChatRow(chat),
            Told = _ => Count() > 0 ? Strings.F($"{chat.Name} · {Count()} members") : chat.Name,
            Hint = Strings.T("Search name or number"),
            Rows = Rows,
            Act = AddWords,
        }, window => _membersArrived = () =>
        {
            window.Fill();
            window.Check();
        });
        _membersArrived = null;
        if (answer is not null)
        {
            Engine.AddMembers(chat.Id, answer.People.Select(person => person.Id));
        }
    }

    /// <summary>Runs when a group's members came, for Add members.</summary>
    private Action? _membersArrived;

    private async Task ClearChatAsync(ChatItem chat)
    {
        var keep = new CheckBox { Content = Strings.T("Keep starred messages"), IsChecked = true };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Clear this chat?"),
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = Strings.T("Its messages will be deleted here and on your phone."), TextWrapping = TextWrapping.Wrap },
                    keep,
                },
            },
            PrimaryButtonText = Strings.T("Clear chat"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.ClearChat(chat.Id, keep.IsChecked == true);
            MessageItem.ClearVerifiedFileCache();
        }
    }

    private async Task LeaveGroupAsync(ChatItem chat)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Exit \"{chat.Name}\"?"),
            Content = Strings.T("Only group admins will be told that you left."),
            PrimaryButtonText = Strings.T("Exit group"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.LeaveGroup(chat.Id);
        }
    }

    /// <summary>The "export" event: the chat as text, as WhatsApp exports
    /// it ("12.11.2026 12:16 - Name: text"), saved where the user picks.</summary>
    private async void ExportArrived(JsonElement json)
    {
        string name = json.GetProperty("name").GetString() ?? "Chat";
        var text = new StringBuilder();
        foreach (JsonElement element in json.GetProperty("messages").EnumerateArray())
        {
            // Only its text is wanted: no pictures decoded.
            MessageItem message = MessageItem.From(element, true, lazy: true);
            DateTime when = DateTimeOffset.FromUnixTimeSeconds(message.Ts).LocalDateTime;
            string who = message.FromMe ? Strings.T("You") : message.SenderName.Length > 0 ? message.SenderName : name;
            string line = message.IsSystem ? message.Text : $"{who}: {message.Summary}";
            text.Append(when.ToString("g")).Append(" - ").AppendLine(line);
        }
        var picker = new FileSavePicker { SuggestedFileName = Strings.F($"WhatsApp Chat with {name}") };
        picker.FileTypeChoices.Add(Strings.T("Text"), new List<string> { ".txt" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? target = null;
        try
        {
            target = await picker.PickSaveFileAsync();
            if (target is not null)
            {
                await File.WriteAllTextAsync(target.Path, text.ToString(), new UTF8Encoding(true));
            }
        }
        catch (Exception error)
        {
            // The disk is full, or was taken out.
            Ui.DropEmpty(target?.Path ?? "");
            CrashLog.Write("exporting a chat", error);
            Toast(Strings.F($"Couldn't export the chat: {error.Message}"), ToastKind.Error);
        }
    }
}
