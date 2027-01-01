//! The engine thread: WhatsApp events and interface commands, one at a time.

mod about;
mod actions;
mod all_media;
mod business;
mod call_audio;
mod call_camera;
mod call_health;
mod call_offers;
mod call_record;
mod call_socket;
mod call_talk;
mod call_upgrade;
mod call_video;
mod calling;
mod chat_menu;
mod common;
mod communities;
mod compose;
mod content;
#[cfg(feature = "demo")]
mod demo;
mod favorites;
mod group_admin;
mod group_sound;
mod history;
mod history_parts;
mod link_preview;
mod linking;
mod maps;
mod media;
mod outbox;
mod people;
mod phone_copies;
mod phone_history;
mod polls;
mod previews;
mod privacy;
mod reactions;
mod save_first;
mod search;
mod sections;
mod security;
mod settings;
mod shop;
mod sticker_again;
mod sticker_sound;
mod sticker_twins;
mod voice;

use std::collections::{BTreeMap, HashMap, HashSet, VecDeque};
use std::path::PathBuf;
use std::sync::Arc;
use std::time::{Duration, Instant};

use serde::{Deserialize, Serialize};
use tokio::sync::{Semaphore, mpsc};
use whatsapp_rust::Jid;
use whatsapp_rust::bot::{Bot, BotBuilderError, BotHandle};
use whatsapp_rust::client::Client;
use whatsapp_rust::download::DownloadLimits;
use whatsapp_rust::types::events as wa_events;
use whatsapp_rust::types::message::{EditAttribute, MessageInfo};
use whatsapp_rust::types::presence::ReceiptType;
use whatsapp_rust::wacore::proto_helpers::{MessageBuilderExt, MessageExt};
use whatsapp_rust::wacore::store::DevicePropsOverride;
use whatsapp_rust::wacore_binary::jid::JidExt;
use whatsapp_rust::waproto::protobuf::Message as _;
use whatsapp_rust::waproto::whatsapp as wa;

use crate::store::{
    Call, Chat, DELIVERED, Group, Label, List, Message, Original, PollTally, READ,
    Receipt, Replier, SENT, Store,
};
use actions::Deleter;
use content::*;
use media::*;
use phone_copies::Unhashed;
use sections::{MediaRequest, STATUS_CHAT};

/// What the interface asks for.
#[derive(Debug, Deserialize)]
#[serde(tag = "cmd", rename_all = "snake_case")]
pub enum Command {
    GetMessages {
        chat: String,
        #[serde(default = "default_limit")]
        limit: u32,
    },
    SendText {
        chat: String,
        text: String,
        /// The id of the message this one answers.
        #[serde(default)]
        reply_to: Option<String>,
        /// The chat `reply_to` is in, when not this one: a private reply to
        /// a message from a group.
        #[serde(default)]
        quote_chat: Option<String>,
        /// Who the text mentions ("@" and their number in it), as WhatsApp
        /// lists them beside it.
        #[serde(default)]
        mentions: Vec<String>,
        /// Its link's preview, as shown above the message box.
        #[serde(default)]
        preview: Option<link_preview::SentPreview>,
    },
    /// A business's button pressed, or a row of its list picked (`button`
    /// is its id): answered as WhatsApp answers it, quoting message `id`.
    PressButton {
        chat: String,
        id: String,
        button: String,
        text: String,
        #[serde(default)]
        index: u32,
        /// The one of its cards it was on.
        #[serde(default)]
        card: Option<u32>,
    },
    /// An order's lines, from WhatsApp: answered with an `order` event (and
    /// an `order_picture` for each picture), or `order_failed`.
    GetOrder {
        chat: String,
        id: String,
    },
    /// A link typed in the message box: its page's preview, as a
    /// `link_preview` event.
    PreviewLink {
        url: String,
    },
    /// A group's members to mention, for the "@" list as a message is
    /// typed: a `mention_members` event.
    MentionMembers {
        chat: String,
    },
    /// The address book, for starting a chat or a group: answered with a
    /// `contacts` event.
    GetContacts,
    /// Whether a phone number (digits, with the country code) uses
    /// Who a username ("@handle" or "handle") belongs to, with the
    /// account's username key when it asked for one: answered with a
    /// `username_found` event.
    FindUsername {
        username: String,
        #[serde(default)]
        key: Option<String>,
    },
    /// WhatsApp: answered with a `number_checked` event.
    CheckNumber {
        number: String,
    },
    /// Makes a group with these people.
    CreateGroup {
        name: String,
        members: Vec<String>,
    },
    /// Saves a contact to the phone's address book.
    SaveContact {
        number: String,
        first_name: String,
        last_name: String,
    },
    /// Some photos whose text wasn't read yet, the newest: answered with a
    /// `pictures_to_read` event.
    GetPicturesToRead {
        most: u32,
    },
    /// What is written in a photo, nothing when nothing is.
    PictureRead {
        chat: String,
        id: String,
        text: String,
    },
    /// Deletes a contact from the phone's address book.
    DeleteContact {
        id: String,
    },
    /// A message's thread (what it answers and what answers it): answered
    /// with a `thread` event.
    GetThread {
        chat: String,
        id: String,
    },
    /// Starred messages, from `chat` (every chat when empty): answered
    /// with a `starred_messages` event.
    GetStarred {
        #[serde(default)]
        chat: String,
        #[serde(default)]
        locked: bool,
    },
    /// Stars or unstars a message.
    Star {
        chat: String,
        id: String,
        starred: bool,
    },
    /// Pins a message at the top of its chat for `days` (1, 7 or 30);
    /// 0 unpins it.
    PinMessage {
        chat: String,
        id: String,
        days: u32,
    },
    /// One of ours that couldn't be sent, once more.
    Resend {
        id: String,
    },
    /// Deletes a message here (and on our other devices), or for everyone.
    DeleteMessage {
        chat: String,
        id: String,
        everyone: bool,
    },
    /// The message pinned in a chat: answered with a `pinned_message` event.
    GetPinnedMessage {
        chat: String,
    },
    /// Sends a copy of a message to other chats, marked as forwarded.
    Forward {
        chat: String,
        id: String,
        to: Vec<String>,
        #[serde(default)]
        caption: Option<String>,
    },
    MarkRead {
        chat: String,
    },
    /// A voice message was played here: "played" to who sent it (and to
    /// our other devices), as WhatsApp's blue microphone. Ours count only in
    /// the chat with ourselves.
    MarkPlayed {
        chat: String,
        id: String,
    },
    /// A photo or sticker came on screen: send its picture as a `media`
    /// event, downloading it first if needed. `auto` when nobody clicked
    /// for it (auto-download): one that failed is not tried again this
    /// session.
    GetMedia {
        chat: String,
        id: String,
        #[serde(default)]
        auto: bool,
    },
    /// The messages before one already shown, for scrolling back:
    /// answered with an `older` event.
    GetOlder {
        chat: String,
        before: String,
        #[serde(default = "default_limit")]
        limit: u32,
    },
    /// Messages with `query` in them, in one chat or all: answered with a
    /// `search_results` event.
    Search {
        query: String,
        chat: Option<String>,
        #[serde(default = "default_limit")]
        limit: u32,
        /// Contacts found by name, for the groups shared with them.
        #[serde(default)]
        people: Vec<String>,
        /// Voice messages (chat, id) whose transcripts, which the app keeps,
        /// have `query` in them.
        #[serde(default)]
        spoken: Vec<(String, String)>,
        #[serde(default)]
        kind: Option<String>,
        #[serde(default)]
        sender: Option<String>,
        #[serde(default)]
        from_ts: Option<i64>,
        #[serde(default)]
        to_ts: Option<i64>,
        #[serde(default)]
        locked: bool,
        #[serde(default)]
        only: Option<crate::store::Only>,
    },
    /// The messages around one (for a jump to it from a search, a quote,
    /// the calendar): answered with an `around` event.
    GetAround {
        chat: String,
        id: String,
    },
    /// The messages after one already shown, for scrolling down a chat
    /// opened at an older message: answered with a `newer` event.
    GetNewer {
        chat: String,
        after: String,
        #[serde(default = "default_limit")]
        limit: u32,
    },
    /// An admin's change to one member: `remove`, `promote` or `demote`.
    GroupMember {
        chat: String,
        member: String,
        action: String,
    },
    /// The chat a WhatsApp id is known by here (a person's private id, as
    /// Windows' resume from the phone names them, to their number's chat):
    /// a `chat_resolved` event.
    ResolveChat {
        id: String,
    },
    /// What a group invite link (or its code) leads to, without joining:
    /// an `invite_info` event.
    InviteInfo {
        code: String,
    },
    /// Joins a group by its invite link (or code): a `group_joined` event.
    JoinGroup {
        code: String,
    },
    /// A group's invite link (a new one with `reset`): an `invite_link` event.
    GetInviteLink {
        chat: String,
        #[serde(default)]
        reset: bool,
    },
    /// A group setting: `announce`, `locked`, `admin_add`, `approval`, or `allow_admin_reports`.
    SetGroupSetting {
        chat: String,
        setting: String,
        on: bool,
    },
    /// Pending requests to join a group (for admins): a `join_requests` event.
    GetJoinRequests {
        chat: String,
    },
    /// Approves or rejects pending group join requests.
    ResolveJoinRequests {
        chat: String,
        members: Vec<String>,
        approve: bool,
    },
    /// Sets or removes a group's profile picture.
    SetGroupPicture {
        chat: String,
        path: Option<String>,
    },
    /// Reports a group message to the group's admins.
    ReportToAdmins {
        chat: String,
        id: String,
    },
    /// A group's `name` or `description`.
    SetGroupText {
        chat: String,
        what: String,
        #[serde(default)]
        text: String,
    },
    /// Our own tag in a group; empty removes it.
    SetMemberLabel {
        chat: String,
        #[serde(default)]
        label: String,
    },
    /// One of WhatsApp's own stickers (its sticker store), sent as it is:
    /// the file is on WhatsApp's servers already. The hashes and key in
    /// base64, as the store gives them.
    SendStoreSticker {
        chat: String,
        url: String,
        direct_path: String,
        media_key: String,
        file_sha256: String,
        file_enc_sha256: String,
        #[serde(default)]
        file_length: u64,
        #[serde(default)]
        width: u32,
        #[serde(default)]
        height: u32,
        #[serde(default)]
        animated: bool,
        #[serde(default)]
        reply_to: Option<String>,
    },
    /// A sticker from the web (GIPHY's): a WebP file, made WhatsApp's.
    SendWebSticker {
        chat: String,
        path: String,
        #[serde(default)]
        reply_to: Option<String>,
    },
    /// A custom sticker (still, animated, or sound sticker) from a `WZSF`
    /// RGBA frame-sequence file and an optional WAV audio clip.
    SendCustomSticker {
        chat: String,
        frames_path: String,
        #[serde(default)]
        audio_path: Option<String>,
        #[serde(default)]
        reply_to: Option<String>,
    },
    /// A sticker or GIF from the chats, sent again.
    SendAgain {
        chat: String,
        from_chat: String,
        from_id: String,
        #[serde(default)]
        reply_to: Option<String>,
    },
    /// The stickers (`kind` "sticker") or GIFs ("gif") in the chats: a
    /// `kept` event.
    GetKept {
        kind: String,
    },
    /// Contact cards, by their ids.
    SendContacts {
        chat: String,
        contacts: Vec<String>,
        #[serde(default)]
        reply_to: Option<String>,
    },
    SendPoll {
        chat: String,
        question: String,
        options: Vec<String>,
        #[serde(default)]
        multiple: bool,
    },
    SendEvent(compose::EventRequest),
    SendLocation(compose::LocationRequest),
    /// Every emoji, for the emoji panel: an `emoji` event.
    GetEmoji,
    /// A sticker's hash and whether it is a favourite: a `sticker_info` event.
    GetStickerInfo {
        chat: String,
        id: String,
    },
    /// A sticker made a favourite here (or not), by its file's hash.
    SetFavoriteSticker {
        hash: String,
        on: bool,
    },
    /// The computer's time zone, as minutes ahead of UTC: times written
    /// into messages (an event's) are local.
    SetUtcOffset {
        minutes: i32,
    },
    /// WhatsApp's "Show security notifications on this computer".
    SetSecurityNotices {
        on: bool,
    },
    /// Whether video calls may use Cisco's OpenH264, which is fetched for them
    /// (`crate::h264`): without it calls have voice only.
    SetVideoCodec {
        on: bool,
    },
    /// Tells the chat we are typing ("typing"), recording a voice message
    /// ("recording"), or stopped (empty), as WhatsApp shows the others.
    SendTyping {
        chat: String,
        #[serde(default)]
        state: String,
    },
    /// Disappearing messages for a chat: seconds each lasts, 0 for off.
    SetDisappearing {
        chat: String,
        seconds: u32,
    },
    /// The pictures and files of messages a search in a chat found, asked
    /// for as their rows come on screen: a `found_media` event.
    GetFoundMedia {
        chat: String,
        ids: Vec<String>,
    },
    /// The map round a place that is about to be sent: a `map` event.
    GetMap(maps::MapRequest),
    /// The address of one whose link was pasted, called `name` there: a
    /// `place_address` event, with `id` again.
    GetPlaceAddress {
        id: u32,
        url: String,
        name: String,
    },
    /// The page on a map that came with a message's place, clicked now: a
    /// `place` event, with `at`, where it is, as it was given.
    GetPlace {
        chat: String,
        id: String,
        at: String,
    },
    /// How many messages a chat has between each two of these times (a
    /// month's days, as the computer's clock has them): a `day_counts` event.
    GetDayCounts {
        chat: String,
        times: Vec<i64>,
    },
    /// The first message of a chat at or after a time (seconds): a
    /// `message_at` event.
    MessageAt {
        chat: String,
        ts: i64,
    },
    /// A voice message to play: made into plain WAV beside it (once), for
    /// playing faster; a `voice_audio` event says where.
    VoiceAudio {
        path: String,
    },
    /// Marks a chat unread (as on the phone), or read again.
    MarkUnread {
        chat: String,
        unread: bool,
    },
    /// Blocks or unblocks a person.
    Block {
        chat: String,
        blocked: bool,
    },
    /// Deletes a chat, here and on the phone.
    DeleteChat {
        chat: String,
    },
    /// Adds people to a group.
    AddMembers {
        chat: String,
        members: Vec<String>,
    },
    LeaveGroup {
        chat: String,
    },
    /// Clears a chat's messages, here and on the phone.
    ClearChat {
        chat: String,
        keep_starred: bool,
    },
    /// Mutes for `hours`, or for ever when none.
    MuteFor {
        chat: String,
        hours: Option<u32>,
    },
    /// Every message of a chat, for saving it as text: answered with an
    /// `export` event.
    ExportChat {
        chat: String,
    },
    /// One tab of a chat's "Media, links and docs" (`media`, `docs`,
    /// `links`), before a time when paging back: answered with a
    /// `chat_media` event.
    GetChatMedia {
        chat: String,
        tab: String,
        #[serde(default)]
        before: Option<i64>,
        /// The message of that time to go on after: an album's have the same.
        #[serde(default)]
        before_id: Option<String>,
        #[serde(default = "default_limit")]
        limit: u32,
    },
    /// Our name, as others see it when we aren't in their contacts.
    SetName {
        name: String,
    },
    /// Our about.
    /// Our about: an emoji and text, lasting `seconds` (none: until
    /// changed). Both empty clears it.
    SetAbout {
        text: String,
        #[serde(default)]
        emoji: String,
        #[serde(default)]
        seconds: Option<u64>,
    },
    /// Our profile picture, from a JPEG file (WhatsApp wants it square);
    /// none removes it.
    SetPicture {
        path: Option<String>,
    },
    /// Who sees what of us: answered with a `privacy` event.
    GetPrivacy,
    SetPrivacy {
        category: String,
        value: String,
    },
    /// The people we blocked: answered with a `blocked_people` event.
    GetBlocked,
    /// Who a "My contacts except…" setting leaves out: answered with a
    /// `privacy_list` event.
    GetPrivacyList {
        category: String,
    },
    /// The digits to compare with somebody: answered with a `security_code`
    /// event.
    GetSecurityCode {
        chat: String,
    },
    /// "My contacts except…", with people added to and removed from those
    /// left out; `dhash` is the list's hash from `privacy_list`.
    SetPrivacyExcept {
        category: String,
        #[serde(default)]
        dhash: String,
        #[serde(default)]
        add: Vec<String>,
        #[serde(default)]
        remove: Vec<String>,
    },
    /// New chats start with disappearing messages after this many seconds
    /// (0: off).
    SetDefaultTimer {
        seconds: u32,
    },
    /// The account's "Turn off link previews".
    SetLinkPreviewsOff {
        off: bool,
    },
    /// Asks the phone for the messages before the oldest one here, as
    /// WhatsApp does scrolling back: they come as history, then a
    /// `history_arrived` event.
    FetchHistory {
        chat: String,
    },
    /// Reacts to a message; an empty emoji takes our reaction back.
    React {
        chat: String,
        id: String,
        emoji: String,
    },
    /// A photo or video without a preview: the small picture WhatsApp keeps
    /// on its servers beside the file, answered with a `thumb` event.
    GetThumb {
        chat: String,
        id: String,
    },
    /// A sound sticker's sound, downloaded if it isn't yet: answered with a
    /// `sticker_sound` or `sticker_sound_failed` event.
    GetStickerSound {
        chat: String,
        id: String,
    },
    /// A chat's or person's profile picture: answered with an `avatar` event.
    GetAvatar {
        id: String,
    },
    /// A profile picture at full size, to look at: a `full_picture` event.
    GetFullPicture {
        id: String,
    },
    ArchiveChat {
        chat: String,
        archived: bool,
    },
    /// Keeps a message in a chat whose messages disappear, or lets it go
    /// again; a `kept_in_chat` event.
    KeepMessage {
        chat: String,
        id: String,
        kept: bool,
    },
    /// Reports a message (`id`), or a chat by its newest message from
    /// someone else, to WhatsApp; a notice once it has it.
    Report {
        chat: String,
        #[serde(default)]
        id: Option<String>,
    },
    /// Locks a chat (kept out of the list, under Locked chats) or unlocks
    /// it, on the phone too.
    LockChat {
        chat: String,
        locked: bool,
    },
    MuteChat {
        chat: String,
        muted: bool,
    },
    GetCalls,
    /// Calls a person, on the microphone and speaker picked in Settings:
    /// `call_state` events while it lasts. A `video` call's camera is on.
    StartCall {
        chat: String,
        #[serde(default)]
        video: bool,
        #[serde(default)]
        mic: call_audio::Wanted,
        #[serde(default)]
        speaker: call_audio::Wanted,
    },
    /// Calls a group: its members, or those in `members` when picked.
    /// `call_state` events while it lasts, with its people. A `video` call's
    /// camera is on.
    StartGroupCall {
        chat: String,
        #[serde(default)]
        members: Vec<String>,
        #[serde(default)]
        video: bool,
        #[serde(default)]
        mic: call_audio::Wanted,
        #[serde(default)]
        speaker: call_audio::Wanted,
    },
    /// Adds people to the group call under way.
    InviteToCall {
        people: Vec<String>,
    },
    /// Rings again one of the group call's people who didn't answer, or left.
    RingAgain {
        person: String,
    },
    /// Answers a call ringing here (a `call_incoming` event's id); a video
    /// call's with our `camera` on, or off.
    AcceptCall {
        id: String,
        #[serde(default)]
        muted: bool,
        #[serde(default)]
        camera: bool,
        #[serde(default)]
        mic: call_audio::Wanted,
        #[serde(default)]
        speaker: call_audio::Wanted,
    },
    DeclineCall {
        id: String,
    },
    /// Hangs up the call under way, or gives up calling.
    EndCall,
    MuteCall {
        muted: bool,
    },
    /// Our camera in the call under way: its frames are given with
    /// `wz_camera_frame`. A `camera_failed` notice when they can't be sent.
    /// In a voice call, on asks for video: a notice says how it went, unless
    /// they agree (`video_declined`, `video_unanswered`, `video_failed`).
    CallCamera {
        on: bool,
    },
    /// Our screen in the video call under way, in place of our camera: its
    /// frames are given with `wz_screen_frame`. Off, nothing of us is seen
    /// till the camera is on. A `screen_failed` notice when they can't be
    /// sent.
    CallScreen {
        on: bool,
    },
    /// The other side asks for video (`asks` is `theirs`): yes, with our
    /// camera on or off, or not now. A `video_withdrawn` notice when they
    /// no longer do.
    AnswerVideo {
        accept: bool,
        #[serde(default)]
        camera: bool,
    },
    /// Sends an emoji reaction during a group call.
    CallReaction {
        emoji: String,
    },
    /// Raises or lowers our hand during a group call.
    CallRaiseHand {
        raised: bool,
    },
    /// Admits a user waiting in a call-link lobby.
    CallAdmit {
        user: String,
    },
    /// Denies a user waiting in a call-link lobby.
    CallDeny {
        user: String,
    },
    /// Turns "Require approval to join" on or off for a call-link call.
    CallApproval {
        enabled: bool,
    },
    /// A new call link, `audio` or `video`: a `call_link` event.
    CreateCallLink {
        media: String,
    },
    /// Joins a call link's call, a video one with our `camera` on or off,
    /// asking people without WhatsApp to wait for approval when `approval`.
    JoinCallLink {
        url: String,
        media: String,
        #[serde(default)]
        camera: bool,
        #[serde(default)]
        approval: bool,
        #[serde(default)]
        mic: call_audio::Wanted,
        #[serde(default)]
        speaker: call_audio::Wanted,
    },
    /// Moves the call under way to another microphone or speaker.
    SetCallDevices {
        #[serde(default)]
        mic: call_audio::Wanted,
        #[serde(default)]
        speaker: call_audio::Wanted,
    },
    GetCommunities,
    /// A community's page and info: a `community` event at once (what was
    /// kept), and again with the server's answer.
    GetCommunity {
        community: String,
    },
    /// One of a community's groups before joining it: a
    /// `community_group_preview` event.
    CommunityGroupPreview {
        community: String,
        group: String,
    },
    /// Joins one of a community's groups: a `community_group_joined` event.
    JoinCommunityGroup {
        community: String,
        group: String,
    },
    /// Makes a community: a `community_created` event.
    CreateCommunity {
        name: String,
        #[serde(default)]
        description: String,
    },
    /// A new group in a community: a `community_group_joined` event.
    CreateCommunityGroup {
        community: String,
        name: String,
    },
    /// Adds groups we run to a community.
    LinkCommunityGroups {
        community: String,
        groups: Vec<String>,
    },
    /// Leaves a community and its groups: a `community_left` event.
    ExitCommunity {
        community: String,
    },
    /// Our vote in a poll: the options picked (none takes it back); a
    /// `poll_votes` event once WhatsApp has it.
    VotePoll {
        chat: String,
        id: String,
        #[serde(default)]
        options: Vec<String>,
    },
    /// Our answer to an event: "going", "maybe" or "not_going"; a
    /// `poll_votes` event (its answers, counted) once WhatsApp has it.
    AnswerEvent {
        chat: String,
        id: String,
        answer: String,
    },
    /// Our message's new text, or its photo's, video's or document's new
    /// caption, as WhatsApp lets one be changed (for 15 minutes): an
    /// `edited` event once WhatsApp has it.
    EditMessage {
        chat: String,
        id: String,
        text: String,
        #[serde(default)]
        mentions: Vec<String>,
    },
    /// The Media window: one tab (`media`, `docs`, `links`) from every
    /// chat, `limit` of them after the first `skip`, in `order` (`newest`,
    /// `oldest`, `largest`), only those of `kind` (`photo`, `video`; `pdf`,
    /// `word`, `excel`; empty for all of the tab), whose sender, chat,
    /// caption, text or file name has `query` in it: an `all_media` event.
    GetAllMedia {
        tab: String,
        #[serde(default)]
        kind: String,
        #[serde(default)]
        skip: u32,
        #[serde(default = "default_limit")]
        limit: u32,
        #[serde(default)]
        order: String,
        #[serde(default)]
        query: String,
        /// The locked chats' too: they are open.
        #[serde(default)]
        locked: bool,
    },
    GetProfile,
    /// Who got and read one of our messages: a `message_info` event.
    GetMessageInfo {
        chat: String,
        id: String,
    },
    /// The line under an open chat's name: a `chat_info` event, and for a
    /// person, `presence` events while it is open.
    GetChatInfo {
        chat: String,
    },
    /// Everything the chat-info pane shows: a `chat_details` event, sent
    /// again once the server's part (members, about) arrives.
    GetChatDetails {
        chat: String,
    },
    PinChat {
        chat: String,
        pinned: bool,
    },
    /// A new chat list, as "+ New list" on the phone.
    CreateList {
        name: String,
    },
    /// Another name for a list the user made.
    RenameList {
        list: String,
        name: String,
    },
    /// Takes a list away; the chats in it stay.
    DeleteList {
        list: String,
    },
    /// Puts a chat in a list, or takes it out.
    SetListChat {
        list: String,
        chat: String,
        on: bool,
    },
    /// Sends a photo or a file, prepared by the interface: for a photo,
    /// the picture (already resized), its size and a small preview.
    SendMedia(sections::MediaRequest),
    /// Whether the user is looking at WinZap: WhatsApp shows them online
    /// only then, and keeps notifying the phone otherwise.
    SetOnline {
        online: bool,
    },
    /// WinZap's window is hidden (in the tray, or minimized a while):
    /// notifications and read state still come, the chat list less often,
    /// and the archive's memory cache is given back.
    SetBackground {
        on: bool,
    },
    /// Computes local database and per-chat cached media usage: emits `storage_stats`.
    GetStorageStats {
        #[serde(default)]
        locked: bool,
    },
    /// Removes downloaded media files on disk (for one chat or all, optionally older than N days;
    /// or one message's, by its chat and id)
    /// while keeping message records intact: emits updated `storage_stats`.
    ClearMediaCache {
        #[serde(default)]
        chat: Option<String>,
        #[serde(default)]
        older_than_days: Option<u32>,
        #[serde(default)]
        id: Option<String>,
        #[serde(default)]
        locked: bool,
    },
    /// Checkpoints WAL and compacts SQLite archive database (`VACUUM`): emits updated `storage_stats`.
    VacuumDatabase {
        #[serde(default)]
        locked: bool,
    },
    /// Exports an encrypted, password-protected `.wzbak` archive snapshot to `path`: emits `backup_result`.
    ExportBackup {
        path: String,
        password: String,
        /// WinZap makes it by itself: the ones it made so before, the oldest
        /// first. All but the last few of them are deleted after this one.
        #[serde(default)]
        made: Option<Vec<String>>,
    },
    /// Decrypts and merges a password-protected `.wzbak` archive backup from `path`: emits `backup_result`.
    ImportBackup {
        path: String,
        password: String,
    },
    /// System is entering sleep/hibernate: pause the session cleanly so it does
    /// not climb Fibonacci reconnect backoff while offline.
    Suspend,
    /// System woke from sleep, network came back online, or the user focused
    /// WinZap while disconnected: cancel any backoff sleep (and drop stale
    /// half-open sockets when `force` is true) so it reconnects immediately.
    Reconnect {
        #[serde(default)]
        force: bool,
    },
    /// Not linked yet: a code to type on the phone with this number (digits,
    /// its country's first), instead of the one to scan.
    LinkByPhone { number: String },
    /// Back to the code to scan; the one to type is of no use any more.
    LinkByCode {},
    /// Not linked, and no code came: from the start again.
    LinkAgain {},
    Logout,
}

fn default_limit() -> u32 {
    200
}

