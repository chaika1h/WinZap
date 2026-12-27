using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>One thing on a gallery's page (MediaGallery): a heading, a photo,
/// or a card. Made when it comes near the screen, and let go of when it is
/// far from it.</summary>
internal abstract class GalleryPiece
{
    protected static readonly SolidColorBrush White = new(Microsoft.UI.Colors.White);

    public Grid View { get; } = new();

    /// <summary>What moves it on its way to its place; at rest, nothing.</summary>
    public CompositeTransform Move { get; } = new();

    public double X { get; private set; }
    public double Y { get; private set; }
    public double Width { get; private set; }
    public double Height { get; private set; }

    protected GalleryPiece() => View.RenderTransform = Move;

    public void Place(double x, double y, double width, double height)
    {
        if (x != X)
        {
            Canvas.SetLeft(View, X = x);
        }
        if (y != Y)
        {
            Canvas.SetTop(View, Y = y);
        }
        if (width != Width || height != Height)
        {
            View.Width = Width = width;
            View.Height = Height = height;
            Sized();
        }
    }

    /// <summary>It has a size, or another one.</summary>
    protected virtual void Sized()
    {
    }

    /// <summary>While picking, whether it is picked; <paramref name="still"/>,
    /// at once.</summary>
    public abstract void Show(bool selecting, bool picked, bool still);

    /// <summary>It is let go of.</summary>
    public void LetGo()
    {
        _gone = true;
        Gone();
    }

    private bool _gone;

    protected virtual void Gone()
    {
    }

    /// <summary>What <paramref name="image"/> shows stays with its item, for
    /// the next tile it has. A picture can take longer to decode than its
    /// tile is there.</summary>
    protected void KeepPicture(Image image, MediaGallery gallery, GalleryItem item) =>
        image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
        {
            if (image.Source is { } source)
            {
                item.Picture = source;
                if (_gone)
                {
                    gallery.Keep(item);
                }
            }
        });

    /// <summary>See-through or not, over a moment or at once.</summary>
    internal static void Fade(FrameworkElement element, double to, bool still)
    {
        if (still)
        {
            Motion.Cancel(element);
            element.Opacity = to;
        }
        else if (element.Opacity != to)
        {
            Motion.Fade(element, to, Motion.Fast, Motion.EasyEase);
        }
        else
        {
            // There, or just about to leave it.
            Motion.Cancel(element);
            element.Opacity = to;
        }
    }

    protected static TextBlock Line(string text, double size, bool dim = false, bool strong = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        Foreground = Theme.Brush(dim ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush"),
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The triangle on a video.</summary>
    internal static Path Play(double size) => new()
    {
        Data = ShapeOf("M1.5,0.8 Q1.5,0.1 2.2,0.4 L8.8,4.4 Q9.5,5 8.8,5.6 L2.2,9.6 Q1.5,9.9 1.5,9.2 Z"),
        Fill = White,
        Stretch = Stretch.Uniform,
        Width = size,
        Height = size,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    protected static Windows.UI.Color Shade(byte alpha) => Windows.UI.Color.FromArgb(alpha, 0, 0, 0);
}

/// <summary>"Last week  18–23 December", and a button that picks all of what
/// is under it, seen while it is pointed at or something is being picked.</summary>
internal sealed class GalleryHeading : GalleryPiece
{
    public const double High = 32;
    private readonly GallerySection _section;
    private readonly TextBlock _dates;
    private readonly TextBlock _word;
    private readonly Button _all;
    private bool _over, _selecting;

    public GalleryHeading(MediaGallery gallery, GallerySection section)
    {
        _section = section;
        TextBlock title = Line(section.Title, 15, strong: true);
        _dates = Line(section.Dates, 13, dim: true);
        _dates.Margin = new Thickness(8, 1, 0, 0);
        _word = Line("", 12.5, dim: true);
        _word.Margin = new Thickness(8, 0, 8, 1);
        _all = PanelTab.Quiet(_word, 24, 5);
        _all.Margin = new Thickness(4, 1, 0, 0);
        _all.Opacity = 0;
        _all.Click += (_, _) => gallery.Toggle(section);
        View.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // The title is what gives way when there isn't room for all three.
        var row = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (GridLength wide in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = wide });
        }
        Grid.SetColumn(_dates, 1);
        Grid.SetColumn(_all, 2);
        row.Children.Add(title);
        row.Children.Add(_dates);
        row.Children.Add(_all);
        View.Children.Add(row);
        View.PointerEntered += (_, _) => Point(true);
        View.PointerExited += (_, _) => Point(false);
        View.PointerCanceled += (_, _) => Point(false);
    }

    /// <summary>Over a single photo there isn't room for the dates too.</summary>
    protected override void Sized()
    {
        _dates.Visibility = _section.Dates.Length == 0 || (Width < 190 && _section.Dates.Length > 12) ? Visibility.Collapsed : Visibility.Visible;
        ShowAll(still: true);
    }

    private void Point(bool over)
    {
        _over = over;
        ShowAll(still: false);
    }

    /// <summary>The button, or not: then it isn't there to be clicked, nor,
    /// where there is little room, to take any from the title.</summary>
    private void ShowAll(bool still)
    {
        bool shown = _over || _selecting;
        _all.IsHitTestVisible = shown;
        _all.Visibility = shown || Width >= 280 ? Visibility.Visible : Visibility.Collapsed;
        Fade(_all, shown ? 1 : 0, still);
    }

    public override void Show(bool selecting, bool picked, bool still)
    {
        _selecting = selecting;
        _word.Text = picked ? Strings.T("Deselect all") : Strings.T("Select all");
        ShowAll(still);
    }
}

