using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// The pages small, in the middle of the reader's line: the one showing larger
/// and ringed, a click goes to one, and while something is looked for each says
/// how many times it is on it. Before them the page's number, which is a box
/// once it is clicked: a number typed and Enter goes there. Only those in the
/// strip's view are there at all, so a book's thousand pages cost no more than
/// ten.
/// </summary>
internal sealed partial class PdfReader
{
    /// <summary>What one takes of the strip, how large its paper is at most,
    /// how much smaller those not showing are, and what is clear at the ends.</summary>
    private const double PdfTileStride = 36, PdfTileWide = 30, PdfTileHigh = 41, PdfTileSmall = 0.8, PdfTilesClear = 4;
    /// <summary>The widest the strip gets, however many pages there are.</summary>
    private const double PdfTilesMost = 300;

    private sealed class PdfTile
    {
        public required Button View { get; init; }
        public required Grid Paper { get; init; }
        public required Image Picture { get; init; }
        public required Border Ring { get; init; }
        public required Border Badge { get; init; }
        public required TextBlock Hits { get; init; }
        public bool Drawn { get; set; }
    }

    private Border _pdfStrip = null!;
    private Button _pdfPageKey = null!;
    private TextBlock _pdfPageText = null!;
    private ScrollViewer _pdfTilesScroll = null!;
    private Canvas _pdfTilesRow = null!;
    private readonly Dictionary<int, PdfTile> _pdfTiles = [];
    /// <summary>The page the ring is on; -1, none yet.</summary>
    private int _pdfRinged = -1;
    private double _pdfStripRoom;
    private bool _pdfTilesDrawing;

    // The number as a box.
    private Border _pdfAsk = null!;
    private TextBox _pdfAskBox = null!;
    private TextBlock _pdfAskOf = null!;
    private bool _pdfAsking;

    // --- building it ----------------------------------------------------------------

    private Border BuildPdfStrip()
    {
        _pdfPageText = PdfNumber(14);
        _pdfPageKey = PanelTab.Quiet(_pdfPageText, 34, 17);
        _pdfPageKey.Padding = new Thickness(10, 0, 10, 0);
        ToolTipService.SetToolTip(_pdfPageKey, Strings.T("Go to page"));
        AutomationProperties.SetName(_pdfPageKey, Strings.T("Go to page"));
        _pdfPageKey.Click += (_, _) => AskPdfPage();

        _pdfTilesRow = new Canvas { Height = PdfPartHigh - 2 };
        _pdfTilesScroll = new ScrollViewer
        {
            Content = _pdfTilesRow,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
            IsTabStop = false,
        };
        _pdfTilesScroll.PointerWheelChanged += (_, args) =>
        {
            int delta = args.GetCurrentPoint(_pdfTilesScroll).Properties.MouseWheelDelta;
            if (delta != 0)
            {
                args.Handled = true;
                _pdfTilesScroll.ChangeView(_pdfTilesScroll.HorizontalOffset - delta * 0.75, null, null, false);
            }
        };
        _pdfTilesScroll.ViewChanged += (_, _) => FillPdfTiles(_pdfTilesScroll.HorizontalOffset);

        _pdfStrip = PdfPart(
            new StackPanel { Orientation = Orientation.Horizontal, Children = { _pdfPageKey, BuildPdfAsk(), _pdfTilesScroll } },
            new Thickness(8, 0, 12, 0));
        _pdfStrip.HorizontalAlignment = HorizontalAlignment.Center;
        _pdfStrip.Visibility = Visibility.Collapsed;
        return _pdfStrip;
    }

