using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace WinZap;

/// <summary>What was made in the dialog, to be sent.</summary>
/// <param name="Start">Of a video, the second it starts at.</param>
/// <param name="Sound">With the video's sound.</param>
internal sealed record StickerWanted(StickerSource Source, StickerCrop Crop, double Start, double End, bool Sound);

/// <summary>
/// The dialog a sticker is made in, one for a photo, a GIF and a video: the
/// picture from one edge to the other under the shape it is cut in
/// (<see cref="StickerStage"/>), the shapes and the zoom under it, and a
/// video's seconds (<see cref="StickerTrim"/>). Another file takes the
/// place of the one in it without closing it.
/// </summary>
internal sealed class StickerDialog
{
    private const double Wide = 548;
    /// <summary>What a ContentDialog keeps clear round its content.</summary>
    private const double Padding = 24;
    /// <summary>Its row of buttons, with the line over it and its border.</summary>
    private const double Buttons = 83;
    /// <summary>What is left of the window round it, at the least.</summary>
    private const double Round = 32;
    private const double HeadHigh = 60, Foot = 20, Gap = 16;
    /// <summary>The shapes' well, and a video's strip with its times.</summary>
    private const double ShapesHigh = 38, TrimHigh = 70;
    /// <summary>Narrower than this, the zoom goes under the shapes.</summary>
    private const double Narrow = 520;

    private readonly XamlRoot _root;
    private readonly Func<Task<StorageFile?>> _pick;
    private readonly ContentDialog _dialog;
    private readonly Grid _body;
    private readonly Button _other;
    private readonly StickerStage _stage = new();
    private readonly StickerShapes _shapes;
    private readonly StickerTrim _trim = new();
    private readonly Grid _tools;
    private readonly Grid _zoom;
    private readonly Slider _slider;
    /// <summary>The strip's place, which opens and closes as a video comes or goes.</summary>
    private readonly Grid _film;

    private StickerSource? _source;
    private StickerPlayer? _player;
    private StickerAnimation? _webp;
    private bool _shapePicked, _telling, _busy, _over;
    private bool _loud = true;

    /// <param name="pick">Asks for a file; null when none was picked.</param>
    private StickerDialog(XamlRoot root, Func<Task<StorageFile?>> pick)
    {
        _root = root;
        _pick = pick;
        _shapes = new StickerShapes(shape =>
        {
            _shapePicked = true;
            Shape(shape, still: false);
        });
        (_zoom, _slider) = MakeZoom();
        _other = Quiet(FluentIcons.Swap, Strings.T("Another file"));
        _other.Click += (_, _) => _ = AnotherAsync();

        var title = new TextBlock
        {
            Text = Strings.T("New sticker"),
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        Grid head = InfoPieces.TwoEnds(12, title, _other);
        head.Height = HeadHigh;
        head.Padding = new Thickness(24, 0, 16, 0);

        _tools = new Grid { ColumnSpacing = 18, RowSpacing = 8, Children = { _shapes.View, _zoom } };
        _tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _tools.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _tools.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _trim.View.Margin = new Thickness(0, Gap, 0, 0);
        _trim.View.VerticalAlignment = VerticalAlignment.Top;
        _film = new Grid { Visibility = Visibility.Collapsed, Children = { _trim.View } };
        var under = new StackPanel { Padding = new Thickness(24, Gap, 24, Foot), Children = { _tools, _film } };
        // Over the stage: the time over a grip may reach up to it.
        _body = new Grid
        {
            Margin = new Thickness(-Padding),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
            },
            Children = { head, _stage.View, under },
        };
        Grid.SetRow(_stage.View, 1);
        Grid.SetRow(under, 2);

        _stage.Changed += Tell;
        _stage.Clicked += () => _player?.Toggle();
        _trim.PlayClicked += () => _player?.Toggle();
        _trim.SoundClicked += () => Sound(!_loud);
        _trim.Moved += seconds =>
        {
            _player?.Show(seconds);
            if (!_trim.Dragging)
            {
                // By a key: it plays on from the new start.
                _player?.Again();
            }
        };
        _trim.Dropped += () => _player?.Again();

        _dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = Theme.Current,
            Content = _body,
            PrimaryButtonText = Strings.T("Send"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        _dialog.Resources["ContentDialogMaxWidth"] = Wide + 2;
        _dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        AutomationProperties.SetName(_dialog, Strings.T("New sticker"));
        // Enter sends from here, where a button would take it for itself.
        _dialog.Opened += (_, _) => _stage.View.Focus(FocusState.Programmatic);
    }

    /// <summary>Shows it with a file in it.</summary>
    /// <returns>What to send; null when it was cancelled.</returns>
    public static async Task<StickerWanted?> AskAsync(XamlRoot root, StickerSource source, Func<Task<StorageFile?>> pick)
    {
        var dialog = new StickerDialog(root, pick);
        try
        {
            await dialog.TakeAsync(source);
            return await dialog.ShowAsync();
        }
        finally
        {
            dialog.End();
        }
    }

    private async Task<StickerWanted?> ShowAsync()
    {
        void Resized(XamlRoot root, XamlRootChangedEventArgs args) => Fit();
        Fit();
        _root.Changed += Resized;
        try
        {
            ContentDialogResult result = await HeadedDialog.AskAsync(_dialog);
            return result == ContentDialogResult.Primary && _source is StickerSource source
                ? new StickerWanted(source, _stage.Crop, _trim.Start, _trim.End, _loud && source.Sound)
                : null;
        }
        finally
        {
            _root.Changed -= Resized;
        }
    }

    /// <summary>What plays or is still read for it stops.</summary>
    private void End()
    {
        _over = true;
        _stage.End();
        Quieten();
        _trim.Clear();
    }

    private void Quieten()
    {
        _player?.Dispose();
        _player = null;
        _webp?.Release();
        _webp = null;
    }

    // --- its file ---------------------------------------------------------------------

    private async Task AnotherAsync()
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        try
        {
            if (await _pick() is not StorageFile file || _over)
            {
                return;
            }
            _dialog.IsPrimaryButtonEnabled = false;
            await TakeAsync(await StickerSource.OpenAsync(file));
        }
        catch (StickerSourceException error)
        {
            _stage.Say(error.Message);
        }
        catch (Exception error)
        {
            _stage.Say(Strings.F($"That file can't be made into a sticker: {error.Message}"));
        }
        finally
        {
            _busy = false;
            _dialog.IsPrimaryButtonEnabled = true;
        }
    }

