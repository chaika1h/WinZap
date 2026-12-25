using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The other side's microphone: a crossed-out one beside their name, wherever
/// the call shows it, for as long as they have it off. (A group's people have
/// theirs on their tiles.)
/// </summary>
internal sealed partial class CallWindow
{
    private readonly List<FontIcon> _theirMute = new();
    private bool _theyMuted;

    /// <summary>A name with the sign after it; a long one ends in an ellipsis,
    /// the sign beside it whole.</summary>
    private Grid WithMuted(TextBlock words, string name, double size, HorizontalAlignment side, Brush? colour = null)
    {
        var sign = new FontIcon
        {
            Glyph = MicOffGlyph,
            FontSize = size,
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = colour ?? Theme.Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Tip(sign, Strings.F($"{name} is muted"));
        _theirMute.Add(sign);
        var row = new Grid { HorizontalAlignment = side };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(words);
        Grid.SetColumn(sign, 1);
        row.Children.Add(sign);
        return row;
    }

    /// <summary>They turned their microphone off, or on again.</summary>
    public void SetTheirMute(bool muted)
    {
        if (muted == _theyMuted || Ended)
        {
            return;
        }
        _theyMuted = muted;
        foreach (FontIcon sign in _theirMute)
        {
            sign.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
