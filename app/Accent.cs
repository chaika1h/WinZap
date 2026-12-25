using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinZap;

/// <summary>
/// WinZap's accent (Settings > Chats > App colour): WhatsApp's green by
/// default, or the Windows accent, the chat theme's colour, or any colour.
/// WinUI colours its buttons, switches, links and selections from seven
/// shades of one colour; a colour chosen here gets its seven, readable
/// under white text in light mode and black text in dark, and every brush
/// WinUI made from the old ones takes the new ones in place, in both themes,
/// so nothing needs making again.
/// </summary>
internal static class Accent
{
    /// <summary>The seven shades, as WinUI names them.</summary>
    public readonly record struct Palette(Color Base, Color Light1, Color Light2, Color Light3, Color Dark1, Color Dark2, Color Dark3)
    {
        /// <summary>What an accent button is filled with in a theme.</summary>
        public Color Fill(ElementTheme theme) => theme == ElementTheme.Light ? Dark1 : Light2;

        /// <summary>Accent text (links, names) in a theme.</summary>
        public Color Text(ElementTheme theme) => theme == ElementTheme.Light ? Dark2 : Light3;

        public Color this[Shade shade] => shade switch
        {
            Shade.Light1 => Light1,
            Shade.Light2 => Light2,
            Shade.Light3 => Light3,
            Shade.Dark1 => Dark1,
            Shade.Dark2 => Dark2,
            Shade.Dark3 => Dark3,
            _ => Base,
        };
    }

    public enum Shade { Base, Light1, Light2, Light3, Dark1, Dark2, Dark3 }

    /// <summary>WhatsApp's own, as App.xaml sets them: its green, #21C063 on
    /// dark, #1DAA61 and #1B8755 for text on light.</summary>
    public static readonly Palette WhatsApp = new(
        Rgb(0x1DAA61), Rgb(0x21C063), Rgb(0x21C063), Rgb(0x21C063), Rgb(0x1DAA61), Rgb(0x1B8755), Rgb(0x15603E));

    /// <summary>The accent on screen.</summary>
    public static Palette Current { get; private set; } = WhatsApp;

    /// <summary>After the accent changed.</summary>
    public static event Action? Changed;

