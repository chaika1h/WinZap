using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

namespace WinZap;

/// <summary>
/// The text in a photo: a light goes over it while Windows reads it, then its
/// lines stand out where they are. A click on one copies it; all of them, or
/// a part, or another language, from what takes the filmstrip's place.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A line of a photo's text, and where it is, of the photo's
    /// width and height.</summary>
    private readonly record struct ReadLine(string Text, Rect Place);

    /// <summary>The text of the one showing is being read, or shown.</summary>
    private bool _viewerReading;
    private bool _viewerTextShown;
    /// <summary>Counts the readings, so one that ends late, after another
    /// photo or the viewer's end, says nothing.</summary>
    private int _viewerTextTurn;
    private string _viewerText = "";
    private readonly List<(Grid View, Rect Place)> _viewerLines = [];
    private Border _viewerTextBar = null!;
    private Button _viewerTextAll = null!;
    private TextBlock _viewerTextAllWords = null!;
    private FrameworkElement _viewerTextAllTick = null!;
    private Border? _viewerSweep;

    private Border BuildViewerTextBar()
    {
        _viewerTextAllWords = new TextBlock { Text = Strings.T("Copy all"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        _viewerTextAllTick = FluentIcons.Make(FluentIcons.Tick, 18, Res<Brush>("TextOnAccentFillColorPrimaryBrush"));
        _viewerTextAllTick.HorizontalAlignment = HorizontalAlignment.Center;
        _viewerTextAllTick.Visibility = Visibility.Collapsed;
        _viewerTextAll = new Button
        {
            Style = Res<Style>("AccentButtonStyle"),
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(17),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new Grid { Children = { _viewerTextAllWords, _viewerTextAllTick } },
        };
        AutomationProperties.SetName(_viewerTextAll, Strings.T("Copy all"));
        _viewerTextAll.Click += async (_, _) =>
        {
            CopyToClipboard(_viewerText);
            int turn = _viewerTextTurn;
            _viewerTextAllWords.Opacity = 0;
            _viewerTextAllTick.Visibility = Visibility.Visible;
            Motion.Draw(_viewerTextAllTick, 18);
            foreach ((Grid line, _) in _viewerLines)
            {
                TickViewerLine(line);
            }
            await Task.Delay(1300);
            if (turn == _viewerTextTurn)
            {
                _viewerTextAllWords.Opacity = 1;
                _viewerTextAllTick.Visibility = Visibility.Collapsed;
            }
        };
        var keys = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Children =
            {
                _viewerTextAll,
                ViewerKey(FluentIcons.Text, Strings.T("Text in image"), () => _ = ShowViewerTextAsync(), 36, 18),
                ViewerKey(FluentIcons.Dismiss, Strings.T("Close"), EndViewerText, 36, 18),
            },
        };
        _viewerTextBar = ViewerPill(keys, new Thickness(4, 0, 4, 0));
        return _viewerTextBar;
    }

    private static OcrEngine? TextReader(IReadOnlyList<Windows.Globalization.Language> available) =>
        OcrEngine.TryCreateFromUserProfileLanguages() ?? (available.Count > 0 ? OcrEngine.TryCreateFromLanguage(available[0]) : null);

    private async Task ExtractViewerTextAsync()
    {
        // Pressed again, the photo is as it was.
        if (_viewerReading)
        {
            EndViewerText();
            return;
        }
        if (_ocrBusy || _viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        if (item.Kind != "image" || item.Path.Length == 0 || !File.Exists(item.Path))
        {
            return;
        }
        if (TextReader(OcrEngine.AvailableRecognizerLanguages) is not OcrEngine engine)
        {
            Toast(Strings.T("No Windows OCR language pack installed"), ToastKind.Error);
            return;
        }
        ZoomViewerAt(ViewerMiddle, 1, glide: false);
        _ocrBusy = true;
        _viewerReading = true;
        int turn = ++_viewerTextTurn;
        MarkViewerOcr(true);
        SyncViewerMiddle();
        SweepViewer();
        try
        {
            // The light goes over it once at least.
            Task<(List<ReadLine> Lines, double Turned)> reading = ReadImageAsync(item.Path, engine);
            await Task.WhenAll(reading, Task.Delay(Motion.Enabled ? SweepMs : 0));
            if (turn != _viewerTextTurn)
            {
                return;
            }
            (List<ReadLine> lines, double turned) = await reading;
            // The search finds it by this from now on.
            if (item.Chat.Length > 0 && item.Id.Length > 0)
            {
                Engine.PictureRead(item.Chat, item.Id, TextOf(lines));
            }
            if (lines.Count == 0)
            {
                EndViewerText();
                Toast(Strings.T("No text found in image"), ToastKind.Info);
                return;
            }
            StopSweep();
            _viewerText = TextOf(lines);
            _viewerTextShown = true;
            ShowViewerLines(lines, turned);
            SyncViewerMiddle();
        }
        catch (Exception)
        {
            if (turn == _viewerTextTurn)
            {
                EndViewerText();
                Toast(Strings.T("Couldn't read text from image"), ToastKind.Error);
            }
        }
        finally
        {
            if (turn == _viewerTextTurn)
            {
                _ocrBusy = false;
            }
        }
    }

    private static string TextOf(IEnumerable<ReadLine> lines) => string.Join(Environment.NewLine, lines.Select(line => line.Text));

    /// <summary>The photo as it was, the filmstrip back.</summary>
    private void EndViewerText()
    {
        if (!_viewerReading)
        {
            return;
        }
        _viewerTextTurn++;
        _ocrBusy = false;
        _viewerReading = false;
        _viewerTextShown = false;
        _viewerText = "";
        StopSweep();
        _viewerLines.Clear();
        _viewerMarks.Children.Clear();
        _viewerMarks.RenderTransform = null;
        _viewerTextAllWords.Opacity = 1;
        _viewerTextAllTick.Visibility = Visibility.Collapsed;
        MarkViewerOcr(false);
        SyncViewerMiddle();
    }

    private void MarkViewerOcr(bool on)
    {
        _viewerOcr.Background = on ? Res<Brush>("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (_viewerOcr.Content is PathIcon sign)
        {
            if (on)
            {
                sign.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
            }
            else
            {
                sign.ClearValue(IconElement.ForegroundProperty);
            }
        }
    }

    // --- the light that reads ----------------------------------------------------

    private const int SweepMs = 950;

    private void SweepViewer()
    {
        StopSweep();
        if (!Motion.Enabled)
        {
            return;
        }
        double wide = Math.Max(1, _viewerFrame.Width), high = Math.Max(1, _viewerFrame.Height), light = wide * 0.46;
        static GradientStop At(double offset, byte alpha) => new() { Offset = offset, Color = Windows.UI.Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF) };
        var move = new TranslateTransform { X = wide };
        _viewerSweep = new Border
        {
            Width = light,
            Height = high,
            IsHitTestVisible = false,
            RenderTransform = move,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                GradientStops = { At(0, 0), At(0.3, 0x14), At(0.88, 0x80), At(0.98, 0xF0), At(1, 0) },
            },
        };
        // Not past the photo's edges.
        _viewerMarks.Clip = new RectangleGeometry { Rect = new Rect(0, 0, wide, high) };
        _viewerMarks.Children.Add(_viewerSweep);
        DoubleAnimationUsingKeyFrames over = Motion.Tween(move, "X", -light, wide, SweepMs, Motion.EasyEase);
        // Again, should Windows take longer.
        over.RepeatBehavior = RepeatBehavior.Forever;
        var story = new Storyboard { Children = { over } };
        Motion.Play(_viewerSweep, story);
    }

    private void StopSweep()
    {
        if (_viewerSweep is null)
        {
            return;
        }
        Motion.Cancel(_viewerSweep);
        _viewerMarks.Children.Remove(_viewerSweep);
        _viewerMarks.Clip = null;
        _viewerSweep = null;
    }

    // --- the lines ------------------------------------------------------------------

    private void ShowViewerLines(List<ReadLine> lines, double turned)
    {
        _viewerLines.Clear();
        _viewerMarks.Children.Clear();
        // Read straight, whatever the photo's lines lean by.
        _viewerMarks.RenderTransformOrigin = new Point(0.5, 0.5);
        _viewerMarks.RenderTransform = new RotateTransform { Angle = turned };
        foreach (ReadLine line in lines)
        {
            Grid mark = ViewerLineMark(line.Text);
            _viewerLines.Add((mark, line.Place));
            _viewerMarks.Children.Add(mark);
        }
        PlaceViewerMarks();
        for (int order = 0; order < _viewerLines.Count; order++)
        {
            if (Motion.Enabled)
            {
                Motion.Rise(_viewerLines[order].View, Math.Min(order, 12), apart: 45);
            }
        }
    }

    /// <summary>A line's frame, a button; and its tick over the frame's corner,
    /// beside the button, which would cut it off there.</summary>
    private static Grid ViewerLineMark(string text)
    {
        FrameworkElement tick = FluentIcons.MakeSmall(FluentIcons.Small.Tick, 14, Res<Brush>("TextOnAccentFillColorPrimaryBrush"));
        var badge = new Border
        {
            Width = 24,
            Height = 24,
            Margin = new Thickness(0, -12, -12, 0),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(1.5),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = tick,
        };
        // Seen on a white page and on a dark photo: white with a dark line
        // round it, over a grey that is neither.
        static SolidColorBrush Grey(byte alpha) => new(Windows.UI.Color.FromArgb(alpha, 0x80, 0x80, 0x80));
        var edge = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x73, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            Child = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(2),
                Background = Grey(0x24),
            },
        };
        var button = new Button
        {
            Content = edge,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        button.Resources["ButtonBackgroundPointerOver"] = Grey(0x3D);
        button.Resources["ButtonBackgroundPressed"] = Grey(0x5C);
        CallKey.Say(button, Strings.T("Copy"));
        AutomationProperties.SetName(button, text);
        var mark = new Grid { Children = { Cursors.Hand(button), badge }, Tag = badge };
        button.Click += (_, _) =>
        {
            CopyToClipboard(text);
            TickViewerLine(mark);
        };
        return mark;
    }

    /// <summary>Copied: a tick at its corner for a moment.</summary>
    private static async void TickViewerLine(Grid line)
    {
        if (line.Tag is not Border badge || badge.Visibility == Visibility.Visible)
        {
            return;
        }
        // Over the lines beside it, too.
        Canvas.SetZIndex(line, 1);
        badge.Visibility = Visibility.Visible;
        Motion.PopIn(badge);
        await Task.Delay(1300);
        badge.Visibility = Visibility.Collapsed;
        Canvas.SetZIndex(line, 0);
    }

    /// <summary>The lines where they are on the photo, at its size now.</summary>
    private void PlaceViewerMarks()
    {
        (double wide, double high) = (_viewerFrame.Width, _viewerFrame.Height);
        if (!(wide > 0) || !(high > 0))
        {
            return;
        }
        (_viewerMarks.Width, _viewerMarks.Height) = (wide, high);
        const double round = 5;
        foreach ((Grid view, Rect place) in _viewerLines)
        {
            view.Width = (place.Width * wide) + (2 * round);
            view.Height = (place.Height * high) + (2 * round);
            Canvas.SetLeft(view, (place.X * wide) - round);
            Canvas.SetTop(view, (place.Y * high) - round);
        }
    }

    // --- in a window of its own: a part of it, or another language ------------------

    private async Task ShowViewerTextAsync()
    {
        if (!_viewerTextShown || _viewerItems.Count == 0)
        {
            return;
        }
        string text = _viewerText, path = _viewerItems[_viewerIndex].Path;
        IReadOnlyList<Windows.Globalization.Language> available = OcrEngine.AvailableRecognizerLanguages;
        // AcceptsReturn MUST be set before Text; otherwise WinUI 3 TextBox
        // strips everything after the first newline during Text assignment.
        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            MinHeight = 160,
            MaxHeight = 360,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, Strings.T("Text in image"));
        box.Text = text;
        var body = new StackPanel { Spacing = 12 };
        if (available.Count > 1)
        {
            string used = TextReader(available)?.RecognizerLanguage.LanguageTag ?? "";
            var languages = new ComboBox { MinWidth = 200 };
            foreach (Windows.Globalization.Language language in available)
            {
                languages.Items.Add(new ComboBoxItem { Content = language.DisplayName });
            }
            languages.SelectedIndex = Math.Max(0, available.ToList().FindIndex(language => language.LanguageTag.Equals(used, StringComparison.OrdinalIgnoreCase)));
            languages.SelectionChanged += async (_, _) =>
            {
                if (languages.SelectedIndex < 0 || OcrEngine.TryCreateFromLanguage(available[languages.SelectedIndex]) is not OcrEngine other)
                {
                    return;
                }
                languages.IsEnabled = false;
                try
                {
                    text = TextOf((await ReadImageAsync(path, other)).Lines);
                    box.Text = text.Length == 0 ? Strings.T("No text found in image") : text;
                }
                catch (Exception)
                {
                    // What was read before stays.
                }
                finally
                {
                    languages.IsEnabled = true;
                }
            };
            body.Children.Add(languages);
        }
        body.Children.Add(box);
        ContentDialog? dialog = null;
        var copy = new Button { Content = Strings.T("Copy all"), Style = Res<Style>("AccentButtonStyle"), HorizontalAlignment = HorizontalAlignment.Right };
        copy.Click += (_, _) =>
        {
            dialog?.Hide();
            CopyToClipboard(text);
            Toast(Strings.T("Text copied"), ToastKind.Success);
        };
        body.Children.Add(copy);
        dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("Text in image"), body, 500);
        await HeadedDialog.AskAsync(dialog);
    }

    /// <summary>A photo's lines, and by how much they lean, in degrees.</summary>
    private static Task<(List<ReadLine> Lines, double Turned)> ReadImageAsync(string path, OcrEngine engine) => Task.Run(async () =>
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);

        uint width = decoder.OrientedPixelWidth;
        uint height = decoder.OrientedPixelHeight;
        uint maxDim = OcrEngine.MaxImageDimension;
        var transform = new BitmapTransform();
        if (width > maxDim || height > maxDim)
        {
            double scale = Math.Min((double)maxDim / width, (double)maxDim / height);
            transform.ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale));
            transform.ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        else if (Math.Max(width, height) < 1600 && width > 0 && height > 0)
        {
            // WhatsApp compresses screenshots; modest upscaling improves small-font OCR accuracy.
            double up = Math.Min(2.0, Math.Min((double)maxDim / width, (double)maxDim / height));
            if (up > 1.1)
            {
                transform.ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * up));
                transform.ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * up));
                transform.InterpolationMode = BitmapInterpolationMode.Cubic;
            }
        }

        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage);

        OcrResult result = await engine.RecognizeAsync(bitmap);
        var lines = new List<ReadLine>();
        foreach (OcrLine line in result.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text) || line.Words.Count == 0)
            {
                continue;
            }
            Rect place = line.Words[0].BoundingRect;
            foreach (OcrWord word in line.Words)
            {
                place.Union(word.BoundingRect);
            }
            lines.Add(new ReadLine(line.Text, new Rect(place.X / bitmap.PixelWidth, place.Y / bitmap.PixelHeight,
                place.Width / bitmap.PixelWidth, place.Height / bitmap.PixelHeight)));
        }
        return (lines, result.TextAngle ?? 0);
    });
}
