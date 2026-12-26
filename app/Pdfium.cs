using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// PDFium, Chrome's PDF engine (pdfium.dll, from the
/// bblanchon.PDFium.Win32 package): a PDF's pages drawn, and their text with
/// where each letter sits, which Windows' own reader doesn't give. PDFium is
/// used from one thread at a time, so every call runs on a thread of its own
/// here; what it returns comes back to whoever awaited it.
/// </summary>
internal static partial class Pdfium
{
    private const string Library = "pdfium";

    [LibraryImport(Library)]
    internal static partial void FPDF_InitLibrary();

    [LibraryImport(Library)]
    internal static partial IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, IntPtr password);

    [LibraryImport(Library)]
    internal static partial void FPDF_CloseDocument(IntPtr document);

    [LibraryImport(Library)]
    internal static partial uint FPDF_GetLastError();

    [LibraryImport(Library)]
    internal static partial int FPDF_GetPageCount(IntPtr document);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PageSize
    {
        public float Width;
        public float Height;
    }

    [LibraryImport(Library)]
    internal static partial int FPDF_GetPageSizeByIndexF(IntPtr document, int index, out PageSize size);

    [LibraryImport(Library)]
    internal static partial IntPtr FPDF_LoadPage(IntPtr document, int index);

    [LibraryImport(Library)]
    internal static partial void FPDF_ClosePage(IntPtr page);

    [LibraryImport(Library)]
    internal static partial float FPDF_GetPageWidthF(IntPtr page);

    [LibraryImport(Library)]
    internal static partial float FPDF_GetPageHeightF(IntPtr page);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool FPDF_PageToDevice(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate,
        double pageX, double pageY, out int deviceX, out int deviceY);

    [LibraryImport(Library)]
    internal static partial IntPtr FPDFText_LoadPage(IntPtr page);

    [LibraryImport(Library)]
    internal static partial void FPDFText_ClosePage(IntPtr text);

    [LibraryImport(Library)]
    internal static partial int FPDFText_CountChars(IntPtr text);

    [LibraryImport(Library)]
    internal static partial uint FPDFText_GetUnicode(IntPtr text, int index);

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectF
    {
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
    }

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool FPDFText_GetLooseCharBox(IntPtr text, int index, out RectF rect);

    [LibraryImport(Library)]
    private static partial int FPDFPage_CountObjects(IntPtr page);

    [LibraryImport(Library)]
    private static partial IntPtr FPDFPage_GetObject(IntPtr page, int index);

    [LibraryImport(Library)]
    private static partial int FPDFPageObj_GetType(IntPtr item);

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FPDFPageObj_GetBounds(IntPtr item, out float left, out float bottom, out float right, out float top);

    [StructLayout(LayoutKind.Sequential)]
    private struct Matrix
    {
        public float A;
        public float B;
        public float C;
        public float D;
        public float E;
        public float F;
    }

    [LibraryImport(Library)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FPDFPageObj_GetMatrix(IntPtr item, out Matrix matrix);

    [LibraryImport(Library)]
    private static partial int FPDFFormObj_CountObjects(IntPtr form);

    [LibraryImport(Library)]
    private static partial IntPtr FPDFFormObj_GetObject(IntPtr form, uint index);

    private const int ImageObject = 3;
    private const int FormObject = 5;

    [LibraryImport(Library)]
    internal static partial IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [LibraryImport(Library)]
    internal static partial void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Library)]
    internal static partial void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY,
        int rotate, int flags);

    [LibraryImport(Library)]
    internal static partial IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

    [LibraryImport(Library)]
    internal static partial int FPDFBitmap_GetStride(IntPtr bitmap);

    [LibraryImport(Library)]
    internal static partial void FPDFBitmap_Destroy(IntPtr bitmap);

    /// <summary>FPDF_GetLastError's "it wants a password".</summary>
    internal const uint ErrorPassword = 4;

    /// <summary>Annotations (form fields, stamps) drawn too.</summary>
    internal const int RenderAnnotations = 0x01;

    // --- the thread PDFium runs on ------------------------------------------------

    private static readonly object WorkLock = new();
    private static readonly Queue<Action> HighWork = new();
    private static readonly Queue<Action> LowWork = new();
    private static readonly SemaphoreSlim WorkReady = new(0);
    private static readonly Lazy<Thread> Worker = new(() =>
    {
        var thread = new Thread(() =>
        {
            FPDF_InitLibrary();
            while (true)
            {
                WorkReady.Wait();
                Action? job;
                lock (WorkLock)
                {
                    if (!HighWork.TryDequeue(out job))
                    {
                        LowWork.TryDequeue(out job);
                    }
                }
                job?.Invoke();
            }
        })
        {
            IsBackground = true,
            Name = "PDFium",
        };
        thread.Start();
        return thread;
    });

    /// <summary>Runs on PDFium's thread; its answer (or what it threw) comes back.
    /// Background jobs (OCR, chat card previews) pass <paramref name="lowPriority"/>
    /// so interactive opens, scrolls and zooms always run ahead of them.</summary>
    internal static Task<T> Run<T>(Func<T> job, bool lowPriority = false)
    {
        _ = Worker.Value;
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void RunJob()
        {
            try
            {
                done.SetResult(job());
            }
            catch (Exception error)
            {
                done.SetException(error);
            }
        }
        lock (WorkLock)
        {
            (lowPriority ? LowWork : HighWork).Enqueue(RunJob);
        }
        WorkReady.Release();
        return done.Task;
    }

    /// <summary>The size a page shows at, in points. PDFium's width and height
    /// already account for the page's built-in /Rotate entry.</summary>
    internal static (double Width, double Height) ShownSize(IntPtr page) =>
        (Sane(FPDF_GetPageWidthF(page)), Sane(FPDF_GetPageHeightF(page)));

    /// <summary>A side as a number that can be reckoned with, whatever the
    /// file says (the format's own most is 14400).</summary>
    private static double Sane(float points) => float.IsFinite(points) ? Math.Clamp(points, 1, 20000) : 612;

    /// <summary>A PDF's pages by their sizes, without loading what is on them.
    /// The first so many: no document has more, only a file made to keep
    /// this busy.</summary>
    internal static List<(double Width, double Height)> PageSizes(IntPtr document)
    {
        const int most = 20_000;
        int count = Math.Clamp(FPDF_GetPageCount(document), 0, most);
        var pages = new List<(double, double)>(count);
        for (int index = 0; index < count; index++)
        {
            pages.Add(FPDF_GetPageSizeByIndexF(document, index, out PageSize size) != 0 ? (Sane(size.Width), Sane(size.Height)) : (612, 792));
        }
        return pages;
    }

    /// <summary>A file in memory PDFium can keep, read straight there. The one
    /// who asked frees it.</summary>
    internal static (IntPtr Memory, int Length) ReadIn(string path)
    {
        using FileStream file = File.OpenRead(path);
        int length = checked((int)Math.Min(file.Length, Array.MaxLength));
        IntPtr memory = Marshal.AllocHGlobal(Math.Max(1, length));
        try
        {
            unsafe
            {
                file.ReadExactly(new Span<byte>((void*)memory, length));
            }
            return (memory, length);
        }
        catch
        {
            Marshal.FreeHGlobal(memory);
            throw;
        }
    }

    /// <summary>Renders an already-loaded page onto a white BGRA bitmap, optionally
    /// returning only its upper rows (when <paramref name="maxHeightRatio"/> is set).</summary>
    internal static PdfBitmap? RenderPage(IntPtr page, double pageWidth, double pageHeight, int width, double maxHeightRatio = 0)
    {
        width = Math.Clamp(width, 16, 6000);
        int fullHeight = Math.Clamp((int)Math.Round(width * pageHeight / pageWidth), 16, 12000);
        int height = maxHeightRatio > 0 ? Math.Clamp((int)(width * maxHeightRatio), 16, fullHeight) : fullHeight;
        return Draw(page, width, height, 0, 0, width, fullHeight);
    }

    /// <summary>Renders a part of an already-loaded page, <paramref name="width"/>
    /// pixels wide, onto a white BGRA bitmap.</summary>
    internal static PdfBitmap? RenderArea(IntPtr page, double pageWidth, double pageHeight, PdfArea area, int width)
    {
        width = Math.Clamp(width, 16, 6000);
        double fullWidth = width / (double)area.Width;
        double fullHeight = fullWidth * pageHeight / pageWidth;
        int height = Math.Clamp((int)Math.Round(fullHeight * area.Height), 16, 12000);
        return Draw(page, width, height, -(int)Math.Round(fullWidth * area.Left), -(int)Math.Round(fullHeight * area.Top),
            (int)Math.Round(fullWidth), (int)Math.Round(fullHeight));
    }

    /// <summary>The page drawn <paramref name="fullWidth"/> by <paramref name="fullHeight"/>
    /// with its corner at left, top, and what of it is on the bitmap.</summary>
    private static PdfBitmap? Draw(IntPtr page, int width, int height, int left, int top, int fullWidth, int fullHeight)
    {
        IntPtr bitmap = FPDFBitmap_Create(width, height, 1);
        if (bitmap == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            FPDF_RenderPageBitmap(bitmap, page, left, top, fullWidth, fullHeight, 0, RenderAnnotations);
            int stride = FPDFBitmap_GetStride(bitmap);
            IntPtr buffer = FPDFBitmap_GetBuffer(bitmap);
            if (buffer == IntPtr.Zero || stride < width * 4)
            {
                return null;
            }
            byte[] pixels = new byte[width * height * 4];
            for (int row = 0; row < height; row++)
            {
                Marshal.Copy(buffer + row * stride, pixels, row * width * 4, width * 4);
            }
            return new PdfBitmap(width, height, pixels);
        }
        finally
        {
            FPDFBitmap_Destroy(bitmap);
        }
    }

    /// <summary>Where a loaded page's pictures are, those inside its forms
    /// (a page placed on a page) too; specks aside.</summary>
    internal static List<PdfArea> Pictures(IntPtr page, double pageWidth, double pageHeight)
    {
        var pictures = new List<PdfArea>();
        int across = (int)Math.Round(pageWidth * 8);
        int down = (int)Math.Round(pageHeight * 8);
        // A form can hold another many times over: so many are looked at.
        int looks = 20_000;
        void Look(IntPtr item, Matrix[] into)
        {
            if (--looks < 0)
            {
                return;
            }
            int kind = item == IntPtr.Zero ? 0 : FPDFPageObj_GetType(item);
            if (kind == FormObject && into.Length < 8 && FPDFPageObj_GetMatrix(item, out Matrix matrix))
            {
                // What is in a form is placed by the form's own matrix first.
                Matrix[] inner = new Matrix[into.Length + 1];
                inner[0] = matrix;
                into.CopyTo(inner, 1);
                int count = FPDFFormObj_CountObjects(item);
                for (int index = 0; index < count && looks > 0; index++)
                {
                    Look(FPDFFormObj_GetObject(item, (uint)index), inner);
                }
            }
            if (kind != ImageObject || !FPDFPageObj_GetBounds(item, out float left, out float bottom, out float right, out float top))
            {
                return;
            }
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach ((float cornerX, float cornerY) in new[] { (left, top), (right, top), (left, bottom), (right, bottom) })
            {
                (float x, float y) = (cornerX, cornerY);
                foreach (Matrix by in into)
                {
                    (x, y) = (by.A * x + by.C * y + by.E, by.B * x + by.D * y + by.F);
                }
                FPDF_PageToDevice(page, 0, 0, across, down, 0, x, y, out int shownX, out int shownY);
                minX = Math.Min(minX, (float)shownX / across);
                minY = Math.Min(minY, (float)shownY / down);
                maxX = Math.Max(maxX, (float)shownX / across);
                maxY = Math.Max(maxY, (float)shownY / down);
            }
            var area = new PdfArea(Math.Max(0, minX), Math.Max(0, minY), Math.Min(1, maxX), Math.Min(1, maxY));
            if (area.Width > 0 && area.Height > 0 && area.Width * area.Height > 0.0001f)
            {
                pictures.Add(area);
            }
        }
        int items = FPDFPage_CountObjects(page);
        for (int index = 0; index < items && looks > 0; index++)
        {
            Look(FPDFPage_GetObject(page, index), Array.Empty<Matrix>());
        }
        return pictures;
    }
}