/// <summary>The box that picks a photo or a card.</summary>
internal sealed class GalleryCheck
{
    private readonly Border _box;
    private readonly FontIcon _tick;
    private readonly Brush? _line, _ground;
    private bool _picked;

    /// <summary>The box and a little round it, all of it clicked.</summary>
    public Grid View { get; }

    /// <param name="over">On a picture: white, with a shade in it.</param>
    public GalleryCheck(bool over, Action click)
    {
        _line = over ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)) : Theme.Brush("ControlStrongStrokeColorDefaultBrush");
        _ground = new SolidColorBrush(over ? Windows.UI.Color.FromArgb(0x4D, 0, 0, 0) : Microsoft.UI.Colors.Transparent);
        _tick = new FontIcon
        {
            Glyph = PickRing.Tick,
            FontSize = 16,
            Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush"),
            Visibility = Visibility.Collapsed,
        };
        _box = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1.5),
            BorderBrush = _line,
            Background = _ground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _tick,
        };
        View = new Grid
        {
            Width = 38,
            Height = 38,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Opacity = 0,
            IsHitTestVisible = false,
            Children = { _box },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(View, Strings.T("Select"));
        Cursors.Hand(View);
        View.Tapped += (_, args) =>
        {
            args.Handled = true;
            click();
        };
    }

    public void Show(bool shown, bool picked, bool still)
    {
        // Not there to be clicked while it isn't seen.
        View.IsHitTestVisible = shown;
        GalleryPiece.Fade(View, shown ? 1 : 0, still);
        if (picked == _picked)
        {
            if (still)
            {
                Motion.Drawn(_tick);
            }
            return;
        }
        _picked = picked;
        _box.Background = picked ? ChatAccent.Fill : _ground;
        _box.BorderThickness = new Thickness(picked ? 0 : 1.5);
        _tick.Visibility = picked ? Visibility.Visible : Visibility.Collapsed;
        if (picked && !still)
        {
            Motion.Draw(_tick, 22);
        }
        else
        {
            Motion.Drawn(_tick);
        }
    }
}

/// <summary>
/// A photo or video: in its own shape, the sender's small round picture on
/// it. Pointed at, the picture comes a little nearer inside its frame, and
/// over a shade at its foot it says whose it is, from where and when. Picked,
/// it steps back, the chat's colour showing round it.
/// </summary>
internal sealed class GalleryPhoto : GalleryPiece
{
    /// <summary>How far a picked one steps back from its edges.</summary>
    private const double Back = 11;
    private static readonly SolidColorBrush Ring = new(Windows.UI.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
    private static readonly LinearGradientBrush FootShade = new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(0, 1),
        GradientStops = { new GradientStop { Color = Shade(0), Offset = 0 }, new GradientStop { Color = Shade(0xB8), Offset = 1 } },
    };