/// What the interface is told.
#[derive(Debug, Serialize)]
#[serde(tag = "type", rename_all = "snake_case")]
enum Event<'a> {
    /// `state`: connecting, pairing, connected, disconnected, logged_out, failed.
    Status {
        state: &'a str,
        detail: &'a str,
    },
    /// The code to type on the phone, and for how long it is good.
    LinkCode { code: &'a str, seconds: u64 },
    /// There is none, or it is no good any more. `why`: offline, refused,
    /// number (not one), expired.
    LinkCodeFailed { why: &'a str },
    /// The pairing code as a square picture: `size` squares a side, `modules`
    /// one character a square, row by row, `1` dark.
    Qr {
        size: usize,
        modules: String,
    },
    Me {
        id: String,
        name: String,
    },
    Chats {
        chats: Vec<Chat>,
        /// The user's own chat lists, for the filters above the chat list.
        lists: Vec<List>,
    },
    Messages {
        chat: &'a str,
        messages: Vec<Message>,
        /// The phone has none older than the archive's: no use asking it.
        start: bool,
    },
    /// One new message, already in the archive.
    Message {
        message: &'a Message,
    },
    Error {
        text: &'a str,
    },
    /// A message's picture is saved at `path`.
    Media {
        chat: &'a str,
        id: &'a str,
        path: &'a str,
        #[serde(skip_serializing_if = "str::is_empty")]
        thumb_path: &'a str,
    },
    /// Messages from before the ones shown; `more` says if there are
    /// older ones still.
    Older {
        chat: &'a str,
        messages: Vec<Message>,
        more: bool,
    },
    /// The messages around `id`, oldest first, and whether there are older
    /// and newer ones beyond them; none when the message is not here.
    Around {
        chat: &'a str,
        id: &'a str,
        messages: Vec<Message>,
        older: bool,
        newer: bool,
    },
    /// Someone's receipt (delivered, read, played or opened) was kept for a
    /// message of ours: its info, when shown, is asked again.
    Receipt {
        chat: &'a str,
        id: &'a str,
    },
    /// A message's thread (`id` asked about, `root` its first message),
    /// oldest first; `partial` when the first answers a message not kept.
    Thread {
        chat: &'a str,
        id: &'a str,
        root: &'a str,
        partial: bool,
        messages: Vec<Message>,
    },
    /// Messages after the ones shown; `more` says if there are newer still.
    Newer {
        chat: &'a str,
        messages: Vec<Message>,
        more: bool,
    },
    /// A group's invite link; `reset` when it is a new one.
    InviteLink {
        chat: &'a str,
        link: &'a str,
        reset: bool,
    },
    /// What an invite link leads to: the group (`id` empty and `error` set
    /// when the link is no good), and whether we are in it already.
    InviteInfo {
        code: &'a str,
        id: &'a str,
        name: &'a str,
        description: &'a str,
        size: u32,
        member: bool,
        error: &'a str,
    },
    /// The chat an id asked about is known by here (`asked` itself when
    /// no other is known).
    ChatResolved {
        asked: &'a str,
        id: &'a str,
    },
    /// Joined a group by its link; `pending` while an admin is to approve.
    GroupJoined {
        id: &'a str,
        pending: bool,
    },
    /// Something done, to say so briefly ("Member tag saved").
    Notice {
        text: &'a str,
    },
    /// The stickers or GIFs in the chats, newest first.
    Kept {
        kind: &'a str,
        items: &'a [compose::Kept],
    },
    /// A sticker in a chat: its file's hash, and whether it is a favourite.
    StickerInfo {
        chat: &'a str,
        id: &'a str,
        hash: &'a str,
        favorite: bool,
    },
    /// Every emoji, by group.
    Emoji {
        groups: &'a [compose::EmojiGroup],
    },
    /// The pictures and files of some a search in a chat found.
    FoundMedia {
        chat: &'a str,
        items: Vec<Message>,
    },
    /// A map's pieces, or none when it couldn't be had whole.
    Map {
        id: u32,
        pieces: Vec<maps::MapPiece>,
    },
    /// What a place's page calls it, and its address.
    PlaceAddress {
        id: u32,
        name: &'a str,
        address: &'a str,
    },
    /// The page of a message's place, whatever its sender wrote there; empty
    /// without one.
    Place {
        url: &'a str,
        at: &'a str,
    },
    /// How many messages a chat has on each day asked about, from the one
    /// that starts at `from`.
    DayCounts {
        chat: &'a str,
        from: i64,
        counts: Vec<u32>,
        /// When the first message here was sent; 0 with none.
        first: i64,
    },
    /// Where a day starts in a chat (from the search's calendar); an empty
    /// id: the chat has no messages here.
    MessageAt {
        chat: &'a str,
        id: &'a str,
    },
    /// The WAV of a voice message; empty when it couldn't be made.
    VoiceAudio {
        path: &'a str,
        wav: &'a str,
    },
    /// What a search found, newest first, and what it was asked with: the
    /// same words with another filter are another search.
    SearchResults {
        query: &'a str,
        chat: Option<&'a str>,
        kind: Option<&'a str>,
        sender: Option<&'a str>,
        from_ts: Option<i64>,
        only: Option<crate::store::Only>,
        hits: Vec<search::SearchHit>,
        common: Vec<common::SharedGroup>,
    },
    Contacts {
        contacts: Vec<people::ContactEntry>,
    },
    /// `id` is the chat to open; none when the number has no WhatsApp.
    NumberChecked {
        number: &'a str,
        id: Option<String>,
    },
    /// A link's preview for the message box: its page's title (empty when
    /// it gave nothing), description, site, address for itself, whether it
    /// is a video's, and its picture as it came (base64).
    LinkPreview {
        url: &'a str,
        title: &'a str,
        description: &'a str,
        site: &'a str,
        canonical: &'a str,
        video: bool,
        image: &'a str,
    },
    /// Who a username belongs to (`id`), none when nobody; or that the
    /// account needs its username key to be found.
    UsernameFound {
        username: &'a str,
        id: Option<String>,
        key_required: bool,
    },
    GroupCreated {
        id: &'a str,
    },
    /// Starred messages, newest first, as a chat shows them, from `chat`
    /// (every chat when empty), with the names of the chats they are in.
    StarredMessages {
        chat: &'a str,
        messages: Vec<Message>,
        chat_names: HashMap<String, String>,
    },
    /// A message was deleted for everyone; `text` is what it shows now.
    Revoked {
        chat: &'a str,
        id: &'a str,
        text: &'a str,
    },
    /// A chat was deleted or cleared; `left`, what there still is in it that
    /// somebody says something in (the app keeps the words of those).
    Emptied {
        chat: &'a str,
        left: Vec<String>,
    },
    /// A message of ours couldn't be sent, or is being sent again.
    Going {
        chat: &'a str,
        id: &'a str,
        failed: bool,
    },
    /// A message was deleted here.
    Deleted {
        chat: &'a str,
        id: &'a str,
    },
    Starred {
        chat: &'a str,
        id: &'a str,
        starred: bool,
    },
    /// Disappearing messages whose time was up: gone from the chat.
    Expired {
        chat: &'a str,
        ids: &'a [String],
    },
    /// A message kept in its chat (Keep in chat), or let go again.
    KeptInChat {
        chat: &'a str,
        id: &'a str,
        kept: bool,
    },
    /// The message pinned at the top of a chat; none when unpinned.
    PinnedMessage {
        chat: &'a str,
        message: Option<Box<Message>>,
    },
    Export {
        chat: &'a str,
        name: String,
        messages: Vec<Message>,
    },
    ChatMedia {
        chat: &'a str,
        tab: &'a str,
        items: Vec<Message>,
        /// There are older ones still.
        more: bool,
        /// How many media, documents and links the chat has.
        counts: (u32, u32, u32),
        /// How many of its messages are starred, for the info pane that
        /// shows both.
        starred: u32,
        /// Whether this was a page further back.
        paged: bool,
    },
    /// Who sees what of us: category (last, online, profile, status,
    /// groupadd, readreceipts, calladd) to value (all, contacts, none...).
    Privacy {
        settings: Vec<(String, String)>,
    },
    BlockedPeople {
        people: Vec<settings::BlockedPerson>,
    },
    /// Who a "My contacts except…" setting leaves out.
    PrivacyList {
        category: &'a str,
        dhash: &'a str,
        people: Vec<people::ContactEntry>,
        /// False when WhatsApp couldn't be asked: nobody isn't who it is.
        read: bool,
    },
    /// A chat's security code: sixty digits, or empty and why not
    /// ("offline", "business" for one Meta answers for, "failed").
    SecurityCode {
        chat: &'a str,
        code: &'a str,
        why: &'a str,
    },
    /// Somebody's code isn't the one it was: one on screen is asked for again.
    SecurityCodeChanged {
        chat: &'a str,
    },
    /// A profile change went through (or not): the profile is sent again.
    ProfileSaved {
        what: &'a str,
    },
    /// A profile picture at full size; an empty path: none to show.
    FullPicture {
        id: &'a str,
        path: &'a str,
    },
    /// How far the chat history sent at linking has come, in percent;
    /// `stage` is `bootstrap` (the chats and their latest messages, sent
    /// first), `recent` or `full`.
    SyncProgress {
        percent: u32,
        stage: &'static str,
    },
    /// A group's members, for the "@" list: saved contacts by their name,
    /// then others by the name they chose ("~Name"), then numbers.
    MentionMembers {
        chat: &'a str,
        members: Vec<MentionMember>,
    },
    /// Whether we are an admin of a group: only admins add members.
    GroupRole {
        chat: &'a str,
        admin: bool,
    },
    /// The phone was asked for older messages; `asked` is false when it
    /// could not be (not connected, nothing to start from).
    HistoryRequested {
        chat: &'a str,
        asked: bool,
    },
    /// History arrived with messages for these chats, and what it has for
    /// `asked`, the chat the phone was asked about (empty when it came by
    /// itself): `start` says there is nothing older.
    HistoryArrived {
        chats: Vec<String>,
        #[serde(skip_serializing_if = "String::is_empty")]
        asked: String,
        start: bool,
    },
    /// The reactions to a message changed: all of them, oldest first.
    Reactions {
        chat: &'a str,
        id: &'a str,
        reactions: Vec<crate::store::Reaction>,
    },
    /// The small preview of a photo or video, as base64 JPEG.
    Thumb {
        chat: &'a str,
        id: &'a str,
        thumb: String,
    },
    /// No preview to be had for it: none kept on the server, or not got
    /// from there. A gallery tile then shows the photo itself.
    ThumbFailed {
        chat: &'a str,
        id: &'a str,
    },
    /// A sound sticker's sound, downloaded: the file to play.
    StickerSound {
        chat: &'a str,
        id: &'a str,
        path: &'a str,
    },
    /// A sound sticker's sound couldn't be had: gone from WhatsApp's servers,
    /// or not downloaded (offline, after a few tries).
    StickerSoundFailed {
        chat: &'a str,
        id: &'a str,
    },
    /// Messages missed while away came from the phone, for these chats:
    /// an open one is loaded again, to show them in place.
    MissedArrived {
        chats: &'a [String],
    },
    /// Voice messages we listened to (here or on another of our devices):
    /// WhatsApp marks them blue.
    Heard {
        chat: &'a str,
        ids: &'a [String],
    },
    /// The picture could not be downloaded; the preview stays. `why`:
    /// `gone` (not on WhatsApp's servers, nor on the phone), `phone` (not on
    /// the servers, and the phone didn't answer), `sealed` (not on the
    /// servers, and the phone's copy can't be opened here), `offline` (no
    /// connection, or the server failed), `too_large`, or `missing` (nothing
    /// here to download it with).
    MediaFailed {
        chat: &'a str,
        id: &'a str,
        why: &'a str,
    },
    /// An order's lines, asked for with `get_order`.
    Order {
        chat: &'a str,
        id: &'a str,
        lines: &'a [shop::OrderLine],
        total: Option<&'a shop::Money>,
    },
    /// The picture of one of them (JPEG, base64), after them.
    OrderPicture {
        chat: &'a str,
        id: &'a str,
        line: usize,
        picture: &'a str,
    },
    /// Why they didn't come: `offline`, `gone` (the message doesn't say
    /// which order it is) or `failed`.
    OrderFailed {
        chat: &'a str,
        id: &'a str,
        why: &'a str,
    },
    /// How much of one of our photos, videos or files has uploaded (0–99).
    Uploading {
        chat: &'a str,
        id: &'a str,
        percent: u8,
    },
    /// How much of a photo, video, audio or file has downloaded (0–99).
    Downloading {
        chat: &'a str,
        id: &'a str,
        percent: u8,
    },
    /// One of our messages was delivered (2) or read (3).
    Tick {
        chat: &'a str,
        id: &'a str,
        status: u8,
    },
    /// A picture for a chat or person; an empty path: none.
    Avatar {
        id: &'a str,
        path: &'a str,
    },
    /// `written`: when we last wrote to those whose calls we missed lately,
    /// if that was after the call: they were answered that way.
    Calls {
        calls: Vec<Call>,
        written: BTreeMap<String, i64>,
    },
    /// A call ringing here: its window shows, to answer or decline.
    CallIncoming {
        id: &'a str,
        /// The person calling, or the group a group call is in.
        peer: &'a str,
        name: String,
        video: bool,
        group: bool,
        /// Who calls (a group call's caller), by name.
        caller: String,
        /// True when the chat/caller is muted on the phone: show silently without ringtone.
        silenced: bool,
    },
    /// The call under way (or one that rang here) changed: see
    /// [`calling::CallState`].
    CallState(calling::CallState<'a>),
    /// A new call link (`url` empty and `error` said when none came).
    CallLink {
        url: &'a str,
        media: &'a str,
        error: &'a str,
    },
    /// Something to tell during a call: `mic_silent`, `audio_silent`,
    /// `audio_stalled`, `waiting_room_failed`, or what came of video (`video_off`:
    /// there is none, as OpenH264 is turned off).
    CallNotice {
        id: &'a str,
        notice: &'a str,
    },
    /// How it stands with what video calls need, Cisco's OpenH264: `off`,
    /// `getting`, `ready`, or `failed` (it is tried again).
    VideoCodec {
        state: &'a str,
    },
    /// Live loudness levels (0..=100) for microphone and speaker during a call.
    CallLevels {
        id: &'a str,
        mic: u8,
        speaker: u8,
    },
    /// Who of a group's call speaks now, by chat id, and whether we do (our
    /// microphone hears it, muted or not).
    CallSpeaking {
        id: &'a str,
        us: bool,
        people: Vec<String>,
    },
    /// Someone reacted with an emoji during a group call.
    CallReaction {
        id: &'a str,
        participant: &'a str,
        name: String,
        emoji: &'a str,
        removed: bool,
    },
    /// Someone raised or lowered their hand during a group call.
    CallHandRaised {
        id: &'a str,
        participant: &'a str,
        name: String,
        raised: bool,
    },
    /// Call-link waiting-room state and pending users.
    CallWaitingRoom {
        id: &'a str,
        enabled: bool,
        is_admin: bool,
        users: Vec<calling::WaitingPerson>,
    },
    /// Pending join requests for a group (for admins).
    JoinRequests {
        chat: &'a str,
        requests: Vec<group_admin::JoinRequestEntry>,
    },
    /// Every group we are in, communities and their groups included.
    Communities {
        groups: Vec<Group>,
        /// Every group known to be in a community, ours or not (left, say),
        /// with the community and its name.
        links: &'a [communities::CommunityLink],
    },
    /// A community's page and info.
    Community {
        community: &'a communities::CommunityView,
    },
    /// One of a community's groups, before joining it (`error` when it
    /// couldn't be loaded).
    CommunityGroupPreview {
        community: &'a str,
        group: &'a str,
        name: &'a str,
        description: &'a str,
        created: i64,
        size: u32,
        /// A few of its members, whose pictures it shows.
        faces: &'a [String],
        error: &'a str,
    },
    /// In one of a community's groups now; `pending` while an admin is to
    /// approve.
    CommunityGroupJoined {
        community: &'a str,
        group: &'a str,
        pending: bool,
    },
    CommunityCreated {
        community: &'a str,
        /// As it was asked for.
        name: &'a str,
    },
    CommunityLeft {
        community: &'a str,
    },
    /// A poll's count changed: who picked each option now.
    PollVotes {
        chat: &'a str,
        id: &'a str,
        votes: &'a [PollTally],
    },
    /// A message's text or caption changed: the message as it is now.
    Edited {
        chat: &'a str,
        id: &'a str,
        message: Box<Message>,
    },
    AllMedia {
        tab: &'a str,
        kind: &'a str,
        order: &'a str,
        query: &'a str,
        /// Where this page starts: 0 for a fresh list.
        skip: u32,
        items: Vec<all_media::MediaEntry>,
        /// There are more after these.
        more: bool,
    },
    Profile {
        id: &'a str,
        name: &'a str,
        about: &'a str,
        /// The newer about's emoji, and when it ends (0: it stays).
        about_emoji: &'a str,
        about_until: i64,
        /// Our username, without the "@"; empty when we have none.
        username: &'a str,
    },
    /// What people in an info pane say about themselves: a person's own,
    /// or a group's members', by the number part of each id.
    Abouts {
        chat: &'a str,
        abouts: &'a HashMap<String, String>,
    },
    /// The groups a person and we are both in, for their contact info.
    CommonGroups {
        chat: &'a str,
        groups: &'a [common::CommonGroup],
    },
    /// A group's members' tags, by member: shown by their names.
    MemberLabels {
        chat: &'a str,
        labels: &'a HashMap<String, String>,
    },
    /// Who got and read one of our messages; in a group, every member, with
    /// status 0 for those it has not reached.
    MessageInfo {
        chat: &'a str,
        id: &'a str,
        is_group: bool,
        people: Vec<Receipt>,
    },
    /// The chat-info pane's content.
    ChatDetails {
        details: &'a sections::Details,
    },
    /// Everything this computer knows of a chat's info has been sent (its
    /// details, groups in common, abouts): the pane can show, whole. What
    /// the server says follows only if it changed.
    DetailsReady {
        chat: &'a str,
        /// The server's info is still to come, with nothing kept to show.
        details: bool,
        /// A person's about is still to come, never fetched before.
        about: bool,
    },
    /// The line under a group's name: who is in it, and how many besides
    /// us (none: nobody to call, so no call button, as WhatsApp's).
    ChatInfo {
        chat: &'a str,
        subtitle: &'a str,
        others: usize,
    },
    /// Someone typing or recording a voice message in a chat (`state`
    /// "typing", "recording", or empty when they stopped); in a group, `who`
    /// their first name and `sender` their id (their picture by the dots).
    Typing {
        chat: &'a str,
        who: &'a str,
        sender: &'a str,
        state: &'a str,
    },
    /// A chat's disappearing messages changed: seconds each lasts, 0 off.
    Disappearing {
        chat: &'a str,
        seconds: u32,
    },
    /// A person is online, or when they were last seen (seconds since
    /// 1970; none when they hide it).
    Presence {
        id: &'a str,
        online: bool,
        last_seen: Option<i64>,
    },
    /// One of our other devices (the phone, mostly) read a chat or sent a
    /// message in it: its notification here has done its job. `at` is when,
    /// if it shows the phone in use just now; 0 when it doesn't (caught up
    /// after being offline, or a read synced from the chat list).
    Elsewhere {
        chat: &'a str,
        at: i64,
    },
    /// A new message worth a notification, if its chat is not on screen.
    Notify {
        chat: &'a str,
        id: &'a str,
        title: &'a str,
        /// Who wrote it, in a group; empty otherwise.
        sender: &'a str,
        text: &'a str,
        unread: u32,
        avatar: &'a str,
        /// A reaction to one of our messages: its emoji (and `text` the
        /// message reacted to); empty for a message.
        reaction: &'a str,
        /// Message kind (`image`, `video`, `ptv`, `gif`, `sticker`, `view_once`, etc.).
        #[serde(skip_serializing_if = "str::is_empty")]
        kind: &'a str,
        /// Media byte length (used to respect auto-download size limits).
        file_size: u64,
        /// Downloaded media file path for photo/video/sticker notifications, if already on disk.
        #[serde(skip_serializing_if = "str::is_empty")]
        media_path: &'a str,
        /// A reply to one of our messages: what that one said (its text or
        /// label, possibly empty). Absent for anything else.
        #[serde(skip_serializing_if = "Option::is_none")]
        reply_to_me: Option<&'a str>,
        /// The kind of our message this is about (replied or reacted to), so
        /// that a label of it is told from words of its own.
        #[serde(skip_serializing_if = "str::is_empty")]
        about_kind: &'a str,
    },
    StorageStats {
        db_bytes: u64,
        media_bytes: u64,
        other_bytes: u64,
        total_files: u32,
        freed_bytes: u64,
        vacuumed: bool,
        chats: Vec<settings::ChatStorageStat>,
        largest: Vec<settings::LargeMediaStat>,
    },
    PicturesToRead {
        pictures: Vec<search::PictureToRead>,
    },
    BackupResult {
        action: &'a str,
        ok: bool,
        messages: u64,
        chats: u64,
        error: &'a str,
        /// The backups WinZap made by itself that are still there.
        #[serde(skip_serializing_if = "Option::is_none")]
        kept: Option<&'a [String]>,
    },
}

/// Hands events to the interface's callback.
#[derive(Clone)]
pub struct Emitter(Arc<dyn Fn(&str) + Send + Sync>);

impl Emitter {
    pub fn new(callback: impl Fn(&str) + Send + Sync + 'static) -> Self {
        Self(Arc::new(callback))
    }

    /// An error line for the interface's error bar.
    pub fn error(&self, text: &str) {
        self.emit(&Event::Error { text });
    }

    /// The engine cannot go on.
    pub fn failed(&self, detail: &str) {
        self.emit(&Event::Status {
            state: "failed",
            detail,
        });
    }

    fn emit(&self, event: &Event<'_>) {
        match serde_json::to_string(event) {
            Ok(json) => (self.0)(&json),
            Err(error) => log::error!("event not sent: {error}"),
        }
    }
}

/// Everything the loop reacts to.
enum Input {
    Command(Command),
    WhatsApp(u64, Arc<wa_events::Event>),
    /// A message this app sent, written to the connection, and as it was sent.
    Sent(Box<Message>, Arc<wa::Message>),
    /// How much of a photo, video or file being sent has uploaded.
    Uploading {
        chat: String,
        id: String,
        percent: u8,
    },
    /// How much of a photo, video, audio or file being fetched has downloaded.
    Downloading {
        chat: String,
        id: String,
        percent: u8,
    },
    /// A message couldn't be sent; `offline`, for want of a connection. With
    /// its file when it isn't shown yet (a voice message).
    SendFailed {
        chat: String,
        id: String,
        error: String,
        offline: bool,
        file: Option<Box<MediaRequest>>,
    },
    /// A deletion for everyone, written to the connection as message `sent`.
    Deleting {
        chat: String,
        id: String,
        ours: bool,
        sent: String,
    },
    /// Time to remove the disappearing messages whose time is up.
    SweepExpired,
    /// Messages the library decrypted, to save before it tells the server
    /// they arrived (save_first.rs); `saved` says when they are.
    Save {
        batch: Vec<whatsapp_rust::types::events::InboundMessage>,
        saved: tokio::sync::oneshot::Sender<Result<(), String>>,
    },
    /// A part of the history the phone announced, to note before the server
    /// is told so (history_parts.rs).
    NotePart {
        key: whatsapp_rust::HistorySyncKey,
        note: Vec<u8>,
        kept: history_parts::Kept,
    },
    /// The part itself, to keep before the phone is told it is here.
    KeepPart {
        key: whatsapp_rust::HistorySyncKey,
        payload: Vec<u8>,
        digest: history_parts::Digest,
        kept: history_parts::Kept,
    },
    /// A code to type on the phone could not be had (linking.rs).
    LinkCodeFailed(u64, &'static str),
    /// The library has been through a part an earlier connection left.
    PartTaken {
        part: i64,
        taken: Result<(), whatsapp_rust::HistorySyncError>,
    },
    /// A call's progress.
    Call(calling::CallInput),
    /// Businesses' verified names and official verification flags synced via usync.
    BusinessSync(Vec<(String, Option<String>, bool)>),
    /// Private ids (`@lid`) whose phone numbers were resolved from session state or usync.
    AliasesResolved(Vec<(Jid, Jid)>),
    /// Those of the two above there was no answer about: another time.
    AskAgain(Vec<String>),
    /// A link's page read (none when it gave nothing): its preview and picture.
    LinkPreview {
        url: String,
        found: Option<(link_preview::PagePreview, Vec<u8>)>,
    },
    /// A vote in a poll, opened (or ours, sent): the options picked.
    PollVote {
        chat: String,
        poll: String,
        voter: String,
        options: Vec<String>,
        ts: i64,
    },
    /// Our edit of a message, once WhatsApp accepted it: the message as it is now.
    Edited {
        chat: String,
        id: String,
        message: Box<wa::Message>,
        /// The edit's own id, which readers' receipts name.
        edit: String,
    },
    Error(String),
    /// The phone was told (or could not be told) a chat was read.
    ReadSynced {
        chat: String,
        through: i64,
        ok: bool,
    },
    /// Time to try the queued read syncs again.
    RetryReadSync(u64),
    /// A batch of live `<receipt type="read"|"read-self">` stanzas finished.
    ReadReceiptsSent {
        chat: String,
        sent_ids: Vec<String>,
        ok: bool,
    },
    /// Time to try the queued live read receipts again.
    RetryReadReceipts(u64),
    /// The phone was told of a favourite sticker (with what downloads its
    /// file, when that was uploaded for it), or not yet.
    FavoriteTold {
        change: crate::store::FavoriteChange,
        result: Result<Option<Vec<u8>>, String>,
    },
    RetryFavorites(u64),
    /// A voice message's "played" didn't go: sent again once connected.
    PlayedNotSent {
        chat: String,
        id: String,
    },
    /// The one-time replay of the phone's contacts ended.
    ContactsReplayed {
        /// Whether the address book, and the chat settings, came through.
        contacts: bool,
        settings: bool,
    },
    Pinned {
        chat: String,
        pinned: bool,
    },
    ListCreated(Label),
    ListRenamed {
        list: String,
        name: String,
    },
    ListDeleted {
        list: String,
    },
    ListChat {
        list: String,
        chat: String,
        on: bool,
    },
    /// Names changed; time to send the chat list again.
    EmitChats,
    EmitCalls,
    /// A group's member count arrived (`None`: it could not be read).
    GroupMembers {
        chat: String,
        /// The members' ids; `None`: they could not be read.
        members: Option<Vec<Jid>>,
        /// Who can add members and change the group, by both their ids.
        admins: Vec<Jid>,
        /// Member `(lid, phone_number)` pairs learned from group metadata.
        aliases: Vec<(Jid, Jid)>,
        /// Member `(jid, username)` pairs learned from group metadata.
        usernames: Vec<(Jid, String)>,
    },
    /// A profile picture lookup ended: the saved file, `None` for no
    /// picture, or why it failed.
    AvatarDone {
        id: String,
        result: Result<Option<String>, String>,
    },
    FullPicture {
        id: String,
        path: String,
    },
    Archived {
        chat: String,
        archived: bool,
    },
    Locked {
        chat: String,
        locked: bool,
    },
    Muted {
        chat: String,
        until: i64,
    },
    Groups(Vec<Group>),
    /// Our own about text.
    OwnProfile {
        about: Option<about::About>,
        username: Option<String>,
    },
    Rosters(Result<Vec<(Jid, String, Vec<Jid>)>, String>),
    Disappearing {
        chat: String,
        seconds: u32,
        id: Option<String>,
    },
    /// A transient `fetch_message_history` error while catching up a chat.
    CatchUpFailed {
        chat: String,
        round: u8,
    },
    /// One-time deletions/stars app-state replay finished.
    DeletionsReplayed(bool),
    /// The same for the phone's call history.
    CallsReplayed(bool),
    Abouts {
        chat: String,
        /// Who was asked about, as asked: a group's info often gives a
        /// member's LID, where the interface knows them by number.
        asked: Vec<Jid>,
        abouts: HashMap<String, about::About>,
    },
    MemberLabels {
        chat: String,
        labels: Vec<(Jid, String)>,
    },
    /// The server's part of a chat's details.
    /// A group's members changed here: its details are fetched again.
    DetailsRefresh(String),
    /// Something done, to say so.
    Notice(String),
    InviteLink {
        chat: String,
        link: String,
        reset: bool,
    },
    InviteInfo {
        code: String,
        found: Result<group_admin::InviteGroup, String>,
    },
    GroupJoined {
        id: String,
        pending: bool,
    },
    Community(communities::CommunityInput),
    GroupRenamed {
        chat: String,
        name: String,
    },
    JoinRequests {
        chat: String,
        requests: Vec<(Jid, i64)>,
    },
    GroupPictureSaved {
        chat: String,
        changed: bool,
    },
    /// Our tag in a group went through.
    OwnLabel {
        chat: String,
        label: String,
    },
    /// Who we have blocked, read at connecting (with optional username); or one blocked or not.
    Blocklist(Vec<(String, Option<String>)>),
    PrivacyList {
        category: String,
        dhash: String,
        /// None when it couldn't be read.
        people: Option<Vec<String>>,
    },
    DefaultTimer(u32),
    Privacy(Vec<(String, String)>),
    /// WhatsApp wouldn't have this value for a setting.
    PrivacyRefused {
        category: String,
        value: String,
    },
    ProfileSaved(&'static str),
    Blocked {
        chat: String,
        blocked: bool,
    },
    DetailsFetched {
        chat: String,
        extra: sections::DetailsExtra,
    },
    /// Every group's info, from the one query for all of them (`None` on transient error).
    GroupsFetched(Option<Vec<(Jid, sections::DetailsExtra)>>),
    /// The abouts asked for ahead of any info opening (see fetch_abouts_ahead).
    AboutsAhead {
        asked: Vec<Jid>,
        abouts: HashMap<String, about::About>,
    },
    /// The user left WinZap a while ago: time to show them offline, unless
    /// they came back since (`generation` changed).
    OfflineDue {
        generation: u64,
    },
    NumberChecked {
        number: String,
        id: Option<String>,
    },
    UsernameFound {
        username: String,
        found: Option<(Jid, Option<Jid>)>,
        key_required: bool,
    },
    GroupCreated {
        id: String,
        name: String,
    },
    /// Gone from the phone's address book.
    ContactDeleted(String),
    /// A preview download ended.
    ThumbDone {
        chat: String,
        id: String,
        thumb: Option<Vec<u8>>,
        gone: bool,
    },
    /// A sticker's sound download ended: where it was saved, or why not.
    StickerSoundDone {
        chat: String,
        id: String,
        result: Result<String, String>,
    },
    /// A picture download ended: where it was saved, or why not.
    MediaDone {
        chat: String,
        id: String,
        /// The file's path, or the error and why it didn't come
        /// (`media::why_not`).
        result: Result<String, (String, &'static str)>,
        /// The media message with its new download path, when the phone had
        /// to upload the picture again.
        refreshed: Option<Vec<u8>>,
        /// What the phone said, if it was asked.
        phone: PhoneAnswer,
        /// Base64 SHA-256 hash when the downloaded item is a sticker.
        sticker_hash: Option<String>,
        /// Small static WebP thumbnail path generated alongside a sticker.
        thumb_path: Option<String>,
    },
    /// A static thumbnail was generated in the background for an already-cached sticker.
    StickerThumbDone {
        chat: String,
        id: String,
        thumb_path: String,
    },
    /// The stickers' files gone through for the same picture among them,
    /// and what they were compared by.
    StickersLookedAt(sticker_twins::Twins, sticker_twins::Looks),
    /// Stickers gone from WhatsApp's servers are asked of the phone; those
    /// the request didn't go out for; one not there yet when it was sent
    /// again; and those sent again are here (sticker_again.rs).
    AskForStickers,
    StickersNotAsked(Vec<String>),
    StickerOnceMore(String),
    ShowStickersAgain,
    /// Background backup encryption & write completed.
    BackupExported {
        by_itself: bool,
        outcome: Result<settings::BackupMade, String>,
    },
    /// Background backup read & decryption completed.
    BackupOpened(Result<Vec<u8>, String>),
    /// Background Opus-to-WAV decode completed.
    VoiceAudioReady {
        path: String,
        wav: String,
    },
    /// Fires after bulk history queues stay idle to finalize progress.
    HistoryIdleCheck(u64),
}

struct Forward {
    tx: mpsc::UnboundedSender<Input>,
    turn: u64,
    current: Arc<std::sync::atomic::AtomicU64>,
}

impl wa_events::EventHandler for Forward {
    fn handle_event(&self, event: Arc<wa_events::Event>) {
        if self.current.load(std::sync::atomic::Ordering::Acquire) == self.turn {
            let _ = self.tx.send(Input::WhatsApp(self.turn, event));
        }
    }
}

pub fn run(dir: PathBuf, commands: mpsc::UnboundedReceiver<Command>, emit: Emitter) {
    let runtime = match tokio::runtime::Builder::new_multi_thread()
        .worker_threads(2)
        .enable_all()
        .build()
    {
        Ok(runtime) => runtime,
        Err(error) => {
            emit.emit(&Event::Status {
                state: "failed",
                detail: &format!("Could not start the engine: {error}"),
            });
            return;
        }
    };
    runtime.block_on(async move {
        if let Err(error) = std::fs::create_dir_all(&dir) {
            emit.emit(&Event::Status {
                state: "failed",
                detail: &format!("Could not create {}: {error}", dir.display()),
            });
            return;
        }
        settings::sweep_backup_temps(&dir);
        // The archive and the session are encrypted at rest (vault.rs):
        // the key first, and plain ones from before encrypted with it.
        let (key, started_afresh) = match crate::vault::open(&dir) {
            Ok(opened) => opened,
            Err(error) => {
                emit.emit(&Event::Status {
                    state: "failed",
                    detail: &format!("Could not open the archive: {error}"),
                });
                return;
            }
        };
        let store = match Store::open_encrypted(&dir.join("archive.db"), &key) {
            Ok(store) => store,
            Err(error) => {
                emit.emit(&Event::Status {
                    state: "failed",
                    detail: &format!("Could not open the archive: {error}"),
                });
                return;
            }
        };
        content::fix_old_view_once(&store);
        content::fix_old_cards(&store);
        content::fill_old_link_previews(&store);
        content::fill_old_expiry(&store);
        content::fill_old_albums(&store);
        content::fill_old_album_answers(&store);
        content::time_old_calls(&store);
        content::forget_call_addresses(&store);
        content::fill_old_gifs(&store);
        content::fill_old_sticker_sounds(&store);
        content::fill_old_business(&store);
        let _ = store.drop_false_creations();
        // Channels aren't in WinZap: any kept from before go.
        let _ = store.forget_channels();
        // Hosted business ids (@hosted, @hosted.lid) from older archives move
        // under their normal account id before the chat list is read.
        let _ = store.normalize_hosted_chats();
        let offline_since = Engine::away_since_last_run(&store);
        let (inputs, receiver) = mpsc::unbounded_channel();
        // What WhatsApp sends has a line of its own, ahead of background
        // work (see `serve`).
        let (urgent, urgent_receiver) = mpsc::unbounded_channel();
        let mut engine = Engine::new(dir, key, store, emit, inputs, urgent);
        engine.offline_since = offline_since;
        engine.restore_outbox();
        if started_afresh {
            engine.error(
                "Windows can no longer open WinZap's old messages, so it starts empty. They are kept in its folder.",
            );
        }
        // Who is in which group, as last fetched: groups in common show at once.
        engine.rosters = engine.kept_rosters();
        engine.start_bot().await;
        let data_dir = engine.dir.clone();
        tokio::task::spawn_blocking(move || media::remake_sticker_thumbs(&data_dir));
        // Disappearing messages go when their time is up, checked each minute.
        let sweeper = engine.inputs.clone();
        let queued = engine.sweep_queued.clone();
        tokio::spawn(async move {
            let mut every = tokio::time::interval(Duration::from_secs(60));
            // Waking from sleep: one check, not one for each minute asleep.
            // They came all at once, each reading the whole archive, and the
            // messages the server handed over on waking waited behind them
            // (two hours asleep held them up for half a minute, and a WinZap
            // closed meanwhile lost them).
            every.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
            loop {
                every.tick().await;
                // Nor do checks pile up behind a busy engine.
                if queued.swap(true, std::sync::atomic::Ordering::AcqRel) {
                    continue;
                }
                if sweeper.send(Input::SweepExpired).is_err() {
                    break;
                }
            }
        });
        engine.serve(commands, urgent_receiver, receiver).await;
    });
}

struct Engine {
    /// Away since (offline, asleep, closed): see `phone_history::back_online`.
    offline_since: Option<i64>,
    /// The last moment known online (0 before connecting this run).
    online_at: i64,
    /// Back after time away: chats catch up from the phone.
    catch_up: Option<phone_history::CatchUp>,
    /// The people we blocked, as phone-number ids where those are known.
    blocked: HashSet<String>,
    dir: PathBuf,
    /// The archive's and the session's key (vault.rs).
    key: crate::vault::DbKey,
    store: Store,
    emit: Emitter,
    inputs: mpsc::UnboundedSender<Input>,
    /// WhatsApp's events and messages to save, served before the other
    /// inputs (see `serve`).
    urgent: mpsc::UnboundedSender<Input>,
    /// Messages saved before the library confirmed them (save_first.rs),
    /// whose event, coming after, has nothing more to do.
    saved_first: HashSet<(String, String, String)>,
    /// A disappearing-message check is waiting: the next minute's is skipped.
    sweep_queued: Arc<std::sync::atomic::AtomicBool>,
    handle: Option<BotHandle>,
    /// Bumped whenever a client stops or starts so queued events from an older
    /// client are ignored.
    bot_gen: Arc<std::sync::atomic::AtomicU64>,
    /// Reads the calls' offers while it is kept (call_offers.rs).
    offers: Option<whatsapp_rust::InterceptorHandle>,
    client: Option<Arc<Client>>,
    /// Our own phone-number id, without the device part.
    me: Option<String>,
    connected: bool,
    read_sync: ReadSync,
    contacts_replaying: bool,
    deletions_replaying: bool,
    calls_replaying: bool,
    /// A chat list is already on its way (see [`Engine::chats_changed`]).
    chats_pending: bool,
    /// The Calls list is (see [`Engine::calls_changed`]).
    calls_pending: bool,
    /// When the chat list last went to the interface (see `chats_changed`).
    chats_sent_at: std::cell::Cell<Option<Instant>>,
    /// The window is hidden: see `Command::SetBackground`.
    background: bool,
    /// Our own private id, without the device part.
    me_lid: Option<String>,
    /// How many other members each group has: a message is read once that
    /// many read it. `None` while the count is being fetched.
    group_sizes: HashMap<String, Option<usize>>,
    /// Every group we are in: its subject and members, once looked up
    /// (for "groups in common").
    rosters: Option<HashMap<String, (String, Vec<String>)>>,
    /// The rosters were fetched this session (else they are the ones kept
    /// from the last, shown at once and fetched again once).
    rosters_fresh: bool,
    rosters_loading: bool,
    /// Across the slices of one history chunk: the newest pin seen in each
    /// chat, and the chats that got messages.
    history_pins: HashMap<String, (i64, Option<(String, i64)>)>,
    history_filled: Vec<String>,
    /// The chat each request for older messages was about.
    history_asked: HashMap<String, String>,
    /// Contact infos waiting for the groups in common.
    common_waiting: HashSet<String>,
    /// Reads from the phone for messages not filed yet.
    read_elsewhere: ReadElsewhere,
    /// Voice messages already marked played from here this session.
    played_here: HashSet<(String, String)>,
    /// Voice messages played while offline: "played" goes once connected.
    played_waiting: Vec<(String, String)>,
    /// A search waiting for the groups' members.
    search_waiting: Option<search::WaitingSearch>,
    /// Our about and username, as last fetched.
    own_about: about::About,
    own_username: String,
    /// The chats asked about this session: those under a private id (`@lid`)
    /// for their number, and people's for a business's name. Each once, and
    /// not all at once: just linked, the calls come before the chats do.
    lids_asked: HashSet<String>,
    businesses_asked: HashSet<String>,
    /// Every group's info was fetched this session, all in one go.
    groups_fetched: bool,
    /// Group info batch IQ is currently in flight.
    groups_fetching: bool,
    /// Each group's other members, once fetched.
    group_members: HashMap<String, Vec<String>>,
    /// A Message info asked for while its group's members were fetched.
    pending_info: Option<(String, String)>,
    /// A chat header asked for while its group's members were fetched.
    pending_header: Option<String>,
    /// A group whose members the "@" list waits for.
    pending_mentions: Option<String>,
    /// Whether the user is looking at WinZap.
    online_wanted: bool,
    /// What WhatsApp was last told; `None` after (re)connecting.
    online_sent: Option<bool>,
    /// Changes whenever the user comes or goes, so a delayed "offline" that
    /// is no longer true is dropped.
    presence_generation: u64,
    /// Profile pictures being looked up.
    avatars_in_flight: HashSet<String>,
    /// Groups whose members' tags were looked up this session.
    labels_fetched: HashSet<String>,
    /// When we set our own tag in a group: for a while after, the group's
    /// info (which may still have the old one) doesn't overwrite it.
    own_label_at: HashMap<String, i64>,
    /// Whether a contact's changed security code gets a line in its chat.
    security_notices: bool,
    /// Limits how many are looked up at once.
    avatar_slots: Arc<Semaphore>,
    /// Pictures being downloaded, as (chat, message id).
    media_in_flight: HashSet<(String, String)>,
    /// Downloads (and server previews, as "thumb:" ids) that failed this
    /// session: not tried again by themselves.
    /// Downloads that failed this session, and why (`media::why_not`); a
    /// link's preview by "thumb:" and its id.
    media_failed: HashMap<(String, String), &'static str>,
    /// Limits how many pictures download at once.
    media_slots: Arc<Semaphore>,
    thumb_slots: Arc<Semaphore>,
    /// The sticker panel's own downloads, made ahead of it opening: a lane
    /// of their own, so a chat's pictures never wait behind them.
    sticker_slots: Arc<Semaphore>,
    upload_slots: Arc<Semaphore>,
    /// Calls ringing here and the one under way.
    calls: calling::Calls,
    /// Outgoing messages shown on screen while WhatsApp is still accepting them.
    outbox: outbox::Outbox,
    /// Delivery/read receipts that arrived before an optimistic send finished.
    pending_receipts: HashMap<(String, String), u8>,
    /// The privacy settings changed here a moment ago.
    privacy_asked: privacy::PrivacyAsked,
    /// Cached sticker panel list, invalidated when stickers or favourites change.
    cached_stickers: Option<Vec<compose::Kept>>,
    /// Which sticker files show the same picture, and what each looks like
    /// (see sticker_twins.rs).
    sticker_twins: sticker_twins::Twins,
    sticker_looks: sticker_twins::Looks,
    /// One of the panel's stickers was downloaded since they were looked at.
    stickers_came: bool,
    /// Whether `fetch_ahead` has already queued the current cached sticker set.
    stickers_fetched_ahead: bool,
    /// Stickers gone from WhatsApp's servers, asked of the phone.
    sticker_again: sticker_again::Again,
    /// How many files the phone uploaded again last couldn't be opened here
    /// (phone_copies.rs).
    sealed_copies: u32,
    /// True while awaiting QR scan on an unpaired session (skip wake reconnect nudges).
    pairing: bool,
    /// The codes to scan have run out while one to type on the phone was out
    /// (linking.rs).
    codes_gone: bool,
    /// Serializes phone pair-code requests and cancellations (linking.rs).
    link_code_lock: Arc<tokio::sync::Mutex<()>>,
    link_code_gen: Arc<std::sync::atomic::AtomicU64>,
    /// Monotonic generation for background storage stats scans (settings.rs).
    storage_scan_gen: Arc<std::sync::atomic::AtomicU64>,
    /// Debounce timestamp for wake/network reconnect nudges.
    last_reconnect_at: Option<Instant>,
    /// True while WhatsApp is actively draining offline messages after reconnect.
    offline_syncing: bool,
    /// Serializes pause/resume operations so a delayed Suspend never pauses after a newer Reconnect.
    conn_op_lock: Arc<tokio::sync::Mutex<()>>,
    /// Monotonic generation for suspend/reconnect transitions (stale tasks bail out).
    conn_op_gen: Arc<std::sync::atomic::AtomicU64>,
    /// Queue state for live `<receipt type="read"|"read-self">` retries.
    read_receipt_sync: ReadSync,
    /// Favourite stickers the phone is told of (favorites.rs).
    favorite_sync: ReadSync,
    /// Compressed history sync payloads awaiting off-loop decode.
    history_pending: VecDeque<PendingHistory>,
    /// Slices of the single currently active history chunk, drained at lowest priority.
    history_slices: VecDeque<HistorySliceItem>,
    /// At most one prefetched decoded chunk ready to load as soon as `history_slices` empties.
    history_next_decoded: Option<DecodedHistory>,
    /// True while a single `PendingHistory` chunk is inflating/decoding off-loop.
    history_decoding: bool,
    /// Whether any slice since the last bulk sync idle inserted a `GROUP_CREATE` notice.
    history_saw_group_create: bool,
    /// Bumped on logout so in-flight decodes from a previous account are dropped.
    history_gen: u64,
    /// Monotonic unified background sync percentage (0..=99) across RECENT and FULL.
    history_last_percent: u32,
    /// Progress percentage at the start of the active chunk, for per-slice interpolation.
    history_chunk_start_percent: u32,
    /// Timing and message count of the active chunk for performance logs (zero PII).
    history_chunk_started: Option<Instant>,
    history_chunk_msgs: usize,
    /// Of that time, what storing took: the rest went to what came between.
    history_chunk_own: Duration,
    history_saw_recent_100: bool,
    history_saw_full_100: bool,
    /// Monotonic token invalidating stale `HistoryIdleCheck` timers whenever new history arrives.
    history_idle_gen: u64,
    /// Putting messages in the search index failed (a full disk): not tried
    /// again until more history comes, or the next start.
    index_failed: bool,
    /// The parts of the history the archive keeps until they are stored.
    history_parts: history_parts::Parts,
    /// The active chunk was left by an earlier connection: what it says of
    /// a chat may be old by now.
    history_again: bool,
    /// How storing the active chunk goes.
    history_end: history_parts::PartEnd,
    history_decoded_tx: mpsc::UnboundedSender<DecodedHistory>,
    history_decoded_rx: Option<mpsc::UnboundedReceiver<DecodedHistory>>,
}

/// A compressed history chunk queued for off-loop decode.
struct PendingHistory {
    lazy: wa_events::LazyHistorySync,
    request: Option<String>,
    generation: u64,
}

/// One decoded history chunk already cut into slices off the main loop.
struct DecodedHistory {
    digest: history_parts::Digest,
    slices: Vec<wa::HistorySync>,
    msg_count: usize,
    request: Option<String>,
    sync_type: Option<wa::history_sync::HistorySyncType>,
    progress: Option<u32>,
    generation: u64,
}

/// One slice of the currently active history chunk, drained at lowest priority.
struct HistorySliceItem {
    digest: history_parts::Digest,
    slice: Box<wa::HistorySync>,
    index: usize,
    total: usize,
    last: bool,
    request: Option<String>,
    sync_type: Option<wa::history_sync::HistorySyncType>,
    progress: Option<u32>,
}

/// Pictures downloaded at the same time.
/// Several at once, as WhatsApp fetches a chat's photos: a gallery comes
/// in together instead of a few at a time.
/// Messages stored in one turn of the loop while history comes in: large
/// enough to amortize SQLite transactions, small enough that interactive UI
/// commands never wait noticeably.
/// How many messages a jump loads before and after the one it goes to.
const AROUND_BEFORE: u32 = 60;
const AROUND_AFTER: u32 = 60;
const HISTORY_SLICE: usize = 1000;
/// Quiet wait after local history queues drain before finalizing a
/// RECENT-only sync.
const HISTORY_IDLE_SECS: u64 = 8;
/// Messages put in the search index in one turn of the loop, once a history
/// is stored: what is asked for meanwhile waits for no more than these.
const INDEX_ROWS: u32 = 1000;
/// Media downloads at once: wide enough that an album and surrounding photos
/// finish together without stalling on slow peers.
const MEDIA_DOWNLOADS: usize = 8;
/// Previews are small; they have their own lane, so they never wait
/// behind whole photos and videos.
const THUMB_DOWNLOADS: usize = 8;
/// Sticker files fetched for the panel at once (see `sticker_slots`).
const STICKER_DOWNLOADS: usize = 12;
/// How many files are uploaded at once.
const UPLOADS: usize = 3;
/// Larger pictures are not downloaded (WhatsApp's own limit is lower).
const MEDIA_MAX_BYTES: u64 = 32 * 1024 * 1024;
/// Videos, audio and documents may be up to WhatsApp's 2 GB limit.
const FILE_MAX_BYTES: u64 = 2 * 1024 * 1024 * 1024;

/// "1" when a new message takes a chat out of the archive: WhatsApp's
/// "Keep chats archived" turned off. Kept archived when unknown, as
/// WhatsApp does by default.
const UNARCHIVE_ON_MESSAGE: &str = "unarchive_on_message";

/// Set in the archive once the phone's contacts were replayed.
const CONTACTS_REPLAYED: &str = "contacts_replayed";
/// Set once the phone's chat settings (pins, archive, mute, favorites,
/// lists, "Keep chats archived") were replayed: versions before them
/// ignored these at linking. Renamed when a replay must run again: "_v2"
/// learns "Keep chats archived" and restores what merging a chat's two ids
/// used to lose.
const SETTINGS_REPLAYED: &str = "settings_replayed_v2";
/// Set once the snapshot rebuild of the chat settings was tried: it isn't
/// tried again, whatever came of it (see `replay_contacts`).
const SETTINGS_REBUILD_TRIED: &str = "settings_rebuild_tried";
/// Chats and messages deleted on the phone (Delete chat, Delete for me)
/// before WinZap read such deletions: the collection that holds them is
/// replayed once, so they go here too. "_v2": messages deleted for me,
/// read since.
const DELETIONS_REPLAYED: &str = "deletions_replayed_v2";
/// The same collection replayed once more for its stars, read since:
/// every message starred on the phone comes as a StarUpdate.
const STARS_REPLAYED: &str = "stars_replayed";
/// The phone's call history read once more from its start: versions before
/// kept neither who was in a few people's call nor which were voice chats.
const CALLS_REPLAYED: &str = "calls_replayed";

/// Where a deletion or clearing on the phone stops: its newest message's
/// time (or system message's), in seconds; None when it doesn't say.
fn range_end(range: Option<&wa::sync_action_value::SyncActionMessageRange>) -> Option<i64> {
    let range = range?;
    let newest = range
        .last_message_timestamp
        .into_iter()
        .chain(range.last_system_message_timestamp)
        .max()?;
    // Milliseconds from some devices: seconds, as the archive keeps them.
    Some(if newest > 100_000_000_000 {
        newest / 1000
    } else {
        newest
    })
}
/// Set once the phone's favourite stickers were asked for again, with what
/// downloads them: versions before kept only which ones they were, so a
/// favourite never seen in a chat here couldn't be shown. Tried once.
const FAVORITE_STICKERS_REPLAYED: &str = "favorite_stickers_replayed";

/// The phone is told about reads one chat at a time. They all go into one
/// shared collection on WhatsApp's side, so one failure holds back every
/// chat, and the wait doubles with each failure in a row.
#[derive(Default)]
struct ReadSync {
    in_flight: bool,
    failures: u32,
    retry_pending: bool,
    generation: u64,
}

impl ReadSync {
    /// How long to wait after `failures` failures in a row for app-state read
    /// sync: 30 seconds, doubling, at most 15 minutes.
    fn backoff(failures: u32) -> Duration {
        let seconds = 30u64 << failures.saturating_sub(1).min(5);
        Duration::from_secs(seconds.min(15 * 60))
    }

    /// Faster retry backoff for live `<receipt>` stanzas: 3 seconds, doubling,
    /// at most 5 minutes.
    fn backoff_fast(failures: u32) -> Duration {
        let seconds = 3u64 << failures.saturating_sub(1).min(7);
        Duration::from_secs(seconds.min(5 * 60))
    }

    /// Clears backoff state on reconnect so queued items flush immediately
    /// instead of waiting out a stale timer from while offline.
    fn reset_retry(&mut self) {
        self.failures = 0;
        self.retry_pending = false;
        self.generation = self.generation.wrapping_add(1);
    }
}

impl Engine {
    /// An engine over its archive, not connected yet.
    fn new(
        dir: PathBuf,
        key: crate::vault::DbKey,
        store: Store,
        emit: Emitter,
        inputs: mpsc::UnboundedSender<Input>,
        urgent: mpsc::UnboundedSender<Input>,
    ) -> Self {
        let sticker_twins = sticker_twins::kept_twins(&store);
        let (history_decoded_tx, history_decoded_rx) = mpsc::unbounded_channel();
        Engine {
            urgent,
            saved_first: HashSet::new(),
            sweep_queued: Arc::new(std::sync::atomic::AtomicBool::new(false)),
            offline_since: None,
            online_at: 0,
            catch_up: None,
            blocked: HashSet::new(),
            dir,
            key,
            store,
            emit,
            inputs,
            handle: None,
            bot_gen: Arc::new(std::sync::atomic::AtomicU64::new(0)),
            offers: None,
            client: None,
            me: None,
            connected: false,
            read_sync: ReadSync::default(),
            contacts_replaying: false,
            deletions_replaying: false,
            calls_replaying: false,
            chats_pending: false,
            calls_pending: false,
            chats_sent_at: std::cell::Cell::new(None),
            background: false,
            media_in_flight: HashSet::new(),
            media_failed: HashMap::new(),
            avatars_in_flight: HashSet::new(),
            labels_fetched: HashSet::new(),
            own_label_at: HashMap::new(),
            security_notices: false,
            avatar_slots: Arc::new(Semaphore::new(8)),
            me_lid: None,
            group_sizes: HashMap::new(),
            rosters: None,
            rosters_fresh: false,
            rosters_loading: false,
            history_pins: HashMap::new(),
            history_filled: Vec::new(),
            history_asked: HashMap::new(),
            common_waiting: HashSet::new(),
            read_elsewhere: ReadElsewhere::default(),
            played_here: HashSet::new(),
            played_waiting: Vec::new(),
            search_waiting: None,
            own_about: about::About::default(),
            own_username: String::new(),
            lids_asked: HashSet::new(),
            businesses_asked: HashSet::new(),
            groups_fetched: false,
            groups_fetching: false,
            group_members: HashMap::new(),
            pending_info: None,
            pending_header: None,
            pending_mentions: None,
            online_wanted: true,
            online_sent: None,
            presence_generation: 0,
            media_slots: Arc::new(Semaphore::new(MEDIA_DOWNLOADS)),
            thumb_slots: Arc::new(Semaphore::new(THUMB_DOWNLOADS)),
            sticker_slots: Arc::new(Semaphore::new(STICKER_DOWNLOADS)),
            upload_slots: Arc::new(Semaphore::new(UPLOADS)),
            calls: calling::Calls::default(),
            outbox: outbox::Outbox::default(),
            pending_receipts: HashMap::new(),
            privacy_asked: privacy::PrivacyAsked::default(),
            cached_stickers: None,
            sticker_twins,
            sticker_looks: sticker_twins::Looks::default(),
            stickers_came: false,
            sticker_again: sticker_again::Again::default(),
            sealed_copies: 0,
            stickers_fetched_ahead: false,
            pairing: false,
            codes_gone: false,
            link_code_lock: Arc::new(tokio::sync::Mutex::new(())),
            link_code_gen: Arc::new(std::sync::atomic::AtomicU64::new(0)),
            storage_scan_gen: Arc::new(std::sync::atomic::AtomicU64::new(0)),
            last_reconnect_at: None,
            offline_syncing: false,
            conn_op_lock: Arc::new(tokio::sync::Mutex::new(())),
            conn_op_gen: Arc::new(std::sync::atomic::AtomicU64::new(0)),
            read_receipt_sync: ReadSync::default(),
            favorite_sync: ReadSync::default(),
            history_pending: VecDeque::new(),
            history_slices: VecDeque::new(),
            history_next_decoded: None,
            history_decoding: false,
            history_saw_group_create: false,
            history_gen: 0,
            history_last_percent: 0,
            history_chunk_start_percent: 0,
            history_chunk_started: None,
            history_chunk_msgs: 0,
            history_chunk_own: Duration::ZERO,
            history_saw_recent_100: false,
            history_saw_full_100: false,
            history_idle_gen: 0,
            index_failed: false,
            history_parts: history_parts::Parts::default(),
            history_again: false,
            history_end: history_parts::PartEnd::Stored,
            history_decoded_tx,
            history_decoded_rx: Some(history_decoded_rx),
        }
    }

    async fn serve(
        &mut self,
        mut commands: mpsc::UnboundedReceiver<Command>,
        mut urgent: mpsc::UnboundedReceiver<Input>,
        mut inputs: mpsc::UnboundedReceiver<Input>,
    ) {
        let Some(mut history_rx) = self.history_decoded_rx.take() else {
            return;
        };
        loop {
            // Strict priority order:
            // 1. UI commands (open chat, scroll, send, media/details request)
            // 2. Live WhatsApp events (messages, calls, receipts)
            // 3. Interactive task completions (media, avatars, details, calls)
            // 4. Newly decoded history chunk ready for slicing
            // 5. One slice of bulk history import (never starves media/UI)
            // 6. Some of its messages into the search index
            let has_history_slice = !self.history_slices.is_empty();
            let index_waits = self.store.index_behind() && !self.index_failed;
            let input = tokio::select! {
                biased;
                command = commands.recv() => match command {
                    Some(command) => Input::Command(command),
                    // The interface is gone.
                    None => break,
                },
                Some(input) = urgent.recv() => input,
                Some(input) = inputs.recv() => input,
                Some(decoded) = history_rx.recv() => {
                    self.on_history_decoded(decoded);
                    continue;
                }
                _ = std::future::ready(()), if has_history_slice => {
                    self.process_next_history_slice();
                    continue;
                }
                _ = std::future::ready(()), if index_waits => {
                    self.index_history();
                    continue;
                }
            };
            match input {
                Input::Command(command) => self.command(command).await,
                Input::WhatsApp(turn, event) => {
                    if turn == self.bot_gen.load(std::sync::atomic::Ordering::Acquire) {
                        self.whatsapp(&event).await;
                    }
                }
                Input::Save { batch, saved } => self.save_first(&batch, saved),
                Input::NotePart { key, note, kept } => self.note_part(&key, &note, kept),
                Input::KeepPart {
                    key,
                    payload,
                    digest,
                    kept,
                } => self.keep_part(&key, &payload, digest, kept),
                Input::PartTaken { part, taken } => self.part_taken(part, taken),
                Input::LinkCodeFailed(turn, why) => {
                    if !self.connected
                        && self.link_code_gen.load(std::sync::atomic::Ordering::Acquire) == turn
                    {
                        self.emit.emit(&Event::LinkCodeFailed { why });
                    }
                }
                Input::SweepExpired => {
                    self.sweep_queued
                        .store(false, std::sync::atomic::Ordering::Release);
                    self.sweep_expired();
                    self.check_going();
                    self.still_online();
                }
                Input::Call(input) => self.call_input(input),
                Input::BusinessSync(synced) => self.businesses_synced(synced),
                Input::AliasesResolved(pairs) => self.aliases_resolved(pairs),
                Input::AskAgain(ids) => self.ask_again(&ids),
                Input::LinkPreview { url, found } => self.link_previewed(&url, found),
                Input::Sent(message, wire) => self.written(*message, wire),
                Input::Uploading { chat, id, percent } => {
                    // Only while its bubble is still waiting (not after it's sent).
                    if self.outbox.holds(&id) {
                        self.emit.emit(&Event::Uploading {
                            chat: &chat,
                            id: &id,
                            percent,
                        });
                    }
                }
                Input::Downloading { chat, id, percent } => {
                    // Only while the download is still in flight (never after MediaDone).
                    if self.media_in_flight.contains(&(chat.clone(), id.clone())) {
                        self.emit.emit(&Event::Downloading {
                            chat: &chat,
                            id: &id,
                            percent,
                        });
                    }
                }
                Input::SendFailed {
                    chat,
                    id,
                    error,
                    offline,
                    file,
                } => self.send_failed(chat, id, error, offline, file),
                Input::Deleting {
                    chat,
                    id,
                    ours,
                    sent,
                } => self.change_written(sent, outbox::Change::Delete { chat, id, ours }),
                Input::Error(text) => self.emit.emit(&Event::Error { text: &text }),
                Input::Edited {
                    chat,
                    id,
                    message,
                    edit,
                } => {
                    let _ = self.store.set_edit_id(&chat, &edit, &id);
                    self.change_written(edit, outbox::Change::Edit { chat, id, message });
                }
                Input::PollVote {
                    chat,
                    poll,
                    voter,
                    options,
                    ts,
                } => self.poll_voted(&chat, &poll, &voter, &options, ts),
                Input::CatchUpFailed { chat, round } => self.catch_up_failed(&chat, round),
                Input::DeletionsReplayed(ok) => {
                    self.deletions_replaying = false;
                    if ok {
                        let _ = self.store.set_meta(DELETIONS_REPLAYED, "1");
                        let _ = self.store.set_meta(STARS_REPLAYED, "1");
                    }
                }
                Input::ReadSynced { chat, through, ok } => self.read_synced(&chat, through, ok),
                Input::Pinned { chat, pinned } => {
                    let _ = self.store.set_pinned(&chat, if pinned { now() } else { 0 });
                    self.chats_changed();
                }
                Input::ListCreated(label) => {
                    let _ = self.store.set_label(&label);
                    self.emit_chats();
                }
                Input::ListRenamed { list, name } => {
                    let _ = self.store.rename_label(&list, &name);
                    self.emit_chats();
                }
                Input::ListDeleted { list } => {
                    let _ = self.store.delete_label(&list);
                    self.emit_chats();
                }
                Input::ListChat { list, chat, on } => {
                    let _ = self.store.set_label_chat(&list, &chat, on);
                    self.chats_changed();
                }
                Input::PlayedNotSent { chat, id } => {
                    self.played_here.remove(&(chat.clone(), id.clone()));
                    self.played_waiting.push((chat, id));
                }
                Input::ContactsReplayed { contacts, settings } => {
                    self.contacts_replaying = false;
                    if settings {
                        let _ = self.store.set_meta(SETTINGS_REPLAYED, "1");
                    }
                    let complete = contacts;
                    if complete {
                        let _ = self.store.set_meta(CONTACTS_REPLAYED, "1");
                        self.emit_chats();
                    } else {
                        log::warn!("contacts not replayed yet; trying on the next connection");
                    }
                }
                Input::GroupMembers {
                    chat,
                    members,
                    admins,
                    aliases,
                    usernames,
                } => match members {
                    Some(members) => {
                        for (lid, pn) in &aliases {
                            self.learn_alias(lid, pn);
                            self.learn_alias(pn, lid);
                        }
                        for (member_jid, username) in &usernames {
                            let id = self.chat_id(member_jid);
                            if !self.is_me(&id)
                                && self.store.contact(&id).is_none()
                                && self.store.name(&id).is_none_or(|n| n.is_empty())
                            {
                                let _ = self.store.set_name(&id, &format!("@{username}"));
                            }
                        }
                        let admin = admins.iter().any(|jid| {
                            self.is_me(&jid.to_non_ad_string()) || self.is_me(&self.chat_id(jid))
                        });
                        self.emit.emit(&Event::GroupRole { chat: &chat, admin });
                        let mut others: Vec<String> = members
                            .iter()
                            .map(|jid| self.chat_id(jid))
                            .filter(|id| !self.is_me(id))
                            .collect();
                        others.sort();
                        others.dedup();
                        self.group_sizes
                            .insert(chat.clone(), Some(others.len().max(1)));
                        self.group_members.insert(chat.clone(), others);
                        for id in self.store.group_receipt_ids(&chat).unwrap_or_default() {
                            self.settle_group_status(&chat, &id);
                        }
                        if self.pending_header.as_deref() == Some(chat.as_str()) {
                            self.pending_header = None;
                            self.chat_info(&chat);
                        }
                        if self.pending_mentions.as_deref() == Some(chat.as_str()) {
                            self.pending_mentions = None;
                            self.mention_members(&chat);
                        }
                        if let Some((pending_chat, pending_id)) = self.pending_info.take() {
                            if pending_chat == chat {
                                self.message_info(&pending_chat, &pending_id);
                            } else {
                                self.pending_info = Some((pending_chat, pending_id));
                            }
                        }
                    }
                    // Asked again with the next receipt.
                    None => {
                        self.group_sizes.remove(&chat);
                    }
                },
                Input::MediaDone {
                    chat,
                    id,
                    result,
                    refreshed,
                    phone,
                    sticker_hash,
                    thumb_path,
                } => {
                    self.media_in_flight.remove(&(chat.clone(), id.clone()));
                    self.phone_answered(phone, result.is_ok());
                    if let Some(media) = refreshed {
                        let _ = self.store.set_media(&chat, &id, &media);
                    }
                    let here = result.is_ok();
                    match result {
                        Ok(path) => {
                            self.media_failed.remove(&(chat.clone(), id.clone()));
                            let _ = self.store.set_media_path(&chat, &id, &path);
                            if let Some(ref hash) = sticker_hash {
                                let _ = self.store.clear_sticker_dead(hash);
                                let _ = self.store.set_sticker_path_by_hash(hash, &path);
                            }
                            let thumb_str = thumb_path.as_deref().unwrap_or("");
                            if let Some(cached) = &mut self.cached_stickers {
                                for item in cached.iter_mut() {
                                    let matches_key = item.chat == chat && item.id == id;
                                    let matches_hash = sticker_hash
                                        .as_deref()
                                        .is_some_and(|h| !h.is_empty() && item.hash == h);
                                    if matches_key || matches_hash {
                                        self.stickers_came |= item.path.is_empty();
                                        item.path = path.clone();
                                        if !thumb_str.is_empty() {
                                            item.thumb_path = thumb_str.to_owned();
                                        }
                                    }
                                }
                            }
                            self.emit.emit(&Event::Media {
                                chat: &chat,
                                id: &id,
                                path: &path,
                                thumb_path: thumb_str,
                            });
                        }
                        Err((error, why)) => {
                            log::info!("picture not downloaded ({why}): {error}");
                            if !matches!(why, "offline" | "phone") {
                                self.media_failed.insert((chat.clone(), id.clone()), why);
                            }
                            if let Some(ref hash) = sticker_hash
                                && gone_for_good(&error)
                            {
                                let _ = self.store.mark_sticker_dead(hash, now());
                                if let Some(cached) = &mut self.cached_stickers {
                                    cached
                                        .retain(|item| item.hash != *hash || !item.path.is_empty());
                                }
                                self.ask_for_stickers_soon();
                            }
                            self.emit.emit(&Event::MediaFailed {
                                chat: &chat,
                                id: &id,
                                why,
                            });
                        }
                    }
                    if let Some(ref hash) = sticker_hash {
                        self.sticker_settled(hash, here);
                    }
                    self.look_at_fetched_stickers();
                }
                Input::StickerThumbDone {
                    chat,
                    id,
                    thumb_path,
                } => {
                    if let Some(cached) = &mut self.cached_stickers {
                        for item in cached.iter_mut() {
                            if item.chat == chat && item.id == id {
                                item.thumb_path = thumb_path.clone();
                            }
                        }
                    }
                }
                Input::StickersLookedAt(twins, looks) => {
                    self.stickers_looked_at(twins, &looks)
                }
                Input::AskForStickers => self.ask_for_stickers(),
                Input::StickersNotAsked(hashes) => self.stickers_not_asked(&hashes),
                Input::StickerOnceMore(hash) => self.fetch_sticker_again(&hash),
                Input::ShowStickersAgain => self.show_stickers_again(),
                Input::ThumbDone {
                    chat,
                    id,
                    thumb,
                    gone,
                } => self.thumb_done(chat, id, thumb, gone),
                Input::StickerSoundDone { chat, id, result } => {
                    self.sticker_sound_done(chat, id, result)
                }
                Input::NumberChecked { number, id } => self.number_checked(&number, id),
                Input::UsernameFound {
                    username,
                    found,
                    key_required,
                } => self.username_found(&username, found, key_required),
                Input::GroupCreated { id, name } => self.group_created(id, name),
                Input::ContactDeleted(id) => self.contact_deleted(&id),
                Input::AvatarDone { id, result } => self.avatar_done(id, result),
                Input::FullPicture { id, path } => self.emit.emit(&Event::FullPicture {
                    id: &id,
                    path: &path,
                }),
                Input::Archived { chat, archived } => {
                    let _ = self.store.set_archived(&chat, archived);
                    self.chats_changed();
                }
                Input::Locked { chat, locked } => {
                    let _ = self.store.set_locked(&chat, locked);
                    self.invalidate_stickers();
                    self.chats_changed();
                }
                Input::Muted { chat, until } => {
                    let _ = self.store.set_muted_until(&chat, until);
                    self.chats_changed();
                }
                Input::Groups(groups) => self.groups_listed(groups),
                Input::OwnProfile { about, username } => self.own_profile(about, username),
                Input::Rosters(result) => self.rosters_arrived(result),
                Input::Disappearing { chat, seconds, id } => {
                    // Changed here: the line ours says, as the phone's does.
                    // In groups, `E::GroupUpdate(Action::Ephemeral)` arrives on
                    // `urgent` and may have already updated the timer & filed its
                    // notice — avoid inserting a second duplicate notice.
                    if self.store.ephemeral(&chat) != seconds {
                        let at = now();
                        let notice_id = id
                            .filter(|id| !id.is_empty())
                            .unwrap_or_else(|| format!("disappearing-{at}"));
                        self.disappearing_set(&chat, seconds, at);
                        self.disappearing_notice(&chat, &notice_id, at, "You", seconds);
                    }
                }
                Input::Abouts {
                    chat,
                    asked,
                    abouts,
                } => self.abouts_fetched(&chat, &asked, abouts),
                Input::MemberLabels { chat, labels } => self.labels_learned(&chat, labels),
                Input::DetailsFetched { chat, extra } => self.details_fetched(chat, extra, true),
                Input::GroupsFetched(groups) => self.groups_fetched(groups),
                Input::AboutsAhead { asked, abouts } => {
                    self.keep_abouts(&asked, abouts);
                }
                Input::Privacy(settings) => self.privacy_told(settings),
                Input::PrivacyRefused { category, value } => {
                    self.privacy_asked.refused(&category, &value);
                }
                Input::PrivacyList {
                    category,
                    dhash,
                    people,
                } => self.privacy_list_arrived(&category, &dhash, people),
                Input::DefaultTimer(seconds) => {
                    let _ = self
                        .store
                        .set_meta(privacy::DEFAULT_TIMER, &seconds.to_string());
                }
                Input::ProfileSaved(what) => {
                    self.emit.emit(&Event::ProfileSaved { what });
                    self.get_profile();
                }
                Input::Blocklist(entries) => {
                    // By their number where it is known, as their chats are:
                    // WhatsApp lists them by their private ids.
                    let mut known = Vec::with_capacity(entries.len());
                    for (id, username) in entries {
                        let id = match id.parse::<Jid>() {
                            Ok(jid) => self.person_id(&jid).await,
                            Err(_) => id,
                        };
                        known.push((id, username));
                    }
                    self.blocked = known.iter().map(|(id, _)| id.clone()).collect();
                    for (canonical, username) in known {
                        let Some(handle) = username
                            .as_deref()
                            .map(|u| u.trim().trim_start_matches('@'))
                            .filter(|u| !u.is_empty())
                        else {
                            continue;
                        };
                        if !self.is_me(&canonical)
                            && self.store.contact(&canonical).is_none()
                            && self
                                .store
                                .name(&canonical)
                                .is_none_or(|name| name.is_empty() || name.starts_with('@'))
                        {
                            let _ = self.store.set_name(&canonical, &format!("@{handle}"));
                        }
                    }
                    self.send_blocked();
                    self.chats_changed();
                }
                Input::Blocked { chat, blocked } => {
                    if blocked {
                        self.blocked.insert(chat);
                    } else {
                        self.blocked.remove(&chat);
                    }
                    self.chats_changed();
                }
                Input::Notice(text) => self.emit.emit(&Event::Notice { text: &text }),
                Input::InviteLink { chat, link, reset } => self.emit.emit(&Event::InviteLink {
                    chat: &chat,
                    link: &link,
                    reset,
                }),
                Input::InviteInfo { code, found } => self.invite_info_found(&code, found),
                Input::GroupJoined { id, pending } => {
                    self.emit.emit(&Event::GroupJoined { id: &id, pending });
                    self.emit_chats();
                }
                Input::Community(input) => self.community_input(input),
                Input::GroupRenamed { chat, name } => self.group_renamed(&chat, &name),
                Input::JoinRequests { chat, requests } => {
                    self.join_requests_fetched(&chat, requests)
                }
                Input::GroupPictureSaved { chat, changed } => {
                    self.group_picture_saved(chat, changed)
                }
                Input::OwnLabel { chat, label } => self.own_label_set(chat, label),
                Input::DetailsRefresh(chat) => {
                    self.group_members.remove(&chat);
                    self.group_sizes.remove(&chat);
                    self.chat_details(chat);
                }
                Input::OfflineDue { generation } => {
                    if generation == self.presence_generation && !self.online_wanted {
                        self.announce_presence(false);
                    }
                }
                Input::EmitChats => {
                    self.chats_pending = false;
                    self.emit_chats();
                }
                Input::EmitCalls => {
                    self.calls_pending = false;
                    self.emit_calls();
                }
                Input::CallsReplayed(ok) => {
                    self.calls_replaying = false;
                    if ok {
                        let _ = self.store.set_meta(CALLS_REPLAYED, "1");
                    }
                }
                Input::RetryReadSync(generation) => {
                    if generation == self.read_sync.generation {
                        self.read_sync.retry_pending = false;
                        self.pump_read_sync();
                    }
                }
                Input::ReadReceiptsSent { chat, sent_ids, ok } => {
                    self.read_receipts_sent(&chat, &sent_ids, ok);
                }
                Input::FavoriteTold { change, result } => self.favorite_told(&change, result),
                Input::RetryFavorites(generation) => {
                    if generation == self.favorite_sync.generation {
                        self.favorite_sync.retry_pending = false;
                        self.pump_favorites();
                    }
                }
                Input::RetryReadReceipts(generation) => {
                    if generation == self.read_receipt_sync.generation {
                        self.read_receipt_sync.retry_pending = false;
                        self.pump_read_receipts();
                    }
                }
                Input::BackupExported { by_itself, outcome } => {
                    self.backup_exported(by_itself, outcome)
                }
                Input::BackupOpened(outcome) => self.backup_opened(outcome),
                Input::VoiceAudioReady { path, wav } => {
                    self.emit.emit(&Event::VoiceAudio {
                        path: &path,
                        wav: &wav,
                    });
                }
                Input::HistoryIdleCheck(idle_gen) => self.on_history_idle_check(idle_gen),
            }
        }
        self.history_settled();
        self.stop_bot().await;
    }

    fn status(&self, state: &str, detail: &str) {
        self.emit.emit(&Event::Status { state, detail });
    }

    async fn start_bot(&mut self) {
        #[cfg(feature = "demo")]
        if self.start_demo() {
            return;
        }
        self.status("connecting", "");
        self.codes_gone = false;
        self.link_code_gen
            .fetch_add(1, std::sync::atomic::Ordering::AcqRel);
        let bot = match self.build_bot(true).await {
            // Should the library ever refuse to wait for WinZap's saves,
            // connect as before rather than not at all.
            Err(Some(BotBuilderError::Client(
                whatsapp_rust::ClientBuilderError::UnsupportedDurabilityBackend(why),
            ))) => {
                log::warn!("Messages can't be saved before they're acknowledged: {why}");
                self.build_bot(false).await
            }
            other => other,
        };
        match bot {
            Ok(bot) => {
                let offers = call_offers::Offers(self.urgent.clone());
                self.offers = Some(bot.client().add_stanza_interceptor(Arc::new(offers)));
                bot.client()
                    .set_relay_datagram_dialer(Arc::new(call_socket::Roomy));
                let handle = bot.spawn();
                let client = handle.client();
                // Who we are, also for what the server kept while WinZap was
                // closed: it hands that over before it says we are connected.
                self.me = client.pn().map(|jid| jid.to_non_ad_string());
                self.me_lid = client.lid().map(|jid| jid.to_non_ad_string());
                self.client = Some(client);
                self.handle = Some(handle);
            }
            Err(Some(error)) => {
                self.status("failed", &format!("Couldn't start WhatsApp: {error}"))
            }
            // The session's own failure is already shown.
            Err(None) => {}
        }
    }

    /// The client over the saved session; `save_first` has the server keep
    /// each message until WinZap has saved it (save_first.rs).
    async fn build_bot(&mut self, save_first: bool) -> Result<Bot, Option<BotBuilderError>> {
        let path = self.dir.join("session.db");
        // Encrypted with the database key (vault.rs).
        let store = match crate::vault::open_session(&path, &self.key).await {
            Ok(store) => store,
            Err(error) => {
                self.status("failed", &format!("Couldn't open the session: {error}"));
                return Err(None);
            }
        };
        let turn = self
            .bot_gen
            .fetch_add(1, std::sync::atomic::Ordering::AcqRel)
            .wrapping_add(1);
        let mut builder = Bot::builder()
            .with_backend(store)
            // WinZap says when the user is online itself (see set_online):
            // left to the library, a WinZap left running in the tray would
            // show them online all day and keep the phone from notifying.
            .with_presence_policy(whatsapp_rust::PresencePolicy::Manual)
            // The name the phone lists under Linked devices.
            .with_device_props(self.device_props())
            .with_watched_ab_props([security::CODE_BY_ID])
            .with_event_handler(Forward {
                tx: self.urgent.clone(),
                turn,
                current: self.bot_gen.clone(),
            });
        if save_first {
            builder = builder
                .with_inbound_durability_hook(save_first::SaveFirst(self.urgent.clone()))
                .with_history_sync_durability_hook(history_parts::KeepHistory(self.urgent.clone()));
        }
        builder.build().await.map_err(Some)
    }

    /// A fresh client over the same session: after a logout, or when
    /// WhatsApp stops handing out pairing codes to the old one.
    async fn restart_bot(&mut self) {
        self.stop_bot().await;
        self.start_bot().await;
    }

    async fn stop_bot(&mut self) {
        self.bot_gen
            .fetch_add(1, std::sync::atomic::Ordering::AcqRel);
        self.client = None;
        if let Some(handle) = self.handle.take()
            && tokio::time::timeout(Duration::from_secs(5), handle.shutdown())
                .await
                .is_err()
        {
            log::warn!("the WhatsApp connection did not stop in time");
        }
    }

    async fn command(&mut self, command: Command) {
        match command {
            Command::GetMessages { chat, limit } => {
                self.send_messages(&chat, limit);
                self.refresh_labels(&chat);
            }
            Command::GetAvatar { id } => self.get_avatar(id),
            Command::GetFullPicture { id } => self.get_full_picture(id),
            Command::ArchiveChat { chat, archived } => self.archive_chat(chat, archived),
            Command::LockChat { chat, locked } => self.lock_chat(chat, locked),
            Command::Report { chat, id } => self.report(chat, id),
            Command::KeepMessage { chat, id, kept } => self.keep_message(chat, id, kept),
            Command::MuteChat { chat, muted } => self.mute_chat(chat, muted),
            Command::GetCalls => self.emit_calls(),
            Command::StartCall {
                chat,
                video,
                mic,
                speaker,
            } => self.start_call(&chat, video, mic, speaker),
            Command::StartGroupCall {
                chat,
                members,
                video,
                mic,
                speaker,
            } => self.start_group_call(&chat, &members, video, mic, speaker),
            Command::InviteToCall { people } => self.invite_to_call(&people),
            Command::RingAgain { person } => self.ring_again(&person),
            Command::AcceptCall {
                id,
                muted,
                camera,
                mic,
                speaker,
            } => self.accept_call(&id, muted, camera, mic, speaker),
            Command::DeclineCall { id } => self.decline_call(&id),
            Command::EndCall => self.end_call(),
            Command::MuteCall { muted } => self.mute_call(muted),
            Command::CallCamera { on } => self.call_camera(on),
            Command::CallScreen { on } => self.call_screen(on),
            Command::AnswerVideo { accept, camera } => self.answer_video(accept, camera),
            Command::CallReaction { emoji } => self.call_reaction(emoji),
            Command::CallRaiseHand { raised } => self.call_raise_hand(raised),
            Command::CallAdmit { user } => self.call_waiting_action(&user, true),
            Command::CallDeny { user } => self.call_waiting_action(&user, false),
            Command::CallApproval { enabled } => self.call_approval(enabled),
            Command::SetCallDevices { mic, speaker } => self.set_call_devices(mic, speaker),
            Command::CreateCallLink { media } => self.create_call_link(&media),
            Command::JoinCallLink {
                url,
                media,
                camera,
                approval,
                mic,
                speaker,
            } => self.join_call_link(&url, &media, camera, approval, mic, speaker),
            Command::GetCommunities => self.emit_communities(),
            Command::GetCommunity { community } => self.get_community(community),
            Command::CommunityGroupPreview { community, group } => {
                self.community_group_preview(community, group)
            }
            Command::JoinCommunityGroup { community, group } => {
                self.join_community_group(community, group)
            }
            Command::CreateCommunity { name, description } => {
                self.create_community(name, description)
            }
            Command::CreateCommunityGroup { community, name } => {
                self.create_community_group(community, name)
            }
            Command::LinkCommunityGroups { community, groups } => {
                self.link_community_groups(community, groups)
            }
            Command::ExitCommunity { community } => self.exit_community(community),
            Command::VotePoll { chat, id, options } => self.vote_poll(chat, id, options),
            Command::AnswerEvent { chat, id, answer } => self.answer_event(chat, id, answer),
            Command::EditMessage {
                chat,
                id,
                text,
                mentions,
            } => self.edit_message(chat, id, text, mentions),
            Command::GetAllMedia {
                tab,
                kind,
                skip,
                limit,
                order,
                query,
                locked,
            } => self.all_media(&tab, &kind, skip, limit, &order, &query, locked),
            Command::GetProfile => self.get_profile(),
            Command::GetMessageInfo { chat, id } => self.message_info(&chat, &id),
            Command::GetChatInfo { chat } => self.chat_info(&chat),
            Command::GetChatDetails { chat } => self.chat_details(chat),
            Command::PinChat { chat, pinned } => self.pin_chat(chat, pinned),
            Command::SendMedia(request) => self.send_media(request),
            Command::CreateList { name } => self.create_list(name),
            Command::RenameList { list, name } => self.rename_list(list, name),
            Command::DeleteList { list } => self.delete_list(list),
            Command::SetListChat { list, chat, on } => self.set_list_chat(list, chat, on),
            Command::SetOnline { online } => self.set_online(online),
            Command::SetBackground { on } => {
                self.background = on;
                if on {
                    self.store.shrink_memory();
                } else {
                    // Back in front: the list as it is now, at once.
                    self.emit_chats();
                }
            }
            Command::MarkRead { chat } => self.mark_read(&chat),
            Command::MarkPlayed { chat, id } => self.mark_played_here(&chat, &id),
            Command::GetMedia { chat, id, auto } => {
                // Gone from the server and not sent again by the phone: an
                // automatic download doesn't ask again each time the chat
                // opens (three downloads and a request to the phone apiece).
                if auto && let Some(&why) = self.media_failed.get(&(chat.clone(), id.clone())) {
                    self.emit.emit(&Event::MediaFailed {
                        chat: &chat,
                        id: &id,
                        why,
                    });
                } else {
                    self.get_media(chat, id, auto);
                }
            }
            Command::GetThumb { chat, id } => self.get_thumb(chat, id),
            Command::GetStickerSound { chat, id } => self.get_sticker_sound(chat, id),
            Command::React { chat, id, emoji } => self.react(chat, id, emoji),
            Command::FetchHistory { chat } => self.fetch_history(chat),
            Command::SetName { name } => self.set_name(name),
            Command::SetAbout {
                text,
                emoji,
                seconds,
            } => self.set_about(text, emoji, seconds),
            Command::SetPicture { path } => self.set_picture(path),
            Command::GetPrivacy => self.get_privacy(),
            Command::SetPrivacy { category, value } => self.set_privacy(category, value),
            Command::GetPrivacyList { category } => self.get_privacy_list(category),
            Command::GetSecurityCode { chat } => self.get_security_code(chat),
            Command::GetStorageStats { locked } => self.send_storage_stats(0, false, locked),
            Command::ClearMediaCache {
                chat,
                older_than_days,
                id,
                locked,
            } => self.clear_media_cache(chat, older_than_days, id, locked),
            Command::VacuumDatabase { locked } => self.vacuum_database(locked),
            Command::ExportBackup {
                path,
                password,
                made,
            } => self.export_backup(path, password, made),
            Command::ImportBackup { path, password } => self.import_backup(path, password),
            Command::SetPrivacyExcept {
                category,
                dhash,
                add,
                remove,
            } => self.set_privacy_except(category, dhash, add, remove),
            Command::SetDefaultTimer { seconds } => self.set_default_timer(seconds),
            Command::SetLinkPreviewsOff { off } => self.set_link_previews_off(off),
            Command::GetBlocked => self.send_blocked(),
            Command::GetChatMedia {
                chat,
                tab,
                before,
                before_id,
                limit,
            } => {
                let after = before.map(|ts| (ts, before_id.as_deref().unwrap_or_default()));
                let mut items = self
                    .store
                    .attachments(&chat, &tab, after, limit)
                    .unwrap_or_default();
                for item in &mut items {
                    item.sender_name = if item.from_me {
                        "You".to_owned()
                    } else if item.sender.is_empty() {
                        self.store.chat_name(&chat)
                    } else {
                        self.name_of(&item.sender)
                    };
                }
                let more = items.len() as u32 == limit;
                self.emit.emit(&Event::ChatMedia {
                    chat: &chat,
                    tab: &tab,
                    items,
                    more,
                    counts: self.store.attachment_counts(&chat),
                    starred: self.store.starred_count(&chat),
                    paged: before.is_some(),
                });
            }
            Command::AddMembers { chat, members } => self.add_members(chat, members),
            Command::GetAround { chat, id } => self.send_around(&chat, &id),
            Command::SendStoreSticker {
                chat,
                url,
                direct_path,
                media_key,
                file_sha256,
                file_enc_sha256,
                file_length,
                width,
                height,
                animated,
                reply_to,
            } => self.send_store_sticker(
                chat,
                compose::StoreSticker {
                    url,
                    direct_path,
                    media_key,
                    file_sha256,
                    file_enc_sha256,
                    file_length,
                    width,
                    height,
                    animated,
                },
                reply_to,
            ),
            Command::SendWebSticker {
                chat,
                path,
                reply_to,
            } => self.send_web_sticker(chat, path, reply_to),
            Command::SendCustomSticker {
                chat,
                frames_path,
                audio_path,
                reply_to,
            } => self.send_custom_sticker(chat, frames_path, audio_path, reply_to),
            Command::SendAgain {
                chat,
                from_chat,
                from_id,
                reply_to,
            } => self.send_again(chat, from_chat, from_id, reply_to),
            Command::GetKept { kind } => self.emit_kept(&kind),
            Command::SendContacts {
                chat,
                contacts,
                reply_to,
            } => self.send_contact_cards(chat, contacts, reply_to),
            Command::SendPoll {
                chat,
                question,
                options,
                multiple,
            } => self.send_poll(chat, question, options, multiple),
            Command::SendEvent(request) => self.send_event(request),
            Command::SendLocation(request) => self.send_location(request),
            Command::GetEmoji => self.emit_emoji(),
            Command::GetStickerInfo { chat, id } => self.sticker_info(&chat, &id),
            Command::SetFavoriteSticker { hash, on } => self.favorite_sticker(&hash, on),
            Command::SetSecurityNotices { on } => self.security_notices = on,
            Command::SetVideoCodec { on } => {
                let emit = self.emit.clone();
                crate::h264::turn(on, &self.dir.join("openh264"), move |state| {
                    emit.emit(&Event::VideoCodec {
                        state: state.name(),
                    });
                });
            }
            Command::SetUtcOffset { minutes } => {
                UTC_OFFSET_MINUTES.store(minutes, std::sync::atomic::Ordering::Relaxed);
            }
            Command::GetNewer { chat, after, limit } => {
                match self.store.messages_after(&chat, &after, limit, false) {
                    Ok(mut messages) => {
                        self.decorate(&chat, &mut messages);
                        let more = messages.len() as u32 == limit;
                        self.emit.emit(&Event::Newer {
                            chat: &chat,
                            messages,
                            more,
                        });
                    }
                    Err(error) => self.error(&format!("Couldn't read the chat: {error}")),
                }
            }
            Command::GroupMember {
                chat,
                member,
                action,
            } => self.group_member(chat, member, action),
            Command::GetInviteLink { chat, reset } => self.invite_link(chat, reset),
            Command::InviteInfo { code } => self.invite_info(code),
            Command::ResolveChat { id } => {
                let resolved = match id.parse::<Jid>() {
                    Ok(jid) => self.person_id(&jid).await,
                    Err(_) => id.clone(),
                };
                self.emit.emit(&Event::ChatResolved {
                    asked: &id,
                    id: &resolved,
                });
            }
            Command::JoinGroup { code } => self.join_group(code),
            Command::SetGroupSetting { chat, setting, on } => self.group_setting(chat, setting, on),
            Command::GetJoinRequests { chat } => self.get_join_requests(chat),
            Command::ResolveJoinRequests {
                chat,
                members,
                approve,
            } => self.resolve_join_requests(chat, members, approve),
            Command::SetGroupPicture { chat, path } => self.set_group_picture(chat, path),
            Command::ReportToAdmins { chat, id } => self.report_to_admins(chat, id),
            Command::SetGroupText { chat, what, text } => self.set_group_text(chat, what, text),
            Command::SetMemberLabel { chat, label } => self.set_own_label(chat, label),
            Command::MarkUnread { chat, unread } => self.mark_unread(chat, unread),
            Command::Block { chat, blocked } => self.block(chat, blocked),
            Command::DeleteChat { chat } => self.delete_chat(chat),
            Command::LeaveGroup { chat } => self.leave_group(chat),
            Command::ClearChat { chat, keep_starred } => self.clear_chat(chat, keep_starred),
            Command::MuteFor { chat, hours } => self.mute_for(chat, hours),
            Command::ExportChat { chat } => {
                if let Ok(mut messages) = self.store.messages(&chat, u32::MAX) {
                    self.decorate(&chat, &mut messages);
                    let name = self.store.chat_name(&chat);
                    self.emit.emit(&Event::Export {
                        chat: &chat,
                        name,
                        messages,
                    });
                }
            }
            Command::Search {
                query,
                chat,
                limit,
                people,
                spoken,
                kind,
                sender,
                from_ts,
                to_ts,
                locked,
                only,
            } => self.search(
                &query,
                chat.as_deref(),
                limit,
                &people,
                &spoken,
                crate::store::SearchFilter {
                    kind: kind.as_deref().filter(|s| !s.is_empty()),
                    sender: sender.as_deref().filter(|s| !s.is_empty()),
                    from_ts,
                    to_ts,
                    locked,
                    only,
                    among: None,
                },
            ),
            Command::GetFoundMedia { chat, ids } => self.send_found_media(&chat, &ids),
            Command::GetMap(request) => self.draw_map(request),
            Command::GetPlaceAddress { id, url, name } => self.find_address(id, url, name),
            Command::GetPlace { chat, id, at } => {
                let original = self.store.original(&chat, &id).ok().flatten();
                let url = original.as_ref().map(content::place_page);
                self.emit.emit(&Event::Place {
                    url: &url.unwrap_or_default(),
                    at: &at,
                });
            }
            Command::GetDayCounts { chat, times } => self.send_day_counts(&chat, &times),
            Command::MessageAt { chat, ts } => self.message_at(&chat, ts),
            Command::VoiceAudio { path } => {
                let inputs = self.inputs.clone();
                tokio::task::spawn_blocking(move || {
                    let wav = voice_wav(&path).unwrap_or_else(|error| {
                        log::info!("voice message not made into WAV: {error}");
                        String::new()
                    });
                    let _ = inputs.send(Input::VoiceAudioReady { path, wav });
                });
            }
            Command::SetDisappearing { chat, seconds } => self.set_disappearing(chat, seconds),
            Command::SendTyping { chat, state } => {
                if let (Some(client), Ok(jid), true, false) = (
                    self.client.clone(),
                    chat.parse::<Jid>(),
                    self.connected,
                    self.is_me(&chat),
                ) {
                    tokio::spawn(async move {
                        let chatstate = client.chatstate();
                        let result = match state.as_str() {
                            "typing" => chatstate.send_composing(&jid).await,
                            "recording" => chatstate.send_recording(&jid).await,
                            _ => chatstate.send_paused(&jid).await,
                        };
                        if let Err(error) = result {
                            log::debug!("typing not sent: {error}");
                        }
                    });
                }
            }
            Command::GetOlder {
                chat,
                before,
                limit,
            } => match self.store.messages_before(&chat, Some(&before), limit) {
                Ok(mut messages) => {
                    self.decorate(&chat, &mut messages);
                    let more = messages.len() as u32 == limit;
                    self.emit.emit(&Event::Older {
                        chat: &chat,
                        messages,
                        more,
                    });
                }
                Err(error) => self.error(&format!("Couldn't read the chat: {error}")),
            },
            Command::SendText {
                chat,
                text,
                reply_to,
                quote_chat,
                mentions,
                preview,
            } => self.send_text(chat, text, reply_to, quote_chat, mentions, preview),
            Command::PreviewLink { url } => self.preview_link(url),
            Command::PressButton {
                chat,
                id,
                button,
                text,
                index,
                card,
            } => self.press_button(chat, id, button, text, index, card),
            Command::GetOrder { chat, id } => self.get_order(chat, id),
            Command::MentionMembers { chat } => self.mention_members(&chat),
            Command::Star { chat, id, starred } => self.star(chat, id, starred),
            Command::GetContacts => self.send_contacts(),
            Command::CheckNumber { number } => self.check_number(number),
            Command::FindUsername { username, key } => self.find_username(username, key),
            Command::CreateGroup { name, members } => self.create_group(name, members),
            Command::SaveContact {
                number,
                first_name,
                last_name,
            } => self.save_contact(number, first_name, last_name),
            Command::DeleteContact { id } => self.delete_contact(id),
            Command::GetPicturesToRead { most } => self.send_pictures_to_read(most),
            Command::PictureRead { chat, id, text } => self.picture_read(&chat, &id, &text),
            Command::GetStarred { chat, locked } => self.send_starred(&chat, locked),
            Command::GetThread { chat, id } => self.send_thread(&chat, &id),
            Command::PinMessage { chat, id, days } => self.pin_message(chat, id, days),
            Command::Resend { id } => self.resend(&id),
            Command::DeleteMessage { chat, id, everyone } => {
                self.delete_message(chat, id, everyone)
            }
            Command::GetPinnedMessage { chat } => self.emit_pinned_message(&chat),
            Command::Forward {
                chat,
                id,
                to,
                caption,
            } => self.forward(&chat, &id, to, caption),
            Command::Suspend => self.suspend_connection(),
            Command::Reconnect { force } => self.reconnect_connection(force),
            Command::LinkByPhone { number } => self.link_by_phone(number),
            Command::LinkByCode {} => self.link_by_code().await,
            Command::LinkAgain {} => self.link_again().await,
            Command::Logout => {
                // Tell WhatsApp if reachable, then always wipe local archive and session.
                if let Some(client) = self.client.clone() {
                    let _ = tokio::time::timeout(Duration::from_secs(5), client.logout()).await;
                }
                self.logged_out().await;
            }
        }
    }

    /// System is entering sleep/hibernate: pause the WhatsApp session cleanly
    /// so Modern Standby wake slices do not climb Fibonacci backoff (up to 15 min),
    /// and so resume can reconnect immediately.
    fn suspend_connection(&mut self) {
        use std::sync::atomic::Ordering;
        let Some(client) = self.client.clone() else {
            return;
        };
        if self.pairing {
            return;
        }
        let op_gen = self.conn_op_gen.fetch_add(1, Ordering::SeqCst) + 1;
        log::info!(
            "suspend_connection: op_gen={op_gen} connected={} paused={} offline_syncing={}",
            self.connected,
            client.is_paused(),
            self.offline_syncing
        );
        self.went_offline();
        self.connected = false;
        self.offline_syncing = false;
        self.online_sent = None;
        self.status("disconnected", "suspending");
        let lock = self.conn_op_lock.clone();
        let gen_cell = self.conn_op_gen.clone();
        tokio::spawn(async move {
            let _guard = lock.lock().await;
            // If a newer Reconnect already landed before we started pausing, bail out
            // so we never leave the session paused after wake.
            if gen_cell.load(Ordering::SeqCst) != op_gen {
                log::info!("suspend_connection: skipping stale pause op_gen={op_gen}");
                return;
            }
            if !client.is_paused() {
                client.pause().await;
            }
        });
    }

    /// System woke from sleep, network recovered, or WinZap returned to foreground
    /// while disconnected: resume a paused session or break reconnect backoff without
    /// ever tearing down an active post-wake offline message drain.
    fn reconnect_connection(&mut self, force: bool) {
        use std::sync::atomic::Ordering;
        let Some(client) = self.client.clone() else {
            return;
        };
        if self.pairing {
            return;
        }
        let paused = client.is_paused();
        let socket_up = client.is_socket_connected();
        let logged_in = client.is_logged_in();
        log::info!(
            "reconnect_connection: force={force} connected={} paused={paused} socket_up={socket_up} logged_in={logged_in} offline_syncing={}",
            self.connected,
            self.offline_syncing
        );

        // Never kill an active offline backlog drain — whatsapp-rust holds Event::Connected
        // until wait_for_offline_delivery_end() completes, so `self.connected` is still false
        // while missed messages are actively streaming in.
        if self.offline_syncing {
            return;
        }

        // Non-forced nudges (follow-up network timer, tray click, window focus) must never
        // tear down a socket that is already connected or logged in.
        if !force && !paused && (self.connected || socket_up || logged_in) {
            return;
        }

        // Non-forced nudges debounce for 10s; forced wake/network-available nudges
        // only coalesce duplicate OS bursts (1.5s) so a Wi-Fi connect event arriving
        // 2-5s after Modern Standby wake is never dropped.
        let debounce = if force {
            Duration::from_millis(1500)
        } else {
            Duration::from_secs(10)
        };
        if !paused
            && let Some(last) = self.last_reconnect_at
            && last.elapsed() < debounce
        {
            return;
        }

        self.last_reconnect_at = Some(Instant::now());
        self.connected = false;
        self.offline_syncing = false;
        self.online_sent = None;
        self.status(
            "disconnected",
            if paused { "resuming" } else { "reconnecting" },
        );

        let op_gen = self.conn_op_gen.fetch_add(1, Ordering::SeqCst) + 1;
        let lock = self.conn_op_lock.clone();
        let gen_cell = self.conn_op_gen.clone();
        tokio::spawn(async move {
            let _guard = lock.lock().await;
            if gen_cell.load(Ordering::SeqCst) != op_gen {
                log::info!("reconnect_connection: skipping stale reconnect op_gen={op_gen}");
                return;
            }
            if client.is_paused() {
                client.resume();
                return;
            }
            // If the socket is already freshly logged in by the time we got the lock and
            // this wasn't a forced wake over a dead pre-sleep socket, leave it running.
            if !force && (client.is_socket_connected() || client.is_logged_in()) {
                return;
            }
            client.pause().await;
            if gen_cell.load(Ordering::SeqCst) == op_gen {
                client.resume();
            }
        });
    }

    fn send_messages(&self, chat: &str, limit: u32) {
        match self.store.messages(chat, limit) {
            Ok(mut messages) => {
                self.decorate(chat, &mut messages);
                outbox::among(&mut messages, self.outbox.of_chat(chat));
                self.emit.emit(&Event::Messages {
                    chat,
                    messages,
                    start: self.store.history_whole(chat),
                });
            }
            Err(error) => self.error(&format!("Couldn't read the chat: {error}")),
        }
    }

    pub(super) fn invalidate_stickers(&mut self) {
        self.cached_stickers = None;
        self.stickers_fetched_ahead = false;
    }

    /// The messages around one, for a jump to it: a short stretch, not the
    /// whole chat, so the chat lands on it at once.
    fn send_around(&self, chat: &str, id: &str) {
        match self
            .store
            .messages_around(chat, id, AROUND_BEFORE, AROUND_AFTER)
        {
            Ok((mut messages, older, newer)) => {
                self.decorate(chat, &mut messages);
                self.emit.emit(&Event::Around {
                    chat,
                    id,
                    messages,
                    older,
                    newer,
                });
            }
            Err(error) => self.error(&format!("Couldn't read the chat: {error}")),
        }
    }

    /// A message's thread, as the chat shows its messages.
    fn send_thread(&self, chat: &str, id: &str) {
        match self.store.thread(chat, id, 400) {
            Ok((mut messages, partial)) => {
                self.decorate(chat, &mut messages);
                let root = messages
                    .iter()
                    .find(|message| {
                        !messages.iter().any(|other| {
                            other.id == message.quote_id && !message.quote_id.is_empty()
                        })
                    })
                    .map(|message| message.id.clone())
                    .unwrap_or_default();
                self.emit.emit(&Event::Thread {
                    chat,
                    id,
                    root: &root,
                    partial,
                    messages,
                });
            }
            Err(error) => self.error(&format!("Couldn't read the thread: {error}")),
        }
    }

    /// Names in mentions and quotes, and the reactions, for messages read
    /// from the archive.
    fn decorate(&self, chat: &str, messages: &mut [Message]) {
        let mut reactions = self.store.chat_reactions(chat).unwrap_or_default();
        let polls = if messages
            .iter()
            .any(|message| matches!(message.kind.as_str(), "poll" | "event"))
        {
            self.store.chat_poll_votes(chat).unwrap_or_default()
        } else {
            Default::default()
        };
        for message in messages.iter_mut() {
            let options: Vec<String> = match message.kind.as_str() {
                "poll" => message.caption.lines().map(str::to_owned).collect(),
                // An event's answers, counted as a poll's votes.
                "event" => polls::EVENT_ANSWERS.map(str::to_owned).to_vec(),
                _ => continue,
            };
            let votes = polls
                .get(&message.id)
                .map(Vec::as_slice)
                .unwrap_or_default();
            message.votes = self.poll_tally(&options, votes);
        }
        for message in messages {
            self.name_mentions(message);
            if !message.quote_id.is_empty()
                && message.quote_kind.is_empty()
                && message.quote_thumb.is_empty()
                && message.quote_media_path.is_empty()
                && let Ok(Some(original)) = self.store.original(chat, &message.id)
                && !original.proto.is_empty()
                && let Some((kind, thumb)) = content::quoted_media_from_proto(&original.proto)
            {
                message.quote_kind = kind;
                message.quote_thumb = thumb;
            }
            // A voice message the archive doesn't have: as the reply says it.
            if message.quote_kind == "audio"
                && message.quote_duration == 0
                && let Ok(Some(original)) = self.store.original(chat, &message.id)
            {
                message.quote_duration = content::quoted_length_from_proto(&original.proto);
            }
            self.show_album_quoted(message);
            if let Some(given) = reactions.remove(&message.id) {
                message.reactions = self.shown_reactions(given);
            }
            self.count_thread(chat, message);
        }
    }

    /// A message's replies as its pill says them: on the message a thread
    /// starts from (one answering nothing, or a message not kept), every
    /// reply in the thread and who sent the newest; none on one in the
    /// middle of a thread (its thread's first message shows them).
    fn count_thread(&self, chat: &str, message: &mut Message) {
        if message.replies == 0 {
            return;
        }
        let starts =
            message.quote_id.is_empty() || !self.store.has_message(chat, &message.quote_id);
        if !starts {
            message.replies = 0;
            return;
        }
        if let Ok(thread) = self.store.thread_summary(chat, &message.id, 400) {
            message.replies = thread.count;
            message.repliers = self.repliers(chat, thread.people);
        }
    }

    /// Those who wrote in a thread, as the pill shows them: a few, us once
    /// however our messages are filed.
    fn repliers(&self, chat: &str, people: Vec<(String, bool)>) -> Vec<Replier> {
        let mut shown: Vec<Replier> = Vec::new();
        for (sender, ours) in people {
            let replier = if ours || self.is_me(&sender) {
                Replier { name: "You".to_owned(), mine: true, ..Replier::default() }
            } else if sender.is_empty() {
                // A person's chat: they sent it.
                Replier { id: chat.to_owned(), name: self.store.chat_name(chat), mine: false }
            } else {
                Replier { name: self.name_of(&sender), id: sender, mine: false }
            };
            if !shown.contains(&replier) {
                shown.push(replier);
            }
            if shown.len() == 3 {
                break;
            }
        }
        shown
    }

    fn send_text(
        &mut self,
        chat: String,
        text: String,
        reply_to: Option<String>,
        quote_chat: Option<String>,
        mentions: Vec<String>,
        preview: Option<link_preview::SentPreview>,
    ) {
        let text = text.trim().to_owned();
        if text.is_empty() {
            return;
        }
        if chat.parse::<Jid>().is_err() {
            return self.error("This chat has no usable WhatsApp ID");
        }
        // Replying to a chat reads it (no-op when already read).
        self.mark_read(&chat);
        let from = quote_chat.clone().unwrap_or_else(|| chat.clone());
        let quote = reply_to
            .and_then(|id| self.quote(&from, &id))
            .map(|mut context| {
                // A private reply says which group the message was in.
                if quote_chat.is_some() {
                    context.remote_jid = Some(from.clone());
                }
                context
            });
        let mentions: Vec<String> = mentions
            .into_iter()
            .filter(|id| id.parse::<Jid>().is_ok())
            .collect();
        let mut message = match (quote, mentions.is_empty()) {
            (Some(mut context), _) => {
                context.mentioned_jid = mentions;
                wa::Message::text_with_context(text, context)
            }
            (None, false) => {
                let mut context = wa::ContextInfo::default();
                context.mentioned_jid = mentions;
                wa::Message::text_with_context(text, context)
            }
            (None, true) => wa::Message::text(text),
        };
        // Its link's preview, as shown above the box (unless turned off).
        let preview = preview.filter(|preview| {
            !preview.title.is_empty()
                && self.store.meta(privacy::LINK_PREVIEWS_OFF).as_deref() != Some("1")
        });
        if let Some(preview) = &preview {
            link_preview::attach_preview(&mut message, preview);
        }
        // In a chat with disappearing messages, ours disappear too.
        let expiration = self.store.ephemeral(&chat);
        if expiration > 0 {
            use whatsapp_rust::wacore::proto_helpers::MessageExt as _;
            message.set_ephemeral_expiration(expiration);
        }
        let with = outbox::With {
            picture: preview
                .map(|preview| preview.full)
                .filter(|full| !full.is_empty()),
            ..outbox::With::default()
        };
        self.send_ready(chat, message, with);
    }

    /// What a reply carries about the message it answers: its id, who wrote
    /// it and the message itself, so the other side can show it.
    fn quote(&self, chat: &str, id: &str) -> Option<wa::ContextInfo> {
        let original = self.store.original(chat, id).ok()??;
        let quoted = original_message(&original)?;
        let sender = if original.from_me {
            self.me.clone()?
        } else if original.sender.is_empty() {
            // Someone else's message in a direct chat.
            chat.to_owned()
        } else {
            original.sender
        };
        let mut context = wa::ContextInfo::default();
        context.stanza_id = Some(id.to_owned());
        context.participant = Some(sender);
        context.quoted_message =
            whatsapp_rust::waproto::protobuf::MessageField::some(*quoted.prepare_for_quote());
        Some(context)
    }

    fn forward(&mut self, chat: &str, id: &str, to: Vec<String>, caption: Option<String>) {
        let Some(original) = self
            .store
            .original(chat, id)
            .ok()
            .flatten()
            .and_then(|original| original_message(&original))
        else {
            return self.error("This message can't be forwarded yet");
        };
        let prepared = caption.map(|cap| {
            let mut forwarded = original.get_base_message().prepare_for_forward();
            let text = Some(cap.trim().to_owned()).filter(|s| !s.is_empty());
            if let Some(image) = forwarded.image_message.as_option_mut() {
                image.caption = text;
            } else if let Some(video) = forwarded.video_message.as_option_mut() {
                video.caption = text;
            } else if let Some(document) = forwarded.document_message.as_option_mut() {
                document.caption = text;
            }
            forwarded
        });
        for target in to {
            if target.parse::<Jid>().is_err() {
                continue;
            }
            let expiration = self.store.ephemeral(&target);
            let mut prepared = prepared.clone();
            if expiration > 0 {
                use whatsapp_rust::wacore::proto_helpers::MessageExt as _;
                let mut msg =
                    prepared.unwrap_or_else(|| original.get_base_message().prepare_for_forward());
                msg.set_ephemeral_expiration(expiration);
                prepared = Some(msg);
            }
            // Media is sent from WhatsApp's copy, not uploaded again. A sound
            // sticker keeps its wrapper, which the library's own forward
            // leaves off.
            let message =
                prepared.unwrap_or_else(|| original.get_base_message().prepare_for_forward());
            if !self.send_ready(target, wrap_sound_sticker(message), outbox::With::default()) {
                self.error("This message can't be forwarded yet");
            }
        }
    }

    async fn whatsapp(&mut self, event: &wa_events::Event) {
        use wa_events::Event as E;
        match event {
            E::PairingQrCode(qr) => match qr_modules(&qr.code) {
                Some((size, modules)) => {
                    self.pairing = true;
                    self.status("pairing", "");
                    self.emit.emit(&Event::Qr { size, modules });
                }
                None => self.error("Couldn't draw the pairing code"),
            },
            E::PairingQrCodesExhausted(exhausted) => {
                if exhausted.disconnected {
                    self.restart_bot().await;
                } else {
                    // A code to type is out, over this same connection.
                    self.codes_gone = true;
                }
            }
            E::PairingCode(code) => self.emit.emit(&Event::LinkCode {
                code: &code.code,
                seconds: code.timeout.as_secs(),
            }),
            E::PairingCodeRefresh(_) => {
                self.emit.emit(&Event::LinkCodeFailed { why: "expired" });
            }
            E::PairSuccess(_) => {
                self.pairing = false;
                self.status("paired", "");
                // Fresh link: whatsapp-rust runs its own Initial App State Sync
                // across all collections, so skip one-time legacy upgrade replays.
                for key in [
                    CONTACTS_REPLAYED,
                    SETTINGS_REPLAYED,
                    SETTINGS_REBUILD_TRIED,
                    DELETIONS_REPLAYED,
                    STARS_REPLAYED,
                    CALLS_REPLAYED,
                    FAVORITE_STICKERS_REPLAYED,
                ] {
                    let _ = self.store.set_meta(key, "1");
                }
                self.status("connecting", "Linked. Loading your chats");
            }
            E::Connected(_) => {
                log::info!("WhatsApp connected");
                self.back_online();
                if let Some(client) = &self.client {
                    let id = client.pn().map(|jid| jid.to_non_ad_string());
                    self.me = id.clone();
                    self.me_lid = client.lid().map(|jid| jid.to_non_ad_string());
                    self.emit.emit(&Event::Me {
                        id: id.unwrap_or_default(),
                        name: client.push_name(),
                    });
                }
                self.pairing = false;
                self.connected = true;
                self.offline_syncing = false;
                self.stickers_fetched_ahead = false;
                self.media_failed.clear();
                about::reset_old_about_timeouts();
                self.online_sent = None;
                self.announce_presence(self.online_wanted);
                self.status("connected", "");
                self.emit_chats();
                // Changed on the phone while WinZap was closed: the sidebar has it.
                if let Some(me) = self.me.clone() {
                    self.get_avatar(me);
                }
                // Flush reads and live receipts made while offline immediately.
                self.read_receipt_sync.reset_retry();
                self.favorite_sync.reset_retry();
                self.read_sync.reset_retry();
                self.pump_favorites();
                self.pump_read_receipts();
                self.pump_read_sync();
                self.send_waiting();
                for (chat, id) in std::mem::take(&mut self.played_waiting) {
                    self.mark_played_here(&chat, &id);
                }
                self.take_up_history_left();
                self.replay_contacts();
                self.replay_deletions();
                self.replay_calls();
                self.refresh_lists();
                self.read_blocklist();
                self.ask_about_chats();
                self.get_privacy();
            }
            E::OfflineSyncPreview(preview) => {
                log::info!(
                    "Offline sync started: total={} messages={} receipts={} notifications={}",
                    preview.total,
                    preview.messages,
                    preview.receipts,
                    preview.notifications
                );
                self.offline_syncing = true;
            }
            E::OfflineSyncCompleted(done) => {
                log::info!("Offline sync completed: count={}", done.count);
                self.offline_syncing = false;
                self.emit_chats();
                self.emit_calls();
            }
            E::OfflineSyncInterrupted(interrupted) => {
                log::warn!(
                    "Offline sync interrupted: delivered={} total={}",
                    interrupted.delivered,
                    interrupted.total
                );
                self.offline_syncing = false;
            }
            E::Presence(presence) => {
                use whatsapp_rust::types::presence::PresenceStatus;
                // Often said of the person's LID: told by the number the
                // chat is known by.
                let id = self.person_id(&presence.from).await;
                self.emit.emit(&Event::Presence {
                    id: &id,
                    online: presence.status == PresenceStatus::Available,
                    last_seen: presence.last_seen.map(|when| when.as_secs()),
                });
            }
            // A sticker made a favourite (or not) on the phone.
            E::IdentityChange(change) => self.identity_changed(change),
            E::DisableLinkPreviewsUpdate(update) => {
                let off = if update.previews_disabled { "1" } else { "0" };
                let _ = self.store.set_meta(privacy::LINK_PREVIEWS_OFF, off);
            }
            E::GroupUpdate(update) => {
                use whatsapp_rust::wacore::stanza::groups::GroupNotificationAction as Action;
                // It carries the name of who did it, maybe one who never
                // wrote here.
                if let (Some(who), Some(name)) = (&update.participant, &update.notify) {
                    if let Some(number) = &update.participant_pn {
                        self.learn_alias(who, number);
                    }
                    self.goes_by(&self.chat_id(who), name);
                }
                // Who is in it is asked for again when it is needed: how many
                // have to have read a message of ours, and who can be mentioned.
                if matches!(
                    update.action.as_ref(),
                    Action::Add { .. } | Action::Remove { .. } | Action::Modify { .. }
                ) {
                    let chat = self.chat_id(&update.group_jid);
                    self.group_members.remove(&chat);
                    self.group_sizes.remove(&chat);
                    self.rosters_fresh = false;
                }
                // A group's disappearing messages changed (by an admin, or by
                // us on the phone): the line the group shows for it. The same
                // change made here was filed already, and isn't again.
                if let Action::Ephemeral { expiration, .. } = update.action.as_ref() {
                    let chat = self.chat_id(&update.group_jid);
                    let seconds = *expiration;
                    if self.store.ephemeral(&chat) != seconds {
                        let at = update.timestamp.as_secs();
                        let who = match update.participant.as_ref() {
                            Some(jid) => self.name_of(&self.chat_id(jid)),
                            None => "An admin".to_owned(),
                        };
                        let id = update
                            .notification_id
                            .clone()
                            .unwrap_or_else(|| format!("disappearing-{at}"));
                        self.disappearing_set(&chat, seconds, at);
                        self.disappearing_notice(&chat, &id, at, &who, seconds);
                    }
                }
            }
            E::DisappearingModeChanged(change) => {
                let id = self.chat_id(&change.from);
                if self.is_me(&id) {
                    let _ = self
                        .store
                        .set_meta(privacy::DEFAULT_TIMER, &change.duration.to_string());
                }
            }
            E::BusinessStatusUpdate(update) => {
                use wa_events::BusinessUpdateType;
                let jid = update.target_jid.as_ref().unwrap_or(&update.jid);
                let chat = self.chat_id(jid);
                match update.update_type {
                    BusinessUpdateType::RemovedAsBusiness => {
                        if self.store.set_verified(&chat, false).unwrap_or(false) {
                            self.chats_changed();
                        }
                    }
                    BusinessUpdateType::VerifiedNameChanged => {
                        if let Some(name) = update
                            .verified_name
                            .as_deref()
                            .map(str::trim)
                            .filter(|name| !name.is_empty())
                            && self.store.contact(&chat).is_none()
                            && self.store.name(&chat).as_deref() != Some(name)
                        {
                            let _ = self.store.set_name(&chat, name);
                            self.chats_changed();
                        }
                        self.refresh_business_verification(jid.clone());
                    }
                    _ => {}
                }
            }
            E::UsernameSet(update) => {
                let chat = self.chat_id(&update.lid);
                let handle = update.username.trim().trim_start_matches('@');
                if !self.is_me(&chat)
                    && !handle.is_empty()
                    && self.store.contact(&chat).is_none()
                    && self
                        .store
                        .name(&chat)
                        .is_none_or(|name| name.is_empty() || name.starts_with('@'))
                {
                    let formatted = format!("@{handle}");
                    if self.store.name(&chat).as_deref() != Some(formatted.as_str()) {
                        let _ = self.store.set_name(&chat, &formatted);
                        self.chats_changed();
                    }
                }
            }
            E::UsernameDelete(update) => {
                let chat = self.chat_id(&update.lid);
                if !self.is_me(&chat)
                    && let Some(display) = update
                        .display_name
                        .as_deref()
                        .map(str::trim)
                        .filter(|name| !name.is_empty())
                    && self.store.contact(&chat).is_none()
                    && self.store.name(&chat).is_some_and(|name| name.starts_with('@'))
                {
                    let _ = self.store.set_name(&chat, display);
                    self.chats_changed();
                }
            }
            E::OwnUsernameUpdate(update) => {
                if let Some(info) = &update.info {
                    let username = info
                        .username
                        .as_deref()
                        .map(|u| u.trim().trim_start_matches('@').to_owned())
                        .unwrap_or_default();
                    self.own_profile(None, Some(username));
                } else {
                    self.get_profile();
                }
            }
            E::FavoriteStickerUpdate(update) => {
                self.favorite_elsewhere(update);
            }
            E::ChatPresence(update) => {
                use whatsapp_rust::types::presence::ChatActivity;
                let source = &update.source;
                let chat = if source.is_group {
                    self.chat_id(&source.chat)
                } else {
                    self.person_id(&source.chat).await
                };
                let (who, sender) = if source.is_group {
                    let sender = self.person_id(&source.sender).await;
                    // Our own typing, on the phone: not shown, as WhatsApp.
                    if self.is_me(&sender) {
                        return;
                    }
                    (first_name(&self.name_of(&sender)), sender)
                } else {
                    (String::new(), String::new())
                };
                // Nobody types in our own chat but us.
                if self.is_me(&chat) {
                    return;
                }
                let state = match update.state {
                    ChatActivity::Typing => "typing",
                    ChatActivity::RecordingAudio => "recording",
                    _ => "",
                };
                self.emit.emit(&Event::Typing {
                    chat: &chat,
                    who: &who,
                    sender: &sender,
                    state,
                });
            }
            E::Disconnected(disconnected) => {
                log::info!("WhatsApp disconnected: {}", disconnected.reason);
                self.went_offline();
                self.connected = false;
                self.offline_syncing = false;
                self.online_sent = None;
                self.status("disconnected", &disconnected.reason.to_string());
            }
            E::ServerAck(ack) => {
                if ack.class.as_deref().is_none_or(|class| class == "message") {
                    self.answered(&ack.id, ack.error.as_deref());
                }
            }
            E::LoggedOut(_) => self.logged_out().await,
            E::StreamReplaced(_) => {
                self.error("Another WhatsApp Web session replaced this one");
            }
            E::TemporaryBan(ban) => self.status(
                "failed",
                &format!(
                    "WhatsApp has temporarily blocked this account ({:?})",
                    ban.code
                ),
            ),
            E::ClientOutdated(_) => {
                self.status("failed", "WhatsApp rejected this version of the app");
            }
            E::MarkChatAsReadUpdate(update) => {
                let chat = self.chat_id(&update.jid);
                if update.action.read.unwrap_or(true) {
                    let through = update
                        .action
                        .message_range
                        .as_option()
                        .and_then(|range| range.last_message_timestamp);
                    let _ = match through {
                        // Messages newer than what the phone read stay unread.
                        Some(through) => self.store.mark_read_through(&chat, seconds(through)),
                        None => self.store.mark_read(&chat),
                    };
                    if matches!(self.store.unread_state(&chat), Ok(Some((0, _)))) {
                        let _ = self.store.clear_read_receipts(&chat);
                    }
                    self.emit.emit(&Event::Elsewhere { chat: &chat, at: 0 });
                } else {
                    let _ = self.store.set_marked_unread(&chat, true);
                }
                self.chats_changed();
            }
            E::Receipt(receipt) if receipt.r#type == ReceiptType::PlayedSelf => {
                // A voice message played on one of our other devices.
                if let Some(alt) = &receipt.source.sender_alt {
                    self.learn_alias(&receipt.source.sender, alt);
                    self.learn_alias(alt, &receipt.source.sender);
                }
                let chat = if receipt.source.chat.is_group() {
                    self.chat_id(&receipt.source.chat)
                } else {
                    self.person_id(&receipt.source.chat).await
                };
                let ids: Vec<String> = receipt
                    .message_ids
                    .iter()
                    .map(|id| id.to_string())
                    .collect();
                self.heard(&chat, &ids);
            }
            E::Receipt(receipt) if receipt.r#type == ReceiptType::EncRekeyRetry => {
                // The library leaves it unanswered: they hear nothing of us
                // till the call's next key.
                log::warn!("a group's call: a phone couldn't open our key, and asks for it again");
            }
            E::Receipt(receipt) if receipt.r#type == ReceiptType::ReadSelf => {
                // Read on one of our other devices, the phone most likely.
                let chat = if receipt.source.chat.is_group() {
                    self.chat_id(&receipt.source.chat)
                } else {
                    self.person_id(&receipt.source.chat).await
                };
                let ids: Vec<String> = receipt
                    .message_ids
                    .iter()
                    .map(|id| id.to_string())
                    .collect();
                let at = self.used_elsewhere_at(receipt);
                self.read_on_other_device(&chat, &ids, at);
            }
            E::Receipt(receipt) => {
                let status = match receipt.r#type {
                    // An inactive device still got it.
                    ReceiptType::Delivered | ReceiptType::Inactive => DELIVERED,
                    ReceiptType::Read | ReceiptType::Played => READ,
                    _ => return,
                };
                // A member named by private id comes with their number too.
                if let Some(alt) = &receipt.source.sender_alt {
                    self.learn_alias(&receipt.source.sender, alt);
                    self.learn_alias(alt, &receipt.source.sender);
                }
                let chat = if receipt.source.chat.is_group() {
                    self.chat_id(&receipt.source.chat)
                } else {
                    self.person_id(&receipt.source.chat).await
                };
                // A receipt for an edit of ours counts for the message it
                // changed (readers' phones name the edit, not the message).
                let ids: Vec<String> = receipt
                    .message_ids
                    .iter()
                    .map(|id| {
                        self.store
                            .edited_id(&chat, id.as_str())
                            .unwrap_or_else(|| id.to_string())
                    })
                    .collect();
                if chat.ends_with("@g.us") {
                    let member = self.person_id(&receipt.source.sender).await;
                    if self.is_me(&member) {
                        // Our own read or play, from the phone, in a group: it comes in
                        // a bundle of readers and isn't marked as ReadSelf/PlayedSelf.
                        if matches!(receipt.r#type, ReceiptType::Read | ReceiptType::Played) {
                            let raw_ids: Vec<String> = receipt
                                .message_ids
                                .iter()
                                .map(|id| id.to_string())
                                .collect();
                            if receipt.r#type == ReceiptType::Played {
                                self.heard(&chat, &raw_ids);
                            }
                            let at = self.used_elsewhere_at(receipt);
                            self.read_on_other_device(&chat, &raw_ids, at);
                        }
                        return;
                    }
                    let at = receipt.timestamp.as_secs();
                    for id in &ids {
                        // Record the receipt even if our message isn't archived yet
                        // (e.g., optimistic send in flight, or phone self-fanout
                        // arriving after the offline receipt). Reconciled once filed.
                        self.received(id);
                        if !self.store.is_from_other(&chat, id.as_str()) {
                            let _ = self.store.add_group_receipt(
                                &chat,
                                id.as_str(),
                                &member,
                                status,
                                at,
                            );
                            if receipt.r#type == ReceiptType::Played {
                                let _ = self.store.mark_played(&chat, id.as_str(), &member, at);
                            }
                            if self.store.is_mine(&chat, id.as_str()) {
                                self.settle_group_status(&chat, id.as_str());
                                // Ours played (a view once message opened):
                                // it says so, as WhatsApp's "Opened".
                                if receipt.r#type == ReceiptType::Played {
                                    self.heard(&chat, std::slice::from_ref(id));
                                }
                                self.emit.emit(&Event::Receipt { chat: &chat, id });
                            }
                        }
                    }
                } else {
                    let sender = self.person_id(&receipt.source.sender).await;
                    if receipt.r#type == ReceiptType::Played
                        && (receipt.source.is_from_me || self.is_me(&sender) || self.is_me(&chat))
                    {
                        self.heard(&chat, &ids);
                        if !self.is_me(&chat) {
                            let at = self.used_elsewhere_at(receipt);
                            self.read_on_other_device(&chat, &ids, at);
                            return;
                        }
                    }
                    let at = receipt.timestamp.as_secs();
                    for id in &ids {
                        let key = (chat.clone(), id.clone());
                        if self.outbox.holds(id) {
                            let entry = self.pending_receipts.entry(key).or_insert(0);
                            *entry = (*entry).max(status);
                            if receipt.r#type == ReceiptType::Played {
                                let _ = self.store.mark_played(&chat, id.as_str(), &chat, at);
                            }
                            let _ =
                                self.store
                                    .add_group_receipt(&chat, id.as_str(), &chat, status, at);
                            self.received(id);
                            continue;
                        }
                        // A voice message played: kept for its info's "Played".
                        // Also keep the receipt's own time even if our message hasn't
                        // finished filing yet (e.g. phone self-fanout offline drain).
                        if !self.store.is_from_other(&chat, id.as_str()) {
                            if receipt.r#type == ReceiptType::Played {
                                let _ = self.store.mark_played(&chat, id.as_str(), &chat, at);
                                // Ours played by them (a view once message
                                // opened): it says so, as WhatsApp's "Opened".
                                self.heard(&chat, std::slice::from_ref(id));
                            }
                            let _ =
                                self.store
                                    .add_group_receipt(&chat, id.as_str(), &chat, status, at);
                            self.emit.emit(&Event::Receipt { chat: &chat, id });
                        }
                        for moved in self
                            .store
                            .advance_status(&chat, id.as_str(), status)
                            .unwrap_or_default()
                        {
                            // For Message info: when the other person got it.
                            let _ = self
                                .store
                                .add_group_receipt(&chat, &moved, &chat, status, at);
                            self.emit.emit(&Event::Tick {
                                chat: &chat,
                                id: &moved,
                                status,
                            });
                        }
                    }
                }
            }
            E::ContactUpdate(update) => {
                let action = &update.action;
                if let (Some(lid), Some(pn)) = (&action.lid_jid, &action.pn_jid)
                    && let (Ok(lid), Ok(pn)) = (lid.parse::<Jid>(), pn.parse::<Jid>())
                {
                    self.learn_alias(&lid, &pn);
                }
                // The full name as saved, else the first name.
                let name = action
                    .full_name
                    .as_deref()
                    .filter(|name| !name.is_empty())
                    .or(action.first_name.as_deref());
                let mut changed = self
                    .store
                    .set_contact(&self.chat_id(&update.jid), name)
                    .unwrap_or(false);
                if let Some(pn) = action
                    .pn_jid
                    .as_deref()
                    .and_then(|pn| pn.parse::<Jid>().ok())
                {
                    changed |= self
                        .store
                        .set_contact(&pn.to_non_ad_string(), name)
                        .unwrap_or(false);
                }
                if changed {
                    self.chats_changed();
                }
            }
            E::ContactRemoved(removed) => {
                if self
                    .store
                    .set_contact(&self.chat_id(&removed.jid), None)
                    .unwrap_or(false)
                {
                    self.chats_changed();
                }
            }
            E::PictureUpdate(update) => self.picture_changed(update),
            E::ArchiveUpdate(update) => self.archive_changed(update),
            E::LockChatUpdate(update) => self.lock_changed(update),
            // A chat deleted or cleared on the phone (or another linked
            // device): here too, up to where it was.
            // Delete for me, on the phone (or another linked device).
            E::DeleteMessageForMeUpdate(update) => {
                let chat = self.chat_id(&update.chat_jid);
                self.deleted_for_me(&chat, &update.message_id);
            }
            E::DeleteChatUpdate(update) => {
                let chat = self.chat_id(&update.jid);
                let through = range_end(update.action.message_range.as_option());
                let files = self.store.files_in(&chat);
                let _ = self.store.delete_chat_through(&chat, through);
                self.outbox.forget_chat_through(&chat, through);
                self.emptied(&chat, files);
                self.chats_changed();
            }
            E::ClearChatUpdate(update) => {
                let chat = self.chat_id(&update.jid);
                let through = range_end(update.action.message_range.as_option());
                let files = self.store.files_in(&chat);
                let _ = self
                    .store
                    .clear_messages_through(&chat, through, !update.delete_starred);
                self.emptied(&chat, files);
                self.send_messages(&chat, 300);
                self.chats_changed();
            }
            E::UnarchiveChatsSettingUpdate(update) => {
                // WhatsApp's "Keep chats archived", inverted.
                let unarchive = update.action.unarchive_chats.unwrap_or(false);
                let _ = self
                    .store
                    .set_meta(UNARCHIVE_ON_MESSAGE, if unarchive { "1" } else { "0" });
            }
            E::PinUpdate(update) => {
                let chat = self.chat_id(&update.jid);
                let at = if update.action.pinned.unwrap_or(false) {
                    update
                        .action_timestamp
                        .unwrap_or(update.timestamp)
                        .as_secs()
                        .max(1)
                } else {
                    0
                };
                let _ = self.store.set_pinned(&chat, at);
                self.chats_changed();
            }
            E::FavoritesUpdate(update) => {
                let ids: Vec<String> = update
                    .action
                    .favorites
                    .iter()
                    .filter_map(|favorite| favorite.id.as_deref())
                    .filter_map(|id| id.parse::<Jid>().ok())
                    .map(|jid| self.chat_id(&jid))
                    .collect();
                let _ = self.store.set_favorites(&ids);
                self.chats_changed();
            }
            E::LabelEditUpdate(update) => {
                let action = &update.action;
                let _ = self.store.set_label(&Label {
                    id: update.label_id.clone(),
                    name: action.name.clone().unwrap_or_default(),
                    list_type: action.r#type.map(|kind| kind as i32).unwrap_or(0),
                    order: action.order_index.unwrap_or(0),
                    deleted: action.deleted.unwrap_or(false),
                    active: action.is_active.unwrap_or(true),
                });
                self.chats_changed();
            }
            E::LabelAssociationUpdate(update) => {
                let chat = self.chat_id(&update.chat_jid);
                let _ = self.store.set_label_chat(
                    &update.label_id,
                    &chat,
                    update.action.labeled.unwrap_or(true),
                );
                self.chats_changed();
            }
            E::MuteUpdate(update) => self.mute_changed(update),
            // Starred or unstarred on another device (or, in the first
            // sync, every star there is).
            E::StarUpdate(update) => {
                let chat = if update.chat_jid.is_group() {
                    self.chat_id(&update.chat_jid)
                } else {
                    self.person_id(&update.chat_jid).await
                };
                let starred = update.action.starred.unwrap_or(false);
                if self
                    .store
                    .mark_star(&chat, &update.message_id, starred)
                    .unwrap_or(false)
                {
                    self.emit.emit(&Event::Starred {
                        chat: &chat,
                        id: &update.message_id,
                        starred,
                    });
                }
            }
            E::CallLogSync(sync) => {
                // The whole history replayed: only the last month's.
                let record = &sync.record;
                let at = record.start_time.unwrap_or(0);
                if !sync.from_full_sync || at > now() - 30 * 24 * 60 * 60 {
                    let video = record.is_video == Some(true);
                    let group = record.group_jid.is_some();
                    log::info!(
                        "the phone's call history, {}: {:?} {:?} {:?}, {} s, {}, {} (incoming {:?}), \
                         {} listed{}",
                        when_text(at),
                        record.call_type,
                        record.call_result,
                        record.silence_reason,
                        record.duration.unwrap_or(0),
                        if video { "video" } else { "voice" },
                        if sync.from_me { "ours" } else { "theirs" },
                        record.is_incoming,
                        record.participants.len(),
                        if group { ", a group's" } else { "" }
                    );
                }
                self.call_logged(
                    Some(&sync.call_id),
                    Some(&sync.call_creator_jid),
                    Some(sync.from_me),
                    record,
                    sync.from_full_sync,
                );
                self.calls_changed();
            }
            E::CallLogHistory(history) => {
                self.call_logged(
                    None,
                    history.call_creator_jid.as_ref(),
                    history.from_me,
                    &history.record,
                    false,
                );
                self.calls_changed();
            }
            E::MissedCall(call) => {
                self.call_missed(call);
                self.missed_ringing(&call.call_id);
                self.emit_calls();
            }
            E::IncomingCall(call) => self.call_signal(call),
            E::CallEndedElsewhere(ended) => self.call_ended_elsewhere(ended),
            // A view once message reaches a linked device without its
            // content: kept as WhatsApp's linked devices show it.
            E::UndecryptableMessage(undecryptable) => {
                use whatsapp_rust::types::events::{DecryptFailMode, UnavailableType};
                // A view once message: only the phone opens it. Anything else
                // the phone may send again (or not): a placeholder meanwhile,
                // as WhatsApp's "Waiting for this message", which the message
                // itself replaces if it comes. Hidden ones stay hidden.
                let mut placeholder = wa::Message::default();
                if undecryptable.unavailable_type == UnavailableType::ViewOnce {
                    placeholder.view_once_message_v2 =
                        whatsapp_rust::waproto::protobuf::MessageField::some(Default::default());
                } else if undecryptable.decrypt_fail_mode == DecryptFailMode::Show
                    && matches!(
                        undecryptable.unavailable_type,
                        UnavailableType::Unknown | UnavailableType::Hosted
                    )
                {
                    placeholder.placeholder_message =
                        whatsapp_rust::waproto::protobuf::MessageField::some(Default::default());
                } else {
                    return;
                }
                if self
                    .ingest(&placeholder, &undecryptable.info)
                    .unwrap_or(false)
                {
                    self.chats_changed();
                }
            }
            E::Messages(batch) => {
                let mut changed = false;
                for inbound in batch.messages.iter() {
                    // Saved already, before the library confirmed it.
                    if self.saved_first.remove(&save_first::key(&inbound.info)) {
                        continue;
                    }
                    changed |= self
                        .ingest(&inbound.message, &inbound.info)
                        .unwrap_or(false);
                }
                if changed {
                    self.chats_changed();
                }
            }
            E::HistorySync(lazy) => self.enqueue_history((**lazy).clone()),
            _ => {}
        }
    }

    /// Queues a compressed history sync blob for off-loop decode.
    /// Initial bootstrap and user-initiated on-demand history jump ahead of
    /// background bulk chunks.
    fn enqueue_history(&mut self, lazy: wa_events::LazyHistorySync) {
        use wa::history_sync::HistorySyncType as Sync;
        self.history_idle_gen = self.history_idle_gen.wrapping_add(1);
        let request = lazy.peer_data_request_session_id().map(str::to_owned);
        let high_priority = lazy.sync_type() == Sync::INITIAL_BOOTSTRAP as i32
            || lazy.sync_type() == Sync::ON_DEMAND as i32
            || request.is_some();
        let pending = PendingHistory {
            lazy,
            request,
            generation: self.history_gen,
        };
        if high_priority {
            self.history_pending.push_front(pending);
        } else {
            self.history_pending.push_back(pending);
        }
        self.pump_history_decode();
    }

    /// Starts decoding the next queued history chunk off the main loop while
    /// keeping at most one active chunk and one prefetched chunk in memory so
    /// inflate/protobuf decode overlaps SQLite writes without RAM spikes.
    fn pump_history_decode(&mut self) {
        if self.history_slices.is_empty()
            && let Some(next) = self.history_next_decoded.take()
        {
            self.load_decoded_history(next);
        }
        if self.history_decoding || self.history_next_decoded.is_some() {
            return;
        }
        let Some(pending) = self.history_pending.pop_front() else {
            return;
        };
        self.history_decoding = true;
        let generation = pending.generation;
        let tx = self.history_decoded_tx.clone();
        tokio::spawn(async move {
            let digest = history_parts::digest(pending.lazy.compressed_bytes());
            let decoded = tokio::task::spawn_blocking(move || {
                let raw = pending
                    .lazy
                    .decompress()
                    .map_err(|error| format!("not unpacked: {error}"))?;
                let history = whatsapp_rust::waproto::codec::history_sync_decode(&raw[..])
                    .map_err(|error| format!("not read: {error}"))?;
                let sync_type = history.sync_type;
                let progress = history.progress.or_else(|| pending.lazy.progress());
                let chat_count = history.conversations.len();
                let msg_count: usize = history
                    .conversations
                    .iter()
                    .map(|chat| chat.messages.len())
                    .sum();
                log::info!(
                    "history from the phone: {:?}, {} chats, {} messages, progress={:?}",
                    sync_type,
                    chat_count,
                    msg_count,
                    progress
                );
                let slices = history::split_history(history, HISTORY_SLICE);
                Ok::<_, String>(DecodedHistory {
                    digest,
                    slices,
                    msg_count,
                    request: pending.request,
                    sync_type: Some(sync_type),
                    progress,
                    generation: pending.generation,
                })
            })
            .await
            .unwrap_or_else(|error| Err(format!("stopped: {error}")));
            let result = decoded.unwrap_or_else(|why| {
                // The phone sends it once: messages missing later are these.
                log::warn!("a part of the history from the phone is {why}");
                DecodedHistory {
                    digest,
                    slices: Vec::new(),
                    msg_count: 0,
                    request: None,
                    sync_type: None,
                    progress: None,
                    generation,
                }
            });
            let _ = tx.send(result);
        });
    }

    fn on_history_decoded(&mut self, decoded: DecodedHistory) {
        self.history_decoding = false;
        if decoded.generation != self.history_gen {
            self.pump_history_decode();
            return;
        }
        if decoded.slices.is_empty() {
            self.part_ended(&decoded.digest, history_parts::PartEnd::Failed);
            self.pump_history_decode();
            self.maybe_finish_history();
            return;
        }
        if self.history_slices.is_empty() {
            self.load_decoded_history(decoded);
            self.pump_history_decode();
        } else {
            self.history_next_decoded = Some(decoded);
        }
    }

    fn load_decoded_history(&mut self, decoded: DecodedHistory) {
        use wa::history_sync::HistorySyncType as Sync;
        self.history_idle_gen = self.history_idle_gen.wrapping_add(1);
        if matches!(decoded.sync_type, Some(Sync::RECENT | Sync::FULL))
            && let Err(error) = self.store.let_index_wait()
        {
            // Then each message is put in the search index as it is stored.
            log::warn!("the search index doesn't wait for the history: {error}");
        }
        self.index_failed = false;
        self.history_again = self.history_parts.is_again(&decoded.digest);
        self.history_end = history_parts::PartEnd::Stored;
        self.history_chunk_started = Some(Instant::now());
        self.history_chunk_msgs = decoded.msg_count;
        self.history_chunk_own = Duration::ZERO;
        if self.history_again && self.history_last_percent == 0 {
            self.show_history_goes_on(decoded.sync_type, decoded.progress);
        }
        self.history_chunk_start_percent = self.history_last_percent;
        let total = decoded.slices.len();
        for (index, slice) in decoded.slices.into_iter().enumerate() {
            let last = index + 1 == total;
            self.history_slices.push_back(HistorySliceItem {
                digest: decoded.digest,
                slice: Box::new(slice),
                index,
                total,
                last,
                request: if last { decoded.request.clone() } else { None },
                sync_type: decoded.sync_type,
                progress: decoded.progress,
            });
        }
    }

    /// The first part an earlier connection left: the bar is back where it
    /// was, not at its start.
    fn show_history_goes_on(
        &mut self,
        sync_type: Option<wa::history_sync::HistorySyncType>,
        progress: Option<u32>,
    ) {
        let Some(sync_type) = sync_type else {
            return;
        };
        if let Some((stage, percent)) = self.history_target_percent(sync_type, progress) {
            self.history_last_percent = percent;
            self.emit.emit(&Event::SyncProgress { percent, stage });
        }
    }

    /// Maps WhatsApp's per-phase `progress` (0..100 for RECENT, then 0..100
    /// again for FULL) onto one continuous monotonic 1..=99 background bar.
    fn history_target_percent(
        &self,
        sync_type: wa::history_sync::HistorySyncType,
        raw: Option<u32>,
    ) -> Option<(&'static str, u32)> {
        use wa::history_sync::HistorySyncType as Sync;
        match sync_type {
            Sync::RECENT => {
                let raw = raw.unwrap_or(50).min(100);
                let mapped = (1 + (raw * 34) / 100).clamp(1, 35);
                Some(("recent", mapped))
            }
            Sync::FULL => {
                let raw = raw.unwrap_or(0).min(100);
                // Always after the recent one: the app shows the two apart
                // (SyncProgress in MainWindow.Start.cs).
                Some(("full", (35 + (raw * 64) / 100).clamp(35, 99)))
            }
            _ => None,
        }
    }

    fn emit_history_slice_progress(&mut self, item: &HistorySliceItem) {
        let Some(sync_type) = item.sync_type else {
            return;
        };
        let Some((stage, target)) = self.history_target_percent(sync_type, item.progress) else {
            return;
        };
        let start = self.history_chunk_start_percent;
        let total = item.total.max(1) as u32;
        let done = (item.index + 1).min(item.total.max(1)) as u32;
        let interp = if target > start {
            start + ((target - start) * done) / total
        } else {
            target
        };
        let shown = interp.max(self.history_last_percent).clamp(1, 99);
        if shown > self.history_last_percent || item.last {
            self.history_last_percent = shown;
            self.emit.emit(&Event::SyncProgress {
                percent: shown,
                stage,
            });
        }
    }

    fn process_next_history_slice(&mut self) {
        let Some(item) = self.history_slices.pop_front() else {
            return;
        };
        let begun = Instant::now();
        let (chats, saw_group_create) = self.history(&item.slice, item.last);
        self.history_chunk_own += begun.elapsed();
        self.history_saw_group_create |= saw_group_create;
        for chat in chats {
            if !self.history_filled.contains(&chat) {
                self.history_filled.push(chat);
            }
        }
        use wa::history_sync::HistorySyncType as Sync;
        if !item.last {
            self.emit_history_slice_progress(&item);
            return;
        }
        if let Some(started) = self.history_chunk_started.take() {
            log::info!(
                "history chunk stored: {:?}, {} messages in {}ms, {}ms of it storing them",
                item.sync_type,
                self.history_chunk_msgs,
                started.elapsed().as_millis(),
                self.history_chunk_own.as_millis()
            );
        }
        self.part_ended(&item.digest, self.history_end);
        // Defer false-creation cleanup to the end of the bulk sync so we scan
        // once instead of after every chunk.
        if self.history_saw_group_create
            && !matches!(item.sync_type, Some(Sync::RECENT | Sync::FULL))
        {
            self.history_saw_group_create = false;
            // A group's creation that wasn't ours, in groups we joined.
            let _ = self.store.drop_false_creations();
        }
        self.invalidate_stickers();
        let urgent_list = matches!(
            item.sync_type,
            Some(Sync::INITIAL_BOOTSTRAP | Sync::ON_DEMAND)
        ) || (self.history_pending.is_empty() && self.history_next_decoded.is_none());
        if urgent_list {
            self.emit_chats();
        } else {
            self.chats_changed();
        }
        let chats = std::mem::take(&mut self.history_filled);
        let caught = self.caught_up(&chats);
        let asked = item
            .request
            .as_deref()
            .and_then(|request| self.history_asked.remove(request))
            .unwrap_or_default();
        if !chats.is_empty() || !asked.is_empty() {
            let start = !asked.is_empty() && self.nothing_older(&asked, &chats);
            self.emit.emit(&Event::HistoryArrived {
                chats,
                asked,
                start,
            });
        }
        if !caught.is_empty() {
            self.emit.emit(&Event::MissedArrived { chats: &caught });
        }
        // On a fresh link, Connected ran before history populated chats. The
        // long history is in the same chats, but for a few: asked about once
        // it is all here.
        if !matches!(item.sync_type, Some(Sync::RECENT | Sync::FULL)) {
            self.ask_about_chats();
        }

        // Advance the prefetched chunk and start decoding the following one
        // before deciding whether local history queues are idle.
        self.pump_history_decode();

        match item.sync_type {
            Some(Sync::INITIAL_BOOTSTRAP) => {
                // Initial chats and previews are stored and emitted: close the
                // splash immediately even when WhatsApp reported 99% or omitted
                // progress on the bootstrap chunk.
                self.emit.emit(&Event::SyncProgress {
                    percent: 100,
                    stage: "bootstrap",
                });
            }
            Some(Sync::RECENT) => {
                self.emit_history_slice_progress(&item);
                if item.progress.unwrap_or(0) >= 100 {
                    self.history_saw_recent_100 = true;
                }
            }
            Some(Sync::FULL) => {
                self.emit_history_slice_progress(&item);
                if item.progress.unwrap_or(0) >= 100 {
                    self.history_saw_full_100 = true;
                }
            }
            _ => {}
        }
        self.maybe_finish_history();
    }

    fn history_busy(&self) -> bool {
        self.history_decoding
            || !self.history_pending.is_empty()
            || !self.history_slices.is_empty()
            || self.history_next_decoded.is_some()
            || self.history_parts.taking()
    }

    /// Some more of a stored history into the search index.
    fn index_history(&mut self) {
        match self.store.index_more(INDEX_ROWS) {
            Ok(true) => {}
            Ok(false) => log::info!("the search index has the whole history"),
            Err(error) => {
                self.index_failed = true;
                log::warn!("the history isn't all in the search index: {error}");
            }
        }
    }

    /// The history has stopped coming: what is looked at once, after it all.
    /// Returns whether chats may have changed by it.
    fn history_settled(&mut self) -> bool {
        let saw = std::mem::take(&mut self.history_saw_group_create);
        if saw {
            // A group's creation that wasn't ours, in groups we joined.
            let _ = self.store.drop_false_creations();
        }
        saw
    }

    fn maybe_finish_history(&mut self) {
        if self.history_busy() {
            return;
        }
        if self.history_saw_full_100 {
            self.history_settled();
            self.ask_about_chats();
            self.history_saw_recent_100 = false;
            self.history_saw_full_100 = false;
            self.history_last_percent = 0;
            self.history_chunk_start_percent = 0;
            self.emit_chats();
            self.emit.emit(&Event::SyncProgress {
                percent: 100,
                stage: "full",
            });
            return;
        }
        if self.history_saw_group_create || self.history_saw_recent_100 {
            self.history_idle_gen = self.history_idle_gen.wrapping_add(1);
            let idle_gen = self.history_idle_gen;
            let inputs = self.inputs.clone();
            if let Ok(handle) = tokio::runtime::Handle::try_current() {
                handle.spawn(async move {
                    tokio::time::sleep(std::time::Duration::from_secs(HISTORY_IDLE_SECS)).await;
                    let _ = inputs.send(Input::HistoryIdleCheck(idle_gen));
                });
            }
        }
    }

    fn on_history_idle_check(&mut self, idle_gen: u64) {
        if idle_gen != self.history_idle_gen || self.history_busy() {
            return;
        }
        if self.history_settled() {
            self.emit_chats();
        }
        self.ask_about_chats();
        if self.history_saw_recent_100 {
            self.history_saw_recent_100 = false;
            self.history_saw_full_100 = false;
            self.history_last_percent = 0;
            self.history_chunk_start_percent = 0;
            self.emit.emit(&Event::SyncProgress {
                percent: 100,
                stage: "recent",
            });
        }
    }

    /// The chat is open on screen: it is read here, on the phone, and, when
    /// the account allows read receipts, for the people who wrote.
    fn mark_read(&mut self, chat: &str) {
        let Ok(Some((unread, marked_unread))) = self.store.unread_state(chat) else {
            return;
        };
        if unread == 0 && !marked_unread {
            return;
        }
        // Collected before the archive forgets which ones were unread.
        let unread_ids = self.store.unread_incoming(chat, unread).unwrap_or_default();
        let _ = self.store.mark_read(chat);
        self.emit_chats();
        // Queue live `<receipt type="read"|"read-self">` stanzas first: this is
        // the real-time signal that clears notifications on the phone even while
        // it is locked/dozing (whatsapp-rust automatically sends `read-self` for
        // DMs when read receipts are turned off).
        let _ = self.store.queue_read_receipts(chat, &unread_ids);
        self.pump_read_receipts();
        // Also sync `markChatAsRead` via app-state (syncd) so chats marked
        // unread manually or reconciled across devices stay in sync.
        let through = match self.store.newest(chat).unwrap_or(0) {
            0 => now(),
            newest => newest,
        };
        let _ = self.store.queue_read_sync(chat, through);
        self.pump_read_sync();
    }

    /// Sends queued live `<receipt type="read"|"read-self">` stanzas one chat
    /// at a time, retrying on disconnect or transient failure so phone
    /// notifications are never left stuck.
    fn pump_read_receipts(&mut self) {
        if !self.connected
            || self.read_receipt_sync.in_flight
            || self.read_receipt_sync.retry_pending
        {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        while let Ok(Some((chat, ids))) = self.store.next_pending_read_receipts() {
            if ids.is_empty() {
                let _ = self.store.clear_read_receipts(&chat);
                continue;
            }
            let Ok(jid) = chat.parse::<Jid>() else {
                let _ = self.store.clear_read_receipts(&chat);
                continue;
            };
            self.read_receipt_sync.in_flight = true;
            let is_group = jid.is_group();
            let batches = receipt_batches(is_group, ids);
            let inputs = self.inputs.clone();
            tokio::spawn(async move {
                let mut sent_ids = Vec::new();
                let mut ok = true;
                for (sender, batch) in batches {
                    let sender = sender.and_then(|sender| sender.parse::<Jid>().ok());
                    let id_refs: Vec<&str> = batch.iter().map(String::as_str).collect();
                    match client.mark_as_read(&jid, sender.as_ref(), &id_refs).await {
                        Ok(()) => sent_ids.extend(batch),
                        Err(error) => {
                            log::debug!("read receipt not sent yet: {error}");
                            ok = false;
                            break;
                        }
                    }
                }
                let _ = inputs.send(Input::ReadReceiptsSent { chat, sent_ids, ok });
            });
            return;
        }
    }

    fn read_receipts_sent(&mut self, chat: &str, sent_ids: &[String], ok: bool) {
        self.read_receipt_sync.in_flight = false;
        let _ = self.store.finish_read_receipts(chat, sent_ids);
        if ok {
            self.read_receipt_sync.failures = 0;
            self.pump_read_receipts();
            return;
        }
        self.read_receipt_sync.failures = self.read_receipt_sync.failures.saturating_add(1);
        let wait = ReadSync::backoff_fast(self.read_receipt_sync.failures);
        log::debug!("read receipt send paused; retrying in {}s", wait.as_secs());
        self.read_receipt_sync.retry_pending = true;
        let generation = self.read_receipt_sync.generation;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            tokio::time::sleep(wait).await;
            let _ = inputs.send(Input::RetryReadReceipts(generation));
        });
    }

    /// Tells the phone about the oldest read it has not heard of yet. One at
    /// a time; the answer comes back as [`Input::ReadSynced`].
    fn pump_read_sync(&mut self) {
        if !self.connected || self.read_sync.in_flight || self.read_sync.retry_pending {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        for (chat, through) in self.store.pending_read_syncs().unwrap_or_default() {
            let Ok(jid) = chat.parse::<Jid>() else {
                // Nothing can ever be sent for it.
                let _ = self.store.finish_read_sync(&chat, through);
                continue;
            };
            self.read_sync.in_flight = true;
            let newest = self.store.newest_message(&chat).ok().flatten();
            let inputs = self.inputs.clone();
            tokio::spawn(async move {
                // Private to our own devices: it goes even with read receipts
                // off, as WhatsApp's own apps do. Carry the newest message key
                // so the phone's conflict resolver reliably clears unread state.
                let range = sections::archive_range_through(&jid, newest, through);
                let result = client
                    .chat_actions()
                    .mark_chat_as_read(&jid, true, Some(range))
                    .await;
                if let Err(error) = &result {
                    log::debug!("chat read state not synced: {error}");
                }
                let _ = inputs.send(Input::ReadSynced {
                    chat,
                    through,
                    ok: result.is_ok(),
                });
            });
            return;
        }
    }

    fn read_synced(&mut self, chat: &str, through: i64, ok: bool) {
        self.read_sync.in_flight = false;
        if ok {
            self.read_sync.failures = 0;
            let _ = self.store.finish_read_sync(chat, through);
            self.pump_read_sync();
            return;
        }
        self.read_sync.failures = self.read_sync.failures.saturating_add(1);
        let wait = ReadSync::backoff(self.read_sync.failures);
        log::warn!(
            "read state sync paused; retrying in {} seconds",
            wait.as_secs()
        );
        self.read_sync.retry_pending = true;
        let generation = self.read_sync.generation;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            tokio::time::sleep(wait).await;
            let _ = inputs.send(Input::RetryReadSync(generation));
        });
    }

    /// Messages read on one of our other devices (the phone): the chat is
    /// read up to them here too. One not filed yet (still being decrypted
    /// after time away: the receipt can come first) is read once it is.
    /// `at`: when, if it shows the phone in use just now (else 0).
    fn read_on_other_device(&mut self, chat: &str, ids: &[String], at: i64) {
        log::info!("read on another device: {} message(s) in a chat", ids.len());
        let _ = self.store.finish_read_receipts(chat, ids);
        for id in ids {
            match self.store.mark_read_to(chat, id) {
                Ok(Some(ts)) => self.read_elsewhere.read_through(chat, ts),
                _ => self.read_elsewhere.waiting_for(chat, id),
            }
        }
        if matches!(self.store.unread_state(chat), Ok(Some((0, _)))) {
            let _ = self.store.clear_read_receipts(chat);
        }
        self.emit.emit(&Event::Elsewhere { chat, at });
        self.chats_changed();
    }

    /// A read of ours from another device: when it happened, if live and
    /// not this device's own (0 otherwise), as a sign the phone is in use.
    fn used_elsewhere_at(&self, receipt: &wa_events::Receipt) -> i64 {
        if receipt.offline || self.is_this_device(&receipt.source.sender) {
            0
        } else {
            receipt.timestamp.as_secs()
        }
    }

    /// Whether `jid` names this very device (not the phone or another one).
    fn is_this_device(&self, jid: &Jid) -> bool {
        jid.device != 0
            && self
                .client
                .as_ref()
                .and_then(|client| client.pn())
                .is_some_and(|me| me.device == jid.device)
    }

    /// Voice messages we listened to: kept, and shown (the ones not marked
    /// before).
    fn heard(&mut self, chat: &str, ids: &[String]) {
        let marked = self.store.set_heard(chat, ids).unwrap_or_default();
        if !marked.is_empty() {
            self.emit.emit(&Event::Heard { chat, ids: &marked });
        }
    }

    /// A voice message, played here: "played" goes to who sent it, once per
    /// message (the library sends "played-self" instead when read receipts
    /// are off, as WhatsApp). Our own count in the chat with ourselves, where
    /// WhatsApp shows them unplayed until one of our devices plays them.
    /// Played while offline, or not sent: it goes once connected.
    fn mark_played_here(&mut self, chat: &str, id: &str) {
        let Some(message) = self.store.message(chat, id) else {
            return;
        };
        if message.from_me && !self.is_me(chat) {
            return;
        }
        self.heard(chat, &[id.to_owned()]);
        let key = (chat.to_owned(), id.to_owned());
        if self.played_here.contains(&key) {
            return;
        }
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return;
        };
        if !self.connected {
            if !self.played_waiting.contains(&key) {
                self.played_waiting.push(key);
            }
            return;
        }
        self.played_here.insert(key);
        let sender = if jid.is_group() {
            self.store
                .receipt_sender(chat, id)
                .unwrap_or(message.sender)
                .parse::<Jid>()
                .ok()
        } else {
            None
        };
        let inputs = self.inputs.clone();
        let (chat, id) = (chat.to_owned(), id.to_owned());
        tokio::spawn(async move {
            if let Err(error) = client
                .mark_as_played(&jid, sender.as_ref(), &[id.as_str()])
                .await
            {
                log::info!("played receipt not sent yet: {error}");
                let _ = inputs.send(Input::PlayedNotSent { chat, id });
            }
        });
    }

    /// Chats and messages deleted, and messages starred, on the phone
    /// before WinZap read such changes: the collection holding them (with
    /// mutes) is replayed once for each, after the first replay of the
    /// settings has gone through, and each deletion and star in it is then
    /// done here too.
    fn replay_deletions(&mut self) {
        use whatsapp_rust::{AppStateResyncMode, WAPatchName};
        if self.deletions_replaying
            || (self.store.meta(DELETIONS_REPLAYED).is_some()
                && self.store.meta(STARS_REPLAYED).is_some())
            || self.store.meta(SETTINGS_REPLAYED).is_none()
        {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        self.deletions_replaying = true;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            // After the connection's own catching up.
            tokio::time::sleep(std::time::Duration::from_secs(20)).await;
            let ok = match client
                .resync_app_state(vec![WAPatchName::RegularHigh], AppStateResyncMode::Snapshot)
                .await
            {
                Ok(_) => true,
                Err(error) => {
                    log::warn!("deletions and stars not replayed: {error}");
                    false
                }
            };
            let _ = inputs.send(Input::DeletionsReplayed(ok));
        });
    }

    /// The phone's call history read again from its start, once (see
    /// `CALLS_REPLAYED`): each call comes as a CallLogSync, which corrects
    /// what is kept of it. Its collection holds the lists too, which come
    /// again as they are.
    fn replay_calls(&mut self) {
        use whatsapp_rust::{AppStateResyncMode, WAPatchName};
        if self.calls_replaying || self.store.meta(CALLS_REPLAYED).is_some() {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        self.calls_replaying = true;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            // After the connection's own catching up.
            tokio::time::sleep(std::time::Duration::from_secs(20)).await;
            // Asked once: a copy of the server's that doesn't check out is
            // asked of the phone by the library, not again by us.
            let ok = match client
                .resync_app_state(vec![WAPatchName::Regular], AppStateResyncMode::Snapshot)
                .await
            {
                Ok(report) => {
                    let whole = report.all_synced();
                    log::info!("the phone's call history read again (whole: {whole})");
                    true
                }
                Err(error) => {
                    log::warn!("the phone's call history not read again: {error}");
                    false
                }
            };
            let _ = inputs.send(Input::CallsReplayed(ok));
        });
    }

    /// Linked before contact names were read: WhatsApp sent the address book
    /// once, at linking, and it went unread. Asks the phone for it again,
    /// once; every contact comes back as a ContactUpdate.
    fn replay_contacts(&mut self) {
        use whatsapp_rust::WAPatchName;
        if self.contacts_replaying {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        let want_contacts = self.store.meta(CONTACTS_REPLAYED).is_none();
        // Rebuilding a collection from a snapshot first sets it back to
        // nothing; a snapshot WhatsApp serves that doesn't check out (it
        // happens) then leaves it there, and with it every chat read, archive
        // and pin from the phone. So the rebuild is tried once, ever; after
        // that each connection only catches up, which for a collection left
        // empty is what makes the library ask the phone for it directly.
        let rebuild_settings = self.store.meta(SETTINGS_REPLAYED).is_none()
            && self.store.meta(SETTINGS_REBUILD_TRIED).is_none();
        if rebuild_settings {
            let _ = self.store.set_meta(SETTINGS_REBUILD_TRIED, "1");
        }
        // Favourite stickers live in the low-priority settings collection,
        // and their sync already went by; the collection is rebuilt once so
        // they come again, each with what downloads it. Only when one is
        // known without it, and (as the rebuild above) tried once ever.
        let replay_favorites =
            !rebuild_settings && self.store.meta(FAVORITE_STICKERS_REPLAYED).is_none() && {
                let known: HashSet<String> = self
                    .store
                    .sticker_files()
                    .into_iter()
                    .map(|(hash, ..)| hash)
                    .collect();
                self.store
                    .favorite_stickers()
                    .iter()
                    .any(|hash| !known.contains(hash))
            };
        if replay_favorites || rebuild_settings {
            let _ = self.store.set_meta(FAVORITE_STICKERS_REPLAYED, "1");
        }
        self.contacts_replaying = true;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            use whatsapp_rust::AppStateResyncMode;
            let settings_collections = vec![
                WAPatchName::RegularLow,
                WAPatchName::Regular,
                WAPatchName::RegularHigh,
            ];
            // The address book on its own, so a failing settings collection
            // can't hold it back (or have it fetched again every time).
            let contacts = if want_contacts {
                match client
                    .resync_app_state(
                        vec![WAPatchName::CriticalUnblockLow],
                        AppStateResyncMode::Snapshot,
                    )
                    .await
                {
                    Ok(report) => report.synced.contains(&WAPatchName::CriticalUnblockLow),
                    Err(error) => {
                        log::warn!("contacts not replayed: {error}");
                        false
                    }
                }
            } else {
                true
            };
            let mode = if rebuild_settings {
                AppStateResyncMode::Snapshot
            } else {
                AppStateResyncMode::Incremental
            };
            let settings = match client
                .resync_app_state(settings_collections.clone(), mode)
                .await
            {
                Ok(report) => {
                    let unsynced: Vec<_> = report.unsynced().collect();
                    if !unsynced.is_empty() {
                        log::warn!("chat settings not synced yet: {unsynced:?}");
                    }
                    rebuild_settings && report.all_synced()
                }
                Err(error) => {
                    log::warn!("chat settings not synced yet: {error}");
                    false
                }
            };
            if replay_favorites {
                match client
                    .resync_app_state(vec![WAPatchName::RegularLow], AppStateResyncMode::Snapshot)
                    .await
                {
                    Ok(report) if report.all_synced() => {
                        log::info!("favourite stickers read again from the phone");
                    }
                    Ok(_) => log::warn!("favourite stickers not read again yet"),
                    // A snapshot that doesn't check out is asked of the phone
                    // itself, which sends them all the same.
                    Err(error) => log::info!(
                        "favourite stickers: the server's copy didn't check out ({error}); \
                         asked of the phone instead"
                    ),
                }
            }
            let _ = inputs.send(Input::ContactsReplayed { contacts, settings });
        });
    }

    /// The chat list changed: sent at once when it hasn't gone out for a
    /// moment, else once at the end of that moment. A burst (a busy group,
    /// the phone replaying hundreds of archive, pin or mute changes, read
    /// receipts for many chats, the address book) rebuilds and sends the
    /// whole list a few times a second at most, not once per change, while
    /// a single change still shows at once.
    fn chats_changed(&mut self) {
        if self.chats_pending {
            return;
        }
        // Hidden, only the unread count in the tray shows the list: every
        // few seconds is enough, not after each message.
        let gap = Duration::from_millis(if self.background { 5000 } else { 250 });
        let since = self.chats_sent_at.get().map_or(gap, |sent| sent.elapsed());
        if !self.background && since >= gap {
            self.emit_chats();
            return;
        }
        self.chats_pending = true;
        let inputs = self.inputs.clone();
        let wait = gap.saturating_sub(since).max(Duration::from_millis(20));
        tokio::spawn(async move {
            tokio::time::sleep(wait).await;
            let _ = inputs.send(Input::EmitChats);
        });
    }

    /// Downloads a message's picture (or a sticker known by its file alone,
    /// see `store::STICKER_FILES`). `ahead` is true for background / panel
    /// auto-fetches: stickers always use their own higher-concurrency lane and
    /// skip slow phone re-uploads when fetched automatically.
    fn get_media(&mut self, chat: String, id: String, ahead: bool) {
        // One card's picture is asked for as "message#card".
        let found = match shop::card_named(&id) {
            Some((message, card)) => self.card_media(&chat, message, card),
            None => self.store.media(&chat, &id).ok().flatten(),
        };
        // Nothing kept to download it with: said, so the app doesn't wait.
        let Some((kind, media, saved)) = found else {
            return self.emit.emit(&Event::MediaFailed {
                chat: &chat,
                id: &id,
                why: "missing",
            });
        };
        // A product's picture is a photo as any other.
        let kind = match kind.as_str() {
            "product" | "phone" => "image".to_owned(),
            _ => kind,
        };
        let is_sticker = kind == "sticker";
        let sticker_hash = if is_sticker {
            media::sticker_hash_from_media(&media)
        } else {
            None
        };
        let sticker_hex = sticker_hash
            .as_deref()
            .and_then(media::sticker_hash_base64_to_hex);
        let existing_thumb = |dir: &std::path::Path, hex: Option<&str>| -> String {
            hex.map(|h| media::sticker_thumb_path(dir, h))
                .filter(|p| p.is_file())
                .map(|p| p.to_string_lossy().into_owned())
                .unwrap_or_default()
        };
        if !saved.is_empty() && std::path::Path::new(&saved).is_file() {
            let thumb_path = existing_thumb(&self.dir, sticker_hex.as_deref());
            self.emit.emit(&Event::Media {
                chat: &chat,
                id: &id,
                path: &saved,
                thumb_path: &thumb_path,
            });
            return;
        }
        // Instant content-addressed disk hit for stickers already downloaded
        // via another chat or shelf.
        if let Some(ref hex) = sticker_hex {
            let cached = media::sticker_cache_path(&self.dir, hex);
            if cached.is_file() {
                let path = cached.to_string_lossy().into_owned();
                let _ = self.store.set_media_path(&chat, &id, &path);
                if let Some(ref hash) = sticker_hash {
                    let _ = self.store.clear_sticker_dead(hash);
                    let _ = self.store.set_sticker_path_by_hash(hash, &path);
                }
                let thumb_path = existing_thumb(&self.dir, Some(hex));
                self.emit.emit(&Event::Media {
                    chat: &chat,
                    id: &id,
                    path: &path,
                    thumb_path: &thumb_path,
                });
                return;
            }
        }
        let key = (chat.clone(), id.clone());
        if self.media_in_flight.contains(&key) {
            return;
        }
        let Some(client) = self.client.clone() else {
            return self.emit.emit(&Event::MediaFailed {
                chat: &chat,
                id: &id,
                why: "offline",
            });
        };
        self.media_in_flight.insert(key);
        // Who sent it, for asking the phone to upload it again if it is gone
        // from WhatsApp's servers. Skipped for automatic sticker fetches so
        // scrolling the picker never stalls waiting on the phone.
        let skip_reupload = ahead && is_sticker;
        let would_seal = ahead && !is_sticker && self.phone_seals_copies();
        let message = shop::card_named(&id).map_or(id.as_str(), |(message, _)| message);
        let origin = if skip_reupload {
            None
        } else {
            self.store
                .original(&chat, message)
                .ok()
                .flatten()
                .and_then(|original| {
                    let chat_jid = chat.parse::<Jid>().ok()?;
                    let sender = (!original.from_me && chat_jid.is_group())
                        .then(|| {
                            self.store
                                .receipt_sender(&chat, message)
                                .unwrap_or(original.sender)
                                .parse::<Jid>()
                                .ok()
                        })
                        .flatten();
                    Some(Origin {
                        chat: chat_jid,
                        sender,
                        from_me: original.from_me,
                    })
                })
        };
        let data_dir = self.dir.clone();
        let slots = if is_sticker {
            self.sticker_slots.clone()
        } else {
            self.media_slots.clone()
        };
        let inputs = self.inputs.clone();
        let message = message.to_owned();
        // A favourite's file can be in another place than the message says.
        let elsewhere = sticker_hash
            .as_deref()
            .and_then(|hash| self.other_address(hash, &media));
        tokio::spawn(async move {
            let progress = Some(media::DownloadProgress {
                inputs: inputs.clone(),
                chat: chat.clone(),
                id: id.clone(),
            });
            let mut refreshed = None;
            // A dropped connection or a busy server is tried again a few
            // times before the phone is asked to upload it again.
            // Only hold a concurrency slot during the actual HTTP download,
            // never across retry backoff sleeps or phone re-upload waits.
            let mut result = Err(String::new());
            for attempt in 0..3u64 {
                if attempt > 0 {
                    tokio::time::sleep(Duration::from_secs(attempt * 2)).await;
                }
                result = {
                    let _slot = slots.acquire().await;
                    download_picture(&client, &kind, &media, &data_dir, &chat, &id, progress.clone()).await
                };
                match &result {
                    Ok(_) => break,
                    Err(error) => {
                        log::info!("{kind} {id} not downloaded (try {}): {error}", attempt + 1);
                        // Gone from the server, or too big: trying again won't help.
                        if gone_for_good(error) {
                            break;
                        }
                    }
                }
            }
            let first = result.as_ref().err().cloned().unwrap_or_default();
            if gone_for_good(&first) && let Some(elsewhere) = elsewhere {
                result = {
                    let _slot = slots.acquire().await;
                    // Where our own phone says it is.
                    download_picture(&client, &kind, &elsewhere, &data_dir, crate::store::STICKER_FILES, &id, progress.clone()).await
                };
                if result.is_ok() {
                    refreshed = Some(elsewhere);
                }
            }
            let mut phone = PhoneAnswer::NotAsked;
            if would_seal {
                phone = PhoneAnswer::WouldSeal;
            } else if result.is_err()
                && gone_for_good(&first)
                && !media::too_large(&first)
                && let Some(origin) = origin
                && let Some(again) = match reupload(&client, &kind, &media, &message, &origin).await {
                    Ok(again) => Some(again),
                    Err(answer) => {
                        phone = answer;
                        None
                    }
                }
            {
                phone = PhoneAnswer::Sent;
                // Not held to the hashes of the file first sent: the phone's
                // copy can be another. That it is the message's, its key says.
                let bare = media::without_hashes(&kind, &again).unwrap_or_else(|| again.clone());
                for attempt in 0..2u64 {
                    if attempt > 0 {
                        tokio::time::sleep(Duration::from_secs(2)).await;
                    }
                    result = {
                        let _slot = slots.acquire().await;
                        download_picture(&client, &kind, &bare, &data_dir, &chat, &id, progress.clone()).await
                    };
                    match &result {
                        Ok(path) => {
                            if phone_copies::as_first_sent(&kind, &media, path).await {
                                refreshed = Some(again.clone());
                            } else {
                                log::info!("{kind} {id} downloaded as the phone has it, not as first sent");
                            }
                            break;
                        }
                        // The same would come again.
                        Err(error) if phone_copies::sealed_anew(error) => {
                            phone = PhoneAnswer::Sealed;
                            break;
                        }
                        Err(_) => {}
                    }
                }
                if let Err(error) = &result {
                    log::info!("{kind} {id} not downloaded after the phone sent it again: {error}");
                }
            }
            let thumb_path = if result.is_ok() {
                sticker_hex
                    .as_deref()
                    .map(|hex| media::sticker_thumb_path(&data_dir, hex))
                    .filter(|p| p.is_file())
                    .map(|p| p.to_string_lossy().into_owned())
            } else {
                None
            };
            let result = result.map_err(|last| (last.clone(), why_not(&first, phone, &last)));
            let _ = inputs.send(Input::MediaDone {
                chat,
                id,
                result,
                refreshed,
                phone,
                sticker_hash,
                thumb_path,
            });
        });
    }

    async fn logged_out(&mut self) {
        self.offline_since = None;
        self.online_at = 0;
        self.catch_up = None;
        self.me = None;
        self.me_lid = None;
        self.connected = false;
        self.offline_syncing = false;
        self.pairing = false;
        self.codes_gone = false;
        self.sealed_copies = 0;
        self.link_code_gen
            .fetch_add(1, std::sync::atomic::Ordering::AcqRel);
        self.storage_scan_gen
            .fetch_add(1, std::sync::atomic::Ordering::AcqRel);
        self.last_reconnect_at = None;
        self.read_sync = ReadSync::default();
        self.outbox.clear();
        self.pending_receipts.clear();
        self.media_in_flight.clear();
        self.media_failed.clear();
        self.avatars_in_flight.clear();
        self.labels_fetched.clear();
        self.own_label_at.clear();
        self.rosters = None;
        self.rosters_fresh = false;
        self.rosters_loading = false;
        self.group_sizes.clear();
        self.group_members.clear();
        self.history_pins.clear();
        self.history_filled.clear();
        self.history_asked.clear();
        self.history_parts = history_parts::Parts::default();
        self.history_pending.clear();
        self.history_slices.clear();
        self.history_next_decoded = None;
        self.history_saw_group_create = false;
        self.history_gen = self.history_gen.wrapping_add(1);
        self.history_last_percent = 0;
        self.history_chunk_start_percent = 0;
        self.history_chunk_started = None;
        self.history_chunk_msgs = 0;
        self.history_saw_recent_100 = false;
        self.history_saw_full_100 = false;
        self.history_idle_gen = self.history_idle_gen.wrapping_add(1);
        self.index_failed = false;
        self.common_waiting.clear();
        self.read_elsewhere = ReadElsewhere::default();
        self.played_here.clear();
        self.played_waiting.clear();
        self.search_waiting = None;
        self.own_about = about::About::default();
        self.own_username.clear();
        self.lids_asked.clear();
        self.businesses_asked.clear();
        self.groups_fetched = false;
        self.groups_fetching = false;
        self.deletions_replaying = false;
        self.calls_replaying = false;
        self.saved_first.clear();
        self.blocked.clear();
        self.pending_info = None;
        self.pending_header = None;
        self.pending_mentions = None;
        self.read_receipt_sync = ReadSync::default();
        self.favorite_sync = ReadSync::default();
        about::reset_old_about_timeouts();
        self.invalidate_stickers();
        self.sticker_twins.clear();
        self.sticker_looks = sticker_twins::Looks::default();
        self.sticker_again = sticker_again::Again::default();
        self.sealed_copies = 0;
        self.stop_bot().await;
        if let Err(error) = self.store.clear() {
            log::warn!("archive not cleared: {error}");
        }
        let _ = std::fs::remove_dir_all(self.dir.join("media"));
        let _ = std::fs::remove_dir_all(self.dir.join("stickers"));
        let _ = std::fs::remove_dir_all(self.dir.join("avatars"));
        let _ = std::fs::remove_dir_all(self.dir.join("notify-thumbs"));
        maps::forget(&self.dir);
        // The old session's keys are of no use to a new link.
        let session = self.dir.join("session.db");
        for suffix in ["", "-wal", "-shm"] {
            let mut path = session.clone().into_os_string();
            path.push(suffix);
            let _ = std::fs::remove_file(path);
        }
        self.status("logged_out", "");
        self.emit_chats();
        // Back to a pairing code.
        self.start_bot().await;
    }

    fn error(&self, text: &str) {
        self.emit.emit(&Event::Error { text });
    }

    fn emit_chats(&self) {
        self.chats_sent_at.set(Some(Instant::now()));
        match self.store.chats() {
            Ok(mut chats) => {
                for chat in &mut chats {
                    // Media: its caption, or what it is; the icon is drawn.
                    if let Some(label) = media_label(&chat.last_kind) {
                        chat.last_text = if chat.last_caption.is_empty() {
                            label.to_owned()
                        } else {
                            std::mem::take(&mut chat.last_caption)
                        };
                    }
                    if chat.last_kind == "audio" && chat.last_duration > 0 {
                        let d = chat.last_duration;
                        chat.last_text = if d >= 3600 {
                            format!("{}:{:02}:{:02}", d / 3600, (d % 3600) / 60, d % 60)
                        } else {
                            format!("{}:{:02}", d / 60, d % 60)
                        };
                    } else if chat.last_kind == "document" || chat.last_kind == "audio" {
                        // "📄 name", "🎤 Voice message": the icon is drawn instead.
                        if let Some((_, rest)) = chat.last_text.split_once(' ') {
                            chat.last_text = rest.to_owned();
                        }
                    }
                    chat.last_text = if chat.last_kind == "system" {
                        self.name_people(&chat.last_text)
                    } else {
                        self.with_names(&chat.last_text, &chat.last_mentions)
                    };
                    if chat.last_from_me && chat.last_status > 0 && self.is_me(&chat.id) {
                        chat.last_status = READ;
                    }
                    // In a group, who wrote the last line, as in WhatsApp: a
                    // contact by first name ("Ada:"), anyone else by the
                    // whole name they gave ("Ada Deniz:"), "You:".
                    if chat.is_group && chat.last_kind != "system" {
                        if chat.last_from_me {
                            chat.last_writer = "You".to_owned();
                        } else if !chat.last_sender.is_empty() {
                            let name = self.name_of(&chat.last_sender);
                            chat.last_writer = if self.store.contact(&chat.last_sender).is_some() {
                                first_name(&name)
                            } else {
                                name
                            };
                        }
                    }
                    chat.blocked = self.blocked.contains(&chat.id);
                    // A group whose unread messages mention us: its "@".
                    if chat.is_group && chat.unread > 0 {
                        chat.mentioned = self
                            .store
                            .unread_mentions(&chat.id, chat.unread, |id| self.is_me(id));
                    }
                    // Our own chat, as WhatsApp names it: our profile name.
                    // What's stored for our number can be a username a lookup
                    // filed ("@handle") or our number, which WhatsApp doesn't show.
                    if self.is_me(&chat.id) {
                        let own = self.own_name();
                        let name = if own == "You" { &chat.name } else { &own };
                        chat.name = format!("{name} (You)");
                    }
                }
                let lists = self.store.lists().unwrap_or_default();
                self.emit.emit(&Event::Chats { chats, lists });
            }
            Err(error) => self.error(&format!("Couldn't read the chats: {error}")),
        }
    }

    /// The id a chat is filed under: without the device part, and the
    /// phone-number id of a person whose private id is known to match one.
    /// A person's id as their chat knows it: their number, also for an LID
    /// the archive has no alias for yet, which the library may know.
    async fn person_id(&mut self, jid: &Jid) -> String {
        let id = self.chat_id(jid);
        let user = jid.to_user_jid();
        if !user.is_lid() || !id.ends_with("@lid") {
            return id;
        }
        if let Some(client) = self.client.clone()
            && let Ok(Some(entry)) = client.get_lid_pn_entry(&user).await
            && let Ok(pn) = format!("{}@s.whatsapp.net", entry.phone_number).parse::<Jid>()
        {
            self.learn_alias(&user, &pn);
            return pn.to_non_ad_string();
        }
        id
    }

    fn chat_id(&self, jid: &Jid) -> String {
        let user = jid.to_user_jid();
        let id = user.to_non_ad_string();
        if user.is_lid()
            && let Some(pn) = self.store.alias(&id)
        {
            return pn;
        }
        id
    }

    fn learn_alias(&mut self, lid: &Jid, pn: &Jid) {
        let (lid_user, pn_user) = (lid.to_user_jid(), pn.to_user_jid());
        if !lid_user.is_lid() || !pn_user.is_pn() {
            return;
        }
        let (lid_str, pn_str) = (lid_user.to_non_ad_string(), pn_user.to_non_ad_string());
        // Collapse any legacy `@hosted.lid` / `@hosted` rows from older archives
        // even when the normalized `@lid` alias was already recorded.
        for legacy in [lid.to_non_ad_string(), pn.to_non_ad_string()] {
            if legacy != lid_str && legacy != pn_str {
                if let Some(name) = self.store.name(&legacy)
                    && self.store.name(&pn_str).is_none()
                {
                    let _ = self.store.set_name(&pn_str, &name);
                }
                if let Some(name) = self.store.contact(&legacy)
                    && self.store.contact(&pn_str).is_none()
                {
                    let _ = self.store.set_contact(&pn_str, Some(&name));
                }
                let _ = self.store.merge_chat(&legacy, &pn_str);
                let _ = self.store.merge_receipts(&legacy, &pn_str);
                self.outbox.rename_chat(&legacy, &pn_str);
            }
        }
        if self.store.alias(&lid_str).as_deref() == Some(pn_str.as_str()) {
            return;
        }
        let _ = self.store.set_alias(&lid_str, &pn_str);
        let _ = self.store.merge_chat(&lid_str, &pn_str);
        let _ = self.store.merge_receipts(&lid_str, &pn_str);
        self.outbox.rename_chat(&lid_str, &pn_str);
        if let Some(name) = self.store.name(&lid_str) {
            let _ = self.store.set_name(&pn_str, &name);
        }
        if let Some(name) = self.store.contact(&lid_str)
            && self.store.contact(&pn_str).is_none()
        {
            let _ = self.store.set_contact(&pn_str, Some(&name));
        }
    }

    /// A live message. Returns whether it changed the archive, or an error
    /// if persisting to SQLite failed.
    fn ingest(&mut self, message: &wa::Message, info: &MessageInfo) -> Result<bool, String> {
        if let Some(answer) = sticker_again::answer(message, info) {
            self.stickers_answered(answer);
            return Ok(false);
        }
        let source = &info.source;
        let chat_server = source.chat.to_non_ad_string();
        // Broadcast lists are not shown; status posts are, on their own
        // page. Channels aren't in WinZap.
        if (chat_server.ends_with("@broadcast") && chat_server != STATUS_CHAT)
            || chat_server.ends_with("@newsletter")
        {
            return Ok(false);
        }
        if let Some(alt) = &source.sender_alt {
            self.learn_alias(&source.sender, alt);
            self.learn_alias(alt, &source.sender);
        }
        if !source.is_group
            && let Some(alt) = &source.recipient_alt
        {
            self.learn_alias(&source.chat, alt);
            self.learn_alias(alt, &source.chat);
        }
        let sender = self.chat_id(&source.sender);
        if !source.is_from_me && !info.push_name.is_empty() {
            let _ = self.store.set_name(&sender, &info.push_name);
        }
        // A business goes by its verified name, as WhatsApp shows it.
        if !source.is_from_me
            && let Some(verified) = info
                .verified_name
                .as_ref()
                .and_then(|verified| verified.name.as_deref())
                .filter(|name| !name.trim().is_empty())
        {
            let _ = self.store.set_name(&sender, verified.trim());
        }
        if !source.is_from_me
            && info.push_name.is_empty()
            && let Some(handle) = info
                .sender_username()
                .map(|u| u.trim().trim_start_matches('@'))
                .filter(|u| !u.is_empty())
            && !self.is_me(&sender)
            && self.store.contact(&sender).is_none()
            && self
                .store
                .name(&sender)
                .is_none_or(|name| name.is_empty() || name.starts_with('@'))
        {
            let _ = self.store.set_name(&sender, &format!("@{handle}"));
        }
        if source.is_from_me
            && !source.is_group
            && let Some(handle) = info
                .recipient_username()
                .map(|u| u.trim().trim_start_matches('@'))
                .filter(|u| !u.is_empty())
        {
            let peer = self.chat_id(&source.chat);
            if !self.is_me(&peer)
                && self.store.contact(&peer).is_none()
                && self
                    .store
                    .name(&peer)
                    .is_none_or(|name| name.is_empty() || name.starts_with('@'))
            {
                let _ = self.store.set_name(&peer, &format!("@{handle}"));
            }
        }
        let sender_verified = (!source.is_from_me)
            .then(|| {
                info.verified_level
                    .as_deref()
                    .map(|lvl| lvl.eq_ignore_ascii_case("high"))
            })
            .flatten();
        if let Some(verified) = sender_verified
            && self.store.set_verified(&sender, verified).unwrap_or(false)
        {
            self.chats_changed();
        }
        let base = message.get_base_message();
        if let Some(protocol) = base.protocol_message.as_option()
            && protocol.r#type == Some(wa::message::protocol_message::Type::REVOKE)
        {
            if let Some(key) = protocol.key.as_option()
                && let Some(id) = key.id.as_deref()
            {
                // Whose message it was is for the sender to say in the key, so
                // the archive is asked. What WhatsApp itself stamps an admin's
                // deletion with isn't.
                let by = if source.is_from_me {
                    Deleter::Us
                } else if source.is_group && info.edit == EditAttribute::AdminRevoke {
                    Deleter::Admin
                } else {
                    Deleter::Sender(&sender)
                };
                self.revoked(&self.chat_id(&source.chat), id, by);
            }
            return Ok(false);
        }
        if let Some(update) = base.poll_update_message.as_option() {
            // A vote in a poll: opened with the poll's secret, then counted.
            let ts = update
                .sender_timestamp_ms
                .map(|ms| ms / 1000)
                .unwrap_or(info.timestamp.as_secs());
            self.poll_vote_came(
                &self.chat_id(&source.chat),
                update,
                &source.sender,
                source.is_from_me,
                ts,
            );
            return Ok(false);
        }
        if let Some(answer) = base.enc_event_response_message.as_option() {
            // An answer to an event (going, maybe, not going): opened with
            // the event's secret, then counted.
            self.event_answer_came(
                &self.chat_id(&source.chat),
                answer,
                &source.sender,
                source.is_from_me,
                info.timestamp.as_secs(),
            );
            return Ok(false);
        }
        if let Some(protocol) = base.protocol_message.as_option()
            && protocol.r#type == Some(wa::message::protocol_message::Type::MESSAGE_EDIT)
        {
            // Someone changed a message's text or caption: theirs only.
            if let (Some(id), Some(edited)) = (
                protocol.key.as_option().and_then(|key| key.id.as_deref()),
                protocol.edited_message.as_option(),
            ) {
                let editor = (!source.is_from_me).then(|| sender.clone());
                let chat = self.chat_id(&source.chat);
                // Ours, from the phone: readers' receipts will name the edit.
                if source.is_from_me {
                    let _ = self.store.set_edit_id(&chat, &info.id, id);
                }
                self.edited(&chat, id, edited, editor.as_deref());
            }
            return Ok(false);
        }
        if let Some(protocol) = base.protocol_message.as_option()
            && protocol.r#type == Some(wa::message::protocol_message::Type::EphemeralSetting)
        {
            // A group's comes from WhatsApp itself, which knows who may change
            // it; here any member could have written it.
            if source.is_group {
                return Ok(false);
            }
            // Someone turned disappearing messages on or off in a chat: the
            // line WhatsApp shows for it, where it happened.
            let chat = self.chat_id(&source.chat);
            let seconds = protocol.ephemeral_expiration.unwrap_or(0);
            let at = info.timestamp.as_secs();
            let who = if source.is_from_me {
                "You".to_owned()
            } else {
                self.name_of(&sender)
            };
            self.disappearing_set(&chat, seconds, at);
            self.disappearing_notice(&chat, &info.id, at, &who, seconds);
            return Ok(false);
        }
        if let Some(protocol) = base.protocol_message.as_option()
            && protocol.r#type == Some(wa::message::protocol_message::Type::GroupMemberLabelChange)
        {
            if source.is_group
                && let Some(label) = protocol.member_label.as_option()
            {
                let label = label.label.clone().unwrap_or_default();
                self.label_changed(&self.chat_id(&source.chat), &source.sender, &label);
            }
            return Ok(false);
        }
        if let Some(keep) = base.keep_in_chat_message.as_option() {
            // Someone kept a message in a chat whose messages disappear.
            if let Some(id) = keep.key.as_option().and_then(|key| key.id.as_deref()) {
                let kept = keep.keep_type == Some(wa::KeepType::KEEP_FOR_ALL);
                self.kept_elsewhere(&self.chat_id(&source.chat), id, kept);
            }
            return Ok(false);
        }
        if let Some(pin) = base.pin_in_chat_message.as_option() {
            let seconds = message
                .message_context_info
                .as_option()
                .and_then(|info| info.message_add_on_duration_in_secs)
                .unwrap_or(7 * 86_400);
            let at = info.timestamp.as_secs();
            self.pinned_elsewhere(&self.chat_id(&source.chat), pin, seconds, at);
            return Ok(false);
        }
        if let Some(reaction) = message.get_base_message().reaction_message.as_option() {
            let reactor = if source.is_from_me {
                String::new()
            } else {
                sender
            };
            let ts = reaction
                .sender_timestamp_ms
                .unwrap_or(info.timestamp.as_secs() * 1000);
            self.reacted(&self.chat_id(&source.chat), reaction, &reactor, ts);
            return Ok(false);
        }
        if let Some(hd) = content::hd_dual_upload(message) {
            let chat = self.chat_id(&source.chat);
            let _ = self.store.upgrade_hd_media(
                &chat,
                &hd.parent_id,
                hd.kind,
                &hd.media,
                hd.width,
                hd.height,
                hd.file_size,
                (!source.is_from_me).then_some(sender.as_str()),
            );
            return Ok(false);
        }
        // One of a kind WinZap doesn't know yet, from somebody else: said to
        // have come, as WhatsApp does.
        let Some(content) = content(message).or_else(|| {
            (!source.is_from_me && chat_server != STATUS_CHAT)
                .then(|| shop::unread(message))
                .flatten()
        }) else {
            return Ok(false);
        };
        let message = Message {
            id: info.id.to_string(),
            chat: self.chat_id(&source.chat),
            sender_name: if source.is_from_me {
                String::new()
            } else {
                self.store.person_name(&sender)
            },
            sender: if source.is_from_me {
                String::new()
            } else {
                sender.clone()
            },
            receipt_sender: if source.is_from_me {
                String::new()
            } else {
                source.sender.to_non_ad_string()
            },
            from_me: source.is_from_me,
            ts: info.timestamp.as_secs(),
            // Ours, sent from another device: it reached WhatsApp.
            status: if source.is_from_me { SENT } else { 0 },
            ..content
        };
        let mut message = message;
        self.settle_quote(&mut message);
        self.people_in_call(&mut message, base);
        self.log_call_message(&message, base, "new");
        self.call_message_came(&mut message);
        let call = (message.kind == "call").then(|| message.clone());
        let sent_elsewhere =
            (source.is_from_me && !info.is_offline && !self.is_this_device(&source.sender))
                .then(|| (message.chat.clone(), message.ts));
        let msg_chat = message.chat.clone();
        let msg_id = message.id.clone();
        let (msg_from_me, msg_ts) = (message.from_me, message.ts);
        let added = self.file(message, true)?;
        // Here already: sent again, with how the call went.
        if !added && let Some(call) = &call {
            self.call_told(call);
        }
        if added {
            self.catch_up_on(&msg_chat, &msg_id, msg_from_me, msg_ts);
        }
        if added && source.is_from_me {
            self.reconcile_prearrived_receipts(&msg_chat, &msg_id);
        }
        if added && let Some((chat, at)) = sent_elsewhere {
            self.emit.emit(&Event::Elsewhere { chat: &chat, at });
        }
        if let Some(verified) = sender_verified
            && self.store.set_verified(&sender, verified).unwrap_or(false)
            && !added
        {
            self.chats_changed();
        }
        Ok(added)
    }

    /// Adds a message to the archive and tells the interface about it.
    /// `counts` says whether an incoming one raises the unread count.
    fn file(&mut self, message: Message, counts: bool) -> Result<bool, String> {
        // Already read on the phone (its receipt came first): no unread.
        let read_already = !message.from_me
            && self
                .read_elsewhere
                .covers(&message.chat, &message.id, message.ts);
        // In the place of a "waiting for this message", which was counted.
        let waited = message.kind != "waiting"
            && self
                .store
                .original(&message.chat, &message.id)
                .is_ok_and(|kept| kept.is_some_and(|kept| kept.kind == "waiting"));
        let unread = u32::from(counts && !message.from_me && !read_already && !waited);
        let added = match self.store.add_message(&message) {
            Ok(added) => added,
            Err(error) => {
                log::warn!("message not archived: {error}");
                return Err(error.to_string());
            }
        };
        if added {
            if message.kind == "sticker" {
                if let Some(hash) = media::sticker_hash_from_media(&message.media) {
                    let _ = self.store.clear_sticker_dead(&hash);
                }
                self.invalidate_stickers();
            }
            // A status post belongs to the Status page, not the chat list.
            if message.chat != STATUS_CHAT {
                let _ = self
                    .store
                    .touch_chat(&message.chat, None, message.ts, unread);
                // A new message from someone brings an archived chat back,
                // unless the phone keeps chats archived.
                if unread > 0
                    && self.store.meta(UNARCHIVE_ON_MESSAGE).as_deref() == Some("1")
                    && self.store.chat_flags(&message.chat).0
                {
                    let _ = self.store.set_archived(&message.chat, false);
                }
            }
            // Read on the phone before it got here: so are the chat's
            // older ones that were waiting as unread.
            if read_already
                && message.chat != STATUS_CHAT
                && matches!(self.store.unread_state(&message.chat), Ok(Some((unread, _))) if unread > 0)
            {
                let _ = self.store.mark_read_through(&message.chat, message.ts);
                self.chats_changed();
            }
            let mut shown = message;
            self.name_mentions(&mut shown);
            self.emit.emit(&Event::Message { message: &shown });
            // Said once, with what it says when that comes at last, unless
            // the chat was read meanwhile.
            let seen = waited
                && !matches!(self.store.unread_state(&shown.chat), Ok(Some((unread, _))) if unread > 0);
            if counts && !read_already && shown.kind != "waiting" && !seen {
                self.maybe_notify(&shown);
            }
            if shown.kind != "waiting"
                && let Some((editor, words)) = self.store.take_early_edit(&shown.chat, &shown.id)
                && let Ok(words) = wa::Message::decode_from_slice(&words)
            {
                let editor = Some(editor).filter(|editor| !editor.is_empty());
                self.edited(&shown.chat, &shown.id, &words, editor.as_deref());
            }
        }
        Ok(added)
    }

    fn is_me(&self, id: &str) -> bool {
        self.me.as_deref() == Some(id) || self.me_lid.as_deref() == Some(id)
    }

    /// The name someone gave themselves on WhatsApp, as it comes along with
    /// something other than a message of theirs.
    fn goes_by(&self, id: &str, name: &str) {
        let name = name.trim();
        if !name.is_empty() && !self.is_me(id) && self.store.name(id).as_deref() != Some(name) {
            let _ = self.store.set_name(id, name);
        }
    }

    /// A notice with the people in it called what they are called now: it
    /// was written when they may have been only a number.
    fn name_people(&self, notice: &str) -> String {
        content::name_bare_numbers(notice, |id| {
            let id = self.chat_id(&id.parse::<Jid>().ok()?);
            let name = self.name_of(&id);
            let bare = name.trim_start_matches('+') == id.split('@').next().unwrap_or_default();
            // A private id we have the number of by now: the number, at least.
            (!bare || name.starts_with('+')).then_some(name)
        })
    }

    /// `@number` in a message's text and caption becomes `@Name`.
    /// Also: whether the sender is a contact (and if not, the name they
    /// gave themselves and their number), and who is mentioned, for links.
    fn name_mentions(&self, message: &mut Message) {
        // A note to ourselves is read as soon as it is sent, as WhatsApp
        // shows it.
        if message.from_me && message.status > 0 && self.is_me(&message.chat) {
            message.status = READ;
        }
        if message.kind == "system" {
            message.text = self.name_people(&message.text);
        }
        if !message.quote_sender.is_empty() {
            message.quote_name = self.name_of(&message.quote_sender);
        }
        if !message.sender.is_empty() {
            // The tag the member has now in the group, else the one the
            // message came with.
            if message.chat.ends_with("@g.us")
                && let Some(label) = self.store.member_label(&message.chat, &message.sender)
            {
                message.sender_label = label;
            }
            message.sender_saved = self.store.contact(&message.sender).is_some();
            if let Some((user, "s.whatsapp.net")) = message.sender.split_once('@') {
                message.sender_number = format!("+{user}");
            }
            if !message.sender_saved
                && let Some(own) = self
                    .store
                    .name(&message.sender)
                    .filter(|name| !name.is_empty())
            {
                message.sender_name = own;
            }
        }
        // A reply's quote keeps the text it answers but not whom it
        // mentions: each "@" and number known here becomes the name.
        if message.quote_text.contains('@') {
            message.quote_text =
                content::name_numbers(&message.quote_text, |user| self.mention_name(user));
        }
        if message.mentions.is_empty() {
            return;
        }
        message.text = self.with_names(&message.text, &message.mentions);
        message.caption = self.with_names(&message.caption, &message.mentions);
        message.mentioned = message
            .mentions
            .iter()
            .filter_map(|mentioned| mentioned.parse::<Jid>().ok())
            .map(|jid| crate::store::Mentioned {
                id: self.chat_id(&jid),
                name: self.mentioned_as(&jid),
            })
            .collect();
    }

    /// What someone is called here, "You" for us.
    fn name_of(&self, id: &str) -> String {
        if self.is_me(id) {
            "You".to_owned()
        } else {
            self.store.person_name(id)
        }
    }

    /// A reply's quoted sender as the archive files people: by phone number
    /// when their private id is known to match one. Also fills in the quoted
    /// media's kind/thumbnail/local path from the archive when available.
    fn settle_quote(&self, message: &mut Message) {
        if let Ok(jid) = message.quote_sender.parse::<Jid>() {
            message.quote_sender = self.chat_id(&jid);
        }
        // An album isn't a message here, its photos are: its first one.
        if !message.quote_id.is_empty()
            && let Some(photo) = self.store.album_photo(&message.chat, &message.quote_id)
        {
            message.quote_album = std::mem::replace(&mut message.quote_id, photo);
        }
        if !message.quote_id.is_empty()
            && let Some(quoted) = self.store.quote_preview(&message.chat, &message.quote_id)
        {
            if message.quote_kind.is_empty() {
                message.quote_kind = quoted.kind;
            }
            if message.quote_thumb.is_empty() && !quoted.thumb.is_empty() {
                message.quote_thumb = quoted.thumb;
            }
            if message.quote_media_path.is_empty() && !quoted.media_path.is_empty() {
                message.quote_media_path = quoted.media_path;
            }
            if quoted.duration > 0 {
                message.quote_duration = quoted.duration;
            }
            message.quote_opened = quoted.opened;
        }
        self.show_album_quoted(message);
    }

    /// An answer to an album shows its first photos, not one of them.
    fn show_album_quoted(&self, message: &mut Message) {
        if message.quote_album.is_empty() {
            return;
        }
        let (photos, count) = self
            .store
            .album_photos(&message.chat, &message.quote_album, 3);
        if photos.len() > 1 {
            message.quote_photos = photos;
            message.quote_photo_count = count;
        }
    }

    /// WhatsApp writes a mention as `@` and the person's number (or private
    /// id) in the text, and lists who it is beside it.
    fn with_names(&self, text: &str, mentions: &[String]) -> String {
        self.with_names_by(text, mentions, |jid| self.mentioned_as(jid))
    }

    /// The same, with who each one is from `name`.
    fn with_names_by(
        &self,
        text: &str,
        mentions: &[String],
        mut name: impl FnMut(&Jid) -> String,
    ) -> String {
        let mut text = text.to_owned();
        for mentioned in mentions {
            let Ok(jid) = mentioned.parse::<Jid>() else {
                continue;
            };
            text = replace_mention(&text, jid.user_base(), &name(&jid));
        }
        text
    }

    /// The name after the "@" of a mention, as WhatsApp shows it: ours
    /// when it is us (the name we set, so a search for it finds them),
    /// else what we call them.
    fn mentioned_as(&self, jid: &Jid) -> String {
        let id = self.chat_id(jid);
        if self.is_me(&id) || self.is_me(&jid.to_non_ad_string()) {
            self.own_name()
        } else {
            self.store.person_name(&id)
        }
    }

    /// The name we set on WhatsApp; "You" until it is known.
    fn own_name(&self) -> String {
        self.client
            .as_ref()
            .map(|client| client.push_name())
            .filter(|name| !name.trim().is_empty())
            .unwrap_or_else(|| "You".to_owned())
    }

    /// Who `@user` in a text is, when known here: by private id first (as
    /// WhatsApp writes mentions now), then by number; our own name for us.
    fn mention_name(&self, user: &str) -> Option<String> {
        for server in ["lid", "s.whatsapp.net"] {
            let raw = format!("{user}@{server}");
            let Ok(jid) = raw.parse::<Jid>() else {
                continue;
            };
            let id = self.chat_id(&jid);
            if self.is_me(&id) || self.is_me(&raw) {
                return Some(self.own_name());
            }
            if let Some(name) = self
                .store
                .contact(&id)
                .or_else(|| self.store.name(&id))
                .filter(|name| !name.is_empty())
            {
                return Some(name);
            }
        }
        None
    }

    /// Online while WinZap is in front; offline 30 seconds after it is not,
    /// so switching to another window for a moment does not flap.
    fn set_online(&mut self, online: bool) {
        if self.online_wanted == online {
            return;
        }
        self.online_wanted = online;
        self.presence_generation = self.presence_generation.wrapping_add(1);
        if online {
            self.announce_presence(true);
            return;
        }
        let generation = self.presence_generation;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            tokio::time::sleep(Duration::from_secs(30)).await;
            let _ = inputs.send(Input::OfflineDue { generation });
        });
    }

    fn announce_presence(&mut self, online: bool) {
        if !self.connected || self.online_sent == Some(online) {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        self.online_sent = Some(online);
        tokio::spawn(async move {
            let presence = client.presence();
            let result = if online {
                presence.set_available().await
            } else {
                presence.set_unavailable().await
            };
            if let Err(error) = result {
                log::debug!("presence not sent: {error}");
            }
        });
    }

    /// The "@" list's people: the group's members (not us), as WhatsApp
    /// lists them; fetched first when not known yet.
    fn mention_members(&mut self, chat: &str) {
        let Some(members) = self.group_members.get(chat).cloned() else {
            self.pending_mentions = Some(chat.to_owned());
            if !matches!(self.group_sizes.get(chat), Some(None)) {
                self.fetch_group_size(chat);
            }
            return;
        };
        let mut listed: Vec<(u8, MentionMember)> = members
            .iter()
            .map(|id| {
                let (rank, name) = if let Some(contact) = self.store.contact(id) {
                    (0, contact)
                } else if let Some(own) = self.store.name(id).filter(|name| !name.is_empty()) {
                    (1, format!("~{own}"))
                } else {
                    (2, crate::store::display_name(id, "", ""))
                };
                let number = id
                    .strip_suffix("@s.whatsapp.net")
                    .map(|user| format!("+{user}"))
                    .unwrap_or_default();
                (
                    rank,
                    MentionMember {
                        id: id.clone(),
                        name,
                        number,
                    },
                )
            })
            .collect();
        listed.sort_by(|a, b| {
            a.0.cmp(&b.0)
                .then_with(|| a.1.name.to_lowercase().cmp(&b.1.name.to_lowercase()))
        });
        let members: Vec<MentionMember> = listed.into_iter().map(|(_, member)| member).collect();
        self.emit.emit(&Event::MentionMembers { chat, members });
    }

    /// The line under an open chat's name. For a group, who is in it; for a
    /// person, their presence follows as `presence` events.
    fn chat_info(&mut self, chat: &str) {
        let Ok(jid) = chat.parse::<Jid>() else {
            return;
        };
        if jid.is_group() {
            let Some(members) = self.group_members.get(chat).cloned() else {
                self.pending_header = Some(chat.to_owned());
                if !matches!(self.group_sizes.get(chat), Some(None)) {
                    self.fetch_group_size(chat);
                }
                return;
            };
            let mut names: Vec<String> = members.iter().map(|id| self.name_of(id)).collect();
            names.sort_by_key(|name| name.to_lowercase());
            names.push("You".to_owned());
            let subtitle = names.join(", ");
            self.emit.emit(&Event::ChatInfo {
                chat,
                subtitle: &subtitle,
                others: members.len(),
            });
        } else if cfg!(feature = "demo") {
            self.emit.emit(&Event::Presence {
                id: chat,
                online: true,
                last_seen: None,
            });
        } else if let Some(client) = self.client.clone()
            && self.connected
        {
            tokio::spawn(async move {
                if let Err(error) = client.presence().subscribe(jid).await {
                    log::debug!("presence not subscribed: {error}");
                }
            });
        }
    }

    /// Who got and read one of our messages. A group's members are fetched
    /// first if needed; the answer then follows when they arrive.
    fn message_info(&mut self, chat: &str, id: &str) {
        let is_group = chat.ends_with("@g.us");
        if is_group && !self.group_members.contains_key(chat) {
            self.pending_info = Some((chat.to_owned(), id.to_owned()));
            if !matches!(self.group_sizes.get(chat), Some(None)) {
                self.fetch_group_size(chat);
            }
            return;
        }
        // Normalize any legacy `@lid` rows whose phone alias is now known and
        // collapse duplicates so each participant appears once.
        let mut people: Vec<Receipt> = Vec::new();
        for mut receipt in self.store.receipts(chat, id).unwrap_or_default() {
            if receipt.id.ends_with("@lid")
                && let Some(pn) = self.store.alias(&receipt.id)
            {
                receipt.id = pn;
            }
            if is_group && self.is_me(&receipt.id) {
                continue;
            }
            if let Some(existing) = people.iter_mut().find(|person| person.id == receipt.id) {
                existing.status = existing.status.max(receipt.status);
                if existing.delivered_at == 0 {
                    existing.delivered_at = receipt.delivered_at;
                }
                if existing.read_at == 0 {
                    existing.read_at = receipt.read_at;
                }
                if existing.played_at == 0 {
                    existing.played_at = receipt.played_at;
                }
            } else {
                people.push(receipt);
            }
        }
        if is_group {
            let members = self.group_members.get(chat).cloned().unwrap_or_default();
            // Members it has not reached yet, with nothing to show but a name.
            for member in members {
                if !people.iter().any(|person| person.id == member) {
                    people.push(Receipt {
                        id: member,
                        ..Receipt::default()
                    });
                }
            }
        } else if people.is_empty() {
            people.push(Receipt {
                id: chat.to_owned(),
                ..Receipt::default()
            });
        }
        for person in &mut people {
            person.name = self.name_of(&person.id);
        }
        // Newest read first, then newest delivered, then the rest by name.
        people.sort_by(|a, b| {
            b.read_at
                .cmp(&a.read_at)
                .then(b.delivered_at.cmp(&a.delivered_at))
                .then(a.name.cmp(&b.name))
        });
        self.emit.emit(&Event::MessageInfo {
            chat,
            id,
            is_group,
            people,
        });
    }

    /// Reconciles receipts that arrived before our own message finished filing
    /// (during optimistic send or out-of-order offline sync) so ticks promote.
    fn reconcile_prearrived_receipts(&mut self, chat: &str, id: &str) {
        if chat.ends_with("@g.us") {
            if matches!(self.store.group_receipt_counts(chat, id), Ok((got, _)) if got > 0) {
                self.settle_group_status(chat, id);
            }
        } else if let Ok(receipts) = self.store.receipts(chat, id)
            && let Some(status) = receipts.iter().map(|receipt| receipt.status).max()
            && self.store.set_status(chat, id, status).unwrap_or(false)
        {
            self.emit.emit(&Event::Tick { chat, id, status });
        }
    }

    /// A group message is delivered once every other member got it, and read
    /// once every one of them read it. The member count is fetched once.
    fn settle_group_status(&mut self, chat: &str, id: &str) {
        let size = match self.group_sizes.get(chat) {
            Some(Some(size)) => *size,
            // Being fetched.
            Some(None) => return,
            None => {
                self.fetch_group_size(chat);
                return;
            }
        };
        let Ok((got, read)) = self.store.group_receipt_counts(chat, id) else {
            return;
        };
        let status = if read >= size {
            READ
        } else if got >= size {
            DELIVERED
        } else {
            return;
        };
        if self.store.set_status(chat, id, status).unwrap_or(false) {
            self.emit.emit(&Event::Tick { chat, id, status });
        }
    }

    /// What this device tells WhatsApp when it is linked, matching official
    /// WhatsApp for Windows (`PlatformType::UWP` + full/on-demand history sync)
    /// so Android's Linked Devices screen shows the Windows icon and Chat
    /// history controls while keeping "WinZap" as the device name.
    fn device_props(&self) -> DevicePropsOverride {
        let mut config = whatsapp_rust::wacore::store::device::default_history_sync_config();
        config.on_demand_ready = Some(true);
        config.complete_on_demand_ready = Some(true);
        config.full_sync_days_limit = Some(365);
        config.full_sync_size_mb_limit = None;
        config.storage_quota_mb = Some(10_240);
        DevicePropsOverride::new()
            .with_os("WinZap".to_owned())
            .with_platform_type(wa::device_props::PlatformType::UWP)
            .with_require_full_sync(true)
            .with_history_sync_config(config)
    }

    fn fetch_group_size(&mut self, chat: &str) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return;
        };
        self.group_sizes.insert(chat.to_owned(), None);
        let inputs = self.inputs.clone();
        let chat = chat.to_owned();
        tokio::spawn(async move {
            use whatsapp_rust::wacore::iq::groups::ParticipantType;
            let (members, admins, aliases, usernames) =
                match client.groups().fetch_metadata(&jid).await {
                    // By phone number where the server gives one, as chats are filed.
                    Ok(metadata) => {
                        let mut admins = Vec::new();
                        let mut members = Vec::new();
                        let mut aliases = Vec::new();
                        let mut usernames = Vec::new();
                        for member in metadata.participants {
                            let admin = !matches!(member.participant_type, ParticipantType::Member);
                            if admin {
                                admins.push(member.jid.clone());
                                if let Some(number) = &member.phone_number {
                                    admins.push(number.clone());
                                }
                            }
                            if let Some(number) = &member.phone_number {
                                aliases.push((member.jid.clone(), number.clone()));
                            }
                            let preferred = member.phone_number.unwrap_or(member.jid);
                            if let Some(handle) = member
                                .username
                                .as_deref()
                                .map(|u| u.trim().trim_start_matches('@'))
                                .filter(|u| !u.is_empty())
                            {
                                usernames.push((preferred.clone(), handle.to_owned()));
                            }
                            members.push(preferred);
                        }
                        (Some(members), admins, aliases, usernames)
                    }
                    Err(error) => {
                        log::debug!("group members not read: {error}");
                        (None, Vec::new(), Vec::new(), Vec::new())
                    }
                };
            let _ = inputs.send(Input::GroupMembers {
                chat,
                members,
                admins,
                aliases,
                usernames,
            });
        });
    }
}