/// <summary>Why a PDF couldn't be opened, as PDFium says.</summary>
internal sealed class PdfiumException(uint code) : Exception($"PDFium error {code}")
{
    public uint Code { get; } = code;
    public bool NeedsPassword => Code == Pdfium.ErrorPassword;
}

/// <summary>A page drawn: its pixels, blue-green-red-alpha, row after row.</summary>
internal sealed record PdfBitmap(int Width, int Height, byte[] Pixels);

/// <summary>A page's text, one UTF-16 unit for each of PDFium's letters,
/// and where each sits: left, top, right, bottom as parts of the page's
/// width and height (0 to 1, from its top left as shown); NaN for a letter
/// with no place (a line's end PDFium adds).</summary>
internal sealed record PdfText(string Text, float[] Boxes)
{
    public static readonly PdfText Empty = new("", []);

    /// <summary>Where the page has words that aren't in this text but in
    /// pictures, for OCR to read (PdfPictures).</summary>
    public IReadOnlyList<PdfArea> Unread { get; init; } = Array.Empty<PdfArea>();

    public bool HasBox(int index) => !float.IsNaN(Boxes[index * 4]);
}

/// <summary>An open PDF. Its file is read whole into memory PDFium keeps
/// until it is closed.</summary>
internal sealed class PdfiumDocument : IDisposable
{
    private IntPtr _document;
    private IntPtr _memory;
    private int _closed;