    private readonly MediaGallery _gallery;
    private readonly GalleryItem _item;
    private readonly Image _image;
    private readonly Border _face;
    private readonly Grid _inside = new();
    private Border? _ground, _ring;
    private Grid? _words;
    private GalleryCheck? _check;
    private bool _over, _menu, _selecting, _picked;
    private int _pixels;

    public GalleryPhoto(MediaGallery gallery, GalleryItem item)
    {
        _gallery = gallery;
        _item = item;
        _image = new Image
        {
            Stretch = Stretch.UniformToFill,
            // What doesn't fit is cut off all round alike.
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new ScaleTransform(),
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
        };
        _inside.Children.Add(_image);
        if (gallery.Everywhere && !item.Message.FromMe)
        {
            _inside.Children.Add(Sender());
        }
        if (item.Message.IsVideo)
        {
            _inside.Children.Add(Length());
        }
        _face = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = MediaGallery.Under,
            RenderTransform = new ScaleTransform(),
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            Child = _inside,
        };
        View.Children.Add(_face);
        View.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(View, $"{item.Who}, {When()}");
        Cursors.Clickable(View);
        View.PointerEntered += (_, _) => Point(true);
        View.PointerExited += (_, _) => Point(false);
        View.PointerCanceled += (_, _) => Point(false);
        View.Tapped += (_, _) => gallery.Clicked(item);
        View.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            if (GalleryMenu.Open(gallery, item, View, args) is { } menu)
            {
                // It stays as pointed at while its menu is open.
                _menu = true;
                menu.Closed += (_, _) =>
                {
                    _menu = false;
                    Light();
                };
            }
        };
        KeepPicture(_image, gallery, item);
    }

    /// <summary>"14:08" today and yesterday, in the window; "23 Dec 21:47".</summary>
    private string When() => _gallery.Everywhere && Format.JustNow(_item.Message.Ts)
        ? Format.Clock(_item.Message.Ts)
        : $"{Format.ShortDay(_item.Message.Ts)} {Format.Clock(_item.Message.Ts)}";

    private Grid Sender()
    {
        FrameworkElement face = _gallery.Host.Face(_item, 22);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        face.VerticalAlignment = VerticalAlignment.Center;
        return new Grid
        {
            Width = 25,
            Height = 25,
            Margin = new Thickness(6.5, 0, 0, 10.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Children = { new Ellipse { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)) }, face },
        };
    }

    private Border Length()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Play(9) } };
        if (_item.Message.Duration > 0)
        {
            TextBlock length = Line(Format.Duration(_item.Message.Duration), 12, strong: true);
            length.Foreground = White;
            length.Margin = new Thickness(0, 0, 0, 1);
            row.Children.Add(length);
        }
        return new Border
        {
            Height = 20,
            Margin = new Thickness(0, 7, 7, 0),
            Padding = new Thickness(6, 0, 7, 0),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Shade(0xA6)),
            IsHitTestVisible = false,
            Child = row,
        };
    }

    protected override void Sized()
    {
        // As many pixels as it is drawn over, by steps, so that a row a
        // little higher or lower doesn't decode it anew.
        double scale = View.XamlRoot?.RasterizationScale ?? _gallery.View.XamlRoot?.RasterizationScale ?? 1;
        int pixels = Math.Clamp((int)Math.Ceiling(Width * scale / 160) * 160, 160, 960);
        if (pixels > _pixels)
        {
            if (_pixels == 0 && _item.Picture is null)
            {
                Pictured.FadeIn(_image);
            }
            _pixels = _item.Wanted = pixels;
            _gallery.Host.Draw(_image, _item, pixels);
        }
        if (_picked)
        {
            Motion.Scale(_face, Across, Down, still: true, 0);
        }
    }

    private double Across => _picked ? (Width - 2 * Back) / Width : 1;
    private double Down => _picked ? (Height - 2 * Back) / Height : 1;

    private void Point(bool over)
    {
        _over = over;
        Light();
    }

    /// <summary>As it is pointed at, or not. What is only seen then is made
    /// the first time.</summary>
    private void Light()
    {
        bool lit = _over || _menu;
        if (lit && _words is null)
        {
            AddWords();
        }
        if (_words is not null && _ring is not null)
        {
            Fade(_words, lit ? 1 : 0, still: false);
            Fade(_ring, lit && !_picked ? 1 : 0, still: false);
            double near = lit && Motion.Enabled ? 1.04 : 1;
            Motion.Scale(_image, near, near, still: false, Motion.Slow);
        }
        Tick(still: false);
    }

    private void AddWords()
    {
        TextBlock who = Line(_item.Who, 13, strong: true);
        TextBlock where = Line(_item.Room.Length > 0 ? $"{_item.Room} · {When()}" : When(), 11.5);
        who.Foreground = White;
        where.Foreground = Ring;
        _words = new Grid
        {
            Opacity = 0,
            IsHitTestVisible = false,
            Children =
            {
                new Border { Height = 84, VerticalAlignment = VerticalAlignment.Bottom, Background = FootShade },
                new StackPanel
                {
                    Margin = new Thickness(_gallery.Everywhere && !_item.Message.FromMe ? 37 : 9, 0, 8, 7),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Children = { who, where },
                },
            },
        };
        // Over the picture, under the sender's face and a video's length.
        _inside.Children.Insert(1, _words);
        _ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = Ring, Opacity = 0, IsHitTestVisible = false };
        View.Children.Insert(View.Children.IndexOf(_face) + 1, _ring);
    }

    private void Tick(bool still)
    {
        bool shown = _selecting || _over || _menu;
        if (_check is null)
        {
            if (!shown)
            {
                return;
            }
            _check = new GalleryCheck(over: true, () => _gallery.Toggle(_item));
            View.Children.Add(_check.View);
        }
        _check.Show(shown, _picked, still);
    }

    public override void Show(bool selecting, bool picked, bool still)
    {
        _selecting = selecting;
        if (picked != _picked)
        {
            _picked = picked;
            Step(still);
            if (_ring is not null)
            {
                Fade(_ring, _over && !picked ? 1 : 0, still);
            }
        }
        Tick(still);
    }

    /// <summary>Back over the chat's colour, or up to its edges again, the
    /// colour then gone from behind it.</summary>
    private void Step(bool still)
    {
        if (_picked && _ground is null)
        {
            _ground = new Border { CornerRadius = new CornerRadius(8), Background = ChatAccent.Fill, IsHitTestVisible = false };
            View.Children.Insert(0, _ground);
        }
        _face.CornerRadius = new CornerRadius(_picked ? 6 : 8);
        if (Width > 0)
        {
            Motion.Scale(_face, Across, Down, still, Motion.Normal, () =>
            {
                if (!_picked && _ground is not null)
                {
                    View.Children.Remove(_ground);
                    _ground = null;
                }
            });
        }
    }

    protected override void Gone()
    {
        _gallery.Host.Undraw(_image, _item);
        Motion.Cancel(_image);
        Motion.Cancel(_face);
    }
}

