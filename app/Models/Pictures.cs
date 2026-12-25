using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinZap;

internal static class Pictures
{
    /// <summary>A file's picture at about <paramref name="size"/> pixels
    /// wide; null for no file.</summary>
    /// <param name="anew">The file was written again: not what Windows still
    /// has of it.</param>
    public static ImageSource? Load(string path, int size, bool anew = false)
    {
        if (path.Length == 0 || !File.Exists(path))
        {
            return null;
        }
        return new BitmapImage
        {
            DecodePixelWidth = size,
            CreateOptions = anew ? BitmapCreateOptions.IgnoreImageCache : BitmapCreateOptions.None,
            UriSource = new Uri(path),
        };
    }

    /// <summary>A file's picture, decoded before it is handed back, so it
    /// shows the moment it is set (nothing blank, no letters, in between);
    /// null for no file or one that doesn't decode.</summary>
    public static async Task<ImageSource?> LoadReadyAsync(string path, int size)
    {
        if (path.Length == 0 || !File.Exists(path))
        {
            return null;
        }
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenReadAsync();
            var image = new BitmapImage { DecodePixelWidth = size };
            await image.SetSourceAsync(stream);
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>A small picture from its bytes (a JPEG preview), decoded as
    /// it is set.</summary>
    public static ImageSource FromBytes(byte[] bytes)
    {
        var image = new BitmapImage();
        var stream = new InMemoryRandomAccessStream();
        _ = Fill();
        return image;

        async Task Fill()
        {
            try
            {
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                await image.SetSourceAsync(stream);
            }
            catch (Exception)
            {
                // A broken preview: the tile stays plain.
            }
            finally
            {
                stream.Dispose();
            }
        }
    }
}
