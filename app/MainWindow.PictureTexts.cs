using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace WinZap;

/// <summary>
/// What is written in photos, for the search to find (a receipt by its
/// amount): Windows reads those on this PC one after the other, slowly, and
/// the engine keeps the words in the archive. It waits for whatever matters
/// more: a call, a history that is coming in, a battery that is low.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Asked for at once.</summary>
    private const int PicturesAtOnce = 20;
    /// <summary>Between two of them: nobody at the PC, somebody, and on battery.</summary>
    private const int ReadAloneMs = 400, ReadBesideMs = 2_500, ReadOnBatteryMs = 8_000;
    /// <summary>A larger one is left out: what others send is opened here
    /// without anybody asking for it.</summary>
    private const ulong ReadMostPixels = 50_000_000;

    private DispatcherTimer? _picturesTimer;
    private bool _picturesReading;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Plugged, Battery, Left, Saver;
        public int LeftSeconds, FullSeconds;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out PowerStatus status);

    private static (bool OnBattery, bool Saves) Power() =>
        GetSystemPowerStatus(out PowerStatus status) ? (status.Plugged == 0, status.Saver == 1) : (false, false);

    private void StartPictureTexts()
    {
        _picturesTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _picturesTimer.Tick += (_, _) =>
        {
            if (!_picturesReading && MayReadPictures())
            {
                Engine.GetPicturesToRead(PicturesAtOnce);
            }
        };
        _picturesTimer.Start();
    }

    private bool MayReadPictures() =>
        !_quitting && !_warming && _syncHigh < 0 && !_backupBusy && _callWindow is not { Ended: false } && !Power().Saves;

    /// <summary>The "pictures_to_read" event: read one by one, and then the
    /// next are asked for; none are left when none come.</summary>
    private async void PicturesToRead(JsonElement json)
    {
        List<(string Chat, string Id, string Path)> pictures = json.GetProperty("pictures").EnumerateArray()
            .Select(picture => (Text(picture, "chat"), Text(picture, "id"), Text(picture, "path"))).ToList();
        if (_picturesReading || pictures.Count == 0)
        {
            return;
        }
        if (TextReader(OcrEngine.AvailableRecognizerLanguages) is not OcrEngine reader)
        {
            // Windows has no language to read with: not before the next start.
            _picturesTimer?.Stop();
            return;
        }
        _picturesReading = true;
        bool more = true;
        foreach ((string chat, string id, string path) in pictures)
        {
            if (!MayReadPictures())
            {
                more = false;
                break;
            }
            string text = "";
            try
            {
                if (File.Exists(path) && await IsReadableAsync(path))
                {
                    text = TextOf((await ReadImageAsync(path, reader)).Lines);
                }
            }
            catch (Exception)
            {
                // Not a picture Windows can open: it says nothing.
            }
            Engine.PictureRead(chat, id, text);
            await Task.Delay(Power().OnBattery ? ReadOnBatteryMs : Untouched() >= TimeSpan.FromMinutes(1) ? ReadAloneMs : ReadBesideMs);
        }
        _picturesReading = false;
        if (more && MayReadPictures())
        {
            Engine.GetPicturesToRead(PicturesAtOnce);
        }
        else if (!AppWindow.IsVisible)
        {
            TrimSoon();
        }
    }

    private static Task<bool> IsReadableAsync(string path) => Task.Run(async () =>
    {
        using FileStream file = File.OpenRead(path);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        return (ulong)decoder.PixelWidth * decoder.PixelHeight is > 0 and <= ReadMostPixels;
    });
}