/// <summary>A picture that comes after its tile fades in, once; one there at
/// once just shows, and never again after (as the window comes back from the
/// viewer, say).</summary>
internal static class Pictured
{
    public static void FadeIn(Image image)
    {
        image.Opacity = 0;
        bool shown = false;
        long made = Environment.TickCount64;
        void Show()
        {
            if (shown)
            {
                return;
            }
            shown = true;
            if (Environment.TickCount64 - made < 100 || !Motion.Enabled)
            {
                image.Opacity = 1;
                return;
            }
            Motion.Fade(image, 1, Motion.Normal, Motion.DecelerateMin);
        }
        image.ImageOpened += (_, _) => Show();
        // A picture decoded already opens nothing: shown as it is set.
        image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
        {
            if (image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } or Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap)
            {
                Show();
            }
        });
    }
}

/// <summary>A document or a link on a card, and what the two have alike: the
/// card's ground, lit under the pointer and in the chat's colour once it is
/// picked, and who sent it and when at its foot.</summary>
internal abstract class GalleryCard : GalleryPiece
{
    protected readonly MediaGallery Gallery;
    protected readonly GalleryItem Item;
    private readonly Border _wash;
    protected readonly GalleryCheck Check;
    protected bool Over { get; private set; }
    protected bool Selecting { get; private set; }
    private bool _menu;

