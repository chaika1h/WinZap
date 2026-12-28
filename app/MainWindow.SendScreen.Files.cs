using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace WinZap;

/// <summary>The send screen's files: a PDF by its pages, a sound to listen
/// to, any other by its name.</summary>
public sealed partial class MainWindow
{
    private sealed partial class SendScreen
    {
        private const int PageWide = 1200;

        // --- a card for a file nothing shows of ------------------------------------------

        private Border _card = null!;
        private Border _cardIcon = null!;
        private TextBlock _cardName = null!, _cardAbout = null!;
        private Button _listen = null!;
        private Microsoft.UI.Xaml.Shapes.Path _listenShape = null!;
        private TextBlock _listenTime = null!;
        private Slider _listenAt = null!;
        private StackPanel _listenRow = null!;
        private bool _listenSyncing;

        // --- a PDF ---------------------------------------------------------------------------

        private readonly SendFrame _page = new();
        private readonly Image _pageImage = new() { Stretch = Stretch.Fill };
        private TextBlock _pageName = null!, _pageWords = null!;
        private SendTool _pageBack = null!, _pageOn = null!;
        private int _pageTools;
        /// <summary>The PDF shown, opened once another of its pages is asked for.</summary>
        private Task<PdfiumDocument>? _pdf;
        private int _pageAsked;

        private void BuildFiles()
        {
            _cardIcon = new Border { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center };
            _cardName = new TextBlock
            {
                FontSize = 17,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.Brush("TextFillColorPrimaryBrush"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 3,
            };
            _cardAbout = InfoPieces.Words("", 13, second: true);
            _cardAbout.HorizontalAlignment = HorizontalAlignment.Center;
            _listen = InfoPieces.Quiet(FluentIcons.Make(FluentIcons.Play, 18, 20, null, out _listenShape), 36, Strings.T("Listen"), () =>
            {
                TakeKeys();
                PlayOrPause();
            });
            _listen.Width = 36;
            _listen.CornerRadius = new CornerRadius(18);
            _listenAt = new Slider { Width = 128, Minimum = 0, Maximum = 1000, IsThumbToolTipEnabled = false, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(_listenAt, Strings.T("Position"));
            _listenAt.ValueChanged += (_, args) =>
            {
                if (!_listenSyncing && _opened)
                {
                    ToMoment(args.NewValue / 1000 * _player.PlaybackSession.Length().TotalSeconds);
                }
            };
            _listenTime = InfoPieces.Words("", 12.5, second: true);
            _listenRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _listen, _listenAt, _listenTime },
            };
            _card = InfoPieces.Card(
                new Thickness(22, 30, 22, 24),
                _cardIcon,
                new StackPanel { Spacing = 3, Margin = new Thickness(0, 16, 0, 12), Children = { _cardName, _cardAbout } },
                _listenRow);
            _card.Width = 300;
            _card.CornerRadius = new CornerRadius(12);
            _card.HorizontalAlignment = HorizontalAlignment.Center;
            _card.VerticalAlignment = VerticalAlignment.Center;

            _page.Inside.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
            _page.Inside.Children.Add(_pageImage);
            double rolled = 0;
            _page.View.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _page.View.PointerWheelChanged += (_, args) =>
            {
                // A notch of the wheel, a page.
                rolled += args.GetCurrentPoint(_page.View).Properties.MouseWheelDelta;
                if (Math.Abs(rolled) >= 120 && Item is { PageCount: > 1 } item)
                {
                    GoToPage(item, item.Page + (rolled < 0 ? 1 : -1));
                    rolled = 0;
                }
                args.Handled = true;
            };
            _pageName = InfoPieces.Words("", 13, strong: true);
            _pageName.MaxWidth = 260;
            _pageName.Margin = new Thickness(12, 0, 6, 0);
            _pageWords = InfoPieces.Words("", 13);
            _pageWords.MinWidth = 56;
            _pageWords.TextAlignment = TextAlignment.Center;
            _pageBack = new SendTool("", "", Strings.T("Previous page"), () => Turn(-1));
            _pageBack.Wear(FluentIcons.MakeSmall(FluentIcons.Small.ChevronLeft));
            _pageOn = new SendTool("", "", Strings.T("Next page"), () => Turn(1));
            _pageOn.Wear(FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight));
            _pageTools = _bar.Add(new object?[] { _pageName, null, _pageBack, _pageWords, _pageOn });
        }

        private void Turn(int by)
        {
            if (Item is { } item)
            {
                GoToPage(item, item.Page + by);
            }
        }

        private FrameworkElement ShowFile(MediaDraft item)
        {
            if (item.Preview is not null && item.PageCount > 0)
            {
                ShowPage(item);
                return _page.View;
            }
            _cardName.Text = item.FileName;
            string kind = Path.GetExtension(item.FileName).TrimStart('.').ToUpperInvariant();
            _cardAbout.Text = kind.Length is > 0 and <= 5 ? $"{kind} · {Format.Size(item.FileSize)}" : Format.Size(item.FileSize);
            FrameworkElement icon = FluentIcons.Make(item.IsSound ? FluentIcons.Audio : FluentIcons.Document, 40, Theme.Brush("AccentTextFillColorPrimaryBrush"));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            _cardIcon.Child = new Grid
            {
                Children =
                {
                    new Border { CornerRadius = new CornerRadius(18), Background = Theme.Brush("AccentFillColorDefaultBrush"), Opacity = 0.14 },
                    icon,
                },
            };
            _listenRow.Visibility = item.IsSound ? Visibility.Visible : Visibility.Collapsed;
            if (item is { IsSound: true, SourceFile: StorageFile sound } && !_settling)
            {
                Load(sound.Path, 0);
            }
            SyncListen();
            if (item.Kind == "document")
            {
                _ = ReadPdfAsync(item);
            }
            return _card;
        }