    /// <summary>A file in place of the one in it: everything that can fail is
    /// done before that one goes.</summary>
    private async Task TakeAsync(StickerSource source)
    {
        // Twice its pixels at rest: enough for most of the zoom, and still
        // smooth where it isn't zoomed.
        double pixels = StickerStage.Side * _root.RasterizationScale * 2;
        FrameworkElement view;
        StickerAnimation? webp = null;
        switch (source.Kind)
        {
            case StickerSourceKind.Video:
                view = null!;
                break;
            case StickerSourceKind.Gif:
                view = Picture(new BitmapImage(new Uri(source.File.Path)));
                break;
            case StickerSourceKind.Webp:
                Image playing = Picture(null);
                double longest = pixels * Math.Max(source.Width, source.Height) / Math.Min(source.Width, source.Height);
                webp = new StickerAnimation(source.File.Path, (int)Math.Min(1024, longest), frame => playing.Source = frame);
                view = playing;
                break;
            default:
                view = Picture(await source.PhotoAsync(pixels));
                break;
        }
        if (_over)
        {
            webp?.Release();
            return;
        }
        bool film = source.Kind == StickerSourceKind.Video;
        Quieten();
        if (film)
        {
            _trim.Put(source.File, source.Seconds, source.Sound);
            _player = new StickerPlayer(source, _trim, _loud);
            view = _player.View;
        }
        else
        {
            _trim.Clear();
        }
        _webp = webp;
        if (webp is not null)
        {
            webp.Ended += webp.Restart;
            webp.Play();
        }
        _source = source;
        _shapes.Of(source.Width, source.Height);
        if (!_shapePicked)
        {
            // One with a shape of its own keeps it.
            Shape(source.SeeThrough || source.Kind == StickerSourceKind.Webp ? StickerShape.Whole : StickerShape.Soft, still: true);
        }
        // A video is drawn as large as it is laid out, not as its own pixels are.
        _stage.Put(view, source.Width, source.Height, over: film ? 2 : 1);
        _stage.Ground(source.Colours);
        _trim.Playing(true);
        Sound(_loud);
        ShowFilm(film);
    }

    private static Image Picture(ImageSource? source) => new() { Source = source, Stretch = Stretch.Fill };

    // --- its controls ------------------------------------------------------------------

    private void Shape(StickerShape shape, bool still)
    {
        _shapes.Pick(shape);
        _stage.Pick(shape, still);
        // Nothing to zoom with all of it in the sticker.
        bool zooms = shape != StickerShape.Whole;
        _zoom.IsHitTestVisible = zooms;
        foreach (UIElement part in _zoom.Children)
        {
            part.IsTabStop = zooms;
        }
        if (_zoom.Opacity != (zooms ? 1 : 0.38))
        {
            Motion.Fade(_zoom, zooms ? 1 : 0.38, Motion.Fast, Motion.EasyEase);
        }
    }