    protected GalleryCard(MediaGallery gallery, GalleryItem item, bool checkOnPicture)
    {
        Gallery = gallery;
        Item = item;
        Check = new GalleryCheck(checkOnPicture, () => gallery.Toggle(item));
        _wash = new Border { CornerRadius = new CornerRadius(8), Background = ChatAccent.Fill, Opacity = 0, IsHitTestVisible = false };
        var light = new Border { CornerRadius = new CornerRadius(8), Background = Theme.Brush("SubtleFillColorSecondaryBrush"), Opacity = 0, IsHitTestVisible = false };
        HoverOverlay.SetEnabled(light, true);
        View.CornerRadius = new CornerRadius(8);
        View.Background = PanelSearch.Ground;
        View.Children.Add(_wash);
        View.Children.Add(light);
        Cursors.Clickable(View);
        View.PointerEntered += (_, _) => Point(true);
        View.PointerExited += (_, _) => Point(false);
        View.PointerCanceled += (_, _) => Point(false);
        View.Tapped += (_, _) => gallery.Clicked(item);
        View.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            if (GalleryMenu.Open(gallery, item, View, args) is { } menu)
            {
                _menu = true;
                menu.Closed += (_, _) =>
                {
                    _menu = false;
                    Light(still: false);
                };
            }
        };
    }

    private void Point(bool over)
    {
        Over = over;
        Light(still: false);
    }

    /// <summary>What shows while it is pointed at, or while picking.</summary>
    protected virtual void Light(bool still) => Check.Show(Selecting || Over || _menu, _picked, still);

    private bool _picked;

    public override void Show(bool selecting, bool picked, bool still)
    {
        Selecting = selecting;
        _picked = picked;
        Fade(_wash, picked ? Theme.Current == ElementTheme.Light ? 0.22 : 0.26 : 0, still);
        Light(still);
    }

    /// <summary>"(o) Name · Chat                23 Dec".</summary>
    protected Grid Foot()
    {
        var foot = new Grid { Height = 18, ColumnSpacing = 7, VerticalAlignment = VerticalAlignment.Bottom };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (!Item.Message.FromMe)
        {
            foot.Children.Add(Gallery.Host.Face(Item, 18));
        }
        TextBlock who = Line(Item.Room.Length > 0 ? $"{Item.Who} · {Item.Room}" : Item.Who, 12.5, dim: true);
        TextBlock when = Line(Gallery.Everywhere && Format.JustNow(Item.Message.Ts) ? Format.Clock(Item.Message.Ts) : Format.ShortDay(Item.Message.Ts), 12.5, dim: true);
        Grid.SetColumn(who, 1);
        Grid.SetColumn(when, 2);
        if (Item.Message.FromMe)
        {
            Grid.SetColumn(who, 0);
            Grid.SetColumnSpan(who, 2);
        }
        foot.Children.Add(who);
        foot.Children.Add(when);
        return foot;
    }

    /// <summary>Words cut short are told whole while pointed at.</summary>
    protected static TextBlock ToldWhole(TextBlock line)
    {
        line.IsTextTrimmedChanged += (_, _) => ToolTipService.SetToolTip(line, line.IsTextTrimmed ? line.Text : null);
        return line;
    }

    /// <summary>The small button in the card's upper corner.</summary>
    protected static Button Corner(UIElement face, string tip, Action click)
    {
        Button button = PanelTab.Quiet(face, 30, 6);
        button.Width = 30;
        button.VerticalAlignment = VerticalAlignment.Top;
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.Margin = new Thickness(0, 7, 7, 0);
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        // Not a click on the card too.
        button.Tapped += (_, args) => args.Handled = true;
        return button;
    }
}

/// <summary>A document: its type's page as the chat draws it, its name, what
/// it is, what was said with it, and who sent it.</summary>
internal sealed class GalleryDoc : GalleryCard
{
    private readonly TextBlock _detail;
    private readonly Button _go;
    private readonly Grid _goFace = new();
    private readonly ProgressRing _ring;
    private string _icon = "";

    /// <summary>Any narrower, and its name isn't read.</summary>
    public const double Narrowest = 260;

    /// <summary>How high its card has to be.</summary>
    public static double HighFor(MessageItem message) => message.Caption.Length > 0 ? 104 : 82;

