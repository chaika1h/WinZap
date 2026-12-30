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

    /// <summary>The line at the top of a window that is about one chat.</summary>
    /// <param name="of">The chat: its face and its name.</param>
    public static Grid Head(string title, (FrameworkElement Face, string Name)? of, Action hide)
    {
        TextBlock words = InfoPieces.Words(title, 20, strong: true);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level1);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (of is { } chat)
        {
            TextBlock name = InfoPieces.Words(chat.Name, 13, second: true);
            name.MaxWidth = 130;
            var whose = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = { chat.Face, name } };
            ToolTipService.SetToolTip(whose, chat.Name);
            right.Children.Add(whose);
        }
        right.Children.Add(InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Close"), hide, width: 32, height: 32, size: 16, second: true));
        Grid head = InfoPieces.TwoEnds(12, words, right);
        head.Height = HeadHigh;
        head.Padding = new Thickness(Side, 0, 12, 0);
        return head;
    }

    /// <summary>How high <see cref="Head"/> is.</summary>
    public const double HeadHigh = 58;

    /// <summary>A main button that can't be pressed yet takes the accent
    /// colour once it can: WinUI draws the first frame of it as if it could
    /// already, which a long list being filled makes last.</summary>
    private static void AccentOnceReady(ContentDialog dialog)
    {
        ContentDialogButton main = dialog.DefaultButton;
        if (main is not (ContentDialogButton.Primary or ContentDialogButton.Secondary))
        {
            return;
        }
        bool Can() => main == ContentDialogButton.Primary ? dialog.IsPrimaryButtonEnabled : dialog.IsSecondaryButtonEnabled;
        if (Can())
        {
            return;
        }
        dialog.DefaultButton = ContentDialogButton.None;
        DependencyProperty enabled = main == ContentDialogButton.Primary
            ? ContentDialog.IsPrimaryButtonEnabledProperty : ContentDialog.IsSecondaryButtonEnabledProperty;
        long watch = 0;
        watch = dialog.RegisterPropertyChangedCallback(enabled, (_, _) =>
        {
            if (Can())
            {
                dialog.UnregisterPropertyChangedCallback(enabled, watch);
                dialog.DefaultButton = main;
            }
        });
    }

    /// <summary>Shows a dialog, as every one of ours comes and goes: not with
    /// its own ShowAsync.</summary>
    public static async Task<ContentDialogResult> AskAsync(ContentDialog dialog)
    {
        var open = new TaskCompletionSource();
        _open = open.Task;
        try
        {
            return await ShowAsync(dialog);
        }
        finally
        {
            open.SetResult();
        }
    }

    private static Task _open = Task.CompletedTask;

    public static bool AnyOpen => !_open.IsCompleted;

    /// <summary>Done when no dialog is open. For what comes from outside (a
    /// link, files to send) and can't know: WinUI shows one at a time and
    /// throws at the second, and what was asked for was lost.</summary>
    public static async Task NoneOpenAsync()
    {
        while (!_open.IsCompleted)
        {
            await _open;
        }
    }

    private static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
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
        void Going(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            if (!args.Cancel)
            {
                Leave();
            }
        }
        dialog.Closing += Going;
        AccentOnceReady(dialog);
        try
        {
            Windows.Foundation.IAsyncOperation<ContentDialogResult> asked = dialog.ShowAsync();
            if (veil is not null)
            {
                veiled = true;
                veil.Come();
            }
            Motion.DialogComes(dialog);
            return await asked;
        }
        finally
        {
            Leave();
            dialog.Closing -= Going;
        }
    }
}
