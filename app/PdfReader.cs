using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace WinZap;

/// <summary>What the PDF reader asks of the window it lies over.</summary>
internal interface IPdfHost
{
    /// <summary>The window's outermost grid: the reader is put in it, over the rest.</summary>
    Grid Root { get; }

    /// <summary>The chat open behind the reader, if any.</summary>
    ChatItem? OpenChat { get; }

    /// <summary>The user's own profile picture.</summary>
    ImageSource? MyPicture { get; }

    string MyId { get; }

    /// <summary>Its chat, scrolled to it.</summary>
    void GoToMessage(MessageItem message);

    void Forward(MessageItem message);

    /// <summary>A copy of it where the user says; whether there is one now.</summary>
    Task<bool> SaveAs(MessageItem message, string path);

    /// <summary>The chat's message box, answering it.</summary>
    void Reply(MessageItem message);

    /// <summary>The quick reactions, to the message it is asked for.</summary>
    Flyout Reactions(Func<MessageItem?> message);

    /// <summary>The file in its own app.</summary>
    void OpenElsewhere(string path);

    /// <summary>WinZap is locked: what is open under it is neither seen nor used.</summary>
    bool Locked { get; }

    /// <summary>It came over the window, or leaves it (<see cref="PdfReader.IsOpen"/>).</summary>
    void CoverChanged(int fadeMs);

    /// <summary>The Media window is open under it: it was opened from there.</summary>
    bool FromMediaWindow { get; }

    /// <summary>It closed: the keyboard goes to what was under it.</summary>
    void FocusBehind();
}

/// <summary>
/// A PDF read in WinZap, as WhatsApp opens one, instead of in another app:
/// over the window as the photo viewer is, and in its looks: its pages run
/// down the middle, white as paper, drawn by PDFium (Chrome's PDF engine) only
/// near where you are, sharp at the zoom shown; over their foot lies one line
/// that goes away while it is read (PdfReader.Line.cs), with who sent it and
/// when, the pages small (PdfReader.Strip.cs), and what to do with it. Its words can be selected as in any reader: dragged over (from
/// one page into the next), a word by a double click, a line by a triple,
/// all by Ctrl+A; Ctrl+C or the right-click menu copies them. Ctrl+F finds
/// words in it, each place marked, the one gone to marked stronger; Ctrl and
/// the wheel, Ctrl +, Ctrl - and Ctrl 0 zoom. A locked one asks for its password.
/// What it needs of the window it lies over is all in <see cref="IPdfHost"/>.
/// </summary>
internal sealed partial class PdfReader(IPdfHost host)
{
    /// <summary>One page: its frame, picture and marks (what is selected or
    /// found), its size, its text once read, and the width in pixels it was
    /// last drawn at (0 while not drawn).</summary>
    private sealed class PdfPageView(Border frame, Image picture, Canvas marks, double width, double height)
    {
        public Border Frame { get; } = frame;
        public Image Picture { get; } = picture;
        public Canvas Marks { get; } = marks;
        public double Width { get; } = width;
        public double Height { get; } = height;
        public uint DrawnAt { get; set; }
        public PdfText? Text { get; set; }
        /// <summary>Its text as searched (PdfFind), folded once.</summary>
        public PdfFind.Folded? Folded { get; set; }
    }

    /// <summary>A place in the text: a page, and the gap before its letter at.</summary>
    private readonly record struct PdfCaret(int Page, int At) : IComparable<PdfCaret>
    {
        public int CompareTo(PdfCaret other) => Page != other.Page ? Page.CompareTo(other.Page) : At.CompareTo(other.At);
    }

    private Grid? _pdfViewer;
    private Grid _pdfStage = null!;
    private ScrollViewer _pdfScroll = null!;
    private StackPanel _pdfPages = null!;
    private ProgressRing _pdfRing = null!;
    private Border _pdfFailed = null!;
    private Border _pdfFailedLock = null!;
    private TextBlock _pdfFailedTitle = null!;
    private TextBlock _pdfFailedBody = null!;
    private PasswordBox _pdfPassword = null!;
    private Grid _pdfUnlockRow = null!;
    private HyperlinkButton _pdfElsewhere = null!;
    private readonly List<PdfPageView> _pdfViews = [];
    private PdfiumDocument? _pdf;
    private string _pdfPath = "";
    private MessageItem? _pdfMessage;
    private bool _pdfOpen;
    /// <summary>A document is showing (until it starts to close).</summary>
    public bool IsOpen => _pdfOpen;
    /// <summary>Bumped at each opening and closing: work for one before is dropped.</summary>
    private int _pdfGeneration;
    private bool _pdfDrawing;
    /// <summary>The zoom, the page's width across the reading width being 1.</summary>
    private double _pdfZoom = 1;
    private DispatcherTimer? _pdfRedraw;

    // Selecting.
    private PdfCaret? _pdfAnchor;
    private PdfCaret? _pdfFocus;
    private bool _pdfDragging;
    private int _pdfClicks;
    private long _pdfLastClick;
    private Point _pdfLastClickAt;
    private Point _pdfDragPoint;
    private DispatcherTimer? _pdfEdgeScroll;
    /// <summary>What a drag selects by: letters (0), words after a double
    /// click (1), lines after a triple (2); and the word or line clicked.</summary>
    private int _pdfUnit;
    private PdfCaret _pdfUnitStart;
    private PdfCaret _pdfUnitEnd;
    /// <summary>Pages with marks drawn on them, to clear when the marks change.</summary>
    private readonly HashSet<int> _pdfMarked = [];

    // Finding.
    private readonly List<(int Page, int Start, int Length)> _pdfMatches = [];
    private int _pdfMatch = -1;
    private DispatcherTimer? _pdfSearchDelay;
    private bool _pdfTextsRead;
    /// <summary>The page across the upper part of the view (from 0).</summary>
    private int _pdfShowing;
    /// <summary>Whether the I-beam is the pointer over the pages now.</summary>
    private bool _pdfIBeam;

    private const double PdfPageGap = 12;
    private const double PdfTopPad = 16;
    /// <summary>The last page can be read above the line.</summary>
    private const double PdfFootPad = 104;
    private const double PdfSidePad = 24;
    /// <summary>The widest a page is read at, unzoomed (a line of text no longer than this).</summary>
    private const double PdfReadingWidth = 960;
    private static readonly double[] PdfZooms = [0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3];

    // The marks' colours, on white paper whatever the theme.
    private static readonly SolidColorBrush PdfFoundBrush = new(Windows.UI.Color.FromArgb(0x70, 0xFF, 0xD5, 0x00));
    private static readonly SolidColorBrush PdfFoundHereBrush = new(Windows.UI.Color.FromArgb(0x90, 0xFF, 0x8C, 0x00));