/// A file name for a message's picture: the chat and message id, with
/// anything that is not a letter or a digit replaced.
/// The computer's time zone, as the interface said: minutes ahead of UTC.
static UTC_OFFSET_MINUTES: std::sync::atomic::AtomicI32 = std::sync::atomic::AtomicI32::new(0);

/// A time (seconds since 1970) as people read it, in the computer's time
/// zone: "13 Nov 2026, 18:30".
fn when_text(seconds: i64) -> String {
    when_text_in(
        seconds,
        UTC_OFFSET_MINUTES.load(std::sync::atomic::Ordering::Relaxed),
    )
}

/// `when_text` in a time zone `minutes` ahead of UTC.
fn when_text_in(seconds: i64, minutes: i32) -> String {
    const MONTHS: [&str; 12] = [
        "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    ];
    // Less than a day either way, as a time zone is.
    if minutes.unsigned_abs() >= 24 * 60 {
        return String::new();
    }
    let Some(local) = seconds.checked_add(i64::from(minutes) * 60) else {
        return String::new();
    };
    let (year, month, day) = civil_date(local.div_euclid(86_400));
    let of_day = local.rem_euclid(86_400);
    format!(
        "{day} {} {year:04}, {:02}:{:02}",
        MONTHS[month as usize - 1],
        of_day / 3600,
        of_day % 3600 / 60
    )
}

/// The calendar date (year, month 1-12, day 1-31) of a day counted from
/// 1 Jan 1970, in the proleptic Gregorian calendar (Howard Hinnant's
/// `civil_from_days`).
fn civil_date(days: i64) -> (i64, u32, u32) {
    let days = days + 719_468;
    let era = days.div_euclid(146_097);
    let of_era = days.rem_euclid(146_097);
    let year_of_era = (of_era - of_era / 1460 + of_era / 36_524 - of_era / 146_096) / 365;
    let of_year = of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let month_from_march = (5 * of_year + 2) / 153;
    let day = (of_year - (153 * month_from_march + 2) / 5 + 1) as u32;
    let month = if month_from_march < 10 {
        month_from_march + 3
    } else {
        month_from_march - 9
    } as u32;
    let year = year_of_era + era * 400 + i64::from(month <= 2);
    (year, month, day)
}

/// Bytes as base64 in the JSON the interface reads.
fn base64_field<S: serde::Serializer>(bytes: &[u8], serializer: S) -> Result<S::Ok, S::Error> {
    use base64::Engine as _;
    serializer.serialize_str(&base64::engine::general_purpose::STANDARD.encode(bytes))
}

fn file_stem(chat: &str, id: &str) -> String {
    format!("{chat}_{id}")
        .chars()
        .map(|c| if c.is_ascii_alphanumeric() { c } else { '_' })
        .collect()
}

/// Message ids grouped by the author a receipt names: one group with no
/// author in a direct chat, one per author in a group.
fn receipt_batches(
    is_group: bool,
    ids: Vec<(String, String)>,
) -> std::collections::BTreeMap<Option<String>, Vec<String>> {
    let mut batches = std::collections::BTreeMap::<_, Vec<String>>::new();
    for (id, sender) in ids {
        let sender = (is_group && !sender.is_empty()).then_some(sender);
        batches.entry(sender).or_default().push(id);
    }
    batches
}

/// WhatsApp writes the read position in seconds or, in newer versions, in
/// milliseconds.
fn seconds(timestamp: i64) -> i64 {
    if timestamp > 100_000_000_000 {
        timestamp / 1000
    } else {
        timestamp
    }
}

fn now() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|elapsed| elapsed.as_secs() as i64)
        .unwrap_or(0)
}

