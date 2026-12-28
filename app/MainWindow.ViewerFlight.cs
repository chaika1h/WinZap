using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// How a photo comes to the viewer and leaves it: out of its bubble in the
/// chat, or its tile in a gallery, growing to its place, and back into it as
/// the viewer closes; from one to the next, the last one goes to its side as
/// the new one comes from the other. And the light behind it, of its own
/// colours.
/// </summary>
public sealed partial class MainWindow
{
    private const double ViewerCorner = 10;
    /// <summary>How far aside the photos before and after wait, of the
    /// window's width, and how much smaller they are.</summary>
    private const double ViewerWaits = 0.62, ViewerWaitsSmall = 0.86;

    /// <summary>What the photo shows in: placed and zoomed whole, with what
    /// is picked out on it.</summary>
    private Grid _viewerFrame = null!;
    private readonly CompositeTransform _viewerMove = new();
    private readonly CompositeTransform _videoMove = new();

    /// <summary>One on its way out: a picture of it, since what showed it
    /// shows the next one already, or nothing.</summary>
    private Border _viewerGhost = null!;
    private Image _viewerGhostImage = null!;
    private readonly CompositeTransform _viewerGhostMove = new();

    private Border BuildViewerGhost()
    {
        _viewerGhostImage = new Image { Stretch = Stretch.UniformToFill };
        _viewerGhost = new Border
        {
            CornerRadius = new CornerRadius(ViewerCorner),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            RenderTransform = _viewerGhostMove,
            Child = _viewerGhostImage,
        };
        return _viewerGhost;
    }

    // --- places -------------------------------------------------------------------

    /// <summary>What lies under the photo: the line, and its caption.</summary>
    private double ViewerFoot
    {
        get
        {
            double foot = ViewerLineUnder + ViewerLineHigh + 12;
            if (_viewerCaption.Text.Length > 0)
            {
                Thickness round = _viewerCaption.Margin;
                _viewerCaption.Measure(new Size(Math.Max(100, Root.ActualWidth), double.PositiveInfinity));
                foot += Math.Max(20, _viewerCaption.DesiredSize.Height - round.Top - round.Bottom) + 4;
            }
            return foot;
        }
    }

    /// <summary>What there is for the photo, on the stage: known before the
    /// viewer is laid out, which it isn't as it opens.</summary>
    private Rect ViewerSpace
    {
        get
        {
            double wide = Root.ActualWidth, high = Root.ActualHeight - ViewerTitleHigh;
            double aside = wide < ViewerNarrow ? ViewerAsideNarrow : ViewerAside;
            return new Rect(aside, ViewerAbove, Math.Max(1, wide - 2 * aside), Math.Max(1, high - ViewerAbove - ViewerFoot));
        }
    }

    /// <summary>In the middle of the space, as large as it goes; one smaller
    /// than it (<paramref name="most"/>), as large as it is.</summary>
    private static Rect Within(Rect space, double wide, double high, double most = double.PositiveInfinity)
    {
        double scale = Math.Min(most, Math.Min(space.Width / wide, space.Height / high));
        (wide, high) = (Math.Max(1, Math.Round(wide * scale)), Math.Max(1, Math.Round(high * scale)));
        return new Rect(space.X + (space.Width - wide) / 2, space.Y + (space.Height - high) / 2, wide, high);
    }

    /// <summary>Where a photo stands when it is whole.</summary>
    private Rect PhotoPlace(ViewerItem? item)
    {
        Rect space = ViewerSpace;
        double wide = item?.Width ?? 0, high = item?.Height ?? 0;
        if (wide > 0 && high > 0)
        {
            return Within(space, wide, high, most: 1);
        }
        // Not known yet: the shape of the small picture it came with, but not
        // its size.
        return _viewerImage.Source is BitmapImage { PixelWidth: > 0 } shown ? Within(space, shown.PixelWidth, shown.PixelHeight) : space;
    }

