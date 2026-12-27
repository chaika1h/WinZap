using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// A PDF's card shows its first page sharp: once the file is here, the page
/// is drawn by PDFium the card's width, in place of the small blurred
/// picture WhatsApp sends with a document (and for one sent without any).
/// What is drawn is kept a while, so a chat opened again shows it at once.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>First pages drawn, as PNG, by file, the newest last.</summary>
    private static readonly Dictionary<string, byte[]> DocPreviews = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> DocPreviewOrder = new();
    private static readonly Dictionary<string, Task<byte[]?>> DocPreviewsInFlight = new(StringComparer.OrdinalIgnoreCase);
    private const int DocPreviewsKept = 48;

    /// <summary>The card's first page drawn sharp, once, when it is a PDF that is here.</summary>
    private async void DrawDocPreview(MessageItem message)
    {
        if (message.DocPreviewDrawn || !message.IsFile || message.Kind != "document")
        {
            return;
        }
        if (message.MediaPath.Length == 0 || !File.Exists(message.MediaPath))
        {
            message.NoFirstPage();
            return;
        }
        message.DocPreviewDrawn = true;
        string path = message.MediaPath;
        try
        {
            if (!DocPreviews.TryGetValue(path, out byte[]? png))
            {
                if (!PdfReader.IsPdf(path))
                {
                    message.NoFirstPage();
                    return;
                }
                if (!DocPreviewsInFlight.TryGetValue(path, out Task<byte[]?>? pending))
                {
                    pending = FirstPagePngAsync(path);
                    DocPreviewsInFlight[path] = pending;
                }
                try
                {
                    png = await pending;
                }
                finally
                {
                    if (DocPreviewsInFlight.TryGetValue(path, out Task<byte[]?>? current) && ReferenceEquals(current, pending))
                    {
                        DocPreviewsInFlight.Remove(path);
                    }
                }
                if (png is null)
                {
                    message.NoFirstPage();
                    return;
                }
                if (!DocPreviews.ContainsKey(path))
                {
                    DocPreviewOrder.AddLast(path);
                }
                DocPreviews[path] = png;
                while (DocPreviewOrder.Count > DocPreviewsKept && DocPreviewOrder.First is LinkedListNode<string> oldest)
                {
                    DocPreviews.Remove(oldest.Value);
                    DocPreviewOrder.RemoveFirst();
                }
            }
            message.ShowThumb(png);
        }
        catch (Exception)
        {
            // A locked or damaged PDF keeps the picture it came with.
            message.NoFirstPage();
        }
    }

    /// <summary>A PDF's first page as a PNG: twice the card's width (sharp
    /// on a scaled screen), only its upper part, which is all the card shows.</summary>
    private static async Task<byte[]?> FirstPagePngAsync(string path)
    {
        if (await PdfiumDocument.RenderFirstPageAsync(path, 720, maxHeightRatio: 0.6) is not PdfBitmap drawn)
        {
            return null;
        }
        using var stream = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)drawn.Width, (uint)drawn.Height, 96, 96, drawn.Pixels);
        await encoder.FlushAsync();
        byte[] png = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(png.AsBuffer(), (uint)png.Length, InputStreamOptions.None);
        return png;
    }

    /// <summary>Out of sight: cached PDF first-page PNGs let go.</summary>
    private static void ClearDocPreviews()
    {
        DocPreviews.Clear();
        DocPreviewOrder.Clear();
    }
}
