using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Settings > Account, as WhatsApp's: Security notifications (its own page,
/// with the switch for the notices a changed security code puts in a
/// chat), Request account info, and How to delete my account.
/// </summary>
public sealed partial class MainWindow
{
    private const string EncryptionHelp = "https://faq.whatsapp.com/820124435853543";
    private const string SecurityCodeHelp = "https://faq.whatsapp.com/1524220618005378";
    private const string AccountInfoHelp = "https://faq.whatsapp.com/227626810186044";
    private const string DeleteAccountHelp = "https://faq.whatsapp.com/2138577903196467";

    private void BuildAccountSection(StackPanel body)
    {
        body.Spacing = 0;
        body.Children.Add(NavRow("", Strings.T("Security notifications"), "",
            () => OpenSettingsPage(Strings.T("Security"), BuildSecuritySection, BackToAccount)));
        body.Children.Add(NavRow("", Strings.T("Request account info"), "",
            () => OpenSettingsPage(Strings.T("Request account info"), BuildAccountInfoSection, BackToAccount)));
        body.Children.Add(NavRow("", Strings.T("How to delete my account"), "",
            () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(DeleteAccountHelp))));
    }

    private void BackToAccount() => OpenSettingsPage(Strings.T("Account"), BuildAccountSection);

    private void BuildSecuritySection(StackPanel body)
    {
        body.Spacing = 0;
        FrameworkElement art = Logo.Picture(FluentIcons.Filled.Lock);
        art.Margin = new Thickness(0, 8, 0, 28);
        body.Children.Add(art);
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Your chats and calls are private"),
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("End-to-end encryption keeps your personal messages and calls between you and the people you choose. ") +
                Strings.T("No one outside of the chat, not even WhatsApp, can read, listen to, or share them. This includes your:"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });
        foreach ((string glyph, string text) in new[]
        {
            ("", Strings.T("Text and voice messages")),
            ("", Strings.T("Audio and video calls")),
            ("", Strings.T("Photos, videos and documents")),
            ("", Strings.T("Location sharing")),
            ("", Strings.T("Statuses")),
        })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Padding = new Thickness(14, 12, 0, 12) };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20 });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(row);
        }
        var learn = new HyperlinkButton
        {
            Content = new TextBlock { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold },
            NavigateUri = new Uri(EncryptionHelp),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 12, 0, 20),
        };
        body.Children.Add(learn);
        body.Children.Add(new Border { Height = 1, Background = Res<Brush>("DividerStrokeColorDefaultBrush"), Margin = new Thickness(0, 0, 0, 16) });

        // The switch, with a lock before it and a link in its words.
        var setting = new Grid { ColumnSpacing = 18, Padding = new Thickness(14, 0, 0, 0) };
        setting.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        setting.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        setting.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        setting.Children.Add(new FontIcon { Glyph = "", FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = Strings.T("Show security notifications on this computer"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Res<Brush>("TextFillColorSecondaryBrush") };
        detail.Inlines.Add(new Run
        {
            Text = Strings.T("Get notified when your security code changes for a contact's phone. If you have multiple devices, ") +
                Strings.T("this setting must be enabled on each device where you want to get notifications. "),
        });
        var link = new Hyperlink { NavigateUri = new Uri(SecurityCodeHelp), UnderlineStyle = UnderlineStyle.None };
        link.Inlines.Add(new Run { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold });
        detail.Inlines.Add(link);
        words.Children.Add(detail);
        Grid.SetColumn(words, 1);
        setting.Children.Add(words);
        var toggle = new ToggleSwitch
        {
            IsOn = _settings.SecurityNotifications,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, Strings.T("Show security notifications on this computer"));
        toggle.Toggled += (_, _) =>
        {
            _settings.SecurityNotifications = toggle.IsOn;
            _settings.Save();
            Engine.SetSecurityNotices(toggle.IsOn);
        };
        Grid.SetColumn(toggle, 2);
        setting.Children.Add(toggle);
        body.Children.Add(setting);
    }

    private void BuildAccountInfoSection(StackPanel body)
    {
        body.Children.Add(new FontIcon { Glyph = "", FontSize = 48, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) });
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Create a report of your WhatsApp account information and settings, which you can access or port to another app. ") +
                Strings.T("This report does not include your messages."),
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(Note(Strings.T("A linked computer can't ask for it: on your phone, open WhatsApp and go to Settings > Account > ") +
            Strings.T("Request account info. The report is usually ready about 3 days later, and you download it there.")));
        body.Children.Add(new HyperlinkButton
        {
            Content = new TextBlock { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold },
            NavigateUri = new Uri(AccountInfoHelp),
            Padding = new Thickness(0),
        });
    }

    /// <summary>A click on "Your security code with X changed".</summary>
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
