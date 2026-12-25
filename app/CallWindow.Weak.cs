using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Why a video call looks poor, on a small label at the top while it does:
/// whose connection is weak, as far as it can be known, or that this computer
/// is too slow. What is told, and when, is the engine's
/// (core/src/engine/call_health.rs). In a voice call, the same label says that
/// they were asked for video.
/// </summary>
internal sealed partial class CallWindow
{
    private const string WeakGlyph = "\uEC37";
    private const string SlowGlyph = "\uE977";
    private const string AskedGlyph = "\uE714";
    private const double WeakEdge = 12;

    private Border _weak = null!;
    private readonly FontIcon _weakIcon = new() { FontSize = 14, Foreground = new SolidColorBrush(Colors.White) };
    private readonly TextBlock _weakText = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.White) };
    private string _weakWhy = "";

    /// <summary>The label, as the name's under the picture: dark and
    /// see-through, to be read over anything.</summary>
    private Border WeakLabel()
    {
        _weakText.Style = Style("CaptionTextBlockStyle");
        AutomationProperties.SetLiveSetting(_weakText, AutomationLiveSetting.Polite);
        var body = new Grid { ColumnSpacing = 8 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(_weakIcon);
        Grid.SetColumn(_weakText, 1);
        body.Children.Add(_weakText);
        _weak = new Border
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(WeakEdge),
            Padding = new Thickness(10, 6, 12, 7),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
            IsHitTestVisible = false,
            Child = body,
        };
        // A notice has the same place: the label goes under it meanwhile.
        _notice.SizeChanged += (_, _) =>
            _weak.Margin = new Thickness(WeakEdge, _notice.ActualHeight > 1 ? _notice.ActualHeight + WeakEdge + 8 : WeakEdge, WeakEdge, WeakEdge);
        return _weak;
    }

    /// <summary>Why the call looks poor now, as the engine names it; "asked"
    /// while they are asked for video; empty for neither.</summary>
    public void SetWeak(string why)
    {
        if (why == _weakWhy)
        {
            return;
        }
        _weakWhy = why;
        string text = why switch
        {
            "ours" => Strings.T("Your connection is weak"),
            "between" => Strings.T("The connection is weak"),
            "theirs" => Strings.T("The other side's connection may be weak"),
            "computer" => Strings.T("This computer can't keep up, so your video is smaller"),
            "asked" => Strings.T("Asking to switch to video…"),
            _ => "",
        };
        if (text.Length == 0)
        {
            Motion.Leave(_weak);
            return;
        }
        _weakIcon.Glyph = why switch { "computer" => SlowGlyph, "asked" => AskedGlyph, _ => WeakGlyph };
        _weakText.Text = text;
        if (_weak.Visibility != Visibility.Visible || Motion.Leaving(_weak))
        {
            Motion.Cancel(_weak);
            _weak.Visibility = Visibility.Visible;
            Motion.SlideUp(_weak);
        }
    }
}
