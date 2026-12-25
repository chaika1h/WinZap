using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using XamlShapes = Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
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
            if (_open is not null && args.DataView.Contains(StandardDataFormats.StorageItems))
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
            await TakeAsync(args.DataView);
        };
    }

    private async Task PickAsync(bool photos)
    {
        if (_open is null)
        {
            return;
        }
        IReadOnlyList<StorageFile> files = await PickFilesForAttachAsync(photos);
        if (files.Count > 0)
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

    /// <summary>A pasted or dropped picture or files.</summary>
    /// <summary>A paste or drop: its files or picture in the send preview,
    /// or, with the preview open, added to it (as its "+" does), not a new
    /// preview in its place.</summary>
    private async Task TakeAsync(DataPackageView data)
    {
        if (_open is null)
        {
            return;
        }
        try
        {
            (List<MediaDraft> drafts, bool? asPhotos) = await DraftsFromAsync(data);
            if (drafts.Count == 0)
            {
                return;
            }
            if (_mediaTrayAdd is { } add)
            {
                if (!add(drafts))
                {
                    // Busy (drawing on a photo, trimming a video): not taken.
                    DiscardDrafts(drafts);
                }
                return;
            }
            await ConfirmMediaBatchAsync(drafts, asPhotos);
        }
        catch (Exception error)
        {
            CrashLog.Write("taking a pasted or dropped file", error);
            ShowError(Strings.F($"That could not be sent: {error.Message}"));
        }
    }

    /// <summary>Whether the clipboard (or a drop) has files or a picture.</summary>
    private static bool HasMedia(DataPackageView data) =>
        data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.Bitmap);

    /// <summary>What a paste or drop holds, as drafts for the send preview:
    /// its files, or a picture (a screenshot, an image copied).</summary>
    private async Task<(List<MediaDraft> Drafts, bool? AsPhotos)> DraftsFromAsync(DataPackageView data)
    {
        var drafts = new List<MediaDraft>();
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            IReadOnlyList<IStorageItem> items = await data.GetStorageItemsAsync();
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

    /// <summary>Drafts not sent: the files made for them go.</summary>
    private static void DiscardDrafts(IEnumerable<MediaDraft> drafts)
    {
        foreach (MediaDraft item in drafts)
        {
            if (item.OwnsTempFile)
            {
                TryDelete(item.Path);
            }
            if (item.OwnsSourceFile && item.SourceFile is not null)
            {
                TryDelete(item.SourceFile.Path);
            }
        }
    }

    /// <summary>Builds a batch of media/document drafts and opens one unified
    /// preview tray with HD, View-Once ("1"), per-item captions, and add/remove.</summary>
    private async Task SendFilesAsync(IReadOnlyList<StorageFile> files, bool? asPhotos)
    {
        if (_open is null || files.Count == 0)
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
        if (drafts.Count > 0)
        {
            await ConfirmMediaBatchAsync(drafts, asPhotos);
        }
    }

    private sealed record PreparedPhoto(string Path, uint Width, uint Height, string Thumb);

    private sealed class MediaDraft
    {
        public string Kind { get; set; } = "document"; // "image", "video", "document"
        public StorageFile? SourceFile { get; set; }
        public bool OwnsSourceFile { get; set; }
        public string Path { get; set; } = "";
        public bool OwnsTempFile { get; set; }
        public string FileName { get; set; } = "";
        public string MimeType { get; set; } = "";
        public uint Width { get; set; }
        public uint Height { get; set; }
        public uint Duration { get; set; }
        public long FileSize { get; set; }
        public string Thumb { get; set; } = "";
        public ImageSource? Preview { get; set; }
        public string Caption { get; set; } = "";
        public List<(string Label, string Id)> Mentions { get; } = new();
        public bool Hd { get; set; }
        public bool ViewOnce { get; set; }
        public int Rotation { get; set; }
        public double OriginalDurationSeconds { get; set; }
        public uint OriginalWidth { get; set; }
        public uint OriginalHeight { get; set; }
        public long OriginalFileSize { get; set; }
        public string OriginalThumb { get; set; } = "";
        public ImageSource? OriginalPreview { get; set; }
        public double TrimStart { get; set; }
        public double TrimEnd { get; set; }
        public bool Muted { get; set; }
        public bool AsGif { get; set; }
        public bool VideoEdited { get; set; }
        public int PageCount { get; set; }
        public bool PdfPreviewLoading { get; set; }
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
                    ? await VideoEditor.FirstFrameAsync(file, 640) ?? await file.GetThumbnailAsync(ThumbnailMode.VideosView, 640)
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
                OriginalPreview = preview,
                TrimStart = 0,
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
                ShowError(Strings.F($"{file.Name} is not a picture WinZap can read."));
                return null;
            }
            return new MediaDraft
            {
                Kind = "image",
                SourceFile = file,
                Path = prepared.Path,
                OwnsTempFile = true,
                FileName = file.Name,
                MimeType = "image/jpeg",
                Width = prepared.Width,
                Height = prepared.Height,
                FileSize = new FileInfo(prepared.Path).Length,
                Thumb = prepared.Thumb,
                Preview = new BitmapImage(new Uri(prepared.Path)) { DecodePixelWidth = 1600 },
                Hd = _settings.HdPhotos,
            };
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
            ".ogg" => "audio/ogg",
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

    private static async Task<PreparedPhoto?> BakeMarkupToPhotoAsync(
        string sourcePath,
        bool hd,
        IReadOnlyList<MarkupStroke> strokes,
        IReadOnlyList<MarkupRect> blurs,
        MarkupRect? crop)
    {
        if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }
        StorageFile srcFile = await StorageFile.GetFileFromPathAsync(sourcePath);
        using IRandomAccessStream srcStream = await srcFile.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(srcStream);
        int srcW = (int)decoder.OrientedPixelWidth;
        int srcH = (int)decoder.OrientedPixelHeight;
        PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        byte[] raw = pixelData.DetachPixelData();

        (byte[] baked, int outW, int outH) = PhotoMarkup.Bake(raw, srcW, srcH, strokes, blurs, crop);
        uint uW = (uint)Math.Max(1, outW);
        uint uH = (uint)Math.Max(1, outH);

        Directory.CreateDirectory(App.Outbox);
        string outPath = System.IO.Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".jpg");
        StorageFile outFile = await StorageFile.GetFileFromPathAsync(await CreateEmpty(outPath));
        using (IRandomAccessStream output = await outFile.OpenAsync(FileAccessMode.ReadWrite))
        {
            await EncodePixelsAsync(baked, uW, uH, uW, uH, output, hd ? 0.92 : 0.85);
        }

        (uint thumbW, uint thumbH) = Fit(uW, uH, ThumbSide);
        using var thumb = new InMemoryRandomAccessStream();
        await EncodePixelsAsync(baked, uW, uH, thumbW, thumbH, thumb, 0.6);
        var thumbBytes = new byte[thumb.Size];
        thumb.Seek(0);
        await thumb.ReadAsync(thumbBytes.AsBuffer(), (uint)thumbBytes.Length, InputStreamOptions.None);
        return new PreparedPhoto(outPath, uW, uH, Convert.ToBase64String(thumbBytes));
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

    private static async Task Encode(BitmapDecoder decoder, IRandomAccessStream output, uint width, uint height, double quality, BitmapRotation rotation = BitmapRotation.None)
    {
        var options = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) },
        };
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        SoftwareBitmap pixels = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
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
    private Task<bool> ConfirmPhotoAsync(PreparedPhoto photo, StorageFile? sourceFile = null, bool ownsSourceFile = false) =>
        ConfirmMediaBatchAsync([PhotoDraft(photo, sourceFile, ownsSourceFile)], asPhotos: true);

    /// <summary>A prepared photo as a draft for the send preview.</summary>
    private MediaDraft PhotoDraft(PreparedPhoto photo, StorageFile? sourceFile, bool ownsSourceFile) =>
        new()
        {
            Kind = "image",
            SourceFile = sourceFile,
            OwnsSourceFile = ownsSourceFile,
            Path = photo.Path,
            OwnsTempFile = true,
            FileName = "Photo.jpg",
            MimeType = "image/jpeg",
            Width = photo.Width,
            Height = photo.Height,
            FileSize = File.Exists(photo.Path) ? new FileInfo(photo.Path).Length : 0,
            Thumb = photo.Thumb,
            Preview = new BitmapImage(new Uri(photo.Path)) { DecodePixelWidth = 1600 },
            Hd = _settings.HdPhotos,
        };

    private Border? _mediaTrayOverlay;

    /// <summary>The open send preview's way to take more drafts (a paste,
    /// a drop); false while it can't (a photo being drawn on, a video
    /// trimmed).</summary>
    private Func<List<MediaDraft>, bool>? _mediaTrayAdd;
    private Action? _mediaTrayCancel;
    private Func<bool>? _mediaTrayEscape;

    private void CancelMediaTray() => _mediaTrayCancel?.Invoke();

    private bool EscapeMediaTray() => _mediaTrayEscape?.Invoke() ?? false;

    /// <summary>Full chat-pane Fluent media send preview and inline photo markup
    /// workspace (matching WhatsApp Desktop's full-pane send view with WinUI 3
    /// controls, HD/View-Once toggles, per-item captions, and filmstrip).</summary>
    private async Task<bool> ConfirmMediaBatchAsync(List<MediaDraft> drafts, bool? asPhotos)
    {
        if (_open is null || drafts.Count == 0)
        {
            return false;
        }
        // Close any previously open tray before opening a new one.
        CancelMediaTray();

        ChatItem chat = _open;
        int selected = 0;
        bool syncing = false;
        bool reencoding = false;

        var tcs = new TaskCompletionSource<bool>();
        void Finish(bool confirmed) => tcs.TrySetResult(confirmed);

        // --- Row 0: Top bar (Normal mode) ---
        var closeBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 14 },
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(closeBtn, Strings.T("Cancel"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(closeBtn, Strings.T("Cancel"));
        closeBtn.Click += (_, _) => Finish(false);

        var titleText = new TextBlock
        {
            Text = Strings.F($"Send to {chat.Name}"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var metaText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(titleText);
        titleStack.Children.Add(metaText);

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(closeBtn);
        leftHeader.Children.Add(titleStack);

        var hdToggle = new ToggleButton
        {
            Content = new TextBlock
            {
                Text = "HD",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(hdToggle, Strings.T("Send in HD quality"));

        var voCircle = new Border
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(8.5),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Res<Brush>("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "1",
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0),
            },
        };
        var voContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        voContent.Children.Add(voCircle);
        voContent.Children.Add(new TextBlock
        {
            Text = Strings.T("View once"),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var viewOnceToggle = new ToggleButton
        {
            Content = voContent,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(9, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(viewOnceToggle, Strings.T("Recipient can only open this once"));

        var editIcon = new FontIcon { Glyph = "\uE70F", FontSize = 13 };
        var editLabel = new TextBlock
        {
            Text = Strings.T("Edit"),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var editContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        editContent.Children.Add(editIcon);
        editContent.Children.Add(editLabel);
        var editBtn = new Button
        {
            Content = editContent,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(editBtn, Strings.T("Edit photo"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editBtn, Strings.T("Edit photo"));

        var rotateBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE7AD", FontSize = 13 },
            Width = 32,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(rotateBtn, Strings.T("Rotate 90°"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rotateBtn, Strings.T("Rotate 90°"));

        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        pills.Children.Add(editBtn);
        pills.Children.Add(rotateBtn);
        pills.Children.Add(hdToggle);
        pills.Children.Add(viewOnceToggle);

        var topBar = new Grid { ColumnSpacing = 12 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.Children.Add(leftHeader);
        Grid.SetColumn(pills, 1);
        topBar.Children.Add(pills);

        // --- Row 0: Markup toolbar (Edit mode) with direct 6-color swatches ---
        Windows.UI.Color[] penPalette =
        [
            ColorHelper.FromArgb(0xFF, 0xFF, 0x3B, 0x30), // Red
            ColorHelper.FromArgb(0xFF, 0xFF, 0xCC, 0x00), // Yellow
            ColorHelper.FromArgb(0xFF, 0x25, 0xD3, 0x66), // Green
            ColorHelper.FromArgb(0xFF, 0x0A, 0x84, 0xFF), // Blue
            ColorHelper.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), // White
            ColorHelper.FromArgb(0xFF, 0x11, 0x11, 0x11), // Black
        ];
        int penColorIndex = 0;
        string markupTool = "draw"; // "draw", "highlight", "blur", "crop"
        bool editing = false;

        ToggleButton MakeToolBtn(string glyph, string label)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13 });
            content.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var tb = new ToggleButton
            {
                Content = content,
                Height = 32,
                MinHeight = 32,
                Padding = new Thickness(11, 0, 11, 0),
                CornerRadius = new CornerRadius(16),
            };
            ToolTipService.SetToolTip(tb, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tb, label);
            return tb;
        }

        ToggleButton drawToolBtn = MakeToolBtn("\uE76D", Strings.T("Draw"));
        ToggleButton highlightToolBtn = MakeToolBtn("\uE7E6", Strings.T("Highlight"));
        ToggleButton blurToolBtn = MakeToolBtn("\uE7B3", Strings.T("Blur / Redact"));
        ToggleButton cropToolBtn = MakeToolBtn("\uE7A8", Strings.T("Crop"));
        drawToolBtn.IsChecked = true;

        var swatchPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        var swatchBorders = new List<Border>();
        void UpdateSwatchSelection()
        {
            for (int i = 0; i < swatchBorders.Count; i++)
            {
                bool active = i == penColorIndex;
                swatchBorders[i].BorderThickness = new Thickness(active ? 2.5 : 1);
                swatchBorders[i].BorderBrush = active
                    ? Res<Brush>("AccentFillColorDefaultBrush")
                    : Res<Brush>("TextFillColorSecondaryBrush");
            }
        }
        for (int i = 0; i < penPalette.Length; i++)
        {
            int idx = i;
            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(penPalette[i]),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Cursors.Clickable(swatch);
            swatch.Tapped += (_, _) =>
            {
                penColorIndex = idx;
                UpdateSwatchSelection();
            };
            swatchBorders.Add(swatch);
            swatchPanel.Children.Add(swatch);
        }
        UpdateSwatchSelection();

        var undoBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE7A7", FontSize = 13 },
            Width = 32,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            IsEnabled = false,
        };
        ToolTipService.SetToolTip(undoBtn, Strings.T("Undo"));

        var cancelEditBtn = new Button
        {
            Content = Strings.T("Cancel"),
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
        };

        var applyEditBtn = new Button
        {
            Content = Strings.T("Apply"),
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(16),
            Style = Res<Style>("AccentButtonStyle"),
        };

        var leftTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        leftTools.Children.Add(drawToolBtn);
        leftTools.Children.Add(highlightToolBtn);
        leftTools.Children.Add(blurToolBtn);
        leftTools.Children.Add(cropToolBtn);

        var swatchPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 14),
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(18),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = swatchPanel,
        };
        swatchPanel.Margin = new Thickness(0);

        var rightTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        rightTools.Children.Add(undoBtn);
        rightTools.Children.Add(cancelEditBtn);
        rightTools.Children.Add(applyEditBtn);

        var markupBar = new Grid { Visibility = Visibility.Collapsed, ColumnSpacing = 12 };
        markupBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        markupBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        markupBar.Children.Add(leftTools);
        Grid.SetColumn(rightTools, 1);
        markupBar.Children.Add(rightTools);

        // --- Row 0: Video Trim / Edit toolbar ---
        bool videoEditing = false;
        var videoMuteIcon = new FontIcon { Glyph = "\uE767", FontSize = 13 };
        var videoMuteContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        videoMuteContent.Children.Add(videoMuteIcon);
        videoMuteContent.Children.Add(new TextBlock { Text = Strings.T("Mute"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var videoMuteToggle = new ToggleButton
        {
            Content = videoMuteContent,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = new CornerRadius(16),
        };
        ToolTipService.SetToolTip(videoMuteToggle, Strings.T("Mute audio"));

        var videoGifToggle = new ToggleButton
        {
            Content = new TextBlock
            {
                Text = Strings.T("GIF"),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
        };
        ToolTipService.SetToolTip(videoGifToggle, Strings.T("Send as silent looping GIF (up to 6s)"));

        var videoRotateBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE7AD", FontSize = 13 },
            Width = 32,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
        };
        ToolTipService.SetToolTip(videoRotateBtn, Strings.T("Rotate 90°"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoRotateBtn, Strings.T("Rotate 90°"));

        var videoResetContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        videoResetContent.Children.Add(new FontIcon { Glyph = "\uE72C", FontSize = 13 });
        videoResetContent.Children.Add(new TextBlock { Text = Strings.T("Reset"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var videoResetBtn = new Button
        {
            Content = videoResetContent,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = new CornerRadius(16),
        };
        ToolTipService.SetToolTip(videoResetBtn, Strings.T("Reset video edits"));

        var videoRenderRing = new ProgressRing
        {
            Width = 18,
            Height = 18,
            IsActive = false,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var videoRenderStatus = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        var cancelVideoEditBtn = new Button
        {
            Content = Strings.T("Cancel"),
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
        };
        var applyVideoEditBtn = new Button
        {
            Content = Strings.T("Apply"),
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(16),
            Style = Res<Style>("AccentButtonStyle"),
        };

        var videoLeftTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        videoLeftTools.Children.Add(videoMuteToggle);
        videoLeftTools.Children.Add(videoGifToggle);
        videoLeftTools.Children.Add(videoRotateBtn);
        videoLeftTools.Children.Add(videoResetBtn);

        var videoRightTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        videoRightTools.Children.Add(videoRenderRing);
        videoRightTools.Children.Add(videoRenderStatus);
        videoRightTools.Children.Add(cancelVideoEditBtn);
        videoRightTools.Children.Add(applyVideoEditBtn);

        var videoEditBar = new Grid { Visibility = Visibility.Collapsed, ColumnSpacing = 12 };
        videoEditBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        videoEditBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        videoEditBar.Children.Add(videoLeftTools);
        Grid.SetColumn(videoRightTools, 1);
        videoEditBar.Children.Add(videoRightTools);

        var headerHost = new Grid();
        headerHost.Children.Add(topBar);
        headerHost.Children.Add(markupBar);
        headerHost.Children.Add(videoEditBar);

        var headerBorder = new Border
        {
            Padding = new Thickness(16, 10, 16, 10),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerHost,
        };

        // --- Row 1: Full-height responsive preview & markup workspace ---
        var previewImage = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var draftPlayer = new MediaPlayer { AutoPlay = false };
        draftPlayer.CommandManager.IsEnabled = false;
        MediaSource? draftMediaSource = null;
        string loadedVideoPath = "";
        var videoRotateTransform = new CompositeTransform();
        var videoElement = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = videoRotateTransform,
            Visibility = Visibility.Collapsed,
        };
        videoElement.SetMediaPlayer(draftPlayer);

        var videoPlayOverlayIcon = new FontIcon
        {
            Glyph = "\uE768",
            FontSize = 22,
            Foreground = new SolidColorBrush(Colors.White),
            Margin = new Thickness(3, 0, 0, 0),
        };
        var videoPlayOverlay = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(28),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xB8, 0x00, 0x00, 0x00)),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = videoPlayOverlayIcon,
        };
        var videoClickSurface = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        Cursors.Clickable(videoClickSurface);

        var markupCanvas = new Canvas
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        var docCard = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(32) };
        docCard.Children.Add(new FontIcon { Glyph = "\uE8A5", FontSize = 56, HorizontalAlignment = HorizontalAlignment.Center });
        var docName = new TextBlock { Style = Res<Style>("SubtitleTextBlockStyle"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
        var docSize = new TextBlock { Style = Res<Style>("BodyTextBlockStyle"), Foreground = Res<Brush>("TextFillColorSecondaryBrush"), HorizontalAlignment = HorizontalAlignment.Center };
        docCard.Children.Add(docName);
        docCard.Children.Add(docSize);

        var pdfImage = new Image { Stretch = Stretch.Uniform };
        var pdfPagePillText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res<Brush>("TextFillColorPrimaryBrush"),
        };
        var pdfPagePill = new Border
        {
            Margin = new Thickness(10),
            Padding = new Thickness(8, 3, 8, 4),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = pdfPagePillText,
        };
        var pdfInner = new Grid();
        pdfInner.Children.Add(pdfImage);
        pdfInner.Children.Add(pdfPagePill);
        var pdfCard = new Border
        {
            Margin = new Thickness(24),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Translation = new System.Numerics.Vector3(0, 0, 32),
            Shadow = new ThemeShadow(),
            Visibility = Visibility.Collapsed,
            Child = pdfInner,
        };

        // A video's own controls, floating over its foot as in the media
        // viewer: play, where it is, a seek bar, its length, and sound (for
        // listening here only: what is sent keeps its sound unless muted).
        var videoBarPlayIcon = new FontIcon { Glyph = "\uE768", FontSize = 13 };
        var videoBarPlayBtn = new Button
        {
            Content = videoBarPlayIcon,
            Width = 32,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            Style = Res<Style>("AccentButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(videoBarPlayBtn, Strings.T("Play"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoBarPlayBtn, Strings.T("Play"));
        var videoBarElapsed = new TextBlock
        {
            Text = "0:00",
            Style = Res<Style>("CaptionTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            MinWidth = 32,
        };
        var videoBarSeek = new Slider
        {
            Minimum = 0,
            Maximum = 1000,
            // The arrow keys step 2% of the video; Page Up and Down, 10%.
            SmallChange = 20,
            LargeChange = 100,
            IsThumbToolTipEnabled = false,
            IsEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoBarSeek, Strings.T("Video position"));
        var videoBarTotal = new TextBlock
        {
            Text = "0:00",
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 32,
        };
        var videoBarSoundIcon = new FontIcon { Glyph = "\uE767", FontSize = 15 };
        var videoBarSoundBtn = new Button
        {
            Content = videoBarSoundIcon,
            Width = 32,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        // In its place when the video is sent muted or as a GIF: nothing to
        // hear, and its tooltip says why (a disabled button shows none).
        var videoBarSilentMark = new Border
        {
            Width = 32,
            Height = 32,
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = new FontIcon
            {
                Glyph = "\uE74F",
                FontSize = 15,
                Foreground = Res<Brush>("TextFillColorTertiaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var videoBarRow = new Grid { ColumnSpacing = 6 };
        videoBarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        videoBarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        videoBarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        videoBarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        videoBarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        videoBarRow.Children.Add(videoBarPlayBtn);
        Grid.SetColumn(videoBarElapsed, 1);
        videoBarRow.Children.Add(videoBarElapsed);
        Grid.SetColumn(videoBarSeek, 2);
        videoBarRow.Children.Add(videoBarSeek);
        Grid.SetColumn(videoBarTotal, 3);
        videoBarRow.Children.Add(videoBarTotal);
        Grid.SetColumn(videoBarSoundBtn, 4);
        videoBarRow.Children.Add(videoBarSoundBtn);
        Grid.SetColumn(videoBarSilentMark, 4);
        videoBarRow.Children.Add(videoBarSilentMark);
        var videoBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 12),
            Padding = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(12),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = videoBarRow,
        };
        videoBar.Tapped += (_, args) => args.Handled = true;

        // The time under the pointer, over the seek bar.
        var seekTipText = new TextBlock { Style = Res<Style>("CaptionTextBlockStyle") };
        var seekTipCard = new Border
        {
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(4),
            Background = Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = seekTipText,
        };
        var seekTip = new Popup { Child = seekTipCard, IsHitTestVisible = false };

        var voBadgeContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        voBadgeContent.Children.Add(new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "1",
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0),
            },
        });
        voBadgeContent.Children.Add(new TextBlock
        {
            Text = Strings.T("View once"),
            Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var voBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(14),
            Height = 28,
            Padding = new Thickness(10, 0, 12, 0),
            CornerRadius = new CornerRadius(14),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            Visibility = Visibility.Collapsed,
            Child = voBadgeContent,
        };

        var prevBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE76B", FontSize = 15 },
            Width = 38,
            Height = 38,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(19),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        var nextBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE76C", FontSize = 15 },
            Width = 38,
            Height = 38,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(19),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };

        var previewHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        previewHost.Children.Add(previewImage);
        previewHost.Children.Add(videoElement);
        previewHost.Children.Add(videoClickSurface);
        previewHost.Children.Add(videoPlayOverlay);
        previewHost.Children.Add(markupCanvas);
        previewHost.Children.Add(swatchPill);
        previewHost.Children.Add(docCard);
        previewHost.Children.Add(pdfCard);
        previewHost.Children.Add(videoBar);
        previewHost.Children.Add(voBadge);
        previewHost.Children.Add(prevBtn);
        previewHost.Children.Add(nextBtn);

        // RenderTransform rotation doesn't affect layout, so a quarter-turned
        // video would overflow the preview; scale it to fit the rotated box.
        int videoRotationAngle = 0;
        void ApplyVideoRotation(int angle)
        {
            videoRotationAngle = ((angle % 360) + 360) % 360;
            videoRotateTransform.Rotation = videoRotationAngle;
            double scale = 1;
            if (videoRotationAngle is 90 or 270 && selected >= 0 && selected < drafts.Count)
            {
                MediaDraft item = drafts[selected];
                double hostW = previewHost.ActualWidth;
                double hostH = previewHost.ActualHeight;
                if (item.OriginalWidth > 0 && item.OriginalHeight > 0 && hostW > 0 && hostH > 0)
                {
                    double fit = Math.Min(hostW / item.OriginalWidth, hostH / item.OriginalHeight);
                    double shownW = item.OriginalWidth * fit;
                    double shownH = item.OriginalHeight * fit;
                    scale = Math.Min(hostW / shownH, hostH / shownW);
                }
            }
            videoRotateTransform.ScaleX = scale;
            videoRotateTransform.ScaleY = scale;
        }
        previewHost.SizeChanged += (_, _) => ApplyVideoRotation(videoRotationAngle);

        var previewFrame = new Border
        {
            Margin = new Thickness(24, 16, 24, 16),
            CornerRadius = new CornerRadius(12),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush") ?? Res<Brush>("SubtleFillColorSecondaryBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = previewHost,
        };

        // --- Row 2: Bottom caption + Send button + centered filmstrip dock ---
        var caption = new TextBox
        {
            PlaceholderText = Strings.T("Add a caption"),
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 38,
            MaxHeight = 96,
            AcceptsReturn = true,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var sendLabel = new TextBlock
        {
            Text = Strings.T("Send"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var sendContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        sendContent.Children.Add(sendLabel);
        sendContent.Children.Add(new FontIcon { Glyph = "\uE724", FontSize = 14 });
        var sendBtn = new Button
        {
            Content = sendContent,
            Height = 38,
            MinHeight = 38,
            Padding = new Thickness(18, 0, 18, 0),
            CornerRadius = new CornerRadius(8),
            Style = Res<Style>("AccentButtonStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        sendBtn.Click += (_, _) =>
        {
            if (drafts.Count > 0 && !reencoding && !editing && !videoEditing)
            {
                Finish(true);
            }
        };

        var emojiBtn = new Button
        {
            Content = PanelIcons.Make(PanelIcons.Smile, 18),
            Width = 38,
            Height = 38,
            MinHeight = 38,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            AllowFocusOnInteraction = false,
        };
        ToolTipService.SetToolTip(emojiBtn, Strings.T("Emoji"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(emojiBtn, Strings.T("Emoji"));
        Cursors.Clickable(emojiBtn);
        emojiBtn.Click += (_, _) => OpenEmojiPickerFor(emojiBtn, caption);

        var captionRow = new Grid { ColumnSpacing = 8 };
        captionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        captionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        captionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        captionRow.Children.Add(emojiBtn);
        Grid.SetColumn(caption, 1);
        captionRow.Children.Add(caption);
        Grid.SetColumn(sendBtn, 2);
        captionRow.Children.Add(sendBtn);

        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var stripScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = strip,
        };

        var bottomInner = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        bottomInner.Children.Add(captionRow);
        bottomInner.Children.Add(stripScroll);

        var bottomDock = new Border
        {
            Padding = new Thickness(24, 12, 24, 14),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = bottomInner,
        };

        // --- Row 2 (Video Trim Mode): Filmstrip timeline with draggable trim handles ---
        var trimPlayIcon = new FontIcon { Glyph = "\uE768", FontSize = 13 };
        var trimPlayBtn = new Button
        {
            Content = trimPlayIcon,
            Width = 32,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(trimPlayBtn, Strings.T("Play"));

        var trimRangeText = new TextBlock
        {
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var trimMetaText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var trimHeaderRow = new Grid { ColumnSpacing = 10 };
        trimHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        trimHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trimHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        trimHeaderRow.Children.Add(trimPlayBtn);
        Grid.SetColumn(trimRangeText, 1);
        trimHeaderRow.Children.Add(trimRangeText);
        Grid.SetColumn(trimMetaText, 2);
        trimHeaderRow.Children.Add(trimMetaText);

        var filmstripGrid = new Grid { Height = 52 };
        var filmstripBorder = new Border
        {
            Height = 52,
            CornerRadius = new CornerRadius(6),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush") ?? Res<Brush>("SubtleFillColorSecondaryBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(14, 0, 14, 0), // Matches the trim handle width.
            Child = filmstripGrid,
        };
        var trimOverlay = new Canvas
        {
            Height = 52,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        Cursors.Clickable(trimOverlay);
        ToolTipService.SetToolTip(trimRangeText, Strings.T("Drag the handles to trim. Keys: Space play, ←/→ step, I/O set start/end"));
        var trimTimeline = new Grid { Height = 52 };
        trimTimeline.Children.Add(filmstripBorder);
        trimTimeline.Children.Add(trimOverlay);

        var trimDockInner = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        trimDockInner.Children.Add(trimHeaderRow);
        trimDockInner.Children.Add(trimTimeline);

        var videoTrimDock = new Border
        {
            Padding = new Thickness(24, 12, 24, 16),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = trimDockInner,
        };

        // --- "@" mention suggestions above the caption bar (groups only) ---
        if (chat.IsGroup && !_mentionMembers.ContainsKey(chat.Id) && _mentionAsked.Add(chat.Id))
        {
            Engine.MentionMembers(chat.Id);
        }
        var mentionFound = new List<(string Id, string Name, string Number)>();
        (int Start, int End)? mentionFor = null;
        int mentionDismissed = -1;

        SuggestList mentionList = null!;
        mentionList = new SuggestList(_ => PickCaptionMention());

        void HideMentionSuggestions()
        {
            mentionList.Hide();
            mentionFor = null;
            mentionFound.Clear();
        }

        void PickCaptionMention()
        {
            if (mentionFor is not (int start, int end)
                || mentionList.Selected >= mentionFound.Count
                || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            (string id, string name, _) = mentionFound[mentionList.Selected];
            string label = name.TrimStart('~');
            string text = caption.Text;
            end = Math.Clamp(end, start, text.Length);
            HideMentionSuggestions();
            List<(string Label, string Id)> picked = drafts[selected].Mentions;
            picked.RemoveAll(mention => mention.Id == id);
            picked.Add((label, id));
            string inserted = "@" + label + " ";
            caption.Text = text[..start] + inserted + text[end..];
            caption.SelectionStart = start + inserted.Length;
            caption.SelectionLength = 0;
            caption.Focus(FocusState.Programmatic);
        }

        void UpdateCaptionMentions()
        {
            if (!chat.IsGroup || syncing || editing || videoEditing || reencoding
                || selected < 0 || selected >= drafts.Count)
            {
                HideMentionSuggestions();
                return;
            }
            string text = caption.Text;
            int caret = caption.SelectionLength == 0 ? caption.SelectionStart : -1;
            (int Start, string Query)? mention = ActiveMention(text, caret);
            if (mention is (int pickedAt, _) && AlreadyPicked(text, pickedAt, drafts[selected].Mentions))
            {
                mention = null;
            }
            if (mentionDismissed >= 0 && mention?.Start != mentionDismissed)
            {
                mentionDismissed = -1;
            }
            if (mention is not (int mentionAt, string who) || mentionAt == mentionDismissed)
            {
                HideMentionSuggestions();
                return;
            }
            List<(string Id, string Name, string Number)>? people = MatchMentionMembers(chat, who);
            if (people is null || people.Count == 0)
            {
                HideMentionSuggestions();
                return;
            }
            mentionFound = people;
            mentionFor = (mentionAt, caret);
            mentionList.Show("people", people.ConvertAll(person => person.Id), at => MentionRow(chat, people[at], who), caption, mentionAt);
        }

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(headerBorder);
        Grid.SetRow(previewFrame, 1);
        layout.Children.Add(previewFrame);
        Grid.SetRow(mentionList.Card, 1);
        Canvas.SetZIndex(mentionList.Card, 60);
        layout.Children.Add(mentionList.Card);
        Grid.SetRow(bottomDock, 2);
        layout.Children.Add(bottomDock);
        Grid.SetRow(videoTrimDock, 2);
        layout.Children.Add(videoTrimDock);

        // Transparent over ChatColumn so the Window's real Windows 11 Mica
        // backdrop shines cleanly through (ConversationView is hidden via
        // Opacity=0 while open so nothing bleeds through).
        var overlay = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(8, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = layout,
        };

        // Markup session state
        var editStrokes = new List<MarkupStroke>();
        var editBlurs = new List<MarkupRect>();
        MarkupRect? editCrop = null;
        var undoOrder = new Stack<string>(); // "stroke", "blur", "crop"
        var activeStrokePoints = new List<MarkupPoint>();
        XamlShapes.Polyline? activePolyline = null;
        XamlShapes.Rectangle? activeBox = null;
        (double X, double Y)? dragOrigin = null;

        (double Left, double Top, double Width, double Height) CurrentFit()
        {
            MediaDraft item = drafts[selected];
            return PhotoMarkup.FittedImageRect(
                previewHost.ActualWidth > 0 ? previewHost.ActualWidth : 640,
                previewHost.ActualHeight > 0 ? previewHost.ActualHeight : 480,
                (int)item.Width, (int)item.Height);
        }

        void RedrawMarkupCanvas()
        {
            markupCanvas.Children.Clear();
            if (!editing || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            (double left, double top, double fw, double fh) = CurrentFit();
            double longSide = Math.Max(fw, fh);

            foreach (MarkupRect blur in editBlurs)
            {
                var r = new XamlShapes.Rectangle
                {
                    Width = blur.W * fw,
                    Height = blur.H * fh,
                    Fill = new SolidColorBrush(ColorHelper.FromArgb(0xB8, 0x20, 0x20, 0x20)),
                    Stroke = new SolidColorBrush(ColorHelper.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                };
                Canvas.SetLeft(r, left + blur.X * fw);
                Canvas.SetTop(r, top + blur.Y * fh);
                markupCanvas.Children.Add(r);
            }

            foreach (MarkupStroke s in editStrokes)
            {
                var poly = new XamlShapes.Polyline
                {
                    Stroke = new SolidColorBrush(ColorHelper.FromArgb(s.A, s.R, s.G, s.B)),
                    StrokeThickness = Math.Max(2, s.ThicknessRatio * longSide),
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                foreach (MarkupPoint pt in s.Points)
                {
                    poly.Points.Add(new Windows.Foundation.Point(left + pt.X * fw, top + pt.Y * fh));
                }
                markupCanvas.Children.Add(poly);
            }

            if (editCrop is MarkupRect c)
            {
                double cx = left + c.X * fw;
                double cy = top + c.Y * fh;
                double cw = c.W * fw;
                double ch = c.H * fh;
                var scrim = new SolidColorBrush(ColorHelper.FromArgb(0x99, 0x00, 0x00, 0x00));
                void AddShade(double sx, double sy, double sw, double sh)
                {
                    if (sw <= 0 || sh <= 0) return;
                    var shade = new XamlShapes.Rectangle { Width = sw, Height = sh, Fill = scrim };
                    Canvas.SetLeft(shade, sx);
                    Canvas.SetTop(shade, sy);
                    markupCanvas.Children.Add(shade);
                }
                AddShade(left, top, fw, cy - top);
                AddShade(left, cy + ch, fw, (top + fh) - (cy + ch));
                AddShade(left, cy, cx - left, ch);
                AddShade(cx + cw, cy, (left + fw) - (cx + cw), ch);

                var frame = new XamlShapes.Rectangle
                {
                    Width = cw,
                    Height = ch,
                    Stroke = new SolidColorBrush(Colors.White),
                    StrokeThickness = 2,
                };
                Canvas.SetLeft(frame, cx);
                Canvas.SetTop(frame, cy);
                markupCanvas.Children.Add(frame);
            }

            undoBtn.IsEnabled = undoOrder.Count > 0;
        }

        previewHost.SizeChanged += (_, _) =>
        {
            if (editing)
            {
                RedrawMarkupCanvas();
            }
        };

        void SelectTool(string tool)
        {
            markupTool = tool;
            drawToolBtn.IsChecked = tool == "draw";
            highlightToolBtn.IsChecked = tool == "highlight";
            blurToolBtn.IsChecked = tool == "blur";
            cropToolBtn.IsChecked = tool == "crop";
            swatchPill.Visibility = editing && tool == "draw" ? Visibility.Visible : Visibility.Collapsed;
        }

        drawToolBtn.Click += (_, _) => SelectTool("draw");
        highlightToolBtn.Click += (_, _) => SelectTool("highlight");
        blurToolBtn.Click += (_, _) => SelectTool("blur");
        cropToolBtn.Click += (_, _) => SelectTool("crop");
        undoBtn.Click += (_, _) =>
        {
            if (undoOrder.Count == 0) return;
            string kind = undoOrder.Pop();
            if (kind == "stroke" && editStrokes.Count > 0) editStrokes.RemoveAt(editStrokes.Count - 1);
            else if (kind == "blur" && editBlurs.Count > 0) editBlurs.RemoveAt(editBlurs.Count - 1);
            else if (kind == "crop") editCrop = null;
            RedrawMarkupCanvas();
        };

        markupCanvas.PointerPressed += (_, args) =>
        {
            if (!editing || selected < 0 || selected >= drafts.Count) return;
            Windows.Foundation.Point p = args.GetCurrentPoint(markupCanvas).Position;
            (double left, double top, double fw, double fh) = CurrentFit();
            if (p.X < left || p.X > left + fw || p.Y < top || p.Y > top + fh) return;

            markupCanvas.CapturePointer(args.Pointer);
            double nx = Math.Clamp((p.X - left) / fw, 0, 1);
            double ny = Math.Clamp((p.Y - top) / fh, 0, 1);
            dragOrigin = (nx, ny);

            if (markupTool is "draw" or "highlight")
            {
                activeStrokePoints = [new MarkupPoint(nx, ny)];
                Windows.UI.Color col = markupTool == "highlight"
                    ? ColorHelper.FromArgb(0x78, 0xFF, 0xEE, 0x32)
                    : penPalette[penColorIndex];
                double thickRatio = markupTool == "highlight" ? 0.036 : 0.011;
                activePolyline = new XamlShapes.Polyline
                {
                    Stroke = new SolidColorBrush(col),
                    StrokeThickness = Math.Max(2, thickRatio * Math.Max(fw, fh)),
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                activePolyline.Points.Add(new Windows.Foundation.Point(left + nx * fw, top + ny * fh));
                markupCanvas.Children.Add(activePolyline);
            }
            else
            {
                activeBox = new XamlShapes.Rectangle
                {
                    Width = 0,
                    Height = 0,
                    Fill = markupTool == "blur"
                        ? new SolidColorBrush(ColorHelper.FromArgb(0xB8, 0x20, 0x20, 0x20))
                        : new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                    Stroke = new SolidColorBrush(Colors.White),
                    StrokeThickness = markupTool == "crop" ? 2 : 1,
                };
                Canvas.SetLeft(activeBox, left + nx * fw);
                Canvas.SetTop(activeBox, top + ny * fh);
                markupCanvas.Children.Add(activeBox);
            }
            args.Handled = true;
        };

        markupCanvas.PointerMoved += (_, args) =>
        {
            if (!editing || dragOrigin is null) return;
            Windows.Foundation.Point p = args.GetCurrentPoint(markupCanvas).Position;
            (double left, double top, double fw, double fh) = CurrentFit();
            double nx = Math.Clamp((p.X - left) / fw, 0, 1);
            double ny = Math.Clamp((p.Y - top) / fh, 0, 1);

            if (activePolyline is not null)
            {
                activeStrokePoints.Add(new MarkupPoint(nx, ny));
                activePolyline.Points.Add(new Windows.Foundation.Point(left + nx * fw, top + ny * fh));
            }
            else if (activeBox is not null)
            {
                double x0 = Math.Min(dragOrigin.Value.X, nx);
                double y0 = Math.Min(dragOrigin.Value.Y, ny);
                double w = Math.Abs(nx - dragOrigin.Value.X);
                double h = Math.Abs(ny - dragOrigin.Value.Y);
                Canvas.SetLeft(activeBox, left + x0 * fw);
                Canvas.SetTop(activeBox, top + y0 * fh);
                activeBox.Width = w * fw;
                activeBox.Height = h * fh;
            }
            args.Handled = true;
        };

        markupCanvas.PointerReleased += (_, args) =>
        {
            if (!editing || dragOrigin is null) return;
            Windows.Foundation.Point p = args.GetCurrentPoint(markupCanvas).Position;
            (double left, double top, double fw, double fh) = CurrentFit();
            double nx = Math.Clamp((p.X - left) / fw, 0, 1);
            double ny = Math.Clamp((p.Y - top) / fh, 0, 1);
            markupCanvas.ReleasePointerCapture(args.Pointer);

            if (activePolyline is not null && activeStrokePoints.Count > 0)
            {
                Windows.UI.Color col = markupTool == "highlight"
                    ? ColorHelper.FromArgb(0x78, 0xFF, 0xEE, 0x32)
                    : penPalette[penColorIndex];
                double thickRatio = markupTool == "highlight" ? 0.036 : 0.011;
                editStrokes.Add(new MarkupStroke(new List<MarkupPoint>(activeStrokePoints), col.R, col.G, col.B, col.A, thickRatio));
                undoOrder.Push("stroke");
            }
            else if (activeBox is not null)
            {
                double x0 = Math.Min(dragOrigin.Value.X, nx);
                double y0 = Math.Min(dragOrigin.Value.Y, ny);
                double w = Math.Abs(nx - dragOrigin.Value.X);
                double h = Math.Abs(ny - dragOrigin.Value.Y);
                if (w > 0.02 && h > 0.02)
                {
                    if (markupTool == "blur")
                    {
                        editBlurs.Add(new MarkupRect(x0, y0, w, h));
                        undoOrder.Push("blur");
                    }
                    else if (markupTool == "crop")
                    {
                        editCrop = new MarkupRect(x0, y0, w, h);
                        undoOrder.Push("crop");
                    }
                }
            }

            activePolyline = null;
            activeBox = null;
            dragOrigin = null;
            RedrawMarkupCanvas();
            args.Handled = true;
        };

        // --- Video preview & Trim editor state ---
        double trimStart = 0;
        double trimEnd = 0;
        double trimTotal = 0;
        double trimPlayhead = 0;
        bool trimMuted = false;
        bool trimAsGif = false;
        int trimRotation = 0;
        string trimDragMode = ""; // "start", "end", "playhead", ""
        long lastSeekTick = 0;
        bool videoPlaying = false;
        CancellationTokenSource? filmstripCts = null;
        CancellationTokenSource? videoRenderCts = null;

        DispatcherTimer? videoTickTimer = null;
        void UpdatePlayButtons()
        {
            if (videoTickTimer is not null && videoTickTimer.IsEnabled != videoPlaying)
            {
                if (videoPlaying)
                {
                    videoTickTimer.Start();
                }
                else
                {
                    videoTickTimer.Stop();
                }
            }
            videoPlayOverlay.Visibility = !editing && !reencoding && selected >= 0 && selected < drafts.Count
                && drafts[selected].Kind == "video" && !videoPlaying
                ? Visibility.Visible
                : Visibility.Collapsed;
            trimPlayIcon.Glyph = videoPlaying ? "\uE769" : "\uE768";
            ToolTipService.SetToolTip(trimPlayBtn, videoPlaying ? Strings.T("Pause") : Strings.T("Play"));
            SyncVideoBarTime();
            SyncVideoBarState();
            ShowVideoBar();
        }

        bool videoOpened = false;
        double? pendingVideoSeek = null;

        // --- Motion: Fluent's decelerate curve in, a quicker accelerate out.
        // Each element runs one glide at a time; it ends at the values set
        // here, so nothing is left held by an animation.
        bool motion = _uiSettings.AnimationsEnabled;
        var glides = new Dictionary<UIElement, Storyboard>();
        void Glide(UIElement element, double fromOpacity, double toOpacity, double fromY, double toY, int milliseconds, bool decelerate = true)
        {
            if (glides.Remove(element, out Storyboard? running))
            {
                running.Stop();
            }
            if (element.RenderTransform is not TranslateTransform move)
            {
                move = new TranslateTransform();
                element.RenderTransform = move;
            }
            element.Opacity = toOpacity;
            move.Y = toY;
            if (!motion)
            {
                return;
            }
            EasingFunctionBase ease = decelerate
                ? new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 }
                : new CubicEase { EasingMode = EasingMode.EaseIn };
            var story = new Storyboard();
            if (Math.Abs(fromOpacity - toOpacity) > 0.001)
            {
                var fade = new DoubleAnimation
                {
                    From = fromOpacity,
                    To = toOpacity,
                    Duration = TimeSpan.FromMilliseconds(milliseconds),
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop,
                };
                Storyboard.SetTarget(fade, element);
                Storyboard.SetTargetProperty(fade, "Opacity");
                story.Children.Add(fade);
            }
            if (Math.Abs(fromY - toY) > 0.5)
            {
                var slide = new DoubleAnimation
                {
                    From = fromY,
                    To = toY,
                    Duration = TimeSpan.FromMilliseconds(milliseconds),
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop,
                };
                Storyboard.SetTarget(slide, move);
                Storyboard.SetTargetProperty(slide, "Y");
                story.Children.Add(slide);
            }
            if (story.Children.Count == 0)
            {
                return;
            }
            story.Completed += (_, _) =>
            {
                if (glides.TryGetValue(element, out Storyboard? current) && ReferenceEquals(current, story))
                {
                    glides.Remove(element);
                }
            };
            glides[element] = story;
            story.Begin();
        }

        // --- The preview's video bar ---
        bool previewMuted = false; // For listening here: what is sent keeps its sound.
        bool videoBarScrubbing = false;
        bool videoBarSyncing = false;
        bool videoBarHovered = false;
        Windows.Foundation.Point? lastPreviewPointer = null;

        bool PlaysSilent(MediaDraft item) => videoEditing
            ? trimMuted || trimAsGif
            : item.Muted || item.AsGif || previewMuted;

        TimeSpan PreviewLength()
        {
            TimeSpan length = TimeSpan.Zero;
            if (videoOpened)
            {
                try
                {
                    length = draftPlayer.PlaybackSession.NaturalDuration;
                }
                catch (Exception)
                {
                }
            }
            if (length <= TimeSpan.Zero && selected >= 0 && selected < drafts.Count)
            {
                length = TimeSpan.FromSeconds(drafts[selected].Duration);
            }
            return length;
        }

        void SyncVideoBarTime()
        {
            if (videoBar.Visibility != Visibility.Visible)
            {
                return;
            }
            TimeSpan length = PreviewLength();
            videoBarTotal.Text = FormatMediaTime(length);
            videoBarSeek.IsEnabled = videoOpened && length > TimeSpan.Zero;
            if (videoBarScrubbing)
            {
                return; // The bar shows where the thumb is, not the player.
            }
            TimeSpan at = TimeSpan.Zero;
            if (videoOpened)
            {
                try
                {
                    at = draftPlayer.PlaybackSession.Position;
                }
                catch (Exception)
                {
                }
            }
            if (length > TimeSpan.Zero && at > length)
            {
                at = length;
            }
            videoBarElapsed.Text = FormatMediaTime(at);
            videoBarSyncing = true;
            videoBarSeek.Value = length > TimeSpan.Zero ? Math.Clamp(at / length * 1000, 0, 1000) : 0;
            videoBarSyncing = false;
        }

        void SyncVideoBarState()
        {
            if (videoBar.Visibility != Visibility.Visible || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            MediaDraft item = drafts[selected];
            string playTip = Strings.T(videoPlaying ? "Pause" : "Play");
            videoBarPlayIcon.Glyph = videoPlaying ? "\uE769" : "\uE768";
            ToolTipService.SetToolTip(videoBarPlayBtn, playTip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoBarPlayBtn, playTip);

            bool sentSilent = item.Muted || item.AsGif;
            videoBarSoundBtn.Visibility = sentSilent ? Visibility.Collapsed : Visibility.Visible;
            videoBarSilentMark.Visibility = sentSilent ? Visibility.Visible : Visibility.Collapsed;
            if (sentSilent)
            {
                string why = Strings.T(item.AsGif ? "A GIF is sent without sound" : "This video is sent without sound");
                ToolTipService.SetToolTip(videoBarSilentMark, why);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoBarSilentMark, why);
            }
            else
            {
                string soundTip = Strings.T(previewMuted ? "Unmute" : "Mute");
                videoBarSoundIcon.Glyph = previewMuted ? "\uE74F" : "\uE767";
                ToolTipService.SetToolTip(videoBarSoundBtn, soundTip);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(videoBarSoundBtn, soundTip);
            }
        }

        // As wide as the picture it sits on (within reason), so it reads as
        // part of the video rather than of the frame around it.
        void FitVideoBar()
        {
            double hostW = previewHost.ActualWidth;
            double hostH = previewHost.ActualHeight;
            if (hostW <= 0 || hostH <= 0 || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            MediaDraft item = drafts[selected];
            double shownW = hostW;
            if (item.Width > 0 && item.Height > 0)
            {
                shownW = item.Width * Math.Min(hostW / item.Width, hostH / item.Height);
            }
            videoBar.Width = Math.Round(Math.Min(Math.Max(0, hostW - 24), Math.Clamp(shownW - 24, 320, 640)));
        }
        previewHost.SizeChanged += (_, _) => FitVideoBar();

        // While a video plays, its bar steps aside after a moment without the
        // pointer moving, as in the media viewer; paused, it stays.
        var videoBarIdle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        void ScheduleVideoBarHide(int milliseconds = 1800)
        {
            videoBarIdle.Stop();
            if (videoPlaying && !videoBarHovered && !videoBarScrubbing && videoBar.Visibility == Visibility.Visible)
            {
                videoBarIdle.Interval = TimeSpan.FromMilliseconds(milliseconds);
                videoBarIdle.Start();
            }
        }
        void ShowVideoBar()
        {
            if (videoBar.Visibility != Visibility.Visible)
            {
                videoBarIdle.Stop();
                return;
            }
            videoBar.IsHitTestVisible = true;
            if (videoBar.Opacity < 0.99)
            {
                Glide(videoBar, videoBar.Opacity, 1, 0, 0, 140);
            }
            ScheduleVideoBarHide();
        }
        videoBarIdle.Tick += (_, _) =>
        {
            videoBarIdle.Stop();
            if (videoPlaying && !videoBarHovered && !videoBarScrubbing && videoBar.Visibility == Visibility.Visible)
            {
                videoBar.IsHitTestVisible = false;
                seekTip.IsOpen = false;
                Glide(videoBar, videoBar.Opacity, 0, 0, 0, 220, decelerate: false);
            }
        };
        previewHost.PointerMoved += (_, args) =>
        {
            // The seek bar moving under a still pointer raises moves too.
            Windows.Foundation.Point at = args.GetCurrentPoint(previewHost).Position;
            if (lastPreviewPointer is Windows.Foundation.Point before
                && Math.Abs(at.X - before.X) < 2
                && Math.Abs(at.Y - before.Y) < 2)
            {
                return;
            }
            lastPreviewPointer = at;
            ShowVideoBar();
        };
        previewHost.PointerExited += (_, _) =>
        {
            lastPreviewPointer = null;
            ScheduleVideoBarHide(400);
        };
        videoBar.PointerEntered += (_, _) =>
        {
            videoBarHovered = true;
            ShowVideoBar();
        };
        videoBar.PointerExited += (_, _) =>
        {
            videoBarHovered = false;
            ScheduleVideoBarHide();
        };

        void SeekPreviewTo(double fraction, bool immediate)
        {
            TimeSpan length = PreviewLength();
            if (!videoOpened || length <= TimeSpan.Zero)
            {
                return;
            }
            double seconds = length.TotalSeconds * Math.Clamp(fraction, 0, 1);
            videoBarElapsed.Text = FormatMediaTime(TimeSpan.FromSeconds(seconds));
            SeekVideoThrottled(seconds, immediate);
        }
        videoBarSeek.ValueChanged += (_, args) =>
        {
            if (videoBarSyncing || videoEditing)
            {
                return;
            }
            // Dragging seeks as it goes (throttled); a key or a click, at once.
            SeekPreviewTo(args.NewValue / 1000, immediate: !videoBarScrubbing);
            ShowVideoBar();
        };
        void EndVideoBarScrub()
        {
            if (!videoBarScrubbing)
            {
                return;
            }
            videoBarScrubbing = false;
            SeekPreviewTo(videoBarSeek.Value / 1000, immediate: true);
            ScheduleVideoBarHide();
        }
        videoBarSeek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            videoBarScrubbing = true;
            videoBarIdle.Stop();
        }), true);
        videoBarSeek.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndVideoBarScrub()), true);
        videoBarSeek.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndVideoBarScrub()), true);
        videoBarSeek.PointerMoved += (_, args) =>
        {
            TimeSpan length = PreviewLength();
            if (length <= TimeSpan.Zero || videoBarSeek.ActualWidth <= 0 || videoBarSeek.XamlRoot is null)
            {
                return;
            }
            double x = Math.Clamp(args.GetCurrentPoint(videoBarSeek).Position.X, 0, videoBarSeek.ActualWidth);
            seekTipText.Text = FormatMediaTime(length * (x / videoBarSeek.ActualWidth));
            seekTipCard.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Windows.Foundation.Point pointer = args.GetCurrentPoint(null).Position;
            Windows.Foundation.Point top = videoBarSeek.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            seekTip.XamlRoot = videoBarSeek.XamlRoot;
            seekTip.HorizontalOffset = pointer.X - seekTipCard.DesiredSize.Width / 2;
            seekTip.VerticalOffset = top.Y - seekTipCard.DesiredSize.Height - 6;
            seekTip.IsOpen = true;
        };
        videoBarSeek.PointerExited += (_, _) => seekTip.IsOpen = false;
        videoBarSeek.PointerCaptureLost += (_, _) => seekTip.IsOpen = false;

        draftPlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (string.IsNullOrEmpty(loadedVideoPath))
            {
                return;
            }
            videoOpened = true;
            if (pendingVideoSeek is double target)
            {
                pendingVideoSeek = null;
                try
                {
                    draftPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, target));
                }
                catch (Exception)
                {
                }
            }
            // The player over its first frame (the same picture), faded in,
            // the picture under it put away once covered: it appeared at once.
            string opened = loadedVideoPath;
            Motion.Fade(videoElement, 1, Motion.Fast, Motion.DecelerateMid, () =>
            {
                if (videoOpened && loadedVideoPath == opened && selected >= 0 && selected < drafts.Count && drafts[selected].Kind == "video")
                {
                    previewImage.Visibility = Visibility.Collapsed;
                }
            });
            SyncVideoBarTime(); // Its real length, and the seek bar can be used.
        });

        void ReleaseVideoPlayer()
        {
            videoPlaying = false;
            videoOpened = false;
            pendingVideoSeek = null;
            Motion.Cancel(videoElement);
            videoElement.Opacity = 0;
            try
            {
                draftPlayer.Pause();
                draftPlayer.Source = null;
            }
            catch (Exception)
            {
            }
            draftMediaSource?.Dispose();
            draftMediaSource = null;
            loadedVideoPath = "";
            UpdatePlayButtons();
        }

        void EnsureVideoLoaded(string path, bool muted, double? seekSec = null)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                ReleaseVideoPlayer();
                return;
            }
            if (!string.Equals(loadedVideoPath, path, StringComparison.OrdinalIgnoreCase))
            {
                ReleaseVideoPlayer();
                try
                {
                    pendingVideoSeek = seekSec;
                    draftMediaSource = MediaSource.CreateFromUri(new Uri(path));
                    draftPlayer.Source = draftMediaSource;
                    loadedVideoPath = path;
                }
                catch (Exception)
                {
                    ReleaseVideoPlayer();
                    return;
                }
            }
            else if (seekSec is double target)
            {
                if (videoOpened)
                {
                    try
                    {
                        draftPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, target));
                    }
                    catch (Exception)
                    {
                    }
                }
                else
                {
                    pendingVideoSeek = target;
                }
            }
            draftPlayer.IsMuted = muted;
        }

        void ToggleVideoPlayback()
        {
            if (reencoding || selected < 0 || selected >= drafts.Count || drafts[selected].Kind != "video")
            {
                return;
            }
            MediaDraft item = drafts[selected];
            string path = videoEditing && item.SourceFile is not null ? item.SourceFile.Path : item.Path;
            bool muted = PlaysSilent(item);
            EnsureVideoLoaded(path, muted);
            if (string.IsNullOrEmpty(loadedVideoPath))
            {
                return;
            }
            try
            {
                if (videoPlaying)
                {
                    draftPlayer.Pause();
                    videoPlaying = false;
                }
                else
                {
                    if (videoEditing)
                    {
                        double pos = draftPlayer.PlaybackSession.Position.TotalSeconds;
                        if (pos < trimStart - 0.05 || pos >= trimEnd - 0.08)
                        {
                            draftPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(trimStart);
                            trimPlayhead = trimStart;
                        }
                    }
                    else
                    {
                        TimeSpan dur = draftPlayer.PlaybackSession.NaturalDuration;
                        if (dur.TotalSeconds > 0 && draftPlayer.PlaybackSession.Position.TotalSeconds >= dur.TotalSeconds - 0.08)
                        {
                            draftPlayer.PlaybackSession.Position = TimeSpan.Zero;
                        }
                    }
                    draftPlayer.IsMuted = muted;
                    draftPlayer.Play();
                    videoPlaying = true;
                }
            }
            catch (Exception)
            {
                videoPlaying = false;
            }
            UpdatePlayButtons();
        }

        void UpdateTrimReadout()
        {
            if (!videoEditing || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            MediaDraft item = drafts[selected];
            double span = Math.Max(0.1, trimEnd - trimStart);
            trimRangeText.Text = $"{VideoEditor.FormatTimePrecise(trimStart)} – {VideoEditor.FormatTimePrecise(trimEnd)}";

            long baseBytes = item.OriginalFileSize > 0 ? item.OriginalFileSize : item.FileSize;
            bool untouched = trimStart <= 0.05 && trimEnd >= trimTotal - 0.05 && !trimMuted && !trimAsGif && trimRotation % 360 == 0;
            long estBytes = untouched
                ? baseBytes // Sent as the original file, no re-encode.
                : VideoEditor.EstimateRenderedBytes(baseBytes, trimTotal, span, item.OriginalWidth, item.OriginalHeight, trimMuted, trimAsGif);

            var parts = new List<string>
            {
                $"{span:0.0}s",
                $"~{Size(estBytes)}",
            };
            if (trimAsGif)
            {
                parts.Add(Strings.T("GIF"));
            }
            else if (trimMuted)
            {
                parts.Add(Strings.T("Muted"));
            }
            if (trimRotation % 360 != 0)
            {
                parts.Add($"{trimRotation}°");
            }
            trimMetaText.Text = string.Join(" · ", parts);

            videoGifToggle.IsEnabled = !reencoding;
            videoGifToggle.IsChecked = trimAsGif;
            videoMuteIcon.Glyph = (trimMuted || trimAsGif) ? "\uE74F" : "\uE767";
            videoMuteToggle.IsChecked = trimMuted || trimAsGif;
            videoMuteToggle.IsEnabled = !reencoding && !trimAsGif;
            videoRotateBtn.IsEnabled = !reencoding;
            videoResetBtn.IsEnabled = !reencoding && (
                trimStart > 0.05
                || trimEnd < trimTotal - 0.05
                || trimMuted
                || trimAsGif
                || trimRotation != 0
                || item.VideoEdited);
            draftPlayer.IsMuted = trimMuted || trimAsGif;
            ApplyVideoRotation(trimRotation);
        }

        // Timeline shapes are created once and only moved on redraw: the
        // overlay is redrawn ~30 times a second while the preview plays.
        const double trimHandleW = 14;
        var trimScrimBrush = new SolidColorBrush(ColorHelper.FromArgb(0xA8, 0x00, 0x00, 0x00));
        Brush trimAccent = Res<Brush>("AccentFillColorDefaultBrush") ?? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x25, 0xD3, 0x66));
        var trimLeftScrim = new XamlShapes.Rectangle { Fill = trimScrimBrush };
        var trimRightScrim = new XamlShapes.Rectangle { Fill = trimScrimBrush };
        var trimTopRail = new XamlShapes.Rectangle { Height = 3, Fill = trimAccent };
        var trimBottomRail = new XamlShapes.Rectangle { Height = 3, Fill = trimAccent };
        Border MakeTrimHandle(CornerRadius radius) => new()
        {
            Width = trimHandleW,
            CornerRadius = radius,
            Background = trimAccent,
            Child = new Border
            {
                Width = 2.5,
                Height = 18,
                CornerRadius = new CornerRadius(1.25),
                Background = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Border trimLeftHandle = MakeTrimHandle(new CornerRadius(5, 0, 0, 5));
        Border trimRightHandle = MakeTrimHandle(new CornerRadius(0, 5, 5, 0));
        var trimPlayheadShadow = new XamlShapes.Rectangle
        {
            Width = 4,
            RadiusX = 2,
            RadiusY = 2,
            Fill = new SolidColorBrush(ColorHelper.FromArgb(0x80, 0x00, 0x00, 0x00)),
        };
        var trimPlayheadBar = new XamlShapes.Rectangle
        {
            Width = 2,
            RadiusX = 1,
            RadiusY = 1,
            Fill = new SolidColorBrush(Colors.White),
        };
        foreach (FrameworkElement part in new FrameworkElement[]
        {
            trimLeftScrim, trimRightScrim, trimTopRail, trimBottomRail,
            trimLeftHandle, trimRightHandle, trimPlayheadShadow, trimPlayheadBar,
        })
        {
            trimOverlay.Children.Add(part);
        }

        static void Place(FrameworkElement element, double left, double top, double? width = null, double? height = null)
        {
            Canvas.SetLeft(element, left);
            Canvas.SetTop(element, top);
            if (width is double w)
            {
                element.Width = Math.Max(0, w);
            }
            if (height is double h)
            {
                element.Height = Math.Max(0, h);
            }
        }

        void RedrawTrimOverlay()
        {
            if (!videoEditing || trimTotal <= 0.05)
            {
                trimOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            trimOverlay.Visibility = Visibility.Visible;
            double w = trimOverlay.ActualWidth > 0 ? trimOverlay.ActualWidth : 640;
            double h = trimOverlay.ActualHeight > 0 ? trimOverlay.ActualHeight : 52;
            double usableW = Math.Max(1, w - trimHandleW * 2);
            double maxX = trimHandleW + usableW;

            double xStart = trimHandleW + Math.Clamp(trimStart / trimTotal, 0, 1) * usableW;
            double xEnd = trimHandleW + Math.Clamp(trimEnd / trimTotal, 0, 1) * usableW;
            if (xEnd < xStart + 2)
            {
                xEnd = Math.Min(maxX, xStart + 2);
            }
            double xPlay = trimHandleW + Math.Clamp(trimPlayhead / trimTotal, 0, 1) * usableW;
            // The playhead may sit outside the selection (scrubbing, then I/O to widen it).
            xPlay = Math.Clamp(xPlay, trimHandleW, maxX);

            // The filmstrip spans [handleW, w - handleW], matching the time mapping.
            Place(trimLeftScrim, trimHandleW, 0, xStart - trimHandleW, h);
            Place(trimRightScrim, xEnd, 0, maxX - xEnd, h);
            Place(trimTopRail, xStart, 0, xEnd - xStart);
            Place(trimBottomRail, xStart, h - 3, xEnd - xStart);
            Place(trimLeftHandle, xStart - trimHandleW, 0, height: h);
            Place(trimRightHandle, xEnd, 0, height: h);
            Place(trimPlayheadShadow, xPlay - 2, 3, height: h - 6);
            Place(trimPlayheadBar, xPlay - 1, 3, height: h - 6);
        }

        void SeekVideoThrottled(double seconds, bool immediate)
        {
            long now = Environment.TickCount64;
            if (!immediate && now - lastSeekTick < 50)
            {
                return;
            }
            lastSeekTick = now;
            if (string.IsNullOrEmpty(loadedVideoPath))
            {
                return;
            }
            try
            {
                double limit = videoEditing ? trimTotal : PreviewLength().TotalSeconds;
                draftPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, limit)));
            }
            catch (Exception)
            {
            }
        }

        void UpdateTrimFromPointer(double px, bool immediateSeek)
        {
            double w = trimOverlay.ActualWidth > 0 ? trimOverlay.ActualWidth : 640;
            const double handleW = 14;
            double usableW = Math.Max(1, w - handleW * 2);
            double minSpan = Math.Min(VideoEditor.MinTrimSeconds, trimTotal);
            double t = Math.Clamp((px - handleW) / usableW, 0, 1) * trimTotal;

            if (trimDragMode == "start")
            {
                double minStart = trimAsGif ? Math.Max(0, trimEnd - VideoEditor.MaxGifSeconds) : 0;
                trimStart = Math.Clamp(t, minStart, Math.Max(minStart, trimEnd - minSpan));
                trimPlayhead = trimStart;
                SeekVideoThrottled(trimStart, immediateSeek);
            }
            else if (trimDragMode == "end")
            {
                double maxEnd = trimAsGif ? Math.Min(trimTotal, trimStart + VideoEditor.MaxGifSeconds) : trimTotal;
                trimEnd = Math.Clamp(t, Math.Min(maxEnd, trimStart + minSpan), maxEnd);
                trimPlayhead = trimEnd;
                SeekVideoThrottled(trimEnd, immediateSeek);
            }
            else if (trimDragMode == "playhead")
            {
                trimPlayhead = Math.Clamp(t, 0, trimTotal);
                SeekVideoThrottled(trimPlayhead, immediateSeek);
            }
            UpdateTrimReadout();
            RedrawTrimOverlay();
        }

        trimOverlay.SizeChanged += (_, _) =>
        {
            if (videoEditing)
            {
                RedrawTrimOverlay();
            }
        };

        trimOverlay.PointerPressed += (_, args) =>
        {
            if (!videoEditing || reencoding || trimTotal <= 0.05)
            {
                return;
            }
            double w = trimOverlay.ActualWidth > 0 ? trimOverlay.ActualWidth : 640;
            const double handleW = 14;
            double usableW = Math.Max(1, w - handleW * 2);
            double xStart = handleW + Math.Clamp(trimStart / trimTotal, 0, 1) * usableW;
            double xEnd = handleW + Math.Clamp(trimEnd / trimTotal, 0, 1) * usableW;
            double px = args.GetCurrentPoint(trimOverlay).Position.X;

            double distStart = Math.Abs(px - (xStart - handleW * 0.5));
            double distEnd = Math.Abs(px - (xEnd + handleW * 0.5));
            if (distStart <= 20 && distStart <= distEnd)
            {
                trimDragMode = "start";
            }
            else if (distEnd <= 20)
            {
                trimDragMode = "end";
            }
            else
            {
                trimDragMode = "playhead";
            }

            if (videoPlaying)
            {
                try { draftPlayer.Pause(); } catch (Exception) { }
                videoPlaying = false;
                UpdatePlayButtons();
            }
            trimPlayBtn.Focus(FocusState.Pointer); // Keep keyboard focus in the editor for its shortcuts.
            trimOverlay.CapturePointer(args.Pointer);
            UpdateTrimFromPointer(px, immediateSeek: true);
            args.Handled = true;
        };

        trimOverlay.PointerMoved += (_, args) =>
        {
            if (!videoEditing || trimDragMode.Length == 0)
            {
                return;
            }
            double px = args.GetCurrentPoint(trimOverlay).Position.X;
            UpdateTrimFromPointer(px, immediateSeek: false);
            args.Handled = true;
        };

        trimOverlay.PointerReleased += (_, args) =>
        {
            if (trimDragMode.Length == 0)
            {
                return;
            }
            double px = args.GetCurrentPoint(trimOverlay).Position.X;
            UpdateTrimFromPointer(px, immediateSeek: true);
            trimDragMode = "";
            trimOverlay.ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        };

        trimOverlay.PointerCaptureLost += (_, _) => trimDragMode = "";

        var videoTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        videoTickTimer = videoTick;
        videoTick.Tick += (_, _) =>
        {
            if (!videoPlaying || string.IsNullOrEmpty(loadedVideoPath))
            {
                return;
            }
            try
            {
                double pos = draftPlayer.PlaybackSession.Position.TotalSeconds;
                if (videoEditing)
                {
                    if (pos >= trimEnd - 0.03)
                    {
                        draftPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(trimStart);
                        trimPlayhead = trimStart;
                    }
                    else
                    {
                        trimPlayhead = Math.Clamp(pos, trimStart, trimEnd);
                    }
                    RedrawTrimOverlay();
                }
                else
                {
                    SyncVideoBarTime();
                }
            }
            catch (Exception)
            {
            }
        };

        draftPlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (videoEditing)
            {
                try
                {
                    draftPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(trimStart);
                    trimPlayhead = trimStart;
                    draftPlayer.Play();
                    videoPlaying = true;
                    RedrawTrimOverlay();
                }
                catch (Exception)
                {
                    videoPlaying = false;
                }
            }
            else if (selected >= 0 && selected < drafts.Count && drafts[selected].AsGif)
            {
                try
                {
                    draftPlayer.PlaybackSession.Position = TimeSpan.Zero;
                    draftPlayer.Play();
                    videoPlaying = true;
                }
                catch (Exception)
                {
                    videoPlaying = false;
                }
            }
            else
            {
                videoPlaying = false;
            }
            UpdatePlayButtons();
        });

        videoClickSurface.Tapped += (_, _) =>
        {
            if (videoEditing)
            {
                trimPlayBtn.Focus(FocusState.Pointer); // Keep keyboard focus in the editor.
            }
            ToggleVideoPlayback();
        };
        trimPlayBtn.Click += (_, _) => ToggleVideoPlayback();
        videoBarPlayBtn.Click += (_, _) => ToggleVideoPlayback();
        videoBarSoundBtn.Click += (_, _) =>
        {
            previewMuted = !previewMuted;
            if (!videoEditing && selected >= 0 && selected < drafts.Count && drafts[selected].Kind == "video"
                && !string.IsNullOrEmpty(loadedVideoPath))
            {
                draftPlayer.IsMuted = PlaysSilent(drafts[selected]);
            }
            SyncVideoBarState();
            ShowVideoBar();
        };

        // A video's strip of frames, made once (and kept while the preview
        // is open), begun as soon as the video shows, not only in Trim, and
        // not stopped by leaving Trim: it took seconds, began only there and
        // began again each time, an empty box meanwhile.
        filmstripCts = new CancellationTokenSource();
        var filmstripTasks = new Dictionary<string, Task<List<BitmapImage>>>(StringComparer.OrdinalIgnoreCase);
        int filmstripTurn = 0;
        Task<List<BitmapImage>> FilmstripFor(StorageFile file)
        {
            if (!filmstripTasks.TryGetValue(file.Path, out Task<List<BitmapImage>>? task) || task.IsFaulted || task.IsCanceled)
            {
                task = VideoEditor.ExtractFilmstripAsync(file, frameCount: 10, frameWidth: 160, filmstripCts?.Token ?? default);
                filmstripTasks[file.Path] = task;
            }
            return task;
        }
        Grid StripRow(IReadOnlyList<ImageSource?> pictures, double opacity)
        {
            var row = new Grid { Opacity = opacity, IsHitTestVisible = false };
            for (int i = 0; i < pictures.Count; i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var img = new Image { Source = pictures[i], Stretch = Stretch.UniformToFill };
                Grid.SetColumn(img, i);
                row.Children.Add(img);
            }
            return row;
        }
        async Task LoadFilmstripAsync(MediaDraft item, StorageFile file)
        {
            int mine = ++filmstripTurn;
            filmstripGrid.Children.Clear();
            filmstripGrid.ColumnDefinitions.Clear();
            Task<List<BitmapImage>> task = FilmstripFor(file);
            Grid? waiting = null;
            if (!task.IsCompletedSuccessfully && (item.OriginalPreview ?? item.Preview) is ImageSource poster)
            {
                // Until its frames come: its first frame along the strip, dimmed.
                waiting = StripRow(Enumerable.Repeat<ImageSource?>(poster, 10).ToList(), 0.45);
                filmstripGrid.Children.Add(waiting);
            }
            try
            {
                List<BitmapImage> frames = await task;
                if (mine != filmstripTurn || !videoEditing || frames.Count == 0)
                {
                    return;
                }
                Grid strip = StripRow(frames, 1);
                filmstripGrid.Children.Add(strip);
                if (waiting is not null)
                {
                    // Over the dimmed frame, faded in; then that goes.
                    Glide(strip, 0, 1, 0, 0, Motion.Normal);
                    Grid gone = waiting;
                    var later = DispatcherQueue.CreateTimer();
                    later.Interval = TimeSpan.FromMilliseconds(Motion.Normal + 50);
                    later.IsRepeating = false;
                    later.Tick += (_, _) => filmstripGrid.Children.Remove(gone);
                    later.Start();
                }
            }
            catch (Exception)
            {
                // Filmstrip is visual enhancement; trim handles still work without it.
            }
        }

        void UpdateSendLabel()
        {
            sendLabel.Text = drafts.Count > 1
                ? Strings.F($"Send ({drafts.Count})")
                : Strings.T("Send");
            sendBtn.IsEnabled = drafts.Count > 0 && !reencoding && !editing && !videoEditing;
        }

        // Between the preview and an editor (Trim, or a photo's Edit): the
        // editor's toolbar settles in from above, and what belongs at the
        // foot (the trim timeline, or the caption and the strip on the way
        // back) rises in from the bottom edge. What leaves goes at once.
        string shownMode = "preview";
        void PlayModeSwitch(string mode)
        {
            UIElement header = mode switch
            {
                "trim" => videoEditBar,
                "markup" => markupBar,
                _ => topBar,
            };
            Glide(header, 0, 1, -8, 0, 240);
            FrameworkElement? foot = mode switch
            {
                "trim" => videoTrimDock,
                "preview" => bottomDock,
                _ => null,
            };
            if (foot is not null)
            {
                double rise = foot.ActualHeight;
                if (rise <= 0)
                {
                    // Just shown: not laid out yet.
                    foot.Measure(new Windows.Foundation.Size(layout.ActualWidth > 0 ? layout.ActualWidth : 800, double.PositiveInfinity));
                    rise = foot.DesiredSize.Height;
                }
                Glide(foot, 0, 1, Math.Max(32, rise), 0, 360);
            }
            if (mode == "markup" && swatchPill.Visibility == Visibility.Visible)
            {
                Glide(swatchPill, 0, 1, 12, 0, 280);
            }
        }

        // The item last shown, to bring another in from its side.
        MediaDraft? shownItem = null;
        int shownIndex = 0;
        // Quarter turns shown on the picture ahead of the turned photo (TurnPreview).
        int rotateTurns = 0;
        Storyboard? turnStory = null;
        // While the preview comes in: a video waits to load (and its strip
        // to be made) until it is in, its first frame showing meanwhile.
        // Loading it at once (Windows' video pipeline set up the first time,
        // a stall) made the first preview's entrance skip to its end.
        bool settling = true;
        // The items the strip has shown: one new to it (added) pops in.
        var stripKnown = new HashSet<MediaDraft>(ReferenceEqualityComparer.Instance);
        bool stripBuilt = false;

        async Task LoadPdfPreviewAsync(MediaDraft draft)
        {
            if (draft.PdfPreviewLoading || draft.Preview is not null || draft.Kind != "document"
                || draft.Path.Length == 0 || !PdfReader.IsPdf(draft.Path) || !File.Exists(draft.Path))
            {
                return;
            }
            draft.PdfPreviewLoading = true;
            try
            {
                (PdfBitmap Bitmap, int PageCount)? rendered = await PdfiumDocument.RenderFirstPageWithCountAsync(
                    draft.Path,
                    1200,
                    lowPriority: false);
                if (rendered is not (PdfBitmap drawn, int pageCount) || !ReferenceEquals(_mediaTrayOverlay, overlay))
                {
                    return;
                }
                var bitmap = new WriteableBitmap(drawn.Width, drawn.Height);
                using (Stream pixelsOut = bitmap.PixelBuffer.AsStream())
                {
                    pixelsOut.Write(drawn.Pixels, 0, drawn.Pixels.Length);
                }
                bitmap.Invalidate();
                draft.Preview = bitmap;
                draft.PageCount = pageCount;
                if (draft.Thumb.Length == 0)
                {
                    draft.Thumb = await EncodePdfThumbAsync(drawn);
                }
                if (selected >= 0 && selected < drafts.Count && ReferenceEquals(drafts[selected], draft))
                {
                    RefreshView();
                    pdfCard.Opacity = 0;
                    Motion.Fade(pdfCard, 1, Motion.Fast, Motion.DecelerateMid);
                }
                else
                {
                    RebuildStrip();
                }
            }
            catch (Exception)
            {
                // Password-protected or damaged PDF: keep the plain document card.
            }
        }

        void RefreshView()
        {
            if (drafts.Count == 0)
            {
                return;
            }
            selected = Math.Clamp(selected, 0, drafts.Count - 1);
            MediaDraft item = drafts[selected];
            syncing = true;

            bool isImage = item.Kind == "image";
            bool isVideo = item.Kind == "video";
            bool isDoc = item.Kind == "document";
            bool isPdfDoc = isDoc && PdfReader.IsPdf(item.Path);
            bool anyEdit = editing || videoEditing;

            if (isVideo)
            {
                if (!settling)
                {
                    string targetPath = videoEditing && item.SourceFile is not null ? item.SourceFile.Path : item.Path;
                    bool muted = PlaysSilent(item);
                    double? initialSeek = videoEditing ? trimStart : null;
                    EnsureVideoLoaded(targetPath, muted, initialSeek);
                }
                ApplyVideoRotation(videoEditing ? trimRotation : 0);
            }
            else
            {
                ReleaseVideoPlayer();
                ApplyVideoRotation(0);
            }

            previewImage.Visibility = (isImage || (isVideo && !videoOpened)) && item.Preview is not null ? Visibility.Visible : Visibility.Collapsed;
            previewImage.Source = (isImage || isVideo) ? item.Preview : null;
            videoElement.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            if (isVideo && videoOpened)
            {
                videoElement.Opacity = 1;
            }
            else
            {
                Motion.Cancel(videoElement);
                videoElement.Opacity = 0;
            }
            videoClickSurface.Visibility = isVideo && !reencoding ? Visibility.Visible : Visibility.Collapsed;
            bool showPdfCard = isPdfDoc && item.Preview is not null;
            pdfCard.Visibility = showPdfCard ? Visibility.Visible : Visibility.Collapsed;
            pdfImage.Source = showPdfCard ? item.Preview : null;
            if (showPdfCard && item.PageCount > 0)
            {
                pdfPagePillText.Text = item.PageCount == 1 ? Strings.T("1 page") : Strings.F($"{item.PageCount} pages");
                pdfPagePill.Visibility = Visibility.Visible;
            }
            else
            {
                pdfPagePill.Visibility = Visibility.Collapsed;
            }
            docCard.Visibility = (isDoc && !showPdfCard) || (isImage && item.Preview is null) ? Visibility.Visible : Visibility.Collapsed;
            docName.Text = item.FileName;
            docSize.Text = Size(item.FileSize);
            if (isPdfDoc && item.Preview is null && !item.PdfPreviewLoading)
            {
                _ = LoadPdfPreviewAsync(item);
            }
            // Another item (a thumbnail, the arrows, one added): in from the
            // side it lies on, as a page is (it was swapped in place).
            if (shownItem is not null && !ReferenceEquals(shownItem, item) && rotateTurns > 0)
            {
                // Another picture: no turn of the last one's left on it.
                rotateTurns = 0;
                TurnPreview(0, animate: false, 0, 0);
            }
            if (shownItem is not null && !ReferenceEquals(shownItem, item) && !anyEdit)
            {
                bool back = selected < shownIndex;
                if (previewImage.Visibility == Visibility.Visible)
                {
                    Motion.DrillIn(previewImage, back);
                }
                if (docCard.Visibility == Visibility.Visible)
                {
                    Motion.DrillIn(docCard, back);
                }
                if (pdfCard.Visibility == Visibility.Visible)
                {
                    Motion.DrillIn(pdfCard, back);
                }
            }
            shownItem = item;
            shownIndex = selected;

            videoBar.Visibility = isVideo && !anyEdit ? Visibility.Visible : Visibility.Collapsed;
            if (videoBar.Visibility == Visibility.Visible)
            {
                FitVideoBar();
            }
            else
            {
                seekTip.IsOpen = false;
                videoBarScrubbing = false;
            }
            voBadge.Visibility = item.ViewOnce && !anyEdit ? Visibility.Visible : Visibility.Collapsed;

            topBar.Visibility = anyEdit ? Visibility.Collapsed : Visibility.Visible;
            markupBar.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            videoEditBar.Visibility = videoEditing ? Visibility.Visible : Visibility.Collapsed;
            markupCanvas.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            swatchPill.Visibility = editing && markupTool == "draw" ? Visibility.Visible : Visibility.Collapsed;
            bottomDock.Visibility = anyEdit ? Visibility.Collapsed : Visibility.Visible;
            videoTrimDock.Visibility = videoEditing ? Visibility.Visible : Visibility.Collapsed;
            string mode = videoEditing ? "trim" : editing ? "markup" : "preview";
            if (mode != shownMode)
            {
                shownMode = mode;
                PlayModeSwitch(mode);
            }

            bool canTrimVideo = isVideo && item.SourceFile is not null && item.OriginalDurationSeconds >= 0.5;
            if (canTrimVideo && !anyEdit && !settling)
            {
                // Its strip of frames made now, ready for Trim.
                _ = FilmstripFor(item.SourceFile!);
            }
            editBtn.Visibility = isImage || canTrimVideo ? Visibility.Visible : Visibility.Collapsed;
            editBtn.IsEnabled = !reencoding;
            if (isVideo)
            {
                editIcon.Glyph = "\uE8C6";
                editLabel.Text = Strings.T("Trim");
                ToolTipService.SetToolTip(editBtn, Strings.T("Trim & edit video"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editBtn, Strings.T("Trim & edit video"));
            }
            else
            {
                editIcon.Glyph = "\uE70F";
                editLabel.Text = Strings.T("Edit");
                ToolTipService.SetToolTip(editBtn, Strings.T("Edit photo"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editBtn, Strings.T("Edit photo"));
            }

            rotateBtn.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;
            // Clicks while a turn is being made queue (TurnPreview).
            rotateBtn.IsEnabled = true;

            hdToggle.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;
            hdToggle.IsChecked = item.Hd;

            viewOnceToggle.Visibility = isImage || isVideo ? Visibility.Visible : Visibility.Collapsed;
            viewOnceToggle.IsChecked = item.ViewOnce;
            voCircle.BorderBrush = item.ViewOnce
                ? Res<Brush>("TextOnAccentFillColorPrimaryBrush")
                : Res<Brush>("TextFillColorPrimaryBrush");

            string videoExtra = "";
            if (isVideo)
            {
                if (item.AsGif) videoExtra += $" · {Strings.T("GIF")}";
                else if (item.Muted) videoExtra += $" · {Strings.T("Muted")}";
                if (item.VideoEdited && !item.AsGif) videoExtra += $" · {Strings.T("Trimmed")}";
            }
            string pdfPages = item.PageCount > 0
                ? $" · {(item.PageCount == 1 ? Strings.T("1 page") : Strings.F($"{item.PageCount} pages"))}"
                : "";
            metaText.Text = item.Kind switch
            {
                "image" => $"{item.Width}×{item.Height} · {Size(item.FileSize)}" + (item.Hd ? " · HD" : ""),
                "video" => $"{item.FileName} · {Format.Duration(item.Duration)} · {Size(item.FileSize)}{videoExtra}",
                _ => $"{item.FileName}{pdfPages} · {Size(item.FileSize)}",
            };

            caption.Text = item.Caption;
            HideMentionSuggestions();
            prevBtn.Visibility = !anyEdit && drafts.Count > 1 && selected > 0 ? Visibility.Visible : Visibility.Collapsed;
            nextBtn.Visibility = !anyEdit && drafts.Count > 1 && selected < drafts.Count - 1 ? Visibility.Visible : Visibility.Collapsed;

            if (editing)
            {
                RedrawMarkupCanvas();
            }
            if (videoEditing)
            {
                UpdateTrimReadout();
                RedrawTrimOverlay();
            }
            UpdatePlayButtons();
            RebuildStrip();
            UpdateSendLabel();
            syncing = false;
        }

        void RestoreCaptionFocus()
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!editing && !videoEditing && ReferenceEquals(_mediaTrayOverlay, overlay))
                {
                    caption.Focus(FocusState.Programmatic);
                }
            });
        }

        void ExitEditMode()
        {
            editing = false;
            editStrokes.Clear();
            editBlurs.Clear();
            editCrop = null;
            undoOrder.Clear();
            markupCanvas.Children.Clear();
            RefreshView();
            RestoreCaptionFocus();
        }

        void ExitVideoEditMode()
        {
            // Its strip goes on being made, for the next time.
            filmstripTurn++;
            videoEditing = false;
            trimDragMode = "";
            videoPlaying = false;
            try { draftPlayer.Pause(); } catch (Exception) { }
            videoRenderRing.IsActive = false;
            videoRenderRing.Visibility = Visibility.Collapsed;
            videoRenderStatus.Visibility = Visibility.Collapsed;
            RefreshView();
            RestoreCaptionFocus();
        }

        videoMuteToggle.Click += (_, _) =>
        {
            if (!videoEditing || reencoding) return;
            trimMuted = videoMuteToggle.IsChecked == true;
            UpdateTrimReadout();
        };

        videoGifToggle.Click += (_, _) =>
        {
            if (!videoEditing || reencoding) return;
            trimAsGif = videoGifToggle.IsChecked == true;
            if (trimAsGif && trimEnd - trimStart > VideoEditor.MaxGifSeconds)
            {
                // GIFs are capped at 6s: keep the start and shorten the selection.
                trimEnd = Math.Min(trimTotal, trimStart + VideoEditor.MaxGifSeconds);
                trimPlayhead = Math.Clamp(trimPlayhead, trimStart, trimEnd);
                SeekVideoThrottled(trimPlayhead, immediate: true);
            }
            UpdateTrimReadout();
            RedrawTrimOverlay();
        };

        // The video turned as a photo does: eased over a quarter turn, scaled
        // to fit as it goes (it jumped to its new angle).
        Storyboard? videoTurnStory = null;
        void TurnVideo(int fromAngle, int toAngle)
        {
            double fromScale = videoRotateTransform.ScaleX;
            videoTurnStory?.Stop();
            videoTurnStory = null;
            ApplyVideoRotation(toAngle);
            if (!motion || fromAngle == toAngle)
            {
                return;
            }
            double toScale = videoRotateTransform.ScaleX;
            var story = new Storyboard();
            story.Children.Add(Motion.Tween(videoRotateTransform, "Rotation", fromAngle, toAngle, Motion.Gentle, Motion.EasyEase));
            story.Children.Add(Motion.Tween(videoRotateTransform, "ScaleX", fromScale, toScale, Motion.Gentle, Motion.EasyEase));
            story.Children.Add(Motion.Tween(videoRotateTransform, "ScaleY", fromScale, toScale, Motion.Gentle, Motion.EasyEase));
            // Its own values are where it ends (a whole turn is none at all).
            story.Completed += (_, _) => story.Stop();
            videoTurnStory = story;
            story.Begin();
        }

        videoRotateBtn.Click += (_, _) =>
        {
            if (!videoEditing || reencoding) return;
            int from = trimRotation;
            trimRotation = (trimRotation + 90) % 360;
            TurnVideo(from, from + 90);
            UpdateTrimReadout();
        };

        videoResetBtn.Click += (_, _) =>
        {
            if (!videoEditing || reencoding) return;
            trimStart = 0;
            trimEnd = trimTotal;
            trimPlayhead = 0;
            trimMuted = false;
            trimAsGif = false;
            // Back upright the short way round.
            int turnedFrom = trimRotation;
            trimRotation = 0;
            TurnVideo(turnedFrom, turnedFrom <= 180 ? 0 : 360);
            SeekVideoThrottled(0, immediate: true);
            UpdateTrimReadout();
            RedrawTrimOverlay();
        };

        cancelVideoEditBtn.Click += (_, _) =>
        {
            if (reencoding)
            {
                videoRenderCts?.Cancel();
                return;
            }
            ExitVideoEditMode();
        };

        applyVideoEditBtn.Click += async (_, _) =>
        {
            if (!videoEditing || reencoding || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            MediaDraft item = drafts[selected];
            if (item.SourceFile is null)
            {
                ExitVideoEditMode();
                return;
            }

            bool isTrimmed = trimStart > 0.05 || trimEnd < trimTotal - 0.05;
            bool needsRender = isTrimmed || trimMuted || trimAsGif || trimRotation != 0;

            // Unchanged from what's already applied: exit immediately.
            bool unchanged = Math.Abs(trimStart - item.TrimStart) < 0.05
                && Math.Abs(trimEnd - item.TrimEnd) < 0.05
                && trimMuted == item.Muted
                && trimAsGif == item.AsGif
                && trimRotation == item.Rotation
                && (needsRender == item.VideoEdited || !needsRender);
            if (unchanged)
            {
                ExitVideoEditMode();
                return;
            }

            // Reset back to the untouched original source file without re-encoding.
            if (!needsRender)
            {
                ReleaseVideoPlayer();
                if (item.OwnsTempFile)
                {
                    TryDelete(item.Path);
                    item.OwnsTempFile = false;
                }
                item.Path = item.SourceFile.Path;
                item.MimeType = item.SourceFile.FileType.Equals(".mov", StringComparison.OrdinalIgnoreCase) ? "video/quicktime" : "video/mp4";
                item.Width = item.OriginalWidth;
                item.Height = item.OriginalHeight;
                item.Duration = (uint)Math.Round(item.OriginalDurationSeconds);
                item.FileSize = item.OriginalFileSize;
                item.Thumb = item.OriginalThumb;
                item.Preview = item.OriginalPreview;
                item.TrimStart = 0;
                item.TrimEnd = item.OriginalDurationSeconds;
                item.Muted = false;
                item.AsGif = false;
                item.Rotation = 0;
                item.VideoEdited = false;
                ExitVideoEditMode();
                return;
            }

            reencoding = true;
            videoPlaying = false;
            try { draftPlayer.Pause(); } catch (Exception) { }
            UpdatePlayButtons();
            applyVideoEditBtn.IsEnabled = false;
            videoMuteToggle.IsEnabled = false;
            videoGifToggle.IsEnabled = false;
            videoRotateBtn.IsEnabled = false;
            videoResetBtn.IsEnabled = false;
            trimPlayBtn.IsEnabled = false;
            videoRenderRing.IsActive = true;
            videoRenderRing.Visibility = Visibility.Visible;
            videoRenderStatus.Text = Strings.F($"Processing video… {0}%");
            videoRenderStatus.Visibility = Visibility.Visible;

            videoRenderCts?.Cancel();
            videoRenderCts?.Dispose();
            videoRenderCts = new CancellationTokenSource();
            CancellationToken ct = videoRenderCts.Token;

            bool failed = false;
            try
            {
                RenderedVideo? rendered = await VideoEditor.RenderAsync(
                    item.SourceFile,
                    App.Outbox,
                    trimStart,
                    trimEnd,
                    trimMuted,
                    trimAsGif,
                    trimRotation,
                    percent => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (reencoding)
                        {
                            videoRenderStatus.Text = Strings.F($"Processing video… {(int)Math.Round(percent)}%");
                        }
                    }),
                    ct);

                if (!ReferenceEquals(_mediaTrayOverlay, overlay))
                {
                    // The send window closed while this finished: its drafts were
                    // already cleaned up and its player disposed, so don't adopt
                    // the new file (it would never be deleted).
                    if (rendered is not null)
                    {
                        TryDelete(rendered.Path);
                    }
                    return;
                }
                if (rendered is not null)
                {
                    ReleaseVideoPlayer();
                    if (item.OwnsTempFile)
                    {
                        TryDelete(item.Path);
                    }
                    item.Path = rendered.Path;
                    item.OwnsTempFile = true;
                    item.MimeType = "video/mp4";
                    item.Width = rendered.Width;
                    item.Height = rendered.Height;
                    item.Duration = rendered.DurationSeconds;
                    item.FileSize = rendered.FileSize;
                    if (rendered.Thumb.Length > 0)
                    {
                        item.Thumb = rendered.Thumb;
                    }
                    if (rendered.Preview is not null)
                    {
                        item.Preview = rendered.Preview;
                    }
                    item.TrimStart = trimStart;
                    item.TrimEnd = trimEnd;
                    item.Muted = trimMuted; // GIF mutes on its own; keep the user's mute choice separate
                    item.AsGif = trimAsGif;
                    item.Rotation = trimRotation;
                    item.VideoEdited = true;
                }
            }
            catch (OperationCanceledException)
            {
                // User cancelled rendering; stay in video edit mode.
                failed = true;
            }
            catch (Exception) when (!ReferenceEquals(_mediaTrayOverlay, overlay) || ct.IsCancellationRequested)
            {
                // Cancelled (e.g. the window closed) but surfaced as a WinRT error
                // rather than OperationCanceledException: not a real failure.
                failed = true;
            }
            catch (Exception error)
            {
                CrashLog.Write("applying video edits", error);
                Toast(Strings.T("Could not process video."), ToastKind.Error);
                // Stay in the editor so the selection isn't lost and the user can retry.
                failed = true;
            }
            finally
            {
                reencoding = false;
                applyVideoEditBtn.IsEnabled = true;
                trimPlayBtn.IsEnabled = true;
                videoRenderRing.IsActive = false;
                videoRenderRing.Visibility = Visibility.Collapsed;
                videoRenderStatus.Visibility = Visibility.Collapsed;
            }
            if (!ReferenceEquals(_mediaTrayOverlay, overlay))
            {
                return; // The send window closed mid-render; its player is disposed.
            }
            if (failed)
            {
                UpdateTrimReadout();
                UpdatePlayButtons(); // Bring back the play overlay hidden for the render.
                trimPlayBtn.Focus(FocusState.Programmatic); // Apply was disabled while it had focus.
                return;
            }
            ExitVideoEditMode();
        };

        editBtn.Click += (_, _) =>
        {
            if (selected < 0 || selected >= drafts.Count || reencoding)
            {
                return;
            }
            MediaDraft item = drafts[selected];
            if (item.Kind == "image")
            {
                editing = true;
                editStrokes.Clear();
                editBlurs.Clear();
                editCrop = null;
                undoOrder.Clear();
                SelectTool("draw");
                RefreshView();
            }
            else if (item.Kind == "video" && item.SourceFile is not null && item.OriginalDurationSeconds >= 0.5)
            {
                videoEditing = true;
                trimTotal = item.OriginalDurationSeconds;
                trimStart = Math.Clamp(item.TrimStart, 0, Math.Max(0, trimTotal - VideoEditor.MinTrimSeconds));
                trimEnd = item.TrimEnd > trimStart + 0.1
                    ? Math.Clamp(item.TrimEnd, Math.Min(trimTotal, trimStart + VideoEditor.MinTrimSeconds), trimTotal)
                    : trimTotal;
                trimPlayhead = trimStart;
                trimMuted = item.Muted;
                trimAsGif = item.AsGif;
                trimRotation = item.Rotation;
                videoPlaying = false;
                try { draftPlayer.Pause(); } catch (Exception) { }
                RefreshView();
                _ = LoadFilmstripAsync(item, item.SourceFile);
                // The Trim button (which had focus) is now collapsed: move focus into
                // the editor once it's laid out, or WinUI may drop it outside the
                // send window and the trim shortcuts never see a key.
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (videoEditing)
                    {
                        trimPlayBtn.Focus(FocusState.Programmatic);
                    }
                });
            }
        };

        cancelEditBtn.Click += (_, _) => ExitEditMode();

        applyEditBtn.Click += async (_, _) =>
        {
            if (!editing || selected < 0 || selected >= drafts.Count)
            {
                return;
            }
            if (editStrokes.Count == 0 && editBlurs.Count == 0 && editCrop is null)
            {
                ExitEditMode();
                return;
            }
            MediaDraft item = drafts[selected];
            reencoding = true;
            applyEditBtn.IsEnabled = false;
            try
            {
                PreparedPhoto? baked = await BakeMarkupToPhotoAsync(item.Path, item.Hd, editStrokes, editBlurs, editCrop);
                if (baked is not null)
                {
                    if (item.OwnsTempFile)
                    {
                        TryDelete(item.Path);
                    }
                    if (item.OwnsSourceFile && item.SourceFile is not null)
                    {
                        TryDelete(item.SourceFile.Path);
                        item.OwnsSourceFile = false;
                    }
                    item.Path = baked.Path;
                    item.OwnsTempFile = true;
                    item.SourceFile = null; // Preserve baked markup on future rotations
                    item.Width = baked.Width;
                    item.Height = baked.Height;
                    item.Thumb = baked.Thumb;
                    item.FileSize = new FileInfo(baked.Path).Length;
                    item.Preview = new BitmapImage(new Uri(baked.Path)) { DecodePixelWidth = 1600 };
                    item.Rotation = 0;
                }
            }
            catch (Exception error)
            {
                CrashLog.Write("applying photo edits", error);
                Toast(Strings.T("Could not apply photo edits."), ToastKind.Error);
            }
            finally
            {
                reencoding = false;
                applyEditBtn.IsEnabled = true;
                ExitEditMode();
            }
        };

        void RebuildStrip()
        {
            strip.Children.Clear();
            for (int i = 0; i < drafts.Count; i++)
            {
                int idx = i;
                MediaDraft item = drafts[i];
                var tileGrid = new Grid { Width = 60, Height = 60 };
                if (item.Preview is not null)
                {
                    tileGrid.Children.Add(new Image { Source = item.Preview, Stretch = Stretch.UniformToFill });
                }
                else
                {
                    tileGrid.Children.Add(new FontIcon { Glyph = "\uE8A5", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    if (item.Kind == "document" && !item.PdfPreviewLoading && PdfReader.IsPdf(item.Path))
                    {
                        _ = LoadPdfPreviewAsync(item);
                    }
                }
                if (item.ViewOnce)
                {
                    tileGrid.Children.Add(new Border
                    {
                        Width = 18,
                        Height = 18,
                        CornerRadius = new CornerRadius(9),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(3),
                        Background = Res<Brush>("AccentFillColorDefaultBrush"),
                        Child = new TextBlock
                        {
                            Text = "1",
                            FontSize = 10,
                            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                            Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    });
                }
                if (drafts.Count > 1)
                {
                    var remove = new Button
                    {
                        Content = new FontIcon { Glyph = "\uE711", FontSize = 9, Foreground = new SolidColorBrush(Colors.White) },
                        Width = 18,
                        Height = 18,
                        Padding = new Thickness(0),
                        CornerRadius = new CornerRadius(9),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(2),
                        Background = new SolidColorBrush(ColorHelper.FromArgb(0xB0, 0x00, 0x00, 0x00)),
                        BorderThickness = new Thickness(0),
                    };
                    ToolTipService.SetToolTip(remove, Strings.T("Remove"));
                    remove.Click += (_, _) =>
                    {
                        MediaDraft gone = drafts[idx];
                        if (string.Equals(gone.Path, loadedVideoPath, StringComparison.OrdinalIgnoreCase)
                            || (gone.SourceFile is not null && string.Equals(gone.SourceFile.Path, loadedVideoPath, StringComparison.OrdinalIgnoreCase)))
                        {
                            ReleaseVideoPlayer();
                        }
                        drafts.RemoveAt(idx);
                        if (gone.OwnsTempFile)
                        {
                            TryDelete(gone.Path);
                        }
                        if (gone.OwnsSourceFile && gone.SourceFile is not null)
                        {
                            TryDelete(gone.SourceFile.Path);
                        }
                        if (selected >= drafts.Count)
                        {
                            selected = drafts.Count - 1;
                        }
                        RefreshView();
                    };
                    tileGrid.Children.Add(remove);
                }

                var tile = new Border
                {
                    Width = 64,
                    Height = 64,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(idx == selected ? 2 : 1),
                    BorderBrush = idx == selected
                        ? Res<Brush>("AccentFillColorDefaultBrush")
                        : Res<Brush>("CardStrokeColorDefaultBrush"),
                    Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
                    Child = tileGrid,
                };
                Cursors.Clickable(tile);
                tile.Tapped += (_, _) =>
                {
                    selected = idx;
                    RefreshView();
                };
                strip.Children.Add(tile);
                if (stripKnown.Add(item) && stripBuilt)
                {
                    Motion.PopIn(tile);
                }
            }
            stripBuilt = true;

            // "+" button to add more files to the batch.
            var addBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE710", FontSize = 18 },
                Width = 64,
                Height = 64,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
            };
            ToolTipService.SetToolTip(addBtn, Strings.T("Add more"));
            addBtn.Click += async (_, _) =>
            {
                IReadOnlyList<StorageFile> more = await PickFilesForAttachAsync(asPhotos);
                if (more.Count == 0)
                {
                    return;
                }
                var extra = new List<MediaDraft>();
                foreach (StorageFile file in more)
                {
                    if (await PrepareDraftAsync(file, asPhotos) is MediaDraft draft)
                    {
                        extra.Add(draft);
                    }
                }
                if (!AddToBatch(extra))
                {
                    DiscardDrafts(extra);
                }
            };
            strip.Children.Add(addBtn);
        }

        caption.TextChanged += (_, _) =>
        {
            if (!syncing && selected >= 0 && selected < drafts.Count)
            {
                drafts[selected].Caption = caption.Text;
                UpdateCaptionMentions();
            }
        };
        caption.SelectionChanged += (_, _) => UpdateCaptionMentions();
        caption.LostFocus += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (caption.FocusState == FocusState.Unfocused && !mentionList.Pressed)
                {
                    HideMentionSuggestions();
                }
            });
        };

        prevBtn.Click += (_, _) =>
        {
            if (selected > 0)
            {
                selected--;
                RefreshView();
            }
        };
        nextBtn.Click += (_, _) =>
        {
            if (selected < drafts.Count - 1)
            {
                selected++;
                RefreshView();
            }
        };

        viewOnceToggle.Checked += (_, _) =>
        {
            if (!syncing && selected >= 0 && selected < drafts.Count)
            {
                drafts[selected].ViewOnce = true;
                RefreshView();
            }
        };
        viewOnceToggle.Unchecked += (_, _) =>
        {
            if (!syncing && selected >= 0 && selected < drafts.Count)
            {
                drafts[selected].ViewOnce = false;
                RefreshView();
            }
        };

        // A quarter turn shown at once, on the picture as it is, while the
        // turned photo is made (which takes a moment): it turned only once
        // made, and the button waited meanwhile. Turns clicked meanwhile
        // queue; each made one takes its place on the screen in one frame.
        void TurnPreview(int turns, bool animate, double pictureWidth, double pictureHeight)
        {
            if (previewImage.RenderTransform is not CompositeTransform spin)
            {
                spin = new CompositeTransform();
                previewImage.RenderTransform = spin;
            }
            previewImage.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            turnStory?.Stop();
            turnStory = null;
            double fromAngle = spin.Rotation, fromScale = spin.ScaleX;
            double angle = turns * 90;
            double scale = 1;
            double boxWidth = previewHost.ActualWidth, boxHeight = previewHost.ActualHeight;
            if (turns % 2 != 0 && pictureWidth > 0 && pictureHeight > 0 && boxWidth > 0 && boxHeight > 0)
            {
                // Turned, as big as the box lets it (as the turned photo will
                // be): from the photo's own size, fitted to the box, not the
                // picture's size on screen, which is the last photo's until
                // the new one is laid out (a queued turn put on a photo just
                // made came out a quarter of its size for a moment).
                double fit = Math.Min(boxWidth / pictureWidth, boxHeight / pictureHeight);
                double shownWidth = pictureWidth * fit, shownHeight = pictureHeight * fit;
                scale = Math.Min(boxWidth / shownHeight, boxHeight / shownWidth);
            }
            spin.Rotation = angle;
            spin.ScaleX = scale;
            spin.ScaleY = scale;
            if (!animate || !motion)
            {
                return;
            }
            var story = new Storyboard();
            // Point to point, in place: Fluent's easy ease (the decelerating
            // curve did half the turn in its first frame, a jump).
            story.Children.Add(Motion.Tween(spin, "Rotation", fromAngle, angle, Motion.Gentle, Motion.EasyEase));
            story.Children.Add(Motion.Tween(spin, "ScaleX", fromScale, scale, Motion.Gentle, Motion.EasyEase));
            story.Children.Add(Motion.Tween(spin, "ScaleY", fromScale, scale, Motion.Gentle, Motion.EasyEase));
            story.Completed += (_, _) => story.Stop();
            turnStory = story;
            story.Begin();
        }

        async Task<bool> ReencodePhotoAsync(bool hd, int rotation, int turns = 0)
        {
            if (syncing || reencoding || selected < 0 || selected >= drafts.Count)
            {
                return false;
            }
            MediaDraft item = drafts[selected];
            if (item.Kind != "image")
            {
                return false;
            }
            reencoding = true;
            UpdateSendLabel();
            string oldPath = "";
            bool done = false;
            try
            {
                PreparedPhoto? reencoded = null;
                if (item.SourceFile is not null)
                {
                    using IRandomAccessStream stream = await item.SourceFile.OpenReadAsync();
                    reencoded = await PreparePhotoAsync(stream, hd, ToBitmapRotation(rotation));
                }
                else if (File.Exists(item.Path))
                {
                    StorageFile temp = await StorageFile.GetFileFromPathAsync(item.Path);
                    using IRandomAccessStream stream = await temp.OpenReadAsync();
                    reencoded = await PreparePhotoAsync(stream, hd, ToBitmapRotation(turns * 90));
                }
                if (reencoded is not null)
                {
                    // The new picture decoded before it is shown: set straight
                    // in, the frame went blank while it decoded (HD flashed).
                    ImageSource preview = await Pictures.LoadReadyAsync(reencoded.Path, 1600)
                        ?? new BitmapImage(new Uri(reencoded.Path)) { DecodePixelWidth = 1600 };
                    if (item.OwnsTempFile)
                    {
                        oldPath = item.Path;
                    }
                    item.Path = reencoded.Path;
                    item.OwnsTempFile = true;
                    item.Width = reencoded.Width;
                    item.Height = reencoded.Height;
                    item.Thumb = reencoded.Thumb;
                    item.FileSize = new FileInfo(reencoded.Path).Length;
                    item.Preview = preview;
                    item.Hd = hd;
                    item.Rotation = ((rotation % 360) + 360) % 360;
                    done = true;
                }
            }
            catch (Exception error)
            {
                CrashLog.Write("re-encoding photo draft", error);
                Toast(Strings.T("Could not update photo quality or rotation."), ToastKind.Error);
            }
            finally
            {
                reencoding = false;
                if (turns > 0)
                {
                    // The turned photo in, in the same frame as the turn
                    // shown for it comes off: what is still queued stays.
                    rotateTurns = done ? Math.Max(0, rotateTurns - turns) : 0;
                    TurnPreview(rotateTurns, animate: false, item.Width, item.Height);
                }
                RefreshView();
                if (oldPath.Length > 0 && oldPath != item.Path)
                {
                    TryDelete(oldPath);
                }
            }
            return done;
        }

        async Task RotateQueuedAsync(MediaDraft item)
        {
            while (rotateTurns > 0 && !reencoding && selected >= 0 && selected < drafts.Count && ReferenceEquals(drafts[selected], item))
            {
                int turns = rotateTurns;
                if (!await ReencodePhotoAsync(item.Hd, item.Rotation + turns * 90, turns))
                {
                    return;
                }
            }
        }

        hdToggle.Checked += (_, _) =>
        {
            if (selected >= 0 && selected < drafts.Count && !drafts[selected].Hd)
            {
                _ = ReencodePhotoAsync(true, drafts[selected].Rotation);
            }
        };
        hdToggle.Unchecked += (_, _) =>
        {
            if (selected >= 0 && selected < drafts.Count && drafts[selected].Hd)
            {
                _ = ReencodePhotoAsync(false, drafts[selected].Rotation);
            }
        };
        rotateBtn.Click += (_, _) =>
        {
            if (selected < 0 || selected >= drafts.Count || drafts[selected].Kind != "image")
            {
                return;
            }
            MediaDraft item = drafts[selected];
            rotateTurns++;
            TurnPreview(rotateTurns, animate: true, item.Width, item.Height);
            if (!reencoding)
            {
                _ = RotateQueuedAsync(item);
            }
        };

        caption.PreviewKeyDown += (_, args) =>
        {
            if (mentionList.Open)
            {
                if (args.Key == Windows.System.VirtualKey.Down)
                {
                    mentionList.Move(1);
                    args.Handled = true;
                    return;
                }
                if (args.Key == Windows.System.VirtualKey.Up)
                {
                    mentionList.Move(-1);
                    args.Handled = true;
                    return;
                }
                if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Tab)
                {
                    PickCaptionMention();
                    args.Handled = true;
                    return;
                }
                if (args.Key == Windows.System.VirtualKey.Escape)
                {
                    mentionDismissed = mentionFor?.Start ?? -1;
                    HideMentionSuggestions();
                    args.Handled = true;
                    return;
                }
            }
            if (args.Key == Windows.System.VirtualKey.Enter && !reencoding && !editing && !videoEditing)
            {
                bool shift = Microsoft.UI.Input.InputKeyboardSource
                    .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (_settings.EnterSends && !shift)
                {
                    args.Handled = true;
                    Finish(true);
                }
            }
        };

        // Trim keyboard shortcuts: Space play/pause, Left/Right step the playhead
        // (0.1s, Shift 1s), Home/End jump to the selection edges, I/O set the
        // start/end at the playhead.
        void MovePlayheadTo(double seconds)
        {
            if (videoPlaying)
            {
                try { draftPlayer.Pause(); } catch (Exception) { }
                videoPlaying = false;
                UpdatePlayButtons();
            }
            trimPlayhead = Math.Clamp(seconds, 0, trimTotal);
            SeekVideoThrottled(trimPlayhead, immediate: true);
            RedrawTrimOverlay();
        }

        overlay.PreviewKeyDown += (_, args) =>
        {
            if (!videoEditing || reencoding || trimTotal <= 0.05)
            {
                return;
            }
            bool shift = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            bool chord = Microsoft.UI.Input.InputKeyboardSource
                    .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)
                || Microsoft.UI.Input.InputKeyboardSource
                    .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (chord)
            {
                return; // Leave Ctrl/Alt shortcuts (Alt+Left, Ctrl+I, …) alone.
            }
            double step = shift ? 1.0 : 0.1;
            double minSpan = Math.Min(VideoEditor.MinTrimSeconds, trimTotal);
            switch (args.Key)
            {
                case Windows.System.VirtualKey.Space:
                    ToggleVideoPlayback();
                    break;
                case Windows.System.VirtualKey.Left:
                    MovePlayheadTo(trimPlayhead - step);
                    break;
                case Windows.System.VirtualKey.Right:
                    MovePlayheadTo(trimPlayhead + step);
                    break;
                case Windows.System.VirtualKey.Home:
                    MovePlayheadTo(trimStart);
                    break;
                case Windows.System.VirtualKey.End:
                    MovePlayheadTo(trimEnd);
                    break;
                case Windows.System.VirtualKey.I:
                {
                    double minStart = trimAsGif ? Math.Max(0, trimEnd - VideoEditor.MaxGifSeconds) : 0;
                    trimStart = Math.Clamp(trimPlayhead, minStart, Math.Max(minStart, trimEnd - minSpan));
                    MovePlayheadTo(trimStart);
                    UpdateTrimReadout();
                    break;
                }
                case Windows.System.VirtualKey.O:
                {
                    double maxEnd = trimAsGif ? Math.Min(trimTotal, trimStart + VideoEditor.MaxGifSeconds) : trimTotal;
                    trimEnd = Math.Clamp(trimPlayhead, Math.Min(maxEnd, trimStart + minSpan), maxEnd);
                    MovePlayheadTo(trimEnd);
                    UpdateTrimReadout();
                    break;
                }
                default:
                    return;
            }
            args.Handled = true;
        };

        // More to send, as the "+" adds them: the new ones join the batch,
        // the first of them shown.
        bool AddToBatch(List<MediaDraft> extra)
        {
            if (editing || videoEditing)
            {
                return false;
            }
            if (extra.Count == 0)
            {
                return true;
            }
            int firstNew = drafts.Count;
            drafts.AddRange(extra);
            selected = firstNew;
            RefreshView();
            return true;
        }

        // Ctrl+V with a picture or files, in the caption or anywhere in the
        // preview: added to the batch (a new preview took its place before,
        // and the caption took none).
        caption.Paste += async (_, args) =>
        {
            DataPackageView clipboard;
            try
            {
                clipboard = Clipboard.GetContent();
                if (!HasMedia(clipboard))
                {
                    return;
                }
            }
            catch (Exception)
            {
                // The clipboard held by another app for a moment: text as usual.
                return;
            }
            args.Handled = true;
            await TakeAsync(clipboard);
        };
        overlay.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.V || editing || videoEditing)
            {
                return;
            }
            static bool Down(Windows.System.VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!Down(Windows.System.VirtualKey.Control) || Down(Windows.System.VirtualKey.Menu) || Down(Windows.System.VirtualKey.Shift))
            {
                return;
            }
            // A text box pastes for itself (the caption's, above).
            if (overlay.XamlRoot is XamlRoot root && FocusManager.GetFocusedElement(root) is TextBox)
            {
                return;
            }
            DataPackageView clipboard;
            try
            {
                clipboard = Clipboard.GetContent();
                if (!HasMedia(clipboard))
                {
                    return;
                }
            }
            catch (Exception)
            {
                return;
            }
            args.Handled = true;
            _ = TakeAsync(clipboard);
        };

        // Files dropped on the preview join the batch too.
        overlay.AllowDrop = true;
        overlay.DragOver += (_, args) =>
        {
            if (!editing && !videoEditing && args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = Strings.T("Add more");
            }
        };
        overlay.Drop += async (_, args) => await TakeAsync(args.DataView);

        RefreshView();

        _mediaMentionRefresh = UpdateCaptionMentions;
        _mediaTrayAdd = AddToBatch;
        _mediaTrayOverlay = overlay;
        _mediaTrayCancel = () => Finish(false);
        _mediaTrayEscape = () =>
        {
            if (mentionList.Open)
            {
                mentionDismissed = mentionFor?.Start ?? -1;
                HideMentionSuggestions();
            }
            else if (videoEditing)
            {
                if (reencoding)
                {
                    videoRenderCts?.Cancel();
                }
                else
                {
                    ExitVideoEditMode();
                }
            }
            else if (editing)
            {
                ExitEditMode();
            }
            else
            {
                Finish(false);
            }
            return true;
        };
        Canvas.SetZIndex(overlay, 120);
        // In: the chat fades away (Fluent's exit, quick) as the preview rises
        // in over it (its entrance); both came and went at once before.
        Motion.Fade(ConversationView, 0, Motion.Fast, Motion.AccelerateMid);
        ConversationView.IsHitTestVisible = false;
        ChatColumn.Children.Add(overlay);
        Motion.SlideUp(layout, distance: 16, milliseconds: Motion.Slow);
        // In: a video loads now, and its strip begins.
        var settled = DispatcherQueue.CreateTimer();
        settled.Interval = TimeSpan.FromMilliseconds(Motion.Slow + 80);
        settled.IsRepeating = false;
        settled.Tick += (_, _) =>
        {
            settling = false;
            if (ReferenceEquals(_mediaTrayOverlay, overlay))
            {
                RefreshView();
            }
        };
        settled.Start();
        caption.Focus(FocusState.Programmatic);

        bool confirmed;
        try
        {
            confirmed = await tcs.Task;
        }
        finally
        {
            if (ReferenceEquals(_emojiTarget, caption))
            {
                _emojiTarget = null;
                _panel?.Hide();
            }
            videoTick.Stop();
            videoBarIdle.Stop();
            seekTip.IsOpen = false;
            filmstripCts?.Cancel();
            filmstripCts?.Dispose();
            videoRenderCts?.Cancel();
            videoRenderCts?.Dispose();
            ReleaseVideoPlayer();
            videoElement.SetMediaPlayer(null);
            draftPlayer.Dispose();
            // Out: it fades away quickly as the chat comes back under it.
            overlay.IsHitTestVisible = false;
            Motion.Fade(overlay, 0, Motion.Fast, Motion.AccelerateMid, () => ChatColumn.Children.Remove(overlay));
            if (ReferenceEquals(_mediaTrayOverlay, overlay))
            {
                _mediaMentionRefresh = null;
                _mediaTrayAdd = null;
                _mediaTrayOverlay = null;
                _mediaTrayCancel = null;
                _mediaTrayEscape = null;
                Motion.Fade(ConversationView, 1, Motion.Normal, Motion.DecelerateMid);
                ConversationView.IsHitTestVisible = true;
            }
            Composer.Focus(FocusState.Programmatic);
        }

        if (!confirmed)
        {
            DiscardDrafts(drafts);
            return false;
        }

        string? replyId = _replyTo is not null && _replyTo.Chat == _open?.Id ? _replyTo.Id : null;
        for (int i = 0; i < drafts.Count; i++)
        {
            SendDraft(chat, drafts[i], i == 0 ? replyId : null);
            if (drafts[i].OwnsSourceFile && drafts[i].SourceFile is not null)
            {
                TryDelete(drafts[i].SourceFile!.Path);
            }
        }
        CancelReply();
        return true;
    }

    private void SendDraft(ChatItem chat, MediaDraft item, string? replyTo)
    {
        (string captionText, List<string> mentions) = ResolveMentions(item.Caption, chat, item.Mentions);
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
        else
        {
            request["file_name"] = item.FileName;
            if (item.Thumb.Length > 0)
            {
                request["thumb"] = item.Thumb;
            }
        }
        if (item.ViewOnce && item.Kind is "image" or "video")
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

    private static string Size(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} bytes",
    };
}
