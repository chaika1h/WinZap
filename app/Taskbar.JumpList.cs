using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace WinZap;

internal readonly record struct JumpChat(string Id, string Title, string AvatarPath, bool IsGroup);

/// <summary>
/// Windows Taskbar Jump List (right-click menu on the taskbar icon): lists
/// pinned and recent chats (with circular profile-picture icons) plus a
/// "New chat" task using source-generated COM (<c>ICustomDestinationList</c>)
/// so it works in unpackaged Native AOT builds.
/// </summary>
internal static partial class Taskbar
{
    private static readonly Guid ClsidDestinationList = new("77F10CF0-3DB5-4966-B520-B7C54FD35ED6");
    private static readonly Guid IidCustomDestinationList = new("6332DEBF-87B5-4670-90C0-5E57B408A49E");
    private static readonly Guid ClsidEnumerableObjectCollection = new("2D3468C1-36A7-43B6-AC24-D3F02FD9607A");
    private static readonly Guid IidObjectCollection = new("5632B1A4-E38A-400A-928A-D4CD63230295");
    private static readonly Guid IidObjectArray = new("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9");
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    // PKEY_Title = {F29F85E0-4FF9-1068-AB91-08002B27B3D9}, PID 2
    private static readonly PropertyKey PkeyTitle = new()
    {
        FmtId = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"),
        Pid = 2,
    };

    private static readonly byte[] JumpIconSizes = [32, 64];
    private static readonly SemaphoreSlim JumpGate = new(1, 1);
    private static string _lastJumpSignature = "";
    private static int _jumpGen;