    /// <summary>Where an item's small picture is, on the stage's own measure:
    /// the whole photo laid over it (a bubble or a tile shows the middle of a
    /// tall one), and the part of that which is seen, the rest being cut by
    /// the bubble, or under the message box or a gallery's edge. Null when it
    /// isn't in sight; or, <paramref name="anywhere"/>, only when there is
    /// none: out of sight, nothing is seen of it, at the edge it went over.</summary>
    private (Rect Photo, Rect Seen)? SmallPlace(ViewerItem item, Rect photo, bool anywhere = false)
    {
        if (_viewerSmall?.Invoke(item) is not (Rect place, Rect within))
        {
            return null;
        }
        (double left, double right) = (Math.Clamp(place.Left, within.Left, within.Right), Math.Clamp(place.Right, within.Left, within.Right));
        (double top, double bottom) = (Math.Clamp(place.Top, within.Top, within.Bottom), Math.Clamp(place.Bottom, within.Top, within.Bottom));
        var seen = new Rect(left, top, right - left, bottom - top);
        if (!anywhere && (seen.Width <= 0 || seen.Height < place.Height * 0.3))
        {
            return null;
        }
        double scale = Math.Max(place.Width / photo.Width, place.Height / photo.Height);
        (double wide, double high) = (photo.Width * scale, photo.Height * scale);
        return (new Rect(place.X + (place.Width - wide) / 2, place.Y - ViewerTitleHigh + (place.Height - high) / 2, wide, high),
            new Rect(seen.X, seen.Y - ViewerTitleHigh, seen.Width, seen.Height));
    }

    /// <summary>A message's picture in the open chat, seen through its list.</summary>
    private (Rect Place, Rect Seen)? InChat(ViewerItem item)
    {
        if (item.Message is not MessageItem message || _open?.Id != item.Chat)
        {
            return null;
        }
        MessageItem? row = Messages.FirstOrDefault(each => ReferenceEquals(each, message) || (each.IsAlbum && each.AlbumItems.Contains(message)));
        if (row is null || MessageList.ContainerFromItem(row) is not ListViewItem { ActualHeight: > 0 } shown)
        {
            return null;
        }
        int tile = row.IsAlbum ? Math.Clamp(row.AlbumItems.ToList().IndexOf(message), 0, 3) : -1;
        return FindTagged(shown, tile < 0 ? "picture" : $"album{tile}") is FrameworkElement picture
            && PlaceInWindow(picture) is { } place && PlaceInWindow(MessageList) is { } seen
                ? (place, seen)
                : null;
    }