/// What kind of chat a send went to, for the log: never the chat itself.
fn send_target(chat: &str) -> &'static str {
    match chat.rsplit_once('@').map(|(_, server)| server) {
        Some("g.us") => "to a group",
        Some("lid") => "to a person (lid)",
        Some("s.whatsapp.net") => "to a person (phone)",
        Some("newsletter") => "to a channel",
        Some("broadcast") => "to a status or broadcast",
        _ => "to a chat",
    }
}

/// The pairing code's squares: how many a side, then one character each.
fn qr_modules(code: &str) -> Option<(usize, String)> {
    let qr = qrcode::QrCode::new(code.as_bytes()).ok()?;
    let modules = qr
        .to_colors()
        .into_iter()
        .map(|color| match color {
            qrcode::Color::Dark => '1',
            qrcode::Color::Light => '0',
        })
        .collect();
    Some((qr.width(), modules))
}

#[cfg(test)]
mod tests {
    use super::history::history_status;
    use super::*;

    #[test]
    fn a_failed_send_is_logged_by_its_chat_kind_never_its_number() {
        assert_eq!(send_target("120363000000000000@g.us"), "to a group");
        assert_eq!(send_target("100000000000001@lid"), "to a person (lid)");
        assert_eq!(
            send_target("905550000000@s.whatsapp.net"),
            "to a person (phone)"
        );
        assert_eq!(send_target("status@broadcast"), "to a status or broadcast");
        assert_eq!(send_target("120363000000000001@newsletter"), "to a channel");
        assert_eq!(send_target("odd"), "to a chat");
        for chat in ["905550000000@s.whatsapp.net", "120363000000000000@g.us"] {
            assert!(!send_target(chat).contains(chat.split('@').next().unwrap()));
        }
    }

