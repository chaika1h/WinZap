using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>How a call's button looks: as it is, faintly red while the others
/// don't get what it is for (our microphone, our camera), or faintly in the
/// app's colour while they do (our screen, our hand up).</summary>
internal enum KeyLook
{
    Plain,
    Off,
    On,
}

/// <summary>One of the buttons under a call: an icon, and nothing round it
/// until it is pointed at.</summary>
internal sealed class CallKey
{
    /// <summary>As high as it is wide.</summary>
    public const double Size = 46;
    private const double Round = 12;
    private const double Faint = 0.16;

    private readonly Border _tint;
    private readonly PathIcon _icon;

    public Button Button { get; }

    public CallKey(string icon, string tip, Action? press = null, double size = Size, double drawn = 22)
    {
        _icon = FluentIcons.Sign(icon, drawn);
        _icon.HorizontalAlignment = HorizontalAlignment.Center;
        _icon.VerticalAlignment = VerticalAlignment.Center;
        _tint = new Border
        {
            CornerRadius = new CornerRadius(Round),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        Button = PanelTab.Quiet(new Grid { Children = { _tint, _icon } }, size, Round);
        Button.Width = size;
        Button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Button.VerticalContentAlignment = VerticalAlignment.Stretch;
        if (press is not null)
        {
            Button.Click += (_, _) => press();
        }
        Say(Button, tip);
    }

    /// <summary>What it does now: another icon takes the old one's place.</summary>
    public void Show(string icon, string tip, KeyLook look = KeyLook.Plain)
    {
        Motion.Glyph(_icon, icon);
        Say(Button, tip);
        if (look == KeyLook.Plain)
        {
            _tint.Opacity = 0;
            _icon.ClearValue(IconElement.ForegroundProperty);
            return;
        }
        _tint.Background = look == KeyLook.Off ? InfoPieces.Danger : Theme.Brush("AccentFillColorDefaultBrush");
        _tint.Opacity = Faint;
        _icon.Foreground = look == KeyLook.Off ? InfoPieces.Danger : Theme.Brush("AccentTextFillColorPrimaryBrush");
    }

    /// <summary>The narrow button beside one, for choosing the device.</summary>
    public static Button Chooser(string tip, Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase choices)
    {
        Button button = PanelTab.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.ChevronUp, 12, Theme.Brush("TextFillColorSecondaryBrush")), Size, 8);
        button.Width = 22;
        button.Flyout = choices;
        Say(button, tip);
        return button;
    }

    internal static void Say(FrameworkElement element, string tip)
    {
        ToolTipService.SetToolTip(element, tip);
        AutomationProperties.SetName(element, tip);
    }
}

/// <summary>What can be chosen before a call is answered: a round button with
/// its state in words under it, dark while it is off.</summary>
internal sealed class RingChoice
{
    private readonly Border _disc;
    private readonly PathIcon _icon;
    private readonly TextBlock _words;

    public Button Button { get; }

    public RingChoice(string icon, string words, string tip, Action press)
    {
        _icon = FluentIcons.Sign(icon, 20);
        _disc = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            Child = _icon,
        };
        _words = InfoPieces.Words(words, 12);
        _words.HorizontalAlignment = HorizontalAlignment.Center;
        _words.TextAlignment = TextAlignment.Center;
        _words.TextTrimming = TextTrimming.CharacterEllipsis;
        Button = PanelTab.Quiet(new StackPanel { Spacing = 7, Children = { _disc, _words } }, double.NaN, 12);
        Button.Width = 100;
        Button.Padding = new Thickness(2, 6, 2, 6);
        Button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Button.Click += (_, _) => press();
        Show(icon, words, tip, off: false);
    }

    public void Show(string icon, string words, string tip, bool off)
    {
        Motion.Glyph(_icon, icon);
        _words.Text = words;
        CallKey.Say(Button, tip);
        _disc.Background = Theme.Brush(off ? "TextFillColorPrimaryBrush" : "ControlFillColorDefaultBrush");
        _disc.BorderBrush = off ? new SolidColorBrush(Colors.Transparent) : Theme.Brush("CardStrokeColorDefaultBrush");
        if (off)
        {
            _icon.Foreground = Theme.Brush("SolidBackgroundFillColorBaseBrush");
        }
        else
        {
            _icon.ClearValue(IconElement.ForegroundProperty);
        }
    }
}