    /// <summary>So much of the line is the strip's.</summary>
    private void FitPdfStrip(double room)
    {
        _pdfStripRoom = room;
        if (_pdfViews.Count == 0)
        {
            return;
        }
        // The number, as wide as it gets, and the strip's own ends.
        int digits = _pdfViews.Count.ToString().Length;
        double number = _pdfAsking ? 80 + digits * 9 : 32 + digits * 18;
        double wide = Math.Min(Math.Min(PdfTilesMost, room - number - 22), _pdfTilesRow.Width);
        _pdfTilesScroll.Visibility = wide < 2 * PdfTileStride ? Visibility.Collapsed : Visibility.Visible;
        _pdfTilesScroll.Width = Math.Max(0, wide);
        CenterPdfTiles(animate: false);
    }

    /// <summary>A document's pages are here: a strip as long as they are.</summary>
    private void BuildPdfTiles()
    {
        ClearPdfTiles();
        _pdfTilesRow.Width = _pdfViews.Count * PdfTileStride + 2 * PdfTilesClear;
        FitPdfStrip(_pdfStripRoom);
    }

    private void ClearPdfTiles()
    {
        _pdfTiles.Clear();
        _pdfTilesRow.Children.Clear();
        _pdfRinged = -1;
        // Another document's: the first page of this one is a change from it.
        _pdfShowing = 0;
        _pdfPageText.Text = "";
    }