    /// <summary>Updates the Windows Taskbar Jump List on a background thread
    /// whenever the pinned/recent chat snapshot or their profile pictures change.</summary>
    public static void UpdateJumpList(
        IReadOnlyList<JumpChat> pinned,
        IReadOnlyList<JumpChat> recent,
        string pinnedHeader,
        string recentHeader,
        string newChatLabel,
        bool dark)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return;
        }

        var pinnedCopy = pinned.ToList();
        var recentCopy = recent.ToList();
        int gen = Interlocked.Increment(ref _jumpGen);

        _ = Task.Run(() => ApplyJumpListAsync(gen, exe, pinnedCopy, recentCopy, pinnedHeader, recentHeader, newChatLabel, dark));
    }

    private static async Task ApplyJumpListAsync(
        int gen,
        string exe,
        List<JumpChat> pinned,
        List<JumpChat> recent,
        string pinnedHeader,
        string recentHeader,
        string newChatLabel,
        bool dark)
    {
        await JumpGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (gen != Volatile.Read(ref _jumpGen))
            {
                return;
            }

            string signature = BuildJumpSignature(pinned, recent, pinnedHeader, recentHeader, newChatLabel, dark);
            if (signature == _lastJumpSignature)
            {
                return;
            }

            string iconDir = Path.Combine(App.DataDir, "jumplist-icons");
            try
            {
                Directory.CreateDirectory(iconDir);
            }
            catch (Exception)
            {
                iconDir = "";
            }

            var activeIcons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pinnedResolved = new List<(JumpChat Chat, string IconPath)>(pinned.Count);
            foreach (JumpChat chat in pinned)
            {
                string? ico = iconDir.Length > 0 ? await EnsureChatIconAsync(iconDir, chat, dark).ConfigureAwait(false) : null;
                if (ico is not null)
                {
                    activeIcons.Add(ico);
                }
                pinnedResolved.Add((chat, ico ?? exe));
            }

            var recentResolved = new List<(JumpChat Chat, string IconPath)>(recent.Count);
            foreach (JumpChat chat in recent)
            {
                string? ico = iconDir.Length > 0 ? await EnsureChatIconAsync(iconDir, chat, dark).ConfigureAwait(false) : null;
                if (ico is not null)
                {
                    activeIcons.Add(ico);
                }
                recentResolved.Add((chat, ico ?? exe));
            }

            if (gen != Volatile.Read(ref _jumpGen))
            {
                return;
            }

            if (CommitJumpList(exe, pinnedResolved, recentResolved, pinnedHeader, recentHeader, newChatLabel))
            {
                _lastJumpSignature = signature;
                if (iconDir.Length > 0)
                {
                    PruneUnusedIcons(iconDir, activeIcons);
                }
            }
        }
        catch (Exception)
        {
            // Shell or filesystem unavailable; will retry on next chat/avatar update.
        }
        finally
        {
            JumpGate.Release();
        }
    }

    private static string BuildJumpSignature(
        List<JumpChat> pinned,
        List<JumpChat> recent,
        string pinnedHeader,
        string recentHeader,
        string newChatLabel,
        bool dark)
    {
        static string ChatPart(JumpChat chat)
        {
            long stamp = 0;
            if (chat.AvatarPath.Length > 0)
            {
                try
                {
                    var info = new FileInfo(chat.AvatarPath);
                    if (info.Exists)
                    {
                        stamp = info.LastWriteTimeUtc.Ticks ^ info.Length;
                    }
                }
                catch (Exception)
                {
                    // Ignore unreadable avatar metadata.
                }
            }
            return $"{chat.Id}={chat.Title}|{(chat.IsGroup ? 1 : 0)}|{chat.AvatarPath}|{stamp}";
        }

        return $"{(dark ? 'D' : 'L')}|{pinnedHeader}|{recentHeader}|{newChatLabel}|"
            + string.Join(";", pinned.Select(ChatPart))
            + "||"
            + string.Join(";", recent.Select(ChatPart));
    }

    private static bool CommitJumpList(
        string exe,
        List<(JumpChat Chat, string IconPath)> pinned,
        List<(JumpChat Chat, string IconPath)> recent,
        string pinnedHeader,
        string recentHeader,
        string newChatLabel)
    {
        IntPtr destPtr = IntPtr.Zero;
        IntPtr removedPtr = IntPtr.Zero;
        try
        {
            int hr = CoCreateInstance(ClsidDestinationList, IntPtr.Zero, InProcessServer, IidCustomDestinationList, out destPtr);
            if (hr != 0 || destPtr == IntPtr.Zero)
            {
                return false;
            }
            var dest = (ICustomDestinationList)ComWrappers.GetOrCreateObjectForComInstance(destPtr, CreateObjectFlags.None);
            hr = dest.BeginList(out _, IidObjectArray, out removedPtr);
            if (hr != 0)
            {
                return false;
            }

            if (pinned.Count > 0)
            {
                AppendCategory(dest, pinnedHeader, exe, pinned);
            }
            if (recent.Count > 0)
            {
                AppendCategory(dest, recentHeader, exe, recent);
            }
            AddTasks(dest, exe, newChatLabel);
            dest.CommitList();
            return true;
        }
        catch (Exception)
        {
            // Shell unavailable (e.g. Explorer restarting); will retry on next chat change.
            return false;
        }
        finally
        {
            if (removedPtr != IntPtr.Zero)
            {
                Marshal.Release(removedPtr);
            }
            if (destPtr != IntPtr.Zero)
            {
                Marshal.Release(destPtr);
            }
        }
    }

    private static void AppendCategory(
        ICustomDestinationList dest,
        string header,
        string exe,
        List<(JumpChat Chat, string IconPath)> chats)
    {
        IntPtr colPtr = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(ClsidEnumerableObjectCollection, IntPtr.Zero, InProcessServer, IidObjectCollection, out colPtr) != 0
                || colPtr == IntPtr.Zero)
            {
                return;
            }
            var collection = (IObjectCollection)ComWrappers.GetOrCreateObjectForComInstance(colPtr, CreateObjectFlags.None);
            int added = 0;
            foreach ((JumpChat chat, string iconPath) in chats)
            {
                string cleanTitle = string.IsNullOrWhiteSpace(chat.Title) ? chat.Id : chat.Title;
                string args = $"whatsapp://chatopen?jid={Uri.EscapeDataString(chat.Id)}";
                IntPtr linkPtr = CreateJumpLink(exe, args, cleanTitle, iconPath);
                if (linkPtr != IntPtr.Zero)
                {
                    try
                    {
                        collection.AddObject(linkPtr);
                        added++;
                    }
                    finally
                    {
                        Marshal.Release(linkPtr);
                    }
                }
            }
            if (added > 0)
            {
                dest.AppendCategory(header, colPtr);
            }
        }
        finally
        {
            if (colPtr != IntPtr.Zero)
            {
                Marshal.Release(colPtr);
            }
        }
    }

    private static void AddTasks(ICustomDestinationList dest, string exe, string newChatLabel)
    {
        IntPtr colPtr = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(ClsidEnumerableObjectCollection, IntPtr.Zero, InProcessServer, IidObjectCollection, out colPtr) != 0
                || colPtr == IntPtr.Zero)
            {
                return;
            }
            var collection = (IObjectCollection)ComWrappers.GetOrCreateObjectForComInstance(colPtr, CreateObjectFlags.None);
            IntPtr linkPtr = CreateJumpLink(exe, "whatsapp://newchat", newChatLabel, exe);
            if (linkPtr != IntPtr.Zero)
            {
                try
                {
                    collection.AddObject(linkPtr);
                    dest.AddUserTasks(colPtr);
                }
                finally
                {
                    Marshal.Release(linkPtr);
                }
            }
        }
        finally
        {
            if (colPtr != IntPtr.Zero)
            {
                Marshal.Release(colPtr);
            }
        }
    }

    private static IntPtr CreateJumpLink(string exe, string arguments, string title, string iconPath)
    {
        IntPtr linkPtr = IntPtr.Zero;
        IntPtr storePtr = IntPtr.Zero;
        IntPtr titlePtr = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(ClsidShellLink, IntPtr.Zero, InProcessServer, IidShellLinkW, out linkPtr) != 0
                || linkPtr == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            var link = (IShellLinkW)ComWrappers.GetOrCreateObjectForComInstance(linkPtr, CreateObjectFlags.None);
            link.SetPath(exe);
            link.SetArguments(arguments);
            link.SetIconLocation(iconPath, 0);
            link.SetDescription(title);

            if (Marshal.QueryInterface(linkPtr, in IidPropertyStore, out storePtr) == 0 && storePtr != IntPtr.Zero)
            {
                var store = (IPropertyStore)ComWrappers.GetOrCreateObjectForComInstance(storePtr, CreateObjectFlags.None);
                titlePtr = Marshal.StringToCoTaskMemUni(title);
                var pv = new PropVariant { Vt = 31 /* VT_LPWSTR */, Data1 = titlePtr };
                store.SetValue(PkeyTitle, pv);
                store.Commit();
            }

            IntPtr result = linkPtr;
            linkPtr = IntPtr.Zero;
            return result;
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
        finally
        {
            if (titlePtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(titlePtr);
            }
            if (storePtr != IntPtr.Zero)
            {
                Marshal.Release(storePtr);
            }
            if (linkPtr != IntPtr.Zero)
            {
                Marshal.Release(linkPtr);
            }
        }
    }

    // --- Circular avatar .ico generation ----------------------------------------

    private static async Task<string?> EnsureChatIconAsync(string iconDir, JumpChat chat, bool dark)
    {
        if (chat.AvatarPath.Length > 0 && File.Exists(chat.AvatarPath))
        {
            string? photoIco = await BuildCircularFileIconAsync(iconDir, chat.AvatarPath).ConfigureAwait(false);
            if (photoIco is not null)
            {
                return photoIco;
            }
        }
        return await BuildFaceIconAsync(iconDir, chat.Id, chat.Title, chat.IsGroup, dark).ConfigureAwait(false);
    }

    private static async Task<string?> BuildCircularFileIconAsync(string iconDir, string sourcePath)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists || info.Length == 0)
            {
                return null;
            }
            // Content-stamped filename forces Windows Explorer to refresh its
            // Jump List icon cache immediately whenever an avatar changes.
            string hash = ShortHash($"v1|file|{sourcePath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}");
            string target = Path.Combine(iconDir, $"av_{hash}.ico");
            if (File.Exists(target))
            {
                return target;
            }

            byte[] raw = await File.ReadAllBytesAsync(sourcePath).ConfigureAwait(false);
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(raw.AsBuffer());
            input.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);

            uint rawW = decoder.PixelWidth;
            uint rawH = decoder.PixelHeight;
            uint orientedW = decoder.OrientedPixelWidth;
            uint orientedH = decoder.OrientedPixelHeight;
            uint shortSide = Math.Min(orientedW, orientedH);
            if (shortSide == 0)
            {
                return null;
            }

            var frames = new List<(byte Size, byte[] Png)>(JumpIconSizes.Length);
            foreach (byte size in JumpIconSizes)
            {
                double factor = (double)size / shortSide;
                uint scaledRawW = Math.Max(size, (uint)Math.Round(rawW * factor));
                uint scaledRawH = Math.Max(size, (uint)Math.Round(rawH * factor));
                uint scaledOrientedW = Math.Max(size, (uint)Math.Round(orientedW * factor));
                uint scaledOrientedH = Math.Max(size, (uint)Math.Round(orientedH * factor));
                var transform = new BitmapTransform
                {
                    ScaledWidth = scaledRawW,
                    ScaledHeight = scaledRawH,
                    Bounds = new BitmapBounds
                    {
                        X = (scaledOrientedW - size) / 2,
                        Y = (scaledOrientedH - size) / 2,
                        Width = size,
                        Height = size,
                    },
                    InterpolationMode = BitmapInterpolationMode.Fant,
                };
                PixelDataProvider provider = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Straight,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.ColorManageToSRgb);
                byte[] bgra = provider.DetachPixelData();
                ApplyCircularMask(bgra, size);
                byte[] png = await EncodePngAsync(bgra, size).ConfigureAwait(false);
                frames.Add((size, png));
            }

            WriteIcoAtomic(target, PackIco(frames));
            return target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<string?> BuildFaceIconAsync(string iconDir, string id, string title, bool group, bool dark)
    {
        try
        {
            (Color Top, Color Low, Color Ink) colours = Faces.Colours(id, dark);
            string initials = group ? "" : ExtractInitials(title);
            string target = Path.Combine(iconDir, $"in_{FaceHash("ico", initials, group, colours)}.ico");
            if (File.Exists(target))
            {
                return target;
            }

            var frames = new List<(byte Size, byte[] Png)>(JumpIconSizes.Length);
            foreach (byte size in JumpIconSizes)
            {
                byte[] png = await EncodePngAsync(DrawFace(initials, group, size, colours), size).ConfigureAwait(false);
                frames.Add((size, png));
            }

            WriteIcoAtomic(target, PackIco(frames));
            return target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>What a drawn face's file is named by: all that it shows.</summary>
    private static string FaceHash(string kind, string initials, bool group, (Color Top, Color Low, Color Ink) colours) =>
        ShortHash($"v2|{kind}|{(group ? "group" : initials)}|{colours.Top}|{colours.Low}|{colours.Ink}");

    /// <summary>Who has no picture (Faces.cs), as pixels: a round ground of
    /// their colour, and on it a group's icon, a person's initials, or a
    /// silhouette.</summary>
    private static byte[] DrawFace(string initials, bool group, int size, (Color Top, Color Low, Color Ink) colours)
    {
        float[] ink = initials.Length > 0
            ? TextCoverageForSide(initials, size)
            : ShapeCover.Of(group ? FluentIcons.Filled.People : FluentIcons.Filled.Person, size, 0.58);
        var bgra = new byte[size * size * 4];
        double center = (size - 1) * 0.5;
        double radius = size * 0.5 - 0.5;
        for (int y = 0; y < size; y++)
        {
            double down = (double)y / (size - 1);
            double groundR = colours.Top.R + ((colours.Low.R - colours.Top.R) * down);
            double groundG = colours.Top.G + ((colours.Low.G - colours.Top.G) * down);
            double groundB = colours.Top.B + ((colours.Low.B - colours.Top.B) * down);
            double dy = y - center;
            int row = y * size;
            for (int x = 0; x < size; x++)
            {
                double dx = x - center;
                double cover = Math.Clamp(radius + 0.5 - Math.Sqrt((dx * dx) + (dy * dy)), 0.0, 1.0);
                if (cover <= 0.0)
                {
                    continue;
                }
                double t = Math.Min(1, ink[row + x]);
                int idx = (row + x) * 4;
                bgra[idx + 0] = (byte)Math.Round(groundB + ((colours.Ink.B - groundB) * t));
                bgra[idx + 1] = (byte)Math.Round(groundG + ((colours.Ink.G - groundG) * t));
                bgra[idx + 2] = (byte)Math.Round(groundR + ((colours.Ink.R - groundR) * t));
                bgra[idx + 3] = (byte)Math.Round(cover * 255.0);
            }
        }
        return bgra;
    }

    private static float[] TextCoverageForSide(string text, int side)
    {
        var coverage = new float[side * side];
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = side,
            Height = -side,
            Planes = 1,
            BitCount = 32,
        };
        IntPtr bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr oldBitmap = SelectObject(dc, bitmap);
        // As in the window; a little larger where they are tiny.
        int fontHeight = (int)Math.Round(side * (side < 48 ? 0.44 : 0.38));
        IntPtr font = CreateFontW(-fontHeight, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, AntialiasedQuality, 0, "Segoe UI");
        IntPtr oldFont = SelectObject(dc, font);
        SetTextColor(dc, 0x00FFFFFF);
        SetBkMode(dc, Transparent);
        var rect = new Rect { Left = 0, Top = 0, Right = side, Bottom = side };
        DrawTextW(dc, text, -1, ref rect, DtCenter | DtVCenter | DtSingleLine);
        GdiFlush();
        var drawn = new int[side * side];
        Marshal.Copy(bits, drawn, 0, drawn.Length);
        for (int i = 0; i < drawn.Length; i++)
        {
            coverage[i] = (drawn[i] & 0xFF) / 255f;
        }
        SelectObject(dc, oldFont);
        SelectObject(dc, oldBitmap);
        DeleteObject(font);
        DeleteObject(bitmap);
        DeleteDC(dc);
        return coverage;
    }

    private static string ExtractInitials(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "";
        }
        var letters = new List<string>(2);
        foreach (string part in title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (Rune rune in part.EnumerateRunes())
            {
                if (Rune.IsLetter(rune))
                {
                    letters.Add(Rune.ToUpper(rune, CultureInfo.CurrentCulture).ToString());
                    break;
                }
            }
            if (letters.Count == 2)
            {
                break;
            }
        }
        return string.Concat(letters);
    }

    private static void ApplyCircularMask(byte[] bgra, int size)
    {
        double center = (size - 1) * 0.5;
        double radius = size * 0.5 - 0.5;
        for (int y = 0; y < size; y++)
        {
            double dy = y - center;
            int row = y * size;
            for (int x = 0; x < size; x++)
            {
                double dx = x - center;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double cover = Math.Clamp(radius + 0.5 - dist, 0.0, 1.0);
                int idx = (row + x) * 4;
                if (cover <= 0.0)
                {
                    bgra[idx + 0] = 0;
                    bgra[idx + 1] = 0;
                    bgra[idx + 2] = 0;
                    bgra[idx + 3] = 0;
                }
                else if (cover < 1.0)
                {
                    bgra[idx + 3] = (byte)Math.Round(bgra[idx + 3] * cover);
                }
            }
        }
    }

    private static async Task<byte[]> EncodePngAsync(byte[] bgraStraight, uint size)
    {
        using var mem = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, mem);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            size,
            size,
            96,
            96,
            bgraStraight);
        await encoder.FlushAsync();
        var png = new byte[(int)mem.Size];
        mem.Seek(0);
        using Stream read = mem.AsStreamForRead();
        await read.ReadExactlyAsync(png).ConfigureAwait(false);
        return png;
    }

    private static byte[] PackIco(IReadOnlyList<(byte Size, byte[] Png)> frames)
    {
        int headerSize = 6 + frames.Count * 16;
        int totalSize = headerSize + frames.Sum(f => f.Png.Length);
        var ico = new byte[totalSize];
        ico[2] = 1; // ICONDIR.idType = 1 (ICO)
        ico[4] = (byte)frames.Count;
        ico[5] = (byte)(frames.Count >> 8);
        int offset = headerSize;
        for (int i = 0; i < frames.Count; i++)
        {
            (byte size, byte[] png) = frames[i];
            int entry = 6 + i * 16;
            ico[entry + 0] = size;
            ico[entry + 1] = size;
            ico[entry + 4] = 1;  // wPlanes
            ico[entry + 6] = 32; // wBitCount
            BitConverter.TryWriteBytes(ico.AsSpan(entry + 8, 4), (uint)png.Length);
            BitConverter.TryWriteBytes(ico.AsSpan(entry + 12, 4), (uint)offset);
            System.Buffer.BlockCopy(png, 0, ico, offset, png.Length);
            offset += png.Length;
        }
        return ico;
    }

    private static void WriteIcoAtomic(string target, byte[] data)
    {
        string tmp = target + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, target, overwrite: true);
    }

    private static void PruneUnusedIcons(string iconDir, HashSet<string> activeIcons)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(iconDir, "*.ico"))
            {
                if (!activeIcons.Contains(file))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (Exception)
                    {
                        // Explorer may momentarily hold a handle on a previous icon.
                    }
                }
            }
        }
        catch (Exception)
        {
            // Directory cleanup is best-effort.
        }
    }

    private static string ShortHash(string value)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid FmtId;
        public uint Pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr Data1;
        public IntPtr Data2;
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E")]
    internal partial interface ICustomDestinationList
    {
        void SetAppID(string pszAppID);
        [PreserveSig]
        int BeginList(out uint pcMinSlots, in Guid riid, out IntPtr ppv);
        void AppendCategory(string pszCategory, IntPtr poa);
        void AppendKnownCategory(int category);
        void AddUserTasks(IntPtr poa);
        void CommitList();
        void GetRemovedDestinations(in Guid riid, out IntPtr ppv);
        void DeleteList(string? pszAppID);
        void AbortList();
    }

    [GeneratedComInterface]
    [Guid("5632B1A4-E38A-400A-928A-D4CD63230295")]
    internal partial interface IObjectCollection
    {
        // IObjectArray
        void GetCount(out uint pcObjects);
        void GetAt(uint uiIndex, in Guid riid, out IntPtr ppv);
        // IObjectCollection
        void AddObject(IntPtr punk);
        void AddFromArray(IntPtr poaSource);
        void RemoveObjectAt(uint uiIndex);
        void Clear();
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        void GetPath(IntPtr pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription(IntPtr pszName, int cch);
        void SetDescription(string pszName);
        void GetWorkingDirectory(IntPtr pszDir, int cch);
        void SetWorkingDirectory(string pszDir);
        void GetArguments(IntPtr pszArgs, int cch);
        void SetArguments(string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(IntPtr pszIconPath, int cch, out int piIcon);
        void SetIconLocation(string pszIconPath, int iIcon);
        void SetRelativePath(string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath(string pszFile);
    }

    [GeneratedComInterface]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    internal partial interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(in PropertyKey key, out PropVariant pv);
        void SetValue(in PropertyKey key, in PropVariant propvar);
        void Commit();
    }
}