    /// <summary>Whether a file is a PDF: it starts as one does ("%PDF-").</summary>
    public static bool IsPdf(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[5];
            return stream.Read(head) == 5 && head.SequenceEqual("%PDF-"u8);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // --- building it ----------------------------------------------------------------

    private void BuildPdfViewer()
    {
        _pdfViewer = new Grid
        {
            Visibility = Visibility.Collapsed,
            // The window's Mica shows through, as behind the photo viewer.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        // The title bar's height, then the pages up to it.
        _pdfViewer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        _pdfViewer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // The pages, down the middle.
        _pdfPages = new StackPanel
        {
            Spacing = PdfPageGap,
            Padding = new Thickness(PdfSidePad, PdfTopPad, PdfSidePad, PdfFootPad),
            HorizontalAlignment = HorizontalAlignment.Center,
            // Hit everywhere between the pages too, so a drag goes on over the gaps.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _pdfScroll = new ScrollViewer
        {
            Content = _pdfPages,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ZoomMode = ZoomMode.Disabled,
            // Focused, so that keys come to the reader (PdfReader.Keys.cs);
            // without WinUI's frame for it, which stood round all the pages
            // once the search was closed with Esc.
            IsTabStop = true,
            UseSystemFocusVisuals = false,
        };
        _pdfScroll.ViewChanged += (_, _) =>
        {
            ShowPdfPageNumber();
            DrawPdfPages();
            ShowPdfBubble();
        };
        _pdfScroll.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Width - args.PreviousSize.Width) > 0.5)
            {
                SizePdfPages(keepPlace: true);
            }
        };
        // Ctrl and the wheel zoom, as in every reader.
        _pdfPages.PointerWheelChanged += (_, args) =>
        {
            if (!PdfKeyHeld(VirtualKey.Control))
            {
                return;
            }
            args.Handled = true;
            StepPdfZoom(args.GetCurrentPoint(_pdfPages).Properties.MouseWheelDelta > 0 ? 1 : -1);
        };
        WatchPdfSelecting();
        _pdfViewer.KeyDown += PdfKeyDown;
        WatchPdfKeys();

        _pdfRing = new ProgressRing
        {
            Width = 48,
            Height = 48,
            IsActive = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _pdfFailed = BuildPdfFailed();
        _pdfStage = new Grid();
        _pdfStage.Children.Add(_pdfScroll);
        _pdfStage.Children.Add(_pdfRing);
        _pdfStage.Children.Add(_pdfFailed);
        _pdfStage.Children.Add(BuildPdfOcrNote());
        _pdfStage.Children.Add(BuildPdfBubble());
        _pdfStage.Children.Add(BuildPdfSearch());
        _pdfStage.Children.Add(BuildPdfLine());
        _pdfStage.Children.Add(_pdfShut);
        WatchPdfChrome();
        Grid.SetRow(_pdfStage, 1);
        _pdfViewer.Children.Add(_pdfStage);

        Grid.SetRowSpan(_pdfViewer, Math.Max(1, host.Root.RowDefinitions.Count));
        Grid.SetColumnSpan(_pdfViewer, Math.Max(1, host.Root.ColumnDefinitions.Count));
        Canvas.SetZIndex(_pdfViewer, 100);
        host.Root.Children.Add(_pdfViewer);
    }

    private static bool PdfKeyHeld(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>What shows when it can't be read: why, and its own app; for a
    /// locked one, its password asked for.</summary>
    private Border BuildPdfFailed()
    {
        _pdfFailedLock = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _pdfFailedTitle = new TextBlock
        {
            FontSize = 15.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0),
        };
        _pdfFailedBody = new TextBlock
        {
            FontSize = 13.5,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0),
        };
        _pdfPassword = new PasswordBox { PlaceholderText = Strings.T("Password"), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_pdfPassword, Strings.T("Password"));
        _pdfPassword.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                UnlockPdf();
            }
        };
        var unlock = new Button { Content = Strings.T("Open"), Style = Res<Style>("AccentButtonStyle") };
        unlock.Click += (_, _) => UnlockPdf();
        _pdfUnlockRow = InfoPieces.Columns(8, (_pdfPassword, true), (unlock, false));
        _pdfUnlockRow.Padding = new Thickness(0);
        _pdfUnlockRow.Margin = new Thickness(0, 16, 0, 0);
        _pdfElsewhere = new HyperlinkButton
        {
            Content = Strings.T("Open with another app"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
        };
        _pdfElsewhere.Click += (_, _) => OpenPdfElsewhere();
        Border card = FloatingCard(
            new StackPanel { Children = { _pdfFailedLock, _pdfFailedTitle, _pdfFailedBody, _pdfUnlockRow, _pdfElsewhere } }, 16);
        card.Width = 344;
        card.Padding = new Thickness(24, 26, 24, 22);
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        card.Margin = new Thickness(0, 0, 0, 60);
        card.Visibility = Visibility.Collapsed;
        return card;
    }

    private void OpenPdfElsewhere()
    {
        string path = _pdfPath;
        ClosePdfViewer();
        host.OpenElsewhere(path);
    }

    // --- opening and closing --------------------------------------------------------

    /// <summary>A PDF over the window: its pages come in as PDFium reads them.</summary>
    public void Open(string path, MessageItem? message)
    {
        if (_pdfViewer is null)
        {
            BuildPdfViewer();
        }
        _pdfPath = path;
        _pdfMessage = message;
        _pdfPassword.Password = "";

        ShowPdfWho();
        ResetPdfChrome();

        // In: as the photo viewer opens, the shade over the chat and the
        // pages growing a little into place.
        _pdfOpen = true;
        _pdfViewer!.IsHitTestVisible = true;
        _pdfViewer.Visibility = Visibility.Visible;
        _pdfViewer.Opacity = 1;
        host.CoverChanged(fadeMs: 160);
        var scale = new ScaleTransform();
        _pdfStage.RenderTransformOrigin = new Point(0.5, 0.5);
        _pdfStage.RenderTransform = scale;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(_pdfViewer, "Opacity", 0, 1, Motion.Fast, Motion.DecelerateMin));
        AddAnimation(storyboard, _pdfStage, "(UIElement.RenderTransform).(ScaleTransform.ScaleX)", 0.96, 1, 220);
        AddAnimation(storyboard, _pdfStage, "(UIElement.RenderTransform).(ScaleTransform.ScaleY)", 0.96, 1, 220);
        Motion.Play(_pdfViewer, storyboard);
        _pdfScroll.Focus(FocusState.Programmatic);
        LoadPdf(password: null);
    }

    /// <summary>Not seen while WinZap is locked; there again, where it was
    /// read to, once it isn't.</summary>
    public void Hide(bool hidden)
    {
        if (!_pdfOpen || _pdfViewer is null)
        {
            return;
        }
        StopPdfGlide();
        if (hidden)
        {
            EndPdfDrag();
        }
        Motion.Cancel(_pdfViewer);
        _pdfViewer.Opacity = hidden ? 0 : 1;
        _pdfViewer.IsHitTestVisible = !hidden;
    }

    private string PdfSender(MessageItem? message) => message is null ? ""
        : message.FromMe ? Strings.T("You")
        : message.SenderName.Length > 0 ? message.SenderName : host.OpenChat?.Name ?? "";

    /// <summary>The file read (with its password, for a locked one) and its pages laid out.</summary>
    private async void LoadPdf(string? password)
    {
        int generation = ++_pdfGeneration;
        ResetPdfPages();
        _pdfFailed.Visibility = Visibility.Collapsed;
        ShowPdfPieces(loaded: false);
        _pdfRing.IsActive = true;
        _pdfRing.Visibility = Visibility.Visible;
        try
        {
            PdfiumDocument document = await PdfiumDocument.OpenAsync(_pdfPath, password);
            if (generation != _pdfGeneration)
            {
                document.Dispose();
                return;
            }
            _pdf = document;
            for (int index = 0; index < document.Pages.Count; index++)
            {
                (double width, double height) = document.Pages[index];
                var picture = new Image { Stretch = Stretch.Fill, Opacity = 0 };
                var marks = new Canvas { IsHitTestVisible = false };
                var face = new Grid();
                face.Children.Add(picture);
                face.Children.Add(marks);
                var frame = new Border
                {
                    Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                    BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(2),
                    Child = face,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(frame, Strings.F($"Page {index + 1}"));
                _pdfViews.Add(new PdfPageView(frame, picture, marks, width, height));
                _pdfPages.Children.Add(frame);
            }
            SayPdfSize(document.Pages.Count);
            _pdfRing.IsActive = false;
            _pdfRing.Visibility = Visibility.Collapsed;
            BuildPdfTiles();
            ShowPdfPieces(loaded: true);
            SizePdfPages(keepPlace: false);
            StopPdfGlide();
            _pdfScroll.ChangeView(0, 0, null, true);
            _pdfScroll.Focus(FocusState.Programmatic);
            ShowPdfPageNumber();
            DrawPdfPages();
            ReadPdfTexts(generation);
        }
        catch (Exception error)
        {
            if (generation != _pdfGeneration)
            {
                return;
            }
            bool locked = error is PdfiumException { NeedsPassword: true };
            if (!locked)
            {
                CrashLog.Write("opening a PDF", error);
            }
            _pdfRing.IsActive = false;
            _pdfRing.Visibility = Visibility.Collapsed;
            _pdfFailedTitle.Text = locked ? Strings.T("This PDF is protected with a password.") : Strings.T("This PDF couldn't be shown here.");
            _pdfFailedLock.Child = FluentIcons.Make(locked ? FluentIcons.Lock : FluentIcons.Pdf, 24, Theme.Brush("AccentTextFillColorPrimaryBrush"));
            _pdfFailedBody.Text = !locked ? Strings.T("It may be damaged, or made in a way WinZap can't read.")
                : password is null ? "" : Strings.T("That password isn't right. Try again.");
            _pdfFailedBody.Visibility = _pdfFailedBody.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _pdfUnlockRow.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            _pdfElsewhere.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
            bool again = _pdfFailed.Visibility == Visibility.Visible;
            _pdfFailed.Visibility = Visibility.Visible;
            if (!again)
            {
                Motion.SlideUp(_pdfFailed, distance: 8, milliseconds: Motion.Normal);
            }
            if (locked)
            {
                _pdfPassword.Password = "";
                _pdfPassword.Focus(FocusState.Programmatic);
            }
        }
    }

    private void UnlockPdf()
    {
        if (_pdfPassword.Password.Length > 0)
        {
            LoadPdf(_pdfPassword.Password);
        }
    }

    /// <summary>Every page's text read, one after another, for finding and selecting.</summary>
    private async void ReadPdfTexts(int generation)
    {
        _pdfTextsRead = false;
        try
        {
            for (int index = 0; index < _pdfViews.Count; index++)
            {
                if (generation != _pdfGeneration || _pdf is not PdfiumDocument document)
                {
                    return;
                }
                PdfPageView view = _pdfViews[index];
                view.Text ??= await document.TextAsync(index);
            }
            if (generation != _pdfGeneration)
            {
                return;
            }
            // Pages that are pictures read by OCR next (PdfReader.Ocr.cs).
            RecognizePdfPages(generation);
        }
        catch (Exception error)
        {
            CrashLog.Write("reading a pdf's text", error);
        }
    }

    /// <summary>The pages, their pictures, the selection and the finding let go of.</summary>
    private void ResetPdfPages()
    {
        _pdf?.Dispose();
        _pdf = null;
        _pdfViews.Clear();
        _pdfPages.Children.Clear();
        _pdfMarked.Clear();
        _pdfAnchor = _pdfFocus = null;
        _pdfDragging = false;
        _pdfMatches.Clear();
        _pdfMatch = -1;
        _pdfZoom = 1;
        _pdfTextsRead = false;
        _pdfAimed = -1;
        _pdfSearchCount.Text = "";
        ClearPdfTiles();
        ClosePdfGoTo();
        ShowPdfZoomBar(false);
        EndPdfScan();
        SayPdfReading(null);
        _pdfOcrHide?.Stop();
        Motion.Cancel(_pdfOcrNote);
        _pdfOcrNote.Visibility = Visibility.Collapsed;
    }

    /// <summary>Closes the PDF reader if it is open.</summary>
    public void Close() => ClosePdfViewer();

    /// <summary>Closes it; false when it wasn't open (for Esc).</summary>
    private bool ClosePdfViewer()
    {
        if (!_pdfOpen || _pdfViewer is null)
        {
            return false;
        }
        _pdfOpen = false;
        _pdfGeneration++;
        // Closed while it was being read: not left turning unseen.
        _pdfRing.IsActive = false;
        _pdfRedraw?.Stop();
        _pdfEdgeScroll?.Stop();
        _pdfSearchDelay?.Stop();
        _pdfChromeTimer?.Stop();
        _pdfBubbleTimer?.Stop();
        _pdfReact.Follow(null);
        EndPdfDrag();
        StopPdfGlide();
        Grid viewer = _pdfViewer;
        viewer.IsHitTestVisible = false;
        host.CoverChanged(fadeMs: 150);
        Motion.Fade(viewer, 0, Motion.Fast, Motion.DecelerateMin, () =>
        {
            if (_pdfOpen)
            {
                return;
            }
            viewer.Visibility = Visibility.Collapsed;
            ResetPdfPages();
            _pdfSearchBox.Text = "";
            ShowPdfSearch(false);
        });
        host.FocusBehind();
        return true;
    }

    /// <summary>Esc in the reader: what is open in its line closes first, then
    /// the selection goes, then the reader; false when it isn't open.</summary>
    public bool Escape()
    {
        if (!_pdfOpen)
        {
            return false;
        }
        if (_pdfAsking)
        {
            ClosePdfGoTo();
            _pdfScroll.Focus(FocusState.Programmatic);
            return true;
        }
        if (_pdfSearching)
        {
            CloseFindInPdf();
            return true;
        }
        if (_pdfZooming)
        {
            ShowPdfZoomBar(false);
            return true;
        }
        if (PdfSelected() is not null)
        {
            ClearPdfSelection();
            return true;
        }
        return ClosePdfViewer();
    }

    private void PdfKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!PdfKeyHeld(VirtualKey.Control))
        {
            if (args.Key == VirtualKey.F3)
            {
                args.Handled = true;
                StepPdfMatch(PdfKeyHeld(VirtualKey.Shift) ? -1 : 1);
            }
            return;
        }
        switch ((int)args.Key)
        {
            case (int)VirtualKey.Add or 187:
                StepPdfZoom(1);
                args.Handled = true;
                break;
            case (int)VirtualKey.Subtract or 189:
                StepPdfZoom(-1);
                args.Handled = true;
                break;
            case (int)VirtualKey.Number0 or (int)VirtualKey.NumberPad0:
                SetPdfZoom(1);
                args.Handled = true;
                break;
            case (int)VirtualKey.F:
                OpenFindInPdf();
                args.Handled = true;
                break;
            case (int)VirtualKey.C when args.OriginalSource is not TextBox and not PasswordBox:
                CopyPdfSelection();
                args.Handled = true;
                break;
            case (int)VirtualKey.A when args.OriginalSource is not TextBox and not PasswordBox:
                SelectAllInPdf();
                args.Handled = true;
                break;
        }
    }

    // --- laying out and drawing -----------------------------------------------------

    /// <summary>How wide the pages are read: the window's width, up to a
    /// reading width, times the zoom; each page in proportion to the widest.</summary>
    private double PdfScale()
    {
        double widest = _pdfViews.Count == 0 ? 1 : _pdfViews.Max(view => view.Width);
        double room = Math.Max(200, _pdfScroll.ViewportWidth - 2 * PdfSidePad);
        return Math.Min(room, PdfReadingWidth) * _pdfZoom / widest;
    }

    /// <summary>Each page's frame its size at the zoom; with
    /// <paramref name="keepPlace"/>, the same part of the document stays in view.</summary>
    private void SizePdfPages(bool keepPlace)
    {
        if (_pdfViews.Count == 0)
        {
            return;
        }
        double extent = Math.Max(1, _pdfScroll.ExtentHeight);
        double place = (_pdfScroll.VerticalOffset + _pdfScroll.ViewportHeight / 2) / extent;
        double across = _pdfScroll.ExtentWidth > _pdfScroll.ViewportWidth
            ? (_pdfScroll.HorizontalOffset + _pdfScroll.ViewportWidth / 2) / Math.Max(1, _pdfScroll.ExtentWidth)
            : 0.5;
        double scale = PdfScale();
        foreach (PdfPageView view in _pdfViews)
        {
            view.Frame.Width = Math.Round(view.Width * scale);
            view.Frame.Height = Math.Round(view.Height * scale);
        }
        _pdfZoomText.Text = _pdfZoomKeyText.Text = Strings.F($"{Math.Round(_pdfZoom * 100)}%");
        // The marks follow the pages' new size.
        foreach (int page in _pdfMarked.ToList())
        {
            PaintPdfMarks(page);
        }
        if (keepPlace)
        {
            StopPdfGlide();
            _pdfScroll.UpdateLayout();
            _pdfScroll.ChangeView(
                Math.Max(0, across * _pdfScroll.ExtentWidth - _pdfScroll.ViewportWidth / 2),
                Math.Max(0, place * _pdfScroll.ExtentHeight - _pdfScroll.ViewportHeight / 2),
                null, true);
        }
        // Drawn again at the new size once the zoom settles.
        _pdfRedraw ??= NewPdfRedraw();
        _pdfRedraw.Stop();
        _pdfRedraw.Start();
    }

    private DispatcherTimer NewPdfRedraw()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            DrawPdfPages();
        };
        return timer;
    }

    private void StepPdfZoom(int step)
    {
        int at = Array.FindIndex(PdfZooms, zoom => zoom >= _pdfZoom - 0.001);
        at = at < 0 ? PdfZooms.Length - 1 : at;
        if (step > 0 && PdfZooms[at] <= _pdfZoom + 0.001)
        {
            at++;
        }
        else if (step < 0)
        {
            at--;
        }
        SetPdfZoom(PdfZooms[Math.Clamp(at, 0, PdfZooms.Length - 1)]);
    }

    private void SetPdfZoom(double zoom)
    {
        if (Math.Abs(zoom - _pdfZoom) < 0.001 || _pdfViews.Count == 0)
        {
            return;
        }
        _pdfZoom = zoom;
        SizePdfPages(keepPlace: true);
    }

    /// <summary>Where each page starts down the document.</summary>
    private List<double> PdfPageTops()
    {
        var tops = new List<double>(_pdfViews.Count);
        double y = PdfTopPad;
        foreach (PdfPageView view in _pdfViews)
        {
            tops.Add(y);
            y += view.Frame.Height + PdfPageGap;
        }
        return tops;
    }

    /// <summary>"3 / 12": the page across the upper part of the view, or the
    /// one asked for, which can be too near the end to come up that far.</summary>
    private void ShowPdfPageNumber()
    {
        if (_pdfViews.Count == 0)
        {
            return;
        }
        List<double> tops = PdfPageTops();
        double look = _pdfScroll.VerticalOffset + _pdfScroll.ViewportHeight * 0.35;
        int page = 0;
        for (int index = 0; index < tops.Count; index++)
        {
            if (tops[index] <= look)
            {
                page = index;
            }
        }
        page = _pdfAimed >= 0 && _pdfAimed < _pdfViews.Count ? _pdfAimed : page;
        string says = $"{page + 1} / {_pdfViews.Count}";
        if (page != _pdfShowing || _pdfPageText.Text != says)
        {
            _pdfShowing = page;
            _pdfPageText.Text = _pdfBubbleText.Text = says;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_pdfPageKey, $"{Strings.T("Go to page")}, {says}");
            MarkPdfTile(animate: true);
        }
    }

    /// <summary>The pages near the view drawn, one at a time, the ones in it
    /// first; far ones let go of.</summary>
    private async void DrawPdfPages()
    {
        if (_pdfDrawing || _pdf is null)
        {
            return;
        }
        _pdfDrawing = true;
        int generation = _pdfGeneration;
        try
        {
            while (generation == _pdfGeneration && _pdf is PdfiumDocument document && NextPdfPage() is (int index, uint pixels))
            {
                PdfBitmap? drawn = await document.RenderAsync(index, (int)pixels);
                if (generation != _pdfGeneration || index >= _pdfViews.Count)
                {
                    return;
                }
                PdfPageView view = _pdfViews[index];
                if (drawn is null)
                {
                    view.DrawnAt = pixels;
                    continue;
                }
                bool first = view.DrawnAt == 0;
                view.Picture.Source = PdfPicture(drawn);
                view.DrawnAt = pixels;
                if (first)
                {
                    view.Picture.Opacity = 0;
                    Motion.Fade(view.Picture, 1, Motion.Fast, Motion.DecelerateMid);
                }
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("drawing a pdf page", error);
        }
        finally
        {
            _pdfDrawing = false;
            // Another document opened meanwhile: its pages, now.
            if (generation != _pdfGeneration && _pdfOpen)
            {
                host.Root.DispatcherQueue.TryEnqueue(DrawPdfPages);
            }
            else
            {
                DrawPdfTiles();
            }
        }
    }

    private static WriteableBitmap PdfPicture(PdfBitmap drawn)
    {
        var bitmap = new WriteableBitmap(drawn.Width, drawn.Height);
        using (Stream pixels = bitmap.PixelBuffer.AsStream())
        {
            pixels.Write(drawn.Pixels, 0, drawn.Pixels.Length);
        }
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>The next page to draw, and how wide in pixels: those in view,
    /// then a view's worth either side; those further than a few views away
    /// let go of. Null when all near are drawn at their size.</summary>
    private (int Index, uint Pixels)? NextPdfPage()
    {
        if (_pdfViews.Count == 0)
        {
            return null;
        }
        double sharp = Math.Clamp(host.Root.XamlRoot?.RasterizationScale ?? 1, 1, 3);
        List<double> tops = PdfPageTops();
        double top = _pdfScroll.VerticalOffset;
        double view = Math.Max(1, _pdfScroll.ViewportHeight);
        (int, uint)? inView = null;
        (int, uint)? near = null;
        for (int index = 0; index < _pdfViews.Count; index++)
        {
            PdfPageView page = _pdfViews[index];
            double start = tops[index];
            double end = start + page.Frame.Height;
            uint pixels = (uint)Math.Clamp(Math.Round(page.Frame.Width * sharp), 64, 4096);
            bool stale = page.DrawnAt == 0 || Math.Abs(page.DrawnAt - (double)pixels) / pixels > 0.15;
            if (end >= top && start <= top + view)
            {
                if (stale && inView is null)
                {
                    inView = (index, pixels);
                }
            }
            else if (end >= top - view && start <= top + 2 * view)
            {
                if (stale && near is null)
                {
                    near = (index, pixels);
                }
            }
            else if ((end < top - 4 * view || start > top + 5 * view) && page.DrawnAt != 0)
            {
                page.Picture.Source = null;
                page.DrawnAt = 0;
            }
        }
        return inView ?? near;
    }

    // --- selecting -----------------------------------------------------------------

    private void WatchPdfSelecting()
    {
        // Heard on the scroll view, handled or not: it takes the mouse for
        // itself as its button goes down, and the drag's moves then come to
        // it, never to the pages (the I-beam showed, nothing was selected).
        _pdfScroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PdfPointerPressed), true);
        _pdfScroll.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PdfPointerMoved), true);
        _pdfScroll.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndPdfDrag()), true);
        // The mouse taken elsewhere: the drag goes on only while its button is down.
        _pdfScroll.PointerCaptureLost += (_, args) =>
        {
            if (!args.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
            {
                EndPdfDrag();
            }
        };
        _pdfPages.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            MenuFlyout menu = WindowMenu();
            MenuFlyoutItem copy = MenuItem(Strings.T("Copy"), FluentIcons.Copy, CopyPdfSelection);
            copy.IsEnabled = PdfSelected() is not null;
            copy.KeyboardAcceleratorTextOverride = "Ctrl+C";
            menu.Items.Add(copy);
            MenuFlyoutItem all = MenuItem(Strings.T("Select all"), FluentIcons.SelectAll, SelectAllInPdf);
            all.KeyboardAcceleratorTextOverride = "Ctrl+A";
            menu.Items.Add(all);
            menu.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem find = MenuItem(Strings.T("Find in document"), FluentIcons.Search, OpenFindInPdf);
            find.KeyboardAcceleratorTextOverride = "Ctrl+F";
            menu.Items.Add(find);
            if (args.TryGetPosition(_pdfPages, out Point point))
            {
                menu.ShowAt(_pdfPages, point);
            }
            else
            {
                menu.ShowAt(_pdfPages);
            }
        };
    }

    /// <summary>A press on the pages: a mouse or pen starts selecting there
    /// (a finger scrolls); twice, the word; three times, the line.</summary>
    private void PdfPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        Microsoft.UI.Input.PointerPoint point = args.GetCurrentPoint(_pdfPages);
        if (args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch
            || !point.Properties.IsLeftButtonPressed || _pdfViews.Count == 0
            // On the pages, not the scroll bars.
            || args.OriginalSource is not DependencyObject source || !IsInside(source, _pdfPages))
        {
            return;
        }
        if (PdfCaretAt(point.Position) is not PdfCaret caret)
        {
            return;
        }
        long now = Environment.TickCount64;
        bool again = now - _pdfLastClick < 500
            && Math.Abs(point.Position.X - _pdfLastClickAt.X) < 4 && Math.Abs(point.Position.Y - _pdfLastClickAt.Y) < 4;
        _pdfClicks = again ? Math.Min(_pdfClicks + 1, 3) : 1;
        _pdfLastClick = now;
        _pdfLastClickAt = point.Position;
        _pdfUnit = 0;
        if (_pdfClicks >= 2 && PdfUnitAround(caret, line: _pdfClicks == 3) is (PdfCaret start, PdfCaret end))
        {
            // The word (or line) clicked, and dragging on selects word by word.
            _pdfUnit = _pdfClicks == 3 ? 2 : 1;
            _pdfUnitStart = start;
            _pdfUnitEnd = end;
            _pdfAnchor = start;
            _pdfFocus = end;
        }
        else if (PdfKeyHeld(VirtualKey.Shift) && _pdfAnchor is not null)
        {
            // Shift and a click: the selection reaches here.
            _pdfFocus = caret;
        }
        else
        {
            _pdfAnchor = _pdfFocus = caret;
        }
        _pdfDragging = true;
        _pdfDragPoint = args.GetCurrentPoint(_pdfScroll).Position;
        _pdfScroll.CapturePointer(args.Pointer);
        Cursors.Text(_pdfScroll, true);
        PaintPdfSelection();
        _pdfScroll.Focus(FocusState.Pointer);
        args.Handled = true;
    }

    /// <summary>The pointer over the pages: while dragging, the selection
    /// reaches it; else the I-beam over words, the arrow elsewhere.</summary>
    private void PdfPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        Microsoft.UI.Input.PointerPoint point = args.GetCurrentPoint(_pdfPages);
        Point at = point.Position;
        if (_pdfDragging && !point.Properties.IsLeftButtonPressed)
        {
            // Let go of somewhere its release wasn't heard.
            EndPdfDrag();
        }
        if (_pdfDragging)
        {
            _pdfDragPoint = args.GetCurrentPoint(_pdfScroll).Position;
            if (PdfCaretAt(at) is PdfCaret caret)
            {
                ExtendPdfDragTo(caret);
            }
            // Near the view's top or foot: it scrolls on by itself.
            bool edge = _pdfDragPoint.Y < 32 || _pdfDragPoint.Y > _pdfScroll.ViewportHeight - 32;
            if (edge)
            {
                _pdfEdgeScroll ??= NewPdfEdgeScroll();
                _pdfEdgeScroll.Start();
            }
            else
            {
                _pdfEdgeScroll?.Stop();
            }
            return;
        }
        bool beam = OverPdfText(at);
        if (beam != _pdfIBeam)
        {
            _pdfIBeam = beam;
            Cursors.Text(_pdfPages, beam);
        }
    }

    private void EndPdfDrag()
    {
        if (!_pdfDragging)
        {
            return;
        }
        _pdfDragging = false;
        _pdfEdgeScroll?.Stop();
        Cursors.Text(_pdfScroll, false);
        _pdfScroll.ReleasePointerCaptures();
    }

    /// <summary>While a drag is held at the view's top or foot: on it scrolls,
    /// the selection following.</summary>
    private DispatcherTimer NewPdfEdgeScroll()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (!_pdfDragging)
            {
                timer.Stop();
                return;
            }
            double over = _pdfDragPoint.Y < 32 ? _pdfDragPoint.Y - 32 : _pdfDragPoint.Y - (_pdfScroll.ViewportHeight - 32);
            if (Math.Abs(over) < 0.5)
            {
                return;
            }
            double step = Math.Clamp(over / 2, -40, 40);
            _pdfScroll.ChangeView(null, Math.Max(0, _pdfScroll.VerticalOffset + step), null, true);
            Point origin = _pdfPages.TransformToVisual(_pdfScroll).TransformPoint(new Point(0, 0));
            var inPages = new Point(_pdfDragPoint.X - origin.X, _pdfDragPoint.Y - origin.Y + step);
            if (PdfCaretAt(inPages) is PdfCaret caret)
            {
                ExtendPdfDragTo(caret);
            }
        };
        return timer;
    }

    /// <summary>Where a point on the pages is: the page it is on (or the
    /// nearest), and the point on that page.</summary>
    private (int Page, Point On)? PdfPageAt(Point inPages)
    {
        if (_pdfViews.Count == 0)
        {
            return null;
        }
        List<double> tops = PdfPageTops();
        int page = 0;
        for (int index = 0; index < tops.Count; index++)
        {
            if (tops[index] - PdfPageGap / 2 <= inPages.Y)
            {
                page = index;
            }
        }
        PdfPageView view = _pdfViews[page];
        double inner = _pdfPages.ActualWidth - PdfSidePad * 2;
        double left = PdfSidePad + Math.Max(0, (inner - view.Frame.Width) / 2);
        return (page, new Point(inPages.X - left, inPages.Y - tops[page]));
    }

    /// <summary>The place in the text nearest a point on the pages: before
    /// or after the letter there, or the nearest letter on its line.</summary>
    private PdfCaret? PdfCaretAt(Point inPages)
    {
        if (PdfPageAt(inPages) is not (int page, Point on))
        {
            return null;
        }
        PdfPageView view = _pdfViews[page];
        if (view.Text is not PdfText text || text.Text.Length == 0)
        {
            return new PdfCaret(page, 0);
        }
        double width = view.Frame.Width;
        double height = view.Frame.Height;
        int best = -1;
        double bestScore = double.MaxValue;
        for (int index = 0; index < text.Text.Length; index++)
        {
            if (!text.HasBox(index))
            {
                continue;
            }
            double left = text.Boxes[index * 4] * width;
            double top = text.Boxes[index * 4 + 1] * height;
            double right = text.Boxes[index * 4 + 2] * width;
            double bottom = text.Boxes[index * 4 + 3] * height;
            double dx = on.X < left ? left - on.X : on.X > right ? on.X - right : 0;
            double dy = on.Y < top ? top - on.Y : on.Y > bottom ? on.Y - bottom : 0;
            // Its own line before any other: up and down weigh more.
            double score = dy * 4 + dx;
            if (score < bestScore)
            {
                bestScore = score;
                best = index;
                if (score == 0)
                {
                    break;
                }
            }
        }
        if (best < 0)
        {
            return new PdfCaret(page, 0);
        }
        double middle = (text.Boxes[best * 4] + text.Boxes[best * 4 + 2]) / 2 * width;
        return new PdfCaret(page, on.X > middle ? best + 1 : best);
    }

    /// <summary>Whether a point on the pages is over a word.</summary>
    private bool OverPdfText(Point inPages)
    {
        if (PdfPageAt(inPages) is not (int page, Point on) || _pdfViews[page].Text is not PdfText text)
        {
            return false;
        }
        double width = _pdfViews[page].Frame.Width;
        double height = _pdfViews[page].Frame.Height;
        for (int index = 0; index < text.Text.Length; index++)
        {
            if (text.HasBox(index)
                && on.X >= text.Boxes[index * 4] * width - 2 && on.X <= text.Boxes[index * 4 + 2] * width + 2
                && on.Y >= text.Boxes[index * 4 + 1] * height - 2 && on.Y <= text.Boxes[index * 4 + 3] * height + 2)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The selection reaching a place while dragging: letter by
    /// letter, or after a double (triple) click, from the word (line) clicked
    /// to the whole word (line) the pointer is on, either way.</summary>
    private void ExtendPdfDragTo(PdfCaret caret)
    {
        PdfCaret anchor;
        PdfCaret focus;
        if (_pdfUnit == 0)
        {
            anchor = _pdfAnchor ?? caret;
            focus = caret;
        }
        else if (PdfUnitAround(caret, line: _pdfUnit == 2) is (PdfCaret start, PdfCaret end))
        {
            if (start.CompareTo(_pdfUnitStart) < 0)
            {
                anchor = _pdfUnitEnd;
                focus = start;
            }
            else
            {
                anchor = _pdfUnitStart;
                focus = end.CompareTo(_pdfUnitEnd) > 0 ? end : _pdfUnitEnd;
            }
        }
        else
        {
            return;
        }
        if (anchor != _pdfAnchor || focus != _pdfFocus)
        {
            _pdfAnchor = anchor;
            _pdfFocus = focus;
            PaintPdfSelection();
        }
    }

    /// <summary>The word a place is in (or with <paramref name="line"/>, its
    /// line): where it starts and ends; null where there is no text.</summary>
    private (PdfCaret Start, PdfCaret End)? PdfUnitAround(PdfCaret caret, bool line)
    {
        if (_pdfViews[caret.Page].Text is not PdfText text || text.Text.Length == 0)
        {
            return null;
        }
        string words = text.Text;
        int at = Math.Clamp(caret.At, 0, words.Length - 1);
        // A word goes on over PDFium's mark where it was split at a line's end.
        bool Inside(char letter) => line
            ? letter is not ('\r' or '\n')
            : char.IsLetterOrDigit(letter) || letter is '\'' or '’' or '-' or '_' or '\u0002' or '\u00AD';
        if (!Inside(words[at]) && at > 0 && Inside(words[at - 1]))
        {
            at--;
        }
        int start = at;
        int end = at + 1;
        if (Inside(words[at]))
        {
            while (start > 0 && Inside(words[start - 1]))
            {
                start--;
            }
            while (end < words.Length && Inside(words[end]))
            {
                end++;
            }
        }
        return (new PdfCaret(caret.Page, start), new PdfCaret(caret.Page, end));
    }

    private void SelectAllInPdf()
    {
        if (_pdfViews.Count == 0)
        {
            return;
        }
        _pdfAnchor = new PdfCaret(0, 0);
        _pdfFocus = new PdfCaret(_pdfViews.Count - 1, _pdfViews[^1].Text?.Text.Length ?? 0);
        PaintPdfSelection();
    }

    private void ClearPdfSelection()
    {
        _pdfAnchor = _pdfFocus = null;
        PaintPdfSelection();
    }

    /// <summary>The selection, its start before its end; null when nothing is.</summary>
    private (PdfCaret Start, PdfCaret End)? PdfSelected()
    {
        if (_pdfAnchor is not PdfCaret anchor || _pdfFocus is not PdfCaret focus || anchor == focus)
        {
            return null;
        }
        return anchor.CompareTo(focus) < 0 ? (anchor, focus) : (focus, anchor);
    }

    /// <summary>What of a page is selected: from, to (empty when none).</summary>
    private (int From, int To) PdfSelectedOn(int page)
    {
        if (PdfSelected() is not (PdfCaret start, PdfCaret end) || page < start.Page || page > end.Page)
        {
            return (0, 0);
        }
        int length = _pdfViews[page].Text?.Text.Length ?? 0;
        int from = page == start.Page ? start.At : 0;
        int to = page == end.Page ? end.At : length;
        return (Math.Clamp(from, 0, length), Math.Clamp(to, 0, length));
    }

    private void CopyPdfSelection()
    {
        if (PdfSelected() is (PdfCaret start, PdfCaret end))
        {
            CopyPdfWords(start.Page, end.Page, PdfSelectedOn);
        }
    }

    private void CopyAllOfPdf()
    {
        if (_pdfViews.Count > 0)
        {
            CopyPdfWords(0, _pdfViews.Count - 1, page => (0, _pdfViews[page].Text?.Text.Length ?? 0));
        }
    }

    /// <summary>The words of pages, from and to where each is asked for.</summary>
    private void CopyPdfWords(int first, int last, Func<int, (int From, int To)> on)
    {
        var copied = new System.Text.StringBuilder();
        for (int page = first; page <= last; page++)
        {
            (int from, int to) = on(page);
            if (_pdfViews[page].Text is PdfText text && to > from)
            {
                if (copied.Length > 0 && copied[^1] != '\n')
                {
                    copied.Append("\r\n");
                }
                copied.Append(text.Text, from, to - from);
            }
        }
        // PDFium's marks out: a word split at a line's end whole again.
        string words = PdfFind.Clean(copied.ToString()).Trim();
        if (words.Length > 0)
        {
            CopyText(words);
        }
    }

    // --- marks: what is selected and what is found ----------------------------------

    private void PaintPdfSelection()
    {
        var pages = new HashSet<int>(_pdfMarked);
        if (PdfSelected() is (PdfCaret start, PdfCaret end))
        {
            for (int page = start.Page; page <= end.Page; page++)
            {
                pages.Add(page);
            }
        }
        foreach (int page in pages)
        {
            PaintPdfMarks(page);
        }
    }

    /// <summary>A page's marks drawn again: the places found, the one gone
    /// to stronger, and what is selected, in the accent, over them.</summary>
    private void PaintPdfMarks(int page)
    {
        if (page < 0 || page >= _pdfViews.Count)
        {
            return;
        }
        PdfPageView view = _pdfViews[page];
        view.Marks.Children.Clear();
        bool any = false;
        if (view.Text is PdfText text)
        {
            for (int index = 0; index < _pdfMatches.Count; index++)
            {
                (int matchPage, int start, int length) = _pdfMatches[index];
                if (matchPage == page)
                {
                    any |= AddPdfMarks(view, text, start, start + length, index == _pdfMatch ? PdfFoundHereBrush : PdfFoundBrush, 1);
                }
            }
            (int from, int to) = PdfSelectedOn(page);
            if (to > from)
            {
                any |= AddPdfMarks(view, text, from, to, _pdfMessage?.AccentFillBrush ?? Res<Brush>("AccentFillColorDefaultBrush"), 0.35);
            }
        }
        if (any)
        {
            _pdfMarked.Add(page);
        }
        else
        {
            _pdfMarked.Remove(page);
        }
    }

    /// <summary>Marks over letters from, to: one a line, each letter's box joined.</summary>
    private static bool AddPdfMarks(PdfPageView view, PdfText text, int from, int to, Brush? fill, double opacity)
    {
        double width = view.Frame.Width;
        double height = view.Frame.Height;
        bool any = false;
        foreach ((double left, double top, double right, double bottom) in PdfLines(text, from, to))
        {
            var mark = new Rectangle
            {
                Width = Math.Max(1, (right - left) * width),
                Height = Math.Max(1, (bottom - top) * height),
                Fill = fill,
                Opacity = opacity,
                RadiusX = 1,
                RadiusY = 1,
            };
            Canvas.SetLeft(mark, left * width);
            Canvas.SetTop(mark, top * height);
            view.Marks.Children.Add(mark);
            any = true;
        }
        return any;
    }

    /// <summary>The letters from, to as lines: each letter's box joined to
    /// the one before while they share a line.</summary>
    private static IEnumerable<(double Left, double Top, double Right, double Bottom)> PdfLines(PdfText text, int from, int to)
    {
        (double Left, double Top, double Right, double Bottom)? line = null;
        for (int index = Math.Max(0, from); index < Math.Min(to, text.Text.Length); index++)
        {
            if (!text.HasBox(index))
            {
                continue;
            }
            double left = text.Boxes[index * 4];
            double top = text.Boxes[index * 4 + 1];
            double right = text.Boxes[index * 4 + 2];
            double bottom = text.Boxes[index * 4 + 3];
            if (line is (double l, double t, double r, double b))
            {
                double overlap = Math.Min(b, bottom) - Math.Max(t, top);
                double shorter = Math.Min(b - t, bottom - top);
                if (overlap > shorter * 0.5 && left >= l - (b - t))
                {
                    line = (Math.Min(l, left), Math.Min(t, top), Math.Max(r, right), Math.Max(b, bottom));
                    continue;
                }
                yield return (l, t, r, b);
            }
            line = (left, top, right, bottom);
        }
        if (line is (double l2, double t2, double r2, double b2))
        {
            yield return (l2, t2, r2, b2);
        }
    }

    // --- finding --------------------------------------------------------------------

    private DispatcherTimer NewPdfSearchDelay()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            FindInPdf();
        };
        return timer;
    }

    private void OpenFindInPdf()
    {
        if (!_pdfOpen || _pdfViews.Count == 0)
        {
            return;
        }
        if (!_pdfSearching)
        {
            ClosePdfGoTo();
            ShowPdfZoomBar(false);
            ShowPdfSearch(true);
            // What is selected, looked for.
            if (PdfSelected() is (PdfCaret start, PdfCaret end) && start.Page == end.Page
                && _pdfViews[start.Page].Text is PdfText text && end.At - start.At is > 0 and < 80)
            {
                _pdfSearchBox.Text = PdfFind.Clean(text.Text.Substring(start.At, end.At - start.At)).Trim();
            }
        }
        _pdfSearchBox.Focus(FocusState.Programmatic);
        _pdfSearchBox.SelectAll();
    }

    private void CloseFindInPdf()
    {
        _pdfSearchDelay?.Stop();
        ShowPdfSearch(false);
        _pdfSearchBox.Text = "";
        _pdfMatches.Clear();
        _pdfMatch = -1;
        _pdfSearchCount.Text = "";
        MarkPdfHits();
        PaintPdfSelection();
        _pdfScroll.Focus(FocusState.Programmatic);
    }

    /// <summary>Every place the words are found, marked; the first from the
    /// page showing gone to (or, with <paramref name="keepPlace"/>, the one
    /// gone to before, when it is still there).</summary>
    private void FindInPdf(bool keepPlace = false)
    {
        // Forgiving, as a reader's search is: case, accents, spaces and line
        // ends aside (PdfFind).
        string query = PdfFind.FoldQuery(_pdfSearchBox.Text);
        (int Page, int Start, int Length)? was = _pdfMatch >= 0 && _pdfMatch < _pdfMatches.Count ? _pdfMatches[_pdfMatch] : null;
        _pdfMatches.Clear();
        _pdfMatch = -1;
        if (query.Length > 0)
        {
            for (int page = 0; page < _pdfViews.Count; page++)
            {
                PdfPageView view = _pdfViews[page];
                if (view.Text is not PdfText text)
                {
                    continue;
                }
                view.Folded ??= PdfFind.FoldPage(text.Text);
                foreach ((int start, int length) in PdfFind.Find(view.Folded, query))
                {
                    _pdfMatches.Add((page, start, length));
                }
            }
        }
        if (_pdfMatches.Count > 0)
        {
            int keep = keepPlace && was is not null ? _pdfMatches.IndexOf(was.Value) : -1;
            if (keep >= 0)
            {
                _pdfMatch = keep;
            }
            else
            {
                // The first on or after the page showing.
                _pdfMatch = Math.Max(0, _pdfMatches.FindIndex(match => match.Page >= _pdfShowing));
                GoToPdfMatch();
            }
        }
        ShowPdfMatchCount(query.Length > 0);
        MarkPdfHits();
        var pages = new HashSet<int>(_pdfMarked);
        foreach ((int page, _, _) in _pdfMatches)
        {
            pages.Add(page);
        }
        foreach (int page in pages)
        {
            PaintPdfMarks(page);
        }
    }

    private void ShowPdfMatchCount(bool searched)
    {
        _pdfSearchCount.Text = !searched ? ""
            : _pdfMatches.Count == 0 ? (_pdfTextsRead ? Strings.T("No results") : "…")
            : $"{_pdfMatch + 1} / {_pdfMatches.Count}";
        _pdfSearchCount.Foreground = Theme.Brush(searched && _pdfMatches.Count == 0 && _pdfTextsRead ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private void StepPdfMatch(int step)
    {
        if (_pdfMatches.Count == 0)
        {
            return;
        }
        int before = _pdfMatches[Math.Max(0, _pdfMatch)].Page;
        _pdfMatch = (_pdfMatch + step + _pdfMatches.Count) % _pdfMatches.Count;
        ShowPdfMatchCount(true);
        PaintPdfMarks(before);
        PaintPdfMarks(_pdfMatches[_pdfMatch].Page);
        GoToPdfMatch();
    }

    /// <summary>The place gone to, brought into view (a little above the middle).</summary>
    private void GoToPdfMatch()
    {
        if (_pdfMatch < 0 || _pdfMatch >= _pdfMatches.Count)
        {
            return;
        }
        (int page, int start, int length) = _pdfMatches[_pdfMatch];
        PdfPageView view = _pdfViews[page];
        if (view.Text is not PdfText text)
        {
            return;
        }
        (double Left, double Top, double Right, double Bottom)[] lines = PdfLines(text, start, start + length).Take(1).ToArray();
        if (lines.Length == 0)
        {
            return;
        }
        (double left, double top, _, _) = lines[0];
        double y = PdfPageTops()[page] + top * view.Frame.Height;
        double inner = _pdfPages.ActualWidth - PdfSidePad * 2;
        double x = PdfSidePad + Math.Max(0, (inner - view.Frame.Width) / 2) + left * view.Frame.Width;
        double? across = _pdfScroll.ExtentWidth > _pdfScroll.ViewportWidth
            ? Math.Max(0, x - _pdfScroll.ViewportWidth / 3)
            : null;
        StopPdfGlide();
        _pdfAimed = -1;
        _pdfScroll.ChangeView(across, Math.Max(0, y - _pdfScroll.ViewportHeight * 0.35), null, false);
    }
}
