using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace WinZap;

/// <summary>
/// A profile picture at full size over the window, as WhatsApp shows one
/// when it is clicked: who it is on the top left, a close button on the
/// right; a click beside the picture or Esc closes it. Also taking a new
/// profile picture with the camera.
/// </summary>
public sealed partial class MainWindow
{
    private Grid? _pictureView;
    private Image _pictureImage = null!;
    private PersonPicture _pictureWho = null!;
    private TextBlock _pictureName = null!;
    private ProgressRing _pictureLoading = null!;
    private TextBlock _pictureNone = null!;
    private string? _pictureFor;
    private string _picturePath = "";
    private Button _pictureCopy = null!;
    private bool _pictureViewOpen;

    private void BuildPictureView()
    {
        _pictureView = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        _pictureView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pictureView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Below the window's own title bar, as the media viewer's bar.
        var header = new Grid { Padding = new Thickness(24, 10, 16, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _pictureWho = new PersonPicture { Width = 40, Height = 40 };
        header.Children.Add(_pictureWho);
        _pictureName = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Style = Res<Style>("BodyStrongTextBlockStyle") };
        Grid.SetColumn(_pictureName, 1);
        header.Children.Add(_pictureName);
        _pictureCopy = IconButton("\uE8C8", Strings.T("Copy"), () => _ = CopyPictureViewAsync(), 16);
        _pictureCopy.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_pictureCopy, 2);
        header.Children.Add(_pictureCopy);
        Button close = IconButton("", Strings.T("Close (Esc)"), ClosePictureView, 16);
        Grid.SetColumn(close, 3);
        header.Children.Add(close);
        var headerFrame = new Border
        {
            Margin = new Thickness(0, 40, 0, 0),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 1),
            Child = header,
        };
        _pictureView.Children.Add(headerFrame);

