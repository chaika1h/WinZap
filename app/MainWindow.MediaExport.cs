using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace WinZap;

/// <summary>
/// Bulk media export per chat: pages all media rows (photos, videos, documents,
/// voice/audio) for a chat, downloads missing items with bounded concurrency,
/// and copies everything cleanly into a user-chosen folder with progress.
/// </summary>
public sealed partial class MainWindow
{
    private sealed record ExportMediaRow(string Chat, string Id, string Kind, long Ts, string MediaPath, string FileName);

    private string? _bulkExportChat;
    private TaskCompletionSource<JsonElement>? _bulkExportPageTcs;
    private readonly Dictionary<(string Chat, string Id), TaskCompletionSource<string?>> _bulkExportDownloads = new();
    private bool _bulkExportRunning;

    /// <summary>Intercepts "chat_media" events for tab == "export" so bulk export never disturbs the Media pane.</summary>
    private bool BulkExportChatMediaArrived(JsonElement json)
    {
        if (json.GetProperty("tab").GetString() != "export")
        {
            return false;
        }
        if (_bulkExportPageTcs is TaskCompletionSource<JsonElement> tcs
            && json.GetProperty("chat").GetString() == _bulkExportChat)
        {
            _bulkExportPageTcs = null;
            tcs.TrySetResult(json.Clone());
        }
        return true;
    }

    private void BulkExportMediaArrived(string chat, string id, string path)
    {
        if (_bulkExportDownloads.Remove((chat, id), out TaskCompletionSource<string?>? tcs))
        {
            tcs.TrySetResult(path.Length > 0 ? path : null);
        }
    }

    private void BulkExportMediaFailed(string chat, string id)
    {
        if (_bulkExportDownloads.Remove((chat, id), out TaskCompletionSource<string?>? tcs))
        {
            tcs.TrySetResult(null);
        }
    }

    private async Task ExportChatMediaAsync(string chatId, string chatName)
    {
        if (_bulkExportRunning)
        {
            Toast(Strings.T("A media export is already running."), ToastKind.Info);
            return;
        }

        // Step 1: Let the user choose media categories and whether to download uncached items.
        var photosCheck = new CheckBox { Content = Strings.T("Photos"), IsChecked = true };
        var videosCheck = new CheckBox { Content = Strings.T("Videos"), IsChecked = true };
        var docsCheck = new CheckBox { Content = Strings.T("Documents"), IsChecked = true };
        var audioCheck = new CheckBox { Content = Strings.T("Voice & audio"), IsChecked = true };
        var downloadMissingCheck = new CheckBox
        {
            Content = Strings.T("Download missing media automatically"),
            IsChecked = _engineConnected && !_settings.DndMode,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var subfoldersCheck = new CheckBox
        {
            Content = Strings.T("Organize into subfolders (Photos, Videos, Documents, Audio)"),
            IsChecked = true,
        };

        var pickContent = new StackPanel
        {
            Spacing = 6,
            Width = 380,
            Children =
            {
                photosCheck,
                videosCheck,
                docsCheck,
                audioCheck,
                downloadMissingCheck,
                subfoldersCheck,
            },
        };
        var optionsDialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Export media"),
            Content = pickContent,
            PrimaryButtonText = Strings.T("Choose folder…"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        void SyncPrimary() => optionsDialog.IsPrimaryButtonEnabled =
            photosCheck.IsChecked == true || videosCheck.IsChecked == true
            || docsCheck.IsChecked == true || audioCheck.IsChecked == true;
        photosCheck.Checked += (_, _) => SyncPrimary();
        photosCheck.Unchecked += (_, _) => SyncPrimary();
        videosCheck.Checked += (_, _) => SyncPrimary();
        videosCheck.Unchecked += (_, _) => SyncPrimary();
        docsCheck.Checked += (_, _) => SyncPrimary();
        docsCheck.Unchecked += (_, _) => SyncPrimary();
        audioCheck.Checked += (_, _) => SyncPrimary();
        audioCheck.Unchecked += (_, _) => SyncPrimary();

        if (await HeadedDialog.AskAsync(optionsDialog) != ContentDialogResult.Primary)
        {
            return;
        }

        // Step 2: Pick destination folder.
        var folderPicker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
        };
        folderPicker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFolder? folder = await folderPicker.PickSingleFolderAsync();
        if (folder is null)
        {
            return;
        }

        bool wantPhotos = photosCheck.IsChecked == true;
        bool wantVideos = videosCheck.IsChecked == true;
        bool wantDocs = docsCheck.IsChecked == true;
        bool wantAudio = audioCheck.IsChecked == true;
        bool autoDownload = downloadMissingCheck.IsChecked == true;
        bool useSubfolders = subfoldersCheck.IsChecked == true;

        _bulkExportRunning = true;
        _bulkExportChat = chatId;
        using var cts = new CancellationTokenSource();

        var statusText = new TextBlock
        {
            Text = Strings.T("Collecting chat media…"),
            TextWrapping = TextWrapping.Wrap,
        };
        var detailText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        var progressBar = new ProgressBar { IsIndeterminate = true, Minimum = 0, Maximum = 100 };
        var progressDialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Exporting media · {chatName}"),
            Content = new StackPanel
            {
                Spacing = 10,
                Width = 380,
                Children = { statusText, progressBar, detailText },
            },
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        progressDialog.CloseButtonClick += (_, _) => cts.Cancel();

        Task<ContentDialogResult> dialogTask = HeadedDialog.AskAsync(progressDialog);
        int exported = 0;
        int skipped = 0;
        string destRoot = folder.Path;

        try
        {
            // Step 3: Collect all media rows from SQLite via paged GetChatMedia("export").
            List<ExportMediaRow> rows = await CollectExportRowsAsync(
                chatId, wantPhotos, wantVideos, wantDocs, wantAudio, cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }
            if (rows.Count == 0)
            {
                progressDialog.Hide();
                Toast(Strings.T("No matching media found in this chat."), ToastKind.Info);
                return;
            }

            progressBar.IsIndeterminate = false;
            progressBar.Maximum = rows.Count;
            progressBar.Value = 0;

            int processed = 0;
            int activeDownloads = 0;
            using var downloadGate = new SemaphoreSlim(4, 4);

            void UpdateProgress()
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    progressBar.Value = processed;
                    statusText.Text = Strings.F($"Exported {exported} of {rows.Count}");
                    detailText.Text = activeDownloads > 0
                        ? Strings.F($"Downloading {activeDownloads}… ({skipped} skipped)")
                        : skipped > 0
                            ? Strings.F($"{skipped} unavailable or skipped")
                            : "";
                });
            }