    private void Sound(bool on)
    {
        _loud = on;
        bool has = _source is { Sound: true };
        _trim.Loud(on && has);
        _stage.Loud(on && has);
        _player?.Loud(on);
    }

    /// <summary>The slider goes where the zoom is, changed by the wheel.</summary>
    private void Tell()
    {
        _telling = true;
        _slider.Value = _stage.Zoom * 100;
        _telling = false;
    }

    private (Grid View, Slider Slider) MakeZoom()
    {
        var slider = new Slider
        {
            Minimum = 100,
            Maximum = StickerCrop.MaxZoom * 100,
            Value = 100,
            SmallChange = StickerCrop.ZoomStep * 100,
            LargeChange = 50,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            // Taller than the row it is in.
            Margin = new Thickness(0, -6, 0, -6),
        };
        AutomationProperties.SetName(slider, Strings.T("Zoom"));
        slider.ValueChanged += (_, args) =>
        {
            if (!_telling)
            {
                _stage.ZoomTo(args.NewValue / 100);
            }
        };
        Button Step(string icon, string name, double by)
        {
            Button button = PanelTab.Quiet(FluentIcons.MakeSmall(icon), 32, 4);
            button.Width = 28;
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => _stage.ZoomTo(_stage.Zoom + by);
            return button;
        }
        Button less = Step(FluentIcons.Minus, Strings.T("Zoom out"), -StickerCrop.ZoomStep);
        Button more = Step(FluentIcons.Plus, Strings.T("Zoom in"), StickerCrop.ZoomStep);
        var row = new Grid { ColumnSpacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { less, slider, more } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(more, 2);
        return (row, slider);
    }

    private static Button Quiet(string icon, string words)
    {
        Button button = PanelTab.Quiet(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children =
            {
                FluentIcons.MakeSmall(icon),
                new TextBlock { Text = words, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
            },
        }, 32, 4);
        button.Padding = new Thickness(10, 0, 10, 0);
        AutomationProperties.SetName(button, words);
        return button;
    }

    // --- its size ----------------------------------------------------------------------

    private bool Film => _source is { Kind: StickerSourceKind.Video };

    /// <summary>As wide as the window lets it be; and, in a low one, the
    /// picture gives way before anything under it is cut off.</summary>
    private void Fit()
    {
        double wide = Math.Max(280, Math.Min(Wide, _root.Size.Width - Round));
        _body.Width = wide;
        bool narrow = wide < Narrow;
        Grid.SetRow(_zoom, narrow ? 1 : 0);
        Grid.SetColumn(_zoom, narrow ? 0 : 1);
        Grid.SetColumnSpan(_zoom, narrow ? 2 : 1);
        Grid.SetColumnSpan(_shapes.View, narrow ? 2 : 1);
        double under = Gap + ShapesHigh + (narrow ? 40 : 0) + (Film ? Gap + TrimHigh : 0) + Foot;
        _stage.Fit(_root.Size.Height - Round - HeadHigh - StickerStage.Beside - under - Buttons);
    }

    private void ShowFilm(bool shown)
    {
        if (shown == (_film.Visibility == Visibility.Visible && _film.IsHitTestVisible))
        {
            return;
        }
        _film.IsHitTestVisible = shown;
        Motion.Cancel(_film);
        if (!_body.IsLoaded || !Motion.Enabled)
        {
            _film.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            Fit();
            return;
        }
        // The dialog grows or shrinks with it, a frame at a time, and stays
        // in the window's middle.
        double from = shown ? 0 : _film.ActualHeight, to = shown ? Gap + TrimHigh : 0;
        _film.Visibility = Visibility.Visible;
        _film.Opacity = shown ? 1 : 0;
        _film.Height = to;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(_film, "Height", from, to, Motion.Slow, Motion.DecelerateMax, layout: true));
        storyboard.Children.Add(shown
            ? Motion.Tween(_film, "Opacity", 0, 1, Motion.Normal, Motion.EasyEase, after: Motion.Faster)
            : Motion.Tween(_film, "Opacity", 1, 0, Motion.Faster, Motion.EasyEase));
        storyboard.Completed += (_, _) =>
        {
            if (_film.IsHitTestVisible == shown)
            {
                // As high as its words need from here on.
                _film.Height = double.NaN;
                _film.Opacity = 1;
                _film.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        Fit();
        Motion.Play(_film, storyboard);
    }
}
