using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Settings -> Chats -> Quick replies: manage saved /shortcut text snippets
/// that expand automatically from the composer's floating suggestion card.
/// </summary>
public sealed partial class MainWindow
{
    private string QuickRepliesSummary() =>
        _settings.QuickReplies.Count == 0
            ? Strings.T("None")
            : Strings.F($"{_settings.QuickReplies.Count} saved");

    private void BuildQuickRepliesPage(StackPanel body)
    {
        body.Children.Clear();
        body.Spacing = 12;

        body.Children.Add(Note(Strings.T("Type / followed by a shortcut in any chat (e.g. /addr or /iban) to insert a saved message.")));

        var addBtn = new Button
        {
            Content = Strings.T("New quick reply"),
            Style = Res<Style>("AccentButtonStyle"),
            Margin = new Thickness(12, 0, 12, 0),
        };
        addBtn.Click += (_, _) => _ = EditQuickReplyAsync(body, existingKey: null);
        body.Children.Add(addBtn);

        if (_settings.QuickReplies.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Strings.T("No quick replies yet."),
                Margin = new Thickness(12, 4, 12, 0),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
            return;
        }

        var list = new StackPanel { Spacing = 8, Padding = new Thickness(12, 0, 12, 0) };
        foreach ((string key, string value) in _settings.QuickReplies.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            string k = key;
            var card = new Grid
            {
                ColumnSpacing = 8,
                Padding = new Thickness(12, 10, 8, 10),
                CornerRadius = new CornerRadius(8),
                Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
            };
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textCol = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(new TextBlock
            {
                Text = "/" + k,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            });
            textCol.Children.Add(new TextBlock
            {
                Text = value,
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
            });
            card.Children.Add(textCol);

            var editBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE70F", FontSize = 14 },
                Padding = new Thickness(8),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(editBtn, Strings.T("Edit"));
            editBtn.Click += (_, _) => _ = EditQuickReplyAsync(body, existingKey: k);
            Grid.SetColumn(editBtn, 1);
            card.Children.Add(editBtn);

            var delBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 },
                Padding = new Thickness(8),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(delBtn, Strings.T("Delete"));
            delBtn.Click += (_, _) =>
            {
                _settings.QuickReplies.Remove(k);
                _settings.Save();
                BuildQuickRepliesPage(body);
            };
            Grid.SetColumn(delBtn, 2);
            card.Children.Add(delBtn);

            list.Children.Add(card);
        }
        body.Children.Add(list);
    }

    private async Task EditQuickReplyAsync(StackPanel body, string? existingKey)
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
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xE8, 0x4A, 0x5F)),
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

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            BuildQuickRepliesPage(body);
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