            UpdateProgress();

            var tasks = new List<Task>(rows.Count);
            try
            {
                foreach (ExportMediaRow row in rows)
                {
                    if (cts.IsCancellationRequested)
                    {
                        break;
                    }
                    if (row.MediaPath.Length > 0 && File.Exists(row.MediaPath))
                    {
                        if (CopyExportFile(row, row.MediaPath, destRoot, useSubfolders))
                        {
                            Interlocked.Increment(ref exported);
                        }
                        else
                        {
                            Interlocked.Increment(ref skipped);
                        }
                        Interlocked.Increment(ref processed);
                        UpdateProgress();
                        continue;
                    }

                    if (!autoDownload)
                    {
                        Interlocked.Increment(ref skipped);
                        Interlocked.Increment(ref processed);
                        UpdateProgress();
                        continue;
                    }

                    await downloadGate.WaitAsync(cts.Token);
                    tasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            Interlocked.Increment(ref activeDownloads);
                            UpdateProgress();
                            string? downloaded = await DownloadForBulkExportAsync(row.Chat, row.Id, cts.Token);
                            if (downloaded is not null && File.Exists(downloaded)
                                && CopyExportFile(row, downloaded, destRoot, useSubfolders))
                            {
                                Interlocked.Increment(ref exported);
                            }
                            else
                            {
                                Interlocked.Increment(ref skipped);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            // Cancelled by user.
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeDownloads);
                            Interlocked.Increment(ref processed);
                            downloadGate.Release();
                            UpdateProgress();
                        }
                    }));
                }
            }
            finally
            {
                if (tasks.Count > 0)
                {
                    try
                    {
                        await Task.WhenAll(tasks);
                    }
                    catch (OperationCanceledException)
                    {
                        // Cancelled tasks have finished releasing downloadGate.
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly.
        }
        finally
        {
            _bulkExportRunning = false;
            _bulkExportChat = null;
            _bulkExportPageTcs?.TrySetCanceled();
            _bulkExportPageTcs = null;
            foreach (TaskCompletionSource<string?> pending in _bulkExportDownloads.Values)
            {
                pending.TrySetResult(null);
            }
            _bulkExportDownloads.Clear();
            progressDialog.Hide();
            await dialogTask;
        }

        if (cts.IsCancellationRequested)
        {
            Toast(exported > 0
                ? Strings.F($"Export canceled after {exported} files.")
                : Strings.T("Media export canceled."), ToastKind.Info);
        }
        else
        {
            string summary = skipped > 0
                ? Strings.F($"Exported {exported} files ({skipped} skipped)")
                : Strings.F($"Exported {exported} files");
            Toast(summary, ToastKind.Success, Strings.T("Open folder"),
                () => _ = Launcher.LaunchFolderPathAsync(destRoot));
        }
    }

    private async Task<List<ExportMediaRow>> CollectExportRowsAsync(
        string chatId, bool wantPhotos, bool wantVideos, bool wantDocs, bool wantAudio, CancellationToken ct)
    {
        var result = new List<ExportMediaRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        (long Ts, string Id)? before = null;

        while (!ct.IsCancellationRequested)
        {
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _bulkExportPageTcs = tcs;
            using CancellationTokenRegistration reg = ct.Register(() => tcs.TrySetCanceled(ct));
            Engine.GetChatMedia(chatId, "export", before, 500);

            JsonElement page;
            try
            {
                page = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            catch (TimeoutException)
            {
                break;
            }

            JsonElement itemsEl = page.GetProperty("items");
            int count = 0;
            (long, string) oldest = default;
            foreach (JsonElement item in itemsEl.EnumerateArray())
            {
                count++;
                long ts = item.GetProperty("ts").GetInt64();
                string id = item.GetProperty("id").GetString() ?? "";
                oldest = (ts, id);
                if (id.Length == 0 || !seen.Add(id))
                {
                    continue;
                }
                string kind = item.GetProperty("kind").GetString() ?? "";
                bool keep = kind switch
                {
                    "image" => wantPhotos,
                    "video" or "ptv" => wantVideos,
                    "document" => wantDocs,
                    "audio" => wantAudio,
                    _ => false,
                };
                if (!keep)
                {
                    continue;
                }
                string mediaPath = item.GetProperty("media_path").GetString() ?? "";
                string fileName = item.GetProperty("file_name").GetString() ?? "";
                result.Add(new ExportMediaRow(chatId, id, kind, ts, mediaPath, fileName));
            }
            bool more = page.GetProperty("more").GetBoolean();
            if (!more || count == 0 || before == oldest)
            {
                break;
            }
            before = oldest;
        }
        return result;
    }

    private Task<string?> DownloadForBulkExportAsync(string chat, string id, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }
            _bulkExportDownloads[(chat, id)] = tcs;
            Engine.GetMedia(chat, id);
        });
        return WaitWithTimeoutAsync(tcs, chat, id, ct);
    }

    /// <summary>For as long as more of it comes: a long video takes minutes.
    /// The engine says when it can't be had, unless the connection stands still.</summary>
    private async Task<string?> WaitWithTimeoutAsync(TaskCompletionSource<string?> tcs, string chat, string id, CancellationToken ct)
    {
        const long StandsStill = 45_000;
        using CancellationTokenRegistration reg = ct.Register(() => tcs.TrySetCanceled(ct));
        _bulkExportHeard[(chat, id)] = Environment.TickCount64;
        try
        {
            while (true)
            {
                long left = _bulkExportHeard[(chat, id)] + StandsStill - Environment.TickCount64;
                if (left <= 0)
                {
                    DispatcherQueue.TryEnqueue(() => _bulkExportDownloads.Remove((chat, id)));
                    return null;
                }
                if (await Task.WhenAny(tcs.Task, Task.Delay((int)left, ct)) == tcs.Task)
                {
                    return await tcs.Task;
                }
                ct.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            _bulkExportHeard.TryRemove((chat, id), out _);
        }
    }

    /// <summary>When more of a file being fetched for the export last came.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Chat, string Id), long> _bulkExportHeard = new();

    private void BulkExportDownloading(string chat, string id)
    {
        if (_bulkExportHeard.ContainsKey((chat, id)))
        {
            _bulkExportHeard[(chat, id)] = Environment.TickCount64;
        }
    }

    private static readonly object ExportFileLock = new();

    private static bool CopyExportFile(ExportMediaRow row, string sourcePath, string destRoot, bool useSubfolders)
    {
        try
        {
            string dir = destRoot;
            if (useSubfolders)
            {
                string sub = row.Kind switch
                {
                    "image" => "Photos",
                    "video" or "ptv" => "Videos",
                    "document" => "Documents",
                    "audio" => "Audio",
                    _ => "Other",
                };
                dir = Path.Combine(destRoot, sub);
            }
            Directory.CreateDirectory(dir);

            string ext = Path.GetExtension(sourcePath);
            if (string.IsNullOrEmpty(ext))
            {
                ext = row.Kind switch
                {
                    "image" => ".jpg",
                    "video" or "ptv" => ".mp4",
                    "audio" => ".ogg",
                    _ => ".bin",
                };
            }

            string when = $"{DateTimeOffset.FromUnixTimeSeconds(row.Ts).LocalDateTime:yyyy-MM-dd HH.mm.ss}";
            string safe = row.Kind == "document" && row.FileName.Length > 0 ? FileNames.Safe(row.FileName, $"media_{row.Ts}", longest: 100) : when + ext;
            if (Path.GetExtension(safe) is { Length: > 1 } kind)
            {
                ext = kind;
                safe = safe[..^kind.Length];
            }

            string destPath;
            lock (ExportFileLock)
            {
                destPath = Path.Combine(dir, safe + ext);
                int suffix = 1;
                while (File.Exists(destPath))
                {
                    destPath = Path.Combine(dir, $"{safe} ({suffix++}){ext}");
                }
                // Reserve the unique path inside the lock by copying directly.
                File.Copy(sourcePath, destPath, overwrite: false);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