    /// As chrono's "%-d %b %Y, %H:%M" wrote them, which this replaced
    /// (checked against chrono on 3 million random times and zones).
    #[test]
    fn times_read_as_dates_in_the_computers_time_zone() {
        assert_eq!(when_text_in(0, 0), "1 Jan 1970, 00:00");
        assert_eq!(when_text_in(-1, 0), "31 Dec 1969, 23:59");
        assert_eq!(when_text_in(1_763_058_600, 180), "13 Nov 2025, 21:30");
        assert_eq!(when_text_in(951_782_400, 0), "29 Feb 2000, 00:00");
        assert_eq!(when_text_in(1_709_208_000, -300), "29 Feb 2024, 07:00");
        // Past midnight in the zone, still the day before in UTC.
        assert_eq!(when_text_in(1_735_686_000, 180), "1 Jan 2025, 02:00");
        // Not a time zone.
        assert_eq!(when_text_in(0, 24 * 60), "");
    }

    #[test]
    fn a_pairing_code_becomes_a_square_of_modules() {
        let (size, modules) = qr_modules("2@abc,def,ghi").unwrap();
        assert_eq!(modules.len(), size * size);
        // Every QR code starts with a dark finder pattern in its corner.
        assert!(modules.starts_with("1111111"));
    }

