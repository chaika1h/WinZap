using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// The small pieces the whole app is built of: a theme's resource, a button
/// with an icon, a floating card, a menu's row. They know nothing of the
/// window, so whatever has a class of its own (the PDF reader, the sticker
/// maker) uses them as the window does, by name (GlobalUsings.cs).
/// </summary>
internal static class Ui
{
    /// <summary>A resource for the theme on screen (see Theme) by name; null
    /// (the default look) if missing.</summary>
    public static T? Res<T>(string key) where T : class => Theme.Lookup(key) as T;

    /// <summary>A borderless button with an icon, its tooltip and its name
    /// for screen readers.</summary>
    public static Button IconButton(string glyph, string tip, Action click, double size = 14)
    {
        var button = new Button
        {
            Content = SignOf(glyph, size),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>One of <see cref="FluentIcons"/>, or a letter of Windows' icon
    /// font.</summary>
    /// <param name="size">As a letter of that is; the others are drawn with a
    /// clear edge round them.</param>
    public static IconElement SignOf(string icon, double size) => icon.StartsWith("F1 ", StringComparison.Ordinal)
        ? FluentIcons.Sign(icon, Math.Round(size * 1.15)) : Glyphs.Fix(new FontIcon { Glyph = icon, FontSize = size });

    /// <summary>A column down the middle of what scrolls it, this wide where
    /// there is room for it. Its width is said outright: with only a greatest
    /// one, the scroller puts it where the width of its own words would be in
    /// the middle, which was another place for every name it showed.</summary>
    public static ScrollViewer MiddleColumn(FrameworkElement column, double wide)
    {
        column.HorizontalAlignment = HorizontalAlignment.Center;
        var scroll = new ScrollViewer
        {
            Content = column,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        scroll.SizeChanged += (_, args) =>
            column.Width = Math.Clamp(args.NewSize.Width - column.Margin.Left - column.Margin.Right, 0, wide);
        return scroll;
    }

    /// <summary>A path's own words ("M9 5v2h6…") as what a Path draws.</summary>
    public static Geometry ShapeOf(string data) =>
        (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data);

    /// <summary>A mark drawn as WhatsApp's, the size asked.</summary>
    public static Microsoft.UI.Xaml.Shapes.Path ShapeIcon(string shape, double size, Brush? fill) => new()
    {
        Data = ShapeOf(shape),
        Fill = fill,
        Stretch = Stretch.Uniform,
        Width = size,
        Height = size,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Something done once, on this (the window's) thread, a moment
    /// from now. Not with a DispatcherQueueTimer that only the method which
    /// started it knew: now and then one of those never ticked, and what
    /// waited for it was left undone.</summary>
    public static async void Later(int milliseconds, Action action)
    {
        await Task.Delay(milliseconds);
        action();
    }

    /// <summary>The nearest of a kind that an element is in, if it is in one.</summary>
    public static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (DependencyObject? at = VisualTreeHelper.GetParent(node); at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is T found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>A menu that opens inside the window (so that the hand pointer
    /// shows over its items), with our own motion: WinUI's cuts the menu off
    /// at its edges while it unrolls, and its shadow, which is outside them,
    /// is there all at once when that is over, a quarter of a second later.</summary>
    public static MenuFlyout WindowMenu(FlyoutPlacementMode? placement = null)
    {
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = true, AreOpenCloseAnimationsEnabled = false };
        if (placement is { } where)
        {
            menu.Placement = where;
        }
        // Raised before the menu is first drawn.
        menu.Opened += (_, _) => Motion.MenuIn(menu);
        return menu;
    }

    /// <summary>A menu's item with a menu of its own beside it, which comes in
    /// as the menu does.</summary>
    public static MenuFlyoutSubItem SubMenu(string text, string glyph)
    {
        var item = new MenuFlyoutSubItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        bool watched = false;
        // Its items are there by then.
        item.Loaded += (_, _) =>
        {
            if (!watched && item.Items.Count > 0)
            {
                watched = true;
                Motion.WatchSubMenu(item);
            }
        };
        return item;
    }

    /// <summary>A menu row's hover and press, as a WinUI menu item's: the
    /// subtle fill under the pointer, a little more while pressed, the words
    /// unchanged.</summary>
    public static void MenuHover(Button button)
    {
        button.CornerRadius = new CornerRadius(4);
        button.Resources["ButtonBackgroundPointerOver"] = Res<Brush>("SubtleFillColorSecondaryBrush");
        button.Resources["ButtonBackgroundPressed"] = Res<Brush>("SubtleFillColorTertiaryBrush");
        button.Resources["ButtonForegroundPointerOver"] = Res<Brush>("TextFillColorPrimaryBrush");
        button.Resources["ButtonForegroundPressed"] = Res<Brush>("TextFillColorSecondaryBrush");
        button.Resources["ButtonBorderBrushPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Resources["ButtonBorderBrushPressed"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    public static MenuFlyoutItem MenuItem(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = glyph.StartsWith("F1 ", StringComparison.Ordinal) ? FluentIcons.ForMenu(glyph) : new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>A rounded card that floats, for the pill and the menu. The
    /// shadow is drawn square, so a pill (fully rounded) goes without.</summary>
    public static Border FloatingCard(UIElement child, double radius, bool shadow = true)
    {
        var card = new Border
        {
            Child = child,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(radius),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush") ?? Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (shadow)
        {
            card.Translation = new System.Numerics.Vector3(0, 0, 32);
            card.Shadow = new ThemeShadow();
        }
        return card;
    }

    /// <summary>Round a picture and two lines on such a card: no taller than
    /// the card with the actions across from it.</summary>
    public static readonly Thickness WhoPadding = new(8, 4, 16, 4);

    /// <summary>A card floating over the viewer's top, at one side.</summary>
    public static Border ViewerCard(UIElement child, Thickness padding, HorizontalAlignment side)
    {
        if (child is FrameworkElement inside)
        {
            inside.VerticalAlignment = VerticalAlignment.Center;
        }
        Border card = FloatingCard(child, 8);
        card.Padding = padding;
        card.MinHeight = 48;
        card.HorizontalAlignment = side;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(16, 12, 16, 0);
        Canvas.SetZIndex(card, 10);
        return card;
    }

    /// <summary>A button on such a card, at a column of its bar.</summary>
    /// <param name="icon">One of <see cref="FluentIcons"/>.</param>
    public static Button AddViewerButton(Grid bar, int column, string icon, string tip, Action action)
    {
        var button = new Button
        {
            Content = FluentIcons.Sign(icon, 20),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
        };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => action();
        Grid.SetColumn(button, column);
        bar.Children.Add(button);
        return button;
    }

    public static void AddAnimation(Storyboard storyboard, DependencyObject target, string property, double from, double to, int milliseconds)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 7 },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
    }

    /// <summary>The text, with these parts of it (in order) in bold and
    /// in the accent colour.</summary>
    public static void AddPickedOut(TextBlock block, string text, IEnumerable<(int Start, int Length)> spans)
    {
        int at = 0;
        foreach ((int start, int length) in spans)
        {
            if (start < at)
            {
                continue;
            }
            if (start > at)
            {
                block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text[at..start] });
            }
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = text.Substring(start, length),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            });
            at = start + length;
        }
        if (at < text.Length)
        {
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text[at..] });
        }
    }

    public static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T found)
            {
                return found;
            }
            if (Descendant<T>(child) is T deeper)
            {
                return deeper;
            }
        }
        return null;
    }

    public static bool IsInside(DependencyObject node, DependencyObject ancestor)
    {
        for (DependencyObject? at = node; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Windows' window for saving makes the file, empty, as soon as it
    /// has a name: it goes when nothing came to be in it. One that was there
    /// before has something in it, and stays.</summary>
    public static void DropEmpty(string path)
    {
        try
        {
            if (path.Length > 0 && new FileInfo(path) is { Exists: true, Length: 0 } file)
            {
                file.Delete();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Another program has it open.
        }
    }

    public static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public static (uint Width, uint Height) Fit(uint width, uint height, uint side)
    {
        if (width <= side && height <= side)
        {
            return (Math.Max(width, 1), Math.Max(height, 1));
        }
        double scale = Math.Min((double)side / width, (double)side / height);
        return ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
    }

    /// <summary>Whether a picture file (a video's link's) has a play button
    /// drawn into it already (PlayMark); no for one that can't be read.</summary>
    public static async Task<bool> PlayDrawnIn(byte[] picture)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(picture.AsBuffer());
            stream.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            // Its shape is as plain at this size, and it is quicker to read.
            (uint width, uint height) = Fit(decoder.PixelWidth, decoder.PixelHeight, 480);
            PixelDataProvider pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant },
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            return PlayMark.In(pixels.DetachPixelData(), (int)width, (int)height);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (path.Length > 0)
            {
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // In use, or not ours to delete: left.
        }
    }
}
