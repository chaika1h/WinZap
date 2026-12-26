using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// Report, as WhatsApp's: a chat (by its newest message from them), a
/// group, or one message, sent to WhatsApp; nobody is told. With it, as
/// WhatsApp offers: block the person and delete the chat, or exit the
/// group and delete it.
/// </summary>
public sealed partial class MainWindow
{
    private const string ReportGlyph = "";

    /// <summary>Reports <paramref name="chat"/>, or <paramref name="message"/> in it.</summary>
    private async Task ReportAsync(ChatItem chat, MessageItem? message = null)
    {
        bool group = chat.IsGroup;
        string title = message is not null
            ? Strings.T("Report this message to WhatsApp?")
            : group ? Strings.T("Report this group to WhatsApp?") : Strings.F($"Report {chat.Name} to WhatsApp?");
        string line = message is not null
            ? group
                ? Strings.T("This message will be sent to WhatsApp. No one in this group will be notified.")
                : Strings.T("This message will be sent to WhatsApp. This contact will not be notified.")
            : group
                ? Strings.T("The newest message from someone else in this group will be sent to WhatsApp. No one in this group will be notified.")
                : Strings.T("The newest message from this contact will be sent to WhatsApp. This contact will not be notified.");
        var also = new CheckBox
        {
            Content = group ? Strings.T("Exit group and delete chat") : Strings.T("Block contact and delete chat"),
            IsChecked = message is null,
        };
        var body = new StackPanel { Spacing = 12, Width = 360 };
        body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        // Our own chat has nobody to block.
        if (group || chat.Id != _me)
        {
            body.Children.Add(also);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = title,
            Content = body,
            PrimaryButtonText = Strings.T("Report"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await HeadedDialog.AskAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }
        Engine.Report(chat.Id, message?.Id);
        if (also.IsChecked != true || !body.Children.Contains(also))
        {
            return;
        }
        if (group)
        {
            Engine.LeaveGroup(chat.Id);
        }
        else
        {
            Engine.Block(chat.Id, true);
        }
        if (_open?.Id == chat.Id)
        {
            ChatList.SelectedItem = null;
            CloseChat();
        }
        Engine.DeleteChat(chat.Id);
        ForgetFind(chat.Id);
    }

    private MenuFlyoutItem ReportItem(ChatItem chat) =>
        MenuItem(chat.IsGroup ? Strings.T("Report group") : Strings.T("Report"), ReportGlyph, () => _ = ReportAsync(chat));
}
