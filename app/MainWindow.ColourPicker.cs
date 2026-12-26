using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Choosing a colour, wherever one is (the app's, a bubble's, a wallpaper's, a
/// chat's own): first those that have a name of their own and may be another
/// colour tomorrow (Windows', the chat theme's), then the palette as dots, its
/// soft shades when asked for, those picked by hand, and any other from
/// Windows' own picker. A choice moves the ring to it where it is.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A choice that isn't one colour: its setting, its name, and the
    /// colour it gives now.</summary>
    private sealed record NamedColour(string Key, string Name, Func<Color> Now);

    /// <summary>A colour's parts, to ring and grow it where it is.</summary>
    private sealed class Dot
    {
        public required string Key { get; init; }
        public required Color Colour { get; init; }
        public required Button Button { get; init; }
        public required Border Ring { get; init; }
        public required Border Face { get; init; }
        public bool Chosen { get; set; }
        public bool Over { get; set; }
    }

    /// <summary>How many colours picked by hand are kept, as Windows keeps.</summary>
    private const int RecentColourCount = 5;

    private const double DotSize = 22, DotCell = 32;

    private static readonly TimeSpan DotQuick = TimeSpan.FromMilliseconds(Motion.Fast);
    private static readonly Vector3 DotOver = new(1.12f, 1.12f, 1), DotDown = new(0.9f, 0.9f, 1);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <param name="soft">Shown when asked for, or when one of them is chosen.</param>
    /// <param name="now">The setting: a named one's key or a colour.</param>
    /// <param name="looks">How a colour looks on screen (a wallpaper's in dark).</param>
    /// <param name="first">Before the buttons under the palette.</param>
    private StackPanel ColourPalette(SettingsPage page, NamedColour[] named, (uint Rgb, string Name)[] colours, (uint Rgb, string Name)[] soft,
        Func<string> now, Action<string> choose, Func<Color, Color>? looks = null, Button? first = null)
    {
        var dots = new List<Dot>();
        void Choose(string key)
        {
            if (!Same(now(), key))
            {
                choose(key);
                page.Changed();
            }
        }
        VariableSizedWrapGrid Row()
        {
            return new VariableSizedWrapGrid
            {
                Orientation = Orientation.Horizontal,
                ItemWidth = DotCell,
                ItemHeight = DotCell,
                Margin = new Thickness(-5, 8, 0, 0),
                XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
                TabFocusNavigation = KeyboardNavigationMode.Once,
            };
        }
        void Fill(VariableSizedWrapGrid row, IEnumerable<(Color Colour, string Name)> with)
        {
            foreach ((Color colour, string name) in with)
            {
                Dot dot = MakeDot(colour, name, Choose);
                dots.Add(dot);
                row.Children.Add(dot.Button);
            }
        }

        var chips = new FlowRow();
        foreach (NamedColour one in named)
        {
            var mark = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            var chip = new Chip(one.Name, () => Choose(one.Key), mark);
            chip.View.Margin = new Thickness(0, 0, 0, 5);
            bool began = true;
            page.Follow(() =>
            {
                Color colour = one.Now();
                mark.Background = new SolidColorBrush(colour);
                mark.BorderBrush = new SolidColorBrush(Edge(colour));
                chip.Set(Same(now(), one.Key), still: began);
                began = false;
            });
            chips.Children.Add(chip.View);
        }

        VariableSizedWrapGrid strong = Row(), pale = Row(), own = Row();
        Fill(strong, colours.Select(colour => (Hex(colour.Rgb), Strings.T(colour.Name))));
        HashSet<string> known = colours.Concat(soft).Select(colour => HexText(colour.Rgb)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Button more = null!;
        more = SettingsPage.Word(Strings.T("Soft shades"), ShowSoft);
        void ShowSoft()
        {
            Fill(pale, soft.Select(colour => (Hex(colour.Rgb), Strings.T(colour.Name))));
            pale.Visibility = Visibility.Visible;
            more.Visibility = Visibility.Collapsed;
            page.Ask();
        }
        pale.Visibility = own.Visibility = Visibility.Collapsed;
        if (soft.Length == 0)
        {
            more.Visibility = Visibility.Collapsed;
        }
        else if (soft.Any(colour => Same(HexText(colour.Rgb), now())))
        {
            ShowSoft();
        }
        // Those picked by hand, and the one chosen now when no other has it.
        void Own()
        {
            List<string> wanted = _settings.RecentColours.Prepend(now())
                .Where(hex => Parse(hex) is not null && !known.Contains(hex))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (wanted.SequenceEqual(own.Children.OfType<Button>().Select(button => (string)button.Tag), StringComparer.OrdinalIgnoreCase))
            {
                return;
            }
            dots.RemoveAll(dot => own.Children.Contains(dot.Button));
            own.Children.Clear();
            Fill(own, wanted.Select(hex => (Parse(hex)!.Value, hex)));
            own.Visibility = wanted.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        page.Follow(() =>
        {
            Own();
            foreach (Dot dot in dots)
            {
                Color colour = looks?.Invoke(dot.Colour) ?? dot.Colour;
                dot.Face.Background = new SolidColorBrush(colour);
                dot.Face.BorderBrush = new SolidColorBrush(Edge(colour));
                dot.Chosen = Same(dot.Key, now());
                ShowDot(dot);
            }
        });

        Button any = SettingsPage.Word(Strings.T("Another color…"), async () =>
        {
            if (await PickColourAsync(Parse(now()) ?? Accent.Current.Base) is Color picked)
            {
                string hex = HexText((uint)(picked.R << 16 | picked.G << 8 | picked.B));
                if (!known.Contains(hex))
                {
                    RememberColour(hex);
                }
                Choose(hex);
            }
        });
        var buttons = new FlowRow { Margin = new Thickness(0, 10, 0, 0) };
        foreach (Button? button in new[] { first, more, any })
        {
            if (button is not null)
            {
                buttons.Children.Add(button);
            }
        }
        return new StackPanel { Children = { chips, strong, pale, own, buttons } };
    }

    /// <summary>A colour as a dot that grows a little under the pointer and
    /// gives under a press; ringed when it is the one.</summary>
    private static Dot MakeDot(Color colour, string name, Action<string> choose)
    {
        string key = HexText((uint)(colour.R << 16 | colour.G << 8 | colour.B));
        var ring = new Border
        {
            Width = DotCell - 2,
            Height = DotCell - 2,
            CornerRadius = new CornerRadius((DotCell - 2) / 2),
            BorderThickness = new Thickness(2),
            BorderBrush = Res<Brush>("TextFillColorPrimaryBrush"),
            Opacity = 0,
        };
        var face = new Border
        {
            Width = DotSize,
            Height = DotSize,
            CornerRadius = new CornerRadius(DotSize / 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            CenterPoint = new Vector3((float)DotSize / 2, (float)DotSize / 2, 0),
        };
        var button = new Button
        {
            Content = new Grid { Children = { ring, face } },
            Width = DotCell,
            Height = DotCell,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(DotCell / 2),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Template = BareButton,
            Tag = key,
        };
        var dot = new Dot { Key = key, Colour = colour, Button = button, Ring = ring, Face = face };
        // Animated once it is on screen: the page would come in with the
        // chosen one's ring fading up.
        button.Loaded += (_, _) =>
        {
            ring.OpacityTransition ??= new ScalarTransition { Duration = DotQuick };
            face.ScaleTransition ??= new Vector3Transition { Duration = DotQuick };
        };
        void Over(bool over)
        {
            dot.Over = over;
            ShowDot(dot);
        }
        button.PointerEntered += (_, _) => Over(true);
        button.PointerExited += (_, _) => Over(false);
        button.PointerCaptureLost += (_, _) => Over(false);
        // The button takes the press itself: seen all the same.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => face.Scale = DotDown), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => ShowDot(dot)), true);
        ToolTipService.SetToolTip(button, name);
        AutomationProperties.SetName(button, name);
        Cursors.Clickable(button);
        button.Click += (_, _) => choose(key);
        return dot;
    }

    private static void ShowDot(Dot dot)
    {
        dot.Ring.Opacity = dot.Chosen ? 1 : dot.Over ? 0.4 : 0;
        dot.Face.Scale = dot.Over && !dot.Chosen ? DotOver : Vector3.One;
        AutomationProperties.SetItemStatus(dot.Button, dot.Chosen ? Strings.T("Selected") : "");
    }

    /// <summary>A dot's button without a button's own look: its content
    /// alone (the dot draws its ring, hover and press itself). The usual
    /// template's layers and states, made forty times over, held a page of
    /// them up as it opened. Keyboard focus and its outline stay.</summary>
    private static ControlTemplate BareButton => _bareButton ??= Xaml.Load<ControlTemplate>(
        "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Button\">"
        + "<ContentPresenter Content=\"{TemplateBinding Content}\" Background=\"{TemplateBinding Background}\""
        + " CornerRadius=\"{TemplateBinding CornerRadius}\" HorizontalContentAlignment=\"Stretch\" VerticalContentAlignment=\"Stretch\"/>"
        + "</ControlTemplate>");

    private static ControlTemplate? _bareButton;

    /// <summary>A colour's faint edge, so white shows on a white card and
    /// black on a black one.</summary>
    private static Color Edge(Color colour)
    {
        double luminance = Accent.Luminance(colour);
        return luminance > 0.6 ? Color.FromArgb(0x29, 0, 0, 0)
            : luminance < 0.04 ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x14, 0, 0, 0);
    }

    /// <summary>Windows' colour picker in a dialog: the spectrum and hue,
    /// and under More the colour's numbers and hex.</summary>
    private async Task<Color?> PickColourAsync(Color start)
    {
        var picker = new ColorPicker
        {
            Color = start,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            IsAlphaEnabled = false,
            IsColorSliderVisible = true,
            IsColorPreviewVisible = true,
            IsMoreButtonVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var dialog = new ContentDialog
        {
            Title = Strings.T("Pick a color"),
            Content = new ScrollViewer { Content = picker, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = Strings.T("Done"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Theme.Current,
        };
        if (await HeadedDialog.AskAsync(dialog) != ContentDialogResult.Primary)
        {
            return null;
        }
        Color colour = picker.Color;
        return Color.FromArgb(0xFF, colour.R, colour.G, colour.B);
    }

    /// <summary>A colour picked by hand, first among the recent ones.</summary>
    private void RememberColour(string hex)
    {
        _settings.RecentColours.RemoveAll(each => Same(each, hex));
        _settings.RecentColours.Insert(0, hex);
        if (_settings.RecentColours.Count > RecentColourCount)
        {
            _settings.RecentColours.RemoveRange(RecentColourCount, _settings.RecentColours.Count - RecentColourCount);
        }
        _settings.Save();
    }
}
