using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Settings' Storage and backup page: how much of the disk WinZap takes and
/// what with, what can be done about it (downloaded media deleted, the archive
/// compacted), which chats and files take the most, and the backup.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>What WinZap has on the disk, as the engine last counted it.</summary>
    /// <param name="Freed">How much what was just done gave back.</param>
    private sealed record DiskUse(long Messages, long Media, long Other, int Files, long Freed,
        IReadOnlyList<(string Id, string Name, long Bytes, int Files)> Chats, IReadOnlyList<BigFile> Largest)
    {
        public long All => Messages + Media + Other;
    }

    private sealed record BigFile(string Chat, string ChatName, string Id, string Kind, string Name, long Bytes, long Ts);

    private DiskUse? _disk;
    private bool _compacting;

    /// <summary>The "storage_stats" event.</summary>
    private void StorageStatsArrived(JsonElement json)
    {
        long Bytes(JsonElement of, string key) => of.TryGetProperty(key, out JsonElement number) ? number.GetInt64() : 0;
        IEnumerable<JsonElement> All(string key) => json.TryGetProperty(key, out JsonElement list) ? list.EnumerateArray() : Enumerable.Empty<JsonElement>();
        _disk = new DiskUse(Bytes(json, "db_bytes"), Bytes(json, "media_bytes"), Bytes(json, "other_bytes"), (int)Bytes(json, "total_files"), Bytes(json, "freed_bytes"),
            All("chats").Select(chat => (Text(chat, "chat"), Strings.Us(Text(chat, "name")), Bytes(chat, "bytes"), (int)Bytes(chat, "files"))).ToList(),
            All("largest").Select(file => new BigFile(Text(file, "chat"), Strings.Us(Text(file, "chat_name")), Text(file, "id"), Text(file, "kind"), Text(file, "name"),
                Bytes(file, "bytes"), Bytes(file, "ts"))).ToList());
        _compacting = false;
        SettingsChanged();
    }

    // --- the page ------------------------------------------------------------------------

    private void BuildStoragePage(SettingsPage page)
    {
        Engine.GetStorageStats(_lockedOpen);
        page.Body.Children.Add(DiskCard(page));

        Button old = SettingsPage.Word(Strings.T("Older than 30 days"), () => _ = ConfirmClearMediaAsync(Strings.T("Delete media older than 30 days?"), null, 30));
        Button all = SettingsPage.Word(Strings.T("All"), () => _ = ConfirmClearMediaAsync(Strings.T("Delete all downloaded media?"), null, null));
        Button compact = SettingsPage.Word(Strings.T("Compact"), () =>
        {
            _compacting = true;
            page.Ask();
            Engine.VacuumDatabase(_lockedOpen);
        });
        page.Follow(() =>
        {
            old.IsEnabled = all.IsEnabled = _disk?.Media > 0;
            compact.IsEnabled = !_compacting;
            compact.Content = _compacting ? Strings.T("Compacting…") : Strings.T("Compact");
        });
        page.Card("room", page.Act("clear", old, all), page.Act("compact", compact));

        // Chats and files: a few of them, the rest when asked for.
        LongCard(page, "bychat", 4, () =>
            {
                var chats = _disk?.Chats.Where(chat => !HiddenChat(chat.Id)).ToList() ?? [];
                return chats.Select(chat => new ListRow(
                    "chat " + chat.Id, $"{chat.Name}\n{chat.Bytes}\n{chat.Files}\n{chats[0].Bytes}\n{PictureStamp(chat.Id)}", () => ChatUse(chat, chats[0].Bytes)));
            },
            rest => Strings.F($"{rest} more chats"));
        LongCard(page, "largest", 5, () => _disk is null ? Enumerable.Empty<ListRow>() : _disk.Largest.Where(file => !HiddenChat(file.Chat)).Select(file => new ListRow(
            $"file {file.Chat} {file.Id}", $"{file.Bytes}", () => FileUse(file))),
            rest => Strings.F($"{rest} more files"));

        Button keep = SettingsPage.Word(Strings.T("Back up…"), () => _ = ExportArchiveBackupAsync());
        Button restore = SettingsPage.Word(Strings.T("Choose a file…"), () => _ = ImportArchiveBackupAsync());
        page.Follow(() => keep.IsEnabled = restore.IsEnabled = !_backupBusy);
        page.Card("backup", [page.Act("backup", keep), .. AutoBackupRows(page), page.Act("restore", restore)]);
    }

    /// <summary>A card of rows that may be many; not there with none.</summary>
    private static void LongCard(SettingsPage page, string id, int few, Func<IEnumerable<ListRow>> all, Func<int, string> more)
    {
        var list = new StackPanel();
        var rows = new KeptRows(list);
        bool whole = false;
        Border card = page.Card(id, list);
        page.Follow(() =>
        {
            List<ListRow> every = all().ToList();
            List<ListRow> shown = whole || every.Count <= few + 1 ? every : every.Take(few).ToList();
            int rest = every.Count - shown.Count;
            if (rest > 0)
            {
                shown.Add(new ListRow("more", $"{rest}", () => SettingsPage.More(more(rest), () =>
                {
                    whole = true;
                    page.Ask();
                })));
            }
            rows.Show(shown);
            card.Visibility = every.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    /// <summary>All of it, and what it is made of.</summary>
    private Border DiskCard(SettingsPage page)
    {
        TextBlock all = InfoPieces.Words("", 28, strong: true), files = InfoPieces.Words("", 13, second: true);
        files.VerticalAlignment = VerticalAlignment.Bottom;
        files.Margin = new Thickness(0, 0, 0, 5);
        var bar = new Grid { Height = 12, ColumnSpacing = 2, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 12, 0, 12), Background = Res<Brush>("SubtleFillColorSecondaryBrush") };
        var legend = new FlowRow();
        (string Name, Brush? Ink, Func<DiskUse, long> Bytes)[] parts =
        [
            (Strings.T("Photos, videos and files"), Res<Brush>("AccentFillColorDefaultBrush"), disk => disk.Media),
            (Strings.T("Messages"), MessagesInk, disk => disk.Messages),
            (Strings.T("Other"), Res<Brush>("ControlStrongFillColorDefaultBrush"), disk => disk.Other),
        ];
        foreach ((string name, Brush? ink, Func<DiskUse, long> bytes) in parts)
        {
            var column = new ColumnDefinition { Width = new GridLength(0) };
            bar.ColumnDefinitions.Add(column);
            var part = new Border { Background = ink };
            Grid.SetColumn(part, bar.Children.Count);
            bar.Children.Add(part);
            TextBlock size = InfoPieces.Words("", 13, second: true);
            StackPanel said = SettingsPage.Side(8, new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = ink }, InfoPieces.Words(name, 13), size);
            said.Margin = new Thickness(0, 0, 14, 0);
            legend.Children.Add(said);
            page.Follow(() =>
            {
                long mine = _disk is null ? 0 : bytes(_disk);
                // What there is little of is seen all the same.
                column.Width = mine > 0 ? new GridLength(Math.Max((double)mine / _disk!.All, 0.02), GridUnitType.Star) : new GridLength(0);
                size.Text = _disk is null ? "" : Format.Size(mine);
            });
        }
        page.Follow(() =>
        {
            all.Text = _disk is null ? "…" : Format.Size(_disk.All);
            files.Text = _disk is null ? Strings.T("Counting…")
                : _disk.Freed > 0 ? Strings.F($"{Format.Size(_disk.Freed)} freed")
                : _disk.Files > 0 ? Strings.F($"with {_disk.Files:N0} downloaded files") : "";
        });
        return InfoPieces.Card(new Thickness(16, 14, 16, 14), SettingsPage.Side(10, all, files), bar, legend);
    }

    private static readonly SolidColorBrush MessagesInk = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0x3F, 0x6F, 0xA8), Windows.UI.Color.FromArgb(0xFF, 0x8F, 0xB8, 0xE8));

    private FrameworkElement ChatUse((string Id, string Name, long Bytes, int Files) chat, long most)
    {
        const double wide = 120;
        var bar = new Grid
        {
            Width = wide,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Children =
            {
                new Border
                {
                    Width = Math.Max(4, wide * chat.Bytes / Math.Max(1, most)),
                    CornerRadius = new CornerRadius(3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = Res<Brush>("AccentFillColorDefaultBrush"),
                },
            },
        };
        return new SettingRow(chat.Name, chat.Files == 1 ? Strings.T("1 file") : Strings.F($"{chat.Files:N0} files"),
            SettingsPage.Side(16, bar, SizeWords(chat.Bytes),
                SettingsPage.Word(Strings.T("Delete"), () => _ = ConfirmClearMediaAsync(Strings.F($"Delete the media downloaded in {chat.Name}?"), chat.Id, null))),
            CallAvatar(chat.Id, chat.Name, 34)).View;
    }

    private FrameworkElement FileUse(BigFile file)
    {
        (string icon, string name) = file.Kind switch
        {
            "image" => (FluentIcons.Photo, Strings.T("Photo")),
            "video" => (FluentIcons.Clip, Strings.T("Video")),
            "ptv" => (FluentIcons.Clip, Strings.T("Video message")),
            "audio" => (FluentIcons.Speaker, file.Name is "" or "Voice message" ? Strings.T("Voice message") : file.Name),
            _ => (FluentIcons.Document, file.Name.Length > 0 ? file.Name : Strings.T("Document")),
        };
        return new SettingRow(name, $"{file.ChatName}, {CallDay(file.Ts)}",
            SettingsPage.Side(8, SizeWords(file.Bytes),
                SettingsPage.Word(Strings.T("Show"), () =>
                {
                    OpenChatById(file.Chat, file.ChatName);
                    JumpToMessage(file.Id);
                }),
                SettingsPage.Word(Strings.T("Delete"), () => _ = ConfirmClearMediaAsync(Strings.F($"Delete {name}?"), file.Chat, null, file.Id))),
            FluentIcons.Make(icon, 20, Res<Brush>("TextFillColorSecondaryBrush"))).View;
    }

    private static TextBlock SizeWords(long bytes)
    {
        TextBlock size = InfoPieces.Words(Format.Size(bytes), 13, second: true);
        size.MinWidth = 60;
        size.TextAlignment = TextAlignment.Right;
        return size;
    }

    /// <param name="chat">Of one chat only, and in it of one message
    /// (<paramref name="id"/>).</param>
    private async Task ConfirmClearMediaAsync(string title, string? chat, uint? olderThanDays, string? id = null)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = title,
            Content = new TextBlock
            {
                Text = Strings.T("Messages stay as they are. What is still on WhatsApp's servers can be downloaded again."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Delete"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.ClearMediaCache(chat, olderThanDays, id, _lockedOpen);
            MessageItem.ClearVerifiedFileCache();
        }
    }
}
