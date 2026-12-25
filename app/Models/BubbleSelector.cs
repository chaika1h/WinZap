using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>Our own bubbles on the right, everyone else's on the left;
/// stickers without a bubble.</summary>
public sealed partial class BubbleSelector : DataTemplateSelector
{
    public DataTemplate? Incoming { get; set; }
    public DataTemplate? Outgoing { get; set; }
    public DataTemplate? Sticker { get; set; }
    public DataTemplate? Notice { get; set; }
    public DataTemplate? Note { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        MessageItem { IsSystem: true } => Notice,
        MessageItem { IsRound: true } => Note,
        MessageItem { IsSticker: true } => Sticker,
        MessageItem { FromMe: true } => Outgoing,
        _ => Incoming,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}
