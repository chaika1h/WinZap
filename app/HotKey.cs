using System.Runtime.InteropServices;
using Windows.System;

namespace WinZap;

/// <summary>
/// Registers a system-wide Windows hotkey (default Ctrl+Alt+W) via
/// RegisterHotKey on the main window HWND so WinZap can be summoned or hidden
/// from any application.
/// </summary>
internal sealed class HotKey : IDisposable
{
    public const string DefaultSpec = "Ctrl+Alt+W";

    private const uint WmHotKey = 0x0312;
    private const int HotKeyId = 0x575A; // "WZ"
    private static readonly UIntPtr SubclassId = new(3);

    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly IntPtr _window;
    private readonly SubclassProc _proc;
    private readonly Action _onPressed;
    private bool _registered;
    private bool _disposed;

    public string CurrentSpec { get; private set; } = "";

    public HotKey(IntPtr window, Action onPressed)
    {
        _window = window;
        _onPressed = onPressed;
        _proc = WindowProc;
        SetWindowSubclass(_window, _proc, SubclassId, IntPtr.Zero);
    }

    /// <summary>Updates the registered global shortcut. Pass an empty string to disable.
    /// Returns true if disabled cleanly or registered with Windows; false if another app
    /// already claimed that shortcut or the spec is invalid.</summary>
    public bool Apply(string? spec)
    {
        if (_disposed)
        {
            return false;
        }
        Unregister();
        string trimmed = (spec ?? "").Trim();
        if (trimmed.Length == 0)
        {
            CurrentSpec = "";
            return true;
        }
        if (!TryParse(trimmed, out uint mods, out uint vk, out string normalized))
        {
            CurrentSpec = "";
            return false;
        }
        if (RegisterHotKey(_window, HotKeyId, mods | ModNoRepeat, vk))
        {
            _registered = true;
            CurrentSpec = normalized;
            return true;
        }
        CurrentSpec = "";
        return false;
    }

    private void Unregister()
    {
        if (_registered)
        {
            UnregisterHotKey(_window, HotKeyId);
            _registered = false;
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (message == WmHotKey && wParam.ToInt32() == HotKeyId)
        {
            _onPressed();
            return IntPtr.Zero;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Unregister();
        RemoveWindowSubclass(_window, _proc, SubclassId);
    }

    /// <summary>Parses a human-readable shortcut like "Ctrl+Alt+W" into Win32 modifiers and virtual-key code.
    /// Requires at least one modifier so normal typing is never hijacked.</summary>
    public static bool TryParse(string spec, out uint mods, out uint vk, out string normalized)
    {
        mods = 0;
        vk = 0;
        normalized = "";
        if (string.IsNullOrWhiteSpace(spec))
        {
            return false;
        }
        VirtualKey? key = null;
        foreach (string raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= ModControl;
                    break;
                case "ALT":
                    mods |= ModAlt;
                    break;
                case "SHIFT":
                    mods |= ModShift;
                    break;
                case "WIN":
                case "WINDOWS":
                    mods |= ModWin;
                    break;
                default:
                    if (key is not null || !TryParseKey(raw, out VirtualKey parsed))
                    {
                        return false;
                    }
                    key = parsed;
                    break;
            }
        }
        if (mods == 0 || key is not VirtualKey k)
        {
            return false;
        }
        vk = (uint)k;
        normalized = Format(mods, k);
        return true;
    }

    public static bool IsSupportedKey(VirtualKey key) =>
        (key >= VirtualKey.A && key <= VirtualKey.Z)
        || (key >= VirtualKey.Number0 && key <= VirtualKey.Number9)
        || (key >= VirtualKey.F1 && key <= VirtualKey.F12)
        || key is VirtualKey.Space or VirtualKey.Home or VirtualKey.End or VirtualKey.Insert;

    public static string Format(uint mods, VirtualKey key)
    {
        var parts = new List<string>(4);
        if ((mods & ModControl) != 0) parts.Add("Ctrl");
        if ((mods & ModAlt) != 0) parts.Add("Alt");
        if ((mods & ModShift) != 0) parts.Add("Shift");
        if ((mods & ModWin) != 0) parts.Add("Win");
        parts.Add(FormatKey(key));
        return string.Join("+", parts);
    }

    private static string FormatKey(VirtualKey key)
    {
        if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9)
        {
            return ((char)('0' + (key - VirtualKey.Number0))).ToString();
        }
        return key.ToString();
    }

    private static bool TryParseKey(string token, out VirtualKey key)
    {
        key = VirtualKey.None;
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z')
            {
                key = VirtualKey.A + (c - 'A');
                return true;
            }
            if (c is >= '0' and <= '9')
            {
                key = VirtualKey.Number0 + (c - '0');
                return true;
            }
        }
        if (Enum.TryParse(token, ignoreCase: true, out VirtualKey parsed) && IsSupportedKey(parsed))
        {
            key = parsed;
            return true;
        }
        return false;
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