    #[test]
    fn commands_parse_from_the_interface_json() {
        let command: Command =
            serde_json::from_str(r#"{"cmd":"send_text","chat":"1@s.whatsapp.net","text":"hi"}"#)
                .unwrap();
        assert!(matches!(command, Command::SendText { .. }));
        let command: Command =
            serde_json::from_str(r#"{"cmd":"get_messages","chat":"1@g.us"}"#).unwrap();
        assert!(matches!(command, Command::GetMessages { limit: 200, .. }));
    }

    #[test]
    fn a_photo_to_send_parses_from_the_interface_json() {
        let command: Command = serde_json::from_str(
            r#"{"cmd":"send_media","chat":"1@g.us","kind":"image","path":"C:/a.jpg","width":800,"height":600,"thumb":"","reply_to":null}"#,
        )
        .unwrap();
        let Command::SendMedia(request) = command else {
            panic!("not a send_media");
        };
        assert_eq!(
            (
                request.kind.as_str(),
                request.width,
                request.caption.as_str()
            ),
            ("image", 800, "")
        );
        assert!(request.mentions.is_empty());
        let with_mentions: Command = serde_json::from_str(
            r#"{"cmd":"send_media","chat":"1@g.us","kind":"video","path":"C:/a.mp4","caption":"look @905551234567","mentions":["905551234567@s.whatsapp.net"]}"#,
        )
        .unwrap();
        assert!(matches!(
            with_mentions,
            Command::SendMedia(ref request)
                if request.mentions == vec!["905551234567@s.whatsapp.net"]
        ));
        let document: Command = serde_json::from_str(
            r#"{"cmd":"send_media","chat":"1@g.us","kind":"document","path":"C:/a.pdf","file_name":"a.pdf","mimetype":"application/pdf"}"#,
        )
        .unwrap();
        assert!(matches!(document, Command::SendMedia(request) if request.file_name == "a.pdf"));
    }

    #[test]
    fn a_document_shows_its_file_name() {
        let mut message = wa::Message::default();
        let mut document = wa::message::DocumentMessage::default();
        document.file_name = Some("report.pdf".into());
        message.document_message = whatsapp_rust::waproto::protobuf::MessageField::some(document);
        assert_eq!(describe(&message).as_deref(), Some("📄 report.pdf"));
    }

    #[test]
    fn receipts_name_each_author_in_groups_only() {
        let ids = vec![
            ("a".to_owned(), "1@s.whatsapp.net".to_owned()),
            ("b".to_owned(), "2@s.whatsapp.net".to_owned()),
            ("c".to_owned(), "1@s.whatsapp.net".to_owned()),
        ];
        let group = receipt_batches(true, ids.clone());
        assert_eq!(group.len(), 2);
        assert_eq!(group[&Some("1@s.whatsapp.net".to_owned())], ["a", "c"]);
        let direct = receipt_batches(false, ids);
        assert_eq!(direct.len(), 1);
        assert_eq!(direct[&None], ["a", "b", "c"]);
    }

    #[test]
    fn read_positions_in_milliseconds_become_seconds() {
        assert_eq!(seconds(1_700_000_000), 1_700_000_000);
        assert_eq!(seconds(1_700_000_000_123), 1_700_000_000);
    }

    #[test]
    fn read_sync_waits_longer_after_each_failure_up_to_a_cap() {
        let waits: Vec<u64> = (1..=8).map(|n| ReadSync::backoff(n).as_secs()).collect();
        assert_eq!(waits, [30, 60, 120, 240, 480, 900, 900, 900]);
    }

    #[test]
    fn photos_and_stickers_keep_what_their_download_needs() {
        let mut photo = wa::Message::default();
        let mut image = wa::message::ImageMessage::default();
        image.caption = Some("look".into());
        image.width = Some(800);
        image.jpeg_thumbnail = Some(vec![1, 2]);
        image.mimetype = Some("image/jpeg".into());
        photo.image_message = whatsapp_rust::waproto::protobuf::MessageField::some(image.clone());
        let shown = content(&photo).unwrap();
        assert_eq!(shown.kind, "image");
        assert_eq!(shown.caption, "look");
        assert_eq!(shown.text, "📷 Photo look");
        assert_eq!(shown.thumb, [1, 2]);
        let back = wa::message::ImageMessage::decode_from_slice(&shown.media).unwrap();
        assert_eq!(back.mimetype.as_deref(), Some("image/jpeg"));

        let mut lottie = wa::Message::default();
        let mut sticker = wa::message::StickerMessage::default();
        sticker.is_lottie = Some(true);
        lottie.sticker_message = whatsapp_rust::waproto::protobuf::MessageField::some(sticker);
        let shown = content(&lottie).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("text", "Sticker")
        );
        assert!(shown.media.is_empty());
    }

    #[test]
    fn mentions_become_names_but_not_inside_longer_numbers() {
        assert_eq!(
            replace_mention("@12 and @123, @12.", "12", "Ana"),
            "@Ana and @123, @Ana."
        );
        assert_eq!(replace_mention("no mention", "12", "Ana"), "no mention");
    }

    #[test]
    fn a_text_keeps_who_it_mentions() {
        let mut message = wa::Message::default();
        let mut text = wa::message::ExtendedTextMessage::default();
        text.text = Some("@123 hi".into());
        let mut context = wa::ContextInfo::default();
        context.mentioned_jid = vec!["123@lid".into()];
        text.context_info = whatsapp_rust::waproto::protobuf::MessageField::some(context);
        message.extended_text_message = whatsapp_rust::waproto::protobuf::MessageField::some(text);
        let shown = content(&message).unwrap();
        assert_eq!(shown.text, "@123 hi");
        assert_eq!(shown.mentions, ["123@lid"]);
    }

    #[test]
    fn history_status_of_our_messages() {
        use wa::web_message_info::Status;
        assert_eq!(history_status(Some(Status::READ)), READ);
        assert_eq!(history_status(Some(Status::DELIVERY_ACK)), DELIVERED);
        assert_eq!(history_status(Some(Status::SERVER_ACK)), SENT);
        assert_eq!(history_status(None), SENT);
    }

    #[test]
    fn a_reply_keeps_what_it_answers() {
        let mut quoted = wa::Message::default();
        quoted.conversation = Some("where?".into());
        let mut context = wa::ContextInfo::default();
        context.stanza_id = Some("orig".into());
        context.participant = Some("5@s.whatsapp.net".into());
        context.quoted_message = whatsapp_rust::waproto::protobuf::MessageField::some(quoted);
        let reply = wa::Message::text_with_context("here", context);
        let shown = content(&reply).unwrap();
        assert_eq!(shown.text, "here");
        assert_eq!(
            (
                shown.quote_id.as_str(),
                shown.quote_sender.as_str(),
                shown.quote_text.as_str()
            ),
            ("orig", "5@s.whatsapp.net", "where?")
        );
        // Kept whole, so it can be quoted or forwarded in turn.
        let back = wa::Message::decode_from_slice(&shown.proto).unwrap();
        assert_eq!(back.text_content(), Some("here"));
    }

    #[test]
    fn old_archived_messages_can_still_be_forwarded_when_text_or_pictures() {
        let text = Original {
            kind: "text".into(),
            text: "hi".into(),
            ..Original::default()
        };
        assert_eq!(
            original_message(&text).unwrap().conversation.as_deref(),
            Some("hi")
        );
        let image = wa::message::ImageMessage::default();
        let photo = Original {
            kind: "image".into(),
            media: image.encode_to_vec(),
            ..Original::default()
        };
        assert!(original_message(&photo).unwrap().image_message.is_set());
        let label_only = Original {
            kind: "text".into(),
            ..Original::default()
        };
        assert!(original_message(&label_only).is_none());
    }

    #[test]
    fn videos_audio_and_documents_keep_their_details() {
        let mut message = wa::Message::default();
        let mut video = wa::message::VideoMessage::default();
        video.seconds = Some(23);
        video.caption = Some("look".into());
        message.video_message = whatsapp_rust::waproto::protobuf::MessageField::some(video);
        let shown = content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.duration, shown.caption.as_str()),
            ("video", 23, "look")
        );
        assert!(!shown.media.is_empty());