    /// <summary>Each page's size as shown, in points.</summary>
    public IReadOnlyList<(double Width, double Height)> Pages { get; }

    private PdfiumDocument(IntPtr document, IntPtr memory, List<(double, double)> pages)
    {
        _document = document;
        _memory = memory;
        Pages = pages;
    }

    ~PdfiumDocument() => Dispose();

    /// <summary>Opens a PDF; throws PdfiumException (NeedsPassword for a
    /// locked one) when it can't.</summary>
    public static Task<PdfiumDocument> OpenAsync(string path, string? password = null) => Pdfium.Run(() =>
    {
        (IntPtr memory, int length) = Pdfium.ReadIn(path);
        IntPtr secret = password is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(password);
        IntPtr document;
        try
        {
            document = Pdfium.FPDF_LoadMemDocument64(memory, (nuint)length, secret);
        }
        finally
        {
            if (secret != IntPtr.Zero)
            {
                Marshal.ZeroFreeCoTaskMemUTF8(secret);
            }
        }
        if (document == IntPtr.Zero)
        {
            uint code = Pdfium.FPDF_GetLastError();
            Marshal.FreeHGlobal(memory);
            throw new PdfiumException(code);
        }
        return new PdfiumDocument(document, memory, Pdfium.PageSizes(document));
    });

