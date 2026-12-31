using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace WinZap;

/// <summary>
/// The line over the pages' foot, as the media viewer's under a photo: the
/// file, who sent it and when at the left, its pages in the middle
/// (PdfReader.Strip.cs), what to do with it at the right. The search opens
/// over it and the zoom in the pages' place. All of it fades away as the
/// pointer rests, so only the page is there while it is read, and comes back
/// as the pointer moves; scrolled meanwhile, the page's number shows beside it.
/// </summary>
internal sealed partial class PdfReader
{
    /// <summary>A button's side, the line's height and place, and how high
    /// each of its parts is.</summary>
    private const double PdfKeySize = 44, PdfLineHigh = 64, PdfLineUnder = 12, PdfPartHigh = 52;
    private const double PdfLineSide = 18, PdfLineGap = 14;
    /// <summary>The ends of the line, as wide as each other so that the
    /// middle is the page's middle too.</summary>
    private const double PdfEnd = 6 * PdfKeySize + 14;
    /// <summary>The least the pages in the middle are left with.</summary>
    private const double PdfMiddleLeast = 190;

    private Grid _pdfLine = null!;
    private Border _pdfWho = null!;
    private Grid _pdfShut = null!;
    private TextBlock _pdfTitle = null!;
    private TextBlock _pdfDetail = null!;
    private StackPanel _pdfReading = null!;
    private TextBlock _pdfReadingText = null!;
    private ProgressRing _pdfReadingRing = null!;
    private ReactKey _pdfReact = null!;
    private SaveKey _pdfSave = null!;
    private Button _pdfForward = null!;
    private Button _pdfMore = null!;

    private Button _pdfZoomKey = null!;
    private TextBlock _pdfZoomKeyText = null!;
    private Border _pdfZoomBar = null!;
    private TextBlock _pdfZoomText = null!;
    private bool _pdfZooming;

    private Button _pdfSearchKey = null!;
    private Border _pdfSearchBar = null!;
    private TextBox _pdfSearchBox = null!;
    private TextBlock _pdfSearchCount = null!;
    private bool _pdfSearching;

    private Border _pdfBubble = null!;
    private TextBlock _pdfBubbleText = null!;
    private DispatcherTimer? _pdfBubbleTimer;

    private DispatcherTimer? _pdfChromeTimer;
    private bool _pdfChromeShown = true;
    private bool _pdfOverChrome;
    private Point _pdfPointerAt;

    // --- building it ----------------------------------------------------------------

    /// <summary>A part of the line on its own ground: the page lies behind it.</summary>
    private static Border PdfPart(UIElement inside, Thickness padding, double high = PdfPartHigh)
    {
        Border part = FloatingCard(inside, high / 2, shadow: false);
        part.Height = high;
        part.Padding = padding;
        part.VerticalAlignment = VerticalAlignment.Center;
        return part;
    }

    private static TextBlock PdfNumber(double size)
    {
        TextBlock number = InfoPieces.Words("", size, strong: true);
        number.TextAlignment = TextAlignment.Center;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(number, FontNumeralAlignment.Tabular);
        return number;
    }