        let mut message = wa::Message::default();
        let mut audio = wa::message::AudioMessage::default();
        audio.ptt = Some(true);
        audio.seconds = Some(7);
        message.audio_message = whatsapp_rust::waproto::protobuf::MessageField::some(audio);
        let shown = content(&message).unwrap();
        assert_eq!(
            (
                shown.kind.as_str(),
                shown.file_name.as_str(),
                shown.duration
            ),
            ("audio", "Voice message", 7)
        );

        let mut message = wa::Message::default();
        let mut document = wa::message::DocumentMessage::default();
        document.file_name = Some("a.pdf".into());
        document.file_length = Some(2048);
        message.document_message = whatsapp_rust::waproto::protobuf::MessageField::some(document);
        let shown = content(&message).unwrap();
        assert_eq!(
            (
                shown.kind.as_str(),
                shown.file_name.as_str(),
                shown.file_size
            ),
            ("document", "a.pdf", 2048)
        );
    }

    #[test]
    fn downloaded_files_get_safe_names_and_audio_types() {
        assert_eq!(safe_file_name("a/b:c?.pdf"), "a_b_c_.pdf");
        assert_eq!(safe_file_name("  ."), "file");
        assert_eq!(safe_file_name("photo\u{202E}gpj.exe"), "photogpj.exe");
        assert_eq!(safe_file_name("..\\..\\x.bat"), ".._.._x.bat");
        assert_eq!(audio_extension(Some("audio/ogg; codecs=opus")), "ogg");
        assert_eq!(audio_extension(Some("audio/mpeg")), "mp3");
    }

    #[test]
    fn picture_file_names_are_safe() {
        assert_eq!(file_stem("1@g.us", "3EB0/ab:c"), "1_g_us_3EB0_ab_c");
    }

    #[test]
    fn text_shows_as_itself_and_media_as_a_label() {
        let mut text = wa::Message::default();
        text.conversation = Some("hello".into());
        assert_eq!(describe(&text).as_deref(), Some("hello"));
        assert_eq!(describe(&wa::Message::default()), None);
    }

    #[test]
    fn history_progress_defers_100_until_local_queue_is_idle() {
        use std::sync::{Arc, Mutex};
        use wa::history_sync::HistorySyncType as Sync;

        let events: Arc<Mutex<Vec<serde_json::Value>>> = Arc::new(Mutex::new(Vec::new()));
        let captured = events.clone();
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(17);
        let emit = Emitter::new(move |json| {
            if let Ok(value) = serde_json::from_str::<serde_json::Value>(json) {
                captured.lock().unwrap().push(value);
            }
        });
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);

        let sync_events = || -> Vec<(u64, String)> {
            events
                .lock()
                .unwrap()
                .iter()
                .filter(|v| v["type"] == "sync_progress")
                .map(|v| {
                    (
                        v["percent"].as_u64().unwrap(),
                        v["stage"].as_str().unwrap().to_owned(),
                    )
                })
                .collect()
        };

        // 1. Bootstrap reports 100% immediately even when WhatsApp sent 99% and another decode is in flight.
        engine.history_decoding = true;
        engine.load_decoded_history(DecodedHistory {
            digest: [0; 32],
            slices: vec![wa::HistorySync::default()],
            msg_count: 1,
            request: None,
            sync_type: Some(Sync::INITIAL_BOOTSTRAP),
            progress: Some(99),
            generation: engine.history_gen,
        });
        assert!(!engine.store.index_behind());
        engine.process_next_history_slice();
        assert_eq!(sync_events(), vec![(100, "bootstrap".to_owned())]);

        // 2. Multi-slice RECENT chunk leaves the search index for later and interpolates smoothly up to 35%.
        engine.load_decoded_history(DecodedHistory {
            digest: [0; 32],
            slices: vec![wa::HistorySync::default(), wa::HistorySync::default()],
            msg_count: 2,
            request: None,
            sync_type: Some(Sync::RECENT),
            progress: Some(100),
            generation: engine.history_gen,
        });
        assert!(engine.store.index_behind());
        engine.process_next_history_slice();
        engine.process_next_history_slice();
        assert_eq!(
            sync_events(),
            vec![
                (100, "bootstrap".to_owned()),
                (17, "recent".to_owned()),
                (35, "recent".to_owned()),
            ]
        );
        assert!(engine.history_saw_recent_100);

        // 3. FULL starting at 18% never drops backwards below RECENT's 35%; FULL 100% caps at 99% while decoding.
        engine.load_decoded_history(DecodedHistory {
            digest: [0; 32],
            slices: vec![wa::HistorySync::default()],
            msg_count: 1,
            request: None,
            sync_type: Some(Sync::FULL),
            progress: Some(18),
            generation: engine.history_gen,
        });
        engine.process_next_history_slice();
        engine.load_decoded_history(DecodedHistory {
            digest: [0; 32],
            slices: vec![wa::HistorySync::default()],
            msg_count: 1,
            request: None,
            sync_type: Some(Sync::FULL),
            progress: Some(100),
            generation: engine.history_gen,
        });
        engine.process_next_history_slice();
        assert_eq!(
            sync_events(),
            vec![
                (100, "bootstrap".to_owned()),
                (17, "recent".to_owned()),
                (35, "recent".to_owned()),
                (46, "full".to_owned()),
                (99, "full".to_owned()),
            ]
        );
        assert!(engine.history_saw_full_100);

        // 4. When the trailing decode finishes empty and queue goes idle, 100% emits: the
        // search index doesn't hold it up, and has the history once its turn comes.
        engine.on_history_decoded(DecodedHistory {
            digest: [0; 32],
            slices: Vec::new(),
            msg_count: 0,
            request: None,
            sync_type: None,
            progress: None,
            generation: engine.history_gen,
        });
        assert_eq!(
            sync_events(),
            vec![
                (100, "bootstrap".to_owned()),
                (17, "recent".to_owned()),
                (35, "recent".to_owned()),
                (46, "full".to_owned()),
                (99, "full".to_owned()),
                (100, "full".to_owned()),
            ]
        );
        assert!(!engine.history_saw_full_100);
        assert!(engine.store.index_behind());
        engine.index_history();
        assert!(!engine.store.index_behind());

        // 5. A RECENT-only sync finishes cleanly once the idle timer fires.
        engine.load_decoded_history(DecodedHistory {
            digest: [0; 32],
            slices: vec![wa::HistorySync::default()],
            msg_count: 1,
            request: None,
            sync_type: Some(Sync::RECENT),
            progress: Some(100),
            generation: engine.history_gen,
        });
        engine.process_next_history_slice();
        let idle_gen = engine.history_idle_gen;
        engine.on_history_idle_check(idle_gen);
        assert_eq!(sync_events().last(), Some(&(100, "recent".to_owned())));
    }

    #[test]
    fn fresh_link_enrichment_does_not_burn_flags_on_empty_store() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(19);
        let emit = Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        assert!(engine.store.is_empty());
        engine.ask_about_chats();
        assert!(engine.lids_asked.is_empty());
        assert!(engine.businesses_asked.is_empty());
    }

    #[test]
    fn chats_that_come_after_the_first_are_asked_about_too() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(23);
        let emit = Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        let file = |engine: &Engine, chat: &str| {
            let message = Message {
                id: format!("ID{chat}"),
                chat: chat.to_owned(),
                ts: 100,
                kind: "text".to_owned(),
                text: "hello".to_owned(),
                ..Message::default()
            };
            engine.store.add_message(&message).unwrap();
            engine.store.touch_chat(chat, None, 100, 0).unwrap();
        };
        let ids = |jids: Vec<Jid>| -> Vec<String> {
            let mut ids: Vec<String> = jids.iter().map(Jid::to_non_ad_string).collect();
            ids.sort();
            ids
        };
        // Just linked: the call history is here, and then the chats come.
        file(&engine, "905551112233@s.whatsapp.net");
        file(&engine, "100000000000001@lid");
        assert_eq!(
            ids(engine.businesses_to_ask()),
            ["100000000000001@lid", "905551112233@s.whatsapp.net"]
        );
        assert_eq!(ids(engine.lids_to_ask()), ["100000000000001@lid"]);
        file(&engine, "905551112244@s.whatsapp.net");
        file(&engine, "120363000000000001@g.us");
        assert_eq!(
            ids(engine.businesses_to_ask()),
            ["905551112244@s.whatsapp.net"]
        );
        // Each once, but for those there was no answer about.
        assert!(engine.businesses_to_ask().is_empty());
        assert!(engine.lids_to_ask().is_empty());
        engine.ask_again(&["905551112233@s.whatsapp.net".to_owned()]);
        assert_eq!(
            ids(engine.businesses_to_ask()),
            ["905551112233@s.whatsapp.net"]
        );
    }
}

