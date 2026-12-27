using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices.WindowsRuntime;

namespace WinZap;

/// <summary>One row of the chat list.</summary>
public sealed partial class ChatItem : INotifyPropertyChanged
{
    private string _name = "";
    private string _lastText = "";
    private long _lastTs;
    private int _unread;
    private bool _markedUnread;
    private bool _archived;
    private bool _muted;
    private string _avatarPath = "";
    private ImageSource? _avatar;

    public string Id { get; set; } = "";
    public bool IsGroup { get; set; }
    /// <summary>person or group.</summary>
    public string Kind { get; set; } = "person";
    /// <summary>Set once its picture was asked for.</summary>
    public bool AvatarRequested { get; set; }

    private bool _avatarAnswered;
    /// <summary>Its picture is here, or there is known to be none.</summary>
    public bool AvatarKnown => _avatarAnswered || _avatarPath.Length > 0;

    public bool Archived
    {
        get => _archived;
        set => Set(ref _archived, value);
    }

    /// <summary>Locked (here or on the phone): only under Locked chats.</summary>
    public bool Locked { get; set; }

    private uint _ephemeral;

    /// <summary>Disappearing messages: seconds each lasts, 0 for off.</summary>
    public uint Ephemeral
    {
        get => _ephemeral;
        set { if (Set(ref _ephemeral, value)) Changed(nameof(Vanishes)); }
    }

    /// <summary>WhatsApp's timer on the picture while messages disappear.</summary>
    public bool Vanishes => _ephemeral > 0;

    private string _community = "";
    private bool _announcement;
    private string _communityAvatarPath = "";
    private ImageSource? _communityPicture;
    private Brush? _communityFill;

    /// <summary>The community the group is in, empty for none: its picture
    /// goes behind the group's, as WhatsApp's list draws it.</summary>
    public string Community
    {
        get => _community;
        set
        {
            if (Set(ref _community, value))
            {
                _communityFill = null;
                PictureShapeChanged();
            }
        }
    }

    private string _communityName = "";

    /// <summary>The community's name, small over a group's own in the list.</summary>
    public string CommunityName
    {
        get => _communityName;
        set => Set(ref _communityName, value);
    }

    /// <summary>The community's announcements: drawn as the community, square.</summary>
    public bool IsAnnouncement
    {
        get => _announcement;
        set { if (Set(ref _announcement, value)) PictureShapeChanged(); }
    }

    /// <summary>Set once the community's picture was asked for.</summary>
    public bool CommunityAvatarRequested { get; set; }

    public string CommunityAvatarPath
    {
        get => _communityAvatarPath;
        set => SetCommunityAvatar(value, changed: false);
    }

    /// <param name="changed">The file of that name is another picture now.</param>
    public void SetCommunityAvatar(string path, bool changed)
    {
        if (_communityAvatarPath != path || changed)
        {
            _communityAvatarPath = path;
            CommunityPicture = Pictures.Load(path, 96, changed);
        }
    }

    private ImageSource? CommunityPicture
    {
        get => _communityPicture;
        set
        {
            if (ReferenceEquals(_communityPicture, value))
            {
                return;
            }
            _communityPicture = value;
            _communityFill = null;
            Changed(nameof(CommunityFill));
            Changed(nameof(CommunityGlyphVisibility));
        }
    }

