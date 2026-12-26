using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WinZap;

/// <summary>
/// The colour of WinZap's buttons, switches, links and selections, the whole
/// window over, as Settings' Appearance page has it: its own green, the
/// Windows accent, the default chat theme's colour, or any colour. And each
/// chat's own: its send button, links and reply bar in its chat theme's
/// colour.
/// </summary>
public sealed partial class MainWindow
{
    private const string AppColourAccent = "accent";
    private const string AppColourChat = "chat";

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
}