        private int FileTools(MediaDraft item)
        {
            if (item.PageCount < 1 || item.Preview is null)
            {
                return -1;
            }
            _pageName.Text = item.FileName;
            ToolTipService.SetToolTip(_pageName, item.FileName);
            _pageWords.Text = $"{item.Page + 1} / {item.PageCount}";
            _pageBack.Allow(item.Page > 0);
            _pageOn.Allow(item.Page < item.PageCount - 1);
            return _pageTools;
        }

        // --- a sound file ------------------------------------------------------------------

        private void SyncListen()
        {
            if (_listenRow is null || Item is not { IsSound: true } item)
            {
                return;
            }
            string name = Strings.T(_playing ? "Pause" : "Listen");
            _listenShape.Data = ShapeOf(_playing ? FluentIcons.Pause : FluentIcons.Play);
            AutomationProperties.SetName(_listen, name);
            ToolTipService.SetToolTip(_listen, name);
            double length = _opened ? _player.PlaybackSession.Length().TotalSeconds : item.Duration;
            double at = _opened ? (_seek.Busy ? _moment : _player.PlaybackSession.Position.TotalSeconds) : 0;
            _listenAt.IsEnabled = _opened && length > 0;
            _listenSyncing = true;
            _listenAt.Value = length > 0 ? Math.Clamp(at / length * 1000, 0, 1000) : 0;
            _listenSyncing = false;
            _listenTime.Text = _opened || length <= 0
                ? Format.Duration((long)at)
                : Format.Duration((long)Math.Round(length));
        }

        // --- a PDF's pages -------------------------------------------------------------------

        /// <summary>A PDF's first page, for its card's place, its small
        /// picture and the one the phone shows; and how many it has.</summary>
        private async Task ReadPdfAsync(MediaDraft item)
        {
            if (item.PdfRead)
            {
                return;
            }
            item.PdfRead = true;
            if (!PdfReader.IsPdf(item.Path))
            {
                return;
            }
            try
            {
                if (await PdfiumDocument.RenderFirstPageWithCountAsync(item.Path, PageWide, lowPriority: false) is not (PdfBitmap drawn, int pages)
                    || _closed || item.Removed)
                {
                    return;
                }
                item.Preview = Picture(drawn);
                item.PageCount = pages;
                if (item.Thumb.Length == 0)
                {
                    item.Thumb = await EncodePdfThumbAsync(drawn);
                }
                if (_closed)
                {
                    return;
                }
                if (ReferenceEquals(Item, item))
                {
                    Show();
                    Motion.FadeIn(_page.View);
                }
                else
                {
                    SyncTiles();
                }
            }
            catch (Exception)
            {
                // Locked by a password, or damaged: its card stays.
            }
        }

        private static WriteableBitmap Picture(PdfBitmap drawn)
        {
            var picture = new WriteableBitmap(drawn.Width, drawn.Height);
            drawn.Pixels.CopyTo(0, picture.PixelBuffer, 0, drawn.Pixels.Length);
            picture.Invalidate();
            return picture;
        }

        private void ShowPage(MediaDraft item)
        {
            if (item.Page == 0)
            {
                PutPage(item.Preview);
            }
            else if (_pdf is null)
            {
                // Come back to: the page it was left at.
                GoToPage(item, item.Page, again: true);
            }
        }

        private void PutPage(ImageSource? picture)
        {
            if (picture is WriteableBitmap page && !ReferenceEquals(_pageImage.Source, page))
            {
                _pageImage.Source = page;
                _page.Shape(page.PixelWidth, page.PixelHeight);
            }
        }

        private async void GoToPage(MediaDraft item, int to, bool again = false)
        {
            to = Math.Clamp(to, 0, item.PageCount - 1);
            if ((to == item.Page && !again) || _sending)
            {
                return;
            }
            bool back = to < item.Page;
            item.Page = to;
            int asked = ++_pageAsked;
            Sync();
            try
            {
                ImageSource? picture = item.Preview;
                if (to > 0)
                {
                    PdfiumDocument pdf = await (_pdf ??= PdfiumDocument.OpenAsync(item.Path));
                    if (asked != _pageAsked || _closed || !ReferenceEquals(Item, item))
                    {
                        return;
                    }
                    picture = await pdf.RenderAsync(to, PageWide) is PdfBitmap drawn ? Picture(drawn) : null;
                }
                if (picture is null || asked != _pageAsked || _closed || !ReferenceEquals(Item, item))
                {
                    return;
                }
                PutPage(picture);
                if (!again)
                {
                    Motion.DrillIn(_page.View, back);
                }
            }
            catch (Exception)
            {
                // The page shown stays.
            }
        }

        private async void ClosePdf()
        {
            _pageAsked++;
            if (_pdf is not { } open)
            {
                return;
            }
            _pdf = null;
            try
            {
                (await open).Dispose();
            }
            catch (Exception)
            {
                // It never opened.
            }
        }
    }
}
