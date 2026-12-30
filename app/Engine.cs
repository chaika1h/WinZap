using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinZap;

/// <summary>
/// The WhatsApp engine (winzap_core.dll, written in Rust). Commands go in as
/// JSON and events come back as JSON, on the engine's own thread.
///
/// Native AOT ready: commands are JSON objects built as they are (no
/// reflection over anonymous types), and the engine calls back through a
/// plain function pointer (no delegate marshalled at run time).
/// </summary>
internal static unsafe class Engine
{
    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern int wz_start(byte[] dataDir, delegate* unmanaged[Cdecl]<IntPtr, nuint, void> callback);

    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern int wz_command(byte[] json);

    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wz_call_frames(delegate* unmanaged[Cdecl]<uint, void> callback);

    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wz_call_frame(uint number, byte* pixels, nuint length, out uint width, out uint height);

    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wz_call_watched(uint number, byte watched);

    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wz_camera_frame(byte* light, uint lightStride, byte* colours, uint coloursStride, uint width, uint height, uint age);

    [DllImport("winzap_core", CallingConvention = CallingConvention.Cdecl)]
    private static extern void wz_screen_frame(byte* pixels, uint stride, uint width, uint height);

    private static Action<JsonElement>? _onEvent;
    private static Action<uint>? _onCallFrame;

    /// <summary>
    /// Starts the engine. <paramref name="onEvent"/> runs on the engine's
    /// thread; the caller moves to the interface thread itself.
    /// </summary>
    public static void Start(string dataDir, Action<JsonElement> onEvent)
    {
        _onEvent = onEvent;
        int result = wz_start(Utf8(dataDir), &OnEvent);
        if (result != 0)
        {
            throw new InvalidOperationException($"The WhatsApp engine did not start (code {result}).");
        }
    }

    /// <summary>The newest messages a chat opens with, and how many more
    /// each scroll back loads: small pages, so a chat opens without reading
    /// hundreds of messages and their previews.</summary>
    public const int FirstPage = 80;
    public const int OlderPage = 60;

    public static void GetMessages(string chat, int limit = FirstPage) => Send(new JsonObject { ["cmd"] = "get_messages", ["chat"] = chat, ["limit"] = limit });

    /// <summary>The messages before <paramref name="before"/>, answered with an "older" event.</summary>
    public static void GetOlder(string chat, string before, int limit = OlderPage) =>
        Send(new JsonObject { ["cmd"] = "get_older", ["chat"] = chat, ["before"] = before, ["limit"] = limit });

    /// <summary>One of WhatsApp's own stickers, from its sticker store: its
    /// url, direct_path, media_key, file_sha256, file_enc_sha256 (base64),
    /// file_length, width, height and animated, sent as it is.</summary>
    public static void SendStoreSticker(string chat, JsonObject sticker, string? replyTo)
    {
        sticker["cmd"] = "send_store_sticker";
        sticker["chat"] = chat;
        sticker["reply_to"] = replyTo;
        Send(sticker);
    }

    /// <summary>A sticker from the web (GIPHY's WebP, saved at <paramref name="path"/>):
    /// the engine makes it WhatsApp's, then sends it.</summary>
    public static void SendWebSticker(string chat, string path, string? replyTo) =>
        Send(new JsonObject { ["cmd"] = "send_web_sticker", ["chat"] = chat, ["path"] = path, ["reply_to"] = replyTo });

    /// <summary>A custom sticker (still, animated, or sound sticker) from a WZSF
    /// RGBA frame-sequence file and an optional WAV clip.</summary>
    public static void SendCustomSticker(string chat, string framesPath, string? audioPath, string? replyTo) =>
        Send(new JsonObject
        {
            ["cmd"] = "send_custom_sticker",
            ["chat"] = chat,
            ["frames_path"] = framesPath,
            ["audio_path"] = audioPath,
            ["reply_to"] = replyTo,
        });

    /// <summary>A sticker or GIF from the chats, sent again.</summary>
    public static void SendAgain(string chat, string fromChat, string fromId, string? replyTo) =>
        Send(new JsonObject { ["cmd"] = "send_again", ["chat"] = chat, ["from_chat"] = fromChat, ["from_id"] = fromId, ["reply_to"] = replyTo });

    /// <summary>The stickers ("sticker") or GIFs ("gif") in the chats: a "kept" event.</summary>
    public static void GetKept(string kind) => Send(new JsonObject { ["cmd"] = "get_kept", ["kind"] = kind });

    public static void SendContacts(string chat, IEnumerable<string> contacts, string? replyTo) =>
        Send(new JsonObject { ["cmd"] = "send_contacts", ["chat"] = chat, ["contacts"] = List(contacts), ["reply_to"] = replyTo });

    public static void SendPoll(string chat, string question, IEnumerable<string> options, bool multiple) =>
        Send(new JsonObject { ["cmd"] = "send_poll", ["chat"] = chat, ["question"] = question, ["options"] = List(options), ["multiple"] = multiple });

    public static void SendEvent(JsonObject request) => Send(request);

    public static void SendLocation(string chat, double latitude, double longitude, string name, string address, string page, string map, string? replyTo = null) =>
        Send(new JsonObject
        {
            ["cmd"] = "send_location",
            ["chat"] = chat,
            ["latitude"] = latitude,
            ["longitude"] = longitude,
            ["name"] = name,
            ["address"] = address,
            ["url"] = page,
            ["thumb"] = map,
            ["reply_to"] = replyTo,
        });

