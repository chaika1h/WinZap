namespace WinZap;

/// <summary>
/// What came in a message, opened outside WinZap. Only web addresses, mail
/// and phone numbers go to Windows. Any other scheme a message, a business's
/// button or an event can carry (file:, search-ms:, ms-msdt:, a protocol some
/// app registered…) could make a handler on this PC do something on its
/// own, so it isn't opened. And a file that can run code asks first.
/// </summary>
internal static class ExternalLinks
{
    private static readonly HashSet<string> Schemes = new(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto", "tel" };

    /// <summary>Kinds of file that run code (or open what does), as Windows
    /// and browsers warn about: an executable, a script, an installer, a
    /// shortcut, a disk image that mounts.</summary>
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".ws", ".hta", ".sct", ".msi", ".msp", ".mst", ".msix", ".msixbundle", ".appx",
        ".appxbundle", ".appinstaller", ".application", ".appref-ms", ".cpl", ".msc", ".jar", ".lnk", ".url",
        ".scf", ".reg", ".inf", ".chm", ".hlp", ".gadget", ".settingcontent-ms", ".library-ms", ".search-ms",
        ".iso", ".img", ".vhd", ".vhdx", ".dll", ".ocx", ".sys", ".xll", ".py", ".pyw",
    };

    /// <summary>Whether Windows may be handed this address.</summary>
    public static bool CanOpen(Uri? uri) => uri is { IsAbsoluteUri: true } && Schemes.Contains(uri.Scheme);

    /// <summary>The address in its own app (the browser, mail, the phone
    /// app); nothing for any other kind.</summary>
    public static void Open(Uri? uri)
    {
        if (CanOpen(uri))
        {
            _ = Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    /// <summary>Whether a file can run code once opened.</summary>
    public static bool IsRunnable(string path) => Runnable.Contains(Path.GetExtension(path).TrimEnd('.', ' '));
}
