using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>
/// Light and dark while WinZap runs. XAML's {ThemeResource} follows a theme
/// change by itself; a brush set from code doesn't, it stays the one of the
/// theme it was set in. So code takes its brushes from here: one brush of
/// WinZap's own for each resource asked for, which takes the new theme's
/// colour in place when the theme changes, wherever it is (on screen, in a
/// pane or menu kept for later, in a button's resources, in another
/// window). What code was given before this, or asked for in a set theme,
/// is swapped on screen for the same resource of the new theme.
/// </summary>
internal static class Theme
{
    private static ElementTheme _current = ElementTheme.Dark;

    /// <summary>The theme on screen (Light or Dark, never Default).</summary>
    public static ElementTheme Current
    {
        get => _current;
        set
        {
            if (_current == value)
            {
                return;
            }
            _current = value;
            Recolour(value);
        }
    }

    /// <summary>After a change: models refresh the brushes they give out.</summary>
    public static event Action? Changed;

    /// <summary>A resource for the theme on screen. A brush is WinZap's own
    /// for that resource, the same one each time, and follows the theme.</summary>
    public static object? Lookup(string key)
    {
        if (Live.TryGetValue(key, out Brush? live))
        {
            return live;
        }
        object? found = Lookup(key, Current);
        Brush? made = found switch
        {
            SolidColorBrush solid => new SolidColorBrush(solid.Color) { Opacity = solid.Opacity },
            AcrylicBrush acrylic => Copy(acrylic, new AcrylicBrush()),
            LinearGradientBrush edge => Copy(edge, new LinearGradientBrush()),
            _ => null,
        };
        if (made is null)
        {
            return found;
        }
        Live[key] = made;
        return made;
    }

    public static Brush? Brush(string key) => Lookup(key) as Brush;

    /// <summary>The brushes handed to code, by the resource each stands for.</summary>
    private static readonly Dictionary<string, Brush> Live = new();

    /// <summary>A colour of WinZap's own in each theme (WhatsApp's bubble
    /// greens, its text on them, its read ticks' blue): one brush, which
    /// takes the other colour in place when the theme changes.</summary>
    public static SolidColorBrush Paired(Windows.UI.Color light, Windows.UI.Color dark)
    {
        var brush = new SolidColorBrush(_current == ElementTheme.Light ? light : dark);
        Pairs.Add((brush, light, dark));
        return brush;
    }

    private static readonly List<(SolidColorBrush Brush, Windows.UI.Color Light, Windows.UI.Color Dark)> Pairs = new();

