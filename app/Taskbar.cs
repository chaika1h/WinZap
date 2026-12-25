using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace WinZap;

/// <summary>
/// Windows' own window handling: bringing the window to the front when a
/// notification or the tray asks (Windows only lets a window take the
/// front after a click in it, so it is asked the way Windows allows), and
/// the unread count drawn over the taskbar button.
/// </summary>
internal static partial class Taskbar
{
    // --- to the front ------------------------------------------------------------

    /// <summary>Shows, restores and puts the window in front of the others.</summary>
    public static void BringToFront(IntPtr hwnd, bool alreadyShown = false)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }
        else if (!alreadyShown)
        {
            ShowWindow(hwnd, SwShow);
        }
        if (SetForegroundWindow(hwnd))
        {
            return;
        }
        // Windows refuses the front to a window that wasn't just clicked: the
        // thread with the front lends its input for a moment.
        IntPtr front = GetForegroundWindow();
        uint frontThread = GetWindowThreadProcessId(front, IntPtr.Zero);
        uint ownThread = GetCurrentThreadId();
        if (frontThread != ownThread && AttachThreadInput(ownThread, frontThread, true))
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            AttachThreadInput(ownThread, frontThread, false);
        }
        else
        {
            // A topmost moment also lifts it over the others.
            uint flags = SwpNoMove | SwpNoSize | (alreadyShown ? 0u : SwpShowWindow);
            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, flags);
            SetWindowPos(hwnd, HwndNoTopmost, 0, 0, 0, 0, flags);
            SetForegroundWindow(hwnd);
        }
    }

    /// <summary>Cloaks or uncloaks a window in DWM so WinUI 3 can finish its
    /// first composited Mica frame off-screen without flashing a white Win32 surface.</summary>
    public static void SetCloak(IntPtr hwnd, bool cloaked)
    {
        try
        {
            int value = cloaked ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref value, sizeof(int));
        }
        catch (Exception)
        {
            // Older Windows without DWM cloaking.
        }
    }

    /// <summary>Syncs DWM's immersive dark-mode attribute on the Win32 frame so
    /// the caption and window surface never flash white in dark theme.</summary>
    public static void SetDarkMode(IntPtr hwnd, bool dark)
    {
        try
        {
            int value = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
        }
        catch (Exception)
        {
            // Older Windows without immersive dark mode.
        }
    }

    // --- the unread count on the taskbar button -----------------------------------

    private static ITaskbarList3? _list;
    private static int _shown = -1;
    private static IntPtr _window;
    private static int _count;
    private static Windows.UI.ViewManagement.UISettings? _colors;

    /// <summary>A dot in Windows' accent colour with the count of unread
    /// chats (9+ above nine) over the taskbar button, as WhatsApp's; none at
    /// zero. Drawn again when the accent colour changes.</summary>
    public static void SetBadge(IntPtr hwnd, int count)
    {
        _window = hwnd;
        _count = count;
        if (_colors is null)
        {
            try
            {
                _colors = new Windows.UI.ViewManagement.UISettings();
                // Raised off the window's thread: drawn again on it.
                var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                _colors.ColorValuesChanged += (_, _) => queue?.TryEnqueue(() =>
                {
                    _shown = -1;
                    SetBadge(_window, _count);
                });
            }
            catch (Exception)
            {
                _colors = null;
            }
        }
        if (count == _shown)
        {
            return;
        }
        try
        {
            if (_list is null)
            {
                _list = CreateTaskbarList();
                _list.HrInit();
            }
            if (count <= 0)
            {
                _list.SetOverlayIcon(hwnd, IntPtr.Zero, "");
            }
            else
            {
                IntPtr icon = DrawBadge(count > 9 ? "9+" : count.ToString());
                _list.SetOverlayIcon(hwnd, icon, count == 1 ? Strings.T("1 unread chat") : Strings.F($"{count} unread chats"));
                // The taskbar keeps its own copy.
                DestroyIcon(icon);
            }
            _shown = count;
        }
        catch (Exception)
        {
            // No badge on a taskbar that doesn't take one (Explorer restarting).
            _list = null;
        }
    }

    /// <summary>The taskbar went away and came back (Explorer restarted):
    /// the badge is set again with the next count.</summary>
    public static void Forget() => _shown = -1;

    private const int Side = 32;

    /// <summary>Windows' accent colour as the app shows it (WhatsApp's green
    /// without one), and the number in black or white, whichever reads on it.</summary>
    private static (byte R, byte G, byte B, byte Ink) BadgeColors()
    {
        byte r = 0x25, g = 0xD3, b = 0x66;
        try
        {
            // The shade WinUI fills accent things with (the app's unread
            // badges): a lighter one on a dark theme, a darker one on a light.
            var settings = _colors ?? new Windows.UI.ViewManagement.UISettings();
            Windows.UI.Color background = settings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            bool dark = background.R + background.G + background.B < 3 * 128;
            Windows.UI.Color accent = settings.GetColorValue(dark
                ? Windows.UI.ViewManagement.UIColorType.AccentLight2
                : Windows.UI.ViewManagement.UIColorType.AccentDark1);
            (r, g, b) = (accent.R, accent.G, accent.B);
        }
        catch (Exception)
        {
        }
        double light = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
        return (r, g, b, light > 0.6 ? (byte)0x10 : (byte)0xFF);
    }

    /// <summary>A 32×32 icon: a circle in the accent colour, smoothed at its
    /// edge, with the count in Windows' own font.</summary>
    private static IntPtr DrawBadge(string text)
    {
        var pixels = new uint[Side * Side];
        (byte backR, byte backG, byte backB, byte inkTone) = BadgeColors();
        float[] ink = TextCoverage(text);
        const double radius = Side / 2.0 - 0.5;
        const double centre = Side / 2.0 - 0.5;
        for (int y = 0; y < Side; y++)
        {
            for (int x = 0; x < Side; x++)
            {
                double distance = Math.Sqrt((x - centre) * (x - centre) + (y - centre) * (y - centre));
                double cover = Math.Clamp(radius + 0.5 - distance, 0, 1);
                if (cover <= 0)
                {
                    continue;
                }
                // The accent colour, the number's tone where it is.
                double inked = ink[y * Side + x];
                byte red = (byte)Math.Round(backR + (inkTone - backR) * inked);
                byte green = (byte)Math.Round(backG + (inkTone - backG) * inked);
                byte blue = (byte)Math.Round(backB + (inkTone - backB) * inked);
                pixels[y * Side + x] = Pixel(red, green, blue, cover);
            }
        }
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = Side,
            Height = -Side, // top-down
            Planes = 1,
            BitCount = 32,
        };
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        int[] data = Array.ConvertAll(pixels, value => unchecked((int)value));
        Marshal.Copy(data, 0, bits, data.Length);
        IntPtr mask = CreateBitmap(Side, Side, 1, 1, IntPtr.Zero);
        var info = new IconInfo { IsIcon = true, Mask = mask, Color = color };
        IntPtr icon = CreateIconIndirect(ref info);
        DeleteObject(color);
        DeleteObject(mask);
        return icon;
    }

    /// <summary>How much of each pixel the number covers (0 to 1): drawn
    /// white on black, smoothed, with Segoe UI Semibold, then read back.</summary>
    private static float[] TextCoverage(string text)
    {
        var coverage = new float[Side * Side];
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = Side,
            Height = -Side,
            Planes = 1,
            BitCount = 32,
        };
        IntPtr bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr oldBitmap = SelectObject(dc, bitmap);
        int height = text.Length > 1 ? 17 : 22;
        IntPtr font = CreateFontW(-height, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, AntialiasedQuality, 0, "Segoe UI");
        IntPtr oldFont = SelectObject(dc, font);
        SetTextColor(dc, 0x00FFFFFF);
        SetBkMode(dc, Transparent);
        var rect = new Rect { Left = 0, Top = 0, Right = Side, Bottom = Side };
        DrawTextW(dc, text, -1, ref rect, DtCenter | DtVCenter | DtSingleLine);
        GdiFlush();
        var drawn = new int[Side * Side];
        Marshal.Copy(bits, drawn, 0, drawn.Length);
        for (int index = 0; index < drawn.Length; index++)
        {
            coverage[index] = (drawn[index] & 0xFF) / 255f;
        }
        SelectObject(dc, oldFont);
        SelectObject(dc, oldBitmap);
        DeleteObject(font);
        DeleteObject(bitmap);
        DeleteDC(dc);
        return coverage;
    }

    /// <summary>BGRA, the colour scaled by its coverage (premultiplied).</summary>
    private static uint Pixel(byte red, byte green, byte blue, double cover)
    {
        uint alpha = (uint)Math.Round(cover * 255);
        uint r = (uint)Math.Round(red * cover);
        uint g = (uint)Math.Round(green * cover);
        uint b = (uint)Math.Round(blue * cover);
        return (alpha << 24) | (r << 16) | (g << 8) | b;
    }

    private const int AntialiasedQuality = 4;
    private const int Transparent = 1;
    private const uint DtCenter = 0x1;
    private const uint DtVCenter = 0x4;
    private const uint DtSingleLine = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision,
        uint quality, uint pitchAndFamily, string face);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr dc, string text, int length, ref Rect rect, uint format);

    // --- Windows ------------------------------------------------------------------

    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint DwmwaCloak = 13;
    private const uint DwmwaUseImmersiveDarkMode = 20;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpShowWindow = 0x0040;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool attachOrDetach);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public int HotspotX;
        public int HotspotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitCount, IntPtr bits);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    // The taskbar's COM object, through interop made at build time
    // (GeneratedComInterface), which Native AOT can compile; it has no
    // [ComImport] COM interop at run time.

    private static readonly Guid TaskbarListClass = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid TaskbarList3Interface = new("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf");
    private const uint InProcessServer = 0x1;
    private static readonly StrategyBasedComWrappers ComWrappers = new();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, IntPtr outer, uint context, in Guid interfaceId, out IntPtr instance);

    private static ITaskbarList3 CreateTaskbarList()
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(TaskbarListClass, IntPtr.Zero, InProcessServer, TaskbarList3Interface, out IntPtr instance));
        try
        {
            return (ITaskbarList3)ComWrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.None);
        }
        finally
        {
            Marshal.Release(instance);
        }
    }

    /// <summary>ITaskbarList3, in its order (with ITaskbarList and
    /// ITaskbarList2 before it): only SetOverlayIcon is used.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    internal partial interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int flags);
        void RegisterTab(IntPtr tab, IntPtr main);
        void UnregisterTab(IntPtr tab);
        void SetTabOrder(IntPtr tab, IntPtr before);
        void SetTabActive(IntPtr tab, IntPtr main, uint reserved);
        void ThumbBarAddButtons(IntPtr hwnd, uint count, IntPtr buttons);
        void ThumbBarUpdateButtons(IntPtr hwnd, uint count, IntPtr buttons);
        void ThumbBarSetImageList(IntPtr hwnd, IntPtr images);
        void SetOverlayIcon(IntPtr hwnd, IntPtr icon, string description);
        void SetThumbnailTooltip(IntPtr hwnd, string tip);
        void SetThumbnailClip(IntPtr hwnd, IntPtr clip);
    }
}
