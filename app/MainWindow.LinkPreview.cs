using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// A link's preview while a message with one is written, as WhatsApp's:
/// a moment after the link is typed its page is read (by the engine), and
/// its picture, title, description and site show above the message box,
/// with ✕ to send the link without it. Sent with the message: the words,
/// a small picture inside it and the full one beside it, so it shows large.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A preview ready to send with the message.</summary>
    private sealed record LinkReady(
        string Url, string Title, string Description, bool Video,
        string Thumb, string Full, uint Width, uint Height);

    private Grid _linkCard = null!;

    /// <summary>The room each takes over the text box, while it is there:
    /// the reply being written (or the message edited), the link's card.</summary>
    private Fold _replyFold = null!;
    private Fold _linkFold = null!;

    private Border _linkPictureBox = null!;
    private Image _linkPicture = null!;
    private Border _linkPlay = null!;
    private TextBlock _linkTitle = null!;
    private TextBlock _linkDescription = null!;
    private TextBlock _linkSite = null!;

    /// <summary>The link whose page was asked for; the one ✕ dropped; the
    /// one waiting to be asked for once typing pauses.</summary>
    private string? _previewAsked;
    private string? _previewDismissed;
    private string? _previewWaiting;
    private LinkReady? _previewReady;
    private DispatcherTimer? _previewTimer;

    /// <summary>The first web address in the text, as a message's links are found.</summary>
    [GeneratedRegex(@"(https?://|www\.)[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkInText();

    /// <summary>The small picture inside the message, and the full one beside it.</summary>
    private const uint LinkThumbSide = 160;
    private const uint LinkFullSide = 1200;

    private void BuildLinkCard()
    {
        _linkPicture = new Image { Stretch = Stretch.UniformToFill };
        _linkPlay = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "", FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            Visibility = Visibility.Collapsed,
        };
        var picture = new Grid();
        picture.Children.Add(_linkPicture);
        picture.Children.Add(_linkPlay);
        _linkPictureBox = new Border
        {
            Width = 92,
            CornerRadius = new CornerRadius(8, 0, 0, 8),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Child = picture,
        };
        _linkTitle = new TextBlock
        {
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        _linkDescription = new TextBlock
        {
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
        };
        _linkSite = new TextBlock
        {
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(14, 10, 8, 10) };
        words.Children.Add(_linkTitle);
        words.Children.Add(_linkDescription);
        words.Children.Add(_linkSite);
        var close = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 14 },
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(close, Strings.T("Remove link preview"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, Strings.T("Remove link preview"));
        close.Click += (_, _) =>
        {
            _previewDismissed = _previewReady?.Url ?? _previewAsked;
            HideLinkCard();
        };
        _linkCard = new Grid
        {
            MinHeight = 72,
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
        };
        _linkCard.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _linkCard.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _linkCard.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _linkCard.Children.Add(_linkPictureBox);
        Grid.SetColumn(words, 1);
        _linkCard.Children.Add(words);
        Grid.SetColumn(close, 2);
        _linkCard.Children.Add(close);

        // The reply being written and the link's preview share the row
        // above the text, one over the other.
        int row = Grid.GetRow(ReplyBar);
        int column = Grid.GetColumn(ReplyBar);
        int span = Grid.GetColumnSpan(ReplyBar);
        ComposerArea.Children.Remove(ReplyBar);
        var above = new StackPanel();
        _replyFold = new Fold(ReplyBar);
        _linkFold = new Fold(_linkCard);
        above.Children.Add(_replyFold.Room);
        above.Children.Add(_linkFold.Room);
        Grid.SetRow(above, row);
        Grid.SetColumn(above, column);
        Grid.SetColumnSpan(above, span);
        ComposerArea.Children.Add(above);

        Composer.TextChanged += (_, _) => LinkTextChanged();
    }

    /// <summary>The text changed: a new link's page is asked for once typing
    /// pauses; with no link (or an edit being written) the card goes.</summary>
    private void LinkTextChanged()
    {
        string? url = _open is null || _editing is not null ? null : FirstLink(Composer.Text);
        if (url is null || url == _previewDismissed)
        {
            _previewWaiting = null;
            _previewAsked = null;
            HideLinkCard();
            return;
        }
        if (url == _previewAsked || url == _previewWaiting)
        {
            return;
        }
        HideLinkCard();
        _previewAsked = null;
        _previewWaiting = url;
        _previewTimer ??= NewLinkTimer();
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private DispatcherTimer NewLinkTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_previewWaiting is string url)
            {
                _previewWaiting = null;
                _previewAsked = url;
                Engine.PreviewLink(url);
            }
        };
        return timer;
    }

    private static string? FirstLink(string text)
    {
        Match match = LinkInText().Match(text);
        if (!match.Success)
        {
            return null;
        }
        // A sentence's full stop or unbalanced closing bracket is not part of the address.
        string url = RichBody.TrimUrlTrailing(match.Value);
        return url.Length >= 7 ? url : null;
    }

    private void HideLinkCard(bool atOnce = false)
    {
        _previewReady = null;
        _linkFold.Close(atOnce, gone: () => _linkPicture.Source = null);
    }

    /// <summary>The "link_preview" event: the page read. Shown when it is
    /// still the link being written and it gave a title.</summary>
    private async void LinkPreviewArrived(JsonElement json)
    {
        string url = json.GetProperty("url").GetString() ?? "";
        string title = json.GetProperty("title").GetString() ?? "";
        if (url != _previewAsked || url == _previewDismissed || title.Length == 0)
        {
            return;
        }
        string description = json.GetProperty("description").GetString() ?? "";
        string site = json.GetProperty("site").GetString() ?? "";
        bool video = json.GetProperty("video").GetBoolean();
        byte[] image = Convert.FromBase64String(json.GetProperty("image").GetString() ?? "");
        (string thumb, string full, uint width, uint height, BitmapImage? shown) = image.Length > 0
            ? await LinkPictures(image)
            : ("", "", 0u, 0u, null);
        bool playDrawn = video && shown is not null && await PlayDrawnIn(image);
        // Typing went on meanwhile.
        if (url != _previewAsked || url == _previewDismissed)
        {
            return;
        }
        _previewReady = new LinkReady(url, title, description, video, thumb, full, width, height);
        _linkTitle.Text = title;
        _linkDescription.Text = description;
        _linkDescription.Visibility = description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _linkSite.Text = site;
        _linkPicture.Source = shown;
        _linkPictureBox.Visibility = shown is null ? Visibility.Collapsed : Visibility.Visible;
        _linkPlay.Visibility = video && shown is not null && !playDrawn ? Visibility.Visible : Visibility.Collapsed;
        _linkFold.Open();
    }

    /// <summary>The page's picture as the message carries it: a small JPEG
    /// inside it and a full one (its size too), and one to show here.
    /// Nothing for a picture Windows can't read (an SVG, say).</summary>
    private static async Task<(string Thumb, string Full, uint Width, uint Height, BitmapImage? Shown)> LinkPictures(byte[] image)
    {
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(image.AsBuffer());
            source.Seek(0);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(source);
            (uint width, uint height) = Fit(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, LinkFullSide);
            using var full = new InMemoryRandomAccessStream();
            await Encode(decoder, full, width, height, 0.82);
            (uint thumbWidth, uint thumbHeight) = Fit(width, height, LinkThumbSide);
            using var thumb = new InMemoryRandomAccessStream();
            await Encode(decoder, thumb, thumbWidth, thumbHeight, 0.7);
            byte[] fullBytes = await ReadAll(full);
            byte[] thumbBytes = await ReadAll(thumb);
            var shown = new BitmapImage { DecodePixelWidth = 200 };
            full.Seek(0);
            await shown.SetSourceAsync(full);
            return (Convert.ToBase64String(thumbBytes), Convert.ToBase64String(fullBytes), width, height, shown);
        }
        catch (Exception)
        {
            return ("", "", 0, 0, null);
        }
    }

    private static async Task<byte[]> ReadAll(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>The preview to send with <paramref name="text"/>: the one
    /// shown, when its link is still in it. The card goes once sent.</summary>
    private JsonObject? TakeLinkPreview(string text)
    {
        LinkReady? ready = _linkFold.IsOpen ? _previewReady : null;
        _previewAsked = null;
        _previewWaiting = null;
        _previewDismissed = null;
        HideLinkCard();
        if (ready is null || !text.Contains(ready.Url, StringComparison.Ordinal))
        {
            return null;
        }
        return new JsonObject
        {
            ["url"] = ready.Url,
            ["title"] = ready.Title,
            ["description"] = ready.Description,
            ["video"] = ready.Video,
            ["thumb"] = ready.Thumb,
            ["full"] = ready.Full,
            ["width"] = ready.Width,
            ["height"] = ready.Height,
        };
    }
}