    /// <summary>The community's rounded square: its picture, else its tint
    /// under the community icon.</summary>
    public Brush CommunityFill => _communityFill ??= _communityPicture is ImageSource picture
        ? new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill }
        : Faces.Ground(_community);

    public Brush CommunityGlyphBrush => Faces.Ink(_community);

    public Visibility CommunityGlyphVisibility => _communityPicture is null ? Visibility.Visible : Visibility.Collapsed;

    private bool InCommunity => _community.Length > 0;

    /// <summary>A community's group: the community's square, the group's circle over its corner.</summary>
    public bool Paired => InCommunity && !_announcement;

    /// <summary>A community's announcements: the community's square alone.</summary>
    public bool Squared => InCommunity && _announcement;

    /// <summary>Any other chat: its round picture.</summary>
    public Visibility RoundVisibility => InCommunity ? Visibility.Collapsed : Visibility.Visible;

    private void PictureShapeChanged()
    {
        Changed(nameof(Paired));
        Changed(nameof(Squared));
        Changed(nameof(RoundVisibility));
        Changed(nameof(CommunityFill));
        Changed(nameof(CommunityGlyphBrush));
    }

    public bool Muted
    {
        get => _muted;
        set
        {
            if (Set(ref _muted, value))
            {
                Changed(nameof(BadgeFill));
                Changed(nameof(TimeBrush));
            }
        }
    }

    /// <summary>"typing…", "Ali is typing…", "recording audio…" while
    /// someone does; empty otherwise. Shown in place of the last message.</summary>
    public string Typing
    {
        get => _typing;
        set
        {
            if (Set(ref _typing, value))
            {
                Changed(nameof(TypingText));
                Changed(nameof(IsTyping));
                Changed(nameof(PreviewVisibility));
                Changed(nameof(Drafted));
            }
        }
    }

    private string _typing = "";

    /// <summary>The same without its dots: the row has three that move.</summary>
    public string TypingText => _typing.TrimEnd('…', '.');

    public bool IsTyping => _typing.Length > 0;

    public Visibility PreviewVisibility => _typing.Length > 0 || _draft.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

    private string _draft = "";

    /// <summary>What was typed in this chat and not sent, while another is
    /// open: shown in place of the last message, as WhatsApp's "Draft:".</summary>
    public string Draft
    {
        get => _draft;
        set
        {
            if (Set(ref _draft, value))
            {
                Changed(nameof(DraftText));
                Changed(nameof(Drafted));
                Changed(nameof(PreviewVisibility));
            }
        }
    }

    public string DraftLabel => Strings.T("Draft: ");
    public string DraftText => Format.OneLine(_draft);
    public bool Drafted => _draft.Length > 0 && _typing.Length == 0;

    private bool _serverPinned;
    private bool _localPinned;

    /// <summary>Pinned on WhatsApp servers (synced with the phone, up to 3 chats).</summary>
    public bool ServerPinned
    {
        get => _serverPinned;
        set
        {
            if (Set(ref _serverPinned, value))
            {
                Changed(nameof(Pinned));
            }
        }
    }

    /// <summary>Pinned locally on this computer (unlimited).</summary>
    public bool LocalPinned
    {
        get => _localPinned;
        set
        {
            if (Set(ref _localPinned, value))
            {
                Changed(nameof(Pinned));
            }
        }
    }

    public bool Pinned => _serverPinned || _localPinned;

    /// <summary>What stands over its row, the first of its part of the list
    /// ("Pinned chats"); empty over the others.</summary>
    public string Heading { get; set; } = "";

    private bool _verified;

    /// <summary>Official / Meta Verified business account.</summary>
    public bool Verified
    {
        get => _verified;
        set => Set(ref _verified, value);
    }

    private bool _mentioned;

    /// <summary>One of its unread messages mentions us: WhatsApp's "@" beside the count.</summary>
    public bool Mentioned
    {
        get => _mentioned;
        set => Set(ref _mentioned, value);
    }

    // What a screen reader calls the signs in its row.
    public string MutedName => Strings.T("Muted");
    public string MentionName => Strings.T("Mentioned");
    public string VerifiedName => Strings.T("Official business account");
    public string VanishesName => Strings.T("Disappearing messages");

    public bool Favorite { get; set; }

    /// <summary>The ids of the user's lists the chat is in.</summary>
    public string[] Lists { get; set; } = Array.Empty<string>();

    /// <summary>The profile picture, once there is one.</summary>
    public ImageSource? Avatar
    {
        get => _avatar;
        private set
        {
            if (Set(ref _avatar, value))
            {
                Changed(nameof(GroupGlyph));
            }
        }
    }

    /// <summary>The group icon, only while there is no picture:
    /// PersonPicture shows the icon instead of a picture when asked for both.</summary>
    public bool GroupGlyph => IsGroup && _avatar is null;

    /// <summary>What its initials are made of, without a picture: nothing for
    /// a number, which gets the silhouette.</summary>
    public string AvatarName => MessageItem.AvatarDisplayName(Name);

    public string AvatarPath
    {
        get => _avatarPath;
        set => SetAvatar(value, changed: false);
    }

    /// <param name="changed">The file of that name is another picture now.</param>
    public void SetAvatar(string path, bool changed)
    {
        _avatarAnswered = true;
        if (_avatarPath != path || changed)
        {
            _avatarPath = path;
            Avatar = Pictures.Load(path, 96, changed);
        }
    }

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value)) Changed(nameof(AvatarName)); }
    }

    public string LastText
    {
        get
        {
            string shown = Strings.Line(_lastKind, _lastKind == "revoked" ? MessageItem.Plain(_lastText) : _lastText);
            // A label's emoji ("📞 Voice call"): its line icon shows instead.
            return KindGlyphs.ForLabel(_lastKind, _lastText, _lastFromMe).Length > 0 ? KindGlyphs.StripLead(shown) : shown;
        }
        set
        {
            if (Set(ref _lastText, value))
            {
                Changed(nameof(LastGlyph));
            }
        }
    }

    /// <summary>We are an admin of this group, as the group's details said.</summary>
    public bool IsAdmin { get; set; }

    /// <summary>We blocked this person.</summary>
    public bool Blocked { get; set; }

    private string _lastWriter = "";
    private string _lastKind = "text";
    private bool _lastFromMe;
    private int _lastStatus;

    /// <summary>Who wrote the newest message, in a group; empty for us.</summary>
    public string LastWriter
    {
        get => _lastWriter;
        set { if (Set(ref _lastWriter, value)) Changed(nameof(LastWriterText)); }
    }

    public string LastKind
    {
        get => _lastKind;
        set { if (Set(ref _lastKind, value)) { Changed(nameof(LastText)); Changed(nameof(LastGlyph)); Changed(nameof(LastTickText)); } }
    }

    public bool LastFromMe
    {
        get => _lastFromMe;
        set { if (Set(ref _lastFromMe, value)) { Changed(nameof(LastTickText)); Changed(nameof(LastGlyph)); } }
    }

    public int LastStatus
    {
        get => _lastStatus;
        set
        {
            if (Set(ref _lastStatus, value))
            {
                Changed(nameof(LastTickBrush));
                Changed(nameof(LastTickText));
            }
        }
    }

    /// <summary>The id of who wrote the newest message; empty for us.</summary>
    public string LastSender { get; private set; } = "";

    /// <summary>"Name: " before the line in a group; empty for us.</summary>
    public string LastWriterText => _lastWriter.Length > 0 ? _lastWriter + ": " : "";

    /// <summary>The icon for the last message's kind; a call, location,
    /// contact, poll, event or invite by its label (KindGlyphs).</summary>
    public string LastGlyph => _lastKind switch
    {
        "image" => KindGlyphs.Photo,
        "video" or "ptv" => KindGlyphs.Video,
        "gif" => KindGlyphs.Gif,
        "audio" => KindGlyphs.Voice,
        "document" => KindGlyphs.Document,
        "sticker" => KindGlyphs.Sticker,
        "view_once" => KindGlyphs.ViewOnce,
        "revoked" => KindGlyphs.Deleted,
        _ => KindGlyphs.ForLabel(_lastKind, _lastText, _lastFromMe),
    };

    /// <summary>Our own last message shows its ticks; a call has none.</summary>
    private bool LastTicksShown =>
        _lastFromMe && _lastKind is not ("revoked" or "system" or "waiting" or "call");

    /// <summary>The chat list's tick: one (sent) or two (delivered, read).</summary>
    public string LastTickGlyph => _lastStatus >= 2 ? KindGlyphs.ListDelivered : KindGlyphs.ListSent;

    /// <summary>The tick before the line, or nothing (not ours).</summary>
    public string LastTickText => LastTicksShown ? LastTickGlyph : "";

    public Brush? LastTickBrush => _lastStatus >= 3
        ? MessageItem.ReadBrush
        : Theme.Brush("TextFillColorSecondaryBrush");

    public long LastTs
    {
        get => _lastTs;
        set { if (Set(ref _lastTs, value)) Changed(nameof(Time)); }
    }

    public int Unread
    {
        get => _unread;
        set { if (Set(ref _unread, value)) BadgeChanged(); }
    }

    /// <summary>Itself, for a part of its row that watches it (Pops).</summary>
    public ChatItem Self => this;

    private long _unreadGrew = -10_000;

    /// <summary>A message came a moment ago: its number grows in.</summary>
    public bool UnreadJustGrew => Unread > 0 && Environment.TickCount64 - _unreadGrew < 300;

    /// Marked unread by hand, on the phone: a dot without a number.
    public bool MarkedUnread
    {
        get => _markedUnread;
        set { if (Set(ref _markedUnread, value)) BadgeChanged(); }
    }

    /// The badge's number; -1 makes InfoBadge a plain dot.
    public int BadgeValue => Unread > 0 ? Unread : -1;

    public string Time => Format.ListTime(LastTs);

    /// <summary>Something in it wasn't read: its row stands out.</summary>
    public bool IsNew => Unread > 0 || MarkedUnread;

    public Windows.UI.Text.FontWeight NameWeight => IsNew ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    /// <summary>In the accent while something is new, but not a muted chat's.</summary>
    public Brush? TimeBrush => Theme.Brush(IsNew && !Muted ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");

    public Brush? LineBrush => Theme.Brush(IsNew ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");

    /// <summary>Behind its number: grey for a muted chat, which asks for nothing.</summary>
    public Brush? BadgeFill => Muted ? MutedFill : Theme.Brush("AccentFillColorDefaultBrush");

    private static SolidColorBrush MutedFill => s_mutedFill ??= Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0x6D, 0x69, 0x66), Windows.UI.Color.FromArgb(0xFF, 0xA3, 0x9D, 0x9A));

    private static SolidColorBrush? s_mutedFill;

    private void BadgeChanged()
    {
        Changed(nameof(IsNew));
        Changed(nameof(BadgeValue));
        Changed(nameof(NameWeight));
        Changed(nameof(TimeBrush));
        Changed(nameof(LineBrush));
    }

    /// <summary>Our own chat: the engine names it "… (You)".</summary>
    public bool IsSelf { get; private set; }

    public static ChatItem From(JsonElement json) => new()
    {
        Id = json.GetProperty("id").GetString() ?? "",
        IsGroup = json.GetProperty("is_group").GetBoolean(),
        IsSelf = !json.GetProperty("is_group").GetBoolean() && (json.GetProperty("name").GetString() ?? "").EndsWith(" (You)", StringComparison.Ordinal),
        Name = Strings.Us(Phone.Name(json.GetProperty("name").GetString() ?? "")),
        LastText = Format.OneLine(RichBody.Plain(json.GetProperty("last_text").GetString() ?? "")),
        LastWriter = json.TryGetProperty("last_writer", out JsonElement writer) ? Strings.Us(writer.GetString() ?? "") : "",
        LastSender = json.TryGetProperty("last_sender", out JsonElement sender) ? sender.GetString() ?? "" : "",
        Blocked = json.TryGetProperty("blocked", out JsonElement blocked) && blocked.ValueKind == JsonValueKind.True,
        LastKind = json.TryGetProperty("last_kind", out JsonElement lastKind) ? lastKind.GetString() ?? "text" : "text",
        LastFromMe = json.TryGetProperty("last_from_me", out JsonElement fromMe) && fromMe.ValueKind == JsonValueKind.True,
        LastStatus = json.TryGetProperty("last_status", out JsonElement lastStatus) ? lastStatus.GetInt32() : 0,
        LastTs = json.GetProperty("last_ts").GetInt64(),
        Unread = json.GetProperty("unread").GetInt32(),
        MarkedUnread = json.GetProperty("marked_unread").GetBoolean(),
        Kind = json.GetProperty("kind").GetString() ?? "person",
        Archived = json.GetProperty("archived").GetBoolean(),
        Locked = json.TryGetProperty("locked", out JsonElement locked) && locked.ValueKind == JsonValueKind.True,
        Ephemeral = json.TryGetProperty("ephemeral", out JsonElement ephemeral) && ephemeral.ValueKind == JsonValueKind.Number ? ephemeral.GetUInt32() : 0,
        Muted = json.GetProperty("muted").GetBoolean(),
        // Only the path: the engine sends every chat several times a second
        // while messages flow, and a picture made for each one each time
        // (a file check and a bitmap apiece) stalled the lists' scrolling.
        // A row new to the list loads its own (LoadAvatar); a known one
        // only when its path changed (Update).
        _avatarPath = json.GetProperty("avatar").GetString() ?? "",
        ServerPinned = json.GetProperty("pinned").GetBoolean(),
        Verified = json.TryGetProperty("verified", out JsonElement verified) && verified.ValueKind == JsonValueKind.True,
        Mentioned = json.TryGetProperty("mentioned", out JsonElement mentioned) && mentioned.ValueKind == JsonValueKind.True,
        Favorite = json.GetProperty("favorite").GetBoolean(),
        Lists = json.GetProperty("lists").EnumerateArray().Select(list => list.GetString() ?? "").ToArray(),
        _community = json.TryGetProperty("community", out JsonElement community) ? community.GetString() ?? "" : "",
        _announcement = json.TryGetProperty("announcement", out JsonElement announcement) && announcement.ValueKind == JsonValueKind.True,
        _communityName = json.TryGetProperty("community_name", out JsonElement communityName) ? communityName.GetString() ?? "" : "",
        // As its own picture: loaded by LoadAvatar, or when it changed (Update).
        _communityAvatarPath = json.TryGetProperty("community_avatar", out JsonElement communityAvatar) ? communityAvatar.GetString() ?? "" : "",
    };

    /// <summary>A chat new to the list: its picture, from the path it came with.</summary>
    public void LoadAvatar()
    {
        if (_avatar is null && _avatarPath.Length > 0)
        {
            Avatar = Pictures.Load(_avatarPath, 96);
        }
        if (_communityPicture is null && _communityAvatarPath.Length > 0)
        {
            CommunityPicture = Pictures.Load(_communityAvatarPath, 96);
        }
    }

    /// <summary>Takes the newer values of the same chat.</summary>
    public void Update(ChatItem other)
    {
        IsSelf = other.IsSelf;
        Name = other.Name;
        // As the engine wrote it, not as shown: a label's icon goes by its
        // emoji and English words ("📹 Video call"), which are gone from that.
        LastText = other._lastText;
        LastWriter = other.LastWriter;
        LastSender = other.LastSender;
        Blocked = other.Blocked;
        LastKind = other.LastKind;
        LastFromMe = other.LastFromMe;
        LastStatus = other.LastStatus;
        LastTs = other.LastTs;
        if (other.Unread > Unread)
        {
            _unreadGrew = Environment.TickCount64;
        }
        Unread = other.Unread;
        MarkedUnread = other.MarkedUnread;
        Kind = other.Kind;
        Archived = other.Archived;
        Locked = other.Locked;
        Ephemeral = other.Ephemeral;
        Muted = other.Muted;
        ServerPinned = other.ServerPinned;
        Verified = other.Verified;
        Mentioned = other.Mentioned;
        Favorite = other.Favorite;
        Lists = other.Lists;
        if (other.AvatarPath.Length > 0)
        {
            AvatarPath = other.AvatarPath;
        }
        Community = other.Community;
        IsAnnouncement = other.IsAnnouncement;
        CommunityName = other.CommunityName;
        if (other.CommunityAvatarPath.Length > 0)
        {
            CommunityAvatarPath = other.CommunityAvatarPath;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        Changed(name);
        return true;
    }

    /// <summary>The theme changed: the ticks' grey is read again.</summary>
    public void ThemeChanged()
    {
        Changed(nameof(LastTickBrush));
    }

    private void Changed(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
