using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>A screen or a window there is to share.</summary>
/// <param name="Handle">Windows' own for it.</param>
/// <param name="Name">A window's title; a screen has its number only.</param>
/// <param name="Ours">A window of WinZap's.</param>
internal sealed record ShareSource(IntPtr Handle, bool IsScreen, int Number, string Name, int X, int Y, int Width, int Height, bool Minimized, bool Ours);

/// <summary>A small picture (BGRA, its colours scaled by how much they cover).</summary>
internal sealed record ShareLook(byte[] Pixels, int Width, int Height);

/// <summary>
/// The screens and windows there are to share, and what they look like now,
/// for our own list of them (<see cref="SharePicker"/>). Windows draws each
/// for us (PrintWindow), as it does for a browser's own list: a real capture
/// of every one of them would put its yellow mark round them all. All of it
/// may take a while, so none is for the window's thread.
/// </summary>
internal static unsafe partial class ShareSources
{
    // --- which there are --------------------------------------------------------------

    /// <summary>The screens, then the windows, the one used last first and
    /// ours at the end.</summary>
    /// <param name="asks">The window that asks: it isn't one of them.</param>
    public static List<ShareSource> All(IntPtr asks)
    {
        var screens = new List<ShareSource>();
        var windows = new List<IntPtr>();
        GCHandle held = GCHandle.Alloc(screens), kept = GCHandle.Alloc(windows);
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, &Screen, GCHandle.ToIntPtr(held));
            EnumWindows(&Window, GCHandle.ToIntPtr(kept));
        }
        finally
        {
            held.Free();
            kept.Free();
        }
        var all = screens.OrderBy(screen => screen.Number).Select((screen, at) => screen with { Number = at + 1 }).ToList();
        all.AddRange(windows.Where(window => window != asks).Select(Known).OfType<ShareSource>().OrderBy(window => window.Ours));
        return all;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Window(IntPtr window, IntPtr into)
    {
        ((List<IntPtr>)GCHandle.FromIntPtr(into).Target!).Add(window);
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Screen(IntPtr screen, IntPtr dc, Edges* edges, IntPtr into)
    {
        var screens = (List<ShareSource>)GCHandle.FromIntPtr(into).Target!;
        var about = new MonitorInfo { Size = sizeof(MonitorInfo) };
        if (GetMonitorInfoW(screen, &about) != 0)
        {
            // \\.\DISPLAY2: as Windows' settings number them.
            string name = new(about.Device);
            int number = int.TryParse(name.AsSpan(name.AsSpan().TrimEnd("0123456789").Length), out int given) ? given : screens.Count + 1;
            Edges all = about.All;
            screens.Add(new ShareSource(screen, true, number, "", all.Left, all.Top, all.Width, all.Height, false, false));
        }
        return 1;
    }

    /// <summary>A window, if it is one that somebody would know as one: what
    /// Alt+Tab shows.</summary>
    private static ShareSource? Known(IntPtr window)
    {
        if (IsWindowVisible(window) == 0)
        {
            return null;
        }
        long kind = GetWindowLongPtrW(window, ExtendedStyle);
        bool own = (kind & AppWindow) != 0;
        if (!own && ((kind & (ToolWindow | NoActivate)) != 0 || GetWindow(window, Owner) != IntPtr.Zero))
        {
            return null;
        }
        // On another desktop, or an app that Windows has put to sleep.
        int cloaked = 0;
        if (DwmGetWindowAttribute(window, Cloaked, &cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return null;
        }
        string title = Title(window);
        bool minimized = IsIconic(window) != 0;
        if (title.Length == 0 || Class(window) == "Progman" || GetWindowRect(window, out Edges at) == 0 || (!minimized && (at.Width < 32 || at.Height < 32)))
        {
            return null;
        }
        _ = GetWindowThreadProcessId(window, out int process);
        return new ShareSource(window, false, 0, title, at.Left, at.Top, at.Width, at.Height, minimized, process == Environment.ProcessId);
    }

    private static string Title(IntPtr window)
    {
        char* text = stackalloc char[512];
        return new string(text, 0, GetWindowTextW(window, text, 512)).Trim();
    }

    private static string Class(IntPtr window)
    {
        char* text = stackalloc char[256];
        return new string(text, 0, GetClassNameW(window, text, 256));
    }

    /// <summary>A minimized window back where it was, and there to be seen.</summary>
    public static void BringBack(IntPtr window)
    {
        _ = ShowWindowAsync(window, Restore);
        for (int waited = 0; waited < 1000 && IsIconic(window) != 0; waited += 50)
        {
            Thread.Sleep(50);
        }
        // It grows in first.
        Thread.Sleep(250);
    }

    // --- what they look like ----------------------------------------------------------

    /// <summary>As it looks now, as large as fits in so much; null when there
    /// is nothing to see (it doesn't answer, or can't be drawn for us).</summary>
    public static ShareLook? Look(ShareSource source, int width, int height)
    {
        if (source.IsScreen)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            try
            {
                return Shrunk(screen, new Edges(source.X, source.Y, source.X + source.Width, source.Y + source.Height), width, height);
            }
            finally
            {
                _ = ReleaseDC(IntPtr.Zero, screen);
            }
        }
        IntPtr window = source.Handle;
        // (One that is just closing may have no size left.)
        if (IsIconic(window) != 0 || IsHungAppWindow(window) != 0 || GetWindowRect(window, out Edges all) == 0 || all.Width < 1 || all.Height < 1)
        {
            return null;
        }
        // Round what is seen of it are borders that are not, to pull at.
        Edges seen;
        if (DwmGetWindowAttribute(window, SeenEdges, &seen, sizeof(Edges)) != 0 || seen.Width <= 0 || seen.Height <= 0)
        {
            seen = all;
        }
        seen = new Edges(seen.Left - all.Left, seen.Top - all.Top, seen.Right - all.Left, seen.Bottom - all.Top);
        // One that knows nothing of large screens is drawn as small as it
        // takes itself for; Windows enlarges it only on the screen.
        double own = Own(window, all.Width);
        using var whole = new Sheet(all.Width, all.Height);
        if (PrintWindow(window, whole.Dc, AllOfIt) == 0)
        {
            return null;
        }
        ShareLook? look = Shrunk(whole.Dc, new Edges((int)(seen.Left * own), (int)(seen.Top * own), (int)(seen.Right * own), (int)(seen.Bottom * own)), width, height);
        return look is not null && IsBlack(look.Pixels) ? null : look;
    }

    /// <summary>How wide it takes itself for, of how wide it is.</summary>
    private static double Own(IntPtr window, int width)
    {
        IntPtr dc = GetWindowDC(window);
        try
        {
            BitmapInfo about;
            bool known = GetObjectW(GetCurrentObject(dc, ItsBitmap), sizeof(BitmapInfo), &about) != 0;
            double own = known ? (double)about.Width / width : 1;
            return own is > 0.2 and < 0.98 ? own : 1;
        }
        finally
        {
            _ = ReleaseDC(window, dc);
        }
    }

    private static ShareLook? Shrunk(IntPtr from, Edges part, int width, int height)
    {
        if (from == IntPtr.Zero || part.Width <= 0 || part.Height <= 0)
        {
            return null;
        }
        double scale = Math.Min(1, Math.Min((double)width / part.Width, (double)height / part.Height));
        int wide = Math.Max(1, (int)(part.Width * scale)), high = Math.Max(1, (int)(part.Height * scale));
        using var small = new Sheet(wide, high);
        _ = SetStretchBltMode(small.Dc, Smooth);
        _ = SetBrushOrgEx(small.Dc, 0, 0, IntPtr.Zero);
        if (StretchBlt(small.Dc, 0, 0, wide, high, from, part.Left, part.Top, part.Width, part.Height, Copy) == 0)
        {
            return null;
        }
        byte[] pixels = small.Pixels();
        for (int at = 3; at < pixels.Length; at += 4)
        {
            // Of which this knows nothing.
            pixels[at] = 255;
        }
        return new ShareLook(pixels, wide, high);
    }

    private static bool IsBlack(byte[] pixels)
    {
        foreach (uint pixel in MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()))
        {
            if ((pixel & 0xFFFFFF) != 0)
            {
                return false;
            }
        }
        return true;
    }

    // --- their icons ------------------------------------------------------------------

    /// <summary>A Store app's own name with Windows, by which it is asked for
    /// its icon (its window has none); empty for any other window.</summary>
    public static string AppOf(IntPtr window)
    {
        if (Class(window) != "ApplicationFrameWindow" || SHGetPropertyStoreForWindow(window, in PropertyStore, out IntPtr store) != 0)
        {
            return "";
        }
        try
        {
            PropertyName name = AppName;
            Property value = default;
            int got = ((delegate* unmanaged[Stdcall]<IntPtr, PropertyName*, Property*, int>)(*(void***)store)[PropertyStoreGetValue])(store, &name, &value);
            string app = got == 0 && value.Kind == Text ? Marshal.PtrToStringUni(value.Data) ?? "" : "";
            _ = PropVariantClear(&value);
            return app;
        }
        finally
        {
            Marshal.Release(store);
        }
    }

    /// <summary>A window's icon, as large as it has it; null with none.</summary>
    public static ShareLook? Icon(IntPtr window)
    {
        IntPtr icon = Asked(window, BigIcon);
        icon = icon != IntPtr.Zero ? icon : Asked(window, SmallIcon);
        icon = icon != IntPtr.Zero ? icon : GetClassLongPtrW(window, ClassBigIcon);
        icon = icon != IntPtr.Zero ? icon : GetClassLongPtrW(window, ClassSmallIcon);
        if (icon != IntPtr.Zero)
        {
            return Drawn(icon);
        }
        icon = OfProgram(window);
        if (icon == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return Drawn(icon);
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static IntPtr Asked(IntPtr window, nint which) =>
        SendMessageTimeoutW(window, GetIcon, which, 0, UnlessHung, 100, out IntPtr icon) != IntPtr.Zero ? icon : IntPtr.Zero;

    private static IntPtr OfProgram(IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out int id);
        IntPtr process = OpenProcess(QueryLimited, 0, id);
        if (process == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        try
        {
            char* path = stackalloc char[1024];
            int length = 1024;
            IntPtr icon = IntPtr.Zero;
            return QueryFullProcessImageNameW(process, 0, path, &length) != 0 && PrivateExtractIconsW(path, 0, 48, 48, &icon, IntPtr.Zero, 1, 0) is not (0 or uint.MaxValue)
                ? icon
                : IntPtr.Zero;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static ShareLook? Drawn(IntPtr icon)
    {
        if (GetIconInfo(icon, out IconInfo parts) == 0)
        {
            return null;
        }
        BitmapInfo about;
        bool known = GetObjectW(parts.Mask, sizeof(BitmapInfo), &about) != 0;
        DeleteObject(parts.Mask);
        if (parts.Colour != IntPtr.Zero)
        {
            DeleteObject(parts.Colour);
        }
        if (!known || about.Width is < 1 or > 1024)
        {
            return null;
        }
        // (One without colours has two masks, one below the other.)
        int size = about.Width;
        using var sheet = new Sheet(size, size);
        if (DrawIconEx(sheet.Dc, 0, 0, icon, size, size, 0, IntPtr.Zero, AsItIs) == 0)
        {
            return null;
        }
        byte[] pixels = sheet.Pixels();
        for (int at = 3; at < pixels.Length; at += 4)
        {
            if (pixels[at] != 0)
            {
                return new ShareLook(pixels, size, size);
            }
        }
        // An old one: what it covers is in its mask, black where it does.
        using var mask = new Sheet(size, size);
        _ = DrawIconEx(mask.Dc, 0, 0, icon, size, size, 0, IntPtr.Zero, ItsMask);
        byte[] covers = mask.Pixels();
        for (int at = 0; at < pixels.Length; at += 4)
        {
            if (covers[at] == 0)
            {
                pixels[at + 3] = 255;
            }
            else
            {
                pixels.AsSpan(at, 4).Clear();
            }
        }
        return new ShareLook(pixels, size, size);
    }

    // --- to draw on -------------------------------------------------------------------

    /// <summary>Something to draw on, whose pixels are at hand.</summary>
    private sealed class Sheet : IDisposable
    {
        private readonly IntPtr _bitmap;
        private readonly IntPtr _before;
        private readonly IntPtr _bits;
        private readonly int _length;

        public Sheet(int width, int height)
        {
            var header = new BitmapHeader { Size = sizeof(BitmapHeader), Width = width, Height = -height, Planes = 1, Bits = 32 };
            Dc = CreateCompatibleDC(IntPtr.Zero);
            _bitmap = CreateDIBSection(Dc, &header, 0, out _bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero)
            {
                DeleteDC(Dc);
                throw new OutOfMemoryException("There is no room to draw what is shared.");
            }
            _before = SelectObject(Dc, _bitmap);
            _length = width * height * 4;
        }

        public IntPtr Dc { get; }

        public byte[] Pixels()
        {
            GdiFlush();
            return new Span<byte>((void*)_bits, _length).ToArray();
        }

        public void Dispose()
        {
            _ = SelectObject(Dc, _before);
            DeleteObject(_bitmap);
            DeleteDC(Dc);
        }
    }

    // --- Windows' own -----------------------------------------------------------------

    private const int ExtendedStyle = -20;
    private const long ToolWindow = 0x80;
    private const long AppWindow = 0x40000;
    private const long NoActivate = 0x8000000;
    private const uint Owner = 4;
    private const uint SeenEdges = 9;
    private const uint Cloaked = 14;
    private const int Restore = 9;
    /// <summary>What it draws by itself (a browser's page), too.</summary>
    private const uint AllOfIt = 2;
    private const uint ItsBitmap = 7;
    private const int Smooth = 4;
    private const uint Copy = 0xCC0020;
    private const uint GetIcon = 0x7F;
    private const nint BigIcon = 1;
    private const nint SmallIcon = 2;
    private const int ClassBigIcon = -14;
    private const int ClassSmallIcon = -34;
    private const uint UnlessHung = 2;
    private const uint AsItIs = 3;
    private const uint ItsMask = 1;
    private const uint QueryLimited = 0x1000;
    private const ushort Text = 31;
    private const int PropertyStoreGetValue = 5;
    private static readonly Guid PropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly PropertyName AppName = new() { Set = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };

    [StructLayout(LayoutKind.Sequential)]
    private record struct Edges(int Left, int Top, int Right, int Bottom)
    {
        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Edges All;
        public Edges Work;
        public uint Flags;
        public fixed char Device[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Kind;
        public int Width;
        public int Height;
        public int Stride;
        public ushort Planes;
        public ushort Bits;
        public IntPtr Pixels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort Bits;
        public uint Compression;
        public uint Bytes;
        public int Across;
        public int Down;
        public uint Used;
        public uint Important;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public int X;
        public int Y;
        public IntPtr Mask;
        public IntPtr Colour;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyName
    {
        public Guid Set;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Property
    {
        public ushort Kind;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr Data;
        public IntPtr More;
    }

    [LibraryImport("user32.dll")] private static partial int EnumWindows(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int> each, IntPtr with);
    [LibraryImport("user32.dll")] private static partial int EnumDisplayMonitors(IntPtr dc, IntPtr within, delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Edges*, IntPtr, int> each, IntPtr with);
    [LibraryImport("user32.dll")] private static partial int GetMonitorInfoW(IntPtr screen, MonitorInfo* about);
    [LibraryImport("user32.dll")] private static partial int IsWindowVisible(IntPtr window);
    [LibraryImport("user32.dll")] private static partial int IsIconic(IntPtr window);
    [LibraryImport("user32.dll")] private static partial int IsHungAppWindow(IntPtr window);
    [LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(IntPtr window, int which);
    [LibraryImport("user32.dll")] private static partial nint GetClassLongPtrW(IntPtr window, int which);
    [LibraryImport("user32.dll")] private static partial IntPtr GetWindow(IntPtr window, uint which);
    [LibraryImport("user32.dll")] private static partial int GetWindowTextW(IntPtr window, char* text, int most);
    [LibraryImport("user32.dll")] private static partial int GetClassNameW(IntPtr window, char* text, int most);
    [LibraryImport("user32.dll")] private static partial int GetWindowRect(IntPtr window, out Edges at);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(IntPtr window, out int process);
    [LibraryImport("user32.dll")] private static partial int ShowWindowAsync(IntPtr window, int how);
    [LibraryImport("user32.dll")] private static partial int PrintWindow(IntPtr window, IntPtr dc, uint how);
    [LibraryImport("user32.dll")] private static partial IntPtr GetDC(IntPtr window);
    [LibraryImport("user32.dll")] private static partial IntPtr GetWindowDC(IntPtr window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(IntPtr window, IntPtr dc);
    [LibraryImport("user32.dll")] private static partial IntPtr SendMessageTimeoutW(IntPtr window, uint message, nint first, nint second, uint how, uint milliseconds, out IntPtr result);
    [LibraryImport("user32.dll")] private static partial int GetIconInfo(IntPtr icon, out IconInfo parts);
    [LibraryImport("user32.dll")] private static partial int DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr behind, uint how);
    [LibraryImport("user32.dll")] private static partial int DestroyIcon(IntPtr icon);
    [LibraryImport("user32.dll")] private static partial uint PrivateExtractIconsW(char* file, int first, int width, int height, IntPtr* icons, IntPtr ids, uint count, uint how);
    [LibraryImport("gdi32.dll")] private static partial IntPtr CreateCompatibleDC(IntPtr dc);
    [LibraryImport("gdi32.dll")] private static partial IntPtr CreateDIBSection(IntPtr dc, BitmapHeader* header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial IntPtr SelectObject(IntPtr dc, IntPtr what);
    [LibraryImport("gdi32.dll")] private static partial int DeleteObject(IntPtr what);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(IntPtr dc);
    [LibraryImport("gdi32.dll")] private static partial int GdiFlush();
    [LibraryImport("gdi32.dll")] private static partial IntPtr GetCurrentObject(IntPtr dc, uint kind);
    [LibraryImport("gdi32.dll")] private static partial int GetObjectW(IntPtr what, int size, void* into);
    [LibraryImport("gdi32.dll")] private static partial int SetStretchBltMode(IntPtr dc, int mode);
    [LibraryImport("gdi32.dll")] private static partial int SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr before);
    [LibraryImport("gdi32.dll")] private static partial int StretchBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, int fromWidth, int fromHeight, uint how);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(IntPtr window, uint which, void* value, int size);
    [LibraryImport("kernel32.dll")] private static partial IntPtr OpenProcess(uint access, int inherit, int process);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(IntPtr handle);
    [LibraryImport("kernel32.dll")] private static partial int QueryFullProcessImageNameW(IntPtr process, uint how, char* path, int* length);
    [LibraryImport("shell32.dll")] private static partial int SHGetPropertyStoreForWindow(IntPtr window, in Guid what, out IntPtr store);
    [LibraryImport("ole32.dll")] private static partial int PropVariantClear(Property* value);
}
