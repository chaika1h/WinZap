using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// A part of a message's row that is made only once a message needs it
/// (x:Load) comes with its tooltips and accessible names as the XAML has
/// them, in English, and maybe long after its row was put into the language
/// in use. Set on such a part (local:LateWords.Enabled), it gets its own when
/// it is first shown.
/// </summary>
public sealed partial class LateWords : DependencyObject
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(LateWords), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is FrameworkElement part && args.NewValue is true)
        {
            part.Loaded += Shown;
        }
    }

    private static void Shown(object sender, RoutedEventArgs args)
    {
        var part = (FrameworkElement)sender;
        part.Loaded -= Shown;
        Strings.TranslateRow(part);
    }
}
