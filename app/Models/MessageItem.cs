using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>One message bubble.</summary>
public sealed partial class MessageItem : INotifyPropertyChanged
{
    /// <summary>A photo's or video's box, as WhatsApp's: a portrait one is
    /// this tall and at least PhotoNarrowest wide (taller ones cropped to
    /// that), a landscape one this wide and at least PhotoLowest tall. As
    /// WhatsApp's, a wide one (a screenshot of a page, 4:1) shows whole, a
    /// short strip; only a panorama past that is cropped.</summary>
    private const double PhotoSide = 330;
    private const double PhotoNarrowest = 240;
    private const double PhotoLowest = 60;
    /// <summary>A video note's circle.</summary>
    internal const double RoundSide = 240;
    private const double StickerSide = 210;

    private ImageSource? _picture;
    /// <summary>Whether the full picture is shown (not just the preview).</summary>
    private bool _hasFullPicture;

    public string Id { get; set; } = "";
    public string Chat { get; set; } = "";
    public string Text { get; set; } = "";
    public string SenderName { get; set; } = "";

    /// <summary>The sender is in the address book.</summary>
    public bool SenderSaved { get; set; }
    /// <summary>"+905551234567"; empty when unknown.</summary>
    public string SenderNumber { get; set; } = "";

    /// <summary>As WhatsApp shows a sender in a group: a contact by their
    /// saved name; a WhatsApp @username as-is; anyone else by "~ Name" with
    /// their formatted number beside it, or their formatted number alone.</summary>
    public string SenderTitle
    {
        get
        {
            if (SenderSaved)
            {
                return SenderName.Length > 0 ? SenderName : SenderNumber;
            }
            if (SenderName.Length == 0 || IsPhoneOrId(SenderName))
            {
                if (SenderNumber.Length > 0)
                {
                    return SenderNumber;
                }
                return SenderName.StartsWith('+') ? Phone.Format(SenderName) : SenderName;
            }
            return SenderName.StartsWith('@') ? SenderName : "~ " + SenderName;
        }
    }

    public Visibility SenderNumberVisibility =>
        !SenderSaved
        && SenderNumber.Length > 0
        && !SenderName.StartsWith('@')
        && !IsPhoneOrId(SenderName)
        && !SameDigits(SenderTitle, SenderNumber)
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>DisplayName for PersonPicture: empty for phone numbers, raw IDs,
    /// and @handles so WinUI shows the clean person silhouette instead of a digit
    /// like "9".</summary>
    public string SenderAvatarName => AvatarDisplayName(SenderName);

    internal static string AvatarDisplayName(string name) =>
        string.IsNullOrWhiteSpace(name) || name.StartsWith('+') || name.StartsWith('@') || IsPhoneOrId(name)
            ? ""
            : name;

    private static bool IsPhoneOrId(string value)
    {
        if (value.Length == 0)
        {
            return true;
        }
        if (value[0] == '+')
        {
            return true;
        }
        bool hasDigit = false;
        foreach (char c in value)
        {
            if (char.IsDigit(c))
            {
                hasDigit = true;
            }
            else if (c is not (' ' or '-' or '(' or ')' or '.'))
            {
                return false;
            }
        }
        return hasDigit;
    }

    private static bool SameDigits(string a, string b)
    {
        int ia = 0, ib = 0;
        bool any = false;
        while (true)
        {
            while (ia < a.Length && !char.IsDigit(a[ia]))
            {
                ia++;
            }
            while (ib < b.Length && !char.IsDigit(b[ib]))
            {
                ib++;
            }
            if (ia == a.Length || ib == b.Length)
            {
                return any && ia == a.Length && ib == b.Length;
            }
            if (a[ia] != b[ib])
            {
                return false;
            }
            any = true;
            ia++;
            ib++;
        }
    }