    private PdfTile MakePdfTile(int page)
    {
        PdfPageView view = _pdfViews[page];
        double scale = Math.Min(PdfTileWide / Math.Max(1, view.Width), PdfTileHigh / Math.Max(1, view.Height));
        var picture = new Image { Stretch = Stretch.Fill, Opacity = 0 };
        var ring = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(2),
            BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
            Margin = new Thickness(-3),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        var paper = new Grid
        {
            Width = Math.Max(8, Math.Round(view.Width * scale)),
            Height = Math.Max(8, Math.Round(view.Height * scale)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = new ScaleTransform { ScaleX = PdfTileSmall, ScaleY = PdfTileSmall },
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                    BorderBrush = Res<Brush>("CardStrokeColorDefaultSolidBrush"),
                    BorderThickness = new Thickness(1),
                    Child = picture,
                },
                ring,
            },
        };
        var hits = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x2B, 0x1F, 0x00)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 1),
        };
        var badge = new Border
        {
            Height = 17,
            MinWidth = 17,
            CornerRadius = new CornerRadius(8.5),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB9, 0x00)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = hits,
            Visibility = Visibility.Collapsed,
        };
        Button button = PanelTab.Quiet(new Grid { Width = PdfTileStride, Height = PdfPartHigh - 4, Children = { paper, badge } }, PdfPartHigh - 4, 8);
        button.Width = PdfTileStride;
        Canvas.SetLeft(button, PdfTilesClear + page * PdfTileStride);
        Canvas.SetTop(button, 1);
        button.Click += (_, _) =>
        {
            ClosePdfGoTo();
            int first = _pdfSearching ? _pdfMatches.FindIndex(match => match.Page == page) : -1;
            if (first >= 0)
            {
                StepPdfMatch(first - Math.Max(0, _pdfMatch));
                return;
            }
            GoToPdfPage(page);
        };
        var tile = new PdfTile { View = button, Paper = paper, Picture = picture, Ring = ring, Badge = badge, Hits = hits };
        RingPdfTile(tile, page == _pdfRinged, still: true);
        return tile;
    }

    private static void RingPdfTile(PdfTile tile, bool showing, bool still)
    {
        tile.Ring.Opacity = showing ? 1 : 0;
        Motion.Scale(tile.Paper, showing ? 1 : PdfTileSmall, still);
    }

    // --- which are there ------------------------------------------------------------

    /// <summary>Those in the strip's view, and as many again at each side, are
    /// made; the rest let go of.</summary>
    private void FillPdfTiles(double offset)
    {
        if (_pdfViews.Count < 2 || _pdfTilesScroll.Width is not > 0)
        {
            return;
        }
        double wide = _pdfTilesScroll.Width;
        int first = Math.Clamp((int)((offset - wide) / PdfTileStride), 0, _pdfViews.Count - 1);
        int last = Math.Clamp((int)((offset + 2 * wide) / PdfTileStride), first, _pdfViews.Count - 1);
        foreach (int page in _pdfTiles.Keys.Where(page => page < first || page > last).ToList())
        {
            _pdfTilesRow.Children.Remove(_pdfTiles[page].View);
            _pdfTiles.Remove(page);
        }
        Dictionary<int, int>? hits = null;
        for (int page = first; page <= last; page++)
        {
            if (!_pdfTiles.ContainsKey(page))
            {
                PdfTile tile = MakePdfTile(page);
                _pdfTiles[page] = tile;
                _pdfTilesRow.Children.Add(tile.View);
                hits ??= PdfHits();
                MarkPdfHits(page, tile, hits);
            }
        }
        DrawPdfTiles();
    }

    /// <summary>The ring on the page showing, which comes to the strip's
    /// middle.</summary>
    private void MarkPdfTile(bool animate)
    {
        int before = _pdfRinged;
        _pdfRinged = _pdfShowing;
        foreach (int page in new[] { before, _pdfRinged })
        {
            if (_pdfTiles.TryGetValue(page, out PdfTile? tile))
            {
                RingPdfTile(tile, page == _pdfRinged, still: !animate);
            }
        }
        CenterPdfTiles(animate);
    }

    private void CenterPdfTiles(bool animate)
    {
        if (_pdfViews.Count < 2 || _pdfTilesScroll.Width is not > 0)
        {
            return;
        }
        double wide = _pdfTilesScroll.Width;
        double to = Math.Clamp(PdfTilesClear + (_pdfShowing + 0.5) * PdfTileStride - wide / 2, 0, Math.Max(0, _pdfTilesRow.Width - wide));
        // Not known to the scroller before it is laid out.
        _pdfTilesScroll.UpdateLayout();
        // Far off, at once: those between would all be made and drawn on the way.
        bool glides = animate && Motion.Enabled && Math.Abs(to - _pdfTilesScroll.HorizontalOffset) < 2 * wide;
        _pdfTilesScroll.ChangeView(to, null, null, !glides);
        FillPdfTiles(to);
    }

    /// <summary>Their pictures, one at a time, once the pages themselves are
    /// drawn: those nearest the one showing first.</summary>
    private async void DrawPdfTiles()
    {
        if (_pdfTilesDrawing || _pdfDrawing || _pdf is null)
        {
            return;
        }
        _pdfTilesDrawing = true;
        int generation = _pdfGeneration;
        try
        {
            int sharp = (int)Math.Ceiling(Math.Clamp(host.Root.XamlRoot?.RasterizationScale ?? 1, 1, 3));
            while (generation == _pdfGeneration && !_pdfDrawing && _pdf is PdfiumDocument document)
            {
                int page = _pdfTiles.Where(tile => !tile.Value.Drawn).Select(tile => tile.Key)
                    .OrderBy(page => Math.Abs(page - _pdfShowing)).FirstOrDefault(-1);
                if (page < 0)
                {
                    return;
                }
                PdfTile tile = _pdfTiles[page];
                tile.Drawn = true;
                PdfBitmap? drawn = await document.RenderAsync(page, Math.Max(16, (int)tile.Paper.Width * sharp));
                if (generation != _pdfGeneration)
                {
                    return;
                }
                if (drawn is not null)
                {
                    tile.Picture.Source = PdfPicture(drawn);
                    Motion.Fade(tile.Picture, 1, Motion.Fast, Motion.DecelerateMid);
                }
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("drawing a pdf's small pages", error);
        }
        finally
        {
            _pdfTilesDrawing = false;
            // Another document opened meanwhile: its pages, now.
            if (generation != _pdfGeneration && _pdfOpen)
            {
                host.Root.DispatcherQueue.TryEnqueue(DrawPdfTiles);
            }
        }
    }

    // --- what is found on them ------------------------------------------------------

    private Dictionary<int, int> PdfHits() =>
        _pdfMatches.GroupBy(match => match.Page).ToDictionary(page => page.Key, page => page.Count());

    private void MarkPdfHits()
    {
        Dictionary<int, int> hits = PdfHits();
        foreach ((int page, PdfTile tile) in _pdfTiles)
        {
            MarkPdfHits(page, tile, hits);
        }
    }

    /// <summary>How many times what is looked for is on it; the pages without
    /// it step back.</summary>
    private static void MarkPdfHits(int page, PdfTile tile, Dictionary<int, int> hits)
    {
        int count = hits.GetValueOrDefault(page);
        tile.Hits.Text = count > 99 ? "99+" : count.ToString();
        tile.Badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        tile.Paper.Opacity = hits.Count > 0 && count == 0 ? 0.35 : 1;
        AutomationProperties.SetName(tile.View, count > 0 ? $"{Strings.F($"Page {page + 1}")}, {count}" : Strings.F($"Page {page + 1}"));
        ToolTipService.SetToolTip(tile.View, Strings.F($"Page {page + 1}"));
    }

    // --- a page by its number -------------------------------------------------------

    private Border BuildPdfAsk()
    {
        _pdfAskBox = new TextBox
        {
            Width = 40,
            MinWidth = 0,
            MinHeight = 32,
            MaxLength = 5,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Padding = new Thickness(0, 5, 0, 5),
            TextAlignment = TextAlignment.Center,
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
        };
        PanelSearch.Bare(_pdfAskBox);
        AutomationProperties.SetName(_pdfAskBox, Strings.T("Go to page"));
        _pdfAskBox.BeforeTextChanging += (_, args) => args.Cancel = args.NewText.Any(letter => !char.IsAsciiDigit(letter));
        _pdfAskBox.KeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter)
            {
                return;
            }
            args.Handled = true;
            bool asked = int.TryParse(_pdfAskBox.Text, out int number) && number > 0;
            ClosePdfGoTo();
            _pdfScroll.Focus(FocusState.Programmatic);
            if (asked)
            {
                GoToPdfPage(Math.Min(number, _pdfViews.Count) - 1);
            }
        };
        _pdfAskBox.LostFocus += (_, _) => ClosePdfGoTo();
        _pdfAskOf = PdfNumber(14);
        _pdfAskOf.Margin = new Thickness(8, 0, 10, 0);
        var ring = new Border
        {
            Height = 34,
            Padding = new Thickness(4, 0, 4, 0),
            CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
            Child = _pdfAskBox,
        };
        _pdfAsk = new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { ring, _pdfAskOf } },
            Visibility = Visibility.Collapsed,
        };
        return _pdfAsk;
    }

    private void AskPdfPage()
    {
        if (_pdfAsking || _pdfViews.Count == 0)
        {
            return;
        }
        _pdfAsking = true;
        _pdfAskBox.Text = (_pdfShowing + 1).ToString();
        _pdfAskOf.Text = $"/ {_pdfViews.Count}";
        _pdfPageKey.Visibility = Visibility.Collapsed;
        _pdfAsk.Visibility = Visibility.Visible;
        FitPdfStrip(_pdfStripRoom);
        PdfActivity();
        // Once it is laid out: until then it takes no typing.
        host.Root.DispatcherQueue.TryEnqueue(() =>
        {
            if (_pdfAsking)
            {
                _pdfAskBox.Focus(FocusState.Programmatic);
                _pdfAskBox.SelectAll();
            }
        });
    }

    private void ClosePdfGoTo()
    {
        if (!_pdfAsking)
        {
            return;
        }
        _pdfAsking = false;
        _pdfAsk.Visibility = Visibility.Collapsed;
        _pdfPageKey.Visibility = Visibility.Visible;
        FitPdfStrip(_pdfStripRoom);
        if (_pdfOpen)
        {
            PdfActivity();
        }
    }
}
