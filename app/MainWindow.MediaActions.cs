using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;

namespace WinZap;

/// <summary>
/// What WhatsApp's menu offers on a photo, video, voice message, file or
/// sticker: copy it, save it as, share it (Windows' share window), open it
/// with another app. Not downloaded yet, it is fetched first.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>What waits for a message's file to arrive.</summary>
    private readonly Dictionary<(string Chat, string Id), List<Func<string, Task>>> _whenDownloaded = new();

    private static bool HasMedia(MessageItem message) =>
        message.IsPicture || message.IsVideo || message.IsFile || message.Kind == "audio";

    /// <summary>Runs <paramref name="action"/> with the message's file, once
    /// it is here.</summary>
    private void WithMedia(MessageItem message, Func<string, Task> action)
    {
        if (message.MediaPath.Length > 0 && File.Exists(message.MediaPath))
        {
            _ = action(message.MediaPath);
            return;
        }
        (string, string) key = (message.Chat, message.Id);
        if (!_whenDownloaded.TryGetValue(key, out List<Func<string, Task>>? waiting))
        {
            _whenDownloaded[key] = waiting = new List<Func<string, Task>>();
        }
        waiting.Add(action);
        message.IsDownloading = true;
        Toast(Strings.T("Downloading…"), ToastKind.Info);
        Engine.GetMedia(message.Chat, message.Id);
    }

    /// <summary>From the "media" event: what waited for this file.</summary>
    private void DownloadedForAction(string chat, string id, string path)
    {
        if (!_whenDownloaded.Remove((chat, id), out List<Func<string, Task>>? waiting) || path.Length == 0)
        {
            return;
        }
        foreach (Func<string, Task> action in waiting)
        {
            _ = action(path);
        }
    }

    private void DownloadForActionFailed(string chat, string id)
    {
        if (_whenDownloaded.Remove((chat, id)))
        {
            Toast(Strings.T("It couldn't be downloaded. Try again in a moment."), ToastKind.Error);
        }
    }

    /// <summary>Windows' Downloads folder, wherever it was moved to. Its name
    /// on disk is the same in every language: Explorer alone translates it.</summary>
    private static string DownloadsFolder()
    {
        Guid downloads = new("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(in downloads, 0, IntPtr.Zero, out IntPtr path);
        try
        {
            return result == 0 && System.Runtime.InteropServices.Marshal.PtrToStringUni(path) is { Length: > 0 } folder
                ? folder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr user, out IntPtr path);

    /// <summary>One file at a time into Downloads: of several of the same
    /// name, each finds the ones before it there.</summary>
    private static readonly SemaphoreSlim SavingToDownloads = new(1);

    /// <summary>Download, as WhatsApp's: the file goes to the Downloads
    /// folder under its own name (numbered if one is there already).</summary>
    private async Task SaveToDownloadsAsync(MessageItem message, string path)
    {
        await SavingToDownloads.WaitAsync();
        try
        {
            string folder = DownloadsFolder();
            Directory.CreateDirectory(folder);
            string name = FileNames.Safe(message.FileName.Length > 0 ? message.FileName : Path.GetFileName(path), "WinZap");
            string target = Path.Combine(folder, name);
            for (int number = 1; File.Exists(target); number++)
            {
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({number}){Path.GetExtension(name)}");
            }
            await Task.Run(() => File.Copy(path, target));
            Toast(Strings.F($"Saved to Downloads: {Path.GetFileName(target)}"), ToastKind.Success);
        }
        catch (Exception error)
        {
            Toast(Strings.F($"It couldn't be saved: {error.Message}"), ToastKind.Error);
        }
        finally
        {
            SavingToDownloads.Release();
        }
    }

    /// <summary>A photo or sticker as a picture (and a file); anything else as a file.</summary>
    private Task CopyMediaAsync(MessageItem message, string path) =>
        CopyMediaFileAsync(path, message.IsPicture);

    /// <summary>Copies a downloaded media file to the clipboard, as a bitmap too when it is a picture.</summary>
    private async Task CopyMediaFileAsync(string path, bool isPicture)
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            var package = new DataPackage();
            if (isPicture)
            {
                package.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
            }
            package.SetStorageItems(new IStorageItem[] { file });
            Clipboard.SetContent(package);
            Toast(isPicture ? Strings.T("Photo copied") : Strings.T("Copied"), ToastKind.Success);
        }
        catch (Exception error)
        {
            Toast(Strings.F($"It couldn't be copied: {error.Message}"), ToastKind.Error);
        }
    }

    /// <summary>Whether it was saved; said in a toast, unless
    /// <paramref name="shown"/> where it was asked for.</summary>
    private async Task<bool> SaveMediaAsAsync(MessageItem message, string path, bool shown = false)
    {
        string extension = Path.GetExtension(path);
        string name = message.IsFile && message.FileName.Length > 0
            ? Path.GetFileNameWithoutExtension(FileNames.Safe(message.FileName, "WinZap"))
            : $"WinZap {DateTimeOffset.FromUnixTimeSeconds(message.Ts).LocalDateTime:yyyy-MM-dd HH.mm.ss}";
        var picker = new FileSavePicker { SuggestedFileName = name };
        if (message.IsSticker)
        {
            picker.FileTypeChoices.Add(Strings.T("PNG image"), new List<string> { ".png" });
            picker.FileTypeChoices.Add(Strings.T("WebP image"), new List<string> { ".webp" });
        }
        else
        {
            picker.FileTypeChoices.Add(
                extension.Length > 1
                    ? Strings.F($"{extension.TrimStart('.').ToUpperInvariant()} file")
                    : Strings.T("All files"),
                new List<string> { extension.Length > 1 ? extension : "." });
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? target = await picker.PickSaveFileAsync();
        if (target is null)
        {
            return false;
        }
        try
        {
            if (message.IsSticker
                && target.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                await ConvertStickerToPngAsync(path, target);
            }
            else
            {
                File.Copy(path, target.Path, overwrite: true);
            }
            if (!shown)
            {
                Toast(Strings.F($"Saved as {target.Name}"), ToastKind.Success);
            }
            return true;
        }
        catch (Exception error)
        {
            Ui.DropEmpty(target.Path);
            Toast(Strings.F($"It couldn't be saved: {error.Message}"), ToastKind.Error);
            return false;
        }
    }

    /// <summary>Decodes a sticker (WebP) and writes its first frame as a transparent PNG.</summary>
    private static async Task ConvertStickerToPngAsync(string sourcePath, StorageFile target)
    {
        StorageFile sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
        using IRandomAccessStream input = await sourceFile.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        using IRandomAccessStream output = await target.OpenAsync(FileAccessMode.ReadWrite);
        output.Size = 0;
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
    }

    /// <summary>"Open with": Windows asks which app.</summary>
    private async Task OpenWithAsync(string path)
    {
        if (!await TrustedToOpenAsync(path))
        {
            return;
        }
        try
        {
            var options = new LauncherOptions { DisplayApplicationPicker = true };
            WinRT.Interop.InitializeWithWindow.Initialize(options, WinRT.Interop.WindowNative.GetWindowHandle(this));
            await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path), options);
        }
        catch (Exception error)
        {
            Toast(Strings.F($"It couldn't be opened: {error.Message}"), ToastKind.Error);
        }
    }

    // --- Windows' share window ---------------------------------------------------

    private StorageFile? _sharing;

    /// <summary>Windows' share window, with the file: to Mail, Nearby
    /// sharing, another app.</summary>
    private async Task ShareMediaAsync(string path)
    {
        try
        {
            _sharing = await StorageFile.GetFileFromPathAsync(path);
            IntPtr window = WinRT.Interop.WindowNative.GetWindowHandle(this);
            // The projection's own helper for a desktop window's share
            // window (Native AOT safe, unlike a [ComImport] interface).
            DataTransferManager transfer = DataTransferManagerInterop.GetForWindow(window);
            transfer.DataRequested -= ShareRequested;
            transfer.DataRequested += ShareRequested;
            DataTransferManagerInterop.ShowShareUIForWindow(window);
        }
        catch (Exception error)
        {
            Toast(Strings.F($"Windows' share window couldn't be opened: {error.Message}"), ToastKind.Error);
        }
    }

    private void ShareRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        if (_sharing is null)
        {
            return;
        }
        args.Request.Data.Properties.Title = _sharing.Name;
        args.Request.Data.SetStorageItems(new IStorageItem[] { _sharing });
    }
}
