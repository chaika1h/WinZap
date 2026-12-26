using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// What a chat says of its encryption: that it is there, and that somebody's
/// security code changed.
/// </summary>
public sealed partial class MainWindow
{
    private const string SecurityCodeHelp = "https://faq.whatsapp.com/1524220618005378";

    /// <summary>WhatsApp's Learn more on the note at the start of a chat:
    /// what end-to-end encryption keeps private.</summary>
    private async void ShowEncryptionInfo()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.Inlines.Add(new Run
        {
            Text = Strings.T("End-to-end encryption keeps your personal messages and calls between you and the people you choose. No one outside of the chat, not even WhatsApp, can read, listen to, or share them. This includes your text and voice messages, audio and video calls, photos, videos and documents, location sharing and status updates. "),
        });
        var link = new Hyperlink { NavigateUri = new Uri("https://www.whatsapp.com/security"), UnderlineStyle = UnderlineStyle.None };
        link.Inlines.Add(new Run { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(link);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Your chats and calls are private"),
            Content = text,
            CloseButtonText = Strings.T("OK"),
            DefaultButton = ContentDialogButton.Close,
        };
        await dialog.ShowAsync();
    }

    /// <summary>A click on "Your security code with X changed".</summary>
    private async void ShowSecurityNotice(MessageItem notice)
    {
        string name = _allChats.FirstOrDefault(chat => chat.Id == notice.Chat)?.Name ?? Strings.T("this contact");
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.Inlines.Add(new Run
        {
            Text = Strings.F($"Messages and calls in this chat are still end-to-end encrypted. Your security code with {name} changed, ") +
                Strings.T("most likely because they reinstalled WhatsApp, changed phones, or added or removed a linked device.\n\n") +
                Strings.F($"You can check the new code on your phone, in {name}'s contact info > Encryption. "),
        });
        var link = new Hyperlink { NavigateUri = new Uri(SecurityCodeHelp), UnderlineStyle = UnderlineStyle.None };
        link.Inlines.Add(new Run { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(link);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Security code changed"),
            Content = text,
            CloseButtonText = Strings.T("OK"),
            DefaultButton = ContentDialogButton.Close,
        };
        await dialog.ShowAsync();
    }
}