/// What the phone has read that this archive could not mark yet: a read
/// receipt can come before the message it names is decrypted and filed.
#[derive(Default)]
struct ReadElsewhere {
    /// Per chat: the messages named by a read receipt, not filed yet.
    waiting: HashMap<String, HashSet<String>>,
    /// Per chat: read up to this time (a message at or before it is read).
    through: HashMap<String, i64>,
}

impl ReadElsewhere {
    fn waiting_for(&mut self, chat: &str, id: &str) {
        let ids = self.waiting.entry(chat.to_owned()).or_default();
        // Bounded: a receipt for a message that never comes isn't kept forever.
        if ids.len() < 500 {
            ids.insert(id.to_owned());
        }
    }

    fn read_through(&mut self, chat: &str, ts: i64) {
        let at = self.through.entry(chat.to_owned()).or_insert(ts);
        *at = (*at).max(ts);
    }

    /// Whether a message being filed was read on the phone already; a named
    /// one moves the chat's read time up to it.
    fn covers(&mut self, chat: &str, id: &str, ts: i64) -> bool {
        if self.waiting.get_mut(chat).is_some_and(|ids| ids.remove(id)) {
            self.read_through(chat, ts);
            return true;
        }
        self.through.get(chat).is_some_and(|through| ts <= *through)
    }
}

/// A voice message's WAV beside it ("….play.wav"), made the first time.
fn voice_wav(path: &str) -> Result<String, String> {
    let source = std::path::Path::new(path);
    let wav = source.with_extension("play.wav");
    if !wav.exists() {
        let bytes = std::fs::read(source).map_err(|e| e.to_string())?;
        // Whole or not at all: whoever sees it there reads it at once.
        static MADE: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
        let count = MADE.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
        let part = source.with_extension(format!("play.{count}.part"));
        let made = std::fs::File::create(&part)
            .map_err(|e| e.to_string())
            .and_then(|file| voice::decode(&bytes, std::io::BufWriter::new(file)));
        if let Err(error) = made {
            let _ = std::fs::remove_file(&part);
            return Err(error);
        }
        if let Err(error) = std::fs::rename(&part, &wav) {
            let _ = std::fs::remove_file(&part);
            // Made by another at the same time, and in use already.
            if !wav.exists() {
                return Err(error.to_string());
            }
        }
    }
    Ok(wav.to_string_lossy().into_owned())
}

/// One person the "@" list offers.
#[derive(Debug, Clone, Serialize)]
pub(crate) struct MentionMember {
    pub id: String,
    /// Their name in the address book, "~" and the name they chose, or the number.
    pub name: String,
    /// "+90…", for telling apart people of one name; empty for a private id.
    pub number: String,
}