    private Grid BuildPdfLine()
    {
        var badge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC8, 0x40, 0x2F)),
            Child = new TextBlock
            {
                Text = "PDF",
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        _pdfTitle = InfoPieces.Words("", 14.5, strong: true);
        _pdfDetail = InfoPieces.Words("", 13, second: true);
        _pdfReadingRing = new ProgressRing { Width = 13, Height = 13, MinWidth = 0, MinHeight = 0, IsActive = false, VerticalAlignment = VerticalAlignment.Center };
        _pdfReadingText = InfoPieces.Words("", 13, second: true);
        _pdfReading = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Visibility = Visibility.Collapsed,
            Children = { _pdfReadingRing, _pdfReadingText },
        };
        var names = new StackPanel { Children = { _pdfTitle, new Grid { Children = { _pdfDetail, _pdfReading } } } };
        Grid who = InfoPieces.Columns(12, (badge, false), (names, true));
        who.Padding = new Thickness(0);
        _pdfWho = PdfPart(who, new Thickness(6, 0, 20, 0));

        _pdfSearchKey = MainWindow.ViewerKey(FluentIcons.Search, Strings.T("Find (Ctrl+F)"), () =>
        {
            if (_pdfSearching)
            {
                CloseFindInPdf();
            }
            else
            {
                OpenFindInPdf();
            }
        });
        _pdfZoomKeyText = PdfNumber(13);
        _pdfZoomKey = MainWindow.ViewerKey(FluentIcons.Search, Strings.T("Zoom"), () => ShowPdfZoomBar(!_pdfZooming));
        _pdfZoomKey.Content = _pdfZoomKeyText;
        _pdfZoomKey.Width = PdfKeySize + 6;
        _pdfReact = new ReactKey(host.Reactions(() => _pdfMessage));
        _pdfForward = MainWindow.ViewerKey(FluentIcons.Forward, Strings.T("Forward"), () =>
        {
            if (_pdfMessage is MessageItem message)
            {
                host.Forward(message);
            }
        });
        _pdfSave = new SaveKey(SavePdf);
        _pdfMore = MainWindow.ViewerKey(FluentIcons.More, Strings.T("More"), ShowPdfMore);
        Border keys = PdfPart(
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _pdfSearchKey, _pdfZoomKey, _pdfReact.Button, _pdfForward, _pdfSave.Button, _pdfMore },
            },
            new Thickness(3, 0, 3, 0));
        keys.HorizontalAlignment = HorizontalAlignment.Right;

        var middle = new Grid { Children = { BuildPdfStrip(), BuildPdfZoomBar() } };
        _pdfLine = new Grid
        {
            Height = PdfLineHigh,
            Margin = new Thickness(PdfLineSide, 0, PdfLineSide, PdfLineUnder),
            VerticalAlignment = VerticalAlignment.Bottom,
            ColumnSpacing = PdfLineGap,
            Children = { _pdfWho, middle, keys },
        };
        foreach (double wide in new[] { PdfEnd, 0, PdfEnd })
        {
            _pdfLine.ColumnDefinitions.Add(new ColumnDefinition { Width = wide > 0 ? new GridLength(wide) : new GridLength(1, GridUnitType.Star) });
        }
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(keys, 2);

        Button close = MainWindow.ViewerKey(FluentIcons.Dismiss, Strings.T("Close (Esc)"), () => ClosePdfViewer());
        Border shut = PdfPart(close, new Thickness(0), PdfKeySize + 2);
        _pdfShut = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 20, 0),
            Children = { shut },
        };
        _pdfStage.SizeChanged += (_, args) => FitPdfLine(args.NewSize.Width);
        return _pdfLine;
    }

    /// <summary>In a narrow window the pages in the middle keep some room,
    /// then the name goes.</summary>
    private void FitPdfLine(double wide)
    {
        double room = wide - 2 * PdfLineSide - 2 * PdfLineGap - PdfEnd;
        double end = Math.Clamp(room - PdfMiddleLeast, 0, PdfEnd);
        end = end < 96 ? 0 : end;
        _pdfLine.ColumnDefinitions[0].Width = new GridLength(end);
        _pdfWho.Visibility = end > 0 ? Visibility.Visible : Visibility.Collapsed;
        FitPdfStrip(Math.Max(0, room - end));
        _pdfSearchBar.Width = Math.Clamp(wide - 2 * PdfLineSide, 0, 452);
    }

    // --- what it says ---------------------------------------------------------------

    /// <summary>The file, who sent it and when; what can be done with a
    /// message only while there is one.</summary>
    private void ShowPdfWho()
    {
        MessageItem? message = _pdfMessage;
        _pdfTitle.Text = message is { FileName.Length: > 0 } ? message.FileName : System.IO.Path.GetFileName(_pdfPath);
        string who = PdfSender(message);
        var parts = new List<string>();
        if (message is not null)
        {
            if (who.Length > 0)
            {
                parts.Add(who);
            }
            parts.Add($"{Format.DayLabel(message.Ts)}, {Format.Clock(message.Ts)}");
        }
        _pdfDetail.Text = string.Join(" · ", parts);
        SayPdfSize(pages: 0);
        _pdfReact.Follow(message);
        foreach (Button key in new[] { _pdfReact.Button, _pdfForward, _pdfSave.Button })
        {
            key.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>All of its name, and how long and how large it is, for the
    /// pointer; under the name when nobody sent it.</summary>
    private void SayPdfSize(int pages)
    {
        var parts = new List<string>();
        if (pages > 0)
        {
            parts.Add(pages == 1 ? Strings.T("1 page") : Strings.F($"{pages} pages"));
        }
        try
        {
            parts.Add(Format.Size(new FileInfo(_pdfPath).Length));
        }
        catch (Exception)
        {
        }
        string size = string.Join(" · ", parts);
        if (_pdfMessage is null)
        {
            _pdfDetail.Text = size;
        }
        ToolTipService.SetToolTip(_pdfWho, $"{_pdfTitle.Text}\n{size}");
    }

    /// <summary>How far the text's reading is, in who sent it's place for as
    /// long; null, it is done.</summary>
    private void SayPdfReading(string? text)
    {
        bool reading = text is not null;
        if (reading)
        {
            _pdfReadingText.Text = text;
        }
        if (reading == (_pdfReading.Visibility == Visibility.Visible))
        {
            return;
        }
        FrameworkElement comes = reading ? _pdfReading : _pdfDetail;
        _pdfReading.Visibility = reading ? Visibility.Visible : Visibility.Collapsed;
        _pdfDetail.Visibility = reading ? Visibility.Collapsed : Visibility.Visible;
        _pdfReadingRing.IsActive = reading;
        if (_pdfOpen)
        {
            Motion.SlideUp(comes, 8);
        }
    }

    /// <summary>What needs the pages is there once they are.</summary>
    private void ShowPdfPieces(bool loaded)
    {
        _pdfSearchKey.Visibility = _pdfZoomKey.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
        SyncPdfMiddle();
        if (loaded)
        {
            PdfActivity();
        }
    }

    private static void MarkPdfKey(Button key, bool on)
    {
        key.Background = on ? Res<Brush>("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Brush? ink = Theme.Brush(on ? "AccentTextFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
        if (key.Content is PathIcon sign)
        {
            sign.Foreground = ink;
        }
        else if (key.Content is TextBlock words)
        {
            words.Foreground = ink;
        }
    }

    // --- what is done with it -------------------------------------------------------

    private async void SavePdf()
    {
        if (_pdfMessage is MessageItem message && _pdfPath.Length > 0 && await host.SaveAs(message, _pdfPath) && _pdfMessage == message)
        {
            _pdfSave.Tick();
        }
    }

    private void ShowPdfMore()
    {
        MenuFlyout menu = WindowMenu();
        if (_pdfMessage is MessageItem message)
        {
            bool here = host.OpenChat?.Id == message.Chat;
            if (here)
            {
                menu.Items.Add(MenuItem(Strings.T("Reply"), FluentIcons.Reply, () =>
                {
                    ClosePdfViewer();
                    host.Reply(message);
                }));
            }
            if (here || host.FromMediaWindow)
            {
                menu.Items.Add(MenuItem(Strings.T("Go to message"), FluentIcons.ToChat, () =>
                {
                    ClosePdfViewer();
                    host.GoToMessage(message);
                }));
            }
        }
        menu.Items.Add(MenuItem(Strings.T("Open with another app"), FluentIcons.Outside, OpenPdfElsewhere));
        if (_pdfViews.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem copy = MenuItem(Strings.T("Copy all text"), FluentIcons.Copy, CopyAllOfPdf);
            copy.IsEnabled = _pdfViews.Any(view => view.Text is { Text.Length: > 0 });
            menu.Items.Add(copy);
        }
        menu.ShowAt(_pdfMore, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedRight });
    }

    // --- the zoom -------------------------------------------------------------------

    private Border BuildPdfZoomBar()
    {
        _pdfZoomText = PdfNumber(14);
        _pdfZoomText.Width = 58;
        static Button Key(string icon, string tip, Action press) => MainWindow.ViewerKey(icon, tip, press, 36, 18);
        _pdfZoomBar = PdfPart(
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    Key(FluentIcons.Minus, Strings.T("Zoom out"), () => StepPdfZoom(-1)),
                    _pdfZoomText,
                    Key(FluentIcons.Plus, Strings.T("Zoom in"), () => StepPdfZoom(1)),
                    Key(FluentIcons.FitWidth, Strings.T("Fit to width"), () => SetPdfZoom(1)),
                    Key(FluentIcons.Tick, Strings.T("Done"), () => ShowPdfZoomBar(false)),
                },
            },
            new Thickness(8, 0, 8, 0));
        _pdfZoomBar.HorizontalAlignment = HorizontalAlignment.Center;
        _pdfZoomBar.Visibility = Visibility.Collapsed;
        return _pdfZoomBar;
    }

    /// <summary>The small pages, of a document with more than one, or for a
    /// while the zoom's buttons.</summary>
    private void SyncPdfMiddle()
    {
        Swap(_pdfZoomBar, _pdfZooming);
        Swap(_pdfStrip, !_pdfZooming && _pdfViews.Count > 1);

        static void Swap(Border part, bool shown)
        {
            if (shown == (part.Visibility == Visibility.Visible))
            {
                return;
            }
            Motion.Cancel(part);
            part.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown)
            {
                Motion.SlideUp(part, 10);
            }
        }
    }

    /// <summary>The zoom's buttons in the small pages' place.</summary>
    private void ShowPdfZoomBar(bool shown)
    {
        if (shown == _pdfZooming)
        {
            return;
        }
        if (shown && _pdfSearching)
        {
            CloseFindInPdf();
        }
        ClosePdfGoTo();
        _pdfZooming = shown;
        MarkPdfKey(_pdfZoomKey, shown);
        SyncPdfMiddle();
        if (_pdfOpen)
        {
            PdfActivity();
        }
    }

    // --- the search -----------------------------------------------------------------

    private Border BuildPdfSearch()
    {
        _pdfSearchBox = new TextBox
        {
            PlaceholderText = Strings.T("Find in document"),
            FontSize = 14.5,
            MinHeight = 34,
            Padding = new Thickness(0, 6, 4, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        PanelSearch.Bare(_pdfSearchBox);
        AutomationProperties.SetName(_pdfSearchBox, Strings.T("Find in document"));
        _pdfSearchBox.TextChanged += (_, _) =>
        {
            _pdfSearchDelay ??= NewPdfSearchDelay();
            _pdfSearchDelay.Stop();
            _pdfSearchDelay.Start();
        };
        _pdfSearchBox.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                _pdfSearchDelay?.Stop();
                if (_pdfMatches.Count == 0)
                {
                    FindInPdf();
                }
                else
                {
                    StepPdfMatch(PdfKeyHeld(VirtualKey.Shift) ? -1 : 1);
                }
            }
        };
        _pdfSearchCount = InfoPieces.Words("", 13, second: true);
        _pdfSearchCount.Margin = new Thickness(4, 0, 8, 0);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_pdfSearchCount, FontNumeralAlignment.Tabular);
        FrameworkElement sign = FluentIcons.Make(FluentIcons.Search, 18, Theme.Brush("TextFillColorSecondaryBrush"));
        sign.Margin = new Thickness(0, 0, 10, 0);
        var keys = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                MainWindow.ViewerKey(FluentIcons.ChevronUp, Strings.T("Previous (Shift+Enter)"), () => StepPdfMatch(-1), 36, 18),
                MainWindow.ViewerKey(FluentIcons.ChevronDown, Strings.T("Next (Enter)"), () => StepPdfMatch(1), 36, 18),
                MainWindow.ViewerKey(FluentIcons.Dismiss, Strings.T("Close search (Esc)"), CloseFindInPdf, 36, 18),
            },
        };
        Grid field = InfoPieces.Columns(0, (sign, false), (_pdfSearchBox, true), (_pdfSearchCount, false), (keys, false));
        field.Padding = new Thickness(0);
        _pdfSearchBar = PdfPart(field, new Thickness(16, 0, 5, 0), 48);
        _pdfSearchBar.HorizontalAlignment = HorizontalAlignment.Center;
        _pdfSearchBar.VerticalAlignment = VerticalAlignment.Bottom;
        _pdfSearchBar.Margin = new Thickness(0, 0, 0, PdfLineUnder + PdfLineHigh + 6);
        _pdfSearchBar.Visibility = Visibility.Collapsed;
        Brush? edge = _pdfSearchBar.BorderBrush;
        _pdfSearchBox.GotFocus += (_, _) => _pdfSearchBar.BorderBrush = Theme.Brush("AccentFillColorDefaultBrush");
        _pdfSearchBox.LostFocus += (_, _) => _pdfSearchBar.BorderBrush = edge;
        return _pdfSearchBar;
    }

    private void ShowPdfSearch(bool shown)
    {
        if (shown == _pdfSearching)
        {
            return;
        }
        _pdfSearching = shown;
        MarkPdfKey(_pdfSearchKey, shown);
        Motion.Cancel(_pdfSearchBar);
        _pdfSearchBar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (shown)
        {
            Motion.SlideUp(_pdfSearchBar, 14, Motion.Normal);
        }
        if (_pdfOpen)
        {
            PdfActivity();
        }
    }

    // --- away while it is read ------------------------------------------------------

    private void WatchPdfChrome()
    {
        // Any move over the reader brings it back (handled or not: selecting
        // takes the pointer).
        _pdfViewer!.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
        {
            // The pages scrolled under a pointer that rests are no move of it.
            Point at = args.GetCurrentPoint(_pdfViewer).Position;
            if (_pdfDragging || (Math.Abs(at.X - _pdfPointerAt.X) < 1.5 && Math.Abs(at.Y - _pdfPointerAt.Y) < 1.5))
            {
                return;
            }
            _pdfPointerAt = at;
            PdfActivity();
        }), true);
        // Tab goes from button to button: seen where it is.
        _pdfViewer.GotFocus += (_, args) =>
        {
            if (args.OriginalSource is Button)
            {
                PdfActivity();
            }
        };
        foreach (FrameworkElement part in new FrameworkElement[] { _pdfLine, _pdfShut })
        {
            part.PointerEntered += (_, _) => _pdfOverChrome = true;
            part.PointerExited += (_, _) => _pdfOverChrome = false;
        }
    }

    /// <summary>The pointer moved, or something of the line was opened: all of
    /// it shown, and gone again after a rest.</summary>
    private void PdfActivity()
    {
        if (!_pdfOpen)
        {
            return;
        }
        ShowPdfChrome(true);
        _pdfChromeTimer ??= NewPdfChromeTimer();
        _pdfChromeTimer.Stop();
        _pdfChromeTimer.Start();
    }

    private DispatcherTimer NewPdfChromeTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            // Without pages it is all there is to see.
            if (!_pdfOpen || _pdfViews.Count == 0)
            {
                return;
            }
            // Kept while in use: the pointer on it, a menu of its, what it opened.
            bool menuOpen = host.Root.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count > 0;
            if (_pdfOverChrome || menuOpen || _pdfSearching || _pdfZooming || _pdfAsking || host.Locked)
            {
                timer.Start();
                return;
            }
            ShowPdfChrome(false);
        };
        return timer;
    }

    private void ShowPdfChrome(bool shown)
    {
        if (shown == _pdfChromeShown)
        {
            return;
        }
        _pdfChromeShown = shown;
        foreach (FrameworkElement part in new FrameworkElement[] { _pdfLine, _pdfShut })
        {
            part.IsHitTestVisible = shown;
            Motion.Fade(part, shown ? 1 : 0, shown ? Motion.Fast : Motion.Slow, shown ? Motion.DecelerateMid : Motion.EasyEase);
        }
        if (shown)
        {
            HidePdfBubble();
            return;
        }
        _pdfOverChrome = false;
        // Not left on a button nobody sees, which Space would press.
        if (host.Root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focused
            && (IsInside(focused, _pdfLine) || IsInside(focused, _pdfShut)))
        {
            _pdfScroll.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>The reader opens: all of it shown.</summary>
    private void ResetPdfChrome()
    {
        _pdfChromeTimer?.Stop();
        _pdfChromeShown = true;
        _pdfOverChrome = false;
        foreach (FrameworkElement part in new FrameworkElement[] { _pdfLine, _pdfShut })
        {
            Motion.Cancel(part);
            part.Opacity = 1;
            part.IsHitTestVisible = true;
        }
        HidePdfBubble();
    }

    // --- the page's number beside it ------------------------------------------------

    private Border BuildPdfBubble()
    {
        _pdfBubbleText = PdfNumber(14);
        _pdfBubble = PdfPart(_pdfBubbleText, new Thickness(14, 0, 14, 0), 34);
        _pdfBubble.HorizontalAlignment = HorizontalAlignment.Right;
        _pdfBubble.Margin = new Thickness(0, 0, 26, 0);
        _pdfBubble.Opacity = 0;
        _pdfBubble.IsHitTestVisible = false;
        return _pdfBubble;
    }

    /// <summary>The pages moved with the line away.</summary>
    private void ShowPdfBubble()
    {
        if (_pdfChromeShown || !_pdfOpen || _pdfViews.Count < 2)
        {
            return;
        }
        if (_pdfBubble.Opacity < 1)
        {
            Motion.Fade(_pdfBubble, 1, Motion.Fast, Motion.DecelerateMid);
        }
        if (_pdfBubbleTimer is null)
        {
            _pdfBubbleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _pdfBubbleTimer.Tick += (_, _) => HidePdfBubble();
        }
        _pdfBubbleTimer.Stop();
        _pdfBubbleTimer.Start();
    }

    private void HidePdfBubble()
    {
        _pdfBubbleTimer?.Stop();
        if (_pdfBubble.Opacity > 0)
        {
            Motion.Fade(_pdfBubble, 0, Motion.Normal, Motion.EasyEase);
        }
    }

    // --- the light over a page being read -------------------------------------------

    private Rectangle? _pdfScan;
    private Storyboard? _pdfScanning;

    /// <summary>A light goes down the page whose pictures are being read.</summary>
    private void ScanPdfPage(int page)
    {
        EndPdfScan();
        if (!Motion.Enabled || _pdfViews[page].Frame.Child is not Grid face)
        {
            return;
        }
        double high = Math.Max(1, _pdfViews[page].Frame.Height), light = Math.Min(200, high * 0.3);
        static GradientStop At(double offset, byte alpha) => new() { Offset = offset, Color = Windows.UI.Color.FromArgb(alpha, 0x4A, 0xA3, 0xFF) };
        var move = new TranslateTransform();
        _pdfScan = new Rectangle
        {
            Height = light,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            RenderTransform = move,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops = { At(0, 0), At(0.985, 0x48), At(0.99, 0x99), At(1, 0x99) },
            },
        };
        face.Children.Add(_pdfScan);
        _pdfScanning = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        _pdfScanning.Children.Add(Motion.Tween(move, "Y", 0, high - light, 1500, Motion.EasyEase));
        _pdfScanning.Children.Add(Motion.Along(_pdfScan, "Opacity", new double[] { 0, 1, 1, 1, 1, 0 }, 300));
        _pdfScanning.Begin();
    }

    private void EndPdfScan()
    {
        _pdfScanning?.Stop();
        _pdfScanning = null;
        if (_pdfScan?.Parent is Panel face)
        {
            face.Children.Remove(_pdfScan);
        }
        _pdfScan = null;
    }
}
