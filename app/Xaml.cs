using Microsoft.UI.Xaml.Markup;

namespace WinZap;

/// <summary>
/// XAML read at run time (a list's template, its panel), as the type it is.
/// Under Native AOT the object XamlReader hands back can come as a plain
/// Windows object when that type's interop was trimmed away (ours never
/// makes one itself), and a cast of it fails ("Specified cast is not
/// valid": the sticker panel didn't open). Converted (As), it works either way.
/// </summary>
internal static class Xaml
{
    public static T Load<T>(string markup) where T : class
    {
        object loaded = XamlReader.Load(markup);
        return loaded as T ?? WinRT.CastExtensions.As<T>(loaded);
    }
}
