using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The emoji panel's search box, the same on its three tabs: a soft field
/// with a magnifier in it whose edge brightens while it is typed in (no
/// line in the accent under it: the one line in colour is the picked
/// tab's), and a cross to empty it once there is something to.
/// </summary>
internal static class PanelSearch
{
    /// <summary>The panel's own faint colours: they lie on its acrylic, where
    /// WinUI's field and card colours are too strong or not seen at all.</summary>
    public static readonly SolidColorBrush Ground = Theme.Paired(Tone(0x0A, 0), Tone(0x0D, 0xFF));
    public static readonly SolidColorBrush Line = Theme.Paired(Tone(0x14, 0), Tone(0x14, 0xFF));
    public static readonly SolidColorBrush Edge = Theme.Paired(Tone(0x73, 0), Tone(0x61, 0xFF));
    /// <summary>Behind the panel's own tabs, along its bottom.</summary>
    public static readonly SolidColorBrush Foot = Theme.Paired(Tone(0x08, 0), Tone(0x24, 0));
    private static readonly SolidColorBrush TypedIn = Theme.Paired(Tone(0xFF, 0xFF), Tone(0xFF, 0x1F));

    private static Windows.UI.Color Tone(byte alpha, byte grey) => Windows.UI.Color.FromArgb(alpha, grey, grey, grey);

    /// <summary>A text box without its own frame, for a field that is the
    /// frame, and without the cross that shows only while it is typed in.</summary>
    public static void Bare(TextBox box)
    {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (string key in new[]
        {
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
        })
        {
            box.Resources[key] = clear;
        }
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        box.BorderThickness = new Thickness(0);
        box.Background = clear;
        void NoOwnCross()
        {
            if (Descendant<Button>(box) is { } own)
            {
                own.MinWidth = 0;
                own.Width = 0;
                own.Opacity = 0;
                own.IsHitTestVisible = false;
                own.IsTabStop = false;
            }
        }
        box.Loaded += (_, _) => NoOwnCross();
        box.GotFocus += (_, _) => NoOwnCross();
    }

    /// <summary>A field's ground and edge, as it is typed in and as not.</summary>
    public static void Light(Border field, bool typedIn)
    {
        field.Background = typedIn ? TypedIn : Ground;
        field.BorderBrush = typedIn ? Edge : Line;
    }

    /// <param name="last">What else is in it, at its end (a filter's button).</param>
    /// <param name="first">In the magnifier's place, for what isn't a search.</param>
    /// <param name="cleared">What its cross does and is called, when that is
    /// more than emptying it.</param>
    /// <param name="empties">Whether it has one.</param>
    public static Border Field(TextBox box, FrameworkElement? last = null, FrameworkElement? first = null, (string Name, Action Do)? cleared = null,
        bool empties = true)
    {
        Bare(box);
        box.MinHeight = 34;
        box.FontSize = 14;
        box.Padding = new Thickness(0, 6, 4, 6);
        box.VerticalAlignment = VerticalAlignment.Center;
        box.VerticalContentAlignment = VerticalAlignment.Center;

        string clears = cleared?.Name ?? Strings.T(first is null ? "Clear search" : "Clear");
        first ??= PanelIcons.Make(PanelIcons.Magnifier, 17, 1.8, out _);
        first.Margin = new Thickness(10, 0, 10, 0);
        first.IsHitTestVisible = false;

        Button cross = PanelTab.Quiet(PanelIcons.Make(PanelIcons.Cross, 15, 2, out _), 28, 5);
        cross.Width = 28;
        cross.Margin = new Thickness(0, 0, 3, 0);
        cross.IsTabStop = false;
        ToolTipService.SetToolTip(cross, clears);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cross, clears);
        cross.Click += (_, _) =>
        {
            if (cleared is { } other)
            {
                other.Do();
                return;
            }
            box.Text = "";
            box.Focus(FocusState.Programmatic);
        };
        void Crossed() => cross.Visibility = empties && box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Crossed();
        box.TextChanged += (_, _) => Crossed();

        var inside = new Grid();
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(box, 1);
        Grid.SetColumn(cross, 2);
        inside.Children.Add(first);
        inside.Children.Add(box);
        inside.Children.Add(cross);
        if (last is not null)
        {
            inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(last, 3);
            inside.Children.Add(last);
        }
        var field = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Background = Ground,
            BorderBrush = Line,
            Child = inside,
        };
        box.GotFocus += (_, _) => Light(field, typedIn: true);
        box.LostFocus += (_, _) => Light(field, typedIn: false);
        return field;
    }
}
