using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Devices.Enumeration;
using Windows.Storage;
using Windows.Storage.Streams;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// A photo being taken: the camera's picture live, which camera it is, at
/// once or after three seconds, and then the photo, to be taken again or
/// gone on with. For a profile picture, what will be seen of it is in a
/// circle, before and after.
/// </summary>
internal sealed class PhotoMaker
{
    public const double Wide = 558;
    private const double StageHigh = 292, BarHigh = 88;
    private const int Seconds = 3;

    private readonly Settings _settings;
    private readonly Func<Task<StorageFile>> _file;
    private readonly Action _use;
    private readonly Grid _stage, _live = new(), _shootBar, _takenBar;
    private readonly Image _taken = new() { Stretch = Stretch.Uniform };
    private readonly Path? _mask;
    private readonly Border _flash, _count;
    private readonly TextBlock _number, _why;
    private readonly ProgressRing _ring;
    private readonly StackPanel _trouble;
    private readonly Button _shutter, _go;
    private readonly Chip _later;
    private readonly ValuePick _camera;
    private readonly DispatcherTimer _ticks = new() { Interval = TimeSpan.FromSeconds(1) };
    private IReadOnlyList<(string Key, string Name)> _cameras = new[] { ("", Strings.T("Windows' choice")) };
    private CameraView? _view;
    /// <summary>Which opening of the camera it is: one that is over is let go of.</summary>
    private int _turn;
    private int _left;
    private bool _taking, _closed;

    public StackPanel View { get; }

    public Control First => _shutter;

    /// <summary>The photo, once it is taken.</summary>
    public StorageFile? Photo { get; private set; }

    /// <summary>Whether the camera is on, or about to be.</summary>
    public bool Live => Photo is null && !_closed;

