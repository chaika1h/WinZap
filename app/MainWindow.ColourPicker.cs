using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Choosing a colour, as Windows 11's own colour settings do: the choices
/// that aren't one colour (WhatsApp's own, the Windows accent, the chat
/// theme's) as radio rows, each showing the colour it gives now; then a card
/// of square swatches, recent colours first; then Custom color, which opens
/// Windows' colour picker. The chat bubble, the wallpaper, a chat's own theme
/// and the app colour all choose this way. A choice moves the ring and the
/// tick where they are, the page stays as it is.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A choice above the swatches: its setting, its name, what it
    /// means (or ""), and the colour it gives now (null: none to show).</summary>
    private sealed record ColourOption(string Key, string Name, string Detail, Brush? Face);

    /// <summary>Swatches under a title (empty: none).</summary>
    private sealed record ColourGroup(string Title, IReadOnlyList<(uint Rgb, string Name)> Colours);

    /// <summary>A swatch's parts, to ring, tick and grow it where it is.</summary>
    private sealed class SwatchParts
    {
        public required string Key { get; init; }
        public required Button Button { get; init; }
        public required Border Ring { get; init; }
        public required Border Face { get; init; }
        public required FontIcon Tick { get; init; }
        public bool Chosen { get; set; }
        public bool Over { get; set; }
    }

    /// <summary>One picker on a page: what is chosen, and where.</summary>
    private sealed class ColourChoices
    {
        public string Chosen { get; set; } = "";
        public List<SwatchParts> Swatches { get; } = new();
        public List<(string Key, RadioButton Radio)> Options { get; } = new();
        public StackPanel Card { get; set; } = null!;
        public VariableSizedWrapGrid? Recent { get; set; }
        public Action<string> Choose { get; set; } = _ => { };
        public Func<Color, Color> Looks { get; set; } = colour => colour;
    }

    /// <summary>How many colours picked by hand are kept, as Windows keeps.</summary>
    private const int RecentColourCount = 5;

    /// <param name="chosen">The setting now: an option's key or a colour.</param>
    /// <param name="group">Keeps this picker's radio rows apart from another's on the page.</param>
    /// <param name="shown">How a colour looks on screen (a wallpaper's in dark mode).</param>
    /// <param name="customHint">Under Custom color: what happens to a colour picked.</param>
    private StackPanel ColourPicker(
        string chosen,
        string group,
        ColourOption[] options,
        ColourGroup[] groups,
        Action<string> choose,
        Func<Color, Color>? shown = null,
        string? customHint = null)
    {
        var choices = new ColourChoices { Chosen = chosen, Choose = choose, Looks = shown ?? (colour => colour) };
        // No entrance of its own: the page's comes in as one (a second, slower
        // one inside it kept the card drifting up after the page had landed).
        var picker = new StackPanel();
        foreach (ColourOption option in options)
        {
            string key = option.Key;
            Grid row = OptionRow(group, option, Same(chosen, key), () => Pick(choices, key));
            if (row.Children.OfType<RadioButton>().FirstOrDefault() is RadioButton radio)
            {
                choices.Options.Add((key, radio));
            }
            picker.Children.Add(row);
        }

        var card = new StackPanel { Spacing = 4 };
        choices.Card = card;
        // Colours picked by hand, and the one chosen now when the palette
        // hasn't it.
        var known = groups.SelectMany(each => each.Colours).Select(colour => HexText(colour.Rgb)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recent = _settings.RecentColours
            .Where(hex => Parse(hex) is not null && !known.Contains(hex))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (Parse(chosen) is not null && !known.Contains(chosen) && !recent.Contains(chosen, StringComparer.OrdinalIgnoreCase))
        {
            recent.Insert(0, chosen);
        }
        if (recent.Count > 0)
        {
            card.Children.Add(SwatchHeading(Strings.T("Recent colors")));
            choices.Recent = SwatchGrid(choices, recent.Take(RecentColourCount).Select(hex => (Parse(hex)!.Value, hex, hex)));
            card.Children.Add(choices.Recent);
        }
        foreach (ColourGroup each in groups)
        {
            if (each.Title.Length > 0)
            {
                card.Children.Add(SwatchHeading(each.Title));
            }
            card.Children.Add(SwatchGrid(choices, each.Colours.Select(colour => (Hex(colour.Rgb), HexText(colour.Rgb), Strings.T(colour.Name)))));
        }
        card.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(-16, 8, -16, 8),
            Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
        });
        card.Children.Add(CustomColourRow(choices, customHint));
        picker.Children.Add(new Border
        {
            Child = card,
            Margin = new Thickness(0, options.Length > 0 ? 8 : 0, 0, 0),
            Padding = new Thickness(16, 12, 16, 14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
        });
        return picker;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A choice made: the ring and tick move to it, the radio rows
    /// follow, and the setting is told.</summary>
    private static void Pick(ColourChoices choices, string key)
    {
        if (Same(choices.Chosen, key))
        {
            return;
        }
        choices.Chosen = key;
        foreach (SwatchParts swatch in choices.Swatches)
        {
            ShowSwatch(swatch, chosen: Same(swatch.Key, key));
        }
        foreach ((string option, RadioButton radio) in choices.Options)
        {
            radio.IsChecked = Same(option, key);
        }
        choices.Choose(key);
    }

    /// <summary>A radio row (as the other settings' choices), with the colour
    /// the choice gives at its end.</summary>
    private Grid OptionRow(string group, ColourOption option, bool selected, Action choose)
    {
        Grid row = ChoiceRow("colour-" + group, option.Name, option.Detail, selected, choose);
        if (option.Face is Brush face)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = face,
                BorderThickness = new Thickness(1),
                BorderBrush = Res<Brush>("ControlStrokeColorDefaultBrush"),
            };
            Grid.SetColumn(dot, 1);
            row.Children.Add(dot);
        }
        return row;
    }

    private TextBlock SwatchHeading(string text) => new()
    {
        Text = text,
        Style = Res<Style>("BodyStrongTextBlockStyle"),
        Margin = new Thickness(0, 4, 0, 2),
    };

    /// <summary>Swatches, as many to a row as fit; the arrow keys move
    /// between them, Tab past them.</summary>
    private VariableSizedWrapGrid SwatchGrid(ColourChoices choices, IEnumerable<(Color Colour, string Key, string Name)> swatches)
    {
        var grid = new VariableSizedWrapGrid
        {
            Orientation = Orientation.Horizontal,
            ItemWidth = 40,
            ItemHeight = 40,
            Margin = new Thickness(-1, 0, -1, 0),
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
            TabFocusNavigation = KeyboardNavigationMode.Once,
        };
        foreach ((Color colour, string key, string name) in swatches)
        {
            grid.Children.Add(Swatch(choices, choices.Looks(colour), key, name).Button);
        }
        return grid;
    }

    private static readonly TimeSpan SwatchQuick = TimeSpan.FromMilliseconds(Motion.Fast);
    private static readonly Vector3 SwatchRest = new(1, 1, 1);
    private static readonly Vector3 SwatchOver = new(1.1f, 1.1f, 1);
    private static readonly Vector3 SwatchDown = new(0.9f, 0.9f, 1);
    private static readonly Vector3 TickHidden = new(0.4f, 0.4f, 1);

    /// <summary>A colour as Windows shows one to choose: a rounded square
    /// that grows a little under the pointer and gives under a press, ringed
    /// and ticked when it is the one (the ring fading in, the tick popping).</summary>
    private SwatchParts Swatch(ColourChoices choices, Color colour, string key, string name)
    {
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var ring = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            BorderBrush = Res<Brush>("TextFillColorPrimaryBrush"),
            Opacity = 0,
        };
        var face = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(colour),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Edge(colour)),
            CenterPoint = new Vector3(14, 14, 0),
        };
        var tick = new FontIcon
        {
            Glyph = "",
            FontSize = 13,
            Width = 38,
            Height = 38,
            IsHitTestVisible = false,
            Foreground = new SolidColorBrush(Accent.On(colour)),
            Opacity = 0,
            Scale = TickHidden,
            CenterPoint = new Vector3(19, 19, 0),
        };
        var cell = new Grid();
        cell.Children.Add(ring);
        cell.Children.Add(face);
        cell.Children.Add(tick);
        var button = new Button
        {
            Content = cell,
            Width = 38,
            Height = 38,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = none,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Template = BareButton;
        var parts = new SwatchParts { Key = key, Button = button, Ring = ring, Face = face, Tick = tick };
        ShowSwatch(parts, Same(key, choices.Chosen));
        // Animated from here on, not into how it starts (the page would
        // come in with the chosen one's ring fading up).
        ring.OpacityTransition = new ScalarTransition { Duration = SwatchQuick };
        face.ScaleTransition = new Vector3Transition { Duration = SwatchQuick };
        tick.OpacityTransition = new ScalarTransition { Duration = SwatchQuick };
        tick.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Gentle) };
        button.PointerEntered += (_, _) =>
        {
            parts.Over = true;
            ShowSwatch(parts, parts.Chosen);
        };
        void Leave()
        {
            parts.Over = false;
            ShowSwatch(parts, parts.Chosen);
        }
        button.PointerExited += (_, _) => Leave();
        button.PointerCaptureLost += (_, _) => Leave();
        // The button takes the press itself: seen all the same.
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => face.Scale = SwatchDown), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => ShowSwatch(parts, parts.Chosen)), true);
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        Cursors.Clickable(button);
        button.Click += (_, _) => Pick(choices, key);
        choices.Swatches.Add(parts);
        return parts;
    }

    /// <summary>A swatch's button without a button's own look: its content
    /// alone (the swatch draws its ring, hover and press itself). The usual
    /// template's layers and states, made forty times over, held a page of
    /// swatches up as it opened. Keyboard focus and its outline stay.</summary>
    private static ControlTemplate BareButton => _bareButton ??= Xaml.Load<ControlTemplate>(
        "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Button\">"
        + "<ContentPresenter Content=\"{TemplateBinding Content}\" Background=\"{TemplateBinding Background}\""
        + " CornerRadius=\"{TemplateBinding CornerRadius}\" HorizontalContentAlignment=\"Stretch\" VerticalContentAlignment=\"Stretch\"/>"
        + "</ControlTemplate>");

    private static ControlTemplate? _bareButton;

    private static void ShowSwatch(SwatchParts swatch, bool chosen)
    {
        swatch.Chosen = chosen;
        swatch.Ring.Opacity = chosen ? 1 : swatch.Over ? 0.45 : 0;
        swatch.Tick.Opacity = chosen ? 1 : 0;
        swatch.Tick.Scale = chosen ? SwatchRest : TickHidden;
        swatch.Face.Scale = swatch.Over && !chosen ? SwatchOver : SwatchRest;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(swatch.Button, chosen ? Strings.T("Selected") : "");
    }

    /// <summary>A swatch's faint edge, so white shows on a white card and
    /// black on a black one.</summary>
    private static Color Edge(Color colour)
    {
        double luminance = Accent.Luminance(colour);
        return luminance > 0.6 ? Color.FromArgb(0x29, 0, 0, 0)
            : luminance < 0.04 ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x14, 0, 0, 0);
    }

    /// <summary>Custom color: Windows' colour picker, in a dialog, as
    /// Windows' own View colors opens. The colour picked joins the recent
    /// ones, sliding in at their front.</summary>
    private Grid CustomColourRow(ColourChoices choices, string? hint)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = "", FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = Strings.T("Custom color") });
        words.Children.Add(new TextBlock
        {
            Text = hint ?? Strings.T("Any color you like"),
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        var view = new Button { Content = Strings.T("View colors"), VerticalAlignment = VerticalAlignment.Center };
        view.Click += async (_, _) =>
        {
            if (await PickColourAsync(Parse(choices.Chosen) ?? Accent.Current.Base) is Color picked)
            {
                string hex = "#" + ((uint)(picked.R << 16 | picked.G << 8 | picked.B)).ToString("X6");
                RememberColour(hex);
                AddRecentSwatch(choices, hex);
                Pick(choices, hex);
            }
        };
        Grid.SetColumn(view, 2);
        row.Children.Add(view);
        return row;
    }

    /// <summary>A colour picked by hand among the recent ones, at their
    /// front (unless it is on show already): the others make room.</summary>
    private void AddRecentSwatch(ColourChoices choices, string hex)
    {
        if (choices.Swatches.Any(swatch => Same(swatch.Key, hex)) || Parse(hex) is not Color colour)
        {
            return;
        }
        if (choices.Recent is null)
        {
            choices.Recent = SwatchGrid(choices, []);
            choices.Card.Children.Insert(0, choices.Recent);
            choices.Card.Children.Insert(0, SwatchHeading(Strings.T("Recent colors")));
        }
        VariableSizedWrapGrid recent = choices.Recent;
        // Only now: the row came in with the card, its own entrance after.
        recent.ChildrenTransitions ??= new TransitionCollection
        {
            new EntranceThemeTransition { FromHorizontalOffset = -16, FromVerticalOffset = 0 },
            new RepositionThemeTransition(),
        };
        recent.Children.Insert(0, Swatch(choices, choices.Looks(colour), hex, hex).Button);
        while (recent.Children.Count > RecentColourCount)
        {
            UIElement last = recent.Children[^1];
            recent.Children.RemoveAt(recent.Children.Count - 1);
            choices.Swatches.RemoveAll(swatch => ReferenceEquals(swatch.Button, last));
        }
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
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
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

    // --- motion for the theme pages ---------------------------------------------

    /// <summary>A tile that rises a little under the pointer and gives under
    /// a press, as Fluent's cards do.</summary>
    private static void Lift(FrameworkElement tile, float over = 1.035f)
    {
        tile.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        tile.SizeChanged += (_, args) => tile.CenterPoint = new Vector3((float)args.NewSize.Width / 2, (float)args.NewSize.Height / 2, 0);
        var up = new Vector3(over, over, 1);
        var down = new Vector3(0.97f, 0.97f, 1);
        tile.PointerEntered += (_, _) => tile.Scale = up;
        tile.PointerExited += (_, _) => tile.Scale = SwatchRest;
        tile.PointerCaptureLost += (_, _) => tile.Scale = SwatchRest;
        tile.PointerPressed += (_, _) => tile.Scale = down;
        tile.PointerReleased += (_, _) => tile.Scale = up;
    }
}
