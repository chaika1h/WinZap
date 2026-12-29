using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace WinZap;

/// <summary>What is about to be sent, before it is: over the chat.</summary>
public sealed partial class MainWindow
{
    /// <summary>The one open now.</summary>
    private SendScreen? _sendScreen;

    private void CancelMediaTray() => _sendScreen?.Leave();

    private bool EscapeMediaTray() => _sendScreen?.Escape() ?? false;

    /// <summary>Shows what is to be sent, and sends it if that is what is
    /// said; else the files made for it go.</summary>
    /// <param name="asPhotos">What the "+" picks: photos and videos, files
    /// as they are, or (null) either.</param>
    private async Task<bool> ConfirmMediaBatchAsync(List<MediaDraft> drafts, bool? asPhotos)
    {
        if (_open is not ChatItem chat || drafts.Count == 0)
        {
            return false;
        }
        CancelMediaTray();
        // As it is now: it may go after another chat was opened.
        string? replyTo = _replyTo is not null && _replyTo.Chat == chat.Id ? _replyTo.Id : null;
        bool send = await new SendScreen(this, chat, drafts, asPhotos).RunAsync();
        if (send)
        {
            for (int at = 0; at < drafts.Count; at++)
            {
                SendDraft(chat, drafts[at], at == 0 ? replyTo : null);
            }
            if (_open == chat)
            {
                CancelReply();
            }
        }
        foreach (MediaDraft draft in drafts)
        {
            draft.DropFiles(sent: send);
        }
        return send;
    }

    /// <summary>
    /// The page a photo, a video or a file waits on before it is sent: to
    /// whom, the thing itself on its own light, one bar with what can be done
    /// to it, and the message box, as the chat has it, for its caption. What
    /// is done to it is kept beside it (<see cref="MediaDraft"/>) and made
    /// into a file of its own when it is sent, or before, while nobody waits.
    /// Photos, videos and files each have their part in a file of their own.
    /// </summary>
    private sealed partial class SendScreen
    {
        /// <summary>Narrower, the tools are icons alone.</summary>
        private const double Narrow = 560;

        private readonly MainWindow _window;
        private readonly ChatItem _chat;
        private readonly List<MediaDraft> _drafts;
        private readonly bool? _asPhotos;
        private readonly TaskCompletionSource<bool> _ended = new();

        private readonly Border _view;
        private readonly Grid _layout = new();
        private readonly Image _glow = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, Opacity = 0 };
        private readonly TextBlock _meta;
        private readonly Grid _room = new();
        private readonly ContentControl _roomHost;
        private readonly SendBar _bar = new();
        private readonly Button _before, _after;

        private int _selected;
        private MediaDraft? _shown;
        private int _shownAt;
        private bool _syncing;
        private bool _closed;
        /// <summary>Its page is gone, and it goes on making what was sent
        /// from it.</summary>
        private bool _away;
        private bool _pageGone;
        /// <summary>Until the page is in, a video waits to load: setting
        /// Windows' video up the first time made its entrance skip.</summary>
        private bool _settling = true;
        /// <summary>Going from one file to another, just now.</summary>
        private bool _changing;

        private MediaDraft? Item => _selected >= 0 && _selected < _drafts.Count ? _drafts[_selected] : null;

        private bool Many => _drafts.Count > 1;

        public SendScreen(MainWindow window, ChatItem chat, List<MediaDraft> drafts, bool? asPhotos)
        {
            (_window, _chat, _drafts, _asPhotos) = (window, chat, drafts, asPhotos);

            // --- to whom ---
            Button leave = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Cancel"), () => Escape(leave: true), width: 36, height: 36, size: 18);
            TextBlock name = InfoPieces.Words(chat.Name, 15, strong: true);
            AutomationProperties.SetHeadingLevel(name, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
            _meta = InfoPieces.Words("", 12.5, second: true);
            var whom = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, _meta } };
            FrameworkElement face = window.CallAvatar(chat.Id, chat.Name, 36);
            face.VerticalAlignment = VerticalAlignment.Center;
            Grid head = InfoPieces.Columns(12, (leave, false), (face, false), (whom, true));
            head.Height = 62;
            head.Padding = new Thickness(14, 0, 20, 0);

