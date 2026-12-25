using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// The photo on the viewer's stage. It is there the moment the viewer opens:
/// first the picture its bubble (or its tile in the filmstrip) shows already,
/// grown to the stage, then in its place the file's own, once decoded. That
/// one is decoded at the size it is drawn at, not the camera's, and again
/// whole only when zooming in, or a larger window, would show more than was
/// decoded.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The one on the stage, photo or a video's preview while it downloads.</summary>
    private ViewerItem? _photo;
    /// <summary>Counts the photos shown, so one decoded late, after another
    /// took its place, is dropped.</summary>
    private int _photoTurn;
    /// <summary>How many pixels across were decoded; 0 until the file's are.</summary>
    private int _photoPixels;
    /// <summary>Every pixel the file has is decoded, or being.</summary>
    private bool _photoWhole;

    /// <summary>An item on the stage: what there is of it now, then, with its
    /// file here (<paramref name="ready"/>), the file's own picture.</summary>
    private void ShowPhoto(ViewerItem item, bool ready)
    {
        // The same one again (its file arrived): what shows stays until then.
        if (!ReferenceEquals(_photo, item) || _viewerImage.Source is null)
        {
            _viewerImage.Source = item.Preview ?? FilmstripPicture(item);
        }
        _photo = item;
        _photoTurn++;
        _photoPixels = 0;
        _photoWhole = false;
        _viewerZoom.Visibility = ready || _viewerImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;
        _viewerGlide.Set(ZoomSpot.Whole);
        FitViewerImage();
        if (ready)
        {
            _ = DecodePhotoAsync(item, _photoTurn, whole: false);
        }
    }

    /// <summary>Nothing on the stage (a video plays there, or the viewer
    /// closed): the photo's memory goes too.</summary>
    private void ClearPhoto()
    {
        _photo = null;
        _photoTurn++;
        _photoPixels = 0;
        _viewerGlide.Stop();
        Motion.Cancel(_viewerImage);
        _viewerImage.Source = null;
    }

    /// <summary>A better preview came while the one showing waits for its
    /// file: in the last one's place once it is decoded, so that nothing
    /// goes blank between the two.</summary>
    private void PhotoPreviewChanged(ViewerItem item)
    {
        if (item.Preview is not ImageSource better)
        {
            return;
        }
        if (_viewerImage.Source is not null && better is BitmapImage { PixelWidth: 0 } coming)
        {
            coming.ImageOpened += (_, _) =>
            {
                if (ReferenceEquals(_photo, item) && _viewerRing.IsActive)
                {
                    _viewerImage.Source = coming;
                }
            };
            return;
        }
        _viewerImage.Source = better;
        _viewerZoom.Visibility = Visibility.Visible;
    }

    private async Task DecodePhotoAsync(ViewerItem item, int turn, bool whole)
    {
        var photo = new BitmapImage();
        int pixels;
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(item.Path);
            using IRandomAccessStream stream = await file.OpenReadAsync();
            // Its size, from the file's first bytes.
            BitmapDecoder header = await BitmapDecoder.CreateAsync(stream);
            if (turn != _photoTurn)
            {
                return;
            }
            pixels = (int)header.OrientedPixelWidth;
            int drawn = PhotoPixelsDrawn(header.OrientedPixelWidth, header.OrientedPixelHeight);
            // Not one the file says to turn on its side: which of its sides
            // the width would be is the decoder's to say.
            if (!whole && drawn < pixels && header.PixelWidth == header.OrientedPixelWidth)
            {
                photo.DecodePixelWidth = pixels = drawn;
            }
            else
            {
                whole = true;
            }
            stream.Seek(0);
            await photo.SetSourceAsync(stream);
        }
        catch (Exception)
        {
            // The one decoded for the stage stays, should the whole one fail.
            if (turn != _photoTurn || _photoPixels > 0)
            {
                return;
            }
            photo = new BitmapImage(new Uri(item.Path));
            pixels = int.MaxValue;
            whole = true;
        }
        if (turn != _photoTurn)
        {
            return;
        }
        bool blank = _viewerImage.Source is null or BitmapImage { PixelWidth: 0 };
        _viewerImage.Source = photo;
        _photoPixels = pixels;
        _photoWhole = whole;
        if (blank)
        {
            Motion.FadeIn(_viewerImage);
        }
        SharpenPhoto();
    }

    /// <summary>How many of the screen's pixels a photo of this size is
    /// across on the stage, whole.</summary>
    private int PhotoPixelsDrawn(double wide, double tall)
    {
        // Not laid out yet, the first time: the window's own size, a little more.
        double room = _viewerZoom.ViewportWidth > 1 ? _viewerZoom.ViewportWidth : Root.ActualWidth;
        double height = _viewerZoom.ViewportHeight > 1 ? _viewerZoom.ViewportHeight : Root.ActualHeight;
        double across = Math.Min(room, height * wide / Math.Max(1, tall));
        return Math.Max(1, (int)Math.Ceiling(across * MessageItem.PixelsPerPoint));
    }

    /// <summary>Zoomed in, or the window made larger, past what was decoded
    /// for the stage: the whole photo, once.</summary>
    private void SharpenPhoto()
    {
        if (_photoWhole || _photoPixels == 0 || _photo is not ViewerItem item
            || _viewerImage.ActualWidth * _viewerZoom.ZoomFactor * MessageItem.PixelsPerPoint <= _photoPixels * 1.1)
        {
            return;
        }
        _photoWhole = true;
        _ = DecodePhotoAsync(item, _photoTurn, whole: true);
    }
}
