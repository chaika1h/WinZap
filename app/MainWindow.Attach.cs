using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// Sending photos, videos, and documents: the paperclip menu, pasting an image,
/// and dropping files on the chat — all opening a unified multi-item preview
/// tray with per-item captions, HD quality toggle, View-Once ("1") toggle,
/// and add/remove filmstrip before sending.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly string[] PhotoTypes = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".heic", ".tif", ".tiff"];
    /// <summary>Videos WhatsApp plays: MP4 and its relatives.</summary>
    private static readonly string[] VideoTypes = [".mp4", ".m4v", ".mov", ".3gp"];
    /// <summary>Photos are sent at most this many pixels on their long side.</summary>
    private const uint PhotoSide = 1600;
    private const uint HdPhotoSide = 4096;
    private const uint ThumbSide = 96;

    private void BuildAttach()
    {
        // A column for the paperclip, left of the text box.
        ComposerArea.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        foreach (FrameworkElement child in ComposerArea.Children.OfType<FrameworkElement>())
        {
            Grid.SetColumn(child, Grid.GetColumn(child) + 1);
        }
        Grid.SetColumn(ReplyBar, 0);
        Grid.SetColumnSpan(ReplyBar, 3);
        BuildReplyBar();
        // No answering where only a community's admins write.
        HoverBar.CanReply = message => message.Chat != _open?.Id || ComposerVisibilityFor(_open) == Visibility.Visible;
        // The "+" of a bar keeps it there while its own flyout is open.
        HoverBar.Quick = (message, done) => QuickRow(message, done, QuickCell, flyout => HoldHover(message, flyout, "react"));
        BubbleChips.Face = ReplierFace;
        var attach = new Button
        {
            Content = new FontIcon { Glyph = "\uE723", FontSize = 18 },
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            AllowFocusOnInteraction = false,
        };
        ToolTipService.SetToolTip(attach, Strings.T("Attach"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(attach, Strings.T("Attach"));
        attach.Flyout = AttachMenu();
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2 };
        tools.Children.Add(attach);
        tools.Children.Add(EmojiButton());
        Grid.SetRow(tools, 1);
        ComposerArea.Children.Add(tools);

        // Ctrl+V with a picture or files on the clipboard.
        Composer.Paste += async (_, args) =>
        {
            DataPackageView clipboard = Clipboard.GetContent();
            if (clipboard.Contains(StandardDataFormats.StorageItems) || clipboard.Contains(StandardDataFormats.Bitmap))
            {
                args.Handled = true;
                await TakeAsync(clipboard);
            }
        };

        // Files dropped on the open chat, with a translucent Fluent drop overlay.
        var dropLabel = new TextBlock
        {
            Style = Res<Style>("SubtitleTextBlockStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        };
        var dropCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(28, 22, 28, 22),
            CornerRadius = new CornerRadius(12),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("AccentFillColorDefaultBrush"),
            BorderThickness = new Thickness(2),
            Child = new StackPanel
            {
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE898",
                        FontSize = 32,
                        Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    dropLabel,
                },
            },
        };
        var dropOverlay = new Grid
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x66, 0x00, 0x00, 0x00)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        dropOverlay.Children.Add(dropCard);
        Grid.SetRowSpan(dropOverlay, Math.Max(1, ConversationView.RowDefinitions.Count));
        Canvas.SetZIndex(dropOverlay, 30);
        ConversationView.Children.Add(dropOverlay);

        ConversationView.AllowDrop = true;
        ConversationView.DragOver += (_, args) =>
        {
            if (_open is not null && ComposerVisibilityFor(_open) == Visibility.Visible && args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = Strings.T("Send");
                dropLabel.Text = Strings.F($"Drop files to send to {_open.Name}");
                dropOverlay.Visibility = Visibility.Visible;
            }
        };
        ConversationView.DragLeave += (_, _) => dropOverlay.Visibility = Visibility.Collapsed;
        ConversationView.Drop += async (_, args) =>
        {
            dropOverlay.Visibility = Visibility.Collapsed;
            await TakeDropAsync(args);
        };
    }

    private async Task PickAsync(bool photos)
    {
        if (_open is not ChatItem target)
        {
            return;
        }
        IReadOnlyList<StorageFile> files = await PickFilesForAttachAsync(photos);
        if (files.Count > 0 && _open == target && !_locked)
        {
            await SendFilesAsync(files, asPhotos: photos);
        }
    }

    private async Task<IReadOnlyList<StorageFile>> PickFilesForAttachAsync(bool? photos)
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (photos == true)
        {
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            foreach (string type in PhotoTypes.Concat(VideoTypes))
            {
                picker.FileTypeFilter.Add(type);
            }
        }
        else
        {
            picker.SuggestedStartLocation = photos == false ? PickerLocationId.DocumentsLibrary : PickerLocationId.PicturesLibrary;
            picker.FileTypeFilter.Add("*");
        }
        return await picker.PickMultipleFilesAsync();
    }

    /// <summary>Files dropped. Where they were dragged from (Explorer) waits
    /// until the drop is over: that is once they are read, not when the send
    /// preview they open is closed.</summary>
    private async Task TakeDropAsync(DragEventArgs args)
    {
        DragOperationDeferral? drop = args.GetDeferral();
        void Read()
        {
            drop?.Complete();
            drop = null;
        }
        try
        {
            await TakeAsync(args.DataView, Read);
        }
        finally
        {
            Read();
        }
    }

    /// <summary>A paste or drop: its files or picture in the send preview,
    /// or, with the preview open, added to it (as its "+" does), not a new
    /// preview in its place.</summary>
    /// <param name="read">Told once nothing more is needed of the data.</param>
    private async Task TakeAsync(DataPackageView data, Action? read = null)
    {
        if (_open is not ChatItem chat)
        {
            return;
        }
        try
        {
            (List<MediaDraft> drafts, bool? asPhotos) = await DraftsFromAsync(data, read);
            if (drafts.Count == 0 || !StillIn(chat, drafts))
            {
                return;
            }
            if (_sendScreen is { } open)
            {
                if (!open.Add(drafts))
                {
                    // Being sent already: not taken.
                    DiscardDrafts(drafts);
                }
                return;
            }
            await ConfirmMediaBatchAsync(drafts, asPhotos);
        }
        catch (Exception error)
        {
            CrashLog.Write("taking a pasted or dropped file", error);
            ShowError(Strings.F($"Couldn't send it: {error.Message}"));
        }
    }

    /// <summary>Whether the clipboard (or a drop) has files or a picture.</summary>
    private static bool HasMedia(DataPackageView data) =>
        data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.Bitmap);

    /// <summary>What a paste or drop holds, as drafts for the send preview:
    /// its files, or a picture (a screenshot, an image copied).</summary>
    private async Task<(List<MediaDraft> Drafts, bool? AsPhotos)> DraftsFromAsync(DataPackageView data, Action? read)
    {
        var drafts = new List<MediaDraft>();
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            IReadOnlyList<IStorageItem> items = await data.GetStorageItemsAsync();
            read?.Invoke();
            foreach (StorageFile file in items.OfType<StorageFile>())
            {
                if (await PrepareDraftAsync(file, null) is MediaDraft draft)
                {
                    drafts.Add(draft);
                }
            }
            return (drafts, null);
        }
        if (data.Contains(StandardDataFormats.Bitmap))
        {
            RandomAccessStreamReference bitmap = await data.GetBitmapAsync();
            using IRandomAccessStreamWithContentType stream = await bitmap.OpenReadAsync();
            Directory.CreateDirectory(App.Outbox);
            string rawPath = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".clip");
            StorageFile rawFile = await StorageFile.GetFileFromPathAsync(await CreateEmpty(rawPath));
            using (IRandomAccessStream rawOut = await rawFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                await RandomAccessStream.CopyAsync(stream, rawOut);
            }
            read?.Invoke();
            PreparedPhoto? photo;
            using (IRandomAccessStream readBack = await rawFile.OpenReadAsync())
            {
                photo = await PreparePhotoAsync(readBack, _settings.HdPhotos);
            }
            if (photo is not null)
            {
                drafts.Add(PhotoDraft(photo, rawFile, ownsSourceFile: true));
            }
            else
            {
                TryDelete(rawPath);
            }
            return (drafts, true);
        }
        return (drafts, null);
    }

    /// <summary>Whether the chat files were given for is still the one open:
    /// they take a moment to be read, and are not for whichever is by then.</summary>
    private bool StillIn(ChatItem chat, IEnumerable<MediaDraft> drafts)
    {
        if (_open == chat)
        {
            return true;
        }
        DiscardDrafts(drafts);
        Toast(Strings.F($"The files for {chat.Name} weren't added: another chat was opened meanwhile."), ToastKind.Info);
        return false;
    }

    /// <summary>Drafts not sent: the files made for them go.</summary>
    private static void DiscardDrafts(IEnumerable<MediaDraft> drafts)
    {
        foreach (MediaDraft item in drafts)
        {
            item.DropFiles(sent: false);
        }
    }

    /// <summary>Builds a batch of media/document drafts and opens one unified
    /// preview tray with HD, View-Once ("1"), per-item captions, and add/remove.</summary>
    private async Task SendFilesAsync(IReadOnlyList<StorageFile> files, bool? asPhotos)
    {
        if (_open is not ChatItem chat || files.Count == 0)
        {
            return;
        }
        var drafts = new List<MediaDraft>();
        foreach (StorageFile file in files)
        {
            MediaDraft? draft = await PrepareDraftAsync(file, asPhotos);
            if (draft is not null)
            {
                drafts.Add(draft);
            }
        }
        if (drafts.Count > 0 && StillIn(chat, drafts))
        {
            await ConfirmMediaBatchAsync(drafts, asPhotos);
        }
    }

    private sealed record PreparedPhoto(string Path, uint Width, uint Height, string Thumb);

    /// <summary>One thing about to be sent: the file it comes from, what
    /// is to be done to it, and the file that is sent, which is made again
    /// when the two no longer agree.</summary>
    private sealed class MediaDraft
    {
        public string Kind { get; init; } = "document"; // "image", "video", "audio", "document"
        public StorageFile? SourceFile { get; init; }
        /// <summary>The source was made here (a picture pasted): it goes too.</summary>
        public bool OwnsSourceFile { get; init; }
        public string FileName { get; init; } = "";

        // --- what is sent ---
        public string Path { get; set; } = "";
        public string MimeType { get; set; } = "";
        public uint Width { get; set; }
        public uint Height { get; set; }
        public uint Duration { get; set; }
        public long FileSize { get; set; }
        public string Thumb { get; set; } = "";
        /// <summary>It as it is sent, for its small picture.</summary>
        public ImageSource? Preview { get; set; }
        public string Caption { get; set; } = "";
        public List<(string Label, string Id)> Mentions { get; } = new();
        public bool ViewOnce { get; set; }
        /// <summary>Taken out again before it was sent.</summary>
        public bool Removed { get; set; }

        /// <summary>Turned to the right by so many degrees.</summary>
        public int Rotation { get; set; }

        // --- a photo ---
        public bool Hd { get; set; }
        public PhotoEdits Edits { get; set; } = PhotoEdits.None;
        /// <summary>All of the photo, upright, as the page shows it under
        /// what was done to it.</summary>
        public ImageSource? Whole { get; init; }
        public string WholePath { get; init; } = "";
        public uint WholeWidth { get; init; }
        public uint WholeHeight { get; init; }
        /// <summary>What the file that is sent was made with.</summary>
        public (bool Hd, int Rotation, PhotoEdits Edits) Made { get; set; }
        public (bool Hd, int Rotation, PhotoEdits Edits) Wanted => (Hd, Rotation, Edits);
        public bool PhotoReady => Made == Wanted;
        public Task<bool>? Making { get; set; }

        // --- a video ---
        public double OriginalDurationSeconds { get; init; }
        public uint OriginalWidth { get; init; }
        public uint OriginalHeight { get; init; }
        public long OriginalFileSize { get; init; }
        public string OriginalThumb { get; init; } = "";
        public string OriginalMimeType { get; init; } = "";
        public ImageSource? OriginalPreview { get; init; }
        public double TrimStart { get; set; }
        public double TrimEnd { get; set; }
        public bool Muted { get; set; }
        public bool AsGif { get; set; }
        private (double Start, double End, bool Muted, bool AsGif, int Rotation)? _madeVideo;

        /// <summary>Long enough to take a part of.</summary>
        public bool CanCut => SourceFile is not null && OriginalDurationSeconds >= VideoEditor.MinTrimSeconds;

        /// <summary>Not all of it is sent.</summary>
        public bool IsCut => TrimStart > 0.05 || TrimEnd < OriginalDurationSeconds - 0.05;

        /// <summary>It has to be made anew; else it is sent as the file it is.</summary>
        public bool VideoTouched => IsCut || Muted || AsGif || Rotation != 0;

        public (double Start, double End, bool Muted, bool AsGif, int Rotation) WantedVideo => (TrimStart, TrimEnd, Muted, AsGif, Rotation);

        /// <summary>Whether what would be sent is what is wanted. One that
        /// is to go as it was, after another was made of it, is its own file
        /// again.</summary>
        public bool VideoReady()
        {
            if (VideoTouched)
            {
                return _madeVideo == WantedVideo;
            }
            if (_madeVideo is not null)
            {
                TryDelete(Path);
                _madeVideo = null;
                (Path, MimeType, Thumb, Preview) = (SourceFile!.Path, OriginalMimeType, OriginalThumb, OriginalPreview);
                (Width, Height, FileSize) = (OriginalWidth, OriginalHeight, OriginalFileSize);
                Duration = (uint)Math.Round(OriginalDurationSeconds);
            }
            return true;
        }

        public void UseVideo(RenderedVideo made, (double Start, double End, bool Muted, bool AsGif, int Rotation) with)
        {
            if (_madeVideo is not null)
            {
                TryDelete(Path);
            }
            _madeVideo = with;
            (Path, MimeType) = (made.Path, "video/mp4");
            (Width, Height, Duration, FileSize) = (made.Width, made.Height, made.DurationSeconds, made.FileSize);
            Thumb = made.Thumb.Length > 0 ? made.Thumb : Thumb;
            Preview = made.Preview ?? Preview;
        }

        // --- a file ---
        /// <summary>A PDF's, once its first is drawn.</summary>
        public int PageCount { get; set; }
        public int Page { get; set; }
        public bool PdfRead { get; set; }

        /// <summary>A sound file, sent as one or as a document.</summary>
        public bool IsSound => Kind == "audio" || (Kind == "document" && MimeType.StartsWith("audio/", StringComparison.Ordinal));

        /// <summary>The file that is sent was made here, not picked.</summary>
        public bool OwnsTempFile => Kind == "image" || _madeVideo is not null;

        /// <summary>The files made for it go: all of them, or all but the one
        /// that is sent.</summary>
        public void DropFiles(bool sent)
        {
            if (!sent && OwnsTempFile)
            {
                TryDelete(Path);
            }
            if (WholePath.Length > 0 && WholePath != Path)
            {
                TryDelete(WholePath);
            }
            if (OwnsSourceFile && SourceFile is not null)
            {
                TryDelete(SourceFile.Path);
            }
        }
    }

    private async Task<MediaDraft?> PrepareDraftAsync(StorageFile file, bool? asPhotos)
    {
        string ext = file.FileType.ToLowerInvariant();
        bool media = asPhotos ?? (PhotoTypes.Contains(ext) || VideoTypes.Contains(ext));
        if (media && VideoTypes.Contains(ext))
        {
            VideoProperties video = await file.Properties.GetVideoPropertiesAsync();
            uint width = video.Width;
            uint height = video.Height;
            if (video.Orientation is VideoOrientation.Rotate90 or VideoOrientation.Rotate270)
            {
                (width, height) = (height, width);
            }
            string thumb = "";
            ImageSource? preview = null;
            try
            {
                // Its first frame, as the player first shows it: Windows' own
                // thumbnail is a frame from further in, and the preview jumped
                // from it to the first as the video opened. A video turned by
                // its metadata keeps Windows' (turned for it), the frame
                // grabber may not turn it.
                using IRandomAccessStream? frame = video.Orientation == VideoOrientation.Normal
                    ? await VideoEditor.FirstFrameAsync(file, 1280) ?? await file.GetThumbnailAsync(ThumbnailMode.VideosView, 640)
                    : await file.GetThumbnailAsync(ThumbnailMode.VideosView, 640);
                if (frame is not null)
                {
                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(frame);
                    (uint thumbWidth, uint thumbHeight) = Fit(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, ThumbSide);
                    using var small = new InMemoryRandomAccessStream();
                    await Encode(decoder, small, thumbWidth, thumbHeight, 0.6);
                    var bytes = new byte[small.Size];
                    small.Seek(0);
                    await small.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
                    thumb = Convert.ToBase64String(bytes);
                    frame.Seek(0);
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(frame);
                    preview = bitmap;
                }
            }
            catch (Exception)
            {
            }
            BasicProperties props = await file.GetBasicPropertiesAsync();
            double exactDuration = video.Duration.TotalSeconds;
            return new MediaDraft
            {
                Kind = "video",
                SourceFile = file,
                Path = file.Path,
                FileName = file.Name,
                MimeType = ext == ".mov" ? "video/quicktime" : "video/mp4",
                Width = width,
                Height = height,
                Duration = (uint)Math.Round(exactDuration),
                FileSize = (long)props.Size,
                Thumb = thumb,
                Preview = preview,
                OriginalDurationSeconds = exactDuration,
                OriginalWidth = width,
                OriginalHeight = height,
                OriginalFileSize = (long)props.Size,
                OriginalThumb = thumb,
                OriginalMimeType = ext == ".mov" ? "video/quicktime" : "video/mp4",
                OriginalPreview = preview,
                TrimEnd = exactDuration,
            };
        }
        if (media && PhotoTypes.Contains(ext))
        {
            using IRandomAccessStream stream = await file.OpenReadAsync();
            // Animated GIFs lose their animation if re-encoded to static JPEG; send them
            // untouched as image/gif documents with a preview instead.
            if (ext == ".gif")
            {
                try
                {
                    BitmapDecoder gifDecoder = await BitmapDecoder.CreateAsync(stream);
                    if (gifDecoder.FrameCount > 1)
                    {
                        BasicProperties gifProps = await file.GetBasicPropertiesAsync();
                        return new MediaDraft
                        {
                            Kind = "document",
                            SourceFile = file,
                            Path = file.Path,
                            FileName = file.Name,
                            MimeType = "image/gif",
                            Width = gifDecoder.OrientedPixelWidth,
                            Height = gifDecoder.OrientedPixelHeight,
                            FileSize = (long)gifProps.Size,
                            Preview = new BitmapImage(new Uri(file.Path)),
                        };
                    }
                    stream.Seek(0);
                }
                catch (Exception)
                {
                    stream.Seek(0);
                }
            }
            PreparedPhoto? prepared = await PreparePhotoAsync(stream, _settings.HdPhotos);
            if (prepared is null)
            {
                ShowError(Strings.F($"{file.Name} isn't a picture WinZap can read."));
                return null;
            }
            return PhotoDraft(prepared, file, ownsSourceFile: false, file.Name);
        }
        BasicProperties docProps = await file.GetBasicPropertiesAsync();
        return new MediaDraft
        {
            Kind = "document",
            SourceFile = file,
            Path = file.Path,
            FileName = file.Name,
            MimeType = DocumentMimeType(file.Name, file.ContentType),
            FileSize = (long)docProps.Size,
        };
    }

    /// <summary>Canonical MIME type for common document extensions. On Windows,
    /// <c>StorageFile.ContentType</c> often returns empty or <c>application/octet-stream</c>
    /// for PDFs and Office files, which causes WhatsApp on phones to display them as BIN.</summary>
    private static string DocumentMimeType(string fileName, string detected)
    {
        string? mapped = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".odt" => "application/vnd.oasis.opendocument.text",
            ".ods" => "application/vnd.oasis.opendocument.spreadsheet",
            ".odp" => "application/vnd.oasis.opendocument.presentation",
            ".txt" => "text/plain",
            ".md" => "text/markdown",
            ".csv" => "text/csv",
            ".rtf" => "application/rtf",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".html" or ".htm" => "text/html",
            ".zip" => "application/zip",
            ".rar" => "application/vnd.rar",
            ".7z" => "application/x-7z-compressed",
            ".tar" => "application/x-tar",
            ".gz" => "application/gzip",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" or ".opus" => "audio/ogg",
            ".aac" => "audio/aac",
            ".amr" => "audio/amr",
            ".m4a" => "audio/mp4",
            ".flac" => "audio/flac",
            ".mp4" => "video/mp4",
            ".mov" => "video/quicktime",
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".apk" => "application/vnd.android.package-archive",
            _ => null,
        };
        if (mapped is not null)
        {
            return mapped;
        }
        return string.IsNullOrWhiteSpace(detected) ? "application/octet-stream" : detected;
    }

    /// <summary>The picture as a JPEG at most 1600 pixels (or 4096 HD) on its long side,
    /// as phones send them, with a small preview.</summary>
    private static BitmapRotation ToBitmapRotation(int degrees) => (((degrees % 360) + 360) % 360) switch
    {
        90 => BitmapRotation.Clockwise90Degrees,
        180 => BitmapRotation.Clockwise180Degrees,
        270 => BitmapRotation.Clockwise270Degrees,
        _ => BitmapRotation.None,
    };

    private static async Task<PreparedPhoto?> PreparePhotoAsync(IRandomAccessStream source, bool hd = false, BitmapRotation rotation = BitmapRotation.None)
    {
        BitmapDecoder decoder;
        try
        {
            decoder = await BitmapDecoder.CreateAsync(source);
        }
        catch (Exception)
        {
            return null;
        }
        bool swap = rotation is BitmapRotation.Clockwise90Degrees or BitmapRotation.Clockwise270Degrees;
        uint srcW = swap ? decoder.OrientedPixelHeight : decoder.OrientedPixelWidth;
        uint srcH = swap ? decoder.OrientedPixelWidth : decoder.OrientedPixelHeight;
        (uint width, uint height) = Fit(srcW, srcH, hd ? HdPhotoSide : PhotoSide);
        Directory.CreateDirectory(App.Outbox);
        string path = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".jpg");
        StorageFile file = await StorageFile.GetFileFromPathAsync(await CreateEmpty(path));
        using (IRandomAccessStream output = await file.OpenAsync(FileAccessMode.ReadWrite))
        {
            await Encode(decoder, output, width, height, hd ? 0.92 : 0.82, rotation);
        }
        (uint thumbWidth, uint thumbHeight) = Fit(width, height, ThumbSide);
        using var thumb = new InMemoryRandomAccessStream();
        await Encode(decoder, thumb, thumbWidth, thumbHeight, 0.6, rotation);
        var bytes = new byte[thumb.Size];
        thumb.Seek(0);
        await thumb.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return new PreparedPhoto(path, width, height, Convert.ToBase64String(bytes));
    }

    /// <summary>A photo as it is to be sent: turned, with what was drawn on
    /// it and hidden, and only the part of it that is wanted. Made of the
    /// file it came from each time, so that nothing is lost on the way; of a
    /// small part, that part's own pixels.</summary>
    private static async Task<PreparedPhoto?> PreparePhotoAsync(StorageFile file, bool hd, int rotation, PhotoEdits edits)
    {
        BitmapRotation turned = ToBitmapRotation(rotation);
        using IRandomAccessStream stream = await file.OpenReadAsync();
        if (!edits.Any)
        {
            return await PreparePhotoAsync(stream, hd, turned);
        }
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        double across = decoder.OrientedPixelWidth, down = decoder.OrientedPixelHeight;
        if (turned is BitmapRotation.Clockwise90Degrees or BitmapRotation.Clockwise270Degrees)
        {
            (across, down) = (down, across);
        }
        // All of it, at the size at which the part that is sent is as large
        // as a photo is sent; but no more of it than there is memory for.
        double scale = Math.Min(1, (hd ? HdPhotoSide : PhotoSide) / Math.Max(edits.Crop.W * across, edits.Crop.H * down));
        scale = Math.Min(scale, Math.Sqrt(MostPixels / (across * down)));
        uint wide = (uint)Math.Max(1, Math.Round(across * scale)), high = (uint)Math.Max(1, Math.Round(down * scale));
        using var whole = new InMemoryRandomAccessStream();
        await Encode(decoder, whole, wide, high, 0.98, turned);
        whole.Seek(0);
        PixelDataProvider pixels = await (await BitmapDecoder.CreateAsync(whole)).GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] raw = pixels.DetachPixelData();
        (byte[] made, int madeWide, int madeHigh) = await Task.Run(() =>
            PhotoMarkup.Bake(raw, (int)wide, (int)high, edits.Strokes, edits.Blurs, edits.Cropped ? edits.Crop : null));
        (uint outWide, uint outHigh) = ((uint)madeWide, (uint)madeHigh);

        Directory.CreateDirectory(App.Outbox);
        string path = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".jpg");
        StorageFile outFile = await StorageFile.GetFileFromPathAsync(await CreateEmpty(path));
        using (IRandomAccessStream output = await outFile.OpenAsync(FileAccessMode.ReadWrite))
        {
            await EncodePixelsAsync(made, outWide, outHigh, outWide, outHigh, output, hd ? 0.92 : 0.85);
        }
        (uint thumbWide, uint thumbHigh) = Fit(outWide, outHigh, ThumbSide);
        using var thumb = new InMemoryRandomAccessStream();
        await EncodePixelsAsync(made, outWide, outHigh, thumbWide, thumbHigh, thumb, 0.6);
        var bytes = new byte[thumb.Size];
        thumb.Seek(0);
        await thumb.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return new PreparedPhoto(path, outWide, outHigh, Convert.ToBase64String(bytes));
    }

    /// <summary>The most pixels of a photo worked on at once (each four bytes).</summary>
    private const double MostPixels = 24_000_000;

    /// <summary>A prepared photo's pixels, no more of them than the page
    /// shows; null when it can't be read.</summary>
    private static async Task<(byte[] Pixels, int Width, int Height)?> ReadPhotoAsync(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        (uint wide, uint high) = Fit(decoder.PixelWidth, decoder.PixelHeight, PhotoSide);
        PixelDataProvider pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform { ScaledWidth = wide, ScaledHeight = high, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return (pixels.DetachPixelData(), (int)wide, (int)high);
    }

    private static async Task EncodePixelsAsync(
        byte[] bgra, uint srcW, uint srcH, uint dstW, uint dstH,
        IRandomAccessStream output, double quality)
    {
        var options = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) },
        };
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, srcW, srcH, 96, 96, bgra);
        if (dstW != srcW || dstH != srcH)
        {
            encoder.BitmapTransform.ScaledWidth = dstW;
            encoder.BitmapTransform.ScaledHeight = dstH;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
    }

    private static async Task<string> CreateEmpty(string path)
    {
        await File.WriteAllBytesAsync(path, Array.Empty<byte>());
        return path;
    }

    /// <summary>What can be seen through, on white, as on a page: a JPEG has
    /// no such thing, and it came out black.</summary>
    private static void OnWhite(SoftwareBitmap pixels)
    {
        var bytes = new byte[pixels.PixelWidth * pixels.PixelHeight * 4];
        pixels.CopyToBuffer(bytes.AsBuffer());
        for (int at = 0; at < bytes.Length; at += 4)
        {
            int through = 255 - bytes[at + 3];
            if (through > 0)
            {
                bytes[at] = (byte)Math.Min(255, bytes[at] + through);
                bytes[at + 1] = (byte)Math.Min(255, bytes[at + 1] + through);
                bytes[at + 2] = (byte)Math.Min(255, bytes[at + 2] + through);
                bytes[at + 3] = 255;
            }
        }
        pixels.CopyFromBuffer(bytes.AsBuffer());
    }

    private static async Task Encode(BitmapDecoder decoder, IRandomAccessStream output, uint width, uint height, double quality, BitmapRotation rotation = BitmapRotation.None)
    {
        var options = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) },
        };
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        bool clear = decoder.BitmapAlphaMode != BitmapAlphaMode.Ignore;
        using SoftwareBitmap pixels = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, clear ? BitmapAlphaMode.Premultiplied : BitmapAlphaMode.Ignore, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        if (clear)
        {
            await Task.Run(() => OnWhite(pixels));
        }
        encoder.SetSoftwareBitmap(pixels);
        bool swap = rotation is BitmapRotation.Clockwise90Degrees or BitmapRotation.Clockwise270Degrees;
        // BitmapEncoder applies ScaledWidth/ScaledHeight before Rotation, so pass pre-rotation dimensions.
        encoder.BitmapTransform.ScaledWidth = swap ? height : width;
        encoder.BitmapTransform.ScaledHeight = swap ? width : height;
        encoder.BitmapTransform.Rotation = rotation;
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        await encoder.FlushAsync();
    }

    /// <summary>Opens the unified preview dialog for a single prepared photo
    /// (from clipboard paste or camera capture).</summary>
    private Task<bool> ConfirmPhotoAsync(PreparedPhoto photo, StorageFile sourceFile) =>
        ConfirmMediaBatchAsync([PhotoDraft(photo, sourceFile, ownsSourceFile: false)], asPhotos: true);

    /// <summary>A prepared photo as a draft for the send preview.</summary>
    private MediaDraft PhotoDraft(PreparedPhoto photo, StorageFile sourceFile, bool ownsSourceFile, string name = "Photo.jpg")
    {
        var picture = new BitmapImage(new Uri(photo.Path)) { DecodePixelWidth = 1600 };
        return new MediaDraft
        {
            Kind = "image",
            SourceFile = sourceFile,
            OwnsSourceFile = ownsSourceFile,
            Path = photo.Path,
            FileName = name,
            MimeType = "image/jpeg",
            Width = photo.Width,
            Height = photo.Height,
            FileSize = File.Exists(photo.Path) ? new FileInfo(photo.Path).Length : 0,
            Thumb = photo.Thumb,
            Preview = picture,
            Whole = picture,
            WholePath = photo.Path,
            WholeWidth = photo.Width,
            WholeHeight = photo.Height,
            Hd = _settings.HdPhotos,
            Made = (_settings.HdPhotos, 0, PhotoEdits.None),
        };
    }

    private void SendDraft(ChatItem chat, MediaDraft item, string? replyTo)
    {
        // A sound goes without words.
        (string captionText, List<string> mentions) = item.Kind == "audio" ? ("", new()) : ResolveMentions(item.Caption, chat, item.Mentions);
        var request = new JsonObject
        {
            ["cmd"] = "send_media",
            ["chat"] = chat.Id,
            ["kind"] = item.Kind,
            ["path"] = item.Path,
            ["caption"] = captionText,
            ["mimetype"] = item.MimeType,
            ["reply_to"] = replyTo,
        };
        if (mentions.Count > 0)
        {
            request["mentions"] = new JsonArray(mentions.Select(id => (JsonNode?)id).ToArray());
        }
        if (item.Kind == "image")
        {
            request["width"] = item.Width;
            request["height"] = item.Height;
            request["thumb"] = item.Thumb;
        }
        else if (item.Kind == "video")
        {
            request["width"] = item.Width;
            request["height"] = item.Height;
            request["duration"] = item.Duration;
            request["thumb"] = item.Thumb;
            if (item.AsGif)
            {
                request["gif"] = true;
            }
        }
        else if (item.Kind == "audio")
        {
            request["file_name"] = item.FileName;
            request["duration"] = item.Duration;
            request["ptt"] = false;
        }
        else
        {
            request["file_name"] = item.FileName;
            if (item.Thumb.Length > 0)
            {
                request["thumb"] = item.Thumb;
            }
        }
        if (item.ViewOnce && !item.AsGif && item.Kind is "image" or "video")
        {
            request["view_once"] = true;
            // No bubble shows it from here: nothing of it stays.
            if (item.OwnsTempFile)
            {
                request["temporary"] = true;
            }
        }
        Engine.SendMedia(request);
    }

    /// <summary>Encodes a rendered PDF first page into a small JPEG thumbnail (base64)
    /// so recipients on phones see a preview card alongside the PDF badge.</summary>
    private static async Task<string> EncodePdfThumbAsync(PdfBitmap drawn)
    {
        try
        {
            uint dstW = (uint)Math.Min(320, drawn.Width);
            uint dstH = (uint)Math.Max(1, Math.Round((double)drawn.Height * dstW / drawn.Width));
            using var output = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet
            {
                { "ImageQuality", new BitmapTypedValue(0.75f, Windows.Foundation.PropertyType.Single) },
            };
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)drawn.Width, (uint)drawn.Height, 96, 96, drawn.Pixels);
            if (dstW != drawn.Width || dstH != drawn.Height)
            {
                encoder.BitmapTransform.ScaledWidth = dstW;
                encoder.BitmapTransform.ScaledHeight = dstH;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            }
            await encoder.FlushAsync();
            byte[] bytes = new byte[output.Size];
            output.Seek(0);
            await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
            return Convert.ToBase64String(bytes);
        }
        catch (Exception)
        {
            return "";
        }
    }

}