    /// <summary>Renders only a PDF's first page without loading every page's
    /// metadata — used for chat bubble and send-preview thumbnails.</summary>
    public static async Task<PdfBitmap?> RenderFirstPageAsync(string path, int width, double maxHeightRatio = 0) =>
        (await RenderFirstPageWithCountAsync(path, width, maxHeightRatio, lowPriority: true))?.Bitmap;

    private const long LargestByItself = 128L * 1024 * 1024;

    /// <summary>Renders a PDF's first page along with its total page count.</summary>
    public static Task<(PdfBitmap Bitmap, int PageCount)?> RenderFirstPageWithCountAsync(
        string path,
        int width,
        double maxHeightRatio = 0,
        bool lowPriority = true) => Pdfium.Run<(PdfBitmap Bitmap, int PageCount)?>(() =>
    {
        // Drawn by itself, for a file that only just came: not a huge one.
        if (lowPriority && new FileInfo(path).Length > LargestByItself)
        {
            return null;
        }
        (IntPtr memory, int length) = Pdfium.ReadIn(path);
        IntPtr document = Pdfium.FPDF_LoadMemDocument64(memory, (nuint)length, IntPtr.Zero);
        if (document == IntPtr.Zero)
        {
            Marshal.FreeHGlobal(memory);
            return null;
        }
        try
        {
            int pageCount = Pdfium.FPDF_GetPageCount(document);
            if (pageCount <= 0)
            {
                return null;
            }
            IntPtr page = Pdfium.FPDF_LoadPage(document, 0);
            if (page == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                (double pageWidth, double pageHeight) = Pdfium.ShownSize(page);
                return Pdfium.RenderPage(page, pageWidth, pageHeight, width, maxHeightRatio) is PdfBitmap drawn
                    ? (drawn, pageCount)
                    : null;
            }
            finally
            {
                Pdfium.FPDF_ClosePage(page);
            }
        }
        finally
        {
            Pdfium.FPDF_CloseDocument(document);
            Marshal.FreeHGlobal(memory);
        }
    }, lowPriority);

    /// <summary>A page drawn <paramref name="width"/> pixels wide, on white.</summary>
    public Task<PdfBitmap?> RenderAsync(int index, int width) => Pdfium.Run<PdfBitmap?>(() =>
    {
        IntPtr document = _document;
        if (Volatile.Read(ref _closed) != 0 || document == IntPtr.Zero || index < 0 || index >= Pages.Count)
        {
            return null;
        }
        (double pageWidth, double pageHeight) = Pages[index];
        IntPtr page = Pdfium.FPDF_LoadPage(document, index);
        if (page == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return Pdfium.RenderPage(page, pageWidth, pageHeight, width);
        }
        finally
        {
            Pdfium.FPDF_ClosePage(page);
        }
    });