        var middle = new Grid { Padding = new Thickness(48, 24, 48, 48), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Grid.SetRow(middle, 1);
        _pictureImage = new Image
        {
            Stretch = Stretch.Uniform,
            MaxWidth = 760,
            MaxHeight = 760,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        // A click on the picture itself keeps it open; anywhere else closes.
        _pictureImage.Tapped += (_, args) => args.Handled = true;
        _pictureImage.RightTapped += (_, args) =>
        {
            if (_picturePath.Length == 0 || !File.Exists(_picturePath))
            {
                return;
            }
            args.Handled = true;
            var menu = WindowMenu();
            var copy = new MenuFlyoutItem
            {
                Text = Strings.T("Copy"),
                Icon = Glyphs.Fix(new FontIcon { Glyph = "\uE8C8" }),
                KeyboardAcceleratorTextOverride = "Ctrl+C",
            };
            copy.Click += (_, _) => _ = CopyPictureViewAsync();
            menu.Items.Add(copy);
            var save = new MenuFlyoutItem
            {
                Text = Strings.T("Save as"),
                Icon = Glyphs.Fix(new FontIcon { Glyph = "\uE896" }),
            };
            save.Click += (_, _) => _ = SavePictureViewAsync();
            menu.Items.Add(save);
            menu.ShowAt(middle, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Position = args.GetPosition(middle),
            });
        };
        middle.Children.Add(_pictureImage);
        _pictureLoading = new ProgressRing { IsActive = false, Width = 40, Height = 40 };
        middle.Children.Add(_pictureLoading);
        _pictureNone = new TextBlock
        {
            Text = Strings.T("No profile photo"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Visibility = Visibility.Collapsed,
        };
        middle.Children.Add(_pictureNone);
        middle.Tapped += (_, _) => ClosePictureView();
        _pictureView.Children.Add(middle);

        var copyKey = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.C,
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
        };
        copyKey.Invoked += (sender, args) =>
        {
            if (_pictureView is { Visibility: Visibility.Visible } && _picturePath.Length > 0 && File.Exists(_picturePath))
            {
                args.Handled = true;
                _ = CopyPictureViewAsync();
            }
        };
        _pictureView.KeyboardAccelerators.Add(copyKey);

        Grid.SetRowSpan(_pictureView, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(_pictureView, Math.Max(1, Root.ColumnDefinitions.Count));
        Canvas.SetZIndex(_pictureView, 110);
        Root.Children.Add(_pictureView);
    }

    private async Task CopyPictureViewAsync()
    {
        if (_picturePath.Length > 0 && File.Exists(_picturePath))
        {
            await CopyMediaFileAsync(_picturePath, isPicture: true);
        }
    }

    private async Task SavePictureViewAsync()
    {
        if (_picturePath.Length == 0 || !File.Exists(_picturePath))
        {
            return;
        }
        string extension = Path.GetExtension(_picturePath);
        string cleanName = string.Concat(_pictureName.Text.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch))).Trim();
        string suggested = cleanName.Length > 0 ? cleanName : $"WinZap {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = suggested };
        picker.FileTypeChoices.Add((extension.Length > 1 ? extension.TrimStart('.').ToUpperInvariant() : Strings.T("All")) + " file",
            new List<string> { extension.Length > 1 ? extension : ".jpg" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? target = await picker.PickSaveFileAsync();
        if (target is not null)
        {
            try
            {
                File.Copy(_picturePath, target.Path, overwrite: true);
                Toast(Strings.F($"Saved as {target.Name}"), ToastKind.Success);
            }
            catch (Exception error)
            {
                Toast(Strings.F($"It couldn't be saved: {error.Message}"), ToastKind.Error);
            }
        }
    }

    /// <summary>Shows someone's picture: the small one at once, the full one
    /// when it arrives.</summary>
    private void ShowFullPicture(string id, string name, ImageSource? small)
    {
        if (id.Length == 0)
        {
            return;
        }
        if (_pictureView is null)
        {
            BuildPictureView();
        }
        _pictureFor = id;
        _picturePath = "";
        _pictureCopy.Visibility = Visibility.Collapsed;
        _pictureViewOpen = true;
        Faces.Show(_pictureWho, id, name, small, group: id.EndsWith("@g.us", StringComparison.Ordinal));
        _pictureName.Text = name;
        _pictureImage.Source = small;
        _pictureNone.Visibility = Visibility.Collapsed;
        _pictureLoading.IsActive = small is null;
        _pictureView!.IsHitTestVisible = true;
        _pictureView.Visibility = Visibility.Visible;
        SyncMicaOverlayBackdrop(fadeMs: 150);

        // In as Fluent opens things: a quick fade, the picture growing into place.
        var storyboard = new Storyboard();
        AddAnimation(storyboard, _pictureView, "Opacity", 0, 1, 200);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        foreach (string axis in new[] { "ScaleX", "ScaleY" })
        {
            var grow = new DoubleAnimation { From = 0.9, To = 1, Duration = TimeSpan.FromMilliseconds(250), EasingFunction = ease };
            Storyboard.SetTarget(grow, _pictureImage);
            Storyboard.SetTargetProperty(grow, $"(UIElement.RenderTransform).(ScaleTransform.{axis})");
            storyboard.Children.Add(grow);
        }
        storyboard.Begin();
        Engine.GetFullPicture(id);
    }

    /// <summary>Large pictures (contact info's, the Profile page's) waiting
    /// for the full-size one: the small preview is blurry at that size.</summary>
    private readonly Dictionary<string, List<PersonPicture>> _hiResWaiting = new();

    private void WantHiRes(string id, PersonPicture picture)
    {
        if (id.Length == 0)
        {
            return;
        }
        if (_hiResCache.TryGetValue(id, out ImageSource? known))
        {
            Faces.Fill(picture, known);
            picture.Tag = "hires";
            if (picture.Opacity < 1)
            {
                picture.Opacity = 1;
            }
            return;
        }
        if (!_hiResWaiting.TryGetValue(id, out List<PersonPicture>? waiting))
        {
            _hiResWaiting[id] = waiting = new List<PersonPicture>();
            Engine.GetFullPicture(id);
        }
        if (!waiting.Contains(picture))
        {
            waiting.Add(picture);
        }
    }

    /// <summary>A picture on screen given another (its sharp one after the
    /// preview): the new one fades in over it, and only then takes its
    /// place underneath. Put straight in, the circle showed empty for a
    /// frame or two while the new one was made ready for the screen: a
    /// flash in the picture as the info opened.</summary>
    /// <param name="still">Asked as the new one lands: whether it is still wanted.</param>
    private static void CrossfadePicture(PersonPicture picture, ImageSource next, string path, Func<bool>? still = null)
    {
        // A small one (a member's in a list) goes straight in: the flash
        // there is too small to see, and a list of them decoded twice is not.
        float size = (float)Math.Min(picture.ActualWidth, picture.ActualHeight);
        if (picture.Opacity < 0.99 || picture.XamlRoot is null || size < 80 || !File.Exists(path))
        {
            Faces.Fill(picture, next);
            return;
        }
        Microsoft.UI.Composition.Compositor compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(picture).Compositor;
        LoadedImageSurface surface;
        try
        {
            surface = LoadedImageSurface.StartLoadFromUri(new Uri(path), new Windows.Foundation.Size(448, 448));
        }
        catch (Exception)
        {
            Faces.Fill(picture, next);
            return;
        }
        Microsoft.UI.Composition.CompositionSurfaceBrush brush = compositor.CreateSurfaceBrush(surface);
        brush.Stretch = Microsoft.UI.Composition.CompositionStretch.UniformToFill;
        Microsoft.UI.Composition.CompositionEllipseGeometry circle = compositor.CreateEllipseGeometry();
        circle.Center = new System.Numerics.Vector2(size / 2);
        circle.Radius = new System.Numerics.Vector2(size / 2);
        Microsoft.UI.Composition.SpriteVisual cover = compositor.CreateSpriteVisual();
        cover.Size = new System.Numerics.Vector2(size);
        cover.Offset = new System.Numerics.Vector3((float)(picture.ActualWidth - size) / 2, (float)(picture.ActualHeight - size) / 2, 0);
        cover.Brush = brush;
        cover.Clip = compositor.CreateGeometricClip(circle);
        cover.Opacity = 0;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(picture, cover);
        void Done()
        {
            if (ReferenceEquals(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementChildVisual(picture), cover))
            {
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(picture, null);
            }
            surface.Dispose();
        }
        surface.LoadCompleted += (_, args) =>
        {
            if (args.Status != LoadedImageSourceLoadStatus.Success || still?.Invoke() == false)
            {
                Done();
                if (still?.Invoke() != false)
                {
                    Faces.Fill(picture, next);
                }
                return;
            }
            // Fluent 2: content changing in place fades, on its decelerating curve.
            Microsoft.UI.Composition.ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, 1, compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0, 0), new System.Numerics.Vector2(0, 1)));
            fade.Duration = TimeSpan.FromMilliseconds(Motion.Normal);
            Microsoft.UI.Composition.CompositionScopedBatch batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
            cover.StartAnimation("Opacity", fade);
            batch.End();
            batch.Completed += (_, _) =>
            {
                // Under the cover now, and drawn there before the cover goes.
                if (still?.Invoke() == false)
                {
                    Done();
                    return;
                }
                Faces.Fill(picture, next);
                DispatcherQueueTimer settle = picture.DispatcherQueue.CreateTimer();
                settle.Interval = TimeSpan.FromMilliseconds(Motion.Slow);
                settle.IsRepeating = false;
                settle.Tick += (_, _) => Done();
                settle.Start();
            };
        };
    }

    /// <summary>The "full_picture" event.</summary>
    private async void FullPictureArrived(string id, string path)
    {
        if (_hiResWaiting.Remove(id, out List<PersonPicture>? waiting) && path.Length > 0
            && await Pictures.LoadReadyAsync(path, 448) is ImageSource sharp)
        {
            // Decoded once (at twice the largest size it shows, for high-DPI
            // screens) and kept, so the next time it is there at once.
            KeepHiRes(id, sharp);
            foreach (PersonPicture picture in waiting)
            {
                // The preview, if it comes later, mustn't replace it.
                picture.Tag = "hires";
                if (picture.Opacity < 1)
                {
                    Faces.Fill(picture, sharp);
                    picture.Opacity = 1;
                    FadeIn(picture);
                }
                else
                {
                    CrossfadePicture(picture, sharp, path);
                }
            }
        }
        if (_pictureView is not { Visibility: Visibility.Visible } || id != _pictureFor)
        {
            return;
        }
        _pictureLoading.IsActive = false;
        ImageSource? full = Pictures.Load(path, 1280);
        if (full is not null)
        {
            _picturePath = File.Exists(path) ? path : "";
            _pictureCopy.Visibility = _picturePath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _pictureImage.Source = full;
        }
        else if (_pictureImage.Source is null)
        {
            _pictureNone.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Esc: closes the picture, when it is open.</summary>
    private bool PictureViewBack()
    {
        if (_pictureView is not { Visibility: Visibility.Visible })
        {
            return false;
        }
        ClosePictureView();
        return true;
    }

    private void ClosePictureView()
    {
        if (_pictureView is not { Visibility: Visibility.Visible } view)
        {
            return;
        }
        _pictureFor = null;
        _picturePath = "";
        _pictureCopy.Visibility = Visibility.Collapsed;
        _pictureViewOpen = false;
        _pictureLoading.IsActive = false;
        view.IsHitTestVisible = false;
        SyncMicaOverlayBackdrop(fadeMs: 150);
        var storyboard = new Storyboard();
        AddAnimation(storyboard, view, "Opacity", view.Opacity, 0, 150);
        storyboard.Completed += (_, _) =>
        {
            if (!_pictureViewOpen)
            {
                view.Visibility = Visibility.Collapsed;
            }
        };
        storyboard.Begin();
        ScheduleComposerFocusRestore();
    }

    /// <summary>"Take photo": the camera's picture live, round as it will
    /// show, and a button to take it; it is then sent as our picture, or
    /// handed to <paramref name="then"/> (a photo for a chat: square).</summary>
    private async Task TakePictureAsync(Func<StorageFile, Task>? then = null)
    {
        var capture = new MediaCapture();
        MediaPlayerElement? player = null;
        try
        {
            var setup = new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            };
            // The camera chosen in Settings, Video and audio.
            if (_settings.Camera.Length > 0)
            {
                setup.VideoDeviceId = _settings.Camera;
            }
            await capture.InitializeAsync(setup);
            MediaFrameSource? source = capture.FrameSources.Values
                .Where(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderBy(candidate => candidate.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1)
                .FirstOrDefault();
            if (source is null)
            {
                throw new InvalidOperationException(Strings.T("No camera was found."));
            }
            player = new MediaPlayerElement
            {
                AutoPlay = true,
                Stretch = Stretch.UniformToFill,
                Source = MediaSource.CreateFromMediaFrameSource(source),
                // A mirror, as a camera facing us is shown.
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = -1 },
            };
            var frame = new Border
            {
                Width = 320,
                Height = 320,
                CornerRadius = new CornerRadius(then is null ? 160 : 8),
                Child = player,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var dialog = new ContentDialog
            {
                Title = Strings.T("Take photo"),
                Content = frame,
                PrimaryButtonText = Strings.T("Take photo"),
                CloseButtonText = Strings.T("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Theme.Current,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
            string path = Path.Combine(Path.GetTempPath(), "WinZap camera.jpg");
            StorageFile file = await StorageFile.GetFileFromPathAsync(await CreateEmpty(path));
            await capture.CapturePhotoToStorageFileAsync(ImageEncodingProperties.CreateJpeg(), file);
            await (then ?? SendPictureAsync)(file);
        }
        catch (Exception error)
        {
            Toast(Strings.T("The camera couldn't be used. In Windows Settings, Privacy & security > Camera, allow desktop apps to use it.") +
                " (" + error.Message + ")", ToastKind.Error);
        }
        finally
        {
            if (player?.Source is MediaSource media)
            {
                player.Source = null;
                media.Dispose();
            }
            capture.Dispose();
        }
    }
}
