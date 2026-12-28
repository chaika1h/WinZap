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
        // Gone back to, the last one is there still, if it wasn't zoomed into.
        if (_photo is ViewerItem last && !ReferenceEquals(last, item) && _photoPixels > 0 && _viewerImage.Source is BitmapImage { DecodePixelWidth: > 0 } kept)
        {
            _photosBeside[last] = new DecodedPhoto(kept, _photoPixels, false);
        }
        DecodedPhoto? beside = null;
        if (ready)
        {
            _photosBeside.Remove(item, out beside);
        }
        // The same one again (its file arrived): what shows stays until then.
        if (!ReferenceEquals(_photo, item) || _viewerImage.Source is null)
        {
            Motion.Cancel(_viewerVeil);
            _viewerVeil.Source = null;
            _viewerImage.Source = beside?.Picture ?? item.Preview ?? FilmstripPicture(item);
        }
        _photo = item;
        _photoTurn++;
        _photoPixels = 0;
        _photoWhole = false;
        _viewerZoom.Visibility = ready || _viewerImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;
        _viewerGlide.Set(ZoomSpot.Whole);
        FitViewerImage();
        SyncViewerNear();
        if (beside is not null)
        {
            PutPhoto(beside);
            SharpenPhoto();
            ReadyPhotosBeside(_photoTurn);
        }
        else if (ready)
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
        Motion.Cancel(_viewerVeil);
        _viewerVeil.Source = null;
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

    /// <summary>One decoded: its picture, how many pixels across, and whether
    /// those are all it has.</summary>
    private sealed record DecodedPhoto(BitmapImage Picture, int Pixels, bool Whole);

    private async Task<DecodedPhoto?> DecodeAsync(ViewerItem item, bool whole)
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(item.Path);
            using IRandomAccessStream stream = await file.OpenReadAsync();
            // Its size, from the file's first bytes.
            BitmapDecoder header = await BitmapDecoder.CreateAsync(stream);
            int pixels = (int)header.OrientedPixelWidth;
            if (item.Width <= 0 || item.Height <= 0)
            {
                // The message didn't say its size: now there is a shape for it.
                (item.Width, item.Height) = ((int)header.OrientedPixelWidth, (int)header.OrientedPixelHeight);
                if (ReferenceEquals(_photo, item))
                {
                    FitViewer();
                }
            }
            var photo = new BitmapImage();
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
            return new DecodedPhoto(photo, pixels, whole);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task DecodePhotoAsync(ViewerItem item, int turn, bool whole)
    {
        DecodedPhoto? photo = await DecodeAsync(item, whole);
        if (turn != _photoTurn)
        {
            return;
        }
        if (photo is null)
        {
            // The one decoded for the stage stays, should the whole one fail.
            if (_photoPixels > 0)
            {
                return;
            }
            photo = new DecodedPhoto(new BitmapImage(new Uri(item.Path)), int.MaxValue, true);
        }
        PutPhoto(photo);
        SharpenPhoto();
        ReadyPhotosBeside(turn);
    }

    /// <summary>The photo's own picture in the place of what showed until now.</summary>
    private void PutPhoto(DecodedPhoto photo)
    {
        ImageSource? was = _viewerImage.Source;
        bool blank = was is null or BitmapImage { PixelWidth: 0 };
        bool first = _photoPixels == 0;
        _viewerImage.Source = photo.Picture;
        _photoPixels = photo.Pixels;
        _photoWhole = photo.Whole;
        if (blank)
        {
            Motion.FadeIn(_viewerImage);
        }
        else if (first && Motion.Enabled && was is BitmapImage { PixelWidth: var small } && small < photo.Pixels * 0.6)
        {
            // The small picture it came with clears into the photo.
            _viewerVeil.Source = was;
            _viewerVeil.Opacity = 0;
            var clears = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            clears.Children.Add(Motion.Tween(_viewerVeil, "Opacity", 1, 0, Motion.Slower, Motion.EasyEase));
            clears.Completed += (_, _) =>
            {
                if (ReferenceEquals(_viewerVeil.Source, was))
                {
                    _viewerVeil.Source = null;
                }
            };
            Motion.Play(_viewerVeil, clears);
        }
    }

    // --- the ones beside it ----------------------------------------------------------

    /// <summary>The photos before and after, as large as the stage: gone to,
    /// they are there at once, not their small picture first.</summary>
    private readonly Dictionary<ViewerItem, DecodedPhoto> _photosBeside = new(ReferenceEqualityComparer.Instance);

    /// <summary>Decoded once the one showing rests a moment, not while they
    /// are gone through; what is no longer beside it is let go.</summary>
    private async void ReadyPhotosBeside(int turn)
    {
        await Task.Delay(Motion.Slower + 100);
        if (turn != _photoTurn || !_viewerOpen)
        {
            return;
        }
        List<ViewerItem> beside = new[] { _viewerIndex + 1, _viewerIndex - 1 }
            .Where(index => index >= 0 && index < _viewerItems.Count)
            .Select(index => _viewerItems[index])
            .Where(item => item.Kind == "image" && item.Path.Length > 0)
            .ToList();
        foreach (ViewerItem far in _photosBeside.Keys.Where(item => !beside.Contains(item)).ToList())
        {
            _photosBeside.Remove(far);
        }
        foreach (ViewerItem item in beside)
        {
            if (_photosBeside.ContainsKey(item) || !File.Exists(item.Path))
            {
                continue;
            }
            DecodedPhoto? photo = await DecodeAsync(item, whole: false);
            if (turn != _photoTurn || !_viewerOpen)
            {
                return;
            }
            if (photo is not null)
            {
                _photosBeside[item] = photo;
            }
        }
    }

    /// <summary>How many of the screen's pixels a photo of this size is
    /// across on the stage, whole.</summary>
    private int PhotoPixelsDrawn(double wide, double tall)
    {
        (double room, double height) = (ViewerSpace.Width, ViewerSpace.Height);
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