    public GalleryDoc(MediaGallery gallery, GalleryItem item)
        : base(gallery, item, checkOnPicture: false)
    {
        MessageItem message = item.Message;
        Grid page = DocPage.Make(message);
        page.Margin = new Thickness(18, 14, 0, 0);
        page.HorizontalAlignment = HorizontalAlignment.Left;
        page.VerticalAlignment = VerticalAlignment.Top;

        TextBlock name = ToldWhole(Line(message.FileName, 14, strong: true));
        name.Margin = new Thickness(0, 0, 62, 0);
        _detail = Line(message.DocDetail, 12.5, dim: true);
        _detail.Margin = new Thickness(0, 1, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { name, _detail } };
        if (message.Caption.Length > 0)
        {
            TextBlock said = ToldWhole(Line(Format.OneLine(message.Caption), 13));
            said.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(said);
        }
        View.Children.Add(page);
        View.Children.Add(new Grid { Margin = new Thickness(64, 10, 12, 10), Children = { words, Foot() } });

        _ring = new ProgressRing { Width = 16, Height = 16, MinWidth = 16, MinHeight = 16, IsActive = false };
        _go = Corner(_goFace, "", () => gallery.Host.Open(gallery, item));
        Check.View.Width = Check.View.Height = 30;
        Check.View.HorizontalAlignment = HorizontalAlignment.Right;
        View.Children.Add(_go);
        View.Children.Add(Check.View);
        ShowState(still: true);
        message.PropertyChanged += Changed;
    }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (change.PropertyName is nameof(MessageItem.DocDetail) or nameof(MessageItem.DocBusy))
        {
            ShowState(still: false);
        }
    }

    /// <summary>What there is to do with it: Download, Open once it is here,
    /// and between the two a ring that turns while it comes.</summary>
    private void ShowState(bool still)
    {
        MessageItem message = Item.Message;
        _detail.Text = message.DocDetail;
        bool here = message.MediaPath.Length > 0 && File.Exists(message.MediaPath);
        string icon = message.DocBusy ? "busy" : here ? PanelIcons.Out : PanelIcons.Download;
        if (icon == _icon)
        {
            return;
        }
        _icon = icon;
        FrameworkElement face = message.DocBusy ? _ring : PanelIcons.Make(icon, 18);
        _ring.IsActive = message.DocBusy;
        _goFace.Children.Clear();
        _goFace.Children.Add(face);
        if (!still)
        {
            Motion.PopIn(face);
        }
        string tip = message.DocBusy ? Strings.T("Downloading…") : here ? Strings.T("Open") : Strings.T("Download and open");
        ToolTipService.SetToolTip(_go, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_go, tip);
    }

    /// <summary>While picking, the box is in the corner alone; pointed at
    /// otherwise, it is beside the button.</summary>
    protected override void Light(bool still)
    {
        Check.View.Margin = new Thickness(0, 7, Selecting ? 7 : 39, 0);
        if (_go is not null)
        {
            Fade(_go, Selecting ? 0 : 1, still);
            _go.IsHitTestVisible = !Selecting;
        }
        base.Light(still);
    }

    protected override void Gone() => Item.Message.PropertyChanged -= Changed;
}

/// <summary>A link: its preview's picture (or the first letter of its site),
/// its title and site, the message it came in, and who sent it.</summary>
internal sealed class GalleryLink : GalleryCard
{
    public const double High = 108;
    /// <summary>Any narrower, and its title isn't read beside its picture.</summary>
    public const double Narrowest = 300;
    private const double PictureWidth = 112;
    private readonly Image? _image;