    /// <summary>A part of a page drawn <paramref name="width"/> pixels wide,
    /// on white, after whatever else there is to draw.</summary>
    public Task<PdfBitmap?> RenderAreaAsync(int index, PdfArea area, int width) => Pdfium.Run<PdfBitmap?>(() =>
    {
        IntPtr document = _document;
        if (Volatile.Read(ref _closed) != 0 || document == IntPtr.Zero || index < 0 || index >= Pages.Count)
        {
            return null;
        }
        (double pageWidth, double pageHeight) = Pages[index];
        IntPtr page = Pdfium.FPDF_LoadPage(document, index);
        if (page == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return Pdfium.RenderArea(page, pageWidth, pageHeight, area, width);
        }
        finally
        {
            Pdfium.FPDF_ClosePage(page);
        }
    }, lowPriority: true);

    /// <summary>A page's text and where each letter sits, and where it has
    /// more of it in pictures.</summary>
    public Task<PdfText> TextAsync(int index) => Pdfium.Run(() =>
    {
        IntPtr document = _document;
        if (Volatile.Read(ref _closed) != 0 || document == IntPtr.Zero || index < 0 || index >= Pages.Count)
        {
            return PdfText.Empty;
        }
        IntPtr page = Pdfium.FPDF_LoadPage(document, index);
        if (page == IntPtr.Zero)
        {
            return PdfText.Empty;
        }
        IntPtr text = Pdfium.FPDFText_LoadPage(page);
        try
        {
            if (text == IntPtr.Zero)
            {
                return PdfText.Empty;
            }
            int count = Math.Clamp(Pdfium.FPDFText_CountChars(text), 0, 2_000_000);
            var letters = new char[count];
            float[] boxes = new float[count * 4];
            // Places worked out on a page this many times its size in points,
            // then as parts of it: fine enough for a letter's edge.
            (double pageWidth, double pageHeight) = Pages[index];
            int across = (int)Math.Round(pageWidth * 8);
            int down = (int)Math.Round(pageHeight * 8);
            for (int at = 0; at < count; at++)
            {
                uint code = Pdfium.FPDFText_GetUnicode(text, at);
                letters[at] = code is 0 or > 0xFFFF ? '\uFFFD' : (char)code;
                if (code is '\r' or '\n' || !Pdfium.FPDFText_GetLooseCharBox(text, at, out Pdfium.RectF box)
                    || box.Right <= box.Left || box.Top <= box.Bottom)
                {
                    boxes[at * 4] = boxes[at * 4 + 1] = boxes[at * 4 + 2] = boxes[at * 4 + 3] = float.NaN;
                    continue;
                }
                Pdfium.FPDF_PageToDevice(page, 0, 0, across, down, 0, box.Left, box.Top, out int x1, out int y1);
                Pdfium.FPDF_PageToDevice(page, 0, 0, across, down, 0, box.Right, box.Bottom, out int x2, out int y2);
                boxes[at * 4] = (float)Math.Min(x1, x2) / across;
                boxes[at * 4 + 1] = (float)Math.Min(y1, y2) / down;
                boxes[at * 4 + 2] = (float)Math.Max(x1, x2) / across;
                boxes[at * 4 + 3] = (float)Math.Max(y1, y2) / down;
            }
            return PdfPictures.Look(new string(letters), boxes, Pdfium.Pictures(page, pageWidth, pageHeight));
        }
        finally
        {
            if (text != IntPtr.Zero)
            {
                Pdfium.FPDFText_ClosePage(text);
            }
            Pdfium.FPDF_ClosePage(page);
        }
    });

    /// <summary>Let go of, on PDFium's thread after whatever it is doing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }
        GC.SuppressFinalize(this);
        IntPtr document = _document;
        IntPtr memory = _memory;
        _document = IntPtr.Zero;
        _memory = IntPtr.Zero;
        if (document == IntPtr.Zero && memory == IntPtr.Zero)
        {
            return;
        }
        _ = Pdfium.Run(() =>
        {
            if (document != IntPtr.Zero)
            {
                Pdfium.FPDF_CloseDocument(document);
            }
            if (memory != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(memory);
            }
            return true;
        });
    }
}
