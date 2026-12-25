using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A card's light under the pointer, as Fluent's cards have it: set on a
/// see-through layer laid over the card (local:HoverOverlay.Enabled), the
/// layer fades in while the pointer is over the card it sits in, a little
/// stronger while pressed, and out again.
/// </summary>
public sealed partial class HoverOverlay : DependencyObject
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(HoverOverlay), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(bool), typeof(HoverOverlay), new PropertyMetadata(false));

    private static void OnEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is FrameworkElement layer && args.NewValue is true)
        {
            layer.Loaded += (_, _) => Hook(layer);
            // A bubble reused for another message starts unlit.
            layer.Unloaded += (_, _) => layer.Opacity = 0;
        }
    }

    private static void Hook(FrameworkElement layer)
    {
        if (layer.GetValue(HookedProperty) is true || VisualTreeHelper.GetParent(layer) is not UIElement card)
        {
            return;
        }
        layer.SetValue(HookedProperty, true);
        void To(double opacity, int milliseconds) => Motion.Fade(layer, opacity, milliseconds, Motion.DecelerateMid);
        card.PointerEntered += (_, _) => To(1, Motion.Faster);
        card.PointerExited += (_, _) => To(0, Motion.Fast);
        card.PointerCanceled += (_, _) => To(0, Motion.Fast);
        card.PointerPressed += (_, _) => To(0.6, Motion.UltraFast);
        card.PointerReleased += (_, _) => To(1, Motion.Faster);
    }
}
