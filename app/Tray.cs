using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// The notification-area (tray) icon, through the Windows API: WinUI has
/// none of its own. Its messages come to the main window, which is
/// subclassed to see them, so the icon works while the window is hidden.
/// Right-click delegates to the Windows 11 Fluent tray flyout, with a Win32
/// fallback if the flyout cannot open.
/// </summary>
internal sealed class Tray : IDisposable
{
    private const uint TrayMessage = 0x8000 + 1; // WM_APP + 1
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4;
    private const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmContextMenu = 0x007B;
    private const uint MfString = 0x0, MfSeparator = 0x800;
    private const uint TpmReturnCmd = 0x0100, TpmRightButton = 0x0002;
    private const int CommandOpen = 1, CommandQuit = 2;

    private readonly IntPtr _window;
    private string _iconPath;
    private string _tip = "WinZap";
    private IntPtr _icon;
    private readonly uint _taskbarCreated;
    private readonly uint _quitAsked;
    private readonly SubclassProc _proc;
    private readonly Action _open;
    private readonly Action<int, int> _showMenu;
    private readonly Action _quit;
    private bool _added;

    public Tray(IntPtr window, string iconPath, Action open, Action<int, int> showMenu, Action quit)
    {
        _window = window;
        _iconPath = iconPath;
        _open = open;
        _showMenu = showMenu;
        _quit = quit;
        _icon = LoadIcon(iconPath);
        // Explorer sends this when it restarts; the icon must be added again.
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // The setup sends this before it changes WinZap's files (installer/src/install.rs).
        _quitAsked = RegisterWindowMessage("WinZap.Quit");
        // Kept in a field: the window calls it for as long as it lives.
        _proc = WindowProc;
        SetWindowSubclass(_window, _proc, 1, IntPtr.Zero);
        Add();
    }

    /// <summary>The small icon's size for the screen, from a file's sizes.</summary>
    private static IntPtr LoadIcon(string path) => LoadImage(IntPtr.Zero, path, 1 /* IMAGE_ICON */,
        GetSystemMetrics(49 /* SM_CXSMICON */), GetSystemMetrics(50 /* SM_CYSMICON */),
        0x10 /* LR_LOADFROMFILE */);

    /// <summary>Another icon (the taskbar went light or dark, or unread changed).</summary>
    public void SetIcon(string iconPath)
    {
        if (string.Equals(_iconPath, iconPath, StringComparison.OrdinalIgnoreCase) && _icon != IntPtr.Zero)
        {
            return;
        }
        IntPtr icon = LoadIcon(iconPath);
        if (icon == IntPtr.Zero)
        {
            return;
        }
        _iconPath = iconPath;
        IntPtr old = _icon;
        _icon = icon;
        if (_added)
        {
            var data = Data();
            data.uFlags = NifIcon;
            data.hIcon = _icon;
            Shell_NotifyIcon(NimModify, ref data);
        }
        if (old != IntPtr.Zero)
        {
            DestroyIcon(old);
        }
    }

    public void SetTip(string tip)
    {
        string clamped = tip.Length > 127 ? tip[..127] : tip;
        if (clamped == _tip && _added)
        {
            return;
        }
        _tip = clamped;
        if (!_added)
        {
            return;
        }
        var data = Data();
        data.uFlags = NifTip;
        data.szTip = _tip;
        Shell_NotifyIcon(NimModify, ref data);
    }

    private void Add()
    {
        var data = Data();
        data.uFlags = NifMessage | NifIcon | NifTip;
        data.uCallbackMessage = TrayMessage;
        data.hIcon = _icon;
        data.szTip = _tip;
        _added = Shell_NotifyIcon(NimAdd, ref data);
    }

    private NotifyIconData Data() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (message == TrayMessage)
        {
            switch ((uint)(lParam.ToInt64() & 0xFFFF))
            {
                case WmLButtonUp:
                    _open();
                    break;
                case WmRButtonUp:
                case WmContextMenu:
                    OpenMenu();
                    break;
            }
            return IntPtr.Zero;
        }
        if (message == _quitAsked && message != 0)
        {
            _quit();
            return IntPtr.Zero;
        }
        if (message == _taskbarCreated)
        {
            Add();
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void OpenMenu()
    {
        GetCursorPos(out Point point);
        try
        {
            _showMenu(point.X, point.Y);
        }
        catch (Exception)
        {
            ShowFallbackMenu(point);
        }
    }

    private void ShowFallbackMenu(Point point)
    {
        IntPtr menu = CreatePopupMenu();
        AppendMenu(menu, MfString, CommandOpen, Strings.T("Open WinZap"));
        AppendMenu(menu, MfSeparator, 0, null);
        AppendMenu(menu, MfString, CommandQuit, Strings.T("Quit"));
        // Without this the menu does not close when clicking elsewhere.
        SetForegroundWindow(_window);
        int command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, point.X, point.Y, _window, IntPtr.Zero);
        DestroyMenu(menu);
        PostMessage(_window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
        if (command == CommandOpen)
        {
            _open();
        }
        else if (command == CommandQuit)
        {
            _quit();
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = Data();
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }
        RemoveWindowSubclass(_window, _proc, 1);
        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint load);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    private static extern bool AppendMenu(IntPtr menu, uint flags, nint id, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
