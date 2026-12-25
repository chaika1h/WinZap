using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Media.Capture.Frames;
using WinRT;

namespace WinZap;

/// <summary>
/// A camera frame's pixels, read where Windows holds them, by its own
/// interfaces and not by .NET's objects for them (whose projection has no way
/// to the bytes of a buffer anyhow). Each of those (a
/// SoftwareBitmap, a BitmapBuffer) tells .NET of 1.2 MB it holds, given back
/// only when it is collected: with thirty frames a second .NET collected all
/// of its memory several times a second, the whole app standing still
/// meanwhile, and the call's window could hardly be dragged.
/// </summary>
internal static unsafe class CameraBitmap
{
    private static readonly Guid FrameReference = new(0xF6B88641, 0xF0DC, 0x4044, 0x8D, 0xC9, 0x96, 0x1C, 0xED, 0xD0, 0x5B, 0xAD);
    private static readonly Guid Bitmap = new(0x689E0708, 0x7EEF, 0x483F, 0x96, 0x3F, 0xDA, 0x93, 0x88, 0x18, 0xE0, 0x73);
    private static readonly Guid MemoryBuffer = new(0xFBC4DD2A, 0x245B, 0x11E4, 0xAF, 0x98, 0x68, 0x94, 0x23, 0x26, 0x0C, 0xF8);
    private static readonly Guid MemoryBufferByteAccess = new(0x5B0D3235, 0x4DBA, 0x4D44, 0x86, 0x5E, 0x8F, 0x1D, 0x0E, 0x4F, 0xD0, 0x4D);
    private static readonly Guid Closable = new(0x30D5A829, 0x7FA4, 0x4026, 0x83, 0xBB, 0xD7, 0x5B, 0xAE, 0x4E, 0xA9, 0x9E);

    // Where each method is in its interface: after IUnknown's three, and
    // IInspectable's three (IMemoryBufferByteAccess hasn't got those).
    private const int FrameGetVideoMediaFrame = 12;
    private const int VideoGetSoftwareBitmap = 8;
    private const int BitmapGetPixelFormat = 6;
    private const int BitmapGetPixelWidth = 8;
    private const int BitmapGetPixelHeight = 9;
    private const int BitmapLockBuffer = 15;
    private const int BufferGetPlaneDescription = 7;
    private const int MemoryCreateReference = 6;
    private const int BytesGetBuffer = 3;
    private const int ClosableClose = 6;

    /// <summary>The frame's pixels: its light, then its colours (NV12),
    /// there till the reading returns.</summary>
    public delegate void Reading(byte* start, uint length, BitmapPlaneDescription light, BitmapPlaneDescription colours, int width, int height);

    /// <summary>Whether it is NV12, and was read; a frame without a bitmap
    /// is nothing to read, which is all right too.</summary>
    public static bool Read(MediaFrameReference frame, Reading reading)
    {
        IntPtr reference = 0, video = 0, bitmap = 0;
        try
        {
            reference = Ask(((IWinRTObject)frame).NativeObject.ThisPtr, FrameReference);
            video = Get(reference, FrameGetVideoMediaFrame);
            bitmap = video == 0 ? 0 : Get(video, VideoGetSoftwareBitmap);
            if (bitmap == 0)
            {
                return true;
            }
            bool read = Read(bitmap, reading);
            if (!read)
            {
                // Left open: the caller takes it another way.
                Release(bitmap);
                bitmap = 0;
            }
            return read;
        }
        finally
        {
            // The bitmap is Windows' again at once.
            Close(bitmap);
            Release(video);
            Release(reference);
        }
    }

    /// <summary>One that .NET has an object for already.</summary>
    public static bool Read(SoftwareBitmap bitmap, Reading reading)
    {
        IntPtr own = Ask(((IWinRTObject)bitmap).NativeObject.ThisPtr, Bitmap);
        try
        {
            return Read(own, reading);
        }
        finally
        {
            Release(own);
            GC.KeepAlive(bitmap);
        }
    }

    private static bool Read(IntPtr bitmap, Reading reading)
    {
        if (Number(bitmap, BitmapGetPixelFormat) != (int)BitmapPixelFormat.Nv12)
        {
            return false;
        }
        IntPtr buffer = 0, memory = 0, held = 0, bytes = 0;
        try
        {
            int width = Number(bitmap, BitmapGetPixelWidth), height = Number(bitmap, BitmapGetPixelHeight);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Method(bitmap, BitmapLockBuffer))(bitmap, (int)BitmapBufferAccessMode.Read, &buffer));
            BitmapPlaneDescription light = Plane(buffer, 0), colours = Plane(buffer, 1);
            memory = Ask(buffer, MemoryBuffer);
            held = Get(memory, MemoryCreateReference);
            bytes = Ask(held, MemoryBufferByteAccess);
            byte* start;
            uint length;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, int>)Method(bytes, BytesGetBuffer))(bytes, &start, &length));
            reading(start, length, light, colours, width, height);
            return true;
        }
        finally
        {
            // The last taken first; closing the buffer gives up its lock.
            Release(bytes);
            Close(held);
            Release(memory);
            Close(buffer);
        }
    }

    private static void* Method(IntPtr of, int at) => (*(void***)of)[at];

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    /// <summary>The same object by another of its interfaces.</summary>
    private static IntPtr Ask(IntPtr of, Guid what)
    {
        Check(Marshal.QueryInterface(of, in what, out IntPtr got));
        return got;
    }

    /// <summary>What a method without arguments gives: an object, or none.</summary>
    private static IntPtr Get(IntPtr of, int method)
    {
        IntPtr got = 0;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Method(of, method))(of, &got));
        return got;
    }

    private static int Number(IntPtr of, int method)
    {
        int number = 0;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Method(of, method))(of, &number));
        return number;
    }

    private static BitmapPlaneDescription Plane(IntPtr buffer, int index)
    {
        BitmapPlaneDescription plane = default;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int, BitmapPlaneDescription*, int>)Method(buffer, BufferGetPlaneDescription))(buffer, index, &plane));
        return plane;
    }

    /// <summary>Closed (its lock given up, its memory back), and let go of.</summary>
    private static void Close(IntPtr what)
    {
        if (what == 0)
        {
            return;
        }
        if (Marshal.QueryInterface(what, in Closable, out IntPtr closable) >= 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Method(closable, ClosableClose))(closable);
            Release(closable);
        }
        Release(what);
    }

    private static void Release(IntPtr what)
    {
        if (what != 0)
        {
            Marshal.Release(what);
        }
    }
}
