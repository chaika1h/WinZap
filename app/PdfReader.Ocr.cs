using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace WinZap;

/// <summary>
/// A PDF whose pages are pictures (a scan, a document saved as images), or
/// have pictures of text on them (PdfPictures), has text nobody can select or
/// find: it is read by Windows' own OCR, as Edge does, the page showing
/// first, a small note saying how far it has got. The words it reads go in
/// with the page's text, so they are selected, copied and found as any.
/// </summary>
internal sealed partial class PdfReader
{
    private Border _pdfOcrNote = null!;
    private TextBlock _pdfOcrText = null!;
    private ProgressRing _pdfOcrRing = null!;
    private DispatcherTimer? _pdfOcrHide;

    /// <summary>The note over the foot's bar while pages are read.</summary>
    private Border BuildPdfOcrNote()
    {
        _pdfOcrRing = new ProgressRing { Width = 16, Height = 16, IsActive = false, VerticalAlignment = VerticalAlignment.Center };
        _pdfOcrText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        face.Children.Add(_pdfOcrRing);
        face.Children.Add(_pdfOcrText);
        _pdfOcrNote = new Border
        {
            Child = face,
            Padding = new Thickness(14, 8, 14, 8),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 78),
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 32),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        return _pdfOcrNote;
    }

    /// <summary>The note shown (sliding up the first time); with
    /// <paramref name="hideAfter"/>, it fades away after that long.</summary>
    private void ShowPdfOcrNote(string text, bool busy, int hideAfter = 0)
    {
        _pdfOcrHide?.Stop();
        _pdfOcrText.Text = text;
        _pdfOcrRing.IsActive = busy;
        _pdfOcrRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (_pdfOcrNote.Visibility != Visibility.Visible)
        {
            Motion.Cancel(_pdfOcrNote);
            _pdfOcrNote.Opacity = 1;
            _pdfOcrNote.Visibility = Visibility.Visible;
            Motion.SlideUp(_pdfOcrNote, distance: 8, milliseconds: Motion.Normal);
        }
        if (hideAfter > 0)
        {
            _pdfOcrHide ??= NewPdfOcrHide();
            _pdfOcrHide.Interval = TimeSpan.FromMilliseconds(hideAfter);
            _pdfOcrHide.Start();
        }
    }

    private DispatcherTimer NewPdfOcrHide()
    {
        var timer = new DispatcherTimer();
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            HidePdfOcrNote();
        };
        return timer;
    }

    private void HidePdfOcrNote()
    {
        _pdfOcrHide?.Stop();
        if (_pdfOcrNote.Visibility != Visibility.Visible)
        {
            return;
        }
        Motion.Fade(_pdfOcrNote, 0, Motion.Normal, Motion.AccelerateMid, () =>
        {
            if (_pdfOcrNote.Opacity < 0.01)
            {
                _pdfOcrNote.Visibility = Visibility.Collapsed;
                _pdfOcrRing.IsActive = false;
            }
        });
    }

    /// <summary>What is in pictures read by Windows' OCR (whole pages, or the
    /// pictures on a page that has text besides), always the page nearest
    /// the one showing next; then finding and selecting know their words.</summary>
    private async void RecognizePdfPages(int generation)
    {
        List<int> pages = Enumerable.Range(0, _pdfViews.Count).Where(page => _pdfViews[page].Text is { Unread.Count: > 0 }).ToList();
        if (pages.Count == 0)
        {
            PdfTextsDone();
            return;
        }
        OcrEngine? engine = null;
        try
        {
            engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null && OcrEngine.AvailableRecognizerLanguages.Count > 0)
            {
                engine = OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0]);
            }
        }
        catch (Exception error)
        {
            // A Windows whose OCR is missing or broken: as one with no language for it.
            CrashLog.Write("starting Windows' OCR", error);
        }
        if (engine is null)
        {
            PdfTextsDone();
            // Not for a photo or two among pages of text.
            if (pages.Count * 2 > _pdfViews.Count)
            {
                ShowPdfOcrNote(Strings.T("This PDF's text is in pictures. Add an OCR language in Windows Settings to select it."), busy: false, hideAfter: 7000);
            }
            return;
        }
        int count = pages.Count;
        ShowPdfOcrNote(Strings.F($"Recognizing text… {0} / {count}"), busy: true);
        try
        {
            while (pages.Count > 0)
            {
                if (generation != _pdfGeneration || _pdf is not PdfiumDocument document)
                {
                    return;
                }
                int page = pages.MinBy(page => Math.Abs(page - _pdfShowing));
                pages.Remove(page);
                foreach (PdfArea area in _pdfViews[page].Text?.Unread ?? Array.Empty<PdfArea>())
                {
                    List<List<PdfWord>>? lines = await ReadPdfAreaAsync(engine, document, page, area);
                    if (generation != _pdfGeneration || page >= _pdfViews.Count)
                    {
                        return;
                    }
                    PdfPageView view = _pdfViews[page];
                    if (lines is null || view.Text is not PdfText text)
                    {
                        continue;
                    }
                    (view.Text, int[] moved, int[] ends) = PdfPictures.With(text, area, lines);
                    view.Folded = null;
                    MovePdfPlaces(page, moved, ends);
                    PaintPdfMarks(page);
                }
                int done = count - pages.Count;
                ShowPdfOcrNote(Strings.F($"Recognizing text… {done} / {count}"), busy: true);
                // A search typed meanwhile finds in what is read so far.
                if (_pdfSearchBox.Text.Trim().Length > 0)
                {
                    FindInPdf(keepPlace: true);
                }
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("reading a pdf's pictures", error);
            if (generation == _pdfGeneration)
            {
                PdfTextsDone();
                HidePdfOcrNote();
            }
            return;
        }
        if (generation != _pdfGeneration)
        {
            return;
        }
        PdfTextsDone();
        ShowPdfOcrNote(Strings.T("Text recognized"), busy: false, hideAfter: 1600);
    }

    /// <summary>The lines OCR reads in a part of a page; null when it can't
    /// be drawn.</summary>
    private static async Task<List<List<PdfWord>>?> ReadPdfAreaAsync(OcrEngine engine, PdfiumDocument document, int page, PdfArea area)
    {
        // A little around it: letters at a picture's very edge read better.
        PdfArea drawnArea = area.Grown(0.01f);
        (double pageWidth, double pageHeight) = document.Pages[page];
        double across = pageWidth * drawnArea.Width;
        double down = pageHeight * drawnArea.Height;
        // Drawn large enough for small print (a part of a page larger than
        // all of it would be, to a point), and no larger than OCR takes.
        double most = OcrEngine.MaxImageDimension;
        double scale = Math.Min(2400 / across, Math.Max(2400 / pageWidth, 400 / 72.0));
        scale = Math.Min(scale, most / Math.Max(across, down));
        PdfBitmap? drawn = await document.RenderAreaAsync(page, drawnArea, (int)(across * scale));
        if (drawn is null || drawn.Width > most || drawn.Height > most)
        {
            // Not drawn, or a strip so narrow that no size of it fits OCR.
            return null;
        }
        using SoftwareBitmap bitmap = SoftwareBitmap.CreateCopyFromBuffer(drawn.Pixels.AsBuffer(),
            BitmapPixelFormat.Bgra8, drawn.Width, drawn.Height, BitmapAlphaMode.Premultiplied);
        OcrResult result = await engine.RecognizeAsync(bitmap);
        // By what the whole page would be, drawn that large: a thin area is
        // drawn with some of the page under it.
        double fullWidth = drawn.Width / (double)drawnArea.Width;
        double fullHeight = fullWidth * pageHeight / pageWidth;
        float X(double x) => (float)(drawnArea.Left + x / fullWidth);
        float Y(double y) => (float)(drawnArea.Top + y / fullHeight);
        return result.Lines.Select(line => line.Words.Select(word =>
        {
            Rect box = word.BoundingRect;
            return new PdfWord(word.Text, new PdfArea(X(box.Left), Y(box.Top), X(box.Right), Y(box.Bottom)));
        }).ToList()).ToList();
    }

    /// <summary>What is selected and found on a page stays on its letters
    /// when more of its text comes in between them: what comes in right
    /// before it, or right after, isn't in it. All of it selected stays so.</summary>
    private void MovePdfPlaces(int page, int[] moved, int[] ends)
    {
        PdfCaret Move(PdfCaret caret, int[] to) =>
            caret.Page == page ? caret with { At = to[Math.Clamp(caret.At, 0, to.Length - 1)] } : caret;
        if (_pdfAnchor is PdfCaret anchor && _pdfFocus is PdfCaret focus)
        {
            bool back = focus.CompareTo(anchor) < 0;
            (PdfCaret start, PdfCaret end) = back ? (focus, anchor) : (anchor, focus);
            int last = _pdfViews.Count - 1;
            int length = page == last ? moved.Length - 1 : _pdfViews[last].Text?.Text.Length ?? 0;
            bool all = start == new PdfCaret(0, 0) && end == new PdfCaret(last, length) && start != end;
            end = Move(end, all || start == end ? moved : ends);
            start = all ? start : Move(start, moved);
            (_pdfAnchor, _pdfFocus) = back ? (end, start) : (start, end);
        }
        _pdfUnitStart = Move(_pdfUnitStart, moved);
        _pdfUnitEnd = Move(_pdfUnitEnd, ends);
        for (int index = 0; index < _pdfMatches.Count; index++)
        {
            (int matchPage, int start, int length) = _pdfMatches[index];
            if (matchPage == page && start + length < moved.Length)
            {
                _pdfMatches[index] = (page, moved[start], ends[start + length] - moved[start]);
            }
        }
    }

    /// <summary>All the text there is read: finding says "No results" from now
    /// on, and a search typed meanwhile is run over all of it.</summary>
    private void PdfTextsDone()
    {
        _pdfTextsRead = true;
        if (_pdfSearchBox.Text.Trim().Length > 0)
        {
            FindInPdf(keepPlace: true);
        }
    }
}