    /// <summary>The map round a place, for <see cref="MapPicture"/>: a "map" event.</summary>
    /// <param name="id">Comes back with it.</param>
    public static void GetMap(int id, MapSpot spot, int zoom) =>
        Send(new JsonObject
        {
            ["cmd"] = "get_map",
            ["id"] = id,
            ["latitude"] = spot.Latitude,
            ["longitude"] = spot.Longitude,
            ["zoom"] = zoom,
            ["width"] = MapPicture.Wide,
            ["height"] = MapPicture.High,
        });

    /// <summary>The address a place's page says, <paramref name="link"/> being
    /// what was pasted: a "place_address" event, when it says one.</summary>
    /// <param name="name">What the link calls it, or "".</param>
    public static void GetPlaceAddress(int id, string link, string name) =>
        Send(new JsonObject { ["cmd"] = "get_place_address", ["id"] = id, ["url"] = link, ["name"] = name });

    /// <summary>The page on a map that came with a message's place: a "place"
    /// event, with <paramref name="where"/> it is again.</summary>
    public static void GetPlace(string chat, string id, string where) =>
        Send(new JsonObject { ["cmd"] = "get_place", ["chat"] = chat, ["id"] = id, ["at"] = where });

    /// <summary>A sticker's hash and whether it is a favourite: a "sticker_info" event.</summary>
    public static void GetStickerInfo(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_sticker_info", ["chat"] = chat, ["id"] = id });

    /// <summary>A sticker made a favourite here (or not), by its file's hash.</summary>
    public static void SetFavoriteSticker(string hash, bool on) => Send(new JsonObject { ["cmd"] = "set_favorite_sticker", ["hash"] = hash, ["on"] = on });

    /// <summary>Every emoji, by group: an "emoji" event.</summary>
    public static void GetEmoji() => Send(new JsonObject { ["cmd"] = "get_emoji" });

    /// <summary>The computer's time zone, for times the engine writes.</summary>
    public static void SetUtcOffset(int minutes) => Send(new JsonObject { ["cmd"] = "set_utc_offset", ["minutes"] = minutes });
    public static void SetSecurityNotices(bool on) => Send(new JsonObject { ["cmd"] = "set_security_notices", ["on"] = on });

    /// <summary>Whether video calls may use Cisco's OpenH264, which the engine
    /// downloads for them: how that goes comes as "video_codec" events.</summary>
    public static void SetVideoCodec(bool on) => Send(new JsonObject { ["cmd"] = "set_video_codec", ["on"] = on });

    /// <summary>The messages around <paramref name="id"/>, answered with an "around" event.</summary>
    public static void GetAround(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_around", ["chat"] = chat, ["id"] = id });

    /// <summary>The messages after <paramref name="after"/>, answered with a "newer" event.</summary>
    public static void GetNewer(string chat, string after, int limit = 200) =>
        Send(new JsonObject { ["cmd"] = "get_newer", ["chat"] = chat, ["after"] = after, ["limit"] = limit });

    /// <summary>An admin's change to a member: "remove", "promote" or "demote".</summary>
    public static void GroupMember(string chat, string member, string action) =>
        Send(new JsonObject { ["cmd"] = "group_member", ["chat"] = chat, ["member"] = member, ["action"] = action });

    /// <summary>The chat an id is known by here (a person's private id to
    /// their number's), as a "chat_resolved" event.</summary>
    public static void ResolveChat(string id) => Send(new JsonObject { ["cmd"] = "resolve_chat", ["id"] = id });

    /// <summary>What a group invite link (or code) leads to, as an "invite_info" event.</summary>
    public static void InviteInfo(string code) => Send(new JsonObject { ["cmd"] = "invite_info", ["code"] = code });

    /// <summary>Joins a group by its invite link (or code): a "group_joined" event.</summary>
    public static void JoinGroup(string code) => Send(new JsonObject { ["cmd"] = "join_group", ["code"] = code });

    public static void GetInviteLink(string chat, bool reset = false) => Send(new JsonObject { ["cmd"] = "get_invite_link", ["chat"] = chat, ["reset"] = reset });

    /// <summary>"announce", "locked", "admin_add", "approval", or "allow_admin_reports".</summary>
    public static void SetGroupSetting(string chat, string setting, bool on) =>
        Send(new JsonObject { ["cmd"] = "set_group_setting", ["chat"] = chat, ["setting"] = setting, ["on"] = on });

    public static void GetJoinRequests(string chat) => Send(new JsonObject { ["cmd"] = "get_join_requests", ["chat"] = chat });

    public static void ResolveJoinRequests(string chat, IEnumerable<string> members, bool approve) =>
        Send(new JsonObject { ["cmd"] = "resolve_join_requests", ["chat"] = chat, ["members"] = List(members), ["approve"] = approve });

    public static void SetGroupPicture(string chat, string? path) =>
        Send(new JsonObject { ["cmd"] = "set_group_picture", ["chat"] = chat, ["path"] = path });

    public static void ReportToAdmins(string chat, string id) =>
        Send(new JsonObject { ["cmd"] = "report_to_admins", ["chat"] = chat, ["id"] = id });

    /// <summary>A group's "name" or "description".</summary>
    public static void SetGroupText(string chat, string what, string text) =>
        Send(new JsonObject { ["cmd"] = "set_group_text", ["chat"] = chat, ["what"] = what, ["text"] = text });

    /// <summary>Our own tag in a group; empty removes it.</summary>
    public static void SetMemberLabel(string chat, string label) => Send(new JsonObject { ["cmd"] = "set_member_label", ["chat"] = chat, ["label"] = label });

    /// <summary>Sends a text; <paramref name="replyTo"/> is the id of the
    /// message in the same chat it answers, if any.</summary>
    /// <summary>Our message's new text, or its photo's, video's or
    /// document's new caption, as WhatsApp edits one: an "edited" event
    /// once WhatsApp has it.</summary>
    public static void EditMessage(string chat, string id, string text, IEnumerable<string> mentions) => Send(new JsonObject
    {
        ["cmd"] = "edit_message",
        ["chat"] = chat,
        ["id"] = id,
        ["text"] = text,
        ["mentions"] = List(mentions),
    });

    /// <summary>Our vote in a poll: the options picked (none takes it back).</summary>
    public static void VotePoll(string chat, string id, IEnumerable<string> options) => Send(new JsonObject
    {
        ["cmd"] = "vote_poll",
        ["chat"] = chat,
        ["id"] = id,
        ["options"] = List(options),
    });

    /// <summary>Our answer to an event: "going", "maybe" or "not_going".</summary>
    public static void AnswerEvent(string chat, string id, string answer) => Send(new JsonObject
    {
        ["cmd"] = "answer_event",
        ["chat"] = chat,
        ["id"] = id,
        ["answer"] = answer,
    });

    public static void SendText(string chat, string text, string? replyTo = null, string? quoteChat = null, IEnumerable<string>? mentions = null, JsonObject? preview = null) =>
        Send(new JsonObject { ["cmd"] = "send_text", ["chat"] = chat, ["text"] = text, ["reply_to"] = replyTo, ["quote_chat"] = quoteChat, ["mentions"] = List(mentions), ["preview"] = preview });

    /// <summary>A business's button pressed, or a row of its list picked:
    /// answered as WhatsApp answers it, quoting the message.</summary>
    /// <param name="card">The one of its cards it is on.</param>
    public static void PressButton(string chat, string id, string button, string text, uint index, uint? card = null) => Send(new JsonObject
    {
        ["cmd"] = "press_button",
        ["chat"] = chat,
        ["id"] = id,
        ["button"] = button,
        ["text"] = text,
        ["index"] = index,
        ["card"] = card,
    });

    /// <summary>What was ordered: answered with an "order" event (and an
    /// "order_picture" for each picture), or "order_failed".</summary>
    public static void GetOrder(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_order", ["chat"] = chat, ["id"] = id });

    /// <summary>A link typed in the message box: its page's preview, as a "link_preview" event.</summary>
    public static void PreviewLink(string url) => Send(new JsonObject { ["cmd"] = "preview_link", ["url"] = url });
    public static void MentionMembers(string chat) => Send(new JsonObject { ["cmd"] = "mention_members", ["chat"] = chat });

    /// <summary>The address book, as a "contacts" event.</summary>
    public static void GetContacts() => Send(new JsonObject { ["cmd"] = "get_contacts" });

    /// <summary>Who a username belongs to, as a "username_found" event; with
    /// the account's username key when it asked for one.</summary>
    public static void FindUsername(string username, string? key = null) =>
        Send(new JsonObject { ["cmd"] = "find_username", ["username"] = username, ["key"] = key });

    /// <summary>Whether a number has WhatsApp, as a "number_checked" event.</summary>
    public static void CheckNumber(string number) => Send(new JsonObject { ["cmd"] = "check_number", ["number"] = number });

    public static void CreateGroup(string name, IEnumerable<string> members) =>
        Send(new JsonObject { ["cmd"] = "create_group", ["name"] = name, ["members"] = List(members) });

    /// <summary>Photos that weren't read yet: a "pictures_to_read" event.</summary>
    public static void GetPicturesToRead(int most) => Send(new JsonObject { ["cmd"] = "get_pictures_to_read", ["most"] = most });

    /// <summary>What is written in a photo, for the search; nothing when nothing is.</summary>
    public static void PictureRead(string chat, string id, string text) =>
        Send(new JsonObject { ["cmd"] = "picture_read", ["chat"] = chat, ["id"] = id, ["text"] = text });

    public static void DeleteContact(string id) => Send(new JsonObject { ["cmd"] = "delete_contact", ["id"] = id });

    public static void SaveContact(string number, string firstName, string lastName) =>
        Send(new JsonObject { ["cmd"] = "save_contact", ["number"] = number, ["first_name"] = firstName, ["last_name"] = lastName });

    /// <summary>Starred messages from <paramref name="chat"/> (every chat when
    /// empty), as a "starred_messages" event.</summary>
    public static void GetStarred(string chat, bool locked = false) => Send(new JsonObject { ["cmd"] = "get_starred", ["chat"] = chat, ["locked"] = locked });

    /// <summary>A message's thread: answered with a "thread" event.</summary>
    public static void GetThread(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_thread", ["chat"] = chat, ["id"] = id });

    public static void Star(string chat, string id, bool starred) => Send(new JsonObject { ["cmd"] = "star", ["chat"] = chat, ["id"] = id, ["starred"] = starred });

    /// <summary>Pins a message for 1, 7 or 30 days; 0 unpins.</summary>
    public static void PinMessage(string chat, string id, uint days) => Send(new JsonObject { ["cmd"] = "pin_message", ["chat"] = chat, ["id"] = id, ["days"] = days });

    public static void DeleteMessage(string chat, string id, bool everyone) =>
        Send(new JsonObject { ["cmd"] = "delete_message", ["chat"] = chat, ["id"] = id, ["everyone"] = everyone });

    public static void GetPinnedMessage(string chat) => Send(new JsonObject { ["cmd"] = "get_pinned_message", ["chat"] = chat });

    /// <summary>Sends a copy of a message to other chats, as forwarded.</summary>
    public static void Forward(string chat, string id, IEnumerable<string> to, string? caption = null)
    {
        var cmd = new JsonObject { ["cmd"] = "forward", ["chat"] = chat, ["id"] = id, ["to"] = List(to) };
        if (caption is not null)
        {
            cmd["caption"] = caption;
        }
        Send(cmd);
    }

    public static void MarkRead(string chat) => Send(new JsonObject { ["cmd"] = "mark_read", ["chat"] = chat });
    public static void MarkPlayed(string chat, string id) => Send(new JsonObject { ["cmd"] = "mark_played", ["chat"] = chat, ["id"] = id });
    public static void VoiceAudio(string path) => Send(new JsonObject { ["cmd"] = "voice_audio", ["path"] = path });

    /// <summary>Asks for a photo's or sticker's picture; it comes back as a
    /// "media" event, or "media_failed".</summary>
    /// <summary>A message's file; <paramref name="auto"/> when it comes by
    /// itself (auto-download), not because it was clicked: the engine then
    /// doesn't try again one that failed this session.</summary>
    public static void GetMedia(string chat, string id, bool auto = false) => Send(new JsonObject { ["cmd"] = "get_media", ["chat"] = chat, ["id"] = id, ["auto"] = auto });

    /// <summary>Messages with <paramref name="query"/> in them, in one chat
    /// or (null) all; answered with a "search_results" event. The voice
    /// messages that say it are found here, where their transcripts are; the
    /// engine puts them among the others.</summary>
    public static void Search(
        string query,
        string? chat,
        int limit,
        List<string>? people = null,
        string? kind = null,
        string? sender = null,
        long? fromTs = null,
        long? toTs = null,
        bool locked = false,
        string? only = null)
    {
        var obj = new JsonObject
        {
            ["cmd"] = "search",
            ["query"] = query,
            ["chat"] = chat,
            ["limit"] = limit,
            ["people"] = List(people),
            ["spoken"] = new JsonArray(VoiceTranscriber.Find(query, chat)
                .Select(voice => (JsonNode)new JsonArray(voice.Chat, voice.Id)).ToArray()),
            ["locked"] = locked,
        };
        if (!string.IsNullOrEmpty(kind)) obj["kind"] = kind;
        if (!string.IsNullOrEmpty(sender)) obj["sender"] = sender;
        if (fromTs is long f) obj["from_ts"] = f;
        if (toTs is long t) obj["to_ts"] = t;
        if (!string.IsNullOrEmpty(only)) obj["only"] = only;
        Send(obj);
    }

    /// <summary>Marks a chat unread, as on the phone, or read.</summary>
    public static void MarkUnread(string chat, bool unread) => Send(new JsonObject { ["cmd"] = "mark_unread", ["chat"] = chat, ["unread"] = unread });

    public static void Block(string chat, bool blocked) => Send(new JsonObject { ["cmd"] = "block", ["chat"] = chat, ["blocked"] = blocked });

    public static void DeleteChat(string chat) => Send(new JsonObject { ["cmd"] = "delete_chat", ["chat"] = chat });

    public static void AddMembers(string chat, IEnumerable<string> members) =>
        Send(new JsonObject { ["cmd"] = "add_members", ["chat"] = chat, ["members"] = List(members) });

    public static void LeaveGroup(string chat) => Send(new JsonObject { ["cmd"] = "leave_group", ["chat"] = chat });

    public static void ClearChat(string chat, bool keepStarred) => Send(new JsonObject { ["cmd"] = "clear_chat", ["chat"] = chat, ["keep_starred"] = keepStarred });

    /// <summary>Mutes for <paramref name="hours"/>, or for ever when null.</summary>
    public static void MuteFor(string chat, int? hours) => Send(new JsonObject { ["cmd"] = "mute_for", ["chat"] = chat, ["hours"] = hours });

    /// <summary>Every message of a chat, as an "export" event.</summary>
    public static void ExportChat(string chat) => Send(new JsonObject { ["cmd"] = "export_chat", ["chat"] = chat });

    /// <summary>A tab of a chat's media, docs and links ("media", "docs",
    /// "links"), those before a message (its time and id) when paging back.</summary>
    public static void GetChatMedia(string chat, string tab, (long Ts, string Id)? before, int limit) =>
        Send(new JsonObject { ["cmd"] = "get_chat_media", ["chat"] = chat, ["tab"] = tab, ["before"] = before?.Ts, ["before_id"] = before?.Id, ["limit"] = limit });

    /// <summary>Asks the phone for messages older than the oldest here.</summary>
    public static void FetchHistory(string chat) => Send(new JsonObject { ["cmd"] = "fetch_history", ["chat"] = chat });

    /// <summary>Reacts to a message; an empty emoji takes ours back.</summary>
    public static void React(string chat, string id, string emoji) => Send(new JsonObject { ["cmd"] = "react", ["chat"] = chat, ["id"] = id, ["emoji"] = emoji });

    /// <summary>Asks for the small preview WhatsApp keeps beside a photo or
    /// video that came without one; it comes back as a "thumb" event.</summary>
    public static void GetThumb(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_thumb", ["chat"] = chat, ["id"] = id });

    /// <summary>A sound sticker's sound, downloaded if it isn't yet: a
    /// sticker_sound or sticker_sound_failed event.</summary>
    public static void GetStickerSound(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_sticker_sound", ["chat"] = chat, ["id"] = id });

    /// <summary>Our name, about and picture (a file, or null to remove
    /// it); each answered with a "profile_saved" event.</summary>
    public static void SetName(string name) => Send(new JsonObject { ["cmd"] = "set_name", ["name"] = name });

    /// <summary>Our about: emoji and text, for <paramref name="seconds"/> or
    /// (null) until changed; both empty clears it.</summary>
    public static void SetAbout(string text, string emoji, long? seconds) =>
        Send(new JsonObject { ["cmd"] = "set_about", ["text"] = text, ["emoji"] = emoji, ["seconds"] = seconds });

    public static void SetPicture(string? path) => Send(new JsonObject { ["cmd"] = "set_picture", ["path"] = path });

    /// <summary>Who sees what, as a "privacy" event.</summary>
    public static void GetPrivacy() => Send(new JsonObject { ["cmd"] = "get_privacy" });

    public static void SetPrivacy(string category, string value) => Send(new JsonObject { ["cmd"] = "set_privacy", ["category"] = category, ["value"] = value });

    /// <summary>The blocked contacts, as a "blocked_people" event.</summary>
    public static void GetBlocked() => Send(new JsonObject { ["cmd"] = "get_blocked" });

    /// <summary>Who a "My contacts except…" setting leaves out, as a "privacy_list" event.</summary>
    public static void GetPrivacyList(string category) => Send(new JsonObject { ["cmd"] = "get_privacy_list", ["category"] = category });

    /// <summary>The digits to compare with somebody, as a "security_code" event.</summary>
    public static void GetSecurityCode(string chat) => Send(new JsonObject { ["cmd"] = "get_security_code", ["chat"] = chat });

    public static void SetPrivacyExcept(string category, string dhash, List<string> add, List<string> remove) =>
        Send(new JsonObject { ["cmd"] = "set_privacy_except", ["category"] = category, ["dhash"] = dhash, ["add"] = List(add), ["remove"] = List(remove) });

    public static void SetDefaultTimer(int seconds) => Send(new JsonObject { ["cmd"] = "set_default_timer", ["seconds"] = seconds });

    public static void SetLinkPreviewsOff(bool off) => Send(new JsonObject { ["cmd"] = "set_link_previews_off", ["off"] = off });

    public static void Logout() => Send(new JsonObject { ["cmd"] = "logout" });

    public static void GetAvatar(string id) => Send(new JsonObject { ["cmd"] = "get_avatar", ["id"] = id });

    /// <summary>A profile picture at full size, as a "full_picture" event.</summary>
    /// <summary>The first message of a chat on or after a time, as a
    /// "message_at" event.</summary>
    /// <summary>The pictures and files of some a search in a chat found: a
    /// "found_media" event.</summary>
    public static void GetFoundMedia(string chat, IEnumerable<string> ids) =>
        Send(new JsonObject { ["cmd"] = "get_found_media", ["chat"] = chat, ["ids"] = List(ids) });

    /// <summary>How many messages a chat has between each two of these times:
    /// a "day_counts" event.</summary>
    public static void GetDayCounts(string chat, IEnumerable<long> times) =>
        Send(new JsonObject { ["cmd"] = "get_day_counts", ["chat"] = chat, ["times"] = new JsonArray(times.Select(time => (JsonNode)time).ToArray()) });

    public static void MessageAt(string chat, long ts) => Send(new JsonObject { ["cmd"] = "message_at", ["chat"] = chat, ["ts"] = ts });

    /// <summary>Tells a chat we're "typing", "recording" a voice message, or
    /// stopped (empty).</summary>
    public static void SendTyping(string chat, string state) => Send(new JsonObject { ["cmd"] = "send_typing", ["chat"] = chat, ["state"] = state });

    /// <summary>Disappearing messages in a chat: seconds each lasts, 0 off;
    /// answered with a "disappearing" event.</summary>
    public static void SetDisappearing(string chat, uint seconds) => Send(new JsonObject { ["cmd"] = "set_disappearing", ["chat"] = chat, ["seconds"] = seconds });

    public static void GetFullPicture(string id) => Send(new JsonObject { ["cmd"] = "get_full_picture", ["id"] = id });

    /// <summary>Keep in chat: the message stays though the chat's disappear.</summary>
    public static void KeepMessage(string chat, string id, bool kept) => Send(new JsonObject { ["cmd"] = "keep_message", ["chat"] = chat, ["id"] = id, ["kept"] = kept });

    /// <summary>Reports a message, or the chat when <paramref name="id"/> is null.</summary>
    public static void Report(string chat, string? id) => Send(new JsonObject { ["cmd"] = "report", ["chat"] = chat, ["id"] = id });
    public static void LockChat(string chat, bool locked) => Send(new JsonObject { ["cmd"] = "lock_chat", ["chat"] = chat, ["locked"] = locked });
    public static void ArchiveChat(string chat, bool archived) => Send(new JsonObject { ["cmd"] = "archive_chat", ["chat"] = chat, ["archived"] = archived });

    public static void MuteChat(string chat, bool muted) => Send(new JsonObject { ["cmd"] = "mute_chat", ["chat"] = chat, ["muted"] = muted });

    public static void GetCalls() => Send(new JsonObject { ["cmd"] = "get_calls" });

    /// <summary>A sound device for a call, as Settings keeps it (Windows'
    /// id; empty for the default).</summary>
    private static JsonObject Device(string id) => new() { ["id"] = id };

    /// <summary>Calls a person: "call_state" events while it lasts. A
    /// <paramref name="video"/> call begins with our camera on.</summary>
    public static void StartCall(string chat, bool video, string mic, string speaker) =>
        Send(new JsonObject { ["cmd"] = "start_call", ["chat"] = chat, ["video"] = video, ["mic"] = Device(mic), ["speaker"] = Device(speaker) });

    /// <summary>Calls a group: everyone in it rings, or those in
    /// <paramref name="members"/> when picked.</summary>
    public static void StartGroupCall(string group, IEnumerable<string> members, bool video, string mic, string speaker) =>
        Send(new JsonObject { ["cmd"] = "start_group_call", ["chat"] = group, ["members"] = List(members), ["video"] = video, ["mic"] = Device(mic), ["speaker"] = Device(speaker) });

    /// <summary>Adds people to the group call under way.</summary>
    public static void InviteToCall(IEnumerable<string> people) => Send(new JsonObject { ["cmd"] = "invite_to_call", ["people"] = List(people) });

    /// <summary>Rings again one of the group call's people who didn't answer, or left.</summary>
    public static void RingAgain(string person) => Send(new JsonObject { ["cmd"] = "ring_again", ["person"] = person });

    /// <summary>Answers a call ringing here (a "call_incoming" event's id); a
    /// video call's with our camera on, or off.</summary>
    public static void AcceptCall(string id, string mic, string speaker, bool muted = false, bool camera = false) =>
        Send(new JsonObject { ["cmd"] = "accept_call", ["id"] = id, ["muted"] = muted, ["camera"] = camera, ["mic"] = Device(mic), ["speaker"] = Device(speaker) });

    public static void DeclineCall(string id) => Send(new JsonObject { ["cmd"] = "decline_call", ["id"] = id });

    /// <summary>Hangs up the call under way, or gives up calling.</summary>
    public static void EndCall() => Send(new JsonObject { ["cmd"] = "end_call" });

    public static void MuteCall(bool muted) => Send(new JsonObject { ["cmd"] = "mute_call", ["muted"] = muted });

    /// <summary>Our camera in the call under way, on or off: its frames go by
    /// <see cref="CameraFrame"/>. In a voice call, on asks for video.</summary>
    public static void CallCamera(bool on) => Send(new JsonObject { ["cmd"] = "call_camera", ["on"] = on });

    /// <summary>Our screen in the video call under way, in place of our
    /// camera, or no longer: its frames go by <see cref="ScreenFrame"/>.</summary>
    public static void CallScreen(bool on) => Send(new JsonObject { ["cmd"] = "call_screen", ["on"] = on });

    /// <summary>They ask for video in a voice call: yes, with our camera on
    /// or off, or not now.</summary>
    public static void AnswerVideo(bool accept, bool camera) => Send(new JsonObject { ["cmd"] = "answer_video", ["accept"] = accept, ["camera"] = camera });

    public static void CallReaction(string emoji) => Send(new JsonObject { ["cmd"] = "call_reaction", ["emoji"] = emoji });

    public static void CallRaiseHand(bool raised) => Send(new JsonObject { ["cmd"] = "call_raise_hand", ["raised"] = raised });

    public static void CallAdmit(string user) => Send(new JsonObject { ["cmd"] = "call_admit", ["user"] = user });

    public static void CallDeny(string user) => Send(new JsonObject { ["cmd"] = "call_deny", ["user"] = user });

    public static void CallApproval(bool enabled) => Send(new JsonObject { ["cmd"] = "call_approval", ["enabled"] = enabled });

    /// <summary>A new call link ("audio" or "video"): a "call_link" event.</summary>
    public static void CreateCallLink(string media) => Send(new JsonObject { ["cmd"] = "create_call_link", ["media"] = media });

    /// <summary>Joins a voice call link's call: "call_state" events while it lasts.</summary>
    public static void JoinCallLink(string url, string media, bool approval, string mic, string speaker) =>
        Send(new JsonObject { ["cmd"] = "join_call_link", ["url"] = url, ["media"] = media, ["approval"] = approval, ["mic"] = Device(mic), ["speaker"] = Device(speaker) });

    /// <summary>Moves the call under way to another microphone or speaker.</summary>
    public static void SetCallDevices(string mic, string speaker) =>
        Send(new JsonObject { ["cmd"] = "set_call_devices", ["mic"] = Device(mic), ["speaker"] = Device(speaker) });

    public static void GetCommunities() => Send(new JsonObject { ["cmd"] = "get_communities" });

    /// <summary>A community's page and info: a "community" event (what was
    /// kept), then again with the server's answer.</summary>
    public static void GetCommunity(string community) => Send(new JsonObject { ["cmd"] = "get_community", ["community"] = community });

    /// <summary>One of a community's groups before joining it: a "community_group_preview" event.</summary>
    public static void CommunityGroupPreview(string community, string group) =>
        Send(new JsonObject { ["cmd"] = "community_group_preview", ["community"] = community, ["group"] = group });

    /// <summary>Joins one of a community's groups: a "community_group_joined" event.</summary>
    public static void JoinCommunityGroup(string community, string group) =>
        Send(new JsonObject { ["cmd"] = "join_community_group", ["community"] = community, ["group"] = group });

    /// <summary>Makes a community: a "community_created" event.</summary>
    public static void CreateCommunity(string name, string description) =>
        Send(new JsonObject { ["cmd"] = "create_community", ["name"] = name, ["description"] = description });

    /// <summary>A new group in a community: a "community_group_joined" event.</summary>
    public static void CreateCommunityGroup(string community, string name) =>
        Send(new JsonObject { ["cmd"] = "create_community_group", ["community"] = community, ["name"] = name });

    /// <summary>Adds groups we run to a community.</summary>
    public static void LinkCommunityGroups(string community, IEnumerable<string> groups) =>
        Send(new JsonObject { ["cmd"] = "link_community_groups", ["community"] = community, ["groups"] = new JsonArray(groups.Select(group => (JsonNode)group).ToArray()) });

    /// <summary>Leaves a community and its groups: a "community_left" event.</summary>
    public static void ExitCommunity(string community) => Send(new JsonObject { ["cmd"] = "exit_community", ["community"] = community });

    /// <summary>The Media window's: one tab from every chat, the locked ones
    /// too when <paramref name="locked"/>, a page at a time.</summary>
    public static void GetAllMedia(string tab, string kind, int skip, int limit, string order, string query, bool locked) => Send(new JsonObject
    {
        ["cmd"] = "get_all_media",
        ["tab"] = tab,
        ["kind"] = kind,
        ["skip"] = skip,
        ["limit"] = limit,
        ["order"] = order,
        ["query"] = query,
        ["locked"] = locked,
    });

    /// <summary>One of ours that couldn't be sent, once more.</summary>
    public static void Resend(string id) => Send(new JsonObject { ["cmd"] = "resend", ["id"] = id });

    public static void GetProfile() => Send(new JsonObject { ["cmd"] = "get_profile" });

    /// <summary>The line under a chat's name: "chat_info" and "presence" events.</summary>
    public static void GetChatInfo(string chat) => Send(new JsonObject { ["cmd"] = "get_chat_info", ["chat"] = chat });

    /// <summary>A photo or file to send; the object carries "cmd": "send_media".</summary>
    public static void SendMedia(JsonObject request) => Send(request);

    public static void PinChat(string chat, bool pinned) => Send(new JsonObject { ["cmd"] = "pin_chat", ["chat"] = chat, ["pinned"] = pinned });

    /// <summary>A new chat list, as "+ New list" on the phone.</summary>
    public static void CreateList(string name) => Send(new JsonObject { ["cmd"] = "create_list", ["name"] = name });

    public static void RenameList(string list, string name) => Send(new JsonObject { ["cmd"] = "rename_list", ["list"] = list, ["name"] = name });

    /// <summary>Takes a list away, on the phone too; the chats in it stay.</summary>
    public static void DeleteList(string list) => Send(new JsonObject { ["cmd"] = "delete_list", ["list"] = list });

    public static void SetListChat(string list, string chat, bool on) => Send(new JsonObject { ["cmd"] = "set_list_chat", ["list"] = list, ["chat"] = chat, ["on"] = on });

    /// <summary>The chat-info pane's content: "chat_details" events.</summary>
    public static void GetChatDetails(string chat) => Send(new JsonObject { ["cmd"] = "get_chat_details", ["chat"] = chat });

    /// <summary>Whether the user is looking at WinZap: online on WhatsApp only then.</summary>
    public static void SetOnline(bool online) => Send(new JsonObject { ["cmd"] = "set_online", ["online"] = online });

    /// <summary>The window is out of sight: the chat list comes less often
    /// and the engine gives back the memory it can.</summary>
    public static void SetBackground(bool on) => Send(new JsonObject { ["cmd"] = "set_background", ["on"] = on });

    /// <summary>Who got and read one of our messages: a "message_info" event.</summary>
    public static void GetMessageInfo(string chat, string id) => Send(new JsonObject { ["cmd"] = "get_message_info", ["chat"] = chat, ["id"] = id });

    /// <summary>Computes database and per-chat cached media usage: a "storage_stats" event.</summary>
    public static void GetStorageStats(bool locked = false) => Send(new JsonObject { ["cmd"] = "get_storage_stats", ["locked"] = locked });

    /// <summary>Removes downloaded media files on disk (for one chat or all, optionally older than N days)
    /// while keeping message records intact.</summary>
    /// <param name="id">One message's file alone.</param>
    public static void ClearMediaCache(string? chat = null, uint? olderThanDays = null, string? id = null, bool locked = false)
    {
        var obj = new JsonObject { ["cmd"] = "clear_media_cache", ["locked"] = locked };
        if (chat is not null)
        {
            obj["chat"] = chat;
        }
        if (olderThanDays is uint days)
        {
            obj["older_than_days"] = days;
        }
        if (id is not null)
        {
            obj["id"] = id;
        }
        Send(obj);
    }

    /// <summary>Checkpoints WAL and compacts SQLite archive database (VACUUM).</summary>
    public static void VacuumDatabase(bool locked = false) => Send(new JsonObject { ["cmd"] = "vacuum_database", ["locked"] = locked });

    /// <summary>Exports a password-protected portable `.wzbak` archive backup: emits "backup_result".</summary>
    /// <param name="made">Those WinZap made by itself before this one, when it
    /// does so again: all but the last few are deleted for it.</param>
    public static void ExportBackup(string path, string password, List<string>? made = null) => Send(new JsonObject
    {
        ["cmd"] = "export_backup",
        ["path"] = path,
        ["password"] = password,
        ["made"] = made is null ? null : new JsonArray(made.Select(one => (JsonNode)one).ToArray()),
    });

    /// <summary>Decrypts and merges a password-protected `.wzbak` archive backup: emits "backup_result".</summary>
    public static void ImportBackup(string path, string password) => Send(new JsonObject
    {
        ["cmd"] = "import_backup",
        ["path"] = path,
        ["password"] = password,
    });

    /// <summary>System is entering sleep: pause WhatsApp cleanly so reconnect backoff stays at zero.</summary>
    public static void Suspend() => Send(new JsonObject { ["cmd"] = "suspend" });

    /// <summary>Wake from sleep, network recovery, or foreground focus while disconnected:
    /// cancel any pending backoff delay (and drop stale sockets when <paramref name="force"/>).</summary>
    public static void Reconnect(bool force = false) => Send(new JsonObject { ["cmd"] = "reconnect", ["force"] = force });

    /// <summary>Not linked: a code to type on the phone with this number
    /// (digits, its country's first). It comes as "link_code", or why there
    /// is none as "link_code_failed".</summary>
    public static void LinkByPhone(string number) => Send(new JsonObject { ["cmd"] = "link_by_phone", ["number"] = number });

    /// <summary>Back to the code to scan.</summary>
    public static void LinkByCode() => Send(new JsonObject { ["cmd"] = "link_by_code" });

    /// <summary>No code came: from the start again.</summary>
    public static void LinkAgain() => Send(new JsonObject { ["cmd"] = "link_again" });

    private static long _lastSendErrorTick;

    private static void Send(JsonObject command)
    {
        int rc = wz_command(Utf8(command.ToJsonString()));
        if (rc != 0)
        {
            long now = Environment.TickCount64;
            if (now - _lastSendErrorTick >= 5000)
            {
                _lastSendErrorTick = now;
                string name = command["cmd"]?.GetValue<string>() ?? "unknown";
                CrashLog.WriteMessage("sending engine command", $"cmd={name} failed with code {rc}");
            }
        }
    }

    /// <summary>A list of ids or words, as a JSON array (empty for none).</summary>
    private static JsonArray List(IEnumerable<string>? items) =>
        new((items ?? []).Select(item => (JsonNode?)item).ToArray());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(IntPtr json, nuint length)
    {
        try
        {
            // Read where the engine holds it, copied once into the element
            // handed out: by way of a string, an opened chat's or the chat
            // list's hundreds of kilobytes were copied out four times over.
            var reader = new Utf8JsonReader(new ReadOnlySpan<byte>((void*)json, checked((int)length)));
            _onEvent?.Invoke(JsonElement.ParseValue(ref reader));
        }
        catch (Exception error)
        {
            // An exception must never travel back into the engine.
            CrashLog.Write("receiving an engine event", error);
        }
    }

    /// <summary>Follows a video call's pictures: <paramref name="onFrame"/> is
    /// told of each new frame, by its picture's number, on the thread that
    /// decoded it.</summary>
    public static void FollowCallFrames(Action<uint> onFrame)
    {
        _onCallFrame = onFrame;
        wz_call_frames(&OnCallFrame);
    }

    /// <summary>No longer followed, unless the next call's window follows by
    /// now (one stays a moment after its call ends).</summary>
    public static void LeaveCallFrames(Action<uint> onFrame) =>
        Interlocked.CompareExchange(ref _onCallFrame, null, onFrame);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnCallFrame(uint number)
    {
        try
        {
            _onCallFrame?.Invoke(number);
        }
        catch (Exception error)
        {
            CrashLog.Write("receiving a call's frame", error);
        }
    }

    /// <summary>The newest frame of a picture: its size (0 with none), and its
    /// pixels (BGRA) in <paramref name="pixels"/> when that is just their size.</summary>
    public static (int Width, int Height) CallFrame(uint number, Span<byte> pixels)
    {
        fixed (byte* at = pixels)
        {
            wz_call_frame(number, at, (nuint)pixels.Length, out uint width, out uint height);
            return ((int)width, (int)height);
        }
    }

    /// <summary>Whether a video call's pictures are looked at: when they
    /// aren't (a minimized window), they aren't decoded either.</summary>
    public static void WatchCall(bool watched) => WatchPicture(0, watched);

    /// <summary>The same for one of them: a group's window may have no room
    /// for all.</summary>
    public static void WatchPicture(uint number, bool watched) => wz_call_watched(number, (byte)(watched ? 1 : 0));

    /// <summary>A new frame of our own camera (NV12: its light, then its
    /// colours), copied before this returns; any thread may give one.</summary>
    /// <param name="age">How long ago it was taken.</param>
    public static void CameraFrame(byte* light, int lightStride, byte* colours, int coloursStride, int width, int height, TimeSpan age) =>
        wz_camera_frame(light, (uint)lightStride, colours, (uint)coloursStride, (uint)width, (uint)height, (uint)age.TotalMicroseconds);

    /// <summary>A new frame of our screen, shared in a video call (BGRA), or
    /// the last one again; copied before this returns, on any thread.</summary>
    public static void ScreenFrame(byte* pixels, int stride, int width, int height) =>
        wz_screen_frame(pixels, (uint)stride, (uint)width, (uint)height);

    /// <summary>UTF-8 with the terminating zero the engine expects.</summary>
    private static byte[] Utf8(string text)
    {
        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, 0, text.Length, bytes, 0);
        return bytes;
    }
}
