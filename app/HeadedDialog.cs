using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// A dialog with its title and a cross in one line at its top, up to its
/// edges, as the windows that ask for people (<see cref="PeopleWindow"/>).
/// </summary>
internal static class HeadedDialog
{
    /// <summary>What a ContentDialog keeps clear round its content.</summary>
    private const double Padding = 24;
    /// <summary>What is clear at the sides of what is in it.</summary>
    public const double Side = 20;

    /// <param name="body">What is under its title; as wide as the dialog,
    /// less <see cref="Side"/> at each side.</param>
    public static ContentDialog Make(XamlRoot? root, string title, FrameworkElement body, double wide = 420)
    {
        var dialog = new ContentDialog { XamlRoot = root, RequestedTheme = Theme.Current };
        TextBlock words = InfoPieces.Words(title, 20, strong: true);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level1);
        Button cross = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Close"), dialog.Hide, width: 32, height: 32, size: 16, second: true);
        Grid head = InfoPieces.TwoEnds(12, words, cross);
        head.Padding = new Thickness(Side, 14, 12, 0);
        body.Margin = new Thickness(Side, 14, Side, Side);
        dialog.Content = new StackPanel { Width = wide, Margin = new Thickness(-Padding), Children = { head, body } };
        dialog.Resources["ContentDialogMaxWidth"] = wide + 2;
        dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        AutomationProperties.SetName(dialog, title);
        return dialog;
    }

    /// <summary>Shows a dialog, as every one of ours comes and goes: not with
    /// its own ShowAsync.</summary>
    public static async Task<ContentDialogResult> AskAsync(ContentDialog dialog)
    {
        // The window's own veil in place of WinUI's (Veil.cs).
        Veil? veil = Veil.Of(dialog.XamlRoot);
        bool veiled = false;
        void Leave()
        {
            if (veiled)
            {
                veiled = false;
                veil?.Go();
            }
        }
        void Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) => Veil.Bare(dialog.XamlRoot);
        void Going(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            if (!args.Cancel)
            {
                Leave();
            }
        }
        if (veil is not null)
        {
            Veil.Unveil(dialog);
            dialog.Opened += Opened;
            dialog.Closing += Going;
        }
        try
        {
            Windows.Foundation.IAsyncOperation<ContentDialogResult> asked = dialog.ShowAsync();
            if (veil is not null)
            {
                veiled = true;
                veil.Come();
                Veil.Bare(dialog.XamlRoot);
            }
            Motion.DialogComes(dialog);
            return await asked;
        }
        finally
        {
            Leave();
            dialog.Opened -= Opened;
            dialog.Closing -= Going;
        }
    }
}
