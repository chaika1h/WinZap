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
        public int Width { get; init; }
        public int Height { get; init; }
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
    private TextBlock _viewerStatus = null!;
    private Border _viewerFailed = null!;
    private Border _viewerFailedIcon = null!;
    /// <summary>What needs the file itself: copy it, save it, open it elsewhere.</summary>
    private readonly List<Button> _viewerFileActions = new();
    private TextBlock _viewerFailedTitle = null!;
    private TextBlock _viewerFailedBody = null!;
    private Button _viewerRetry = null!;
    private ProgressRing _viewerRing = null!;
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

    private void BuildViewer()
    {
        _viewer = new Grid
        {
            Visibility = Visibility.Collapsed,
            // Transparent so the Window's real Windows 11 Mica backdrop
            // shines through while _nav is hidden behind it.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        // The title bar's height, then the photo up to it: who and when, and
        // what to do, float over it on cards (ViewerChrome).
        _viewer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        _viewer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _viewer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _viewer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top left: who sent it and when. Top right: what to do with it.
        var bar = new Grid { ColumnSpacing = 2 };
        var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        _viewerPicture = new PersonPicture { Width = 32, Height = 32 };
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _viewerTitle = new TextBlock { Style = Res<Style>("BodyStrongTextBlockStyle") };
        _viewerTime = new TextBlock { Style = Res<Style>("CaptionTextBlockStyle"), Foreground = Res<Brush>("TextFillColorSecondaryBrush") };
        names.Children.Add(_viewerTitle);
        names.Children.Add(_viewerTime);
        who.Children.Add(_viewerPicture);
        who.Children.Add(names);
        int column = 0;
        void Action(string icon, string tip, Action action, bool needsMessage)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Button button = AddViewerButton(bar, column++, icon, tip, action);
            if (needsMessage)
            {
                _viewerMessageActions.Add(button);
            }
        }
        Action(FluentIcons.ToChat, Strings.T("Go to message"), ShowViewerInChat, false);
        _viewerGoTo = (Button)bar.Children[^1];
        Action(FluentIcons.Reply, Strings.T("Reply"), ReplyFromViewer, true);
        Action(FluentIcons.Forward, Strings.T("Forward"), () => _ = ForwardFromViewerAsync(), true);
        Action(FluentIcons.Emoji, Strings.T("React"), () => { }, true);
        _viewerMessageActions[^1].Flyout = ReactFlyout(() =>
            _viewerItems.Count > 0 && _viewerItems[_viewerIndex].Message is MessageItem message && CanReact(message) ? message : null);
        Action(FluentIcons.ScanText, Strings.T("Copy text from image"), () => _ = ExtractViewerTextAsync(), false);
        _viewerOcr = (Button)bar.Children[^1];
        Action(FluentIcons.Copy, Strings.T("Copy"), () => _ = CopyViewerAsync(), false);
        _viewerFileActions.Add((Button)bar.Children[^1]);
        Action(FluentIcons.Download, Strings.T("Save as"), () => _ = SaveViewerAsync(), false);
        _viewerFileActions.Add((Button)bar.Children[^1]);
        Action(FluentIcons.Outside, Strings.T("Open with another app"), () => _ = OpenViewerExternallyAsync(), false);
        _viewerFileActions.Add((Button)bar.Children[^1]);
        // Ticking several in the filmstrip, to forward, star, save or delete.
        Action(FluentIcons.Multiselect, Strings.T("Select"), StartViewerSelect, true);
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _viewerClose = AddViewerButton(bar, column, FluentIcons.Dismiss, Strings.T("Close (Esc)"), CloseViewer);
        _viewerActionBar = bar;
        // The actions, or in their place while selecting, the selection's.
        _viewerWhoCard = ViewerCard(who, WhoPadding, HorizontalAlignment.Left);
        _viewerActionsCard = ViewerCard(new Grid { Children = { bar, BuildViewerSelectBar() } }, new Thickness(4), HorizontalAlignment.Right);

        // Middle: the photo, the player, or the download in progress.
        _viewerStage = new Grid { Padding = new Thickness(88, 8, 88, 8) };
        Grid.SetRow(_viewerStage, 1);
        _viewerImage = new Image { Stretch = Stretch.Uniform };
        _viewerZoom = new ScrollViewer
        {
            Content = _viewerImage,
            ZoomMode = ZoomMode.Enabled,
            MinZoomFactor = 1,
            MaxZoomFactor = 8,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Auto,
        };
        _viewerGlide = new ZoomGlide(PutViewer);
        // Double-click zooms in on the point clicked, and back out.
        _viewerZoom.DoubleTapped += (_, args) =>
            ZoomViewerAt(args.GetPosition(_viewerZoom), _viewerZoom.ZoomFactor > 1.01f ? 1 : ZoomGlide.Tapped);
        _viewerZoom.SizeChanged += (_, _) =>
        {
            FitViewerImage();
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
        Grid videoHost = BuildVideoPlayer();
        _viewerStage.SizeChanged += (_, _) => FitPlayer();
        _viewerRing = new ProgressRing { IsActive = false, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _viewerStatus = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 96, 0, 0),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        _viewerStage.Children.Add(_viewerZoom);
        _viewerStage.Children.Add(videoHost);
        _viewerStage.Children.Add(_viewerRing);
        _viewerStage.Children.Add(_viewerStatus);
        _viewerStage.Children.Add(BuildViewerFailed());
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
        _viewer.Children.Add(_viewerStage);
        _viewerPrevious = Arrow(FluentIcons.ChevronLeft, Strings.T("Previous (Left arrow)"), HorizontalAlignment.Left, VirtualKey.Left, () => StepViewer(-1));
        _viewerNext = Arrow(FluentIcons.ChevronRight, Strings.T("Next (Right arrow)"), HorizontalAlignment.Right, VirtualKey.Right, () => StepViewer(1));
        Grid.SetRow(_viewerPrevious, 1);
        Grid.SetRow(_viewerNext, 1);
        _viewer.Children.Add(_viewerPrevious);
        _viewer.Children.Add(_viewerNext);
        Grid.SetRow(_viewerWhoCard, 1);
        Grid.SetRow(_viewerActionsCard, 1);
        _viewer.Children.Add(_viewerWhoCard);
        _viewer.Children.Add(_viewerActionsCard);

        // The caption, then the filmstrip of the chat's media floating in an acrylic card.
        _viewerCaption = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 720,
            Margin = new Thickness(16, 4, 16, 4),
        };
        Grid.SetRow(_viewerCaption, 2);
        _viewer.Children.Add(_viewerCaption);
        BuildFilmstripCard();
        Grid.SetRow(_filmstripCard, 3);
        _viewer.Children.Add(_filmstripCard);
        WatchViewerChrome();
        if (!_viewerThemeHooked)
        {
            _viewerThemeHooked = true;
            Theme.Changed += () =>
            {
                if (_viewerOpen)
                {
                    MarkFilmstrip(bringIntoView: false);
                }
            };
        }

        Grid.SetRowSpan(_viewer, Root.RowDefinitions.Count);
        Canvas.SetZIndex(_viewer, 100);
        Root.Children.Add(_viewer);
    }

    private Button Arrow(string icon, string tip, HorizontalAlignment side, VirtualKey key, Action action)
    {
        var button = new Button
        {
            Content = FluentIcons.Sign(icon, 20),
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            // As far in as the cards and the filmstrip.
            Margin = new Thickness(16, 0, 16, 0),
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = key });
        button.Click += (_, _) => action();
        return button;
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
        ShowViewer(history: history);
        if (history)
        {
            AskViewerHistory(message.Chat, chatName);
        }
    }

    private void OpenViewer(List<ViewerItem> items, int index)
    {
        _viewerItems = items;
        _viewerIndex = index;
        ShowViewer();
    }

    /// <summary>The viewer, on the item at its index. Where it ends is set
    /// first and its motion let go once it is laid out (Motion.Play), with
    /// the chat's behind it: begun before, most of it passed unseen.</summary>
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
        OpenFilmstrip(history);
        ShowViewerItem(preservePlayback);
        _viewerOpen = true;
        _viewer.IsHitTestVisible = true;
        _viewer.Visibility = Visibility.Visible;
        _viewer.Opacity = 1;
        SyncMicaOverlayBackdrop(fadeMs: 160);
        var scale = new ScaleTransform();
        _viewerStage.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        _viewerStage.RenderTransform = scale;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(_viewer, "Opacity", 0, 1, Motion.Fast, Motion.DecelerateMin));
        storyboard.Children.Add(Motion.Tween(scale, "ScaleX", 0.94, 1, Motion.Gentle, Motion.DecelerateMax));
        storyboard.Children.Add(Motion.Tween(scale, "ScaleY", 0.94, 1, Motion.Gentle, Motion.DecelerateMax));
        Motion.Play(_viewer, storyboard);
        // Out of the message box behind, so the arrow keys step through media.
        _viewerClose.Focus(FocusState.Programmatic);
        // Its cards shown, then over a photo or video gone after a rest.
        ViewerActivity();
    }

    private void CloseViewer() => CloseViewer(keepPlaying: false);

    private void CloseViewer(bool keepPlaying)
    {
        if (_viewer.Visibility != Visibility.Visible)
        {
            return;
        }
        bool wasVideo = _videoHost.Visibility == Visibility.Visible;
        EndViewerSelect(animate: false);
        ResetViewerChrome();
        StopViewerHistory();
        if (!keepPlaying)
        {
            StopPlayer();
        }
        HideVideoHost();
        // Closed while it waited for the file: not left turning unseen.
        _viewerRing.IsActive = false;
        _viewerOpen = false;
        _viewer.IsHitTestVisible = false;
        if (wasVideo)
        {
            // MediaPlayerElement renders on a DirectComposition SwapChain that punches a
            // rectangular hole through _nav while fading out; collapsing immediately avoids
            // both the punch-through rectangle and any empty Mica frame.
            Motion.Cancel(_viewer);
            _viewer.Visibility = Visibility.Collapsed;
            ReleaseViewer();
            SyncMicaOverlayBackdrop();
        }
        else
        {
            SyncMicaOverlayBackdrop(fadeMs: 150);
            Motion.Fade(_viewer, 0, Motion.Fast, Motion.DecelerateMin, () =>
            {
                if (!_viewerOpen)
                {
                    _viewer.Visibility = Visibility.Collapsed;
                    ReleaseViewer();
                }
            });
        }
        // Opened from the Media window: back to it.
        if (_viewerBackToMedia)
        {
            _viewerBackToMedia = false;
            ReturnToMediaWindow();
        }
        else
        {
            ScheduleComposerFocusRestore();
        }
    }

    /// <summary>Closed and gone from sight: its photo and the filmstrip's
    /// pictures are not kept.</summary>
    private void ReleaseViewer()
    {
        ClearPhoto();
        ClearFilmstrip();
    }

    private void StepViewer(int step)
    {
        if (_viewer.Visibility != Visibility.Visible)
        {
            return;
        }
        int next = _viewerIndex + step;
        if (next < 0 || next >= _viewerItems.Count)
        {
            return;
        }
        _viewerIndex = next;
        ShowViewerItem();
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
        _viewerPrevious.Visibility = _viewerIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        _viewerNext.Visibility = _viewerIndex < _viewerItems.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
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
        // From the open chat (its bubbles, or its media gallery): its message is there to go to.
        _viewerGoTo.Visibility = item.Id.Length > 0 && (_open?.Id == item.Chat || _viewerBackToMedia) ? Visibility.Visible : Visibility.Collapsed;
        _viewerCaption.Text = item.Caption;
        _viewerCaption.Visibility = item.Caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateViewerArrows();
        MarkFilmstrip();
        _viewerStatus.Text = "";
        _viewerFailed.Visibility = Visibility.Collapsed;
        bool ready = item.Path.Length > 0 && File.Exists(item.Path);
        _viewerOcr.Visibility = item.Kind == "image" && ready ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button action in _viewerFileActions)
        {
            action.Visibility = Visibility.Visible;
        }
        _viewerRing.IsActive = !ready;
        _viewerRing.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        if (!ready)
        {
            // The preview while the file downloads.
            item.Message?.LoadVisuals();
            ShowPhoto(item, ready: false);
            HideVideoHost();
            int known = item.Message is { IsDownloading: true, DownloadPercent: >= 0 } ? item.Message.DownloadPercent : -1;
            _viewerRing.Maximum = 100;
            _viewerRing.IsIndeterminate = known < 0;
            _viewerRing.Value = Math.Max(0, known);
            _viewerStatus.Text = known < 0 ? Strings.T("Downloading…") : Strings.F($"Downloading… {known}%");
            if (item.Message is not null)
            {
                item.Message.FileState = Strings.T("Downloading…");
                item.Message.Unavailable = "";
                item.Message.IsDownloading = true;
            }
            Engine.GetMedia(item.Chat, item.Id);
            return;
        }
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
        }
    }

    /// <summary>On the photo or the player, not the space around them.</summary>
    private bool InViewerMedia(DependencyObject? node)
    {
        for (; node is not null && !ReferenceEquals(node, _viewerStage); node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, _viewerImage)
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
            _viewerZoom.ChangeView(Math.Max(0, _panFromX - (at.X - from.X)), Math.Max(0, _panFromY - (at.Y - from.Y)), null, true);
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
            SharpenPhoto();
        };
        // The keyboard's zoom: +, - (or the keypad's), and 0 for the whole photo.
        void Key(VirtualKey key, Action act)
        {
            var accelerator = new KeyboardAccelerator { Key = key };
            accelerator.Invoked += (_, args) =>
            {
                if (_viewerZoom.Visibility == Visibility.Visible)
                {
                    args.Handled = true;
                    act();
                }
            };
            _viewer.KeyboardAccelerators.Add(accelerator);
        }
        Windows.Foundation.Point Middle() => new(_viewerZoom.ViewportWidth / 2, _viewerZoom.ViewportHeight / 2);
        void Step(double by) => ZoomViewerBy(Middle(), by);
        Key(VirtualKey.Add, () => Step(ZoomGlide.Step));
        Key((VirtualKey)187 /* = and + */, () => Step(ZoomGlide.Step));
        Key(VirtualKey.Subtract, () => Step(1 / ZoomGlide.Step));
        Key((VirtualKey)189 /* - */, () => Step(1 / ZoomGlide.Step));
        Key(VirtualKey.Number0, () => ZoomViewerAt(Middle(), 1));
        Key(VirtualKey.NumberPad0, () => ZoomViewerAt(Middle(), 1));

        // Ctrl+C copies the current photo or media file when no dialog or text box owns focus.
        var copyKey = new KeyboardAccelerator { Key = VirtualKey.C, Modifiers = VirtualKeyModifiers.Control };
        copyKey.Invoked += (sender, args) =>
        {
            if (_viewer.Visibility != Visibility.Visible || _viewerItems.Count == 0)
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

    /// <summary>The photo's size when all of it is seen.</summary>
    private (double Width, double Height) ViewerPhotoSize => (_viewerImage.ActualWidth, _viewerImage.ActualHeight);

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
        _viewerZoom.ChangeView(Math.Max(0, x), Math.Max(0, y), (float)spot.Scale, disableAnimation: true);
    }

    /// <summary>The photo fills the stage at zoom 1.</summary>
    private void FitViewerImage()
    {
        _viewerImage.MaxWidth = Math.Max(1, _viewerZoom.ViewportWidth);
        _viewerImage.MaxHeight = Math.Max(1, _viewerZoom.ViewportHeight);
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
        double room = Math.Max(1, _viewerStage.ActualWidth - _viewerStage.Padding.Left - _viewerStage.Padding.Right);
        if (item.Kind == "audio")
        {
            FitVideoBar(room, null);
            return;
        }
        double height = Math.Max(1, _viewerStage.ActualHeight - _viewerStage.Padding.Top - _viewerStage.Padding.Bottom);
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

    /// <summary>Updates the viewer's progress ring and caption while its file downloads.</summary>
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
        int clamped = Math.Clamp(percent, 0, 99);
        _viewerRing.Maximum = 100;
        _viewerRing.IsIndeterminate = false;
        _viewerRing.Value = clamped;
        _viewerStatus.Text = Strings.F($"Downloading… {clamped}%");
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
                if (index == _viewerIndex && _viewer.Visibility == Visibility.Visible)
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
        _viewerFailedIcon = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(28),
            Margin = new Thickness(0, 0, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
        };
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
            CornerRadius = new CornerRadius(8),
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
        if (_viewer.Visibility != Visibility.Visible || _viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Chat != chat || item.Id != id)
        {
            return;
        }
        _viewerRing.IsActive = false;
        _viewerRing.Visibility = Visibility.Collapsed;
        _viewerStatus.Text = "";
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

    private Button _viewerGoTo = null!;

    /// <summary>Go to message: the viewer closes and the chat shows the
    /// message, tinted, loading the stretch around it when it isn't loaded.</summary>
    private void ShowViewerInChat()
    {
        ViewerItem item = _viewerItems[_viewerIndex];
        // To the chat, not back to the Media window: that goes, as when closed.
        if (_viewerBackToMedia)
        {
            _viewerBackToMedia = false;
            DropMediaWindow();
        }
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

        bool hasGoTo = item.Id.Length > 0 && (_open?.Id == item.Chat || _viewerBackToMedia);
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
        picker.FileTypeChoices.Add(extension.TrimStart('.').ToUpperInvariant() + " file", new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? target = await picker.PickSaveFileAsync();
        if (target is not null)
        {
            File.Copy(item.Path, target.Path, overwrite: true);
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

    private async Task ExtractViewerTextAsync()
    {
        if (_ocrBusy || _viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Kind != "image" || item.Path.Length == 0 || !File.Exists(item.Path))
        {
            return;
        }

        _ocrBusy = true;
        _viewerOcr.IsEnabled = false;
        try
        {
            IReadOnlyList<Windows.Globalization.Language> available = OcrEngine.AvailableRecognizerLanguages;
            OcrEngine? engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null && available.Count > 0)
            {
                engine = OcrEngine.TryCreateFromLanguage(available[0]);
            }
            if (engine is null)
            {
                Toast(Strings.T("No Windows OCR language pack installed"), ToastKind.Error);
                return;
            }

            string text = await RecognizeImageTextAsync(item.Path, engine);
            if (string.IsNullOrWhiteSpace(text))
            {
                Toast(Strings.T("No text found in image"), ToastKind.Info);
                return;
            }

            // AcceptsReturn MUST be set before Text; otherwise WinUI 3 TextBox
            // strips everything after the first newline during Text assignment.
            var box = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                IsReadOnly = true,
                MinHeight = 160,
                MaxHeight = 360,
                Width = 460,
            };
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            box.Text = text;
            box.SelectionStart = 0;
            box.SelectionLength = 0;

            UIElement dialogContent = box;
            if (available.Count > 1)
            {
                var panel = new StackPanel { Spacing = 8 };
                var langBox = new ComboBox { MinWidth = 200 };
                int initialIdx = 0;
                for (int i = 0; i < available.Count; i++)
                {
                    Windows.Globalization.Language lang = available[i];
                    langBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang });
                    if (lang.LanguageTag.Equals(engine.RecognizerLanguage.LanguageTag, StringComparison.OrdinalIgnoreCase))
                    {
                        initialIdx = i;
                    }
                }
                langBox.SelectedIndex = initialIdx;
                langBox.SelectionChanged += async (_, _) =>
                {
                    if (langBox.SelectedItem is ComboBoxItem { Tag: Windows.Globalization.Language picked }
                        && OcrEngine.TryCreateFromLanguage(picked) is OcrEngine switched)
                    {
                        langBox.IsEnabled = false;
                        try
                        {
                            string refreshed = await RecognizeImageTextAsync(item.Path, switched);
                            text = refreshed;
                            box.Text = string.IsNullOrWhiteSpace(refreshed) ? Strings.T("No text found in image") : refreshed;
                            box.SelectionStart = 0;
                            box.SelectionLength = 0;
                        }
                        catch (Exception)
                        {
                        }
                        finally
                        {
                            langBox.IsEnabled = true;
                        }
                    }
                };
                panel.Children.Add(langBox);
                panel.Children.Add(box);
                dialogContent = panel;
            }

            var dialog = new ContentDialog
            {
                Title = Strings.T("Text in image"),
                Content = dialogContent,
                PrimaryButtonText = Strings.T("Copy all"),
                CloseButtonText = Strings.T("Close"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot,
                RequestedTheme = Theme.Current,
            };
            if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
            {
                CopyToClipboard(text);
                Toast(Strings.T("Text copied"), ToastKind.Success);
            }
        }
        catch (Exception)
        {
            Toast(Strings.T("Couldn't read text from image"), ToastKind.Error);
        }
        finally
        {
            _ocrBusy = false;
            _viewerOcr.IsEnabled = true;
        }
    }

    private static async Task<string> RecognizeImageTextAsync(string path, OcrEngine engine)
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);

        uint width = decoder.OrientedPixelWidth;
        uint height = decoder.OrientedPixelHeight;
        uint maxDim = OcrEngine.MaxImageDimension;
        var transform = new BitmapTransform();
        if (width > maxDim || height > maxDim)
        {
            double scale = Math.Min((double)maxDim / width, (double)maxDim / height);
            transform.ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale));
            transform.ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        else if (Math.Max(width, height) < 1600 && width > 0 && height > 0)
        {
            // WhatsApp compresses screenshots; modest upscaling improves small-font OCR accuracy.
            double up = Math.Min(2.0, Math.Min((double)maxDim / width, (double)maxDim / height));
            if (up > 1.1)
            {
                transform.ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * up));
                transform.ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * up));
                transform.InterpolationMode = BitmapInterpolationMode.Cubic;
            }
        }

        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage);

        OcrResult result = await engine.RecognizeAsync(bitmap);
        if (result.Lines is null || result.Lines.Count == 0)
        {
            return "";
        }
        return string.Join(Environment.NewLine, result.Lines.Select(line => line.Text).Where(line => !string.IsNullOrWhiteSpace(line)));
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
            bool gone = why is "gone" or "missing";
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
                "too_large" => Strings.T("Too large to download"),
                _ => Strings.T("Couldn't download. Click to try again"),
            };
        }
    }
}