    public GalleryLink(MediaGallery gallery, GalleryItem item)
        : base(gallery, item, checkOnPicture: true)
    {
        MessageItem message = item.Message;
        string site = message.LinkDomain;
        var picture = new Grid();
        picture.Children.Add(new TextBlock
        {
            Text = site.Length > 0 ? site[..1].ToUpperInvariant() : "",
            FontSize = 34,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (item.Thumb.Length > 0 || message.IsWideLinkPicture)
        {
            _image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (item.Picture is null)
            {
                Pictured.FadeIn(_image);
            }
            picture.Children.Add(_image);
        }
        if (message.IsVideoLink && _image is not null)
        {
            Path play = Play(14);
            play.Margin = new Thickness(2, 0, 0, 0);
            picture.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = new SolidColorBrush(Shade(0xA6)), Child = play });
        }
        View.Children.Add(new Border
        {
            Width = PictureWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(8, 0, 0, 8),
            Background = PanelSearch.Ground,
            IsHitTestVisible = false,
            Child = picture,
        });

        string said = gallery.Host.Said(item);
        string words = message.HasLinkPreview && message.LinkTitle.Length > 0 ? message.LinkTitle : message.LinkUri?.OriginalString ?? "";
        TextBlock title = ToldWhole(Line(Format.OneLine(words), 14, strong: true));
        title.Margin = new Thickness(0, 0, 32, 0);
        title.TextWrapping = TextWrapping.Wrap;
        title.MaxLines = said.Length > 0 ? 1 : 2;
        title.LineHeight = 19;
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        TextBlock where = Line(site, 12.5, dim: true);
        where.Margin = new Thickness(0, 1, 0, 0);
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { title, where } };
        if (said.Length > 0)
        {
            TextBlock saying = ToldWhole(Line(Format.OneLine(said), 13));
            saying.Margin = new Thickness(0, 4, 0, 0);
            lines.Children.Add(saying);
        }
        View.Children.Add(new Grid { Margin = new Thickness(PictureWidth + 13, 10, 12, 10), Children = { lines, Foot() } });
        View.Children.Add(Corner(PanelIcons.Make(PanelIcons.Out, 18), Strings.T("Open in the browser"), () => gallery.Host.OpenOutside(item)));
        View.Children.Add(Check.View);
        if (_image is not null)
        {
            KeepPicture(_image, gallery, item);
            gallery.Host.Draw(_image, item, 240);
        }
    }

    protected override void Gone()
    {
        if (_image is not null)
        {
            Gallery.Host.Undraw(_image, Item);
        }
    }
}

/// <summary>A document's page, as a chat's bubble draws it (its template in
/// MainWindow.xaml): white, its corner folded, lines of text on it, its type
/// on a badge in the type's colour.</summary>
internal static class DocPage
{
    public static Grid Make(MessageItem message)
    {
        var edge = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC8, 0xC8, 0xC8));
        var words = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xDA, 0xDA, 0xDA));
        Rectangle Text(double width) => new()
        {
            Width = width,
            Height = 2,
            RadiusX = 1,
            RadiusY = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            Fill = words,
        };
        return new Grid
        {
            Width = 32,
            Height = 40,
            Children =
            {
                new Path
                {
                    Data = ShapeOf("M3,0.5 H22 L31.5,10 V37 A2.5,2.5 0 0 1 29,39.5 H3 A2.5,2.5 0 0 1 0.5,37 V3 A2.5,2.5 0 0 1 3,0.5 Z"),
                    Fill = new SolidColorBrush(Microsoft.UI.Colors.White),
                    Stroke = edge,
                    StrokeThickness = 1,
                },
                new Path
                {
                    Data = ShapeOf("M22,0.5 V7.5 A2.5,2.5 0 0 0 24.5,10 H31.5 Z"),
                    Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE6, 0xE6, 0xE6)),
                    Stroke = edge,
                    StrokeThickness = 1,
                },
                new StackPanel { Margin = new Thickness(6, 13, 8, 0), Spacing = 3, Children = { Text(18), Text(18), Text(10) } },
                new Border
                {
                    Margin = new Thickness(-5, 0, 0, 4),
                    Padding = new Thickness(3, 1, 3, 1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = message.DocColorBrush,
                    CornerRadius = new CornerRadius(3),
                    Child = new TextBlock { Text = message.DocType, FontSize = 8, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
                },
            },
        };
    }
}

/// <summary>A right-click on a photo or card: its menu, where it was clicked;
/// none while picking.</summary>
internal static class GalleryMenu
{
    public static MenuFlyout? Open(MediaGallery gallery, GalleryItem item, FrameworkElement over, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        if (gallery.Selecting)
        {
            return null;
        }
        MenuFlyout menu = gallery.Host.Menu(gallery, item);
        if (args.TryGetPosition(over, out Windows.Foundation.Point at))
        {
            menu.ShowAt(over, at);
        }
        else
        {
            menu.ShowAt(over);
        }
        return menu;
    }
}

