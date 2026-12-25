using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Settings -> Storage and data: visual breakdown of local database, cached
/// media, and helper caches; one-click SQLite VACUUM, age-based and per-chat
/// media cleanup, and largest downloaded files.
/// </summary>
public sealed partial class MainWindow
{
    private StackPanel? _storageBody;
    private JsonElement? _lastStorageStats;

    private void BuildStorageSection(StackPanel body)
    {
        body.Spacing = 14;
        _storageBody = body;
        if (_lastStorageStats is JsonElement cached)
        {
            RenderStorageStats(body, cached);
        }
        else
        {
            body.Children.Add(new TextBlock
            {
                Text = Strings.T("Calculating storage usage…"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
    }

    private void StorageStatsArrived(JsonElement json)
    {
        _lastStorageStats = json.Clone();
        if (_storageBody is not null && ReferenceEquals(_storageBody, _settingsPageBody)
            && _settingsPage.Visibility == Visibility.Visible)
        {
            RenderStorageStats(_storageBody, _lastStorageStats.Value);
        }
    }

    private void RenderStorageStats(StackPanel body, JsonElement stats)
    {
        body.Children.Clear();

        long dbBytes = stats.TryGetProperty("db_bytes", out JsonElement dbEl) ? dbEl.GetInt64() : 0;
        long mediaBytes = stats.TryGetProperty("media_bytes", out JsonElement mediaEl) ? mediaEl.GetInt64() : 0;
        long otherBytes = stats.TryGetProperty("other_bytes", out JsonElement otherEl) ? otherEl.GetInt64() : 0;
        int totalFiles = stats.TryGetProperty("total_files", out JsonElement filesEl) ? filesEl.GetInt32() : 0;
        long freedBytes = stats.TryGetProperty("freed_bytes", out JsonElement freedEl) ? freedEl.GetInt64() : 0;
        bool vacuumed = stats.TryGetProperty("vacuumed", out JsonElement vacEl) && vacEl.GetBoolean();
        long totalBytes = dbBytes + mediaBytes + otherBytes;

        if (vacuumed || freedBytes > 0)
        {
            string notice = vacuumed
                ? freedBytes > 0
                    ? Strings.F($"Database compacted — freed {Format.Size(freedBytes)}")
                    : Strings.T("Database compacted.")
                : Strings.F($"Cleared cached media — freed {Format.Size(freedBytes)}");
            body.Children.Add(new Border
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = Res<Brush>("AccentFillColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = notice,
                    Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                },
            });
        }

        // Summary card with total size and proportional bar.
        var summary = new StackPanel { Spacing = 10 };
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.Children.Add(new TextBlock
        {
            Text = Format.Size(totalBytes),
            Style = Res<Style>("SubtitleTextBlockStyle"),
        });
        var refreshBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 },
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
        };
        ToolTipService.SetToolTip(refreshBtn, Strings.T("Refresh"));
        refreshBtn.Click += (_, _) => Engine.GetStorageStats();
        Grid.SetColumn(refreshBtn, 1);
        topRow.Children.Add(refreshBtn);
        summary.Children.Add(topRow);

        summary.Children.Add(new TextBlock
        {
            Text = Strings.F($"{totalFiles} downloaded media files"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });

        // Stacked usage bar (Media = green, Database = blue, Cache & speech = amber).
        var barGrid = new Grid { Height = 8, CornerRadius = new CornerRadius(4), Background = Res<Brush>("ControlStrongFillColorDisabledBrush") };
        double denom = Math.Max(totalBytes, 1);
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(mediaBytes > 0 ? Math.Max(mediaBytes / denom, 0.02) : 0, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dbBytes > 0 ? Math.Max(dbBytes / denom, 0.02) : 0, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(otherBytes > 0 ? Math.Max(otherBytes / denom, 0.02) : 0, GridUnitType.Star) });

        var mediaSeg = new Border { Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x25, 0xD3, 0x66)) };
        var dbSeg = new Border { Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x00, 0x78, 0xD4)) };
        var otherSeg = new Border { Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xE6, 0xA2, 0x3C)) };
        Grid.SetColumn(mediaSeg, 0);
        Grid.SetColumn(dbSeg, 1);
        Grid.SetColumn(otherSeg, 2);
        barGrid.Children.Add(mediaSeg);
        barGrid.Children.Add(dbSeg);
        barGrid.Children.Add(otherSeg);
        summary.Children.Add(barGrid);

        var legend = new StackPanel { Spacing = 4 };
        legend.Children.Add(StorageLegendRow(ColorHelper.FromArgb(0xFF, 0x25, 0xD3, 0x66), Strings.T("Downloaded media"), Format.Size(mediaBytes)));
        legend.Children.Add(StorageLegendRow(ColorHelper.FromArgb(0xFF, 0x00, 0x78, 0xD4), Strings.T("Chat database"), Format.Size(dbBytes)));
        legend.Children.Add(StorageLegendRow(ColorHelper.FromArgb(0xFF, 0xE6, 0xA2, 0x3C), Strings.T("Avatars, thumbnails & transcription"), Format.Size(otherBytes)));
        summary.Children.Add(legend);

        body.Children.Add(new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = summary,
        });

        // Quick maintenance actions.
        var actions = new StackPanel { Spacing = 8 };
        var vacuumBtn = new Button { Content = Strings.T("Compact database (VACUUM)"), HorizontalAlignment = HorizontalAlignment.Stretch };
        vacuumBtn.Click += (_, _) =>
        {
            vacuumBtn.IsEnabled = false;
            Engine.VacuumDatabase();
        };
        actions.Children.Add(vacuumBtn);

        var clearOldBtn = new Button
        {
            Content = Strings.T("Clear media older than 30 days"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = mediaBytes > 0,
        };
        clearOldBtn.Click += (_, _) => _ = ConfirmClearMediaAsync(null, Strings.T("Clear media older than 30 days"), 30);
        actions.Children.Add(clearOldBtn);

        var clearAllBtn = new Button
        {
            Content = Strings.T("Clear all cached media"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = mediaBytes > 0,
        };
        clearAllBtn.Click += (_, _) => _ = ConfirmClearMediaAsync(null, Strings.T("Clear all cached media"), null);
        actions.Children.Add(clearAllBtn);

        actions.Children.Add(new TextBlock
        {
            Text = Strings.T("Clearing cached media removes downloaded files from your PC. Messages stay in your chat history and media can be downloaded again."),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(actions);

        // Portable password-protected archive backup (.wzbak).
        var backupCard = new StackPanel { Spacing = 8 };
        backupCard.Children.Add(new TextBlock
        {
            Text = Strings.T("Archive backup"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
        });
        backupCard.Children.Add(new TextBlock
        {
            Text = Strings.T("Save a password-protected copy of your chat archive (.wzbak) so you can restore your message history after a Windows reinstall or on another PC."),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        var backupButtons = new Grid { ColumnSpacing = 8 };
        backupButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        backupButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _backupExportBtn = new Button
        {
            Content = Strings.T("Export backup…"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !_backupBusy,
        };
        _backupExportBtn.Click += (_, _) => _ = ExportArchiveBackupAsync();
        _backupImportBtn = new Button
        {
            Content = Strings.T("Restore backup…"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !_backupBusy,
        };
        _backupImportBtn.Click += (_, _) => _ = ImportArchiveBackupAsync();
        Grid.SetColumn(_backupImportBtn, 1);
        backupButtons.Children.Add(_backupExportBtn);
        backupButtons.Children.Add(_backupImportBtn);
        backupCard.Children.Add(backupButtons);
        body.Children.Add(new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = backupCard,
        });

        // Per-chat breakdown.
        if (stats.TryGetProperty("chats", out JsonElement chatsEl) && chatsEl.GetArrayLength() > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Strings.T("Chats by storage"),
                Style = Res<Style>("BodyStrongTextBlockStyle"),
                Margin = new Thickness(0, 6, 0, 0),
            });
            foreach (JsonElement item in chatsEl.EnumerateArray())
            {
                string chatId = item.GetProperty("chat").GetString() ?? "";
                string name = Strings.Us(item.GetProperty("name").GetString() ?? chatId);
                long bytes = item.GetProperty("bytes").GetInt64();
                int files = item.GetProperty("files").GetInt32();

                var row = new Grid
                {
                    ColumnSpacing = 10,
                    Padding = new Thickness(10, 8, 10, 8),
                    CornerRadius = new CornerRadius(6),
                    Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textCol.Children.Add(new TextBlock
                {
                    Text = name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = FontWeights.SemiBold,
                });
                textCol.Children.Add(new TextBlock
                {
                    Text = Strings.F($"{files} files"),
                    Style = Res<Style>("CaptionTextBlockStyle"),
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                });
                row.Children.Add(textCol);

                var sizeLabel = new TextBlock
                {
                    Text = Format.Size(bytes),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                };
                Grid.SetColumn(sizeLabel, 1);
                row.Children.Add(sizeLabel);

                var clearChatBtn = new Button
                {
                    Content = Strings.T("Clear"),
                    Padding = new Thickness(10, 4, 10, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                clearChatBtn.Click += (_, _) => _ = ConfirmClearMediaAsync(chatId, name, null);
                Grid.SetColumn(clearChatBtn, 2);
                row.Children.Add(clearChatBtn);

                body.Children.Add(row);
            }
        }

        // Largest downloaded files.
        if (stats.TryGetProperty("largest", out JsonElement largestEl) && largestEl.GetArrayLength() > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Strings.T("Largest files"),
                Style = Res<Style>("BodyStrongTextBlockStyle"),
                Margin = new Thickness(0, 6, 0, 0),
            });
            foreach (JsonElement item in largestEl.EnumerateArray())
            {
                string chatId = item.GetProperty("chat").GetString() ?? "";
                string chatName = Strings.Us(item.GetProperty("chat_name").GetString() ?? "");
                string msgId = item.GetProperty("id").GetString() ?? "";
                string fileName = item.GetProperty("name").GetString() ?? "";
                long bytes = item.GetProperty("bytes").GetInt64();

                var row = new Grid
                {
                    ColumnSpacing = 10,
                    Padding = new Thickness(10, 6, 10, 6),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Colors.Transparent),
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textCol = new StackPanel { Spacing = 1 };
                textCol.Children.Add(new TextBlock
                {
                    Text = fileName,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                textCol.Children.Add(new TextBlock
                {
                    Text = chatName,
                    Style = Res<Style>("CaptionTextBlockStyle"),
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                row.Children.Add(textCol);

                var sizeLabel = new TextBlock
                {
                    Text = Format.Size(bytes),
                    VerticalAlignment = VerticalAlignment.Center,
                    Style = Res<Style>("CaptionTextBlockStyle"),
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                };
                Grid.SetColumn(sizeLabel, 1);
                row.Children.Add(sizeLabel);

                Cursors.Clickable(row);
                row.Tapped += (_, _) =>
                {
                    if (chatId.Length > 0)
                    {
                        OpenChatById(chatId, chatName);
                        if (msgId.Length > 0)
                        {
                            JumpToMessage(msgId);
                        }
                    }
                };
                body.Children.Add(row);
            }
        }
    }

    private static Grid StorageLegendRow(Windows.UI.Color color, string label, string size)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var nameText = new TextBlock
        {
            Text = label,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        Grid.SetColumn(nameText, 1);
        row.Children.Add(nameText);

        var sizeText = new TextBlock
        {
            Text = size,
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = FontWeights.SemiBold,
        };
        Grid.SetColumn(sizeText, 2);
        row.Children.Add(sizeText);
        return row;
    }

    private async Task ConfirmClearMediaAsync(string? chatId, string label, uint? olderThanDays)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = chatId is not null ? Strings.F($"Clear cached media in {label}?") : $"{label}?",
            Content = new TextBlock
            {
                Text = Strings.T("Downloaded files will be deleted from your PC. Your chat messages remain intact and media can be downloaded again."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Clear"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Engine.ClearMediaCache(chatId, olderThanDays);
            MessageItem.ClearVerifiedFileCache();
        }
    }
}