    /// <summary>Where an element lies in the window; null for one that isn't
    /// in it.</summary>
    private Rect? PlaceInWindow(FrameworkElement element)
    {
        if (!element.IsLoaded || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return null;
        }
        try
        {
            return element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        catch (ArgumentException)
        {
            // Just taken off the window.
            return null;
        }
    }

    /// <summary>A place beside the photo's, where the one before (-1) or
    /// after (1) waits.</summary>
    private Rect Beside(Rect photo, int side) => Shrunk(new Rect(photo.X + side * Root.ActualWidth * ViewerWaits, photo.Y, photo.Width, photo.Height), ViewerWaitsSmall);

    private static Rect Shrunk(Rect place, double by) =>
        new(place.X + place.Width * (1 - by) / 2, place.Y + place.Height * (1 - by) / 2, place.Width * by, place.Height * by);

    // --- motion --------------------------------------------------------------------

    /// <summary>An element that lies at <paramref name="lies"/> seen going
    /// from one place to another, after waiting there (<paramref name="after"/>
    /// milliseconds). Its own values must be where it ends.</summary>
    private static Storyboard Fly(FrameworkElement element, CompositeTransform move, Rect lies, Rect from, Rect to,
        double seenFrom, double seenTo, int milliseconds, (double, double, double, double) curve, int after = 0)
    {
        var story = new Storyboard();
        void Go(string property, double start, double end) => story.Children.Add(Motion.Tween(move, property, start, end, milliseconds, curve, after: after));
        Go("TranslateX", from.X - lies.X, to.X - lies.X);
        Go("TranslateY", from.Y - lies.Y, to.Y - lies.Y);
        Go("ScaleX", from.Width / lies.Width, to.Width / lies.Width);
        Go("ScaleY", from.Height / lies.Height, to.Height / lies.Height);
        if (seenFrom != seenTo)
        {
            story.Children.Add(Motion.Tween(element, "Opacity", seenFrom, seenTo, Math.Min(milliseconds, Motion.Gentle), Motion.DecelerateMin));
        }
        return story;
    }

    /// <summary>All of the stage.</summary>
    private Rect ViewerWhole => new(0, 0, Math.Max(1, Root.ActualWidth), Math.Max(1, Root.ActualHeight - ViewerTitleHigh));

    /// <summary>With a flight out of a small picture or back into it: the stage
    /// cut to what that shows at its end, and to nothing less than all of it at
    /// the other. A photo half under the message box slides out from under it;
    /// flown whole, it lay over the box, and was cut all at once as it landed.</summary>
    private void CutWith(Storyboard story, Rect from, Rect to, int milliseconds, (double, double, double, double) curve, int after = 0)
    {
        Rect whole = ViewerWhole;
        var move = new CompositeTransform { TranslateX = to.X, TranslateY = to.Y, ScaleX = to.Width / whole.Width, ScaleY = to.Height / whole.Height };
        var cut = new RectangleGeometry { Rect = whole, Transform = move };
        _viewerStage.Clip = cut;
        void Go(string property, double start, double end) => story.Children.Add(Motion.Tween(move, property, start, end, milliseconds, curve, after: after));
        Go("TranslateX", from.X, to.X);
        Go("TranslateY", from.Y, to.Y);
        Go("ScaleX", from.Width / whole.Width, to.Width / whole.Width);
        Go("ScaleY", from.Height / whole.Height, to.Height / whole.Height);
        story.Completed += (_, _) =>
        {
            if (to == whole && ReferenceEquals(_viewerStage.Clip, cut))
            {
                _viewerStage.Clip = null;
            }
        };
    }

    /// <summary>What shows the item now, its transform, and where it is.</summary>
    private (FrameworkElement Element, CompositeTransform Move, Rect Lies)? ViewerShown()
    {
        if (_videoHost.Visibility == Visibility.Visible)
        {
            return _videoIsAudio ? null : (_videoStack, _videoMove, Within(ViewerSpace, _videoFrame.Width, _videoFrame.Height, most: 1));
        }
        return _viewerZoom.Visibility == Visibility.Visible && _viewerImage.Source is not null ? (_viewerFrame, _viewerMove, PhotoPlace(_photo)) : null;
    }

    /// <summary>A picture of what shows now, and where, to be sent off once
    /// something else shows; null when there is none.</summary>
    private (ImageSource Picture, Rect Place)? ViewerLeaving()
    {
        if (ViewerShown() is not { } shown)
        {
            return null;
        }
        ImageSource? picture = ReferenceEquals(shown.Element, _viewerFrame) ? _viewerImage.Source : _videoPoster.Source;
        if (picture is null)
        {
            return null;
        }
        Rect place = shown.Lies;
        if (_viewerNear && shown.Element.ActualWidth > 0)
        {
            place = shown.Element.TransformToVisual(_viewerStage).TransformBounds(new Rect(0, 0, shown.Element.ActualWidth, shown.Element.ActualHeight));
        }
        return (picture, place);
    }

    /// <param name="cut">What is seen of it where it lands, when that isn't all.</param>
    /// <returns>What moves it; null with animations off.</returns>
    private Storyboard? SendGhost((ImageSource Picture, Rect Place) leaving, Rect to, double seen, int milliseconds, Action? done = null, Rect? cut = null)
    {
        DropGhost();
        if (!Motion.Enabled)
        {
            done?.Invoke();
            return null;
        }
        _viewerGhostImage.Source = leaving.Picture;
        _viewerGhost.Width = to.Width;
        _viewerGhost.Height = to.Height;
        _viewerGhost.Margin = new Thickness(to.X, to.Y, -to.Width, -to.Height);
        _viewerGhost.Opacity = seen;
        _viewerGhost.Visibility = Visibility.Visible;
        Storyboard story = Fly(_viewerGhost, _viewerGhostMove, to, leaving.Place, to, 1, seen, milliseconds, Motion.DecelerateMax);
        if (cut is Rect small)
        {
            CutWith(story, ViewerWhole, small, milliseconds, Motion.DecelerateMax);
        }
        int turn = _viewerGhostTurn;
        story.Completed += (_, _) =>
        {
            if (turn == _viewerGhostTurn)
            {
                done?.Invoke();
                DropGhost();
            }
        };
        Motion.Play(_viewerGhost, story);
        return story;
    }

    /// <summary>The chat behind can be scrolled while the photo is on its way
    /// back into it: it goes to where its bubble is by then, and under the
    /// message box with it. It had come down on whatever was there. Until
    /// something moves, <paramref name="story"/> takes it there; from then on
    /// each frame does.</summary>
    /// <param name="photo">The photo's place in the viewer.</param>
    /// <param name="from">Where it left from, and <paramref name="to"/>, where to.</param>
    private void FollowSmall(ViewerItem item, Rect photo, Storyboard story, Rect from, (Rect Photo, Rect Seen) to, int milliseconds, Action done)
    {
        Rect whole = ViewerWhole;
        (Rect Photo, Rect Seen) now = to;
        int turn = _viewerGhostTurn;
        double reached = 0;
        System.Diagnostics.Stopwatch? since = null;
        CompositionTarget.Rendering += Frame;

        void Frame(object? sender, object args)
        {
            if (turn != _viewerGhostTurn)
            {
                // Landed, or another was sent.
                CompositionTarget.Rendering -= Frame;
                return;
            }
            (Rect Photo, Rect Seen)? place = SmallPlace(item, photo, anywhere: true);
            now = place ?? now;
            if (since is null)
            {
                if (place is not null && Math.Abs(now.Photo.X - to.Photo.X) < 0.5 && Math.Abs(now.Photo.Y - to.Photo.Y) < 0.5)
                {
                    return;
                }
                reached = story.GetCurrentTime().TotalMilliseconds;
                since = System.Diagnostics.Stopwatch.StartNew();
                // Its end isn't the photo's any more.
                turn = ++_viewerGhostTurn;
                Motion.Cancel(_viewerGhost);
            }
            double moment = Math.Min(1, (reached + since.Elapsed.TotalMilliseconds) / milliseconds);
            Put(Motion.At(Motion.DecelerateMax, moment));
            if (moment >= 1)
            {
                CompositionTarget.Rendering -= Frame;
                done();
                DropGhost();
            }
            else if (place is null)
            {
                // Another chat was opened, or it was scrolled far away.
                CompositionTarget.Rendering -= Frame;
                Motion.Fade(_viewerGhost, 0, Motion.Faster, Motion.EasyEase, () =>
                {
                    if (turn == _viewerGhostTurn)
                    {
                        done();
                        DropGhost();
                    }
                });
            }
        }

        void Put(double along)
        {
            Rect at = Between(from, now.Photo, along);
            (_viewerGhostMove.TranslateX, _viewerGhostMove.TranslateY) = (at.X - to.Photo.X, at.Y - to.Photo.Y);
            (_viewerGhostMove.ScaleX, _viewerGhostMove.ScaleY) = (at.Width / to.Photo.Width, at.Height / to.Photo.Height);
            _viewerStage.Clip = new RectangleGeometry { Rect = Between(whole, now.Seen, along) };
        }

        static Rect Between(Rect one, Rect other, double along)
        {
            double At(double start, double end) => start + ((end - start) * along);
            return new Rect(At(one.X, other.X), At(one.Y, other.Y), At(one.Width, other.Width), At(one.Height, other.Height));
        }
    }

    /// <summary>Counts those sent, so the end of one doesn't take the next.</summary>
    private int _viewerGhostTurn;

    private void DropGhost()
    {
        _viewerGhostTurn++;
        Motion.Cancel(_viewerGhost);
        // Moved by hand (FollowSmall), these were its own.
        (_viewerGhostMove.TranslateX, _viewerGhostMove.TranslateY, _viewerGhostMove.ScaleX, _viewerGhostMove.ScaleY) = (0, 0, 1, 1);
        _viewerStage.Clip = null;
        _viewerGhost.Visibility = Visibility.Collapsed;
        _viewerGhostImage.Source = null;
    }

    /// <summary>Over what darkens the window behind the Media window, while a
    /// photo flies out of that or back: it was grey until it had arrived.
    /// Else where the viewer always is, under the toasts.</summary>
    private void LiftViewer(bool over) => Canvas.SetZIndex(_viewer, over ? Veil.Lies + 1 : 100);

    /// <summary>The viewer opens: what it shows grows out of its small picture, or
    /// with none in sight a little out of the middle, and the rest comes in
    /// round it.</summary>
    private void FlyIn()
    {
        DropGhost();
        LiftViewer(_viewerBackToMedia && Motion.Enabled);
        if (!Motion.Enabled)
        {
            return;
        }
        if (_viewerBackToMedia)
        {
            Later(Veil.Goes, () =>
            {
                if (_viewerOpen)
                {
                    LiftViewer(false);
                }
            });
        }
        if (ViewerShown() is { } shown)
        {
            (Rect Photo, Rect Seen)? small = SmallPlace(_viewerItems[_viewerIndex], shown.Lies);
            int time = small is null ? Motion.Gentle : Motion.Slower;
            // The Media window lies over it until it has faded: then the photo
            // is there, just where its tile was, and grows.
            int after = small is not null && _viewerBackToMedia ? Motion.Faster : 0;
            Storyboard story = Fly(shown.Element, shown.Move, shown.Lies, small?.Photo ?? Shrunk(shown.Lies, 0.94), shown.Lies,
                small is null ? 0 : 1, 1, time, Motion.DecelerateMax, after);
            if (small is { } from)
            {
                CutWith(story, from.Seen, ViewerWhole, time, Motion.DecelerateMax, after);
            }
            Motion.Play(shown.Element, story);
        }
        Motion.FadeIn(_viewerLight);
        Motion.SlideUp(_viewerLine, 14, Motion.Slow);
        foreach (FrameworkElement part in new FrameworkElement[] { _viewerCaption, _viewerShut.View, _viewerBefore.View, _viewerAfter.View })
        {
            Motion.FadeIn(part);
        }
    }

    /// <summary>The viewer closes: what it showed goes back into its small
    /// picture, or fades a little smaller where it is; then <paramref name="gone"/>.</summary>
    private void FlyOut((ImageSource Picture, Rect Place)? leaving, (Rect Photo, Rect Seen)? small, ViewerItem closing, Action gone)
    {
        if (!Motion.Enabled)
        {
            gone();
            return;
        }
        if (leaving is not { } last)
        {
            Motion.Fade(_viewer, 0, Motion.Fast, Motion.DecelerateMin, gone);
            return;
        }
        foreach (FrameworkElement part in new FrameworkElement[] { _viewerLight, _viewerLine, _viewerCaption, _viewerShut.View, _viewerBefore.View, _viewerAfter.View })
        {
            Motion.Fade(part, 0, Motion.Fast, Motion.EasyEase);
        }
        // Unseen, but there: a view that isn't can't be told to be whole again,
        // and the next photo would open zoomed in.
        _viewerFrame.Opacity = 0;
        _viewerGlide.Set(ZoomSpot.Whole);
        if (small is not { } to)
        {
            SendGhost(last, Shrunk(last.Place, 0.9), 0, Motion.Normal, gone);
        }
        else if (SendGhost(last, to.Photo, 1, Motion.Slow, gone, to.Seen) is { } story && !_viewerBackToMedia)
        {
            FollowSmall(closing, PhotoPlace(closing), story, last.Place, to, Motion.Slow, gone);
        }
    }

    /// <summary>To another one, by an arrow or its small picture.</summary>
    private void GoToViewerItem(int index)
    {
        int way = Math.Sign(index - _viewerIndex);
        (ImageSource Picture, Rect Place)? leaving = way == 0 ? null : ViewerLeaving();
        _viewerIndex = index;
        _viewerStage.Clip = null;
        ShowViewerItem();
        if (way == 0 || !Motion.Enabled)
        {
            return;
        }
        if (leaving is { } last)
        {
            SendGhost(last, Beside(last.Place, -way), 0, Motion.Slower);
        }
        if (ViewerShown() is { } shown)
        {
            Motion.Play(shown.Element, Fly(shown.Element, shown.Move, shown.Lies, Beside(shown.Lies, way), shown.Lies, 0, 1, Motion.Slower, Motion.DecelerateMax));
        }
        Motion.SlideUp(_viewerNames, 5);
    }

    // --- the light behind it ---------------------------------------------------------

    /// <summary>Two, so that one's light goes as the next one's comes.</summary>
    private readonly Image[] _viewerLights = [NewViewerLight(), NewViewerLight()];
    private Grid _viewerLight = null!;
    private int _viewerLightOn;
    private int _viewerLightTurn;

    private static Image NewViewerLight() => new() { Stretch = Stretch.Fill, Opacity = 0 };

    private Grid BuildViewerLight()
    {
        _viewerLight = new Grid { IsHitTestVisible = false, Children = { _viewerLights[0], _viewerLights[1] } };
        return _viewerLight;
    }

    /// <summary>The colours of what shows, on the window behind it: from the
    /// small picture it came with, which is there before its file is.</summary>
    private async void LightViewer(ViewerItem item)
    {
        int turn = ++_viewerLightTurn;
        WriteableBitmap? light = null;
        try
        {
            byte[]? small = item.Message?.PreviewBytes ?? (item.Thumb.Length > 0 ? Convert.FromBase64String(item.Thumb) : null);
            bool dark = Theme.Current != ElementTheme.Light;
            if (small is { Length: > 0 })
            {
                light = await InfoGlow.Behind($"{item.Chat}/{item.Id}", small, dark);
            }
            else if (item.Kind == "image" && item.Path.Length > 0 && File.Exists(item.Path))
            {
                light = await InfoGlow.Behind(item.Path, await File.ReadAllBytesAsync(item.Path), dark);
            }
        }
        catch (Exception)
        {
            // Without a light the window's own ground is behind it.
        }
        if (turn != _viewerLightTurn || !_viewerOpen)
        {
            return;
        }
        Image was = _viewerLights[_viewerLightOn];
        _viewerLightOn = 1 - _viewerLightOn;
        Image now = _viewerLights[_viewerLightOn];
        Motion.Cancel(now);
        now.Opacity = 0;
        now.Source = light;
        Motion.Fade(now, light is null ? 0 : 1, Motion.Slower, Motion.EasyEase);
        Motion.Fade(was, 0, Motion.Slower, Motion.EasyEase);
    }

    private void DropViewerLight()
    {
        _viewerLightTurn++;
        foreach (Image light in _viewerLights)
        {
            Motion.Cancel(light);
            light.Opacity = 0;
            light.Source = null;
        }
    }
}