    /// <summary>The tag a group member gave themselves in that group
    /// ("captain"), shown under their name; empty for none.</summary>
    public string SenderLabel
    {
        get => _senderLabel;
        set
        {
            if (_senderLabel == value)
            {
                return;
            }
            _senderLabel = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SenderLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SenderLabelVisibility)));
        }
    }

    private string _senderLabel = "";

    /// <summary>What shows beside the sender's name: the number of someone
    /// not in our contacts.</summary>
    public string SenderDetail => SenderNumberVisibility == Visibility.Visible ? SenderNumber : "";

    public Visibility SenderDetailVisibility => SenderDetail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Their group tag, a pill beside the name (under it when both
    /// don't fit), as WhatsApp shows it: wherever the name shows.</summary>
    public Visibility SenderLabelVisibility =>
        SenderLabel.Length > 0 && SenderVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Each group member's own colour, the one their picture has
    /// while they have none (Faces.cs): their name in it, their tag's pill
    /// tinted with it. From their id, so it is theirs in every group.</summary>
    private string NameKey => SenderId.Length > 0 ? SenderId : SenderName;

    /// <summary>The sender's name, and their tag's words, in their colour.</summary>
    public Brush SenderBrush => Faces.Ink(NameKey);

    /// <summary>Their tag's pill: their colour, faint.</summary>
    public Brush SenderTint => Faces.Tint(NameKey);

    /// <summary>Who the text mentions: (id, name shown after the "@").</summary>
    public List<(string Id, string Name)> Mentioned { get; set; } = [];

    /// <summary>The message itself, for bindings that need all of it.</summary>
    public MessageItem Self => this;
    /// <summary>Who wrote it, as a WhatsApp id; empty for our own.</summary>
    public string SenderId { get; set; } = "";
    public bool FromMe { get; set; }
    public long Ts { get; set; }
    /// <summary>Whether to show who wrote it: only in groups.</summary>
    public bool ShowSender { get; set; }
    /// <summary>text, image or sticker.</summary>
    public string Kind { get; set; } = "text";
    public string Caption { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>A reply: the message it answers, who wrote that one, its
    /// text, kind, icon and thumbnail preview. Empty otherwise.</summary>
    public string QuoteId { get; set; } = "";
    /// <summary>The album WhatsApp says a photo came in; empty for none.</summary>
    public string Album { get; set; } = "";
    public string QuoteSender { get; set; } = "";
    public string QuoteName { get; set; } = "";
    public string QuoteText { get; set; } = "";
    public string QuoteKind { get; set; } = "";
    public string QuoteIconGlyph { get; private set; } = "";

    /// <summary>A view once message answered here was opened since: its mark
    /// changes in the quote too.</summary>
    public bool QuotesOpened { get; private set; }

    public void QuoteOpened()
    {
        if (QuoteKind == "view_once" && !QuotesOpened)
        {
            QuotesOpened = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotesOpened)));
        }
    }
    private ImageSource? _quotePicture;
    private string _quoteSourcePath = "";
    private string _quoteSourceThumb = "";
    private byte[]? _quoteSourceThumbBytes;

    public ImageSource? QuotePicture
    {
        get => _quotePicture;
        private set
        {
            _quotePicture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotePicture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotePictureVisibility)));
        }
    }

    /// <summary>One of the photos of an album this answers, small in its quote.</summary>
    private sealed class QuotePhoto(string id, bool video, string path, string thumb)
    {
        public string Id => id;
        /// <summary>Only its preview is a picture, not its file.</summary>
        public bool Video => video;
        public string Path { get; set; } = path;
        /// <summary>Its small preview, base64 as the engine sends it.</summary>
        public string Thumb { get; set; } = thumb;
        public ImageSource? Picture { get; set; }
    }

    private readonly List<QuotePhoto> _quotePhotos = [];
    private int _quotePhotoCount;

    /// <summary>It answers an album: its quote shows the first photos side by side.</summary>
    public bool QuotesAlbum => _quotePhotos.Count > 1;

    /// <summary>Those photos, null for one still on its way.</summary>
    public IReadOnlyList<ImageSource?> QuotePictures => _quotePhotos.ConvertAll(photo => photo.Picture);

    /// <summary>How many photos the album it answers has; 0 when it answers none.</summary>
    private static int QuotePhotoCount(JsonElement json) =>
        json.TryGetProperty("quote_photo_count", out JsonElement count) && count.ValueKind == JsonValueKind.Number ? count.GetInt32() : 0;

    /// <summary>How many more the album has: "+4" over the last.</summary>
    public int QuotePhotosMore => Math.Max(0, _quotePhotoCount - _quotePhotos.Count);

    /// <summary>Its quote shows a picture of that message.</summary>
    public bool QuoteShows(string id) => QuoteId == id || _quotePhotos.Any(photo => photo.Id == id);

    private bool HasQuotePictureSource =>
        QuotesAlbum
        || _quotePicture is not null
        || _quoteSourceThumb.Length > 0
        || _quoteSourceThumbBytes is not null
        || (_quoteSourcePath.Length > 0 && QuoteKind is "image" or "sticker" && CachedFileExists(_quoteSourcePath));

    public Visibility QuotePictureVisibility => HasQuotePictureSource ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>It answers a round video message.</summary>
    public bool QuotesRound => QuoteKind == "ptv";
    public Stretch QuotePictureStretch => QuoteKind == "sticker" ? Stretch.Uniform : Stretch.UniformToFill;

    /// <summary>The reply quote's left accent bar and sender name colour:
    /// the quoted member's own colour in groups (as WhatsApp's), else the
    /// bubble's link/accent colour.</summary>
    public Brush? QuoteAccentBrush
    {
        get
        {
            if (FromMe && !WhatsAppBubble)
            {
                return OwnBubbleTextBrush;
            }
            if (ShowSender && QuoteSender.Length > 0 && QuoteName != Strings.T("You"))
            {
                return Faces.Ink(QuoteSender);
            }
            return FromMe ? OwnLink : AccentTextBrush;
        }
    }

    // --- the chat's own accent (its chat theme's colour) -----------------------

    /// <summary>The chat open: its messages take its own accent, others
    /// (starred, search) the app's.</summary>
    public static string OpenChat { get; set; } = "";

    /// <summary>Accent text on others' bubbles: links, mentions, a quote's
    /// name, View and Save as.</summary>
    public Brush? AccentTextBrush => Chat.Length > 0 && Chat == OpenChat ? ChatAccent.Text : Theme.Brush("AccentTextFillColorPrimaryBrush");

    public Brush? AccentFillBrush => Chat.Length > 0 && Chat == OpenChat ? ChatAccent.Fill : Theme.Brush("AccentFillColorDefaultBrush");

    /// <summary>For the bubbles' templates: the unread pill.</summary>
    public Brush ChatAccentFill => ChatAccent.Fill;

    public Brush ChatAccentText => ChatAccent.Text;

    // --- the parts a bubble makes (x:Load in MainWindow.xaml) ----------------------
    // A bubble makes only the parts its kind uses: a text message used to
    // make (and bind) the photo frame, the voice player, the document card,
    // the link preview, the view once and deleted lines too, only hidden,
    // which made every row heavy to make and to keep.

    public bool QuoteShown => QuoteId.Length > 0;

    /// <summary>The quote goes to 3 from the bubble's edges, as a picture
    /// does: out of a text bubble's padding, up to its top with nothing
    /// (a name, "Forwarded") over it.</summary>
    public Thickness QuoteMargin => IsCardBubble
        ? new Thickness(0, 0, 0, 1)
        : new Thickness(-9, SenderVisibility == Visibility.Visible || ForwardedVisibility == Visibility.Visible ? 2 : -4, -9, 4);

    public bool MediaVisualShown => IsPicture || IsVideo;
    public bool PictureShown => MediaVisualShown && !IsAlbum;
    public bool AlbumShown => IsAlbum && !IsRevoked;
    public Visibility PictureVisibility => PictureShown ? Visibility.Visible : Visibility.Collapsed;
    public bool FileShown => IsFile;
    public bool VoiceShown => IsVoice;
    public bool LinkShown => HasLinkPreview;
    public bool ViewOnceShown => IsViewOnce;
    public bool RevokedShown => IsRevoked || IsWaiting;

    // --- grouped photo albums (2+ consecutive photos from the same sender) ---------
    private readonly List<MessageItem> _albumItems = [];
    private readonly List<(MessageItem Item, PropertyChangedEventHandler Handler)> _albumWatches = [];

    public IReadOnlyList<MessageItem> AlbumItems => _albumItems;
    public bool IsAlbum => _albumItems.Count >= 2;

    public ImageSource? AlbumTile0 => Picture;
    public ImageSource? AlbumTile1 => _albumItems.Count > 1 ? _albumItems[1].Picture : null;
    public ImageSource? AlbumTile2 => _albumItems.Count > 2 ? _albumItems[2].Picture : null;
    public ImageSource? AlbumTile3 => _albumItems.Count > 3 ? _albumItems[3].Picture : null;
    public Visibility AlbumTile0UnavailableVisibility => TileUnavailable(0) is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AlbumTile1UnavailableVisibility => TileUnavailable(1) is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AlbumTile2UnavailableVisibility => TileUnavailable(2) is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AlbumTile3UnavailableVisibility => TileUnavailable(3) is null ? Visibility.Collapsed : Visibility.Visible;
    public string AlbumTile0UnavailableGlyph => TileUnavailable(0)?.UnavailableGlyph ?? "";
    public string AlbumTile1UnavailableGlyph => TileUnavailable(1)?.UnavailableGlyph ?? "";
    public string AlbumTile2UnavailableGlyph => TileUnavailable(2)?.UnavailableGlyph ?? "";
    public string AlbumTile3UnavailableGlyph => TileUnavailable(3)?.UnavailableGlyph ?? "";
    public bool AlbumTile0Downloading => TileDownloading(0) is not null;
    public bool AlbumTile1Downloading => TileDownloading(1) is not null;
    public bool AlbumTile2Downloading => TileDownloading(2) is not null;
    public bool AlbumTile3Downloading => TileDownloading(3) is not null;
    public Visibility AlbumTile0DownloadingVisibility => TileDownloading(0) is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AlbumTile1DownloadingVisibility => TileDownloading(1) is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AlbumTile2DownloadingVisibility => TileDownloading(2) is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AlbumTile3DownloadingVisibility => TileDownloading(3) is null ? Visibility.Collapsed : Visibility.Visible;
    public bool AlbumTile0DownloadIndeterminate => TileDownloading(0)?.DownloadIndeterminate ?? true;
    public bool AlbumTile1DownloadIndeterminate => TileDownloading(1)?.DownloadIndeterminate ?? true;
    public bool AlbumTile2DownloadIndeterminate => TileDownloading(2)?.DownloadIndeterminate ?? true;
    public bool AlbumTile3DownloadIndeterminate => TileDownloading(3)?.DownloadIndeterminate ?? true;
    public double AlbumTile0DownloadValue => TileDownloading(0)?.DownloadValue ?? 0;
    public double AlbumTile1DownloadValue => TileDownloading(1)?.DownloadValue ?? 0;
    public double AlbumTile2DownloadValue => TileDownloading(2)?.DownloadValue ?? 0;
    public double AlbumTile3DownloadValue => TileDownloading(3)?.DownloadValue ?? 0;

    /// <summary>An album's photo that couldn't be downloaded, by its tile.</summary>
    private MessageItem? TileUnavailable(int slot)
    {
        MessageItem? tile = slot == 0 ? this : _albumItems.Count > slot ? _albumItems[slot] : null;
        return tile is { Unavailable.Length: > 0 } ? tile : null;
    }

    /// <summary>An album's photo currently downloading, by its tile.</summary>
    private MessageItem? TileDownloading(int slot)
    {
        if (slot == 3 && _albumItems.Count > 4)
        {
            return null;
        }
        MessageItem? tile = slot == 0 ? this : _albumItems.Count > slot ? _albumItems[slot] : null;
        return tile is { IsDownloading: true, IsUploading: false, Unavailable.Length: 0 } ? tile : null;
    }

    private string _unavailable = "";

    /// <summary>Why the file couldn't be downloaded, as the engine says it
    /// (gone, phone, offline, too_large, missing); empty while it can be, or
    /// once it came.</summary>
    public string Unavailable
    {
        get => _unavailable;
        set
        {
            if (_unavailable == value)
            {
                return;
            }
            _unavailable = value;
            if (value.Length > 0)
            {
                _downloading = false;
                _downloadPercent = -1;
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Unavailable)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnavailableVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnavailableGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnavailableText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteTime)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteTimeVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayGlyphVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0UnavailableVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0UnavailableGlyph)));
            NotifyDownload();
        }
    }

    /// <summary>Not to be had here (only its sender can send it again, or
    /// only the phone can show it), not just not downloaded this time.</summary>
    public bool UnavailableForGood => GoneForGood(_unavailable);

    public static bool GoneForGood(string why) => why is "gone" or "missing" or "sealed" or "too_large";

    /// <summary>On a photo or video that couldn't be downloaded, as
    /// WhatsApp's: why, small, on its middle; opening it tries again.</summary>
    public Visibility UnavailableVisibility => _unavailable.Length > 0 && !IsAlbum ? Visibility.Visible : Visibility.Collapsed;

    public string UnavailableGlyph => UnavailableForGood ? "\uE7BA" : "\uE72C";

    public string UnavailableText => WhyUnavailable(_unavailable);

    /// <summary>That in a word or two, on the photo or its tile.</summary>
    public static string WhyUnavailable(string why) => why switch
    {
        "" => "",
        "too_large" => Strings.T("Too large"),
        "gone" or "missing" => Strings.T("Not available"),
        _ => Strings.T("Couldn't download"),
    };

    // --- where an album's photos stand (AlbumLayout) --------------------------

    private AlbumBox[]? _albumBoxes;

    private AlbumBox[] AlbumBoxes => _albumBoxes ??= !IsAlbum ? Array.Empty<AlbumBox>()
        : AlbumLayout.Of(_albumItems.Take(4).Select(photo => photo.Width > 0 && photo.Height > 0 ? (double)photo.Width / photo.Height : 1).ToArray());

    private AlbumBox AlbumTile(int tile) => tile < AlbumBoxes.Length ? AlbumBoxes[tile] : default;

    private Thickness AlbumTileMargin(int tile) => new(AlbumTile(tile).X, AlbumTile(tile).Y, 0, 0);

    public double AlbumHeight => AlbumBoxes.Length > 0 ? AlbumBoxes.Max(box => box.Bottom) : 0;
    public double AlbumTileWidth0 => AlbumTile(0).Width;
    public double AlbumTileWidth1 => AlbumTile(1).Width;
    public double AlbumTileWidth2 => AlbumTile(2).Width;
    public double AlbumTileWidth3 => AlbumTile(3).Width;
    public double AlbumTileHeight0 => AlbumTile(0).Height;
    public double AlbumTileHeight1 => AlbumTile(1).Height;
    public double AlbumTileHeight2 => AlbumTile(2).Height;
    public double AlbumTileHeight3 => AlbumTile(3).Height;
    public Thickness AlbumTileMargin0 => AlbumTileMargin(0);
    public Thickness AlbumTileMargin1 => AlbumTileMargin(1);
    public Thickness AlbumTileMargin2 => AlbumTileMargin(2);
    public Thickness AlbumTileMargin3 => AlbumTileMargin(3);

    /// <summary>A photo came or went, or one's size was learnt.</summary>
    private void PlaceAlbum()
    {
        _albumBoxes = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumHeight)));
        for (int tile = 0; tile < 4; tile++)
        {
            foreach (string name in new[] { "AlbumTileWidth", "AlbumTileHeight", "AlbumTileMargin" })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"{name}{tile}"));
            }
        }
    }

    public Visibility AlbumTile2Visibility => _albumItems.Count >= 3 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AlbumTile3Visibility => _albumItems.Count >= 4 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AlbumExtraVisibility => _albumItems.Count > 4 ? Visibility.Visible : Visibility.Collapsed;
    public string AlbumExtraText => _albumItems.Count > 4 ? $"+{_albumItems.Count - 4}" : "";

    // --- picking an album's photos one by one, while selecting ----------------

    private bool _albumPicked;
    private bool _rowPicked;

    /// <summary>Messages are being selected: an album has a checkbox on
    /// each tile, one that comes meanwhile too.</summary>
    public static bool Selecting { get; set; }

    /// <summary>This photo is ticked, of the album it is in (selecting messages).</summary>
    public bool AlbumPicked
    {
        get => _albumPicked;
        set => _albumPicked = value;
    }

    /// <summary>The list has this message's row selected.</summary>
    public bool RowPicked
    {
        get => _rowPicked;
        set
        {
            if (_rowPicked == value)
            {
                return;
            }
            _rowPicked = value;
            NotifyRowPick();
        }
    }

    /// <summary>How much of the message is selected, which its bubble and
    /// the row's checkbox show (PickRing.cs): an album's photos say, as its
    /// row is selected while any of them is.</summary>
    public Picked RowPick => IsAlbum ? PickedOf(_albumItems) : _rowPicked ? Picked.All : Picked.None;

    /// <summary>The photos a tile stands for: its own, or for the last tile
    /// with "+N" over it, the rest of the album from it on.</summary>
    public IEnumerable<MessageItem> TilePhotos(int tile) =>
        tile == 3 && _albumItems.Count > 4 ? _albumItems.Skip(3) : _albumItems.Skip(tile).Take(1);

    private static Picked PickedOf(IReadOnlyCollection<MessageItem> photos)
    {
        int picked = photos.Count(photo => photo._albumPicked);
        return picked == 0 ? Picked.None : picked == photos.Count ? Picked.All : Picked.Some;
    }

    // What each tile shows of its picking (PhotoPick.cs): a Picked, as the
    // number its XAML property holds.
    private int TilePick(int tile) => (int)(Selecting && IsAlbum ? PickedOf(TilePhotos(tile).ToList()) : Picked.Off);

    public int AlbumPick0 => TilePick(0);
    public int AlbumPick1 => TilePick(1);
    public int AlbumPick2 => TilePick(2);
    public int AlbumPick3 => TilePick(3);

    /// <summary>The album's checkboxes drawn again (a photo was picked, or selecting began or ended).</summary>
    public void NotifyPicks()
    {
        foreach (string name in new[] { nameof(AlbumPick0), nameof(AlbumPick1), nameof(AlbumPick2), nameof(AlbumPick3) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        NotifyRowPick();
    }

    private bool _infoShown;

    /// <summary>Its info is open beside it: the ring says which it is of
    /// (<see cref="PickRing"/>).</summary>
    public bool InfoShown
    {
        get => _infoShown;
        set
        {
            if (_infoShown != value)
            {
                _infoShown = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowPick)));
            }
        }
    }

    private void NotifyRowPick()
    {
        foreach (string name in new[] { nameof(RowPick), nameof(BubbleBrush), nameof(InBubbleBrush), nameof(BubbleBackBrush) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    public void ClearAlbum()
    {
        if (_albumItems.Count == 0)
        {
            return;
        }
        DetachAlbumWatches();
        _albumItems.Clear();
        NotifyAlbumChanged();
    }

    public void SetAlbum(IReadOnlyList<MessageItem> items)
    {
        List<MessageItem> copy = items.Count >= 2 ? items.ToList() : [];
        DetachAlbumWatches();
        _albumItems.Clear();
        if (copy.Count >= 2)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (MessageItem item in copy)
            {
                if (!seen.Add(item.Id))
                {
                    continue;
                }
                if (!ReferenceEquals(item, this) && item.IsAlbum)
                {
                    item.ClearAlbum();
                }
                _albumItems.Add(item);
            }
            if (_albumItems.Count < 2)
            {
                _albumItems.Clear();
            }
            else
            {
                for (int i = 1; i < Math.Min(_albumItems.Count, 4); i++)
                {
                    if (!ReferenceEquals(_albumItems[i], this))
                    {
                        AttachAlbumWatch(_albumItems[i], i);
                    }
                }
            }
        }
        NotifyAlbumChanged();
    }

    public void AppendToAlbum(MessageItem extra)
    {
        if (ReferenceEquals(extra, this))
        {
            return;
        }
        if (_albumItems.Count == 0)
        {
            _albumItems.Add(this);
            // Selected as a message: now as the album's photo it becomes.
            _albumPicked = _rowPicked;
        }
        if (_albumItems.Any(existing => existing.Id == extra.Id))
        {
            return;
        }
        if (extra.IsAlbum)
        {
            extra.ClearAlbum();
        }
        int idx = _albumItems.Count;
        _albumItems.Add(extra);
        if (idx < 4)
        {
            AttachAlbumWatch(extra, idx);
        }
        NotifyAlbumChanged();
    }

    private void AttachAlbumWatch(MessageItem child, int slot)
    {
        string prop = slot switch
        {
            1 => nameof(AlbumTile1),
            2 => nameof(AlbumTile2),
            _ => nameof(AlbumTile3),
        };
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(Picture))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
            }
            else if (args.PropertyName == nameof(PictureHeight))
            {
                PlaceAlbum();
            }
            else if (args.PropertyName == nameof(Unavailable))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "UnavailableVisibility"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "UnavailableGlyph"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "Downloading"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "DownloadingVisibility"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "DownloadIndeterminate"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "DownloadValue"));
            }
            else if (args.PropertyName is nameof(IsDownloading) or nameof(DownloadPercent) or nameof(IsUploading))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "Downloading"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "DownloadingVisibility"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "DownloadIndeterminate"));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop + "DownloadValue"));
            }
        };
        child.PropertyChanged += handler;
        _albumWatches.Add((child, handler));
    }

    private void DetachAlbumWatches()
    {
        foreach ((MessageItem item, PropertyChangedEventHandler handler) in _albumWatches)
        {
            item.PropertyChanged -= handler;
        }
        _albumWatches.Clear();
    }

    private void NotifyAlbumChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAlbum)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PictureShown)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumShown)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PictureVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BubbleContentMaxWidth)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PictureCorner)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile1)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile2)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile3)));
        for (int slot = 0; slot < 4; slot++)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"AlbumTile{slot}UnavailableVisibility"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"AlbumTile{slot}UnavailableGlyph"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"AlbumTile{slot}Downloading"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"AlbumTile{slot}DownloadingVisibility"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"AlbumTile{slot}DownloadIndeterminate"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"AlbumTile{slot}DownloadValue"));
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnavailableVisibility)));
        PlaceAlbum();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile2Visibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile3Visibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumExtraVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumExtraText)));
        NotifyPicks();
    }

    /// <summary>What the reply bar and a quote show of this message.</summary>
    /// <summary>A message the engine writes the words of: a location, a
    /// contact, a poll, an event, a group's invite, a call, or another.</summary>
    public bool IsCard => Kind is "location" or "contact" or "poll" or "event" or "invite" or "call" or "card" or "product" or "order" or "phone";

    public string Summary => Kind switch
    {
        "image" => Caption.Length > 0 ? "\U0001F4F7 " + Caption : Strings.T("\U0001F4F7 Photo"),
        "video" => Caption.Length > 0 ? "\U0001F3A5 " + Caption : Strings.T("\U0001F3A5 Video"),
        "ptv" => Strings.T("\U0001F3A5 Video message"),
        "sticker" => Strings.T("Sticker"),
        "view_once" => Strings.T("View once message"),
        "revoked" => RevokedText,
        "audio" => "\U0001F3A4 " + Strings.Line(Kind, FileName),
        "document" => "\U0001F4C4 " + FileName,
        _ => Text,
    };

    /// <summary>The reply bar's line: this message's icon (the chat list's,
    /// KindGlyphs) and its words, without the emoji its label starts with.</summary>
    public (string Glyph, string Text) SummaryLine => Kind switch
    {
        "image" => (KindGlyphs.Photo, Caption.Length > 0 ? Caption : Strings.T("Photo")),
        "video" => (KindGlyphs.Video, Caption.Length > 0 ? Caption : Strings.T("Video")),
        "ptv" => (KindGlyphs.Video, Strings.T("Video message")),
        "sticker" => (KindGlyphs.Sticker, Strings.T("Sticker")),
        "view_once" => (KindGlyphs.ViewOnce, Strings.T("View once message")),
        "revoked" => (KindGlyphs.Deleted, RevokedText),
        "audio" => (KindGlyphs.Voice, Strings.Line(Kind, FileName) + (Duration > 0 ? " · " + DurationText : "")),
        "document" => (KindGlyphs.Document, FileName),
        _ when KindGlyphs.ForLabel(Kind, Text, FromMe) is { Length: > 0 } glyph => (glyph, KindGlyphs.StripLead(Strings.Line(Kind, Text))),
        _ => ("", Text),
    };

    /// <summary>A video's or audio's length, in seconds.</summary>
    public int Duration { get; set; }
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }

    private string _fileState = "";

    /// <summary>Downloading, or why it failed; empty otherwise.</summary>
    public string FileState
    {
        get => _fileState;
        set
        {
            _fileState = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileDetail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocDetail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocBusy)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocBusyIndeterminate)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocIdleVisibility)));
        }
    }

    /// <summary>The file is on its way: the card's button turns while it comes.</summary>
    public bool DocBusy => IsDownloading || (_fileState.Length > 0 && _fileState == Strings.T("Downloading…"));

    /// <summary>Spins until byte progress arrives; stays indeterminate while idle so WinUI hides the arc.</summary>
    public bool DocBusyIndeterminate => !IsDownloading || _downloadPercent < 0;

    /// <summary>The card's Save as icon, but for while the file comes.</summary>
    public Visibility DocIdleVisibility => DocBusy ? Visibility.Collapsed : Visibility.Visible;

    public bool IsVideo => Kind is "video" or "ptv";

    /// <summary>A GIF: WhatsApp's looping silent video, played in its bubble
    /// (GifPlayer) rather than with a play button and its length.</summary>
    public bool IsGif { get; set; }

    /// <summary>A business's buttons under the message (BusinessButtons),
    /// as the engine keeps them (JSON); empty for none.</summary>
    public string ButtonsJson { get; set; } = "";

    private BusinessParts? _business;

    /// <summary>What a business sent beside the words, read when it is first
    /// asked for.</summary>
    internal BusinessParts Business => _business ??= BusinessParts.Read(ButtonsJson);

    public bool HasButtons => ButtonsJson.Length > 0 && (Business.Buttons.Count > 0 || Business.Product is not null);

    /// <summary>Cards to swipe through under it (CardDeck).</summary>
    public bool HasDeck => ButtonsJson.Length > 0 && Business.Deck.Count > 0;

    /// <summary>A product's small picture (base64), and whether there is a
    /// photo of it to be fetched.</summary>
    internal string ShopThumb { get; private set; } = "";

    internal bool HasShopFile => Kind == "product" && Width > 0;

    /// <summary>An order's lines once they were asked for, whether they are
    /// shown, and why they didn't come.</summary>
    internal List<OrderLine>? OrderLines { get; private set; }

    internal Money? OrderTotal { get; private set; }

    internal bool OrderOpen { get; set; }

    internal string OrderFailed { get; set; } = "";

    /// <summary>The "order" event, or (null) that it couldn't be read.</summary>
    internal void OrderCame(List<OrderLine>? lines, Money? total, string failed = "")
    {
        (OrderLines, OrderTotal, OrderFailed) = (lines ?? OrderLines, total ?? OrderTotal, failed);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OrderLines)));
    }

    internal void OrderPictureCame(int line, string picture)
    {
        if (OrderLines is { } lines && line >= 0 && line < lines.Count)
        {
            lines[line].Picture = picture;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OrderLines)));
        }
    }
    /// <summary>A video note: round, recorded in the chat.</summary>
    public bool IsRound => Kind == "ptv";
    public bool IsFile => Kind == "document";
    /// <summary>A voice message or audio file: played in the bubble.</summary>
    public bool IsVoice => Kind == "audio";

    /// <summary>Something said, which can be written out: a voice message or
    /// a round video.</summary>
    public bool IsSpoken => IsVoice || IsRound;
    /// <summary>Opens in the media viewer: photos and videos.</summary>
    public bool IsViewable => Kind is "image" or "video" or "ptv";

    /// <summary>A round video's picture is a circle.</summary>
    public CornerRadius PictureCorner => new(IsRound ? RoundSide / 2 : 6);

    // --- a photo or video in its bubble, as WhatsApp's ----------------------

    /// <summary>A photo or video bubble: the picture fills it but for a thin
    /// edge, the same all round, and with no caption the time sits on the
    /// picture's corner rather than on a line of its own under it.</summary>
    public bool IsMediaBubble => (IsPicture || IsVideo) && !IsSticker && !IsRound;

    /// <summary>A bubble whose top is a card as wide as it, close to its
    /// edge: a photo or video, a file, or a link's preview.</summary>
    public bool IsCardBubble => IsMediaBubble || HasLinkPreview || IsFile || Kind is "location" or "product";

    public Thickness BubblePadding => IsCardBubble ? new Thickness(3) : new Thickness(12, 7, 12, 6);

    /// <summary>What sits in a media bubble beside the picture (the sender,
    /// the caption, the time, the reactions) keeps a text bubble's margin
    /// from the edge; in a text bubble the padding gives it already.</summary>
    public Thickness SenderMargin => IsCardBubble ? new Thickness(6, 3, 6, 1) : default;
    public Thickness CaptionMargin => HasLinkPreview ? new Thickness(6, 5, 6, 0) : IsCardBubble ? new Thickness(6, 3, 6, 0) : default;

    /// <summary>The foot's: raised onto the words' last line where the time
    /// stands at the end of it (its height, and the gap between the parts).</summary>
    public Thickness FooterMargin
    {
        get
        {
            double over = TimeInline ? -18 : HasChips ? 3 : 0;
            return HasLinkPreview ? new Thickness(6, 4, 6, 4)
                : IsCardBubble ? new Thickness(6, over, 6, HasChips ? 4 : 3)
                : new Thickness(0, over, 0, 0);
        }
    }

    /// <summary>How wide a link's preview is, and so its bubble.</summary>
    private const double LinkCardWidth = 330;
    /// <summary>How wide a document card can grow (matches FilePart's MaxWidth in XAML).</summary>
    private const double FileCardWidth = 360;

    /// <summary>A media bubble is no wider than its picture, a link's no
    /// wider than its preview, and a document's or a call's no wider than its card:
    /// a long name is cut and the text wraps to it, as WhatsApp's.</summary>
    public double BubbleContentMaxWidth => IsAlbum ? AlbumLayout.Width : IsMediaBubble ? PictureWidth : IsFile || (Kind == "call" && CardShown) ? FileCardWidth : HasLinkPreview ? LinkCardWidth : Kind == "location" ? 280 : Kind == "product" ? Cards.ProductWide : Kind is "order" or "phone" ? Cards.ShopWide : double.PositiveInfinity;

    /// <summary>No caption: the time (and our ticks) in white on the
    /// picture's bottom corner.</summary>
    public bool TimeOnPicture => IsMediaBubble && !HasBodyText;

    public Visibility TimeOnPictureVisibility => TimeOnPicture ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The shade along the picture's foot, under the time or a
    /// video's length, so they read on a light picture.</summary>
    public Visibility PictureShadeVisibility => TimeOnPicture || (IsMediaBubble && IsVideo && !IsGif) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Our ticks on a picture: white, then WhatsApp's light blue once read.</summary>
    public Brush PictureTickBrush => NotSent ? FailedOnDeep : Status >= 3 ? DarkRead : White;

    private static LinearGradientBrush? _footShade;

    /// <summary>Along a picture's foot: clear to dark, enough for white on a light picture.</summary>
    public static Brush FootShade => _footShade ??= new LinearGradientBrush
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(0, 1),
        GradientStops =
        {
            new GradientStop { Color = ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 0 },
            new GradientStop { Color = ColorHelper.FromArgb(0x8C, 0, 0, 0), Offset = 1 },
        },
    };

    public Brush FootShadeBrush => FootShade;

    private static SolidColorBrush? _white;
    private static Brush White => _white ??= new SolidColorBrush(Microsoft.UI.Colors.White);

    private bool _noteOpen;

    /// <summary>A round video playing (or paused) in its place, bigger
    /// (<see cref="NoteCircle"/>).</summary>
    public bool NoteOpen
    {
        get => _noteOpen;
        set
        {
            if (_noteOpen == value)
            {
                return;
            }
            _noteOpen = value;
            foreach (string name in new[] { nameof(NoteOpen), nameof(NoteTime), nameof(NoteTimeVisibility), nameof(NoteSpeedVisibility) })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    private bool _noteWaiting;

    /// <summary>Asked to play, its file still on its way.</summary>
    public bool NoteWaiting
    {
        get => _noteWaiting;
        set
        {
            if (_noteWaiting != value)
            {
                _noteWaiting = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteWaiting)));
            }
        }
    }

    /// <summary>Under a round video: its length; open, where it is of it; or
    /// why it can't be had.</summary>
    public string NoteTime => !_noteOpen ? (_unavailable.Length > 0 ? UnavailableText : DurationText)
        : Duration > 0 ? $"{VoiceTime} / {DurationText}" : VoiceTime;

    public Visibility NoteTimeVisibility => NoteTime.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility NoteSpeedVisibility => _noteOpen ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The play button over a video; hidden while our own uploads
    /// or while downloading (its progress ring is there).</summary>
    public Visibility PlayGlyphVisibility => IsVideo && !IsGif && !IsUploading && !IsDownloading && _unavailable.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private int _uploadPercent = -1;

    /// <summary>How much of our photo, video or file has uploaded (0–99) while
    /// it's being sent; -1 before the first report (encrypting).</summary>
    public int UploadPercent
    {
        get => _uploadPercent;
        set
        {
            if (_uploadPercent == value)
            {
                return;
            }
            _uploadPercent = value;
            NotifyUpload();
        }
    }

    /// <summary>Our photo, video or file on its way: shown with its upload's progress.</summary>
    public bool IsUploading => _pending && !_failed && FromMe && Kind is "image" or "video" or "document";

    /// <summary>The ring over a photo or video while it uploads.</summary>
    public Visibility UploadVisibility => IsUploading && !IsFile ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The ring in a file card's icon place while it uploads.</summary>
    public Visibility DocUploadVisibility => IsUploading && IsFile ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The file's icon, except while that ring takes its place.</summary>
    public Visibility DocIconVisibility => IsUploading && IsFile ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>View and Save as under a file: not until it's sent.</summary>
    public Visibility DocButtonsVisibility => IsUploading ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Spinning until the first progress report (the file is encrypted first).</summary>
    public bool UploadIndeterminate => _uploadPercent < 0;

    public double UploadValue => Math.Max(0, _uploadPercent);

    private void NotifyUpload()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUploading)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UploadVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocUploadVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocIconVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocButtonsVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UploadIndeterminate)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UploadValue)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayGlyphVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocDetail)));
    }

    private bool _downloading;
    private int _downloadPercent = -1;

    /// <summary>The media file is currently being downloaded from WhatsApp.</summary>
    public bool IsDownloading
    {
        get => _downloading;
        set
        {
            if (_downloading == value)
            {
                return;
            }
            _downloading = value;
            if (!value)
            {
                _downloadPercent = -1;
            }
            NotifyDownload();
        }
    }

    /// <summary>How much of the media file has downloaded (0–99); -1 while connecting.</summary>
    public int DownloadPercent
    {
        get => _downloadPercent;
        set
        {
            int clamped = Math.Clamp(value, -1, 99);
            if (_downloadPercent == clamped && (_downloading || clamped < 0))
            {
                return;
            }
            _downloadPercent = clamped;
            if (clamped >= 0 && MediaPath.Length == 0 && !IsUploading)
            {
                _downloading = true;
            }
            NotifyDownload();
        }
    }

    /// <summary>The ring over a photo, video or GIF while it downloads.</summary>
    public Visibility DownloadVisibility => (IsPicture || IsVideo) && !IsSticker && !IsAlbum && !IsRound && IsDownloading && !IsUploading && _unavailable.Length == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    /// <summary>Spinning until the first byte-progress report arrives.</summary>
    public bool DownloadIndeterminate => _downloadPercent < 0;

    public double DownloadValue => Math.Max(0, _downloadPercent);

    /// <summary>Subtle surface and ring holding a sticker's place while its file downloads.</summary>
    public Visibility StickerDownloadingVisibility => IsSticker && IsDownloading && !_hasFullPicture && _unavailable.Length == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    private void NotifyDownload()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDownloading)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadPercent)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadIndeterminate)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadValue)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StickerDownloadingVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayGlyphVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocBusy)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocBusyIndeterminate)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocIdleVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocDetail)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileDetail)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0Downloading)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0DownloadingVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0DownloadIndeterminate)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0DownloadValue)));
    }

    private bool _voicePlaying;
    private double _voiceProgress;
    private string _voiceTime = "";

    public bool VoicePlaying
    {
        get => _voicePlaying;
        set
        {
            _voicePlaying = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoicePlaying)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayIconVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PauseIconVisibility)));
        }
    }

    /// <summary>Play, or pause while playing.</summary>
    public string VoiceGlyph => _voicePlaying ? "\uE769" : "\uE768";

    /// <summary>WhatsApp's filled play triangle, or its pause bars while playing.</summary>
    public Visibility PlayIconVisibility => _voicePlaying ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PauseIconVisibility => _voicePlaying ? Visibility.Visible : Visibility.Collapsed;

    private bool _voiceActive;
    private string _voiceSpeed = "1\u00D7";

    /// <summary>The voice message being listened to: its speed shows where
    /// the picture was, as WhatsApp's.</summary>
    public bool VoiceActive
    {
        get => _voiceActive;
        set
        {
            _voiceActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SpeedVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoicePictureVisibility)));
        }
    }

    /// <summary>"1×", "1.5×", "2×".</summary>
    public string VoiceSpeedText
    {
        get => _voiceSpeed;
        set
        {
            _voiceSpeed = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceSpeedText)));
        }
    }

    public Visibility SpeedVisibility => _voiceActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VoicePictureVisibility => _voiceActive ? Visibility.Collapsed : Visibility.Visible;

    private static readonly SolidColorBrush VoiceOutDarkFill = new(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush VoiceOutDarkBorder = new(ColorHelper.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush VoiceOutLightFill = new(ColorHelper.FromArgb(0x12, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush VoiceOutLightBorder = new(ColorHelper.FromArgb(0x1E, 0x00, 0x00, 0x00));

    private static bool OwnBubbleIsLight =>
        (WhatsAppBubble && !Dark) || (CustomBubble is Windows.UI.Color c && LightBubble(c));

    /// <summary>The play button and microphone: the bubble's own text colour
    /// on ours, the grey of text on others'.</summary>
    public Brush? VoiceIconBrush => FromMe
        ? OwnBubbleSubtleBrush
        : FileName == "Voice message"
            ? (_heard ? ReadBrush : (AccentFillBrush ?? Theme.Brush("TextFillColorSecondaryBrush")))
            : Theme.Brush("TextFillColorSecondaryBrush");

    /// <summary>WinUI 3 translucent circular/pill fill for voice play and speed buttons.</summary>
    public Brush? VoiceControlFillBrush => FromMe
        ? (OwnBubbleIsLight ? VoiceOutLightFill : VoiceOutDarkFill)
        : Theme.Brush("ControlFillColorDefaultBrush");

    /// <summary>Subtle WinUI 3 hairline border for voice play and speed buttons.</summary>
    public Brush? VoiceControlBorderBrush => FromMe
        ? (OwnBubbleIsLight ? VoiceOutLightBorder : VoiceOutDarkBorder)
        : Theme.Brush("ControlStrokeColorDefaultBrush");

    /// <summary>High-contrast foreground for voice play/pause and speed text.</summary>
    public Brush? VoiceControlTextBrush => FromMe ? OwnBubbleTextBrush : Theme.Brush("TextFillColorPrimaryBrush");

    /// <summary>The bubble's colour, behind the microphone on the picture.</summary>
    public Brush? BubbleBackBrush => FromMe ? BubbleBrush : InBubbleBrush;

    /// <summary>Localized template labels bound directly so x:Load subtrees always translate.</summary>
    public string SaveAsLabel => Strings.T("Save as…");
    public string ForwardedLabel => Strings.T("Forwarded");

    private static readonly PropertyChangedEventArgs VoiceProgressChanged = new(nameof(VoiceProgress));

    /// <summary>How far it has played, 0 to 100.</summary>
    public double VoiceProgress
    {
        get => _voiceProgress;
        set
        {
            if (Math.Abs(_voiceProgress - value) < 0.0001)
            {
                return;
            }
            _voiceProgress = value;
            PropertyChanged?.Invoke(this, VoiceProgressChanged);
        }
    }

    /// <summary>Its length; while playing, where it is.</summary>
    public string VoiceTime
    {
        get => _voiceTime.Length > 0 ? _voiceTime : Duration > 0 ? Format.Duration(Duration) : "0:00";
        set
        {
            _voiceTime = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTime)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteTime)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteTimeVisibility)));
        }
    }

    /// <summary>A voice message's loudness over time: up to 64 values, 0 to 100.</summary>
    public byte[] Waveform { get; set; } = [];

    private string _voiceTranscript = "";
    private bool _voiceTranscribing;
    private string _voiceTranscriptStatus = "";

    /// <summary>True while a newly completed transcript should play its word-by-word reveal.</summary>
    internal bool AnimateVoiceTranscript { get; set; }

    /// <summary>True when the transcript card just appeared and should play its Fluent 2 slide-up entrance.</summary>
    internal bool AnimateVoiceTranscriptEntry { get; set; }

    /// <summary>What is said in it (or why that couldn't be told), under a
    /// voice message or a round video.</summary>
    public string VoiceTranscript
    {
        get => _voiceTranscript;
        set
        {
            if (_voiceTranscript == value)
            {
                return;
            }
            _voiceTranscript = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscript)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscriptVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranscribeButtonVisibility)));
        }
    }

    /// <summary>True while downloading, decoding, or transcribing this voice note.</summary>
    public bool VoiceTranscribing => _voiceTranscribing;

    /// <summary>Live status label shown beside the equalizer while transcribing.</summary>
    public string VoiceTranscriptStatus => _voiceTranscriptStatus;

    /// <summary>Starts the live transcribing state with a status label.</summary>
    public void BeginVoiceTranscript(string status)
    {
        bool wasVisible = _voiceTranscribing || _voiceTranscript.Length > 0;
        if (!wasVisible)
        {
            AnimateVoiceTranscriptEntry = true;
        }
        _voiceTranscribing = true;
        _voiceTranscriptStatus = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscribing)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscriptStatus)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscriptVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranscribeButtonVisibility)));
    }

    /// <summary>Updates the status text while transcribing is in progress.</summary>
    public void UpdateVoiceTranscriptStatus(string status)
    {
        if (!_voiceTranscribing)
        {
            BeginVoiceTranscript(status);
            return;
        }
        if (_voiceTranscriptStatus == status)
        {
            return;
        }
        _voiceTranscriptStatus = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscriptStatus)));
    }

    /// <summary>Finishes transcribing and displays the final text (optionally revealing word-by-word).</summary>
    public void CompleteVoiceTranscript(string text, bool animateWords)
    {
        bool wasVisible = _voiceTranscribing || _voiceTranscript.Length > 0;
        if (!wasVisible && text.Length > 0)
        {
            AnimateVoiceTranscriptEntry = true;
        }
        _voiceTranscribing = false;
        _voiceTranscriptStatus = "";
        AnimateVoiceTranscript = animateWords && text.Length > 0;
        _voiceTranscript = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscribing)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscriptStatus)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscript)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceTranscriptVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranscribeButtonVisibility)));
    }

    public Visibility VoiceTranscriptVisibility =>
        _voiceTranscribing || _voiceTranscript.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TranscribeButtonVisibility =>
        IsSpoken && !IsViewOnce && !_voiceTranscribing && _voiceTranscript.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private ImageSource? _voiceAvatar;
    private string _voiceName = "";
    private string _voiceId = "";

    /// <summary>Who recorded it, beside the player, as WhatsApp shows them.</summary>
    public ImageSource? VoiceAvatar
    {
        get => _voiceAvatar ?? SenderAvatar;
        set
        {
            _voiceAvatar = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceAvatar)));
        }
    }

    /// <summary>Whose voice it is, for their picture's colour.</summary>
    public string VoiceId
    {
        get => _voiceId;
        set
        {
            if (_voiceId != value)
            {
                _voiceId = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceId)));
            }
        }
    }

    public string VoiceName
    {
        get => _voiceName;
        set
        {
            string display = AvatarDisplayName(value);
            if (_voiceName == display)
            {
                return;
            }
            _voiceName = display;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceName)));
        }
    }

    /// <summary>A microphone for a voice message, a note for an audio file.</summary>
    public string VoiceKindGlyph => FileName == "Voice message" ? "\uE720" : "\uE8D6";

    public Visibility PlayVisibility => IsVideo && !IsGif ? Visibility.Visible : Visibility.Collapsed;

    // --- a link's preview, as WhatsApp shows one ------------------------------

    // The engine keeps a link's preview where a text message has room: its
    // title in FileName, its description in Caption, its picture as the
    // preview (and its size in Width and Height), Duration 1 for a video.

    public bool HasLinkPreview => Kind == "text" && (FileName.Length > 0 || _hasPreview);

    /// <summary>The title as it came; the card's own words are LinkWords.</summary>
    public string LinkTitle => FileName;

    private LinkSite? _linkSite;

    /// <summary>The site the link is on, by its name and with its mark; null
    /// for an address that doesn't open.</summary>
    internal LinkSite? LinkSite => _linkSite ??= LinkUri is Uri uri ? WinZap.LinkSite.Of(uri, IsVideoLink) : null;

    /// <summary>Who posted it (or the page's title) and what it says.</summary>
    public (string Title, string Text) LinkWords => LinkSite?.Words(FileName, Caption) ?? (FileName.Trim(), Caption.Trim());

    /// <summary>The message is a link and nothing else: its card says it, and
    /// the address shows in the card's tooltip instead of under it.</summary>
    public bool IsLinkAlone
    {
        get
        {
            if (!HasLinkPreview || LinkSite is null)
            {
                return false;
            }
            string text = Text.Trim();
            return UrlPattern().Match(text) is { Success: true, Index: 0 } match && match.Length == text.Length;
        }
    }

    private bool _linkPointed;

    /// <summary>The pointer is over the card or the site under it (LinkCards).</summary>
    public bool LinkPointed
    {
        get => _linkPointed;
        set
        {
            if (_linkPointed != value)
            {
                _linkPointed = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LinkPointed)));
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(https?://|www\.)[^\s<>""]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex UrlPattern();

    /// <summary>The first address in the text, as one that opens.</summary>
    public Uri? LinkUri
    {
        get
        {
            System.Text.RegularExpressions.Match match = UrlPattern().Match(Text);
            if (!match.Success)
            {
                return null;
            }
            string address = match.Value.TrimEnd('.', ',', ')', '!', '?', ';', ':');
            if (address.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                address = "https://" + address;
            }
            return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri : null;
        }
    }

    /// <summary>"x.com": the site, as under WhatsApp's previews.</summary>
    public string LinkDomain => LinkUri?.Host is string host && host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
        ? host[4..]
        : LinkUri?.Host ?? "";

    /// <summary>A preview with a full picture (its size is the full one's,
    /// kept on WhatsApp's servers) shows it big above the title, as
    /// WhatsApp's; one with only the small picture shows it beside.</summary>
    public bool IsWideLinkPicture => Width >= 200;

    /// <summary>True when a thumbnail/preview exists or is waiting to be decoded,
    /// so link/document preview boxes keep a stable height during scroll recycling.</summary>
    private bool HasThumbSource => _picture is not null || _sourceThumb.Length > 0 || _sourceThumbBytes is not null;

    public Visibility LinkSmallVisibility => HasLinkPreview && HasThumbSource && !IsWideLinkPicture ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The play button over a video's link, once its picture is
    /// there; not over one with a play button drawn into it.</summary>
    public Visibility LinkVideoVisibility => IsVideoLink && _picture is not null && !_playDrawn ? Visibility.Visible : Visibility.Collapsed;

    public bool IsVideoLink => Kind == "text" && Duration == 1;

    /// <summary>The site drew a play button into the picture (PlayMark).</summary>
    private bool _playDrawn;

    /// <summary>In the picture's own shape; a Reel's, taller than the screen
    /// has room for, a little cut from its top and bottom.</summary>
    public double LinkPictureHeight => Width > 0 && Height > 0 ? Math.Clamp(LinkCardWidth * Height / Width, 140, 412) : 186;

    /// <summary>A link whose preview's full picture is on WhatsApp's
    /// servers and not here yet (only the small one came with it): the
    /// window fetches it.</summary>
    public static event Action<MessageItem>? WantsFullLinkPicture;

    private bool _fullLinkPictureAsked;
    private int _lastPreviewWidth;

    private void AskFullLinkPicture(int shownWidth)
    {
        _lastPreviewWidth = shownWidth;
        if (Kind == "text" && HasLinkPreview && IsWideLinkPicture && !Pending && shownWidth < Width * 0.6 && !_fullLinkPictureAsked)
        {
            _fullLinkPictureAsked = true;
            WantsFullLinkPicture?.Invoke(this);
        }
    }

    // --- a document, as WhatsApp shows one ------------------------------------

    /// <summary>The file's type, as its icon says it: "PDF", "DOCX".</summary>
    public string DocType
    {
        get
        {
            string extension = Path.GetExtension(FileName).TrimStart('.').ToUpperInvariant();
            return extension.Length is > 0 and <= 4 ? extension : "FILE";
        }
    }

    private static readonly Dictionary<string, uint> DocColors = new()
    {
        ["PDF"] = 0xE5252A, ["DOC"] = 0x2B579A, ["DOCX"] = 0x2B579A, ["RTF"] = 0x2B579A, ["ODT"] = 0x2B579A,
        ["XLS"] = 0x1D6F42, ["XLSX"] = 0x1D6F42, ["CSV"] = 0x1D6F42, ["ODS"] = 0x1D6F42,
        ["PPT"] = 0xD24726, ["PPTX"] = 0xD24726, ["ODP"] = 0xD24726, ["KEY"] = 0xD24726,
        ["ZIP"] = 0x7A6A53, ["RAR"] = 0x7A6A53, ["7Z"] = 0x7A6A53, ["TAR"] = 0x7A6A53, ["GZ"] = 0x7A6A53,
        ["APK"] = 0x3DAA5C, ["TXT"] = 0x5F6B73, ["EXE"] = 0x5F6B73, ["MSI"] = 0x5F6B73,
    };

    private static readonly Dictionary<string, SolidColorBrush> DocBrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SolidColorBrush DocDefaultBrush = new(ColorHelper.FromArgb(0xFF, 0x8B, 0x97, 0xA0));
    private static readonly SolidColorBrush DocCardOutBrush = new(ColorHelper.FromArgb(0x26, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush DocCardInLightBrush = new(ColorHelper.FromArgb(0x0D, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush DocCardInDarkBrush = new(ColorHelper.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LinkCardOutLightBrush = new(ColorHelper.FromArgb(0x12, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LinkCardOutDarkBrush = new(ColorHelper.FromArgb(0x26, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LinkCardInLightBrush = new(ColorHelper.FromArgb(0x0B, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LinkCardInDarkBrush = new(ColorHelper.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DocLineOutBrush = new(ColorHelper.FromArgb(0x26, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush DocLineInLightBrush = new(ColorHelper.FromArgb(0x1A, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush DocLineInDarkBrush = new(ColorHelper.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));

    /// <summary>The icon's colour: red for PDF, Word's blue, Excel's green,
    /// PowerPoint's orange, else grey.</summary>
    public Brush DocColorBrush
    {
        get
        {
            string type = DocType;
            if (!DocColors.TryGetValue(type, out uint rgb))
            {
                return DocDefaultBrush;
            }
            if (!DocBrushCache.TryGetValue(type, out SolidColorBrush? brush))
            {
                brush = new SolidColorBrush(ColorHelper.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                DocBrushCache[type] = brush;
            }
            return brush;
        }
    }

    /// <summary>"5 pages · PDF · 2 MB", or what the download is doing.</summary>
    public string DocDetail
    {
        get
        {
            if (IsDownloading)
            {
                string size = FileSize > 0 ? " · " + Format.Size(FileSize) : "";
                return (_downloadPercent < 0 ? Strings.T("Downloading…") : Strings.F($"Downloading… {_downloadPercent}%")) + size;
            }
            if (_fileState.Length > 0)
            {
                return _fileState;
            }
            if (IsUploading)
            {
                string size = FileSize > 0 ? " · " + Format.Size(FileSize) : "";
                return (_uploadPercent < 0 ? Strings.T("Preparing…") : Strings.F($"Uploading… {_uploadPercent}%")) + size;
            }
            var parts = new List<string>();
            if (Duration > 0)
            {
                parts.Add(Duration == 1 ? Strings.T("1 page") : Strings.F($"{Duration} pages"));
            }
            if (DocType != "FILE")
            {
                parts.Add(DocType);
            }
            if (FileSize > 0)
            {
                parts.Add(Format.Size(FileSize));
            }
            return string.Join(" · ", parts);
        }
    }

    /// <summary>A PDF's first page was drawn sharp for the card (MainWindow.DocPreview).</summary>
    public bool DocPreviewDrawn { get; set; }

    /// <summary>The first page, when the file came with a picture of it, or
    /// is a PDF that is here and will have it drawn: its place is kept from
    /// the start, so the card doesn't grow, and push the chat up, a moment
    /// after it shows.</summary>
    public Visibility DocPreviewVisibility => IsFile && (HasThumbSource || FirstPageComing) ? Visibility.Visible : Visibility.Collapsed;

    private bool _noFirstPage;
    private bool FirstPageComing => !_noFirstPage && MediaPath.Length > 0 && DocType == "PDF";

    /// <summary>No first page could be drawn (the file is gone, damaged, or
    /// no PDF after all): its place goes, unless the file came with a picture.</summary>
    public void NoFirstPage()
    {
        if (!_noFirstPage)
        {
            _noFirstPage = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocPreviewVisibility)));
        }
    }

    /// <summary>The card the file sits in: a shade darker than the bubble.</summary>
    public Brush DocCardBrush =>
        FromMe && CustomBubble is Windows.UI.Color mine && !LightBubble(mine)
            ? DocCardOutBrush
            : FromMe && CustomBubble is null
                ? DocCardOutBrush
                : Theme.Current == Microsoft.UI.Xaml.ElementTheme.Light
                    ? DocCardInLightBrush
                    : DocCardInDarkBrush;

    /// <summary>Airier card tint for link previews and reply quote boxes,
    /// matching WhatsApp's softer translucent overlay.</summary>
    public Brush LinkCardBrush =>
        FromMe
            ? (CustomBubble is Windows.UI.Color mine
                ? (LightBubble(mine) ? LinkCardOutLightBrush : LinkCardOutDarkBrush)
                : (Dark ? LinkCardOutDarkBrush : LinkCardOutLightBrush))
            : (Dark ? LinkCardInDarkBrush : LinkCardInLightBrush);

    /// <summary>View and Save as: the accent on others' bubbles, the
    /// bubble's text colour on ours.</summary>
    public Brush? DocButtonBrush => FromMe ? OwnBubbleTextBrush : AccentTextBrush;

    /// <summary>The line above View and Save as.</summary>
    public Brush DocLineBrush => FromMe
        ? DocLineOutBrush
        : Theme.Current == Microsoft.UI.Xaml.ElementTheme.Light
            ? DocLineInLightBrush
            : DocLineInDarkBrush;
    public string DurationText => Duration > 0 ? Format.Duration(Duration) : "";

    public string FileGlyph => Kind == "audio"
        ? (FileName == "Voice message" ? "\uE720" : "\uE8D6")
        : "\uE8A5";

    /// <summary>"0:07 · Click to play", "2.3 MB · PDF · Click to open".</summary>
    public string FileDetail
    {
        get
        {
            if (IsDownloading)
            {
                return _downloadPercent < 0 ? Strings.T("Downloading…") : Strings.F($"Downloading… {_downloadPercent}%");
            }
            if (_fileState.Length > 0)
            {
                return _fileState;
            }
            var parts = new List<string>();
            if (Duration > 0)
            {
                parts.Add(Format.Duration(Duration));
            }
            if (FileSize > 0 && Kind == "document")
            {
                parts.Add(Format.Size(FileSize));
            }
            string extension = Path.GetExtension(FileName).TrimStart('.').ToUpperInvariant();
            if (Kind == "document" && extension.Length is > 0 and <= 5)
            {
                parts.Add(extension);
            }
            parts.Add(Kind == "audio" ? Strings.T("Click to play") : MediaPath.Length > 0 ? Strings.T("Click to open") : Strings.T("Click to download"));
            return string.Join(" \u00B7 ", parts);
        }
    }

    /// <summary>Set once the picture was asked for, so it is asked once.</summary>
    public bool MediaRequested { get; set; }

    private List<Reaction> _reactions = [];

    /// <summary>Who reacted with what, oldest first.</summary>
    public IReadOnlyList<Reaction> Reactions => _reactions;

    /// <summary>Our own reaction; null for none.</summary>
    public string? MyReaction => _reactions.FirstOrDefault(reaction => reaction.Mine)?.Emoji;

    /// <summary>The emoji given, the most given first, three at most.</summary>
    public string ReactionEmoji => string.Concat(_reactions
        .GroupBy(reaction => reaction.Emoji)
        .OrderByDescending(group => group.Count())
        .Take(3)
        .Select(group => group.Key));

    /// <summary>"👍❤️ 3": those, and how many people.</summary>
    public string ReactionsText => _reactions.Count > 1 ? $"{ReactionEmoji} {_reactions.Count}" : ReactionEmoji;

    public Visibility ReactionsVisibility => _reactions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Who gave what, a line each, for the pointer over them.</summary>
    internal string ReactionNames => string.Join("\n", _reactions.AsEnumerable().Reverse().Take(8)
        .Select(reaction => $"{reaction.Emoji} {reaction.Name}")) + (_reactions.Count > 8 ? "\n…" : "");

    /// <summary>Reactions or answers at its foot, which then has a line of
    /// its own with the time at its end.</summary>
    public bool HasChips => _reactions.Count > 0 || _replies > 0;

    private static readonly string[] AtTheFoot =
        [nameof(FooterVisibility), nameof(FooterMargin), nameof(TimeRoomText), nameof(DocClockVisibility), nameof(VoiceClockVisibility)];

    /// <summary>The first reaction or answer came, or the last went: the
    /// time's place is another.</summary>
    private void FootChanged(bool had)
    {
        if (had == HasChips)
        {
            return;
        }
        foreach (string name in AtTheFoot)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    // --- its thread ---------------------------------------------------------------

    private int _replies;

    /// <summary>How many messages answer this one, as the archive has them:
    /// a pill under the bubble opens their thread.</summary>
    public int Replies
    {
        get => _replies;
        set
        {
            if (_replies == value)
            {
                return;
            }
            bool had = HasChips;
            _replies = Math.Max(0, value);
            FootChanged(had);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Replies)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RepliesText)));
        }
    }

    private List<Replier> _repliers = [];

    /// <summary>Who wrote in the thread, the newest first, three at most.</summary>
    internal List<Replier> Repliers
    {
        get => _repliers;
        set
        {
            if (_repliers.SequenceEqual(value))
            {
                return;
            }
            _repliers = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RepliesText)));
        }
    }

    /// <summary>Somebody answered: first among them now.</summary>
    internal void Answered(Replier who)
    {
        Repliers = _repliers.Where(other => other.Mine != who.Mine || other.Id != who.Id).Prepend(who).Take(3).ToList();
        Replies++;
    }

    /// <summary>The picture of one of them came.</summary>
    internal void ReplierPictured() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RepliesText)));

    internal string ReplierNames => string.Join(", ", _repliers.Select(who => who.Mine ? Strings.T("You") : who.Name));

    private static List<Replier> ReadRepliers(JsonElement list) => list.EnumerateArray()
        .Select(who => new Replier(
            who.GetProperty("id").GetString() ?? "", who.GetProperty("name").GetString() ?? "", who.GetProperty("mine").GetBoolean()))
        .ToList();

    /// <summary>"3 replies".</summary>
    public string RepliesText => _replies == 1 ? Strings.T("1 reply") : Strings.F($"{_replies} replies");

    /// <summary>The "reactions" event, or the list in a "messages" one.</summary>
    public void SetReactions(JsonElement list)
    {
        bool had = HasChips;
        _reactions = list.EnumerateArray().Select(reaction => new Reaction
        {
            Emoji = reaction.GetProperty("emoji").GetString() ?? "",
            Name = Strings.Us(reaction.GetProperty("name").GetString() ?? ""),
            Sender = reaction.TryGetProperty("sender", out JsonElement sender) ? sender.GetString() ?? "" : "",
            Mine = reaction.GetProperty("mine").GetBoolean(),
        }).Where(reaction => reaction.Emoji.Length > 0).ToList();
        FootChanged(had);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReactionsText)));
    }

    /// <summary>Set once the server's preview was asked for.</summary>
    public bool ThumbRequested { get; set; }

    /// <summary>A sound sticker's sound was asked for.</summary>
    public bool SoundRequested { get; set; }

    private bool _hasPreview;

    /// <summary>Something to show already, or on its way.</summary>
    public bool HasPreview => _hasPreview || _hasFullPicture;

    private string _mediaPath = "";

    /// <summary>Where the downloaded file is; empty until then.</summary>
    public string MediaPath
    {
        get => _mediaPath;
        internal set
        {
            if (_mediaPath == value)
            {
                return;
            }
            _mediaPath = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MediaPath)));
        }
    }

    /// <summary>The file arrived: a picture is shown, anything else noted.</summary>
    public void MediaArrived(string path)
    {
        // A bubble not drawn yet: its own state first, so the preview, when
        // it decodes, doesn't cover the picture that came.
        LoadVisuals();
        _sourcePath = path;
        Unavailable = "";
        IsDownloading = false;
        if (IsPicture)
        {
            ShowPicture(path);
            return;
        }
        MediaPath = path;
        FileState = "";
        if (IsVideo)
        {
            ShowVideoFrame(path);
        }
    }

    /// <summary>The "thumb" event: the server's preview arrived.</summary>
    public void ShowThumb(byte[] bytes)
    {
        LoadVisuals();
        _sourceThumbBytes = bytes;
        _sourceThumb = "";
        ShowPreview(bytes);
    }

    /// <summary>A downloaded video's picture, as File Explorer shows it.</summary>
    private async void ShowVideoFrame(string path)
    {
        _hasPreview = true;
        int generation = _visualGeneration;
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            using StorageItemThumbnail? thumbnail = await file.GetThumbnailAsync(
                ThumbnailMode.SingleItem, 480, ThumbnailOptions.ResizeThumbnail);
            // An icon means Windows could not read a frame.
            if (thumbnail is null || thumbnail.Type != ThumbnailType.Image || generation != _visualGeneration)
            {
                return;
            }
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumbnail);
            if (generation != _visualGeneration)
            {
                return;
            }
            _hasFullPicture = true;
            Picture = bitmap;
        }
        catch (Exception)
        {
            // The preview, if any, stays.
        }
    }

    /// <summary>The preview shown for a video, for the media viewer.</summary>
    public ImageSource? Preview => Picture;

    private int _status;
    private bool _pending;

    /// <summary>Our own messages: 1 sent, 2 delivered, 3 read.</summary>
    public int Status
    {
        get => _status;
        set
        {
            bool changed = _status != value;
            bool clearedPending = value >= 1 && _pending;
            if (!changed && !clearedPending)
            {
                return;
            }
            _status = value;
            if (clearedPending)
            {
                _pending = false;
                if (_visualsLoaded)
                {
                    AskFullLinkPicture(_lastPreviewWidth);
                }
                NotifyUpload();
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TickBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TickGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OwnTickGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PillTickBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PictureTickBrush)));
        }
    }

    /// <summary>True while an outgoing message is still on its way to WhatsApp.</summary>
    public bool Pending
    {
        get => _pending;
        set
        {
            if (_pending == value)
            {
                return;
            }
            _pending = value;
            if (!value && _visualsLoaded)
            {
                AskFullLinkPicture(_lastPreviewWidth);
            }
            NotifyUpload();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TickGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OwnTickGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TickBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PillTickBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PictureTickBrush)));
        }
    }

    private bool _failed;

    /// <summary>Of ours, and it couldn't be sent: it stays (Pending too) till
    /// it is sent again or deleted.</summary>
    public bool Failed
    {
        get => _failed;
        set
        {
            if (_failed == value)
            {
                return;
            }
            _failed = value;
            _uploadPercent = -1;
            NotifyUpload();
            foreach (string name in new[] { nameof(TickGlyph), nameof(OwnTickGlyph), nameof(TickBrush), nameof(PillTickBrush), nameof(PictureTickBrush), nameof(OwnTicksTip) })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    private bool NotSent => _failed && _pending;

    private static readonly SolidColorBrush FailedOnLight = new(ColorHelper.FromArgb(0xFF, 0xC0, 0x27, 0x3A));
    private static readonly SolidColorBrush FailedOnDeep = new(ColorHelper.FromArgb(0xFF, 0xFF, 0x9F, 0xA8));

    /// <summary>Ticks in the pill under a sticker or video note: blue once
    /// read, else the pill's time colour.</summary>
    public Brush? PillTickBrush => NotSent ? FailedBrush : Status >= 3 ? ReadBrush : PillTextBrush;

    private static Brush FailedBrush => OwnIsDeep ? FailedOnDeep : FailedOnLight;

    /// <summary>The time in that pill, as WhatsApp's: the bubble's own time
    /// colour (the pill is the bubble's colour).</summary>
    public Brush? PillTextBrush => FromMe ? OwnBubbleSubtleBrush : WaMeta;

    /// <summary>Whether it was sent to anybody, who got it and read it. A
    /// call of ours wasn't: its bubble is a note our phone keeps of it.</summary>
    public bool HasReceipts => FromMe && Kind != "call";

    /// <summary>WhatsApp's tick: clock (sending), one (sent), or two (delivered, read).</summary>
    public string TickGlyph => Kind == "call" ? "" : NotSent ? TickShape.Failed : Pending ? TickShape.Pending : Status >= 2 ? TickShape.Delivered : TickShape.Sent;

    /// <summary>The tick after the time in a pill: ours only.</summary>
    public string OwnTickGlyph => FromMe ? TickGlyph : "";

    /// <summary>The time and ticks open Message info, where there is any.</summary>
    public string? OwnTicksTag => HasReceipts ? "ticks" : null;
    public string? OwnTicksTip => NotSent ? Strings.T("Not sent") : HasReceipts ? Strings.T("Message info") : null;

    /// <summary>WhatsApp's read blue, in the theme on screen (and the next,
    /// where a pane or card made in code holds it).</summary>
    internal static Brush ReadBrush => ReadBlue;
    private static readonly SolidColorBrush ReadBlue = Theme.Paired(
        ColorHelper.FromArgb(0xFF, 0x00, 0x7B, 0xFC), ColorHelper.FromArgb(0xFF, 0x53, 0xBD, 0xEB));
    /// <summary>The dark theme's blue in either theme: on a picture's shade.</summary>
    private static readonly SolidColorBrush DarkRead = new(ColorHelper.FromArgb(0xFF, 0x53, 0xBD, 0xEB));

    /// <summary>Blue once read; otherwise the time's own colour.</summary>
    public Brush? TickBrush => NotSent ? FailedBrush : Status >= 3 ? ReadBrush : BubbleSubtleBrush;

    // --- our bubbles' colour (Settings > Appearance) -----------

    /// <summary>A chosen colour for our bubbles, for the theme on screen
    /// (the Windows accent among them); null: WhatsApp's own.</summary>
    public static Windows.UI.Color? CustomBubble
    {
        get => _customBubble;
        set
        {
            _customBubble = value;
            PaintOwn();
        }
    }

    private static Windows.UI.Color? _customBubble;

    private static Windows.UI.Color? _brushedFor;
    private static SolidColorBrush? _bubble, _bubbleText, _bubbleSubtle;

    private static bool LightBubble(Windows.UI.Color color) => Lightness(color) > 150;

    /// <summary>Whether our bubbles are of a deep colour, with light words.</summary>
    internal static bool OwnIsDeep => !OwnBubbleIsLight;

    /// <summary>How light a colour looks, 0 to 255.</summary>
    internal static double Lightness(Windows.UI.Color color) =>
        0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;

    private static void MakeBubbleBrushes()
    {
        if (CustomBubble is not Windows.UI.Color color || (_brushedFor == color && _bubble is not null))
        {
            return;
        }
        _brushedFor = color;
        (Windows.UI.Color text, Windows.UI.Color subtle) = WordsOn(color);
        _bubble = new SolidColorBrush(color);
        _bubbleText = new SolidColorBrush(text);
        _bubbleSubtle = new SolidColorBrush(subtle);
    }

    /// <summary>The words and dim words on a bubble of a colour.</summary>
    private static (Windows.UI.Color Text, Windows.UI.Color Subtle) WordsOn(Windows.UI.Color color) => LightBubble(color)
        ? (ColorHelper.FromArgb(0xE6, 0, 0, 0), ColorHelper.FromArgb(0x8F, 0, 0, 0))
        : (ColorHelper.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), ColorHelper.FromArgb(0xB3, 0xFF, 0xFF, 0xFF));

    /// <summary>What a bubble of ours would be in, a colour chosen or none,
    /// whatever the open chat's is.</summary>
    internal static (Windows.UI.Color Fill, Windows.UI.Color Text, Windows.UI.Color Subtle) OwnColours(Windows.UI.Color? chosen)
    {
        if (chosen is not Windows.UI.Color color || LooksOurs(color))
        {
            return (WaOut.Color, WaText.Color, WaMeta.Color);
        }
        (Windows.UI.Color text, Windows.UI.Color subtle) = WordsOn(color);
        return (color, text, subtle);
    }

    // WhatsApp's own bubble colours (its colour tables), light and dark: our
    // bubbles by default, and its Classic theme's green on dark. Each is one
    // brush that takes the other theme's colour in place, so a bubble, card
    // or pane made in code (Message info, search, a poll) follows a switch.
    private static readonly SolidColorBrush WaOut = Theme.Paired(
        ColorHelper.FromArgb(0xFF, 0xD9, 0xFD, 0xD3), ColorHelper.FromArgb(0xFF, 0x14, 0x4D, 0x37));
    private static readonly SolidColorBrush WaText = Theme.Paired(
        ColorHelper.FromArgb(0xFF, 0x11, 0x1B, 0x21), ColorHelper.FromArgb(0xFF, 0xE9, 0xED, 0xEF));
    private static readonly SolidColorBrush WaMeta = Theme.Paired(
        ColorHelper.FromArgb(0x99, 0x00, 0x00, 0x00), ColorHelper.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush WaLink = Theme.Paired(
        ColorHelper.FromArgb(0xFF, 0x02, 0x7A, 0x5A), ColorHelper.FromArgb(0xFF, 0x8C, 0xF5, 0xC6));

    /// <summary>The words, dim words and links on our bubbles for what code
    /// makes (a message's links and quotes, code cards, polls): each one
    /// brush, which takes the bubble's new colour in place. The ones below
    /// are for bindings, which are read again.</summary>
    internal static readonly SolidColorBrush OwnText = new(WaText.Color);
    internal static readonly SolidColorBrush OwnSubtle = new(WaMeta.Color);
    internal static readonly SolidColorBrush OwnLink = new(WaLink.Color);

    /// <summary>Their colours again: another bubble colour, or theme.</summary>
    internal static void PaintOwn()
    {
        MakeBubbleBrushes();
        bool own = WhatsAppBubble || _bubbleText is null || _bubbleSubtle is null;
        OwnText.Color = own ? WaText.Color : _bubbleText!.Color;
        OwnSubtle.Color = own ? WaMeta.Color : _bubbleSubtle!.Color;
        OwnLink.Color = own ? WaLink.Color : _bubbleText!.Color;
    }

    private static bool Dark => Theme.Current != Microsoft.UI.Xaml.ElementTheme.Light;

    /// <summary>WhatsApp's own bubble for ours, in the theme on screen (no
    /// colour chosen).</summary>
    internal static Brush WhatsAppOwnBrush => WaOut;

    /// <summary>WhatsApp's look: no colour chosen, or, in light mode, its
    /// Classic green (the same green). On dark, Classic stays the pale green
    /// its swatch shows, as every pale colour does; WhatsApp's deep green is
    /// Default's.</summary>
    private static bool WhatsAppBubble => CustomBubble is not Windows.UI.Color chosen || LooksOurs(chosen);

    private static bool LooksOurs(Windows.UI.Color chosen) => !Dark && chosen.R == 0xD9 && chosen.G == 0xFD && chosen.B == 0xD3;

    public static Brush? OwnBubbleBrush
    {
        get
        {
            MakeBubbleBrushes();
            return WhatsAppBubble ? WaOut : _bubble;
        }
    }

    public static Brush? OwnBubbleTextBrush
    {
        get
        {
            MakeBubbleBrushes();
            return WhatsAppBubble ? WaText : _bubbleText;
        }
    }

    public static Brush? OwnBubbleSubtleBrush
    {
        get
        {
            MakeBubbleBrushes();
            return WhatsAppBubble ? WaMeta : _bubbleSubtle;
        }
    }

    private static readonly SolidColorBrush Incoming = Theme.Paired(
        ColorHelper.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), ColorHelper.FromArgb(0xFF, 0x24, 0x26, 0x26));

    /// <summary>Others' bubbles in WhatsApp's colours (white, or its dark
    /// grey), over a wallpaper or not.</summary>
    public static Brush? IncomingBubbleBrush => Incoming;

    public Brush? InBubbleBrush => Washed(IncomingBubbleBrush);

    public Brush? BubbleBrush => Washed(OwnBubbleBrush);

    /// <summary>How much of the chat's colour is in a selected message's ground.</summary>
    internal const double PickedWash = 0.12;

    /// <summary>A bubble's ground, a little of the chat's colour in it while
    /// its message is selected; not an album's, whose photos show it.</summary>
    private Brush? Washed(Brush? ground) =>
        _rowPicked && !IsAlbum && ground is SolidColorBrush plain && AccentFillBrush is SolidColorBrush accent
            ? new SolidColorBrush(Accent.Mix(plain.Color, accent.Color, PickedWash))
            : ground;

    public Brush? BubbleTextBrush => OwnBubbleTextBrush;
    public Brush? BubbleSubtleBrush => OwnBubbleSubtleBrush;

    /// <summary>The theme or our bubbles' colour changed: what the bubble
    /// binds to is read again.</summary>
    public void ThemeChanged()
    {
        foreach (string name in new[] { nameof(TickBrush), nameof(PillTickBrush), nameof(PillTextBrush), nameof(BubbleBrush), nameof(BubbleTextBrush), nameof(BubbleSubtleBrush), nameof(InBubbleBrush),
            nameof(VoiceIconBrush), nameof(VoiceControlFillBrush), nameof(VoiceControlBorderBrush), nameof(VoiceControlTextBrush),
            nameof(BubbleBackBrush), nameof(VoiceProgress), nameof(DocCardBrush), nameof(LinkCardBrush), nameof(QuoteAccentBrush), nameof(DocButtonBrush),
            nameof(DocLineBrush), nameof(ViewOnceMarkBrush), nameof(ViewOnceTitleBrush) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>The time, after a star when it is starred.</summary>
    /// <summary>The time, as under WhatsApp's bubbles: a star when
    /// starred, "Edited" when its sender changed it.</summary>
    public string Time => (Kept ? "\U0001F516\uFE0E " : "") + (Starred ? "\u2605 " : "") + (Edited ? Strings.T("Edited") + " " : "") + Format.Clock(Ts);

    private bool _kept;

    /// <summary>Kept in a chat whose messages disappear (Keep in chat): a
    /// bookmark by its time, as WhatsApp's.</summary>
    public bool Kept
    {
        get => _kept;
        set
        {
            _kept = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Time)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimeRoomText)));
        }
    }

    /// <summary>Its sender changed its text or caption after sending it.</summary>
    public bool Edited { get; set; }

    /// <summary>Forwarded from another chat.</summary>
    public bool Forwarded { get; set; }

    private bool _heard;

    /// <summary>A voice message we listened to, here or on the phone: its
    /// dot turns from green to blue, as WhatsApp's. A view once message
    /// opened: theirs on our phone, ours by them.</summary>
    public bool Heard
    {
        get => _heard;
        set
        {
            if (_heard == value)
            {
                return;
            }
            _heard = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Heard)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceIconBrush)));
            if (IsViewOnce)
            {
                foreach (string name in new[] { nameof(ViewOnceText), nameof(ViewOnceTip), nameof(ViewOnceFreshVisibility),
                    nameof(ViewOnceOpenedVisibility), nameof(ViewOnceMarkBrush), nameof(ViewOnceTitleBrush) })
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                }
            }
        }
    }

    /// <summary>As WhatsApp's: our own text, or a photo's, video's or
    /// document's caption, for 15 minutes after sending; not a forwarded
    /// message or a status post.</summary>
    public bool CanEdit => FromMe && !IsRevoked && !Forwarded && Kind is "text" or "image" or "video" or "document"
        && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Ts < 15 * 60
        && Chat != "status@broadcast";

    /// <summary>What an edit changes: the text, or the caption.</summary>
    public string EditableText => Kind == "text" ? Text : Caption;

    private bool _starred;

    public bool Starred
    {
        get => _starred;
        set
        {
            _starred = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Starred)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Time)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimeRoomText)));
        }
    }

    private bool _hovered;

    /// <summary>The pointer is over the message: its bar shows beside it (HoverBar).</summary>
    public bool Hovered
    {
        get => _hovered;
        set
        {
            if (_hovered != value)
            {
                _hovered = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Hovered)));
            }
        }
    }

    /// <summary>Reactions go to chats, not to status posts.</summary>
    public bool CanReact => !IsRevoked && Chat != "status@broadcast";

    private bool _spotlit;

    /// <summary>The chat went to it and points it out (Spotlight).</summary>
    public bool Spotlit
    {
        get => _spotlit;
        set
        {
            if (_spotlit != value)
            {
                _spotlit = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Spotlit)));
            }
        }
    }

    private string _day = "";

    /// <summary>"Today", "Yesterday", a weekday or a date over the first
    /// message of its day; empty for the others.</summary>
    private string _unreadAbove = "";

    /// <summary>"3 unread messages" over the first one not yet read when its
    /// chat opened, as WhatsApp marks it; empty for the others.</summary>
    public string UnreadAbove
    {
        get => _unreadAbove;
        set
        {
            if (_unreadAbove == value)
            {
                return;
            }
            _unreadAbove = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnreadAbove)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnreadVisibility)));
        }
    }

    public Visibility UnreadVisibility => _unreadAbove.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private bool _unreadFading;

    /// <summary>The unread pill was seen long enough: it fades and closes up
    /// (UnreadPill), then <see cref="UnreadAbove"/> is cleared.</summary>
    public bool UnreadFading
    {
        get => _unreadFading;
        set
        {
            if (_unreadFading == value)
            {
                return;
            }
            _unreadFading = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UnreadFading)));
        }
    }

    /// <summary>"Forwarded" over it, as WhatsApp marks a forwarded message.</summary>
    public Visibility ForwardedVisibility => Forwarded && !IsRevoked ? Visibility.Visible : Visibility.Collapsed;

    public string Day
    {
        get => _day;
        set
        {
            if (_day == value)
            {
                return;
            }
            _day = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Day)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DayVisibility)));
        }
    }

    public Visibility DayVisibility => _day.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A group notice ("X added Y"): a line in the middle, not a bubble.</summary>
    public bool IsSystem => Kind == "system";

    /// <summary>"Your security code with X changed": the engine's ids for
    /// these start so, and a click on one explains it. And WhatsApp's note at
    /// the start of every chat that it is end-to-end encrypted.</summary>
    public bool IsSecurityNotice => IsSystem
        && (Id.StartsWith("security-", StringComparison.Ordinal) || Id.StartsWith("e2e-", StringComparison.Ordinal));

    /// <summary>"Messages and calls are end-to-end encrypted…", over a chat's
    /// first message (made here, not the engine's).</summary>
    public bool IsEncryptionNotice => IsSystem && Id.StartsWith("e2e-", StringComparison.Ordinal);

    /// <summary>"X turned on disappearing messages…": a click changes how
    /// long they last, as WhatsApp's "Change duration".</summary>
    public bool IsTimerNotice { get; private set; }

    /// <summary>Learn more, bold after the encryption note, as WhatsApp's;
    /// Change duration after a timer's.</summary>
    public string NoticeLink => IsEncryptionNotice ? " " + Strings.T("Learn more")
        : IsTimerNotice ? " " + Strings.T("Change duration") : "";

    /// <summary>WhatsApp's note at the start of a chat, dated as its first message.</summary>
    public static MessageItem EncryptionNotice(string chat, long ts) => new()
    {
        Id = "e2e-" + chat,
        Chat = chat,
        Kind = "system",
        Ts = ts,
        Text = Strings.T("Messages and calls are end-to-end encrypted. Only people in this chat can read, listen to, or share them."),
    };

    public string? NoticeTag => IsSecurityNotice ? "security" : IsTimerNotice ? "timer" : null;
    public Visibility SecurityVisibility => IsSecurityNotice ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Deleted for everyone: nothing left to show but that.</summary>
    public bool IsRevoked => Kind == "revoked";

    /// <summary>"You deleted this message", without the 🚫 older rows kept
    /// in front: the bubble draws WhatsApp's grey sign instead.</summary>
    public string RevokedText => Strings.Engine(Plain(Text));

    public static string Plain(string revoked) =>
        revoked.StartsWith("\U0001F6AB", StringComparison.Ordinal) ? revoked[2..].TrimStart() : revoked;

    /// <summary>A message this device couldn't read yet: WhatsApp's
    /// "Waiting for this message", with a clock where a deleted one has its sign.</summary>
    public bool IsWaiting => Kind == "waiting";

    public Visibility RevokedSignVisibility => IsRevoked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WaitingSignVisibility => IsWaiting ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The foot: the reactions, the answers and the time. A deleted
    /// message, a voice message and a file have the time in their own last
    /// line, and need it only for what was given to them.</summary>
    public Visibility FooterVisibility =>
        (IsRevoked || IsWaiting || IsVoice || (IsFile && !HasBodyText) ? HasChips : !TimeOnPicture) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The time in it; a deleted message says it beside its words.</summary>
    public Visibility FooterTimeVisibility => IsRevoked || IsWaiting ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The time under a file's button, or beside a voice message's
    /// length: at the foot instead once that has a line of its own.</summary>
    public Visibility DocClockVisibility => IsFile && !HasBodyText && !HasChips ? Visibility.Visible : Visibility.Collapsed;

    public Visibility VoiceClockVisibility => HasChips ? Visibility.Collapsed : Visibility.Visible;

    private (string Text, bool Is)? _rightToLeft;

    /// <summary>The time stands at the end of the words' last line: nothing
    /// else is at the foot, and that line ends on the right.</summary>
    private bool TimeInline
    {
        get
        {
            if (HasChips || HasLinkPreview || BodyVisibility != Visibility.Visible || !TimeRoom.Works)
            {
                return false;
            }
            string words = BodyText;
            if (_rightToLeft is not { } known || !ReferenceEquals(known.Text, words))
            {
                _rightToLeft = known = (words, TimeRoom.RightToLeft(words));
            }
            return !known.Is;
        }
    }

    /// <summary>The room the words leave for it there (RichBody.TimeRoom).</summary>
    public string TimeRoomText => TimeInline ? TimeRoom.For(Time, FromMe) : "";

    /// <summary>The same message after it was deleted for everyone.</summary>
    public static MessageItem RevokedCopy(MessageItem old, string text) => new()
    {
        Id = old.Id,
        Chat = old.Chat,
        Text = text,
        SenderName = old.SenderName,
        SenderSaved = old.SenderSaved,
        SenderNumber = old.SenderNumber,
        SenderLabel = old.SenderLabel,
        SenderId = old.SenderId,
        FromMe = old.FromMe,
        Ts = old.Ts,
        ShowSender = old.ShowSender,
        Kind = "revoked",
        Status = old.Status,
    };

    /// <summary>Downloads by itself when on screen: photos and stickers.</summary>
    public bool IsPicture => Kind is "image" or "sticker";
    public bool IsSticker => Kind == "sticker";

    /// <summary>A view once photo, video or voice message: only the phone
    /// opens it, so the bubble says so, as WhatsApp's linked devices do.</summary>
    public bool IsViewOnce => Kind == "view_once";

    // Its card. What it is, a photo, a video or a voice message, isn't
    // known: WhatsApp sends a linked device none of it.

    public string ViewOnceTitle => Strings.T("View once message");

    /// <summary>Opened (by them, ours; on the phone, theirs): "Opened", as
    /// WhatsApp's; else who can open it.</summary>
    public string ViewOnceText => _heard
        ? Strings.T("Opened")
        : FromMe ? Strings.T("They can open it once") : Strings.T("Open it on your phone");

    /// <summary>The whole of it, under the pointer.</summary>
    public string? ViewOnceTip => _heard
        ? null
        : FromMe
            ? Strings.T("You sent a view once message. Only they can open it, and only once.")
            : Strings.T("You received a view once message. For added privacy, you can only open it on your phone.");

    public Visibility ViewOnceFreshVisibility => _heard ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ViewOnceOpenedVisibility => _heard ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The mark's: the accent on others' bubbles, the words' on
    /// ours; dim once opened.</summary>
    public Brush? ViewOnceMarkBrush => _heard ? ViewOnceDimBrush : FromMe ? OwnBubbleTextBrush : AccentTextBrush;

    public Brush? ViewOnceTitleBrush => _heard ? ViewOnceDimBrush
        : FromMe ? OwnBubbleTextBrush : Theme.Brush("TextFillColorPrimaryBrush");

    private Brush? ViewOnceDimBrush => FromMe ? OwnBubbleSubtleBrush : Theme.Brush("TextFillColorSecondaryBrush");

    public Visibility SenderVisibility =>
        ShowSender && _firstInRun && SenderName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private bool _firstInRun = true;

    /// <summary>The first of someone's messages in a row: their name and
    /// picture show on it, not on the ones after it.</summary>
    public bool FirstInRun
    {
        get => _firstInRun;
        set
        {
            if (_firstInRun == value)
            {
                return;
            }
            _firstInRun = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SenderVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SenderLabelVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvatarVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuoteMargin)));
            RunChanged();
        }
    }

    private bool _lastInRun = true;

    /// <summary>The last of them, for now.</summary>
    public bool LastInRun
    {
        get => _lastInRun;
        set
        {
            if (_lastInRun != value)
            {
                _lastInRun = value;
                RunChanged();
            }
        }
    }

    private void RunChanged()
    {
        foreach (string name in new[] { nameof(BubbleCorner), nameof(InRowMargin), nameof(OutRowMargin), nameof(PlainRowMargin) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>One person's messages in a row read as one: close to each
    /// other, and their corners less round where they meet, on the side they
    /// stand on.</summary>
    public CornerRadius BubbleCorner
    {
        get
        {
            const double Round = 8, Met = 3;
            (double top, double foot) = (_firstInRun ? Round : Met, _lastInRun ? Round : Met);
            return FromMe ? new CornerRadius(Round, top, foot, Round) : new CornerRadius(top, Round, Round, foot);
        }
    }

    private double RowTop => _firstInRun ? 9 : 2;

    public Thickness InRowMargin => new(0, RowTop, 80, 1);
    public Thickness OutRowMargin => new(80, RowTop, 0, 1);
    public Thickness PlainRowMargin => new(0, RowTop, 0, 1);

    /// <summary>In a group, someone else's messages keep a column for the
    /// sender's picture, so a run of them lines up.</summary>
    public Visibility AvatarSpaceVisibility => ShowSender && !FromMe ? Visibility.Visible : Visibility.Collapsed;

    public Visibility AvatarVisibility => ShowSender && !FromMe && _firstInRun ? Visibility.Visible : Visibility.Collapsed;

    private ImageSource? _senderAvatar;

    /// <summary>The sender's profile picture, once it arrives.</summary>
    public ImageSource? SenderAvatar
    {
        get => _senderAvatar;
        set
        {
            _senderAvatar = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SenderAvatar)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VoiceAvatar)));
        }
    }

    /// <summary>The text line: the message itself, or a photo's caption.</summary>
    /// <summary>"Read more" was clicked: its whole text shows (see RichBody).</summary>
    public bool TextExpanded { get; set; }

    public string BodyText => Kind switch
    {
        // A document's caption saying only its name again: the card says it.
        "document" => FileNames.SameName(Caption, FileName) ? "" : Caption,
        "image" or "video" => Caption,
        "audio" or "ptv" or "view_once" => "",
        _ => Text,
    };

    private bool HasBodyText =>
        BodyText.Length > 0 && Kind is not ("sticker" or "revoked" or "waiting") && !CardShown;

    public bool HasCodeBlocks => HasBodyText && RichBody.ContainsCodeBlock(BodyText);

    public Visibility CodeBlocksVisibility => HasCodeBlocks ? Visibility.Visible : Visibility.Collapsed;

    public Visibility BodyVisibility =>
        HasBodyText && !HasCodeBlocks && !IsLinkAlone ? Visibility.Visible : Visibility.Collapsed;

    // --- a location, contact or poll, drawn as WhatsApp's (Cards) ------------

    /// <summary>Drawn as a card of its own rather than as its words (a call
    /// kept before its details were stays words).</summary>
    public bool CardShown => Kind is "location" or "contact" or "poll" or "event" or "product" or "order" or "phone"
        || (Kind == "call" && FileName is "voice" or "video" or "voice_chat");

    /// <summary>A group's voice chat: it rings nobody, people come and go.</summary>
    public bool IsVoiceChat => Kind == "call" && FileName == "voice_chat";

    /// <summary>How many were in a call, whoever started it among them (the
    /// engine sends it in a picture's width); 0 when that isn't known.</summary>
    public int Joined => Kind == "call" ? Width : 0;

    /// <summary>Whether <paramref name="other"/>, the same call told again,
    /// says more of it: an answer, its length, who was in it.</summary>
    public bool CallDiffers(MessageItem other) =>
        Text != other.Text || Caption != other.Caption || Duration != other.Duration
        || FileName != other.FileName || Width != other.Width;

    private List<(string Option, List<string> Voters, bool Mine)> _votes = [];

    /// <summary>Raised (as a change) when a poll's votes change.</summary>
    public int Votes { get; private set; }

    /// <summary>A poll's question, without its mark.</summary>
    public string PollQuestion
    {
        get
        {
            string first = Text.Split('\n')[0];
            return first.StartsWith("\U0001F4CA ", StringComparison.Ordinal) ? first[3..] : first;
        }
    }

    /// <summary>A poll's options in its order, each with who picked it (an
    /// event's answers: going, maybe, not going).</summary>
    public List<(string Option, List<string> Voters, bool Mine)> PollTally()
    {
        if (_votes.Count > 0)
        {
            return _votes;
        }
        IEnumerable<string> options = Caption.Length > 0
            ? Caption.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : Text.Split('\n').Where(line => line.StartsWith("\u25CB ", StringComparison.Ordinal)).Select(line => line[2..]);
        return options.Select(option => (option, new List<string>(), false)).ToList();
    }

    /// <summary>The "poll_votes" event, or the list in a "messages" one.</summary>
    public void SetVotes(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        _votes = list.EnumerateArray().Select(option => (
            option.GetProperty("option").GetString() ?? "",
            option.GetProperty("voters").EnumerateArray().Select(voter => Strings.Us(voter.GetString() ?? "")).ToList(),
            option.GetProperty("mine").GetBoolean())).ToList();
        Votes++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Votes)));
    }

    /// <summary>The preview first, then the downloaded picture.</summary>
    public ImageSource? Picture
    {
        get => _picture;
        private set
        {
            _picture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
            if (IsAlbum)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlbumTile0)));
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DocPreviewVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LinkVideoVisibility)));
        }
    }

    /// <summary>The space the picture takes, kept from the start so the list
    /// does not jump when it arrives.</summary>
    public double PictureWidth => Fit().Width;
    public double PictureHeight => Fit().Height;

    public HorizontalAlignment Side => FromMe ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    private (double Width, double Height) Fit()
    {
        if (IsRound)
        {
            return (RoundSide, RoundSide);
        }
        if (IsSticker)
        {
            // A sticker always fills its square, as WhatsApp's do, whatever
            // size its sender gave (some say 96×96).
            if (Width <= 0 || Height <= 0)
            {
                return (StickerSide, StickerSide);
            }
            double fit = Math.Min(StickerSide / Width, StickerSide / Height);
            return (Math.Max(Width * fit, 48), Math.Max(Height * fit, 48));
        }
        if (Width <= 0 || Height <= 0)
        {
            return (PhotoSide, PhotoSide * 0.75);
        }
        double aspect = (double)Width / Height;
        // The box, the picture filling it (its middle shown when cropped).
        (double boxWidth, double boxHeight) = aspect < 1
            ? (Math.Max(PhotoSide * aspect, PhotoNarrowest), PhotoSide)
            : (PhotoSide, Math.Max(PhotoSide / aspect, PhotoLowest));
        // A small picture is not blown up past its own size.
        if (Width < boxWidth && Height < boxHeight)
        {
            return (Math.Max(Width, 48), Math.Max(Height, 48));
        }
        return (boxWidth, boxHeight);
    }

    /// <summary>How wide the picture is drawn to fill its box (wider than
    /// the box when its sides are cropped): what it is decoded at.</summary>
    private double FillWidth => Width > 0 && Height > 0
        ? Width * Math.Max(PictureWidth / Width, PictureHeight / Height)
        : PictureWidth;

    /// <summary>A message from the engine's JSON. <paramref name="lazy"/>
    /// for the chat's list: its picture, preview or video frame is decoded
    /// when its bubble comes on screen (<see cref="LoadVisuals()"/>), not for
    /// every message loaded, which read every photo and video of the chat
    /// from disk each time it opened.</summary>
    /// <summary>Every group known to be a community's, ours or not.</summary>
    public static HashSet<string> CommunityChats { get; set; } = new();

    /// <summary>The communities' announcements groups we are in.</summary>
    public static HashSet<string> AnnouncementChats { get; set; } = new();

    public static MessageItem From(JsonElement json, bool inGroup, bool lazy = false)
    {
        var item = new MessageItem
        {
            Id = json.GetProperty("id").GetString() ?? "",
            Chat = json.GetProperty("chat").GetString() ?? "",
            Text = json.GetProperty("text").GetString() ?? "",
            SenderName = json.GetProperty("sender_name").GetString() ?? "",
            SenderId = json.GetProperty("sender").GetString() ?? "",
            FromMe = json.GetProperty("from_me").GetBoolean(),
            Ts = json.GetProperty("ts").GetInt64(),
            ShowSender = inGroup,
            Kind = json.GetProperty("kind").GetString() ?? "text",
            Caption = json.GetProperty("caption").GetString() ?? "",
            Width = json.GetProperty("width").GetInt32(),
            Height = json.GetProperty("height").GetInt32(),
            Status = json.GetProperty("status").GetInt32(),
            QuoteId = json.GetProperty("quote_id").GetString() ?? "",
            Album = json.TryGetProperty("album", out JsonElement album) ? album.GetString() ?? "" : "",
            QuoteSender = json.TryGetProperty("quote_sender", out JsonElement quoteSender) ? quoteSender.GetString() ?? "" : "",
            QuoteName = Strings.Us(json.GetProperty("quote_name").GetString() ?? ""),
            QuoteKind = json.TryGetProperty("quote_kind", out JsonElement quoteKind) ? quoteKind.GetString() ?? "" : "",
            Duration = json.GetProperty("duration").GetInt32(),
            // A name a zip tool garbled ("FI╠çNAL") as it was written.
            FileName = FileNames.Repair(json.GetProperty("file_name").GetString() ?? ""),
            FileSize = json.GetProperty("file_size").GetInt64(),
        };
        if (item.Kind == "document")
        {
            item.Caption = FileNames.Repair(item.Caption);
        }
        // A location, contact, poll, event, invite or call: words the engine
        // wrote in English, in the language in use.
        if (item.IsCard)
        {
            item.Text = Strings.Line(item.Kind, item.Text);
        }
        // A group's notice was written by the engine in English.
        if (item.Kind == "system")
        {
            // In a community's group, a bare "X joined" was from the
            // community (the engine says so itself from now on).
            if (CommunityChats.Contains(item.Chat) && item.Text.EndsWith(" joined", StringComparison.Ordinal))
            {
                item.Text += " from the community";
            }
            item.IsTimerNotice = item.Text.Contains(" disappearing messages.", StringComparison.Ordinal);
            item.Text = Strings.Line(item.Kind, item.Text);
        }
        item.ConfigureQuoteDisplay(json.GetProperty("quote_text").GetString() ?? "", QuoteLength(json));
        if (QuoteWasOpened(json))
        {
            item.QuoteOpened();
        }
        if (json.TryGetProperty("reactions", out JsonElement reactions))
        {
            item.SetReactions(reactions);
        }
        if (json.TryGetProperty("sender_saved", out JsonElement senderSaved))
        {
            item.SenderSaved = senderSaved.ValueKind == JsonValueKind.True;
        }
        if (json.TryGetProperty("sender_number", out JsonElement senderNumber))
        {
            item.SenderNumber = Phone.Format(senderNumber.GetString() ?? "");
        }
        if (json.TryGetProperty("sender_label", out JsonElement senderLabel) && senderLabel.ValueKind == JsonValueKind.String)
        {
            item.SenderLabel = senderLabel.GetString() ?? "";
        }
        // Only a community's admins write in its announcements: each is
        // "Community admin" under their name, as WhatsApp shows them.
        if (!item.FromMe && item.SenderLabel.Length == 0 && AnnouncementChats.Contains(item.Chat))
        {
            item.SenderLabel = Strings.T("Community admin");
        }
        if (json.TryGetProperty("mentioned", out JsonElement mentioned) && mentioned.ValueKind == JsonValueKind.Array)
        {
            item.Mentioned = mentioned.EnumerateArray()
                .Select(person => (person.GetProperty("id").GetString() ?? "", person.GetProperty("name").GetString() ?? ""))
                .Where(person => person.Item1.Length > 0 && person.Item2.Length > 0)
                .ToList();
        }
        if (json.TryGetProperty("starred", out JsonElement starred) && starred.ValueKind == JsonValueKind.True)
        {
            item.Starred = true;
        }
        if (json.TryGetProperty("edited", out JsonElement edited) && edited.ValueKind == JsonValueKind.True)
        {
            item.Edited = true;
        }
        if (json.TryGetProperty("forwarded", out JsonElement forwarded) && forwarded.ValueKind == JsonValueKind.True)
        {
            item.Forwarded = true;
        }
        if (json.TryGetProperty("kept", out JsonElement kept) && kept.ValueKind == JsonValueKind.True)
        {
            item._kept = true;
        }
        if (json.TryGetProperty("heard", out JsonElement heard) && heard.ValueKind == JsonValueKind.True)
        {
            item._heard = true;
        }
        if (json.TryGetProperty("replies", out JsonElement replies) && replies.ValueKind == JsonValueKind.Number)
        {
            item._replies = replies.GetInt32();
        }
        if (json.TryGetProperty("repliers", out JsonElement repliers) && repliers.ValueKind == JsonValueKind.Array)
        {
            item._repliers = ReadRepliers(repliers);
        }
        if (json.TryGetProperty("gif", out JsonElement gif) && gif.ValueKind == JsonValueKind.True)
        {
            item.IsGif = true;
        }
        if (json.TryGetProperty("pending", out JsonElement pending) && pending.ValueKind == JsonValueKind.True)
        {
            item._pending = true;
            item._failed = json.TryGetProperty("failed", out JsonElement failed) && failed.ValueKind == JsonValueKind.True;
        }
        if (json.TryGetProperty("buttons", out JsonElement buttons) && buttons.ValueKind == JsonValueKind.String)
        {
            item.ButtonsJson = buttons.GetString() ?? "";
        }
        if (item.Kind is "poll" or "event" && json.TryGetProperty("votes", out JsonElement votes))
        {
            item.SetVotes(votes);
        }
        if (json.TryGetProperty("quote_photos", out JsonElement quotePhotos) && quotePhotos.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement photo in quotePhotos.EnumerateArray())
            {
                item._quotePhotos.Add(new QuotePhoto(
                    photo.GetProperty("id").GetString() ?? "",
                    photo.GetProperty("video").GetBoolean(),
                    photo.GetProperty("media_path").GetString() ?? "",
                    photo.GetProperty("thumb").GetString() ?? ""));
            }
        }
        item._quotePhotoCount = QuotePhotoCount(json);
        item._wire = (item.Kind, json.GetProperty("text").GetString() ?? "", item.Caption);
        string path = json.GetProperty("media_path").GetString() ?? "";
        string thumb = json.GetProperty("thumb").GetString() ?? "";
        string quoteMediaPath = json.TryGetProperty("quote_media_path", out JsonElement qmp) ? qmp.GetString() ?? "" : "";
        string quoteThumb = json.TryGetProperty("quote_thumb", out JsonElement qt) ? qt.GetString() ?? "" : "";
        if (item.Kind is "product")
        {
            // Its card shows it (ShopPicture).
            (item.ShopThumb, thumb) = (thumb, "");
        }
        if (item.IsVoice)
        {
            if (thumb.Length > 0)
            {
                // For a voice message the engine sends its waveform here.
                item.Waveform = Convert.FromBase64String(thumb);
                thumb = "";
            }
        }
        if (item.IsSpoken && VoiceTranscriber.GetCached(item.Chat, item.Id) is { Length: > 0 } cached)
        {
            item._voiceTranscript = cached;
        }
        if (lazy)
        {
            // What would show, known now (the bubble's layout depends on
            // it); the decoding waits for the bubble.
            item._sourcePath = path;
            item._sourceThumb = thumb;
            item._quoteSourcePath = quoteMediaPath;
            item._quoteSourceThumb = quoteThumb;
            item._reloadable = true;
            item._visualsLoaded = false;
            item.MediaPath = path;
            bool previewed = (item.IsPicture || item.IsVideo || item.IsFile || item.Kind is "text" or "location") && thumb.Length > 0;
            item._hasPreview = previewed || (item.IsVideo && path.Length > 0);
            item._hasFullPicture = item.IsPicture && path.Length > 0;
            return item;
        }
        item._quoteSourcePath = quoteMediaPath;
        item._quoteSourceThumb = quoteThumb;
        item.ShowVisuals(path, thumb.Length > 0 ? Convert.FromBase64String(thumb) : null);
        item.LoadQuoteVisuals(quoteMediaPath, quoteThumb.Length > 0 ? Convert.FromBase64String(quoteThumb) : null);
        return item;
    }

    private static int QuoteLength(JsonElement json) =>
        json.TryGetProperty("quote_duration", out JsonElement length) && length.TryGetInt32(out int seconds) ? seconds : 0;

    private static bool QuoteWasOpened(JsonElement json) =>
        json.TryGetProperty("quote_opened", out JsonElement opened) && opened.ValueKind == JsonValueKind.True;

    /// <summary>Splits a quoted media label into its line icon (KindGlyphs, the
    /// chat list's) and clean localized text (dropping the redundant "Photo "/"Video " prefix
    /// before captions, as WhatsApp does).</summary>
    /// <param name="length">A voice message's, in seconds; 0 when it isn't known.</param>
    private void ConfigureQuoteDisplay(string raw, int length)
    {
        if (QuoteId.Length == 0)
        {
            QuoteText = "";
            QuoteIconGlyph = "";
            return;
        }
        // A view once message answered: what it was, as WhatsApp says it
        // ("View once photo"), never as a plain photo.
        if (QuoteKind == "view_once")
        {
            QuoteIconGlyph = KindGlyphs.ViewOnce;
            QuoteText = Strings.T(raw switch
            {
                _ when raw.StartsWith("\U0001F4F7", StringComparison.Ordinal) => "View once photo",
                _ when raw.StartsWith("\U0001F3A5", StringComparison.Ordinal) => "View once video",
                _ when raw.StartsWith("\U0001F3A4", StringComparison.Ordinal) => "View once voice message",
                _ => "View once message",
            });
            return;
        }
        if (raw == "\U0001F4F7 Photo")
        {
            QuoteIconGlyph = KindGlyphs.Photo;
            QuoteText = Strings.T("Photo");
            return;
        }
        if (raw.StartsWith("\U0001F4F7 Photo ", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Photo;
            QuoteText = raw["\U0001F4F7 Photo ".Length..];
            return;
        }
        if (raw == "\U0001F3A5 Video message")
        {
            QuoteIconGlyph = KindGlyphs.Video;
            QuoteText = Strings.T("Video message");
            return;
        }
        if (raw == "\U0001F3A5 Video")
        {
            QuoteIconGlyph = KindGlyphs.Video;
            QuoteText = Strings.T(QuoteKind == "gif" ? "GIF" : "Video");
            return;
        }
        if (raw.StartsWith("\U0001F3A5 Video ", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Video;
            QuoteText = raw["\U0001F3A5 Video ".Length..];
            return;
        }
        if (raw.StartsWith("\U0001F3A4 Voice message", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Voice;
            QuoteText = Strings.T("Voice message") + raw["\U0001F3A4 Voice message".Length..] + (length > 0 ? " · " + Format.Duration(length) : "");
            return;
        }
        if (raw.StartsWith("\U0001F4C4 ", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Document;
            string rest = raw["\U0001F4C4 ".Length..];
            // Kept with its name again for a caption: once.
            int half = rest.Length / 2;
            if (rest.Length % 2 == 1 && half > 0 && rest[half] == ' ' && rest.AsSpan(0, half).SequenceEqual(rest.AsSpan(half + 1)))
            {
                rest = rest[..half];
            }
            QuoteText = rest == "Document" ? Strings.T("Document") : rest;
            return;
        }
        if (raw == "Sticker" || QuoteKind == "sticker")
        {
            QuoteIconGlyph = KindGlyphs.Sticker;
            QuoteText = raw == "Sticker" || raw.Length == 0 ? Strings.T("Sticker") : Strings.Line("sticker", raw);
            return;
        }
        if (raw == "\U0001F4CD Location")
        {
            QuoteIconGlyph = KindGlyphs.Location;
            QuoteText = Strings.T("Location");
            return;
        }
        if (raw.StartsWith("\U0001F464 ", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Contact;
            string rest = raw["\U0001F464 ".Length..];
            QuoteText = rest is "Contact" or "Contacts" ? Strings.T(rest) : rest;
            return;
        }
        if (raw.StartsWith("\U0001F4CA ", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Poll;
            string rest = raw["\U0001F4CA ".Length..];
            int nl = rest.IndexOf('\n');
            QuoteText = nl >= 0 ? rest[..nl] : rest;
            return;
        }
        if (raw.StartsWith("\U0001F4C5 ", StringComparison.Ordinal))
        {
            QuoteIconGlyph = KindGlyphs.Event;
            string rest = raw["\U0001F4C5 ".Length..];
            int nl = rest.IndexOf('\n');
            QuoteText = nl >= 0 ? rest[..nl] : rest;
            return;
        }
        // A call, an invite, an ask (labels the engine writes): its line icon,
        // not the emoji it starts with.
        if (QuoteKind is "" or "call" or "invite" or "card" && KindGlyphs.ForQuote(raw) is { Length: > 0 } labelled)
        {
            QuoteIconGlyph = labelled;
            QuoteText = KindGlyphs.StripLead(Strings.Line("card", raw));
            return;
        }
        QuoteIconGlyph = QuoteKind switch
        {
            "image" => KindGlyphs.Photo,
            "video" or "gif" or "ptv" => KindGlyphs.Video,
            "audio" => KindGlyphs.Voice,
            "document" => KindGlyphs.Document,
            "location" => KindGlyphs.Location,
            "contact" => KindGlyphs.Contact,
            "poll" => KindGlyphs.Poll,
            "event" => KindGlyphs.Event,
            _ => "",
        };
        // What it is called ("2 photos", of an album); else its sender's own
        // words, as they are.
        QuoteText = QuoteIconGlyph.Length > 0 ? KindGlyphs.StripLead(Strings.Line(QuoteKind, raw)) : raw;
    }

    /// <summary>What the engine sent it as: a later copy that differs (an
    /// edit, a deletion) is another bubble.</summary>
    private (string Kind, string Text, string Caption) _wire;

    /// <summary>The same message again from the engine (a chat opened again
    /// from memory): what changes on a bubble without it becoming another.
    /// False when its content changed (edited, deleted, arrived after
    /// waiting): a new bubble then takes its place.</summary>
    public bool Refresh(JsonElement json)
    {
        string kind = json.GetProperty("kind").GetString() ?? "text";
        if ((kind, json.GetProperty("text").GetString() ?? "", json.GetProperty("caption").GetString() ?? "") != _wire)
        {
            return false;
        }
        // A call's card says how long it was and how many were in it.
        if (Kind == "call" && (json.GetProperty("duration").GetInt32() != Duration || json.GetProperty("width").GetInt32() != Width))
        {
            return false;
        }
        // The album it answers came after it (a history brings the newest
        // first), or more of its photos did: its quote shows others now.
        // Never for one of ours being sent, whose bubble stays.
        if (!Pending && ((json.GetProperty("quote_id").GetString() ?? "") != QuoteId || QuotePhotoCount(json) != _quotePhotoCount))
        {
            return false;
        }
        bool isPending = json.TryGetProperty("pending", out JsonElement pending) && pending.ValueKind == JsonValueKind.True;
        if (!isPending && Pending)
        {
            Pending = false;
        }
        Failed = json.TryGetProperty("failed", out JsonElement failed) && failed.ValueKind == JsonValueKind.True;
        Status = Math.Max(Status, json.GetProperty("status").GetInt32());
        if (json.TryGetProperty("reactions", out JsonElement reactions))
        {
            SetReactions(reactions);
        }
        if (Kind is "poll" or "event" && json.TryGetProperty("votes", out JsonElement votes))
        {
            SetVotes(votes);
        }
        bool kept = json.TryGetProperty("kept", out JsonElement keep) && keep.ValueKind == JsonValueKind.True;
        if (kept != Kept)
        {
            Kept = kept;
        }
        bool starred = json.TryGetProperty("starred", out JsonElement star) && star.ValueKind == JsonValueKind.True;
        if (starred != Starred)
        {
            Starred = starred;
        }
        // Listened to meanwhile (on the phone, say); never back to unheard.
        if (json.TryGetProperty("heard", out JsonElement heard) && heard.ValueKind == JsonValueKind.True)
        {
            Heard = true;
        }
        if (QuoteWasOpened(json))
        {
            QuoteOpened();
        }
        // Answered meanwhile.
        if (json.TryGetProperty("replies", out JsonElement replies) && replies.ValueKind == JsonValueKind.Number)
        {
            Replies = Math.Max(Replies, replies.GetInt32());
        }
        if (json.TryGetProperty("repliers", out JsonElement repliers) && repliers.ValueKind == JsonValueKind.Array)
        {
            Repliers = ReadRepliers(repliers);
        }
        if (json.TryGetProperty("media_path", out JsonElement mediaPath) && mediaPath.GetString() is { Length: > 0 } arrivedPath && _sourcePath != arrivedPath)
        {
            MediaReadyInCache(arrivedPath);
        }
        return true;
    }

    /// <summary>Records a finished download for a cached message without eagerly
    /// decoding bitmaps while its chat is off-screen.</summary>
    public void MediaReadyInCache(string path)
    {
        if (_visualsLoaded)
        {
            MediaArrived(path);
            return;
        }
        _sourcePath = path;
        Unavailable = "";
        IsDownloading = false;
        FileState = "";
        MediaPath = path;
    }

    /// <summary>Screen pixels per layout point (display scaling times the
    /// app's zoom): photos are decoded at the size they are drawn at.</summary>
    public static double PixelsPerPoint { get; set; } = 1.5;

    // Where a bubble's picture comes from, kept so it can be let go when the
    // bubble is far from the screen and decoded again when it comes back,
    // keeping only recently drawn pictures decoded in memory.
    private string _sourcePath = "";
    private string _sourceThumb = "";
    private byte[]? _sourceThumbBytes;
    private bool _reloadable;
    private bool _visualsLoaded = true;
    /// <summary>Counts let-gos: a decode that finishes after one is dropped.</summary>
    private int _visualGeneration;

    /// <summary>Whether this bubble may hold a decoded picture that can be
    /// let go and made again.</summary>
    public bool MayHoldPicture => _reloadable
        && (_sourceThumb.Length > 0 || _sourceThumbBytes is not null || (_sourcePath.Length > 0 && (IsPicture || IsVideo)) || HasQuotePictureSource);

    /// <summary>The small picture that came with it, as a file; null with none.</summary>
    public byte[]? PreviewBytes => _sourceThumbBytes ?? (_sourceThumb.Length > 0 ? Convert.FromBase64String(_sourceThumb) : null);

    /// <summary>The bubble is on screen (or the viewer needs it): its
    /// picture, preview or video frame.</summary>
    public void LoadVisuals()
    {
        if (_visualsLoaded)
        {
            return;
        }
        _visualsLoaded = true;
        // Back to what the file says: the flags were only a guess.
        MediaPath = "";
        _hasPreview = false;
        _hasFullPicture = false;
        ShowVisuals(_sourcePath, PreviewBytes);
        LoadQuoteVisuals(_quoteSourcePath, _quoteSourceThumbBytes ?? (_quoteSourceThumb.Length > 0 ? Convert.FromBase64String(_quoteSourceThumb) : null));
    }

    /// <summary>Far from the screen: its decoded picture goes. The bubble
    /// keeps its size; the picture is decoded again when it comes back.</summary>
    public void UnloadVisuals()
    {
        if (!_reloadable || !_visualsLoaded)
        {
            return;
        }
        _visualsLoaded = false;
        _visualGeneration++;
        _motion?.Release();
        if (_picture is not null)
        {
            Picture = null;
        }
        if (_quotePicture is not null || _quotePhotos.Any(photo => photo.Picture is not null))
        {
            _quotePhotos.ForEach(photo => photo.Picture = null);
            QuotePicture = null;
        }
    }

    /// <summary>Updates the quoted media thumbnail when the replied-to photo
    /// or sticker finishes downloading.</summary>
    public void ShowQuoteMedia(string id, string path)
    {
        if (QuotesAlbum)
        {
            if (_quotePhotos.Find(photo => photo.Id == id) is QuotePhoto { Video: false } downloaded)
            {
                downloaded.Path = path;
                ShowQuotePhoto(downloaded);
            }
            return;
        }
        if (QuoteKind is not ("image" or "sticker") || string.IsNullOrEmpty(path))
        {
            return;
        }
        _quoteSourcePath = path;
        if (_visualsLoaded && CachedFileExists(path))
        {
            QuotePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 104 };
        }
        else
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotePictureVisibility)));
        }
    }

    /// <summary>Updates the quoted media thumbnail when the replied-to
    /// message's server thumbnail arrives.</summary>
    public void ShowQuoteThumb(string id, byte[] bytes)
    {
        if (QuotesAlbum)
        {
            if (bytes.Length > 0 && _quotePhotos.Find(photo => photo.Id == id) is QuotePhoto previewed)
            {
                previewed.Thumb = Convert.ToBase64String(bytes);
                ShowQuotePhoto(previewed);
            }
            return;
        }
        if (bytes.Length == 0 || QuoteKind is "audio" or "view_once")
        {
            return;
        }
        _quoteSourceThumbBytes = bytes;
        _quoteSourceThumb = "";
        if (_visualsLoaded)
        {
            ShowQuotePreview(bytes);
        }
        else
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotePictureVisibility)));
        }
    }

    private void LoadQuoteVisuals(string path, byte[]? thumb)
    {
        if (QuoteId.Length == 0 || QuoteKind is "audio" or "view_once")
        {
            return;
        }
        if (QuotesAlbum)
        {
            _quotePhotos.ForEach(ShowQuotePhoto);
            return;
        }
        if (QuoteKind is "image" or "sticker" && CachedFileExists(path))
        {
            QuotePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 104 };
            return;
        }
        if (thumb is { Length: > 0 })
        {
            ShowQuotePreview(thumb);
        }
    }

    /// <summary>One of an answered album's photos: its file, or its preview
    /// until that is here. Nothing while the bubble is far from the screen.</summary>
    private async void ShowQuotePhoto(QuotePhoto photo)
    {
        if (!_visualsLoaded)
        {
            return;
        }
        int generation = _visualGeneration;
        try
        {
            ImageSource? picture = CachedFileExists(photo.Path) ? new BitmapImage(new Uri(photo.Path)) { DecodePixelWidth = 104 }
                : photo.Thumb.Length > 0 ? await SmallPictureAsync(Convert.FromBase64String(photo.Thumb))
                : null;
            if (picture is not null && generation == _visualGeneration)
            {
                photo.Picture = picture;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotePicture)));
            }
        }
        catch (Exception)
        {
            // A broken preview: its place stays empty.
            photo.Thumb = "";
        }
    }

    private static async Task<ImageSource> SmallPictureAsync(byte[] bytes)
    {
        var bitmap = new BitmapImage { DecodePixelWidth = 104 };
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private async void ShowQuotePreview(byte[] bytes)
    {
        int generation = _visualGeneration;
        try
        {
            ImageSource bitmap = await SmallPictureAsync(bytes);
            if (generation == _visualGeneration)
            {
                QuotePicture = bitmap;
            }
        }
        catch (Exception)
        {
            // A broken quote thumbnail falls back to text-only cleanly.
            _quoteSourceThumb = "";
            _quoteSourceThumbBytes = null;
            if (generation == _visualGeneration)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotePictureVisibility)));
            }
        }
    }

    /// <summary>In-memory cache of media file paths verified to exist on disk,
    /// avoiding repeated synchronous File.Exists disk stats during scrolling
    /// and gallery rendering. Only positive hits are cached so newly downloaded
    /// files are picked up immediately.</summary>
    private const int MaxVerifiedFiles = 4096;
    private static readonly ConcurrentDictionary<string, byte> VerifiedFiles = new(StringComparer.OrdinalIgnoreCase);

    internal static bool CachedFileExists(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }
        if (VerifiedFiles.ContainsKey(path))
        {
            return true;
        }
        if (File.Exists(path))
        {
            if (VerifiedFiles.Count >= MaxVerifiedFiles)
            {
                VerifiedFiles.Clear();
            }
            VerifiedFiles.TryAdd(path, 0);
            return true;
        }
        return false;
    }

    internal static void ClearVerifiedFileCache() => VerifiedFiles.Clear();

    private void ShowVisuals(string path, byte[]? thumb)
    {
        bool saved = CachedFileExists(path);
        if (IsPicture && saved)
        {
            ShowPicture(path);
        }
        else
        {
            if (saved)
            {
                MediaPath = path;
            }
            if ((IsPicture || IsVideo || IsFile || Kind is "text" or "location") && thumb is { Length: > 0 })
            {
                ShowPreview(thumb);
            }
            else
            {
                // A link that came with no small picture, only the full one's place.
                AskFullLinkPicture(0);
            }
            if (IsVideo && saved)
            {
                ShowVideoFrame(path);
            }
        }
    }

    /// <summary>Shows the downloaded picture.</summary>
    public void ShowPicture(string path)
    {
        LoadVisuals();
        bool wasFull = _hasFullPicture;
        _hasFullPicture = true;
        IsDownloading = false;
        if (!wasFull && IsSticker)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StickerDownloadingVisibility)));
        }
        MediaPath = path;
        if (IsSticker && AnimatedSticker(path))
        {
            ShowAnimatedSticker(path);
            return;
        }
        var bitmap = new BitmapImage();
        // Decoded at the size it is drawn at, not the camera's.
        int decodeWidth = (int)Math.Ceiling(FillWidth * Math.Clamp(PixelsPerPoint, 1, 3));
        // How wide it is, is only what its sender says; the engine keeps none
        // too large to be decoded whole (core/src/shape.rs).
        if (Width > decodeWidth)
        {
            bitmap.DecodePixelWidth = decodeWidth;
        }
        if (Width <= 0 || Height <= 0)
        {
            bitmap.ImageOpened += (_, _) => LearnSize(bitmap.PixelWidth, bitmap.PixelHeight);
        }
        bitmap.UriSource = new Uri(path);
        Picture = bitmap;
    }

    /// <summary>A photo or video whose message didn't say its size (some
    /// forwarded or old ones): its picture's, once decoded, so its box has
    /// its shape instead of a 4:3 guess that crops it.</summary>
    private void LearnSize(int width, int height)
    {
        if ((Width > 0 && Height > 0) || width <= 0 || height <= 0 || !(IsPicture || IsVideo) || IsSticker)
        {
            return;
        }
        Width = width;
        Height = height;
        foreach (string name in new[] { nameof(PictureWidth), nameof(PictureHeight), nameof(BubbleContentMaxWidth) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        if (IsAlbum)
        {
            PlaceAlbum();
        }
    }

    // --- animated stickers -------------------------------------------------------

    private StickerAnimation? _motion;
    private string? _checkedSticker;
    private bool _stickerAnimated;
    private bool _stickerOnScreen;

    /// <summary>Whether the sticker's file is an animated WebP (looked at once).</summary>
    private bool AnimatedSticker(string path)
    {
        if (_checkedSticker != path)
        {
            _checkedSticker = path;
            _stickerAnimated = StickerAnimation.IsAnimated(path);
        }
        return _stickerAnimated;
    }

    /// <summary>An animated sticker: its first frame, or played through
    /// at once when it is already on screen.</summary>
    private void ShowAnimatedSticker(string path)
    {
        if (_motion?.Path != path)
        {
            _motion?.Release();
            int side = (int)Math.Ceiling(Math.Max(PictureWidth, PictureHeight) * Math.Clamp(PixelsPerPoint, 1, 3));
            _motion = new StickerAnimation(path, side, ShowStickerFrame);
            _motion.Ended += StickerPlayedThrough;
        }
        if (_motion.Started)
        {
            return;
        }
        if (_stickerOnScreen)
        {
            _motion.Play();
        }
        else
        {
            _motion.ShowStill();
        }
    }

    private void ShowStickerFrame(ImageSource frames)
    {
        if (_visualsLoaded && !ReferenceEquals(_picture, frames))
        {
            Picture = frames;
        }
    }

    /// <summary>The sticker came on screen, or left it (StickerMotion.cs): an
    /// animated one plays once through each time it comes, as WhatsApp's.</summary>
    public void StickerSeen(bool onScreen)
    {
        if (_stickerOnScreen == onScreen)
        {
            return;
        }
        _stickerOnScreen = onScreen;
        if (onScreen)
        {
            _motion?.Play();
        }
    }

    /// <summary>The pointer came over the sticker: an animated one plays
    /// again (unless it is playing).</summary>
    public void PlaySticker() => _motion?.Play();

    // --- sound stickers ----------------------------------------------------------

    private bool _soundPlaying;

    /// <summary>A sticker with a sound, played when its speaker is clicked,
    /// as WhatsApp's: the engine keeps the sound's length as the sticker's.</summary>
    public bool IsSoundSticker => IsSticker && Duration > 0;

    public Visibility SoundVisibility => IsSoundSticker ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The sound, once downloaded.</summary>
    public string SoundPath { get; set; } = "";

    /// <summary>Its sound plays (or is on its way): the speaker sounds, and
    /// an animated sticker plays through again and again until it ends.</summary>
    public bool SoundPlaying
    {
        get => _soundPlaying;
        set
        {
            if (_soundPlaying == value)
            {
                return;
            }
            _soundPlaying = value;
            SoundRun = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SoundPlaying)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SoundTip)));
        }
    }

    public string SoundTip => _soundPlaying ? Strings.T("Stop sound") : Strings.T("Play sound");

    /// <summary>When its sound began (a Stopwatch's time) and how long it
    /// is; null at rest, and while the sound is still on its way.</summary>
    public (long Began, TimeSpan Length)? SoundRun { get; private set; }

    /// <summary>Its sound began (not when clicked: it may still be on its
    /// way): an animated sticker plays from its start with it, in step.</summary>
    /// <param name="length">The sound's; zero when the player can't say.</param>
    public void SoundStarted(TimeSpan length)
    {
        SoundRun = (System.Diagnostics.Stopwatch.GetTimestamp(), length > TimeSpan.Zero && length < TimeSpan.FromHours(1) ? length : TimeSpan.FromSeconds(Duration));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SoundRun)));
        _motion?.Restart();
    }

    private bool _onCard;

    /// <summary>The sticker is up on its card, or on its way there or back
    /// (MainWindow.StickerCard.cs): its place in the chat is empty meanwhile.</summary>
    public bool OnCard
    {
        get => _onCard;
        set
        {
            if (_onCard != value)
            {
                _onCard = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StickerOpacity)));
            }
        }
    }

    public double StickerOpacity => _onCard ? 0 : 1;

    /// <summary>An animated sticker's play-through ended: again while its sound plays.</summary>
    private void StickerPlayedThrough()
    {
        if (_soundPlaying)
        {
            _motion?.Restart();
        }
    }

    private async void ShowPreview(byte[] bytes)
    {
        _hasPreview = true;
        int generation = _visualGeneration;
        try
        {
            var bitmap = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            if (IsVideoLink && !_playDrawn)
            {
                _playDrawn = await Ui.PlayDrawnIn(bytes);
            }
            // The full picture may have arrived while the preview decoded,
            // or the bubble gone far from the screen.
            if (!_hasFullPicture && generation == _visualGeneration)
            {
                LearnSize(bitmap.PixelWidth, bitmap.PixelHeight);
                Picture = bitmap;
                AskFullLinkPicture(bitmap.PixelWidth);
            }
        }
        catch (Exception)
        {
            // A broken preview only means a blank space until the download.
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
