using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace WinZap;

/// <summary>
/// The media viewer, laid out like WhatsApp's: who sent it at the top left,
/// the message's actions at the top right, the photo or video in the middle
/// at its own shape with the player's controls over it, and a filmstrip of
/// the chat's media at the bottom. Opens with Fluent's dialog motion.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>One thing the viewer can show.</summary>
    private sealed partial class ViewerItem
    {
        public string Chat { get; init; } = "";
        public string Id { get; init; } = "";
        public string Kind { get; init; } = "image";
        public string Title { get; init; } = "";
        /// <summary>Who sent it, for their picture; empty when unknown.</summary>
        public string SenderId { get; init; } = "";
        public string Time { get; init; } = "";
        public string Caption { get; init; } = "";
        private ImageSource? _preview;

        /// <summary>The bubble's picture while there is a bubble, so a
        /// preview or photo that arrives later shows here too.</summary>
        public ImageSource? Preview
        {
            get => Message?.Picture ?? _preview;
            set => _preview = value;
        }
        /// <summary>Its size: as the message says, or its file, once read.</summary>
        public int Width { get; set; }
        public int Height { get; set; }
        public string Path { get; set; } = "";
        public MessageItem? Message { get; init; }
        /// <summary>When it was sent: the filmstrip is in this order.</summary>
        public long Ts { get; init; }
        /// <summary>A video's length, in seconds, for its tile.</summary>
        public int Duration { get; init; }
        /// <summary>The small picture the message came with (base64), for
        /// one from the chat's history with no bubble here.</summary>
        public string Thumb { get; init; } = "";
        public long FileSize { get; init; }
    }

    private Grid _viewer = null!;
    private Grid _viewerStage = null!;
    private PersonPicture _viewerPicture = null!;
    private TextBlock _viewerTitle = null!;
    private TextBlock _viewerTime = null!;
    private TextBlock _viewerCaption = null!;
    private Border _viewerFailed = null!;
    private Border _viewerFailedIcon = null!;
    /// <summary>What needs the file itself: copy it, save it, open it elsewhere.</summary>
    private readonly List<Button> _viewerFileActions = new();
    private TextBlock _viewerFailedTitle = null!;
    private TextBlock _viewerFailedBody = null!;
    private Button _viewerRetry = null!;
    /// <summary>On while the one showing waits for its file.</summary>
    private ProgressRing _viewerRing = null!;
    private Border _viewerWait = null!;
    private TextBlock _viewerPercent = null!;
    /// <summary>The part of the stage kept for what shows, where a video, the
    /// wait and what went wrong stand in the middle.</summary>
    private Grid _viewerRoom = null!;
    /// <summary>The last picture over the new one for a moment, as it clears.</summary>
    private Image _viewerVeil = null!;
    private Canvas _viewerMarks = null!;
    private ScrollViewer _viewerZoom = null!;
    /// <summary>What takes the photo closer, a part of the way each frame.</summary>
    private ZoomGlide _viewerGlide = null!;
    private Image _viewerImage = null!;
    private MediaPlayerElement _viewerPlayer = null!;
    private readonly MediaPlayer _player = new();
    private Button _viewerPrevious = null!;
    private Button _viewerNext = null!;
    private Button _viewerClose = null!;
    private Button _viewerOcr = null!;
    private bool _ocrBusy;
    /// <summary>Actions that need a message, hidden for gallery photos.</summary>
    private readonly List<Button> _viewerMessageActions = new();
    private bool _viewerThemeHooked;
    private List<ViewerItem> _viewerItems = new();
    private int _viewerIndex;
    private bool _viewerOpen;
    /// <summary>Where a photo's small picture is, on the window's measure, and
    /// what it is seen through, there where the viewer was opened from: the
    /// chat's bubbles, or a gallery's tiles. Null when it isn't there.</summary>
    private Func<ViewerItem, (Windows.Foundation.Rect Place, Windows.Foundation.Rect Seen)?>? _viewerSmall;

    /// <summary>The window's title bar, which the viewer leaves as it is.</summary>
    private const double ViewerTitleHigh = 40;
    private const int ViewerCaptionLines = 4;

    private void BuildViewer()
    {
        _viewer = new Grid
        {
            Visibility = Visibility.Collapsed,
            // Transparent so the Window's real Windows 11 Mica backdrop
            // shines through while _nav is hidden behind it.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _viewer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ViewerTitleHigh) });
        _viewer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid light = BuildViewerLight();
        Grid.SetRowSpan(light, 2);
        _viewer.Children.Add(light);

        // The stage: the photo, the player, or the download in progress. The
        // photo's view is all of it, so that one zoomed in fills the window;
        // whole, its margins keep it clear of the line and the arrows.
        _viewerStage = new Grid();
        _viewerImage = new Image { Stretch = Stretch.Uniform };
        _viewerVeil = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        _viewerMarks = new Canvas();
        _viewerFrame = new Grid
        {
            RenderTransform = _viewerMove,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(ViewerCorner),
                    Shadow = new ThemeShadow(),
                    Translation = new System.Numerics.Vector3(0, 0, 32),
                    Child = new Grid { Children = { _viewerImage, _viewerVeil } },
                },
                _viewerMarks,
            },
        };
        _viewerZoom = new ScrollViewer
        {
            Content = _viewerFrame,
            ZoomMode = ZoomMode.Enabled,
            MinZoomFactor = 1,
            MaxZoomFactor = 8,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Auto,
        };
        _viewerGlide = new ZoomGlide(PutViewer);
        // Double-click zooms in on the point clicked, and back out.
        _viewerZoom.DoubleTapped += (_, args) =>
            ZoomViewerAt(args.GetPosition(_viewerZoom), _viewerZoom.ZoomFactor > 1.01f ? 1 : ZoomGlide.Tapped);
        _viewerZoom.SizeChanged += (_, _) =>
        {
            FitViewer();
            SharpenPhoto();
        };
        // The wheel zooms, around the pointer, as in WhatsApp: gliding
        // from notch to notch, while fingers on a touchpad are followed.
        _viewerImage.PointerWheelChanged += (_, args) =>
        {
            args.Handled = true;
            Microsoft.UI.Input.PointerPoint point = args.GetCurrentPoint(_viewerZoom);
            if (!point.Properties.IsHorizontalMouseWheel)
            {
                ZoomViewerBy(point.Position, ZoomGlide.Turned(point.Properties.MouseWheelDelta),
                    glide: args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse);
            }
        };
        WatchViewerMouse();
        _viewerRoom = new Grid { Children = { BuildVideoPlayer(), BuildViewerWait(), BuildViewerFailed() } };
        _viewerStage.Children.Add(_viewerZoom);
        _viewerStage.Children.Add(_viewerRoom);
        _viewerStage.Children.Add(BuildViewerGhost());
        // A click beside the photo or video goes back to the chat.
        _viewerStage.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _viewerStage.Tapped += (_, args) =>
        {
            if (!InViewerMedia(args.OriginalSource as DependencyObject))
            {
                CloseViewer();
            }
        };
        _viewerImage.RightTapped += (_, args) =>
        {
            args.Handled = true;
            ShowViewerContextMenu(args.GetPosition(_viewerStage));
        };
        _viewerStage.RightTapped += (_, args) =>
        {
            if (!InViewerVideoBar(args.OriginalSource as DependencyObject))
            {
                args.Handled = true;
                ShowViewerContextMenu(args.GetPosition(_viewerStage));
            }
        };

        _viewerCaption = new TextBlock
        {
            FontSize = 14.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = ViewerCaptionLines,
            MaxWidth = 720,
            Margin = new Thickness(20, 0, 20, ViewerLineUnder + ViewerLineHigh + 6),
        };
        // A long one is cut short, and all there at a click.
        _viewerCaption.Tapped += (_, _) =>
        {
            _viewerCaption.MaxLines = _viewerCaption.MaxLines == 0 ? ViewerCaptionLines : 0;
            FitViewer();
        };
        _viewerBefore = ViewerArrow(FluentIcons.ChevronLeft, Strings.T("Previous (Left arrow)"), HorizontalAlignment.Left, VirtualKey.Left, -1);
        _viewerAfter = ViewerArrow(FluentIcons.ChevronRight, Strings.T("Next (Right arrow)"), HorizontalAlignment.Right, VirtualKey.Right, 1);
        _viewerClose = ViewerKey(FluentIcons.Dismiss, Strings.T("Close (Esc)"), CloseViewer);
        _viewerShut = new ViewerPart(_viewerClose, ViewerKeySize, HorizontalAlignment.Right);
        _viewerShut.View.VerticalAlignment = VerticalAlignment.Top;
        _viewerShut.View.Margin = new Thickness(0, 8, 20, 0);
        foreach (FrameworkElement part in new FrameworkElement[] { _viewerStage, _viewerCaption, _viewerBefore.View, _viewerAfter.View, _viewerShut.View, BuildViewerLine() })
        {
            Grid.SetRow(part, 1);
            _viewer.Children.Add(part);
        }
        WatchViewerChrome();
        if (!_viewerThemeHooked)
        {
            _viewerThemeHooked = true;
            Theme.Changed += () =>
            {
                if (_viewerOpen)
                {
                    LightViewer(_viewerItems[_viewerIndex]);
                }
            };
        }

        Grid.SetRowSpan(_viewer, Root.RowDefinitions.Count);
        Canvas.SetZIndex(_viewer, 100);
        Root.Children.Add(_viewer);
    }

    /// <summary>What shows, and what stands beside it, in the space the
    /// window and the caption leave.</summary>
    private void FitViewer()
    {
        if (_viewer.Visibility != Visibility.Visible || _viewerItems.Count == 0)
        {
            return;
        }
        if (_viewerStage.Clip is { } cut && cut.Rect != ViewerWhole)
        {
            // The window is of another size than when the photo flew.
            _viewerStage.Clip = null;
        }
        Windows.Foundation.Rect space = ViewerSpace;
        double under = Math.Max(0, Root.ActualHeight - ViewerTitleHigh - space.Y - space.Height);
        _viewerRoom.Margin = new Thickness(space.X, space.Y, space.X, under);
        _viewerFrame.Margin = new Thickness(0, space.Y, 0, under);
        foreach (ViewerPart arrow in new[] { _viewerBefore, _viewerAfter })
        {
            arrow.View.VerticalAlignment = VerticalAlignment.Top;
            arrow.View.Margin = new Thickness(space.X < ViewerAside ? 8 : 18, Math.Max(0, space.Y + space.Height / 2 - 24), space.X < ViewerAside ? 8 : 18, 0);
            arrow.OnPhoto(space.X < ViewerAside);
        }
        FitViewerLine(Root.ActualWidth);
        FitViewerImage();
        FitPlayer();
    }

    // --- waiting for the file -----------------------------------------------------

    private Border BuildViewerWait()
    {
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        _viewerRing = new ProgressRing
        {
            IsActive = false,
            Width = 68,
            Height = 68,
            Foreground = white,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
        };
        _viewerPercent = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = white,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_viewerPercent, FontNumeralAlignment.Tabular);
        _viewerWait = new Border
        {
            Width = 78,
            Height = 78,
            CornerRadius = new CornerRadius(39),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA6, 0x14, 0x12, 0x12)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
            Child = new Grid { Children = { _viewerRing, _viewerPercent } },
        };
        return _viewerWait;
    }

    /// <summary>How far its file is; below 0, not known yet.</summary>
    private void ShowViewerWait(int percent)
    {
        if (_viewerWait.Visibility != Visibility.Visible || !_viewerRing.IsActive)
        {
            Motion.Cancel(_viewerWait);
            _viewerWait.Opacity = 1;
            _viewerWait.Visibility = Visibility.Visible;
        }
        _viewerRing.IsActive = true;
        _viewerRing.Maximum = 100;
        _viewerRing.IsIndeterminate = percent < 0;
        _viewerRing.Value = Math.Max(0, percent);
        _viewerPercent.Text = percent < 0 ? "" : Strings.F($"{percent}%");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_viewerWait, percent < 0 ? Strings.T("Downloading…") : Strings.F($"Downloading… {percent}%"));
    }

    /// <summary>Its file is here: the ring is let go, larger, as the photo
    /// clears under it. Or it isn't waited for any more, and just goes.</summary>
    private void EndViewerWait(bool here)
    {
        bool waited = _viewerRing.IsActive;
        _viewerRing.IsActive = false;
        if (_viewerWait.Visibility != Visibility.Visible)
        {
            return;
        }
        if (!here || !waited || !Motion.Enabled)
        {
            Motion.Cancel(_viewerWait);
            _viewerWait.Visibility = Visibility.Collapsed;
            return;
        }
        _viewerPercent.Text = Strings.F($"{100}%");
        _viewerWait.Opacity = 0;
        var gone = new Storyboard();
        foreach (string axis in new[] { "ScaleX", "ScaleY" })
        {
            gone.Children.Add(Motion.Tween(_viewerWait.RenderTransform, axis, 1, 1.35, Motion.Slower, Motion.DecelerateMid));
        }
        gone.Children.Add(Motion.Tween(_viewerWait, "Opacity", 1, 0, Motion.Slow, Motion.EasyEase));
        gone.Completed += (_, _) =>
        {
            if (!_viewerRing.IsActive)
            {
                _viewerWait.Visibility = Visibility.Collapsed;
            }
        };
        Motion.Play(_viewerWait, gone);
    }

    // --- opening ---------------------------------------------------------------

    private static ViewerItem ViewerItemOf(MessageItem message, string chatName) => new()
    {
        Chat = message.Chat,
        Id = message.Id,
        Kind = message.Kind,
        Title = message.FromMe ? Strings.T("You") : message.SenderName.Length > 0 ? message.SenderName : chatName,
        SenderId = message.FromMe ? "" : message.SenderId.Length > 0 ? message.SenderId : message.Chat,
        Time = Format.When(message.Ts),
        Caption = message.Caption,
        Preview = message.Preview,
        Width = message.Width,
        Height = message.Height,
        Path = message.MediaPath,
        Message = message,
        Ts = message.Ts,
        Duration = message.Duration,
        FileSize = message.FileSize,
    };

    /// <summary>A photo, video or audio in a list of messages: the viewer
    /// steps through the photos and videos around it.</summary>
    private void OpenViewer(MessageItem message, IEnumerable<MessageItem> around, string chatName)
    {
        // As WhatsApp's: photos and videos only, not GIFs, video notes, stickers or
        // view once messages (the one clicked is shown whatever it is).
        List<MessageItem> media = around.Where(item => (item.Kind is "image" or "video" && !item.IsGif) || item == message).ToList();
        _viewerItems = media.Select(item => ViewerItemOf(item, chatName)).ToList();
        _viewerIndex = Math.Max(0, media.IndexOf(message));
        // As WhatsApp's: the chat's whole history of photos and videos in the
        // filmstrip, not only what the chat has shown (ViewerHistory).
        bool history = message.Chat.Length > 0 && message.Chat == _open?.Id;
        _viewerSmall = InChat;
        ShowViewer(history: history);
        if (history)
        {
            AskViewerHistory(message.Chat, chatName);
        }
    }

    /// <param name="small">Where their small pictures are, to grow out of and
    /// go back to (<see cref="_viewerSmall"/>).</param>
    private void OpenViewer(List<ViewerItem> items, int index, Func<ViewerItem, (Windows.Foundation.Rect Place, Windows.Foundation.Rect Seen)?>? small = null)
    {
        _viewerItems = items;
        _viewerIndex = index;
        _viewerSmall = small;
        ShowViewer();
    }

    /// <summary>The viewer, on the item at its index: out of its small
    /// picture (FlyIn), as the window goes behind it.</summary>
    private void ShowViewer(bool preservePlayback = false, bool history = false)
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        if (!preservePlayback && _pipActive)
        {
            ClosePip(stop: true);
        }
        HideReactBar();
        _viewerOpen = true;
        _viewer.IsHitTestVisible = true;
        _viewer.Visibility = Visibility.Visible;
        Motion.Cancel(_viewer);
        ResetViewerChrome();
        OpenFilmstrip(history);
        ShowViewerItem(preservePlayback);
        SyncMicaOverlayBackdrop(fadeMs: Motion.Normal);
        FlyIn();
        // Out of the message box behind, so the arrow keys step through media.
        _viewerClose.Focus(FocusState.Programmatic);
        // Its line shown, then over a photo or video gone after a rest.
        ViewerActivity();
    }

    private void CloseViewer() => CloseViewer(keepPlaying: false);

    private void CloseViewer(bool keepPlaying)
    {
        // Not again while it is on its way out.
        if (!_viewerOpen)
        {
            return;
        }
        EndViewerSelect(animate: false);
        EndViewerText();
        StopViewerHistory();
        _viewerChromeTimer?.Stop();
        ViewerItem closing = _viewerItems[_viewerIndex];
        // Played on in its small window, it is gone from here.
        (ImageSource Picture, Windows.Foundation.Rect Place)? leaving = keepPlaying ? null : ViewerLeaving();
        (Windows.Foundation.Rect Photo, Windows.Foundation.Rect Seen)? small = leaving is null ? null : SmallPlace(closing, PhotoPlace(closing));
        if (!keepPlaying)
        {
            StopPlayer();
        }
        HideVideoHost();
        // Closed while it waited for the file: not left turning unseen.
        EndViewerWait(here: false);
        _viewerReact.Follow(null);
        _viewerOpen = false;
        _viewer.IsHitTestVisible = false;
        SyncMicaOverlayBackdrop(fadeMs: Motion.Normal);
        FlyOut(leaving, small, closing, () =>
        {
            if (!_viewerOpen)
            {
                _viewer.Visibility = Visibility.Collapsed;
                ReleaseViewer();
            }
        });
        FocusBehind();
    }

    /// <summary>Closed and gone from sight: its photo, its light and the
    /// filmstrip's pictures are not kept.</summary>
    private void ReleaseViewer()
    {
        ClearPhoto();
        _photosBeside.Clear();
        DropViewerLight();
        ClearFilmstrip();
        // It knows the gallery it was opened from.
        _viewerSmall = null;
    }

    private void StepViewer(int step)
    {
        if (!_viewerOpen)
        {
            return;
        }
        int next = _viewerIndex + step;
        if (next < 0 || next >= _viewerItems.Count)
        {
            return;
        }
        GoToViewerItem(next);
    }

    /// <summary>Links whose full preview picture was asked for, by message.</summary>
    private readonly Dictionary<(string Chat, string Id), WeakReference<MessageItem>> _linkPictureWaiting = new();

    /// <summary>The "thumb" event: bubbles and the viewer show the preview.</summary>
    private async void ThumbArrived(string chat, string id, byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return;
        }
        TileThumbArrived(chat, id, bytes);
        foreach (MessageItem message in Messages.Where(item => item.Chat == chat && item.Id == id).Concat(StarredItems(chat, id)).Concat(ThreadCopies(chat, id)))
        {
            message.ShowThumb(bytes);
        }
        foreach (MessageItem reply in Messages.Where(item => item.Chat == chat && item.QuoteShows(id)))
        {
            reply.ShowQuoteThumb(id, bytes);
        }
        // A link's full preview picture, for one not in the chat's list
        // (the chat's Links tab, say).
        if (_linkPictureWaiting.Remove((chat, id), out WeakReference<MessageItem>? waiting)
            && waiting.TryGetTarget(out MessageItem? asked) && !Messages.Contains(asked))
        {
            asked.ShowThumb(bytes);
        }
        // Items with a bubble follow it; the others (from the media page) are
        // given the picture here.
        for (int index = 0; index < _viewerItems.Count; index++)
        {
            ViewerItem item = _viewerItems[index];
            if (item.Chat != chat || item.Id != id || item.Message is not null)
            {
                continue;
            }
            try
            {
                var bitmap = new BitmapImage();
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes));
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                item.Preview = bitmap;
                // Others may be showing by now.
                if (_viewerItems.IndexOf(item) is >= 0 and int now)
                {
                    PreviewChanged(now);
                }
            }
            catch (Exception)
            {
                // A broken preview leaves the tile blank.
            }
        }
    }

    private void UpdateViewerArrows()
    {
        _viewerBefore.View.Visibility = _viewerIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        _viewerAfter.View.Visibility = _viewerIndex < _viewerItems.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowViewerItem(bool preservePlayback = false)
    {
        if (!preservePlayback)
        {
            StopPlayer();
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        _viewerTitle.Text = item.Title;
        _viewerTime.Text = item.Time;
        string avatarId = item.SenderId.Length > 0 ? item.SenderId : _me;
        ChatItem? sender = avatarId.Length > 0 ? _allChats.FirstOrDefault(chat => chat.Id == avatarId) : null;
        // Someone met only in a group: the picture beside their message.
        Faces.Show(_viewerPicture, avatarId, item.SenderId.Length > 0 ? item.Title : _meName.Text,
            sender?.Avatar ?? item.Message?.SenderAvatar ?? (item.SenderId.Length == 0 ? _meAvatar?.ProfilePicture : null));
        if (sender is null && avatarId.Length > 0 && avatarId != _me)
        {
            Engine.GetAvatar(avatarId);
        }
        _viewerPicture.Visibility = item.Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button action in _viewerMessageActions)
        {
            action.Visibility = item.Message is null ? Visibility.Collapsed : Visibility.Visible;
        }
        _viewerReact.Follow(item.Message);
        _viewerCaption.Text = item.Caption;
        _viewerCaption.MaxLines = ViewerCaptionLines;
        _viewerCaption.Visibility = item.Caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EndViewerText();
        FitViewer();
        UpdateViewerArrows();
        MarkFilmstrip();
        LightViewer(item);
        _viewerFailed.Visibility = Visibility.Collapsed;
        bool ready = item.Path.Length > 0 && File.Exists(item.Path);
        _viewerOcr.Visibility = item.Kind == "image" && ready ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button action in _viewerFileActions)
        {
            action.Visibility = Visibility.Visible;
        }
        if (!ready)
        {
            // The preview while the file downloads.
            item.Message?.LoadVisuals();
            ShowPhoto(item, ready: false);
            HideVideoHost();
            ShowViewerWait(item.Message is { IsDownloading: true, DownloadPercent: >= 0 } ? item.Message.DownloadPercent : -1);
            if (item.Message is not null)
            {
                item.Message.FileState = Strings.T("Downloading…");
                item.Message.Unavailable = "";
                item.Message.IsDownloading = true;
            }
            Engine.GetMedia(item.Chat, item.Id);
            return;
        }
        // Waited for, or another one gone to meanwhile.
        EndViewerWait(here: ReferenceEquals(_photo, item));
        if (item.Kind == "image")
        {
            HideVideoHost();
            ShowPhoto(item, ready: true);
        }
        else
        {
            _viewerZoom.Visibility = Visibility.Collapsed;
            ClearPhoto();
            // Its poster until it plays.
            item.Message?.LoadVisuals();
            StartViewerMedia(item, preservePlayback);
            ReadyPhotosBeside(_photoTurn);
        }
    }

    /// <summary>On the photo or the player, not the space around them.</summary>
    private bool InViewerMedia(DependencyObject? node)
    {
        for (; node is not null && !ReferenceEquals(node, _viewerStage); node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, _viewerImage)
                || ReferenceEquals(node, _viewerMarks)
                || ReferenceEquals(node, _viewerFailed)
                || ReferenceEquals(node, _videoFrame)
                || ReferenceEquals(node, _videoAudioCard)
                || ReferenceEquals(node, _videoBar))
            {
                return true;
            }
        }
        return false;
    }

    // --- looking around a zoomed photo with the mouse ---------------------------

    /// <summary>Where a drag started (in the view) and the view's offsets
    /// then; none while not dragging.</summary>
    private Windows.Foundation.Point? _panFrom;
    private double _panFromX;
    private double _panFromY;
    private bool _panCursor;

    /// <summary>Zoomed in, the photo is held and dragged with the mouse
    /// (left or middle button) to look around it, as a map is; the four-way
    /// arrow shows over it while there is anything to see beyond the edges.
    /// +, - and 0 zoom in, out and back to the whole photo.</summary>
    private void WatchViewerMouse()
    {
        _viewerImage.PointerPressed += (_, args) =>
        {
            // The mouse, or a finger, takes over from where it has got to.
            _viewerGlide.Stop();
            Microsoft.UI.Input.PointerPoint point = args.GetCurrentPoint(_viewerZoom);
            bool button = point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed;
            if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !button || _viewerZoom.ZoomFactor <= 1.01f)
            {
                return;
            }
            _panFrom = point.Position;
            _panFromX = _viewerZoom.HorizontalOffset;
            _panFromY = _viewerZoom.VerticalOffset;
            _viewerImage.CapturePointer(args.Pointer);
            args.Handled = true;
        };
        _viewerImage.PointerMoved += (_, args) =>
        {
            if (_panFrom is not Windows.Foundation.Point from)
            {
                return;
            }
            // The photo follows the pointer: dragged left, it shows more of its right.
            Windows.Foundation.Point at = args.GetCurrentPoint(_viewerZoom).Position;
            _viewerZoom.ChangeView(Math.Max(0, _panFromX - (at.X - from.X)), WithinPhoto(_panFromY - (at.Y - from.Y), _viewerZoom.ZoomFactor), null, true);
            args.Handled = true;
        };
        void EndPan()
        {
            _panFrom = null;
            _viewerImage.ReleasePointerCaptures();
        }
        _viewerImage.PointerReleased += (_, _) => EndPan();
        _viewerImage.PointerCaptureLost += (_, _) => _panFrom = null;
        // The pointer says when there is something to drag.
        _viewerZoom.ViewChanged += (_, _) =>
        {
            bool zoomed = _viewerZoom.ZoomFactor > 1.01f;
            if (zoomed != _panCursor)
            {
                _panCursor = zoomed;
                Cursors.Move(_viewerImage, zoomed);
            }
            SyncViewerNear();
            SharpenPhoto();
        };
        // The keyboard's zoom: +, - (or the keypad's), and 0 for the whole photo.
        void Key(VirtualKey key, Action act)
        {
            var accelerator = new KeyboardAccelerator { Key = key };
            accelerator.Invoked += (_, args) =>
            {
                if (!_locked && _viewerZoom.Visibility == Visibility.Visible)
                {
                    args.Handled = true;
                    act();
                }
            };
            _viewer.KeyboardAccelerators.Add(accelerator);
        }
        void Step(double by) => ZoomViewerBy(ViewerMiddle, by);
        Key(VirtualKey.Add, () => Step(ZoomGlide.Step));
        Key((VirtualKey)187 /* = and + */, () => Step(ZoomGlide.Step));
        Key(VirtualKey.Subtract, () => Step(1 / ZoomGlide.Step));
        Key((VirtualKey)189 /* - */, () => Step(1 / ZoomGlide.Step));
        Key(VirtualKey.Number0, () => ZoomViewerAt(ViewerMiddle, 1));
        Key(VirtualKey.NumberPad0, () => ZoomViewerAt(ViewerMiddle, 1));

        // Ctrl+C copies the current photo or media file when no dialog or text box owns focus.
        var copyKey = new KeyboardAccelerator { Key = VirtualKey.C, Modifiers = VirtualKeyModifiers.Control };
        copyKey.Invoked += (sender, args) =>
        {
            if (_locked || _viewer.Visibility != Visibility.Visible || _viewerItems.Count == 0)
            {
                return;
            }
            if (Content?.XamlRoot is XamlRoot xamlRoot
                && (FocusManager.GetFocusedElement(xamlRoot) is TextBox or RichEditBox or PasswordBox
                    || VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(popup => popup.Child is ContentDialog)))
            {
                return;
            }
            args.Handled = true;
            _ = CopyViewerAsync();
        };
        _viewer.KeyboardAccelerators.Add(copyKey);
    }

    /// <summary>So many times closer than it is going already (each notch
    /// adds to the last, though the photo is still on its way).</summary>
    private void ZoomViewerBy(Windows.Foundation.Point at, double by, bool glide = true) =>
        ZoomViewerAt(at, (_viewerGlide.Moving ? _viewerGlide.Going.Scale : _viewerZoom.ZoomFactor) * by, glide);

    /// <summary>To <paramref name="next"/> (within the viewer's limits),
    /// the point under <paramref name="at"/> (in the view) staying put.</summary>
    private void ZoomViewerAt(Windows.Foundation.Point at, double next, bool glide = true)
    {
        if (!_viewerGlide.Moving)
        {
            // From where the fingers, the mouse or the scroll bars left it.
            _viewerGlide.Stop(ViewerSpot());
        }
        ZoomSpot spot = _viewerGlide.Going.At(at.X, at.Y, next, ViewerPhotoSize, ViewerRoom);
        if (glide)
        {
            _viewerGlide.To(spot);
        }
        else
        {
            _viewerGlide.Set(spot);
        }
    }

    private (double Width, double Height) ViewerRoom => (_viewerZoom.ViewportWidth, _viewerZoom.ViewportHeight);

    /// <summary>The photo's size when all of it is seen, with what is kept
    /// clear over and under it, which grows as it does.</summary>
    private (double Width, double Height) ViewerPhotoSize =>
        (_viewerFrame.ActualWidth, _viewerFrame.ActualHeight + _viewerFrame.Margin.Top + _viewerFrame.Margin.Bottom);

    /// <summary>An offset that shows no more over or under a zoomed photo than
    /// was clear of it whole.</summary>
    private double WithinPhoto(double y, double scale)
    {
        Thickness clear = _viewerFrame.Margin;
        double first = clear.Top * (scale - 1);
        double last = (ViewerPhotoSize.Height * scale) - ViewerRoom.Height - (clear.Bottom * (scale - 1));
        return last > first ? Math.Clamp(y, first, last) : Math.Max(0, y);
    }

    /// <summary>Where the photo stands now, from the view's own numbers.</summary>
    private ZoomSpot ViewerSpot()
    {
        double zoom = _viewerZoom.ZoomFactor;
        return new ZoomSpot(
            zoom,
            Math.Max(0, ((ViewerPhotoSize.Width * zoom) - ViewerRoom.Width) / 2) - _viewerZoom.HorizontalOffset,
            Math.Max(0, ((ViewerPhotoSize.Height * zoom) - ViewerRoom.Height) / 2) - _viewerZoom.VerticalOffset)
            .Kept(ViewerPhotoSize, ViewerRoom);
    }

    /// <summary>The view there: its offsets count from the photo's top left,
    /// and are nothing along a side the photo doesn't fill.</summary>
    private void PutViewer(ZoomSpot spot)
    {
        // Whole, whatever the sizes say: the next photo starts so, its own
        // not known yet.
        bool whole = spot == ZoomSpot.Whole;
        double x = whole ? 0 : (((ViewerPhotoSize.Width * spot.Scale) - ViewerRoom.Width) / 2) - spot.X;
        double y = whole ? 0 : (((ViewerPhotoSize.Height * spot.Scale) - ViewerRoom.Height) / 2) - spot.Y;
        _viewerZoom.ChangeView(Math.Max(0, x), whole ? 0 : WithinPhoto(y, spot.Scale), (float)spot.Scale, disableAnimation: true);
    }

    /// <summary>The photo in its space, whole.</summary>
    private void FitViewerImage()
    {
        Windows.Foundation.Rect place = PhotoPlace(_photo);
        _viewerFrame.Width = place.Width;
        _viewerFrame.Height = place.Height;
        PlaceViewerMarks();
    }

    /// <summary>The player at the video's shape, as large as the stage
    /// allows; audio gets its own card inside the video host.</summary>
    private void FitPlayer()
    {
        if (_viewerItems.Count == 0 || _videoHost.Visibility != Visibility.Visible)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        Windows.Foundation.Rect space = ViewerSpace;
        double room = space.Width;
        if (item.Kind == "audio")
        {
            FitVideoBar(room, null);
            return;
        }
        double height = space.Height;
        // The size the video says it has, else what the message said.
        double width = _player.PlaybackSession.NaturalVideoWidth;
        double tall = _player.PlaybackSession.NaturalVideoHeight;
        if (width <= 0 || tall <= 0)
        {
            (width, tall) = (item.Width, item.Height);
        }
        if (width <= 0 || tall <= 0)
        {
            (width, tall) = (16, 9);
        }
        double scale = Math.Min(room / width, height / tall);
        double fitW = Math.Max(1, Math.Round(width * scale));
        double fitH = Math.Max(1, Math.Round(tall * scale));
        _videoFrame.Width = fitW;
        _videoFrame.Height = fitH;
        FitVideoBar(room, fitW);
    }

    /// <summary>The sender's picture arrived while the viewer shows them.</summary>
    private void ViewerAvatar(string id, string path)
    {
        if (_viewer.Visibility == Visibility.Visible && _viewerItems.Count > 0
            && _viewerItems[_viewerIndex].SenderId == id && path.Length > 0)
        {
            _viewerPicture.ProfilePicture = Pictures.Load(path, 80);
        }
    }

    private void StopPlayer()
    {
        // A change of speed under way isn't the next video's.
        SmoothRate.Stop(_player);
        _player.Pause();
        _player.Source = null;
        _videoSource?.Dispose();
        _videoSource = null;
        MediaSession(_player, open: false);
        if (!_pipActive)
        {
            _videoTickTimer?.Stop();
        }
    }

    /// <summary>The viewer's ring goes on as its file downloads.</summary>
    private void ViewerDownloading(string chat, string id, int percent)
    {
        if (_viewer.Visibility != Visibility.Visible || _viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Chat != chat || item.Id != id || !_viewerRing.IsActive)
        {
            return;
        }
        ShowViewerWait(Math.Clamp(percent, 0, 99));
    }

    /// <summary>A file arrived: the viewer shows it if it waits for it.</summary>
    private void ViewerMediaArrived(string chat, string id, string path)
    {
        for (int index = 0; index < _viewerItems.Count; index++)
        {
            ViewerItem item = _viewerItems[index];
            if (item.Chat == chat && item.Id == id)
            {
                item.Path = path;
                if (item.Kind == "image")
                {
                    PreviewChanged(index);
                }
                if (index == _viewerIndex && _viewerOpen)
                {
                    ShowViewerItem();
                }
            }
        }
    }

    /// <summary>Couldn't be downloaded, as WhatsApp says it: a card over the
    /// preview with why, and Try again when a later try can bring it.</summary>
    private Border BuildViewerFailed()
    {
        _viewerFailedIcon = new Border { Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
        _viewerFailedTitle = new TextBlock
        {
            Style = Res<Style>("SubtitleTextBlockStyle"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _viewerFailedBody = new TextBlock
        {
            Style = Res<Style>("BodyTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _viewerRetry = new Button
        {
            Content = Strings.T("Try again"),
            Style = Res<Style>("AccentButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };
        _viewerRetry.Click += (_, _) => ShowViewerItem();
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(_viewerFailedIcon);
        body.Children.Add(_viewerFailedTitle);
        body.Children.Add(_viewerFailedBody);
        body.Children.Add(_viewerRetry);
        _viewerFailed = new Border
        {
            MaxWidth = 420,
            Margin = new Thickness(24),
            Padding = new Thickness(32, 28, 32, 28),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("SurfaceStrokeColorDefaultBrush"),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorBaseBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = body,
        };
        return _viewerFailed;
    }

    private void ViewerMediaFailed(string chat, string id, string why)
    {
        if (!_viewerOpen || _viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Chat != chat || item.Id != id)
        {
            return;
        }
        EndViewerWait(here: false);
        (string title, string body) = UnavailableWords(why, item.Kind, item.SenderId.Length == 0, item.Title.Split(" • ")[0]);
        _viewerFailedTitle.Text = title;
        _viewerFailedBody.Text = body;
        _viewerFailedIcon.Child = item.Kind is "image" or "video" or "ptv"
            ? EmptyTile.Icon(item.Kind, why, 26, "TextFillColorPrimaryBrush")
            : FluentIcons.Make(MessageItem.GoneForGood(why) ? FluentIcons.Warning : FluentIcons.Again, 26);
        // There is no file to do these with: they did nothing.
        foreach (Button action in _viewerFileActions)
        {
            action.Visibility = Visibility.Collapsed;
        }
        _viewerRetry.Visibility = why is "offline" or "phone" ? Visibility.Visible : Visibility.Collapsed;
        _viewerFailed.Visibility = Visibility.Visible;
        Motion.SlideUp(_viewerFailed, 14, Motion.Gentle);
    }

    /// <summary>Why a photo, video or file didn't download, and what can be
    /// done, as WhatsApp words it.</summary>
    private static (string Title, string Body) UnavailableWords(string why, string kind, bool ours, string sender) => why switch
    {
        "gone" => (
            kind switch
            {
                "image" => Strings.T("This photo is no longer available"),
                "video" or "ptv" => Strings.T("This video is no longer available"),
                _ => Strings.T("This file is no longer available"),
            },
            ours || sender.Length == 0
                ? Strings.T("It's no longer on WhatsApp's servers or on your phone.")
                : Strings.F($"It's no longer on WhatsApp's servers or on your phone. Ask {sender} to send it again.")),
        "phone" => (
            Strings.T("Can't download right now"),
            Strings.T("It's no longer on WhatsApp's servers, but your phone can send it again. Open WhatsApp on your phone, then try again.")),
        "sealed" => (
            Strings.T("Can't download here"),
            Strings.T("It's no longer on WhatsApp's servers, and the copy your phone sends can't be opened here. Open it on your phone, or forward it to yourself there to have it here too.")),
        "too_large" => (
            Strings.T("Too large to download"),
            Strings.T("Open it on your phone instead.")),
        "missing" => (
            Strings.T("Can't download here"),
            Strings.T("This computer didn't get what's needed to download it. Open it on your phone instead.")),
        _ => (
            Strings.T("Couldn't download"),
            Strings.T("Check your connection and try again.")),
    };

    // --- the message's actions --------------------------------------------------


    /// <summary>Go to message: the viewer closes and the chat shows the
    /// message, tinted, loading the stretch around it when it isn't loaded.</summary>
    private void ShowViewerInChat()
    {
        ViewerItem item = _viewerItems[_viewerIndex];
        // To the chat, not back to the Media window under it: that goes.
        DropMediaWindow();
        CloseViewer();
        if (_open?.Id == item.Chat)
        {
            JumpToMessage(item.Id);
            return;
        }
        if (item.Chat.Length > 0 && item.Id.Length > 0)
        {
            OpenMessage(item.Chat, item.Id, _allChats.FirstOrDefault(chat => chat.Id == item.Chat)?.Name ?? "");
        }
    }

    private void ReplyFromViewer()
    {
        MessageItem? message = _viewerItems[_viewerIndex].Message;
        CloseViewer();
        if (message is not null && _open?.Id == message.Chat)
        {
            StartReply(message);
        }
    }

    private async Task ForwardFromViewerAsync()
    {
        MessageItem? message = _viewerItems[_viewerIndex].Message;
        if (message is not null)
        {
            StopPlayer();
            await ForwardAsync(message);
        }
    }

    // --- context menu & actions -------------------------------------------------

    private bool InViewerVideoBar(DependencyObject? node)
    {
        for (; node is not null && !ReferenceEquals(node, _viewerStage); node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, _videoBar))
            {
                return true;
            }
        }
        return false;
    }

    private void ShowViewerContextMenu(Windows.Foundation.Point position)
    {
        if (_viewer.Visibility != Visibility.Visible || _viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        bool ready = item.Path.Length > 0 && File.Exists(item.Path);
        var menu = WindowMenu();
        MenuFlyoutItem Add(string icon, string label, Action action, bool enabled = true)
        {
            var entry = new MenuFlyoutItem
            {
                Text = label,
                Icon = FluentIcons.ForMenu(icon),
                IsEnabled = enabled,
            };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
            return entry;
        }

        MenuFlyoutItem copy = Add(FluentIcons.Copy, Strings.T("Copy"), () => _ = CopyViewerAsync(), ready || item.Message is not null);
        copy.KeyboardAcceleratorTextOverride = "Ctrl+C";
        if (item.Kind == "image")
        {
            Add(FluentIcons.ScanText, Strings.T("Copy text from image"), () => _ = ExtractViewerTextAsync(), ready && !_ocrBusy);
        }
        Add(FluentIcons.Download, Strings.T("Save as"), () => _ = SaveViewerAsync(), ready);
        Add(FluentIcons.Share, Strings.T("Share"), () => _ = ShareViewerAsync(), ready);
        Add(FluentIcons.Outside, Strings.T("Open with"), () => _ = OpenViewerWithAsync(), ready);

        bool hasGoTo = ViewerCanGoTo(item);
        bool hasMessage = item.Message is not null;
        if (hasGoTo || hasMessage)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (hasGoTo)
            {
                Add(FluentIcons.ToChat, Strings.T("Go to message"), ShowViewerInChat);
            }
            if (hasMessage)
            {
                Add(FluentIcons.Reply, Strings.T("Reply"), ReplyFromViewer);
                Add(FluentIcons.Forward, Strings.T("Forward"), () => _ = ForwardFromViewerAsync());
            }
        }

        menu.ShowAt(_viewerStage, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            Position = position,
        });
    }

    private async Task CopyViewerAsync()
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        bool isPicture = item.Kind is "image" or "sticker" || (item.Message?.IsPicture ?? false);
        if (item.Path.Length > 0 && File.Exists(item.Path))
        {
            await CopyMediaFileAsync(item.Path, isPicture);
        }
        else if (item.Message is MessageItem message)
        {
            WithMedia(message, path => CopyMediaFileAsync(path, isPicture));
        }
    }

    private async Task ShareViewerAsync()
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Path.Length > 0 && File.Exists(item.Path))
        {
            await ShareMediaAsync(item.Path);
        }
    }

    private async Task OpenViewerWithAsync()
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Path.Length > 0 && File.Exists(item.Path))
        {
            StopPlayer();
            await OpenWithAsync(item.Path);
        }
    }

    private async Task SaveViewerAsync()
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Path.Length == 0 || !File.Exists(item.Path))
        {
            return;
        }
        var picker = new FileSavePicker { SuggestedFileName = SuggestedName(item) };
        string extension = System.IO.Path.GetExtension(item.Path);
        picker.FileTypeChoices.Add(
            extension.Length > 1
                ? Strings.F($"{extension.TrimStart('.').ToUpperInvariant()} file")
                : Strings.T("All files"),
            new List<string> { extension.Length > 1 ? extension : "." });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? target = await picker.PickSaveFileAsync();
        if (target is not null)
        {
            try
            {
                File.Copy(item.Path, target.Path, overwrite: true);
                _viewerSave.Tick();
            }
            catch (Exception error)
            {
                Ui.DropEmpty(target.Path);
                Toast(Strings.F($"It couldn't be saved: {error.Message}"), ToastKind.Error);
            }
        }
    }

    private static string SuggestedName(ViewerItem item)
    {
        string name = item.Message?.FileName ?? "";
        if (item.Kind == "document" && name.Length > 0)
        {
            return System.IO.Path.GetFileNameWithoutExtension(FileNames.Safe(name, "WinZap"));
        }
        return $"WinZap {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
    }

    private async Task OpenViewerExternallyAsync()
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Path.Length > 0 && File.Exists(item.Path))
        {
            StopPlayer();
            await OpenFile(item.Path);
        }
    }

    // --- clicks on bubbles ----------------------------------------------------

    /// <summary>Documents to open once they have downloaded.</summary>
    private readonly HashSet<(string Chat, string Id)> _openWhenReady = new();

    /// <summary>A click on a message with media: photos, videos and audio open
    /// in the viewer; a document downloads, then opens: a PDF in WinZap's
    /// reader, anything else in its own app.</summary>
    private void MediaMessageTapped(MessageItem message, IEnumerable<MessageItem> around, string chatName)
    {
        if (message.IsViewable)
        {
            OpenViewer(message, around, chatName);
            return;
        }
        if (message.Kind != "document")
        {
            return;
        }
        if (message.MediaPath.Length > 0 && File.Exists(message.MediaPath))
        {
            OpenDocumentFile(message.MediaPath, message);
            return;
        }
        message.FileState = Strings.T("Downloading…");
        message.IsDownloading = true;
        _openWhenReady.Add((message.Chat, message.Id));
        Engine.GetMedia(message.Chat, message.Id);
    }

    /// <summary>The "media" event: the bubble, the viewer, a document waiting.</summary>
    private void MediaArrived(string chat, string id, string path, string thumbPath = "")
    {
        foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id))
        {
            message.MediaArrived(path);
            if (message.Kind == "document")
            {
                DrawDocPreview(message);
            }
        }
        foreach (MessageItem reply in AllChatMessages().Where(item => item.Chat == chat && item.QuoteShows(id)))
        {
            reply.ShowQuoteMedia(id, path);
        }
        foreach (MessageItem copy in ThreadCopies(chat, id))
        {
            copy.MediaArrived(path);
        }
        foreach (MessageItem cached in KeptChatItems(chat, id))
        {
            cached.MediaReadyInCache(path);
        }
        ShopPicture.Arrived(chat, id, path);
        MessageItem? inGallery = GalleryFileArrived(chat, id, path);
        StarredMediaArrived(chat, id, path);
        ViewerMediaArrived(chat, id, path);
        TileMediaArrived(chat, id, path);
        PanelMediaArrived(chat, id, path, thumbPath);
        DownloadedForAction(chat, id, path);
        BulkExportMediaArrived(chat, id, path);
        StickerCardMediaArrived(chat, id, path);
        VoiceMediaArrived(chat, id, path);
        AutoTranscribeMedia(chat, id, path, "");
        NoteMediaArrived(chat, id, path);
        NotifyMediaArrived(chat, id, path, thumbPath);
        if (_openWhenReady.Remove((chat, id)))
        {
            MessageItem? opened = AllChatMessages().FirstOrDefault(item => item.Chat == chat && item.Id == id)
                ?? inGallery;
            OpenDocumentFile(path, opened);
        }
    }

    private void MediaFailed(string chat, string id, string why)
    {
        if (ShopPicture.Arrived(chat, id, ""))
        {
            bool gone = why is "gone" or "missing" or "sealed";
            Toast(Strings.T(gone ? "No longer available" : "Couldn't download"), ToastKind.Error);
        }
        VoiceMediaFailed(chat, id);
        AutoTranscribeMedia(chat, id, "", why);
        NoteMediaFailed(chat, id);
        NotifyMediaFailed(chat, id);
        foreach (MessageItem message in AllChatMessages()
            .Where(item => item.Chat == chat && item.Id == id)
            .Concat(ThreadCopies(chat, id))
            .Concat(KeptChatItems(chat, id)))
        {
            MarkUnavailable(message, why);
        }
        GalleryFileFailed(chat, id, why);
        TileFailed(chat, id, why);
        StarredMediaFailed(chat, id, why);
        _openWhenReady.Remove((chat, id));
        ViewerMediaFailed(chat, id, why);
        DownloadForActionFailed(chat, id);
        BulkExportMediaFailed(chat, id);
    }

    /// <summary>A photo or video says why on itself; a file says it under
    /// its name.</summary>
    private static void MarkUnavailable(MessageItem message, string why)
    {
        message.IsDownloading = false;
        if ((message.IsPicture && !message.IsSticker) || (message.IsVideo && !message.IsRound))
        {
            message.Unavailable = why;
        }
        else if (!message.IsPicture)
        {
            message.FileState = why switch
            {
                "gone" or "missing" => Strings.T("No longer available"),
                "sealed" => Strings.T("Open it on your phone"),
                "too_large" => Strings.T("Too large to download"),
                _ => Strings.T("Couldn't download. Click to try again"),
            };
        }
    }
}