    /// <summary>The same for a ground that changes from its top to its foot.</summary>
    public static LinearGradientBrush PairedDown((Windows.UI.Color Top, Windows.UI.Color Low) light, (Windows.UI.Color Top, Windows.UI.Color Low) dark)
    {
        (Windows.UI.Color top, Windows.UI.Color low) = _current == ElementTheme.Light ? light : dark;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops = { new GradientStop { Color = top }, new GradientStop { Color = low, Offset = 1 } },
        };
        Downs.Add((brush, light, dark));
        return brush;
    }

    private static readonly List<(LinearGradientBrush Brush, (Windows.UI.Color Top, Windows.UI.Color Low) Light, (Windows.UI.Color Top, Windows.UI.Color Low) Dark)> Downs = new();

    /// <summary>Each brush handed to code takes its resource's colour in a
    /// theme, where it is: nothing needs finding or setting again.</summary>
    private static void Recolour(ElementTheme theme)
    {
        // The accent first: the brushes below copy WinUI's.
        Accent.Paint();
        ChatAccent.Repaint();
        AccentTint.Repaint();
        foreach ((SolidColorBrush brush, Windows.UI.Color light, Windows.UI.Color dark) in Pairs)
        {
            brush.Color = theme == ElementTheme.Light ? light : dark;
        }
        foreach ((LinearGradientBrush brush, var light, var dark) in Downs)
        {
            (brush.GradientStops[0].Color, brush.GradientStops[1].Color) = theme == ElementTheme.Light ? light : dark;
        }
        MessageItem.PaintOwn();
        foreach ((string key, Brush brush) in Live)
        {
            switch (brush, Find(key, theme))
            {
                case (SolidColorBrush mine, SolidColorBrush theirs):
                    mine.Color = theirs.Color;
                    mine.Opacity = theirs.Opacity;
                    break;
                case (AcrylicBrush mine, AcrylicBrush theirs):
                    Copy(theirs, mine);
                    break;
                case (LinearGradientBrush mine, LinearGradientBrush theirs):
                    Copy(theirs, mine);
                    break;
            }
        }
    }

    /// <summary>Every brush handed to code takes its resource's colour again
    /// (after the accent changed).</summary>
    public static void Refresh() => Recolour(Current);

    /// <summary>Each brush WinUI has for a resource in a theme: what XAML
    /// shows (the probe's) and what its dictionaries answer code with, when
    /// they differ.</summary>
    public static IEnumerable<Brush> Instances(string key, ElementTheme theme)
    {
        var found = new List<Brush>();
        if (Probed(theme).TryGetValue(key, out Brush? probed))
        {
            found.Add(probed);
        }
        foreach (ResourceDictionary dictionary in Dictionaries(theme))
        {
            if (dictionary.TryGetValue(key, out object? value))
            {
                if (value is Brush brush && !found.Contains(brush))
                {
                    found.Add(brush);
                }
                break;
            }
        }
        return found;
    }

    private static AcrylicBrush Copy(AcrylicBrush from, AcrylicBrush to)
    {
        to.TintColor = from.TintColor;
        to.TintOpacity = from.TintOpacity;
        to.TintLuminosityOpacity = from.TintLuminosityOpacity;
        to.FallbackColor = from.FallbackColor;
        to.AlwaysUseFallback = from.AlwaysUseFallback;
        to.Opacity = from.Opacity;
        return to;
    }

    /// <summary>A control's edge, darker (or lighter) along one side.</summary>
    private static LinearGradientBrush Copy(LinearGradientBrush from, LinearGradientBrush to)
    {
        to.MappingMode = from.MappingMode;
        to.StartPoint = from.StartPoint;
        to.EndPoint = from.EndPoint;
        to.Opacity = from.Opacity;
        // Turned over in light, where the edge that is seen is the lower one.
        to.RelativeTransform = from.RelativeTransform is ScaleTransform turned
            ? new ScaleTransform { ScaleX = turned.ScaleX, ScaleY = turned.ScaleY, CenterX = turned.CenterX, CenterY = turned.CenterY }
            : null;
        to.GradientStops.Clear();
        foreach (GradientStop stop in from.GradientStops)
        {
            to.GradientStops.Add(new GradientStop { Color = stop.Color, Offset = stop.Offset });
        }
        return to;
    }

    public static object? Lookup(string key, ElementTheme theme)
    {
        object? found = Find(key, theme);
        if (found is Brush brush)
        {
            // Which resource code asked for, so a theme change swaps it for the
            // same one (not one that happens to share the brush).
            Given.AddOrUpdate(brush, key);
        }
        return found;
    }

    /// <summary>The key each brush handed to code was asked for by.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Brush, string> Given = new();

    private static object? Find(string key, ElementTheme theme)
    {
        // What XAML itself shows for the theme comes first: WinUI's theme
        // dictionaries, read from code, can answer with a brush in the colour
        // of the theme WinZap started in (light mode's near-black text in
        // dark mode, after a switch).
        if (Probed(theme).TryGetValue(key, out Brush? probed))
        {
            return probed;
        }
        foreach (ResourceDictionary dictionary in Dictionaries(theme))
        {
            if (dictionary.TryGetValue(key, out object? value))
            {
                return value;
            }
        }
        return Application.Current.Resources.TryGetValue(key, out object? plain) ? plain : null;
    }

    private static readonly Dictionary<ElementTheme, List<ResourceDictionary>> Found = new();

    private static List<ResourceDictionary> Dictionaries(ElementTheme theme)
    {
        if (!Found.TryGetValue(theme, out List<ResourceDictionary>? found))
        {
            Found[theme] = found = ThemeDictionaries(Application.Current.Resources, theme).ToList();
        }
        return found;
    }

    // --- probes: the brushes as XAML itself resolves them, per theme --------

    /// <summary>The brushes code asks for: each is also read off an element
    /// that holds it as a {ThemeResource}, in a light and in a dark panel, in
    /// case WinUI's own dictionaries can't be reached from code.</summary>
    private static readonly string[] ProbeKeys =
    [
        "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush", "TextFillColorDisabledBrush",
        "SubtleFillColorSecondaryBrush", "SubtleFillColorTertiaryBrush", "AccentFillColorDefaultBrush",
        "AccentTextFillColorPrimaryBrush", "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush",
        "TextOnAccentFillColorDisabledBrush", "CardStrokeColorDefaultBrush", "CardBackgroundFillColorDefaultBrush",
        "SolidBackgroundFillColorBaseBrush", "SolidBackgroundFillColorTertiaryBrush", "DividerStrokeColorDefaultBrush",
        "LayerFillColorDefaultBrush", "AcrylicInAppFillColorDefaultBrush", "SystemFillColorCriticalBrush",
        "SurfaceStrokeColorFlyoutBrush", "SurfaceStrokeColorDefaultBrush", "SmokeFillColorDefaultBrush",
        "ControlStrongFillColorDisabledBrush", "ControlFillColorDefaultBrush", "ControlSolidFillColorDefaultBrush",
        "TextControlPlaceholderForeground", "CardBackgroundFillColorSecondaryBrush", "ControlStrokeColorDefaultBrush",
        "LayerFillColorAltBrush", "SystemFillColorSuccessBrush", "AcrylicBackgroundFillColorDefaultBrush",
        "SolidBackgroundFillColorQuarternaryBrush", "SolidBackgroundFillColorSecondaryBrush",
        "TextControlPlaceholderForegroundDisabled", "ControlStrongStrokeColorDefaultBrush",
        "CardStrokeColorDefaultSolidBrush", "ControlAltFillColorQuarternaryBrush",
    ];

    private static readonly Dictionary<ElementTheme, Panel> Probes = new();

    /// <summary>Puts the two probe panels, unseen, into the window.</summary>
    public static void AddProbes(Panel host)
    {
        foreach (ElementTheme theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            string borders = string.Concat(ProbeKeys.Concat(Accent.Keys).Concat(ControlColours.Keys).Distinct()
                .Select(key => $"<Border Tag=\"{key}\" Background=\"{{ThemeResource {key}}}\" />"));
            var panel = Xaml.Load<Panel>(
                "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                $"RequestedTheme=\"{theme}\" Width=\"0\" Height=\"0\" Opacity=\"0\" IsHitTestVisible=\"False\" " +
                "HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\">" + borders + "</StackPanel>");
            Probes[theme] = panel;
            // Until the window is first shown (WinZap may start in the tray,
            // and Windows switch theme meanwhile), what the probes hold may be
            // the start's theme: once in the window, they are exact.
            panel.Loaded += (_, _) => Recolour(Current);
            host.Children.Add(panel);
        }
    }

    private static Dictionary<string, Brush> Probed(ElementTheme theme)
    {
        var probed = new Dictionary<string, Brush>();
        if (Probes.TryGetValue(theme, out Panel? panel))
        {
            foreach (UIElement child in panel.Children)
            {
                if (child is Border { Tag: string key, Background: Brush brush })
                {
                    probed[key] = brush;
                }
            }
        }
        return probed;
    }

    /// <summary>The theme dictionaries for a theme, from the app's resources
    /// and every dictionary merged into them (WinUI's own among them).</summary>
    private static IEnumerable<ResourceDictionary> ThemeDictionaries(ResourceDictionary root, ElementTheme theme)
    {
        string[] names = theme == ElementTheme.Light ? ["Light"] : ["Dark", "Default"];
        var seen = new HashSet<ResourceDictionary>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<ResourceDictionary>();
        pending.Push(root);
        var found = new List<ResourceDictionary>();
        while (pending.Count > 0)
        {
            ResourceDictionary dictionary = pending.Pop();
            if (!seen.Add(dictionary))
            {
                continue;
            }
            foreach (string name in names)
            {
                if (dictionary.ThemeDictionaries.TryGetValue(name, out object? themed) && themed is ResourceDictionary match)
                {
                    found.Add(match);
                    break;
                }
            }
            for (int i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                pending.Push(dictionary.MergedDictionaries[i]);
            }
        }
        return found;
    }

    /// <summary>Every brush of a theme, by the brush, to its key.</summary>
    private static Dictionary<Brush, string> Brushes(ElementTheme theme)
    {
        var brushes = new Dictionary<Brush, string>(ReferenceEqualityComparer.Instance);
        foreach (ResourceDictionary dictionary in Enumerable.Reverse(Dictionaries(theme)))
        {
            foreach (KeyValuePair<object, object> entry in dictionary)
            {
                // The first key a brush is under, not an alias after it.
                if (entry.Key is string key && entry.Value is Brush brush)
                {
                    brushes.TryAdd(brush, key);
                }
            }
        }
        // The keys code uses by name win over any alias of the same brush.
        foreach (string key in ProbeKeys)
        {
            if (Find(key, theme) is Brush named)
            {
                brushes[named] = key;
            }
        }
        foreach ((string key, Brush brush) in Probed(theme))
        {
            brushes[brush] = key;
        }
        return brushes;
    }

    public static bool IsProbe(DependencyObject node) =>
        Probes.Values.Any(panel => ReferenceEquals(panel, node));

    /// <summary>The brushes code set under these roots, from the old theme's
    /// to the new one's.</summary>
    public static void Swap(ElementTheme from, ElementTheme to, IEnumerable<DependencyObject> roots)
    {
        if (from == to)
        {
            return;
        }
        Dictionary<Brush, string> old = Brushes(from);
        if (old.Count == 0)
        {
            return;
        }
        var cache = new Dictionary<string, Brush?>();
        Repaint(roots, Replacement);
        Brush? Replacement(object? value)
        {
            // Only a brush of the old theme: one XAML has already moved to
            // the new theme ({ThemeResource}) is left to follow by itself.
            if (value is not Brush brush || !old.TryGetValue(brush, out string? key))
            {
                return null;
            }
            if (Given.TryGetValue(brush, out string? asked) && ReferenceEquals(Find(asked, from), brush))
            {
                key = asked;
            }
            if (!cache.TryGetValue(key, out Brush? replacement))
            {
                // One that follows from here on, where there is one.
                cache[key] = replacement = to == Current && ProbeKeys.Contains(key) ? Brush(key) : Lookup(key, to) as Brush;
            }
            return ReferenceEquals(replacement, brush) ? null : replacement;
        }
    }

    /// <summary>What a window's own XAML gave the theme's brushes gets ours,
    /// which follow the theme wherever they are: a {ThemeResource} on what
    /// isn't seen as the theme changes ("Do Not Disturb" under the chat
    /// list's title) can keep the old one's.</summary>
    public static void Adopt(DependencyObject root)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            return;
        }
        var known = new Dictionary<Brush, string>(ReferenceEqualityComparer.Instance);
        foreach (string key in ProbeKeys)
        {
            foreach (Brush brush in Instances(key, ElementTheme.Light).Concat(Instances(key, ElementTheme.Dark)))
            {
                known.TryAdd(brush, key);
            }
        }
        Repaint(new[] { root }, value => value is Brush brush && known.TryGetValue(brush, out string? key) ? Brush(key) : null);
    }

    /// <summary>Other brushes for those set on what is under these roots.</summary>
    /// <param name="replacement">The one for a value; null leaves it.</param>
    private static void Repaint(IEnumerable<DependencyObject> roots, Func<object?, Brush?> replacement)
    {
        void Fix(DependencyObject element, DependencyProperty property)
        {
            if (replacement(element.ReadLocalValue(property)) is Brush brush)
            {
                element.SetValue(property, brush);
            }
        }
        void FixInlines(InlineCollection inlines)
        {
            foreach (Inline inline in inlines)
            {
                Fix(inline, TextElement.ForegroundProperty);
                if (inline is Span span)
                {
                    FixInlines(span.Inlines);
                }
            }
        }
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<DependencyObject>(roots);
        while (pending.Count > 0)
        {
            DependencyObject node = pending.Pop();
            if (!seen.Add(node) || IsProbe(node))
            {
                continue;
            }
            switch (node)
            {
                case TextBlock text:
                    Fix(text, TextBlock.ForegroundProperty);
                    FixInlines(text.Inlines);
                    break;
                case RichTextBlock rich:
                    Fix(rich, RichTextBlock.ForegroundProperty);
                    break;
                case Control control:
                    Fix(control, Control.ForegroundProperty);
                    Fix(control, Control.BackgroundProperty);
                    Fix(control, Control.BorderBrushProperty);
                    break;
                case Border border:
                    Fix(border, Border.BackgroundProperty);
                    Fix(border, Border.BorderBrushProperty);
                    break;
                case Panel panel:
                    Fix(panel, Panel.BackgroundProperty);
                    if (panel is Grid grid)
                    {
                        Fix(grid, Grid.BorderBrushProperty);
                    }
                    else if (panel is StackPanel stack)
                    {
                        Fix(stack, StackPanel.BorderBrushProperty);
                    }
                    break;
                case IconElement icon:
                    Fix(icon, IconElement.ForegroundProperty);
                    break;
                case Shape shape:
                    Fix(shape, Shape.FillProperty);
                    Fix(shape, Shape.StrokeProperty);
                    break;
                case ContentPresenter presenter:
                    Fix(presenter, ContentPresenter.ForegroundProperty);
                    Fix(presenter, ContentPresenter.BackgroundProperty);
                    break;
            }
            // What is in the tree, and what a control holds but hasn't put
            // in it yet (a flyout's or a closed expander's content).
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                pending.Push(VisualTreeHelper.GetChild(node, i));
            }
            switch (node)
            {
                case Panel { Children: var children }:
                    foreach (UIElement child in children)
                    {
                        pending.Push(child);
                    }
                    break;
                case Border { Child: DependencyObject child }:
                    pending.Push(child);
                    break;
                case ContentControl { Content: DependencyObject content }:
                    pending.Push(content);
                    break;
                case Viewbox { Child: DependencyObject boxed }:
                    pending.Push(boxed);
                    break;
            }
            if (node is UIElement { ContextFlyout: Flyout { Content: DependencyObject flyout } })
            {
                pending.Push(flyout);
            }
            if (node is Button { Flyout: Flyout { Content: DependencyObject buttonFlyout } })
            {
                pending.Push(buttonFlyout);
            }
        }
    }

    public static void RaiseChanged() => Changed?.Invoke();

    /// <summary>Whether Windows' taskbar and shell flyouts are in light mode
    /// (<c>SystemUsesLightTheme</c>, independent of app theme).</summary>
    public static bool TaskbarIsLight()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int light && light == 1;
        }
        catch (Exception)
        {
            // Dark, as Windows' taskbar is by default.
            return false;
        }
    }

    /// <summary>The tray's logo, in one colour, for the taskbar as Windows shows it
    /// now (its own light or dark mode, apart from the apps').</summary>
    /// <param name="unread">With a green dot: there are unread chats.</param>
    public static string TrayLogo(bool unread = false)
    {
        string name = (TaskbarIsLight() ? "Tray-light" : "Tray-dark") + (unread ? "-unread" : "") + ".ico";
        return System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", name);
    }

    /// <summary>A window's minimize, maximize and close buttons in a
    /// theme's colours (its content drawn under the title bar).</summary>
    public static void TitleBar(Microsoft.UI.Windowing.AppWindow window, ElementTheme theme)
    {
        try
        {
            bool light = theme == ElementTheme.Light;
            IntPtr hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.Id);
            if (hwnd != IntPtr.Zero)
            {
                Taskbar.SetDarkMode(hwnd, !light);
            }
            Microsoft.UI.Windowing.AppWindowTitleBar bar = window.TitleBar;
            bar.PreferredTheme = light ? Microsoft.UI.Windowing.TitleBarTheme.Light : Microsoft.UI.Windowing.TitleBarTheme.Dark;
            Windows.UI.Color text = light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
            bar.ButtonForegroundColor = text;
            bar.ButtonHoverForegroundColor = text;
            bar.ButtonPressedForegroundColor = text;
            bar.ButtonInactiveForegroundColor = light ? Windows.UI.Color.FromArgb(0xFF, 0x9A, 0x9A, 0x9A) : Windows.UI.Color.FromArgb(0xFF, 0x80, 0x80, 0x80);
            bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonHoverBackgroundColor = light ? Windows.UI.Color.FromArgb(0x10, 0, 0, 0) : Windows.UI.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF);
            bar.ButtonPressedBackgroundColor = light ? Windows.UI.Color.FromArgb(0x0A, 0, 0, 0) : Windows.UI.Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF);
        }
        catch (Exception)
        {
            // An older Windows without title bar colours: its own stay.
        }
    }
}
