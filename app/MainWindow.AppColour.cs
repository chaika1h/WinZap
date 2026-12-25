using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WinZap;

/// <summary>
/// Settings > Chats > App color: the colour of WinZap's buttons, switches,
/// links and selections, the whole window over. WhatsApp's green, the
/// Windows accent, the default chat theme's colour, or any colour. And each
/// chat's own: its send button, links and reply bar in its chat theme's
/// colour.
/// </summary>
public sealed partial class MainWindow
{
    private const string AppColourAccent = "accent";
    private const string AppColourChat = "chat";

    /// <summary>The bubble's choices, grouped as the picker shows them.</summary>
    private static ColourGroup[] BubbleGroups =>
    [
        new(Strings.T("Bold colors"), BoldColours),
        new(Strings.T("Soft colors"), SoftColours),
    ];

    /// <summary>The bubble's choices that aren't one colour.</summary>
    private ColourOption[] BubbleOptions() =>
    [
        new("", Strings.T("Default"), Strings.T("WhatsApp's own colors"), MessageItem.WhatsAppOwnBrush),
        new(AccentBubble, Strings.T("Windows accent"), Strings.T("Follows the color set in Windows"), new SolidColorBrush(WindowsAccent())),
    ];

    /// <summary>Windows' own seven accent shades.</summary>
    private Accent.Palette WindowsPalette()
    {
        try
        {
            Color Shade(UIColorType type) => _uiSettings.GetColorValue(type);
            return new Accent.Palette(
                Shade(UIColorType.Accent),
                Shade(UIColorType.AccentLight1), Shade(UIColorType.AccentLight2), Shade(UIColorType.AccentLight3),
                Shade(UIColorType.AccentDark1), Shade(UIColorType.AccentDark2), Shade(UIColorType.AccentDark3));
        }
        catch (Exception)
        {
            return Accent.From(Hex(0x0078D4));
        }
    }

    /// <summary>The accent a bubble setting gives: WhatsApp's own none (the
    /// app's).</summary>
    private Accent.Palette? PaletteForBubble(string setting) =>
        setting == AccentBubble ? WindowsPalette()
        : Parse(setting) is Color colour ? PaletteFor(colour)
        : null;

    /// <summary>A colour's shades: a soft (pale) one's soft too, so a soft
    /// chat colour's accent looks its kin (its bold partner's, as it was,
    /// looked another colour beside it). Classic among them: its own soft
    /// green, not WhatsApp's, which the green beside it already gives.
    /// WhatsApp's own green gives WhatsApp's.</summary>
    private static Accent.Palette PaletteFor(Color colour) =>
        colour == Accent.WhatsApp.Base ? Accent.WhatsApp
        : Accent.IsPale(colour) ? Accent.Soft(colour)
        : Accent.From(colour);

    /// <summary>The app's accent as the setting asks now.</summary>
    private Accent.Palette AppPalette() => _settings.AppColour switch
    {
        AppColourAccent => WindowsPalette(),
        AppColourChat => PaletteForBubble(_settings.ChatBubble) ?? Accent.WhatsApp,
        _ => Parse(_settings.AppColour) is Color colour ? PaletteFor(colour) : Accent.WhatsApp,
    };

    /// <summary>The app's accent as the setting asks, if it changed: gliding
    /// over from the old colours when asked.</summary>
    private void ApplyAppColour(bool animate = false)
    {
        Accent.Palette palette = AppPalette();
        if (palette == Accent.Target)
        {
            return;
        }
        if (animate)
        {
            Accent.Glide(palette);
        }
        else
        {
            Accent.Apply(palette);
        }
    }

    /// <summary>The default chat theme's colour changed: the app follows it
    /// when set to.</summary>
    private void FollowChatTheme()
    {
        if (_settings.AppColour == AppColourChat)
        {
            ApplyAppColour(animate: true);
        }
    }

    /// <summary>The open chat's own accent, from its chat theme.</summary>
    private void ApplyChatAccent()
    {
        string bubble = _open is ChatItem chat && _settings.ChatThemes.TryGetValue(chat.Id, out ChatThemeOverride? custom)
            ? custom.Bubble
            : _settings.ChatBubble;
        MessageItem.OpenChat = _open?.Id ?? "";
        ChatAccent.Set(PaletteForBubble(bubble));
    }

    private string AppColourLabel() => _settings.AppColour switch
    {
        AppColourAccent => Strings.T("Windows accent"),
        AppColourChat => Strings.T("Match chat theme"),
        "" => Strings.T("WhatsApp green"),
        _ => Strings.T("Custom"),
    };

    // --- the page -------------------------------------------------------------

    private void BuildAppColourPage(StackPanel body)
    {
        _settingsLive = true;
        body.Spacing = 0;
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("The color of buttons, switches, links and selections in WinZap. A chat with its own theme keeps its own color."),
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Margin = new Thickness(12, 4, 12, 12),
        });
        body.Children.Add(AccentSample());
        body.Children.Add(PrivacyHeading(Strings.T("Color")));
        Accent.Palette chat = PaletteForBubble(_settings.ChatBubble) ?? Accent.WhatsApp;
        ColourOption[] options =
        [
            new("", Strings.T("WhatsApp green"), Strings.T("WhatsApp's own"), new SolidColorBrush(Accent.WhatsApp.Fill(Theme.Current))),
            new(AppColourAccent, Strings.T("Windows accent"), Strings.T("Follows the color set in Windows"), new SolidColorBrush(WindowsPalette().Fill(Theme.Current))),
            new(AppColourChat, Strings.T("Match chat theme"), Strings.T("Follows your default chat theme"), new SolidColorBrush(chat.Fill(Theme.Current))),
        ];
        body.Children.Add(ColourPicker(_settings.AppColour, "app", options, BubbleGroups, key =>
        {
            _settings.AppColour = key;
            _settings.Save();
            ApplyAppColour(animate: true);
        }, customHint: Strings.T("Its shades are adjusted so text on it stays easy to read.")));
    }

    /// <summary>What the colour shows on: a button, a switch, a box ticked,
    /// a choice made, a link and progress, as WinUI draws them.</summary>
    private Border AccentSample()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new Button { Content = Strings.T("Send"), Style = Res<Style>("AccentButtonStyle"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new ToggleSwitch { IsOn = true, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new RadioButton { IsChecked = true, MinWidth = 0, GroupName = "accent-sample", VerticalAlignment = VerticalAlignment.Center });
        var sample = new StackPanel { Spacing = 10 };
        sample.Children.Add(row);
        var bottom = new Grid { ColumnSpacing = 16 };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.Children.Add(new TextBlock
        {
            Text = Strings.T("A link"),
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var progress = new ProgressBar { Value = 64, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(progress, 1);
        bottom.Children.Add(progress);
        sample.Children.Add(bottom);
        return new Border
        {
            Child = sample,
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(16, 12, 16, 14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
        };
    }
}