            // --- what is sent ---
            BuildPhoto();
            BuildVideo();
            BuildFiles();
            _before = Step(FluentIcons.Small.ChevronLeft, Strings.T("Previous"), HorizontalAlignment.Left, -1);
            _after = Step(FluentIcons.Small.ChevronRight, Strings.T("Next"), HorizontalAlignment.Right, 1);
            foreach (FrameworkElement part in new FrameworkElement[] { _photo.View, _film.View, _page.View, _card, _before, _after })
            {
                part.Visibility = Visibility.Collapsed;
                _room.Children.Add(part);
            }
            // It takes the keyboard from the caption while something is done
            // to the photo: Esc, Ctrl+Z and Enter are the photo's then.
            _roomHost = new ContentControl
            {
                Content = _room,
                IsTabStop = true,
                UseSystemFocusVisuals = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            AutomationProperties.SetName(_roomHost, Strings.T("Preview"));

            _bar.View.Margin = new Thickness(16, 0, 16, 14);
            BuildCaption();
            BuildTiles();

            foreach (FrameworkElement row in new FrameworkElement[] { head, _roomHost, _filmRow, _bar.View, _tileScroll, _composer })
            {
                _layout.RowDefinitions.Add(new RowDefinition
                {
                    Height = row == _roomHost ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                });
                Grid.SetRow(row, _layout.RowDefinitions.Count - 1);
                _layout.Children.Add(row);
            }
            Grid.SetRowSpan(_glow, _layout.RowDefinitions.Count);
            _layout.Children.Insert(0, _glow);
            Grid.SetRowSpan(_mentions.Card, _layout.RowDefinitions.Count - 1);
            Canvas.SetZIndex(_mentions.Card, 60);
            _layout.Children.Add(_mentions.Card);
            _layout.SizeChanged += (_, args) =>
            {
                if (args.NewSize.Width != args.PreviousSize.Width)
                {
                    Fit(args.NewSize.Width);
                }
            };
            Fit(double.PositiveInfinity);

            // Nothing behind it: the window's own Mica shows (the chat is
            // hidden while it is open).
            _view = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(8, 0, 0, 0),
                Child = _layout,
            };
            AutomationProperties.SetName(_view, Strings.F($"Send to {chat.Name}"));
            _view.PreviewKeyDown += KeyPressed;
            // Files dropped on it join what is there.
            _view.AllowDrop = true;
            _view.DragOver += (_, args) =>
            {
                if (!_sending && args.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    args.AcceptedOperation = DataPackageOperation.Copy;
                    args.DragUIOverride.Caption = Strings.T("Add another file");
                }
            };
            _view.Drop += async (_, args) =>
            {
                DragOperationDeferral deferral = args.GetDeferral();
                try
                {
                    await _window.TakeAsync(args.DataView);
                }
                finally
                {
                    deferral.Complete();
                }
            };
        }

        private Button Step(string icon, string tip, HorizontalAlignment side, int by)
        {
            Button button = InfoPieces.Quiet(FluentIcons.MakeSmall(icon), 36, tip, () => Select(_selected + by));
            button.Width = 36;
            button.CornerRadius = new CornerRadius(18);
            button.Background = Theme.Brush("AcrylicInAppFillColorDefaultBrush");
            button.BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush");
            button.BorderThickness = new Thickness(1);
            button.HorizontalAlignment = side;
            button.Margin = new Thickness(8, 0, 8, 0);
            return button;
        }

        private void Fit(double width)
        {
            bool narrow = width < Narrow;
            _roomHost.Margin = narrow ? new Thickness(14, 4, 14, 14) : new Thickness(28, 6, 28, 16);
            _bar.Wordy(!narrow);
            FitFilm(narrow);
        }

        // --- open and closed -------------------------------------------------------

        /// <summary>Over the chat until it is sent (true) or left.</summary>
        public async Task<bool> RunAsync()
        {
            Show();
            _window._sendScreen = this;
            Canvas.SetZIndex(_view, 120);
            // The chat fades away, quickly, as this rises in over it.
            Motion.Fade(_window.ConversationView, 0, Motion.Fast, Motion.AccelerateMid);
            _window.ConversationView.IsHitTestVisible = false;
            _window.ChatColumn.Children.Add(_view);
            Motion.SlideUp(_layout, distance: 16, milliseconds: Motion.Slow);
            // What takes this thread long (a video's player, its strip of
            // frames) once it stands still.
            Later(Motion.Slow + 80, () =>
            {
                _settling = false;
                if (!_closed)
                {
                    Show();
                    TakeKeyboard();
                }
            });
            TakeKeyboard();
            try
            {
                return await _ended.Task;
            }
            finally
            {
                Close();
            }
        }

        /// <summary>The keyboard in here, in the caption if it takes one:
        /// left in the chat's message box, Enter would send what is in that.</summary>
        private void TakeKeyboard()
        {
            if (_window._locked)
            {
                return;
            }
            object? focused = _view.XamlRoot is XamlRoot root ? FocusManager.GetFocusedElement(root) : null;
            for (DependencyObject? at = focused as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, _view))
                {
                    return;
                }
            }
            ((Control)(_caption.IsEnabled ? _caption : _roomHost)).Focus(FocusState.Programmatic);
        }

        private void Close()
        {
            _closed = !_away || _ended.Task.IsCompleted;
            if (_pageGone)
            {
                return;
            }
            _pageGone = true;
            if (ReferenceEquals(_window._emojiTarget, _caption))
            {
                _window._emojiTarget = null;
                _window._panel?.Hide();
            }
            if (!_away)
            {
                _stopping?.Cancel();
            }
            CloseVideo();
            ClosePdf();
            _stage.Clear();
            // Out: it fades away quickly as the chat comes back under it.
            _view.IsHitTestVisible = false;
            Motion.Fade(_view, 0, Motion.Fast, Motion.AccelerateMid, () => _window.ChatColumn.Children.Remove(_view));
            if (ReferenceEquals(_window._sendScreen, this))
            {
                _window._sendScreen = null;
                Motion.Fade(_window.ConversationView, 1, Motion.Normal, Motion.DecelerateMid);
                _window.ConversationView.IsHitTestVisible = true;
                // Not when another of these took its place, or WinZap was
                // locked: the keyboard is theirs.
                if (!_window._locked)
                {
                    _window.Composer.Focus(FocusState.Programmatic);
                }
            }
        }

        public void End(bool send) => _ended.TrySetResult(send);

        /// <summary>Its chat is left: nothing is sent, unless Send was pressed
        /// already. Then it goes all the same, to that chat, once it is made.</summary>
        public void Leave()
        {
            if (!_sending)
            {
                End(false);
                return;
            }
            _away = true;
            Close();
        }

        /// <summary>One step back: the suggestions, making the videos, the
        /// tool in use (what was done with it stays), and only then the page.</summary>
        /// <param name="leave">Its cross was clicked: all the way.</param>
        public bool Escape(bool leave = false)
        {
            if (_sending)
            {
                _stopping?.Cancel();
            }
            else if (leave)
            {
                End(false);
            }
            else if (_mentions.Open)
            {
                _mentions.Dismiss();
            }
            else if (_stage.Tool != PhotoTool.None)
            {
                Use(PhotoTool.None);
            }
            else
            {
                End(false);
            }
            return true;
        }

        // --- which one is shown ------------------------------------------------------

        private void Select(int at)
        {
            if (_sending || at < 0 || at >= _drafts.Count || at == _selected)
            {
                return;
            }
            Use(PhotoTool.None, focus: false);
            _selected = at;
            Show();
        }

        /// <summary>More to send: the new ones join, the first of them shown.</summary>
        public bool Add(List<MediaDraft> more)
        {
            if (_closed || _sending)
            {
                return false;
            }
            if (more.Count > 0)
            {
                Use(PhotoTool.None, focus: false);
                _selected = _drafts.Count;
                _drafts.AddRange(more);
                Show();
            }
            return true;
        }

        private async Task AddAsync()
        {
            IReadOnlyList<StorageFile> files = await _window.PickFilesForAttachAsync(_asPhotos);
            var more = new List<MediaDraft>();
            foreach (StorageFile file in files)
            {
                if (await _window.PrepareDraftAsync(file, _asPhotos) is MediaDraft draft)
                {
                    more.Add(draft);
                }
            }
            if (!Add(more))
            {
                DiscardDrafts(more);
            }
        }

        private void Remove(MediaDraft item)
        {
            int at = _drafts.IndexOf(item);
            if (at < 0 || !Many || _sending)
            {
                return;
            }
            Use(PhotoTool.None, focus: false);
            if (ReferenceEquals(item, Item))
            {
                ReleasePlayer();
                ClosePdf();
            }
            _drafts.RemoveAt(at);
            item.Removed = true;
            item.DropFiles(sent: false);
            if (_selected > at || _selected >= _drafts.Count)
            {
                _selected--;
            }
            Show();
        }

        /// <summary>The page as things stand: which one is shown, what can be
        /// done to it, what was.</summary>
        private void Show()
        {
            if (Item is not MediaDraft item)
            {
                return;
            }
            bool another = _changing = _shown is not null && !ReferenceEquals(_shown, item);
            if (!ReferenceEquals(_shown, item))
            {
                _photo.Settle();
                _film.Settle();
                ReleasePlayer();
                ClosePdf();
                _stage.Clear();
            }
            FrameworkElement view = item switch
            {
                { Kind: "image" } or { MimeType: "image/gif", Preview: not null } => ShowPhoto(item),
                { Kind: "video" } => ShowVideo(item),
                _ => ShowFile(item),
            };
            foreach (FrameworkElement part in new FrameworkElement[] { _photo.View, _film.View, _page.View, _card })
            {
                part.Visibility = part == view ? Visibility.Visible : Visibility.Collapsed;
            }
            _filmRow.Visibility = item.Kind == "video" ? Visibility.Visible : Visibility.Collapsed;
            _changing = false;
            if (another)
            {
                Motion.DrillIn(view, back: _selected < _shownAt);
            }
            (_shown, _shownAt) = (item, _selected);
            ShowGlow(item);
            Sync();
            if (another)
            {
                TakeKeyboard();
            }
        }

        /// <summary>The words, the tools and the small pictures.</summary>
        private void Sync()
        {
            if (Item is not MediaDraft item)
            {
                return;
            }
            _meta.Text = _sending && _progress.Length > 0
                ? _progress
                : (Many ? $"{_selected + 1}/{_drafts.Count} · " : "") + About(item);
            ToolTipService.SetToolTip(_meta, item.FileName);
            bool still = _stage.Tool == PhotoTool.None && !_sending;
            _before.Visibility = still && _selected > 0 ? Visibility.Visible : Visibility.Collapsed;
            _after.Visibility = still && _selected < _drafts.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
            _bar.Show(_sending ? -1 : item switch
            {
                { Kind: "image" } => PhotoTools(item),
                { Kind: "video" } => VideoTools(item),
                _ => FileTools(item),
            });
            SyncBadge(_photo, item.Kind == "image" && item.ViewOnce && still);
            SyncBadge(_film, item.Kind == "video" && item.ViewOnce);
            SyncCaption(item);
            SyncTiles();
        }

        private static string About(MediaDraft item) => item.Kind switch
        {
            "image" => $"{Strings.T("Photo")} · {item.Width} × {item.Height} · {Format.Size(item.FileSize)}",
            "video" => $"{Strings.T(item.AsGif ? "GIF" : "Video")} · "
                + (item.Rotation / 90 % 2 == 0 ? $"{item.OriginalWidth} × {item.OriginalHeight}" : $"{item.OriginalHeight} × {item.OriginalWidth}"),
            "audio" => $"{Strings.T("Audio")} · {Format.Size(item.FileSize)}",
            // A moving GIF: its name is nowhere else.
            _ when item.MimeType == "image/gif" => $"{item.FileName} · {Format.Size(item.FileSize)}",
            _ => $"{Strings.T("Document")} · {Format.Size(item.FileSize)}",
        };

        /// <summary>That it can be opened once, on the thing itself.</summary>
        private static void SyncBadge(SendFrame frame, bool once)
        {
            if (once == frame.Badges.Children.Count > 0)
            {
                return;
            }
            frame.Badges.Children.Clear();
            if (!once)
            {
                return;
            }
            var white = new SolidColorBrush(Microsoft.UI.Colors.White);
            var badge = new Border
            {
                Height = 28,
                Padding = new Thickness(8, 0, 11, 0),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA8, 0, 0, 0)),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        FluentIcons.Make(FluentIcons.Once, 16, white),
                        new TextBlock { Text = Strings.T("Once"), FontSize = 12.5, Foreground = white, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            frame.Badges.Children.Add(badge);
            Motion.PopIn(badge);
        }

        // --- its light ---------------------------------------------------------------

        private string _glowOf = "";

        /// <summary>The page takes the light of what is on it: its own
        /// colours, blurred past telling. Made of the small picture that is
        /// sent along with it.</summary>
        private async void ShowGlow(MediaDraft item)
        {
            string of = item.Kind is "image" or "video" ? item.Thumb : "";
            if (of == _glowOf)
            {
                return;
            }
            _glowOf = of;
            try
            {
                Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap? light =
                    of.Length > 0 ? await StickerGlow.Of(Convert.FromBase64String(of), 10, 8) : null;
                if (of != _glowOf || _closed)
                {
                    return;
                }
                if (light is null)
                {
                    Motion.Fade(_glow, 0, Motion.Normal, Motion.EasyEase);
                    return;
                }
                _glow.Source = light;
                Motion.Fade(_glow, Theme.Current == ElementTheme.Light ? 0.34 : 0.3, Motion.Slow, Motion.DecelerateMin);
            }
            catch (Exception)
            {
                // Only its light.
            }
        }

        // --- the keyboard ------------------------------------------------------------

        private void KeyPressed(object sender, KeyRoutedEventArgs args)
        {
            if (_sending)
            {
                // Esc gets through, and stops it.
                args.Handled = args.Key != VirtualKey.Escape;
                return;
            }
            object? focused = _view.XamlRoot is XamlRoot root ? FocusManager.GetFocusedElement(root) : null;
            bool control = IsDown(VirtualKey.Control), shift = IsDown(VirtualKey.Shift), alt = IsDown(VirtualKey.Menu);
            if (control && !alt && !shift)
            {
                args.Handled = args.Key switch
                {
                    // A text box pastes for itself, and undoes its own words.
                    VirtualKey.V => focused is not TextBox && Paste(),
                    VirtualKey.Z => focused is not TextBox && Undo(),
                    _ => false,
                };
                return;
            }
            if (control || alt || Item is not MediaDraft item)
            {
                return;
            }
            bool typing = focused is TextBox { Text.Length: > 0 };
            if (args.Key == VirtualKey.Delete)
            {
                // In the caption it deletes a letter, if there is one; held
                // down there until none is left, it goes no further.
                if (!typing && Many && _stage.Tool == PhotoTool.None && !args.KeyStatus.WasKeyDown)
                {
                    Remove(item);
                    args.Handled = true;
                }
                return;
            }
            if (args.Key is VirtualKey.PageDown or VirtualKey.PageUp && item.PageCount > 1)
            {
                GoToPage(item, item.Page + (args.Key == VirtualKey.PageDown ? 1 : -1));
                args.Handled = true;
                return;
            }
            if (focused is TextBox)
            {
                return;
            }
            if (args.Key == VirtualKey.Enter && focused is not Button)
            {
                // From the photo too: what is being done to it is done.
                if (_window._settings.EnterSends)
                {
                    Send();
                    args.Handled = true;
                }
                return;
            }
            if (args.Key == VirtualKey.Space && (item.Kind == "video" || item.IsSound))
            {
                // Another button's Space presses that button.
                if (focused is not Button || ReferenceEquals(focused, _play) || ReferenceEquals(focused, _listen))
                {
                    PlayOrPause();
                    args.Handled = true;
                }
            }
            else if (item.Kind == "video")
            {
                args.Handled = VideoKey(item, args.Key, shift);
            }
            // The arrows move a sound along while its slider has them.
            else if (_stage.Tool == PhotoTool.None && args.Key is VirtualKey.Left or VirtualKey.Right && Many && focused is not Slider)
            {
                Select(_selected + (args.Key == VirtualKey.Right ? 1 : -1));
                args.Handled = true;
            }
        }

        /// <summary>A picture or files copied join what is there.</summary>
        private bool Paste()
        {
            try
            {
                DataPackageView copied = Clipboard.GetContent();
                if (!HasMedia(copied))
                {
                    return false;
                }
                _ = _window.TakeAsync(copied);
                return true;
            }
            catch (Exception)
            {
                // Held by another app for a moment.
                return false;
            }
        }
    }
}
