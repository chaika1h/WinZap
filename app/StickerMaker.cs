using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>Which files a new sticker is picked from.</summary>
internal enum StickerPickerKind
{
    All,
    Photo,
    Animated,
}

/// <summary>What the sticker maker asks of the window it opens in.</summary>
internal interface IStickerMakerHost
{
    /// <summary>The window's handle, for the file picker.</summary>
    nint Handle { get; }

    XamlRoot XamlRoot { get; }

    /// <summary>The chat open, which the sticker is sent to.</summary>
    ChatItem? OpenChat { get; }

    /// <summary>The message being replied to in that chat, if it is open and
    /// one is, taken from the reply bar: the sticker answers it.</summary>
    string? TakeReply(ChatItem chat);

    void Toast(string text, ToastKind kind);
}

/// <summary>
/// Makes a sticker of a photo, a GIF or a video: a file is picked (or
/// copied), cut and trimmed in <see cref="StickerDialog"/>, drawn into the
/// sticker's frames here, and handed to the engine, which encodes it under
/// WhatsApp's 500 KB and sends it. What it needs of the window is all in
/// <see cref="IStickerMakerHost"/>.
/// </summary>
internal sealed partial class StickerMaker(IStickerMakerHost host)
{
    private const int StickerSide = 512;
    private const int StickerMakerVideoFps = 12;
    private const int StickerMakerMaxGifFrames = 120;