/// <summary>What floats over a gallery's end while picking: how many are,
/// and what to do with them.</summary>
internal sealed class GalleryBar
{
    private readonly MediaGallery _gallery;
    private readonly TextBlock _count;
    private readonly StackPanel _acts;
    private readonly Button _download, _copy;
    private int _said = -1;

    public Border View { get; }

    /// <param name="words">The buttons say what they do; else their tooltips.</param>
    public GalleryBar(MediaGallery gallery, bool words)
    {
        _gallery = gallery;
        _count = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            MinWidth = words ? 84 : 72,
            Margin = new Thickness(4, 0, 10, 1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Button Act(string icon, string word, Action<List<MessageItem>> act)
        {
            var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(words ? 11 : 9, 0, words ? 12 : 9, 0) };
            face.Children.Add(PanelIcons.Make(icon, 19, 1.6, out Path line));
            line.Stroke = Theme.Brush("TextFillColorPrimaryBrush");
            if (words)
            {
                face.Children.Add(new TextBlock { Text = word, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
            }
            Button button = PanelTab.Quiet(face, 36, 6);
            if (!words)
            {
                ToolTipService.SetToolTip(button, word);
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, word);
            button.Click += (_, _) =>
            {
                if (gallery.Picked() is { Count: > 0 } picked)
                {
                    act(picked);
                }
            };
            return button;
        }
        _download = Act(PanelIcons.Download, Strings.T("Download"), messages => gallery.Host.Download(gallery, messages));
        _copy = Act(PanelIcons.Copy, Strings.T("Copy"), messages => gallery.Host.CopyLinks(gallery, messages));
        _acts = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Children =
            {
                Act(PanelIcons.Forward, Strings.T("Forward"), messages => gallery.Host.Forward(gallery, messages)),
                _download,
                _copy,
                Act(PanelIcons.Bin, Strings.T("Delete"), messages => gallery.Host.Delete(gallery, messages)),
            },
        };
        Button done = Tool(PanelIcons.Cross, Strings.T("Cancel selection (Esc)"), () => gallery.Select(false), 36, 18);
        View = FloatingCard(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Children = { done, _count, new Border { Width = 1, Height = 22, Margin = new Thickness(2, 0, 4, 0), Background = PanelSearch.Line }, _acts },
        }, 10);
        View.Padding = new Thickness(6);
        View.Margin = new Thickness(0, 0, 0, 14);
        View.HorizontalAlignment = HorizontalAlignment.Center;
        View.VerticalAlignment = VerticalAlignment.Bottom;
        View.Visibility = Visibility.Collapsed;
    }

    /// <summary>A button with only an icon, in the text's own colour, as the
    /// bars over and under a gallery have them.</summary>
    public static Button Tool(string icon, string tip, Action click, double width = 38, double size = 20)
    {
        FrameworkElement face = PanelIcons.Make(icon, size, 1.6, out Path line);
        line.Stroke = Theme.Brush("TextFillColorPrimaryBrush");
        Button button = PanelTab.Quiet(face, 36, 6);
        button.Width = width;
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Says how many are picked; up while picking, away after.</summary>
    public void Update()
    {
        if (!_gallery.Selecting)
        {
            _said = -1;
            Motion.Leave(View, 10);
            return;
        }
        // Links aren't files to download; their addresses are copied.
        bool links = _gallery.Tab == "links";
        _download.Visibility = links ? Visibility.Collapsed : Visibility.Visible;
        _copy.Visibility = links ? Visibility.Visible : Visibility.Collapsed;
        int count = _gallery.PickedCount;
        bool here = View.Visibility == Visibility.Visible && !Motion.Leaving(View);
        if (count != _said)
        {
            _count.Text = count switch
            {
                0 => Strings.T("Select items"),
                1 => Strings.T("1 selected"),
                _ => Strings.F($"{count} selected"),
            };
            if (here && Motion.Enabled)
            {
                // Up from under when there are more of them, down when fewer.
                Motion.SlideUp(_count, count > _said ? 6 : -6);
            }
            _said = count;
        }
        _acts.Opacity = count > 0 ? 1 : 0.4;
        _acts.IsHitTestVisible = count > 0;
        if (!here)
        {
            View.Visibility = Visibility.Visible;
            Motion.Cancel(View);
            if (Motion.Enabled)
            {
                Motion.SlideUp(View, 14, Motion.Gentle);
            }
        }
    }
}