    /// <param name="round">For a profile picture.</param>
    /// <param name="file">Where a photo goes: an empty file.</param>
    /// <param name="use">It is to be gone on with.</param>
    public PhotoMaker(Settings settings, bool round, Func<Task<StorageFile>> file, Action use)
    {
        _settings = settings;
        _file = file;
        _use = use;
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        _flash = new Border { Background = white, Opacity = 0, IsHitTestVisible = false };
        _number = InfoPieces.Words("", 104, strong: true);
        _number.Foreground = white;
        _number.HorizontalAlignment = HorizontalAlignment.Center;
        _count = new Border { Background = Shade(0x59), Child = _number, Visibility = Visibility.Collapsed };
        _ring = new ProgressRing { Width = 32, Height = 32, IsActive = false, Foreground = white };
        _why = InfoPieces.Words("", 14);
        _why.Foreground = white;
        _why.TextWrapping = TextWrapping.Wrap;
        _why.TextAlignment = TextAlignment.Center;
        _why.LineHeight = 20;
        var again = new Button { Content = Strings.T("Try again"), HorizontalAlignment = HorizontalAlignment.Center, RequestedTheme = ElementTheme.Dark };
        again.Click += (_, _) => Open();
        _trouble = new StackPanel { Spacing = 14, MaxWidth = 380, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Children = { _why, again } };
        _stage = new Grid
        {
            Height = StageHigh,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x17, 0x15, 0x14)),
            Children = { _live, _taken },
        };
        if (round)
        {
            _mask = new Path { Fill = Shade(0xA6), IsHitTestVisible = false };
            _stage.Children.Add(_mask);
        }
        _stage.Children.Add(_count);
        _stage.Children.Add(_ring);
        _stage.Children.Add(_trouble);
        _stage.Children.Add(_flash);
        _stage.SizeChanged += (_, args) => Cut(args.NewSize.Width, args.NewSize.Height);

        _camera = new ValuePick(Strings.T("Camera"), () => _cameras, () => _cameras.Any(camera => camera.Key == _settings.Camera) ? _settings.Camera : "", id =>
        {
            // The one calls use too, as in Settings.
            _settings.Camera = id;
            _settings.Save();
            LetGo();
            Open();
        }) { Widest = 130 };
        _camera.View.HorizontalAlignment = HorizontalAlignment.Left;
        _camera.View.Visibility = Visibility.Collapsed;

        var dot = new Ellipse
        {
            Width = 44,
            Height = 44,
            Fill = Theme.Brush("AccentFillColorDefaultBrush"),
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        _shutter = InfoPieces.Quiet(new Grid
        {
            Width = 58,
            Height = 58,
            Children =
            {
                new Ellipse { Stroke = Theme.Brush("TextFillColorPrimaryBrush"), StrokeThickness = 3 },
                dot,
            },
        }, 58, Strings.T("Take photo (Space)"), Shoot);
        _shutter.Width = 58;
        _shutter.CornerRadius = new CornerRadius(29);
        _shutter.HorizontalAlignment = HorizontalAlignment.Center;
        _shutter.PointerEntered += (_, _) => Motion.Scale(dot, 1.06, still: false);
        _shutter.PointerExited += (_, _) => Motion.Scale(dot, 1, still: false);
        _shutter.IsEnabledChanged += (_, _) => _shutter.Opacity = _shutter.IsEnabled ? 1 : 0.45;

        _later = new Chip(Strings.T("After 3 seconds"), () => _later!.Set(!_later.On), FluentIcons.Make(FluentIcons.Timer3, 17));
        _later.View.HorizontalAlignment = HorizontalAlignment.Right;
        _shootBar = Bar(_camera.View, _shutter, _later.View);

        Button back = InfoPieces.Tool(FluentIcons.Again, Strings.T("Take again"), Strings.T("Take again"), Again);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        _go = new Button
        {
            Content = round ? Strings.T("Use this photo") : Strings.T("Continue"),
            Height = 34,
            MinWidth = 88,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Cursors.Hand(_go);
        _go.Click += (_, _) => _use();
        _takenBar = Bar(back, null, _go);
        _takenBar.Visibility = Visibility.Collapsed;

        View = new StackPanel { Children = { _stage, new Grid { Height = BarHigh, Children = { _shootBar, _takenBar } } } };
        _ticks.Tick += (_, _) => Tick();
    }

    private static SolidColorBrush Shade(byte alpha) => new(Windows.UI.Color.FromArgb(alpha, 0, 0, 0));

    private static Grid Bar(FrameworkElement left, FrameworkElement? middle, FrameworkElement right)
    {
        var bar = new Grid { ColumnSpacing = 12, Children = { left } };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (middle is not null)
        {
            Grid.SetColumn(middle, 1);
            bar.Children.Add(middle);
        }
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);
        left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Center;
        return bar;
    }

    /// <summary>All but a circle as high as the picture is dark: a profile
    /// picture is the middle of a photo, as high as it is.</summary>
    private void Cut(double width, double height)
    {
        if (_mask is null || width <= 0 || height <= 0)
        {
            return;
        }
        double radius = Math.Min(width, height) / 2;
        _mask.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children =
            {
                new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, width, height) },
                new EllipseGeometry { Center = new Windows.Foundation.Point(width / 2, height / 2), RadiusX = radius, RadiusY = radius },
            },
        };
    }

    // --- the camera ------------------------------------------------------------------

    /// <summary>The window is open: the camera comes on, and there is a choice
    /// when there are several.</summary>
    public async void Start()
    {
        Open();
        try
        {
            DeviceInformationCollection found = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            _cameras = found.Where(camera => camera.IsEnabled).Select(camera => (camera.Id, camera.Name)).Prepend(("", Strings.T("Windows' choice"))).ToList();
            _camera.Show();
            _camera.View.Visibility = _cameras.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception)
        {
            // The one it is, then.
        }
    }

    private async void Open()
    {
        int mine = ++_turn;
        Trouble("");
        _ring.IsActive = true;
        _shutter.IsEnabled = false;
        try
        {
            CameraView? view = await CameraView.OpenAsync(_settings.Camera, CameraUse.Photo, () => mine == _turn, () =>
            {
                LetGo();
                Trouble(Strings.T("The camera stopped. It may have been unplugged, or another app took it."));
            });
            if (view is null)
            {
                return;
            }
            _view = view;
            view.Picture.Stretch = Stretch.Uniform;
            _live.Children.Add(view.Picture);
            Motion.FadeIn(view.Picture);
            _ring.IsActive = false;
            _shutter.IsEnabled = true;
            _shutter.Focus(FocusState.Programmatic);
        }
        catch (Exception error)
        {
            string why = await CallCamera.WhyAsync(error);
            if (mine == _turn)
            {
                LetGo();
                Trouble(why);
            }
        }
    }

    private void Trouble(string why)
    {
        _why.Text = why;
        _trouble.Visibility = why.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The camera goes off (its light with it).</summary>
    private void LetGo()
    {
        _turn++;
        StopCount();
        _live.Children.Clear();
        _view?.Dispose();
        _view = null;
        _ring.IsActive = false;
        _shutter.IsEnabled = false;
    }

    /// <summary>WinZap went to the tray or was minimized, or is back: the
    /// camera is on only while its picture is seen.</summary>
    public void Seen(bool seen)
    {
        if (!Live || _taking)
        {
            return;
        }
        if (!seen)
        {
            LetGo();
        }
        else if (_view is null && !_ring.IsActive && _trouble.Visibility == Visibility.Collapsed)
        {
            Open();
        }
    }

    /// <summary>The window is gone.</summary>
    public void Close()
    {
        _closed = true;
        LetGo();
    }

    // --- the photo -------------------------------------------------------------------

    private void Shoot()
    {
        if (_ticks.IsEnabled)
        {
            // Pressed again while it counts: not yet, then.
            StopCount();
        }
        else if (_later.On)
        {
            _left = Seconds;
            _count.Visibility = Visibility.Visible;
            Say();
            _ticks.Start();
        }
        else
        {
            _ = TakeAsync();
        }
    }

    private void Say()
    {
        _number.Text = _left.ToString(System.Globalization.CultureInfo.CurrentCulture);
        Motion.FadeIn(_number, 0.3);
    }

    private void Tick()
    {
        if (--_left > 0)
        {
            Say();
            return;
        }
        StopCount();
        _ = TakeAsync();
    }

    private void StopCount()
    {
        _ticks.Stop();
        _count.Visibility = Visibility.Collapsed;
    }

    private async Task TakeAsync()
    {
        if (_taking || _view is not { } view)
        {
            return;
        }
        _taking = true;
        _shutter.IsEnabled = false;
        try
        {
            StorageFile file = await _file();
            await view.TakeAsync(file);
            var photo = new BitmapImage();
            using (IRandomAccessStream stream = await file.OpenReadAsync())
            {
                await photo.SetSourceAsync(stream);
            }
            if (_closed)
            {
                return;
            }
            Photo = file;
            _taken.Source = photo;
            LetGo();
            if (Motion.Enabled)
            {
                _flash.Opacity = 0.95;
                Motion.Fade(_flash, 0, Motion.Slower, Motion.DecelerateMid);
            }
            _shootBar.Visibility = Visibility.Collapsed;
            _takenBar.Visibility = Visibility.Visible;
            Motion.FadeIn(_takenBar);
            _go.Focus(FocusState.Programmatic);
        }
        catch (Exception error)
        {
            CrashLog.Write("taking a photo", error);
            if (!_closed)
            {
                LetGo();
                Trouble(Strings.T("The photo couldn't be taken."));
            }
        }
        finally
        {
            _taking = false;
        }
    }

    private void Again()
    {
        Photo = null;
        _taken.Source = null;
        _takenBar.Visibility = Visibility.Collapsed;
        _shootBar.Visibility = Visibility.Visible;
        Open();
    }
}