    private static readonly string[] StickerPhotoExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];
    private static readonly string[] StickerAnimatedExtensions = [".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".gif", ".webp"];
    private static readonly string[] StickerAllExtensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv"];

    /// <summary>A file picked, and the maker opened on it.</summary>
    public async Task OpenAsync(StickerPickerKind kind = StickerPickerKind.All)
    {
        if (host.OpenChat is not ChatItem chat)
        {
            return;
        }
        if (await PickAsync(kind) is StorageFile file)
        {
            await OpenForFileAsync(chat, file, deleteSourceAfter: false);
        }
    }

    private async Task<StorageFile?> PickAsync(StickerPickerKind kind)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = kind == StickerPickerKind.Animated
                ? PickerLocationId.VideosLibrary
                : PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, host.Handle);
        string[] extensions = kind switch
        {
            StickerPickerKind.Photo => StickerPhotoExtensions,
            StickerPickerKind.Animated => StickerAnimatedExtensions,
            _ => StickerAllExtensions,
        };
        foreach (string ext in extensions)
        {
            picker.FileTypeFilter.Add(ext);
        }
        return await picker.PickSingleFileAsync();
    }

    /// <summary>Opens the Sticker Maker directly from a copied screenshot/image or media file on the clipboard.</summary>
    public async Task OpenFromClipboardAsync()
    {
        if (host.OpenChat is not ChatItem chat)
        {
            return;
        }
        try
        {
            DataPackageView data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.StorageItems))
            {
                IReadOnlyList<IStorageItem> items = await data.GetStorageItemsAsync();
                StorageFile? picked = items.OfType<StorageFile>()
                    .FirstOrDefault(f => StickerAllExtensions.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase));
                if (picked is not null)
                {
                    await OpenForFileAsync(chat, picked, deleteSourceAfter: false);
                    return;
                }
            }
            if (data.Contains(StandardDataFormats.Bitmap))
            {
                RandomAccessStreamReference bitmapRef = await data.GetBitmapAsync();
                using IRandomAccessStreamWithContentType stream = await bitmapRef.OpenReadAsync();
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
                using SoftwareBitmap softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                Directory.CreateDirectory(App.Outbox);
                string pngPath = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".png");
                await File.WriteAllBytesAsync(pngPath, Array.Empty<byte>());
                StorageFile pngFile = await StorageFile.GetFileFromPathAsync(pngPath);
                using (IRandomAccessStream output = await pngFile.OpenAsync(FileAccessMode.ReadWrite))
                {
                    output.Size = 0;
                    BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                    encoder.SetSoftwareBitmap(softwareBitmap);
                    await encoder.FlushAsync();
                }
                await OpenForFileAsync(chat, pngFile, deleteSourceAfter: true);
                return;
            }
            host.Toast(Strings.T("Copy an image, GIF, or video first."), ToastKind.Info);
        }
        catch (Exception error)
        {
            host.Toast(Strings.F($"Couldn't read the copied image: {error.Message}"), ToastKind.Error);
        }
    }

    private async Task OpenForFileAsync(ChatItem chat, StorageFile file, bool deleteSourceAfter)
    {
        try
        {
            await OpenCoreAsync(chat, file);
        }
        finally
        {
            if (deleteSourceAfter)
            {
                TryDelete(file.Path);
            }
        }
    }

    private async Task OpenCoreAsync(ChatItem chat, StorageFile file)
    {
        StickerWanted? wanted;
        try
        {
            StickerSource source = await StickerSource.OpenAsync(file);
            wanted = await StickerDialog.AskAsync(host.XamlRoot, source, () => PickAsync(StickerPickerKind.All));
        }
        catch (StickerSourceException error)
        {
            host.Toast(error.Message, ToastKind.Error);
            return;
        }
        catch (Exception error)
        {
            host.Toast(Strings.F($"That file can't be made into a sticker: {error.Message}"), ToastKind.Error);
            return;
        }
        if (wanted is not null)
        {
            await SendAsync(chat, wanted);
        }
    }

    private async Task SendAsync(ChatItem chat, StickerWanted wanted)
    {
        string? replyId = host.TakeReply(chat);
        host.Toast(Strings.T("Creating sticker…"), ToastKind.Info);
        StickerSource source = wanted.Source;
        StorageFile file = source.File;
        string? framesPath = null, audioPath = null;
        try
        {
            if (source.Kind == StickerSourceKind.Webp && wanted.Crop.Shape == StickerShape.Whole)
            {
                // A sticker as it is.
                Directory.CreateDirectory(App.Outbox);
                string copy = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".webp");
                await Task.Run(() => File.Copy(file.Path, copy, overwrite: true));
                Engine.SendWebSticker(chat.Id, copy, replyId);
                return;
            }
            switch (source.Kind)
            {
                case StickerSourceKind.Video:
                    double start = Math.Clamp(wanted.Start, 0, Math.Max(0, source.Seconds - 0.2));
                    double lasts = Math.Clamp(wanted.End - start, 0.2, Math.Min(StickerTrim.Longest, source.Seconds - start));
                    Task<string?>? audio = wanted.Sound ? Task.Run(() => ExtractTrimmedWavAsync(file, start, lasts)) : null;
                    try
                    {
                        framesPath = await Task.Run(() => BuildVideoStickerFramesAsync(
                            file, (uint)source.Width, (uint)source.Height, start, lasts, wanted.Crop));
                    }
                    finally
                    {
                        audioPath = audio is null ? null : await audio;
                    }
                    break;
                case StickerSourceKind.Gif:
                    framesPath = await Task.Run(() => BuildGifStickerFramesAsync(file, wanted.Crop));
                    break;
                case StickerSourceKind.Webp:
                    framesPath = await Task.Run(() => BuildWebpStickerFramesAsync(file, wanted.Crop));
                    break;
                default:
                    framesPath = await Task.Run(() => BuildStillStickerFramesAsync(file, wanted.Crop));
                    break;
            }
            Engine.SendCustomSticker(chat.Id, framesPath, audioPath, replyId);
        }
        catch (Exception error)
        {
            foreach (string? made in new[] { framesPath, audioPath })
            {
                if (made is not null)
                {
                    TryDelete(made);
                }
            }
            host.Toast(Strings.F($"That sticker couldn't be created: {error.Message}"), ToastKind.Error);
        }
    }
}
