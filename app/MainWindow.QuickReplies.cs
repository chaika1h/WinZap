using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The quick replies in Settings: texts kept under a /shortcut, which the
/// message box offers as it is typed.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>What opens under their row: each reply, and a button for a
    /// new one.</summary>
    private FrameworkElement QuickRepliesList(SettingsPage page)
    {
        var list = new StackPanel();
        var rows = new KeptRows(list);
        page.Follow(() => rows.Show(_settings.QuickReplies.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new ListRow(pair.Key, pair.Value, () => QuickReplyRow(page, pair.Key, pair.Value)))));
        Button fresh = SettingsPage.Word(Strings.T("New quick reply"), () => _ = EditQuickReplyAsync(existingKey: null));
        fresh.Margin = new Thickness(16, 6, 16, 12);
        return new StackPanel { Children = { list, fresh } };
    }

    private FrameworkElement QuickReplyRow(SettingsPage page, string key, string text)
    {
        TextBlock shortcut = InfoPieces.Words("/" + key, 13.5);
        shortcut.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
        shortcut.MinWidth = 74;
        shortcut.MaxWidth = 150;
        TextBlock words = InfoPieces.Words(text.ReplaceLineEndings(" "), 13.5, second: true);
        ToolTipService.SetToolTip(words, text);
        Grid row = InfoPieces.Columns(12, (shortcut, false), (words, true),
            (InfoPieces.Tool(FluentIcons.Edit, Strings.T("Edit"), () => _ = EditQuickReplyAsync(key), width: 30, height: 30, size: 16), false),
            (InfoPieces.Tool(FluentIcons.Delete, Strings.T("Delete"), () =>
            {
                _settings.QuickReplies.Remove(key);
                page.Changed();
            }, width: 30, height: 30, size: 16), false));
        row.Margin = new Thickness(6, 0, 6, 0);
        row.Height = 40;
        return row;
    }

    private async Task EditQuickReplyAsync(string? existingKey)
    {
        string initialKey = existingKey ?? "";
        string initialVal = existingKey is not null && _settings.QuickReplies.TryGetValue(existingKey, out string? v) ? v : "";

        var keyBox = new TextBox
        {
            Header = Strings.T("Shortcut (without /)"),
            PlaceholderText = Strings.T("e.g. addr, iban, omw"),
            Text = initialKey,
        };
        var msgBox = new TextBox
        {
            Header = Strings.T("Message"),
            PlaceholderText = Strings.T("Text inserted when you pick this shortcut"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            MaxHeight = 200,
        };
        msgBox.Text = initialVal;
        var errorText = new TextBlock
        {
            Foreground = InfoPieces.Danger,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };
        panel.Children.Add(keyBox);
        panel.Children.Add(msgBox);
        panel.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = existingKey is null ? Strings.T("New quick reply") : Strings.T("Edit quick reply"),
            Content = panel,
            PrimaryButtonText = Strings.T("Save"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string normalized = NormalizeQuickReplyKey(keyBox.Text);
            string message = msgBox.Text.Trim();
            if (normalized.Length == 0)
            {
                errorText.Text = Strings.T("Enter a shortcut using letters, numbers, - or _.");
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (message.Length == 0)
            {
                errorText.Text = Strings.T("Enter a message for this shortcut.");
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (existingKey is not null && !existingKey.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                _settings.QuickReplies.Remove(existingKey);
            }
            // Remove any case-variant duplicate key before saving.
            string? dup = _settings.QuickReplies.Keys.FirstOrDefault(k => k.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (dup is not null && dup != normalized)
            {
                _settings.QuickReplies.Remove(dup);
            }
            _settings.QuickReplies[normalized] = message;
            _settings.Save();
        };

        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            SettingsChanged();
        }
    }

    internal static string NormalizeQuickReplyKey(string raw)
    {
        string trimmed = raw.Trim().TrimStart('/').ToLowerInvariant();
        if (trimmed.Length == 0 || trimmed.Length > 32)
        {
            return "";
        }
        return trimmed.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? trimmed : "";
    }
}