    public static Color Rgb(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // --- the shades of a colour ---------------------------------------------------

    /// <summary>A colour's seven shades: its hue, at lightnesses that keep
    /// text readable on and in it. A colour already fit for a part is used
    /// as it is.</summary>
    public static Palette From(Color colour) => From(colour, AtLuminance);

    /// <summary>A pale colour's seven shades, soft as it is (a soft bubble
    /// colour's): its hue, its colourfulness only as much stronger as it
    /// takes to show at a button's depth (in OKLCH, 2.5 times its chroma, at
    /// most 0.15), so the accent looks its kin: not its bold partner, nor a
    /// neon of its hue, as the same hue at full strength would be.</summary>
    public static Palette Soft(Color pale) => From(pale, SoftAt);

    /// <summary>Too pale to be an accent as it is: a soft colour's.</summary>
    public static bool IsPale(Color colour) => Luminance(colour) > 0.45;

    private static Palette From(Color colour, Func<Color, double, Color> at)
    {
        double y = Luminance(colour);
        Color Within(double min, double max) => y < min ? at(colour, min) : y > max ? at(colour, max) : colour;
        // Under white text (light mode's buttons): at least 3.6 to 1.
        Color dark1 = Within(0.07, 0.24);
        double y1 = Luminance(dark1);
        // Text on light backgrounds: at least 5 to 1.
        Color dark2 = at(colour, Math.Clamp(y1 * 0.62, 0.035, 0.15));
        Color dark3 = at(colour, Math.Clamp(y1 * 0.36, 0.02, 0.08));
        // Under black text (dark mode's buttons): at least 7 to 1.
        Color light2 = Within(0.30, 0.55);
        double y2 = Luminance(light2);
        // Text on dark backgrounds, lighter still.
        Color light3 = at(colour, Math.Clamp(y2 * 1.45, 0.42, 0.72));
        Color light1 = at(colour, Math.Clamp((Math.Clamp(y, 0.12, 0.5) + y2) / 2, 0.18, y2));
        Color middle = Within(0.06, 0.45);
        return new Palette(middle, light1, light2, light3, dark1, dark2, dark3);
    }

    // --- soft shades (OKLCH) -------------------------------------------------------

    /// <summary>A pale colour's hue, at the lightness that gives this
    /// luminance, with the chroma <see cref="Soft"/> gives it.</summary>
    private static Color SoftAt(Color pale, double target)
    {
        (_, double a, double b) = OkLab(pale);
        double chroma = Math.Min(Math.Sqrt(a * a + b * b) * 2.5, 0.15);
        double hue = Math.Atan2(b, a);
        double low = 0, high = 1;
        for (int i = 0; i < 24; i++)
        {
            double middle = (low + high) / 2;
            if (Luminance(OkLch(middle, chroma, hue)) < target)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }
        return OkLch((low + high) / 2, chroma, hue);
    }

    private static double ToLinear(byte channel)
    {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    /// <summary>A colour in OKLab (Björn Ottosson's): lightness, and its
    /// green-red and blue-yellow axes.</summary>
    private static (double L, double A, double B) OkLab(Color colour)
    {
        double r = ToLinear(colour.R), g = ToLinear(colour.G), b = ToLinear(colour.B);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    /// <summary>Linear sRGB of an OKLCH colour; outside 0 to 1 where sRGB
    /// can't show it.</summary>
    private static (double R, double G, double B) LinearRgb(double lightness, double chroma, double hue)
    {
        double a = chroma * Math.Cos(hue), b = chroma * Math.Sin(hue);
        double l = lightness + 0.3963377774 * a + 0.2158037573 * b;
        double m = lightness - 0.1055613458 * a - 0.0638541728 * b;
        double s = lightness - 0.0894841775 * a - 1.2914855480 * b;
        l *= l * l;
        m *= m * m;
        s *= s * s;
        return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
            -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
            -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    /// <summary>An OKLCH colour in sRGB, its chroma lessened until sRGB
    /// can show it (its hue and lightness kept).</summary>
    private static Color OkLch(double lightness, double chroma, double hue)
    {
        static bool Fits((double R, double G, double B) rgb) =>
            rgb.R is >= -1e-4 and <= 1 + 1e-4 && rgb.G is >= -1e-4 and <= 1 + 1e-4 && rgb.B is >= -1e-4 and <= 1 + 1e-4;
        static byte Encode(double value)
        {
            value = Math.Clamp(value, 0, 1);
            return (byte)Math.Round(255 * (value <= 0.0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055));
        }
        (double R, double G, double B) rgb = LinearRgb(lightness, chroma, hue);
        if (!Fits(rgb))
        {
            double low = 0, high = chroma;
            for (int i = 0; i < 20; i++)
            {
                double middle = (low + high) / 2;
                if (Fits(LinearRgb(lightness, middle, hue)))
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }
            rgb = LinearRgb(lightness, low, hue);
        }
        return Color.FromArgb(0xFF, Encode(rgb.R), Encode(rgb.G), Encode(rgb.B));
    }

    /// <summary>Relative luminance (WCAG): 0 black, 1 white.</summary>
    public static double Luminance(Color colour)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(colour.R) + 0.7152 * Linear(colour.G) + 0.0722 * Linear(colour.B);
    }

    /// <summary>The colour's hue and saturation at the lightness that gives
    /// it this luminance (luminance only grows with lightness).</summary>
    public static Color AtLuminance(Color colour, double target)
    {
        (double hue, double saturation, _) = Hsl(colour);
        double low = 0, high = 1;
        for (int i = 0; i < 24; i++)
        {
            double middle = (low + high) / 2;
            if (Luminance(FromHsl(hue, saturation, middle)) < target)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }
        return FromHsl(hue, saturation, (low + high) / 2);
    }

    internal static (double Hue, double Saturation, double Lightness) Hsl(Color colour)
    {
        double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double lightness = (max + min) / 2;
        if (max - min < 1e-9)
        {
            return (0, 0, lightness);
        }
        double delta = max - min;
        double saturation = lightness > 0.5 ? delta / (2 - max - min) : delta / (max + min);
        double hue = max == r ? (g - b) / delta + (g < b ? 6 : 0)
            : max == g ? (b - r) / delta + 2
            : (r - g) / delta + 4;
        return (hue / 6, saturation, lightness);
    }

    internal static Color FromHsl(double hue, double saturation, double lightness)
    {
        if (saturation < 1e-9)
        {
            byte grey = Byte(lightness);
            return Color.FromArgb(0xFF, grey, grey, grey);
        }
        double q = lightness < 0.5 ? lightness * (1 + saturation) : lightness + saturation - lightness * saturation;
        double p = 2 * lightness - q;
        static double Part(double p, double q, double t)
        {
            t = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t
                : t < 0.5 ? q
                : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6
                : p;
        }
        return Color.FromArgb(0xFF, Byte(Part(p, q, hue + 1.0 / 3)), Byte(Part(p, q, hue)), Byte(Part(p, q, hue - 1.0 / 3)));
    }

    private static byte Byte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);

    /// <summary>Black or white, whichever reads better on a colour.</summary>
    public static Color On(Color colour) =>
        Luminance(colour) > 0.36 ? Color.FromArgb(0xE4, 0, 0, 0) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);

    // --- painting WinUI's brushes -------------------------------------------------

    /// <summary>WinUI's brushes made from the accent, with the shade each
    /// takes in light and in dark (from WinUI's own theme resources).</summary>
    private static readonly (string Key, Shade Light, Shade Dark)[] Brushes =
    [
        ("AccentFillColorDefaultBrush", Shade.Dark1, Shade.Light2),
        ("AccentFillColorSecondaryBrush", Shade.Dark1, Shade.Light2),
        ("AccentFillColorTertiaryBrush", Shade.Dark1, Shade.Light2),
        ("AccentTextFillColorPrimaryBrush", Shade.Dark2, Shade.Light3),
        ("AccentTextFillColorSecondaryBrush", Shade.Dark3, Shade.Light3),
        ("AccentTextFillColorTertiaryBrush", Shade.Dark1, Shade.Light2),
        ("AccentFillColorSelectedTextBackgroundBrush", Shade.Base, Shade.Base),
        ("SystemFillColorAttentionBrush", Shade.Base, Shade.Light2),
        ("AccentAAFillColorDefaultBrush", Shade.Dark1, Shade.Light2),
        ("AccentAAFillColorSecondaryBrush", Shade.Dark2, Shade.Light3),
        ("AccentAAFillColorTertiaryBrush", Shade.Base, Shade.Light1),
        ("TextControlElevationBorderFocusedBrush", Shade.Dark1, Shade.Light2),
        ("AccentAcrylicBackgroundFillColorDefaultBrush", Shade.Light3, Shade.Dark1),
        ("AccentAcrylicInAppFillColorDefaultBrush", Shade.Light3, Shade.Dark1),
        ("AccentAcrylicBackgroundFillColorBaseBrush", Shade.Light3, Shade.Dark2),
        ("AccentAcrylicInAppFillColorBaseBrush", Shade.Light3, Shade.Dark2),
        ("SystemControlBackgroundAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlDisabledAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlForegroundAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltAccentBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltListAccentHighBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltListAccentLowBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightAltListAccentMediumBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentHighBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentLowBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentMediumBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentVeryHighBrush", Shade.Base, Shade.Base),
        ("SystemControlHighlightListAccentMediumLowBrush", Shade.Base, Shade.Base),
        ("SystemControlHyperlinkTextBrush", Shade.Base, Shade.Base),
        ("ContentDialogBorderThemeBrush", Shade.Base, Shade.Base),
    ];

    /// <summary>The brushes' keys, for the theme probes.</summary>
    public static IEnumerable<string> Keys => Brushes.Select(brush => brush.Key);

    /// <summary>The accent from now on, everywhere.</summary>
    public static void Apply(Palette palette)
    {
        StopGlide();
        bool changed = palette != Current;
        Current = palette;
        Paint();
        if (changed)
        {
            Theme.Refresh();
            Changed?.Invoke();
        }
    }

    /// <summary>The accent's shades into the app's resources (for what is
    /// made from now on) and into every brush WinUI made from them, in both
    /// themes. Again after a theme change: harmless, and WinUI may have
    /// read its own from its resources meanwhile.</summary>
    public static void Paint()
    {
        if (Application.Current?.Resources is not ResourceDictionary resources)
        {
            return;
        }
        Palette palette = Current;
        // Mid-glide shades stay out of the resources: only where it ends.
        if (_written != palette && !_gliding)
        {
            _written = palette;
            Write(resources, palette);
        }
        foreach (ElementTheme theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            foreach ((string key, Shade light, Shade dark) in Brushes)
            {
                Color colour = palette[theme == ElementTheme.Light ? light : dark];
                foreach (Brush brush in Theme.Instances(key, theme))
                {
                    switch (brush)
                    {
                        case SolidColorBrush solid:
                            solid.Color = colour;
                            break;
                        case AcrylicBrush acrylic:
                            acrylic.TintColor = colour;
                            acrylic.FallbackColor = colour;
                            break;
                        case LinearGradientBrush gradient when gradient.GradientStops.Count > 0:
                            // A box's line when it has the focus: the accent first, the
                            // control's stroke after it.
                            gradient.GradientStops[0].Color = colour;
                            break;
                    }
                }
            }
        }
    }

    /// <summary>The shades last put in the app's resources.</summary>
    private static Palette? _written;

    // --- from one accent to another -------------------------------------------------

    /// <summary>How long the colours take to go over to the new ones.</summary>
    private static readonly TimeSpan GlideTime = TimeSpan.FromMilliseconds(280);

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static bool _gliding;
    private static Palette _glideFrom, _glideTo;
    private static TimeSpan _glideStart;

    /// <summary>The accent being gone to, or the one on screen.</summary>
    public static Palette Target => _gliding ? _glideTo : Current;

    /// <summary>To another accent over a moment: every brush in it goes
    /// over to the new colours frame by frame, from wherever they are now,
    /// as Fluent's controls change colour. (A picture of the window laid
    /// over the change, as the theme switch does, showed its see-through
    /// layers twice for a moment, the window flashing brighter.)</summary>
    public static void Glide(Palette palette)
    {
        if (palette == Target)
        {
            return;
        }
        _glideFrom = Current;
        _glideTo = palette;
        _glideStart = Clock.Elapsed;
        if (!_gliding)
        {
            _gliding = true;
            CompositionTarget.Rendering += GlideStep;
        }
    }

    private static void GlideStep(object? sender, object e)
    {
        double t = Math.Clamp((Clock.Elapsed - _glideStart) / GlideTime, 0, 1);
        if (t >= 1)
        {
            // There: as if set at once (the resources written, too).
            Apply(_glideTo);
            return;
        }
        double eased = 1 - Math.Pow(1 - t, 3);
        Current = Mix(_glideFrom, _glideTo, eased);
        // Every brush of the accent's, the open chat's and code's own.
        Theme.Refresh();
    }

    private static void StopGlide()
    {
        if (_gliding)
        {
            _gliding = false;
            CompositionTarget.Rendering -= GlideStep;
        }
    }

    private static Palette Mix(Palette from, Palette to, double t) => new(
        Mix(from.Base, to.Base, t), Mix(from.Light1, to.Light1, t), Mix(from.Light2, to.Light2, t), Mix(from.Light3, to.Light3, t),
        Mix(from.Dark1, to.Dark1, t), Mix(from.Dark2, to.Dark2, t), Mix(from.Dark3, to.Dark3, t));

    internal static Color Mix(Color from, Color to, double t)
    {
        static byte Part(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromArgb(Part(from.A, to.A, t), Part(from.R, to.R, t), Part(from.G, to.G, t), Part(from.B, to.B, t));
    }

    private static void Write(ResourceDictionary resources, Palette palette)
    {
        resources["SystemAccentColor"] = palette.Base;
        resources["SystemAccentColorLight1"] = palette.Light1;
        resources["SystemAccentColorLight2"] = palette.Light2;
        resources["SystemAccentColorLight3"] = palette.Light3;
        resources["SystemAccentColorDark1"] = palette.Dark1;
        resources["SystemAccentColorDark2"] = palette.Dark2;
        resources["SystemAccentColorDark3"] = palette.Dark3;
    }
}

/// <summary>The open chat's paper, for what is cut out of a picture on it (a
/// round video's play button); behind a photo or the plain window, the
/// window's own ground.</summary>
internal static class ChatPaper
{
    public static readonly SolidColorBrush Fill = new(Microsoft.UI.Colors.White);

    public static void Set(Color? paper) =>
        Fill.Color = paper ?? (Theme.Brush("SolidBackgroundFillColorBaseBrush") as SolidColorBrush)?.Color ?? Fill.Color;
}

/// <summary>
/// The open chat's own accent: its chat theme's colour on its send button,
/// its links, quotes and reply bar, the unread pill and the scroll-down
/// badge. WinZap's brushes, given once and recoloured as chats open, the
/// theme or the accent change.
/// </summary>
internal static class ChatAccent
{
    public static readonly SolidColorBrush Fill = new(Accent.WhatsApp.Light2);
    public static readonly SolidColorBrush FillHover = new(Accent.WhatsApp.Light2) { Opacity = 0.9 };
    public static readonly SolidColorBrush FillPressed = new(Accent.WhatsApp.Light2) { Opacity = 0.8 };
    public static readonly SolidColorBrush Text = new(Accent.WhatsApp.Light3);
    /// <summary>The composer's selected words: the chat's colour, faint
    /// enough to read the words through.</summary>
    public static readonly SolidColorBrush Selection = new(Accent.WhatsApp.Base);

    /// <summary>The palette in use: null, the app's accent.</summary>
    private static Accent.Palette? _palette;

    public static Accent.Palette Palette => _palette ?? Accent.Current;

    public static void Set(Accent.Palette? palette)
    {
        _palette = palette;
        Repaint();
    }

    /// <summary>The colours again for the theme on screen.</summary>
    public static void Repaint()
    {
        Accent.Palette palette = Palette;
        ElementTheme theme = Theme.Current;
        Fill.Color = FillHover.Color = FillPressed.Color = palette.Fill(theme);
        Text.Color = palette.Text(theme);
        Selection.Color = palette.Base;
    }
}

/// <summary>The accent's pale ground in the app's small drawings (an empty
/// list, New community, the calls' start): a little of the accent in white,
/// in either theme, for the dark lines drawn on it.</summary>
internal static class AccentTint
{
    private static SolidColorBrush? _fill;

    /// <summary>One brush, in the accent of the moment.</summary>
    public static SolidColorBrush Fill
    {
        get
        {
            if (_fill is null)
            {
                _fill = new SolidColorBrush();
                Repaint();
            }
            return _fill;
        }
    }

    private static SolidColorBrush? _row;

    /// <summary>Behind a row that is picked: hardly more than a breath of the
    /// accent, over whatever the row lies on.</summary>
    public static SolidColorBrush Row
    {
        get
        {
            if (_row is null)
            {
                _row = new SolidColorBrush();
                Repaint();
            }
            return _row;
        }
    }

    /// <summary>How many shades of the accent say how much there was.</summary>
    public const int HeatLevels = 3;

    /// <summary>How strong each is, of 255: text in the theme's own colour is
    /// read on all of them.</summary>
    private static readonly byte[] HeatLight = [0x14, 0x2E, 0x52], HeatDark = [0x1F, 0x38, 0x54];

    private static SolidColorBrush[]? _heat;

    /// <summary>Behind a day in the calendar: 1 for a little said on it, up
    /// to <see cref="HeatLevels"/>.</summary>
    public static SolidColorBrush Heat(int level)
    {
        if (_heat is null)
        {
            _heat = [new(), new(), new()];
            Repaint();
        }
        return _heat[level - 1];
    }

    private static SolidColorBrush? _found;

    /// <summary>Behind a word that was searched for, in a text.</summary>
    public static SolidColorBrush Found
    {
        get
        {
            if (_found is null)
            {
                _found = new SolidColorBrush();
                Repaint();
            }
            return _found;
        }
    }

    /// <summary>The colours again, with the theme's or the accent's change
    /// (at each step of the way from one accent to another, too).</summary>
    public static void Repaint()
    {
        Windows.UI.Color accent = Accent.Current.Fill(Theme.Current);
        bool light = Theme.Current == ElementTheme.Light;
        Windows.UI.Color Faint(byte alpha) => Windows.UI.Color.FromArgb(alpha, accent.R, accent.G, accent.B);
        if (_fill is not null)
        {
            _fill.Color = Accent.Mix(Microsoft.UI.Colors.White, accent, 0.2);
        }
        if (_row is not null)
        {
            _row.Color = Faint(light ? (byte)0x12 : (byte)0x1A);
        }
        if (_found is not null)
        {
            _found.Color = Faint(light ? (byte)0x1C : (byte)0x30);
        }
        for (int level = 0; _heat is not null && level < HeatLevels; level++)
        {
            _heat[level].Color = Faint((light ? HeatLight : HeatDark)[level]);
        }
    }
}
