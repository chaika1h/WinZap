//! The app's own archive: chats, messages and names, in one SQLite file.
//!
//! WhatsApp sends the history once, when the device is linked, and each new
//! message once, when it arrives. Whatever the interface shows later has to
//! come from here.

use std::collections::{HashMap, HashSet};
use std::path::Path;

use anyhow::Result;
use rusqlite::{Connection, OptionalExtension, params};
use serde::Serialize;

#[derive(Debug, Clone, Serialize)]
pub struct Chat {
    pub id: String,
    pub name: String,
    pub is_group: bool,
    pub last_text: String,
    pub last_ts: i64,
    /// The ids the newest message mentions; its `@number`s become names
    /// before the list is sent.
    #[serde(skip)]
    pub last_mentions: Vec<String>,
    /// Who wrote the newest message (empty for us), and whether it was us:
    /// a group's last line names its writer, and a community's page shows
    /// who made its last announcement.
    pub last_sender: String,
    pub last_from_me: bool,
    /// Who wrote the newest message in a group, shown before it; empty for
    /// us and in direct chats.
    pub last_writer: String,
    /// We blocked this person.
    pub blocked: bool,
    /// The newest message's kind ("text", "image"...): the list shows an
    /// icon for media.
    pub last_kind: String,
    /// Our newest message's ticks: 1 sent, 2 delivered, 3 read.
    pub last_status: u8,
    #[serde(skip)]
    pub last_duration: u32,
    #[serde(skip)]
    pub last_caption: String,
    pub unread: u32,
    /// Marked unread by hand (on the phone): a dot, whatever the count.
    pub marked_unread: bool,
    /// `person` or `group`.
    pub kind: String,
    pub archived: bool,
    /// Locked (on the phone or here): shown only under Locked chats.
    pub locked: bool,
    /// Disappearing messages: seconds each lasts, 0 for off.
    pub ephemeral: u32,
    pub muted: bool,
    /// The saved profile picture, empty when there is none (yet).
    pub avatar: String,
    /// Pinned to the top of the list.
    pub pinned: bool,
    pub favorite: bool,
    /// The ids of the lists (WhatsApp labels) the chat is in.
    pub lists: Vec<String>,
    /// Official / Meta Verified business account (`verified_level="high"`).
    pub verified: bool,
    /// One of its unread messages mentions us: WhatsApp's "@" in the list.
    pub mentioned: bool,
    /// The community a group is in (empty for none): the list draws its
    /// picture behind the group's, as WhatsApp does.
    pub community: String,
    /// The community's saved picture, empty when there is none (yet).
    pub community_avatar: String,
    /// The community's announcements group: drawn square, as the community.
    pub announcement: bool,
    /// The community's name: over a group's name in the list, and the
    /// announcements' own name there, as WhatsApp shows them.
    pub community_name: String,
}

/// One of the user's chat lists ("+ New list" on the phone).
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct List {
    pub id: String,
    pub name: String,
}

/// A WhatsApp label as the phone sends it.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Label {
    pub id: String,
    pub name: String,
    /// The proto's ListType: 5 is a list the user made.
    pub list_type: i32,
    pub order: i32,
    pub deleted: bool,
    pub active: bool,
}

/// One call from the phone's call history.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct Call {
    pub id: String,
    /// The person or group called with.
    pub peer: String,
    /// Filled in before sending.
    pub name: String,
    pub from_me: bool,
    pub ts: i64,
    /// Seconds; 0 for a call that was not answered.
    pub duration: i64,
    pub video: bool,
    /// `answered`, `missed`, `rejected`, `cancelled` or `other`.
    pub result: String,
    /// A group's voice chat: it rang nobody, so not joining it is no
    /// missed call, and Calls leaves it out (as the phone does).
    pub voice_chat: bool,
    /// A few people's call without a group: the others in it, whoever
    /// called first. Empty for a person's or a group's.
    pub people: Vec<CallWith>,
}

/// One of the others in a few people's call.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct CallWith {
    pub id: String,
    /// Filled in before sending.
    pub name: String,
}

/// A group as the server lists it: on its own, a community, or one of a
/// community's groups.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct Group {
    pub id: String,
    pub name: String,
    /// The community this group belongs to; empty for one on its own.
    pub community: String,
    pub is_community: bool,
    /// The community's announcement group.
    pub announcement: bool,
}

/// How far one person got with one of our messages, for Message info.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct Receipt {
    pub id: String,
    /// Filled in before sending.
    pub name: String,
    /// 0 not yet delivered, 2 delivered, 3 read.
    pub status: u8,
    /// Seconds since 1970; 0 when not known.
    pub delivered_at: i64,
    pub read_at: i64,
    /// A voice message: when they played it.
    pub played_at: i64,
}

/// A photo among a chat's media.
#[derive(Debug, Clone, Serialize, PartialEq)]
pub struct GalleryItem {
    pub chat: String,
    pub id: String,
    pub path: String,
    pub ts: i64,
}

/// Optional filters for [`Store::search_filtered`].
#[derive(Debug, Default, Clone, Copy)]
pub struct SearchFilter<'a> {
    /// "photo", "video", "document", "audio", or "link".
    pub kind: Option<&'a str>,
    /// "me" or a sender JID.
    pub sender: Option<&'a str>,
    /// Inclusive start unix timestamp (seconds).
    pub from_ts: Option<i64>,
    /// Inclusive end unix timestamp (seconds).
    pub to_ts: Option<i64>,
    /// Include locked chats in cross-chat search (when Locked chats is open).
    pub locked: bool,
    /// Only messages with this in them.
    pub only: Option<Only>,
    /// Which those are, for each search to keep to: [`Store::rows_with`] as a
    /// JSON array.
    pub among: Option<&'a str>,
}

/// What a search in a chat may be for by itself, whatever words are with it.
#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Only {
    Starred,
    /// Bank account numbers, also those in photos.
    Iban,
    /// A place, or a link to one on a map.
    Location,
    /// E-mail addresses, also those in photos.
    Email,
    /// Somebody mentions us.
    Mentions,
}

impl SearchFilter<'_> {
    pub fn is_active(&self) -> bool {
        self.kind.is_some()
            || self.only.is_some()
            || self.sender.is_some()
            || self.from_ts.is_some()
            || self.to_ts.is_some()
    }

    pub fn to_owned(self) -> OwnedSearchFilter {
        OwnedSearchFilter {
            kind: self.kind.map(str::to_owned),
            sender: self.sender.map(str::to_owned),
            from_ts: self.from_ts,
            to_ts: self.to_ts,
            locked: self.locked,
            only: self.only,
        }
    }
}

/// Owned counterpart to [`SearchFilter`] for deferred search retries.
#[derive(Debug, Default, Clone)]
pub struct OwnedSearchFilter {
    pub kind: Option<String>,
    pub sender: Option<String>,
    pub from_ts: Option<i64>,
    pub to_ts: Option<i64>,
    pub locked: bool,
    pub only: Option<Only>,
}

impl OwnedSearchFilter {
    pub fn as_borrowed(&self) -> SearchFilter<'_> {
        SearchFilter {
            kind: self.kind.as_deref(),
            sender: self.sender.as_deref(),
            from_ts: self.from_ts,
            to_ts: self.to_ts,
            locked: self.locked,
            only: self.only,
            among: None,
        }
    }
}

/// How a link to a place on a map is written.
const MAP_LINKS: [&str; 10] = [
    "maps.app.goo.gl",
    "goo.gl/maps",
    "google.com/maps",
    "maps.google.",
    "maps.apple.com",
    "yandex.com/maps",
    "yandex.com.tr/harita",
    "yandex.ru/maps",
    "openstreetmap.org",
    "waze.com/ul",
];

fn has_url(text: &str) -> bool {
    let lower = text.to_ascii_lowercase();
    lower.contains("http://") || lower.contains("https://") || lower.contains("www.")
}

/// What a search is for. A letter asked for without an accent is found with
/// any, so that "gorusuruz" finds "Görüşürüz"; one asked for with its accent
/// is only that one: "öldü" doesn't find every "oldu". The app picks out what
/// was found in the same way (`TextMatches` in MainWindow.Search.cs).
pub struct Wanted {
    /// As [`searchable`] makes it.
    plain: String,
    letters: Vec<(char, char)>,
}

impl Wanted {
    pub fn new(query: &str) -> Self {
        let letters = letters_of(query);
        Self {
            plain: letters.iter().map(|letter| letter.0).collect(),
            letters,
        }
    }

    pub fn is_empty(&self) -> bool {
        self.plain.is_empty()
    }

    pub fn is_in(&self, text: &str) -> bool {
        let accented = |letter: &(char, char)| letter.0 != letter.1;
        searchable(text).contains(&self.plain)
            && (!self.letters.iter().any(accented)
                || letters_of(text).windows(self.letters.len()).any(|part| {
                    part.iter().zip(&self.letters).all(|(there, asked)| {
                        there.0 == asked.0
                            && (!accented(asked)
                                || there.1 == asked.1
                                || accented(there) && (there.1 == APART || asked.1 == APART))
                    })
                }))
    }
}

/// In place of a letter whose accent is written after it, as names of files
/// from a Mac have it: which accent isn't looked at.
const APART: char = '\u{0301}';

/// A text's letters in lower case, each without its accent and with it. The
/// Turkish dotless and dotted i are one.
fn letters_of(text: &str) -> Vec<(char, char)> {
    let mut letters: Vec<(char, char)> = Vec::with_capacity(text.len());
    for letter in text.to_lowercase().chars() {
        if ('\u{0300}'..='\u{036F}').contains(&letter) {
            // "İ" in lower case is an i and a dot of its own.
            if let Some(last) = letters.last_mut()
                && (last.0, letter) != ('i', '\u{0307}')
            {
                last.1 = APART;
            }
            continue;
        }
        letters.push((
            without_accent(letter),
            if letter == 'ı' { 'i' } else { letter },
        ));
    }
    letters
}

/// A text in lower case and without accents, the Turkish dotless i as the
/// dotted one.
pub fn searchable(text: &str) -> String {
    text.to_lowercase()
        .chars()
        .filter(|letter| !('\u{0300}'..='\u{036F}').contains(letter))
        .map(without_accent)
        .collect()
}

/// A letter in lower case as the letter of a to z it is without its accent;
/// any other as it is. Those the search index has without it too, but for
/// "ı", "ł", "đ" and "ø" ([`fts_query`]).
fn without_accent(letter: char) -> char {
    if letter < '\u{00E0}' {
        return letter;
    }
    match letter {
        'à' | 'á' | 'â' | 'ã' | 'ä' | 'å' | 'ā' | 'ă' | 'ą' | 'ǎ' | 'ǟ' | 'ǻ' | 'ȁ' | 'ȃ' | 'ȧ'
        | 'ḁ' | 'ạ' | 'ả' | 'ấ' | 'ầ' | 'ẩ' | 'ẫ' | 'ậ' | 'ắ' | 'ằ' | 'ẳ' | 'ẵ' | 'ặ' => {
            'a'
        }
        'ḃ' | 'ḅ' | 'ḇ' => 'b',
        'ç' | 'ć' | 'ĉ' | 'ċ' | 'č' | 'ḉ' => 'c',
        'ď' | 'đ' | 'ḋ' | 'ḍ' | 'ḏ' | 'ḑ' | 'ḓ' => 'd',
        'è' | 'é' | 'ê' | 'ë' | 'ē' | 'ĕ' | 'ė' | 'ę' | 'ě' | 'ȅ' | 'ȇ' | 'ȩ' | 'ḕ' | 'ḗ' | 'ḙ'
        | 'ḛ' | 'ḝ' | 'ẹ' | 'ẻ' | 'ẽ' | 'ế' | 'ề' | 'ể' | 'ễ' | 'ệ' => 'e',
        'ḟ' => 'f',
        'ĝ' | 'ğ' | 'ġ' | 'ģ' | 'ǧ' | 'ǵ' | 'ḡ' => 'g',
        'ĥ' | 'ȟ' | 'ḣ' | 'ḥ' | 'ḧ' | 'ḩ' | 'ḫ' | 'ẖ' => 'h',
        'ì' | 'í' | 'î' | 'ï' | 'ĩ' | 'ī' | 'ĭ' | 'į' | 'ǐ' | 'ȉ' | 'ȋ' | 'ḭ' | 'ḯ' | 'ỉ' | 'ị'
        | 'ı' => 'i',
        'ĵ' | 'ǰ' => 'j',
        'ķ' | 'ǩ' | 'ḱ' | 'ḳ' | 'ḵ' => 'k',
        'ĺ' | 'ļ' | 'ľ' | 'ł' | 'ḷ' | 'ḹ' | 'ḻ' | 'ḽ' => 'l',
        'ḿ' | 'ṁ' | 'ṃ' => 'm',
        'ñ' | 'ń' | 'ņ' | 'ň' | 'ǹ' | 'ṅ' | 'ṇ' | 'ṉ' | 'ṋ' => 'n',
        'ò' | 'ó' | 'ô' | 'õ' | 'ö' | 'ō' | 'ŏ' | 'ő' | 'ơ' | 'ǒ' | 'ǫ' | 'ǭ' | 'ȍ' | 'ȏ' | 'ȫ'
        | 'ȭ' | 'ȯ' | 'ȱ' | 'ṍ' | 'ṏ' | 'ṑ' | 'ṓ' | 'ọ' | 'ỏ' | 'ố' | 'ồ' | 'ổ' | 'ỗ' | 'ộ'
        | 'ớ' | 'ờ' | 'ở' | 'ỡ' | 'ợ' | 'ø' => 'o',
        'ṕ' | 'ṗ' => 'p',
        'ŕ' | 'ŗ' | 'ř' | 'ȑ' | 'ȓ' | 'ṙ' | 'ṛ' | 'ṝ' | 'ṟ' => 'r',
        'ś' | 'ŝ' | 'ş' | 'š' | 'ș' | 'ṡ' | 'ṣ' | 'ṥ' | 'ṧ' | 'ṩ' => 's',
        'ţ' | 'ť' | 'ț' | 'ṫ' | 'ṭ' | 'ṯ' | 'ṱ' | 'ẗ' => 't',
        'ù' | 'ú' | 'û' | 'ü' | 'ũ' | 'ū' | 'ŭ' | 'ů' | 'ű' | 'ų' | 'ư' | 'ǔ' | 'ǖ' | 'ǘ' | 'ǚ'
        | 'ǜ' | 'ȕ' | 'ȗ' | 'ṳ' | 'ṵ' | 'ṷ' | 'ṹ' | 'ṻ' | 'ụ' | 'ủ' | 'ứ' | 'ừ' | 'ử' | 'ữ'
        | 'ự' => 'u',
        'ṽ' | 'ṿ' => 'v',
        'ŵ' | 'ẁ' | 'ẃ' | 'ẅ' | 'ẇ' | 'ẉ' | 'ẘ' => 'w',
        'ẋ' | 'ẍ' => 'x',
        'ý' | 'ÿ' | 'ŷ' | 'ȳ' | 'ẏ' | 'ẙ' | 'ỳ' | 'ỵ' | 'ỷ' | 'ỹ' => 'y',
        'ź' | 'ż' | 'ž' | 'ẑ' | 'ẓ' | 'ẕ' => 'z',
        other => other,
    }
}

/// How many messages a search for one or two letters in all chats looks at,
/// from the newest: the index has no words that short, and reading a whole
/// archive for two letters few messages have would keep everything waiting.
const SHORT_LOOKS_AT: usize = if cfg!(test) { 40 } else { 10_000 };

/// The kinds a filter is only for, as the messages' own `kind` has them; none
/// for one that goes by the words ("link").
fn kinds_of(filter: &str) -> Option<&'static [&'static str]> {
    Some(match filter {
        "photo" | "image" => &["image"],
        "video" => &["video", "ptv"],
        "media" => &["image", "video", "ptv"],
        "document" => &["document"],
        "audio" => &["audio"],
        _ => return None,
    })
}

/// Whether `needle` may be found over `shown` in a longer text: within it,
/// all around it, or across its start or its end.
fn may_run_into(shown: &str, needle: &str) -> bool {
    shown.contains(needle)
        || needle.contains(shown)
        || shown
            .char_indices()
            .any(|(at, _)| needle.starts_with(&shown[at..]))
        || needle
            .char_indices()
            .any(|(at, _)| shown.starts_with(&needle[at..]))
}

/// The full-text query for the messages that may have `needle` (made
/// [`searchable`], 3+ letters) in them. The index is without accents, but has
/// the dotless "ı" and those with a stroke as letters of their own, so each
/// three letters are asked for with both; whoever asks still checks the texts
/// found.
fn fts_query(needle: &str) -> String {
    // Enough to leave few messages to check, however long the needle.
    const MOST: usize = 32;
    // A letter of none would end the query there.
    let letters: Vec<char> = needle.chars().filter(|c| *c != '\0').collect();
    let mut asked: Vec<String> = Vec::new();
    for three in letters.windows(3) {
        let mut written = vec![String::new()];
        for letter in three {
            let ways: &[&str] = match letter {
                'i' => &["i", "ı"],
                'l' => &["l", "ł"],
                'd' => &["d", "đ"],
                'o' => &["o", "ø"],
                '"' => &["\"\""],
                other => &[&other.to_string()],
            };
            written = written
                .iter()
                .flat_map(|start| ways.iter().map(move |way| format!("{start}{way}")))
                .collect();
        }
        let any = format!("(\"{}\")", written.join("\" OR \""));
        if !asked.contains(&any) {
            asked.push(any);
        }
        if asked.len() == MOST {
            break;
        }
    }
    asked.join(" AND ")
}

fn sender_matches(actual: &str, wanted: &str) -> bool {
    if actual.eq_ignore_ascii_case(wanted) {
        return true;
    }
    let a = actual.split('@').next().unwrap_or(actual);
    let w = wanted.split('@').next().unwrap_or(wanted);
    !a.is_empty() && a == w
}

pub type PendingReadReceipts = (String, Vec<(String, String)>);

#[derive(Debug, Clone, Default, Serialize)]
pub struct Message {
    pub id: String,
    pub chat: String,
    /// Who wrote it, as a WhatsApp id. Empty for our own messages.
    pub sender: String,
    /// Original wire author JID (e.g. `@lid` in LID-addressed groups) for
    /// read/played receipts and app-state message keys; empty for our own.
    #[serde(skip)]
    pub receipt_sender: String,
    pub sender_name: String,
    pub from_me: bool,
    /// Seconds since 1970, UTC.
    pub ts: i64,
    /// The text, or for content shown as a label, the label ("📷 Photo").
    pub text: String,
    /// `text`, `image` or `sticker`: what the bubble shows.
    pub kind: String,
    /// A photo's caption.
    pub caption: String,
    /// The picture's size in pixels as the sender gave it; 0 when unknown.
    pub width: u32,
    pub height: u32,
    /// The small preview inside the message (JPEG), shown before the
    /// picture itself is downloaded.
    #[serde(serialize_with = "base64_bytes")]
    pub thumb: Vec<u8>,
    /// Where the downloaded picture is; empty until it is downloaded.
    pub media_path: String,
    /// What the download needs (the encoded ImageMessage or
    /// StickerMessage). Kept in the archive, never sent to the interface.
    #[serde(skip)]
    pub media: Vec<u8>,
    /// Our own messages: 1 sent, 2 delivered, 3 read; 0 for others'.
    pub status: u8,
    /// The WhatsApp ids the text mentions as `@number`.
    #[serde(skip)]
    pub mentions: Vec<String>,
    /// A reply: the id of the message it answers, who wrote that one, and
    /// its text or label. Empty when the message is not a reply.
    pub quote_id: String,
    pub quote_sender: String,
    pub quote_text: String,
    /// Who wrote the quoted message, as shown; filled in before sending.
    pub quote_name: String,
    /// Kind of the quoted message ("image", "video", "gif", "ptv", "sticker",
    /// "audio", "document", "location", "link", ...), empty for plain text.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub quote_kind: String,
    /// Small preview picture (JPEG/PNG) of the quoted media, when available.
    #[serde(
        default,
        serialize_with = "base64_bytes",
        skip_serializing_if = "Vec::is_empty"
    )]
    pub quote_thumb: Vec<u8>,
    /// Downloaded local image or sticker file for the quoted message, when
    /// available in the archive.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub quote_media_path: String,
    /// A quoted voice message's length in seconds, and whether a quoted view
    /// once message was opened (`heard`, of that one). Sent only when set.
    #[serde(default, skip_serializing_if = "is_zero")]
    pub quote_duration: u32,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub quote_opened: bool,
    /// The album a photo or video came in (WhatsApp's id for it): the
    /// interface shows those of one together. Empty for none.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub album: String,
    /// The album this answers, where it answers one: `quote_id` is then its
    /// first photo, which another can become as a history comes newest first.
    #[serde(skip)]
    pub quote_album: String,
    /// That album's first photos, which its quote shows side by side, and
    /// how many it has. Sent only for an album of two or more.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub quote_photos: Vec<QuotePhoto>,
    #[serde(default, skip_serializing_if = "is_zero")]
    pub quote_photo_count: u32,
    /// A video's or audio's length in seconds.
    pub duration: u32,
    /// A document's file name, and a file's size in bytes.
    pub file_name: String,
    pub file_size: u64,
    /// The message as WhatsApp sent it (encoded), to quote it in a reply or
    /// forward it. Empty for messages archived before it was kept.
    #[serde(skip)]
    pub proto: Vec<u8>,
    /// Who reacted with what, oldest first.
    pub reactions: Vec<Reaction>,
    pub starred: bool,
    /// The sender is in the address book; when not, WhatsApp shows the
    /// name they gave themselves after a "~", with their number.
    pub sender_saved: bool,
    /// "+905551234567", when the sender's number is known.
    pub sender_number: String,
    /// The sender's tag in the group ("captain"), as WhatsApp shows it by
    /// their name.
    pub sender_label: String,
    /// Who the text mentions, with the names it now shows for them.
    pub mentioned: Vec<Mentioned>,
    /// Its sender changed its text (or caption) after sending it, as
    /// WhatsApp marks it: "Edited" by its time.
    pub edited: bool,
    /// Forwarded from another chat: as WhatsApp's, it can't be edited.
    pub forwarded: bool,
    /// Kept in a chat whose messages disappear (Keep in chat).
    pub kept: bool,
    /// A video that is a GIF: it plays looped and silent in its bubble.
    pub gif: bool,
    /// A business's buttons under its message (JSON), empty for none.
    pub buttons: String,
    /// A disappearing message's lifetime (seconds), as it came; 0 for none.
    #[serde(skip)]
    pub expiration: u32,
    /// When it disappears, when WhatsApp said (else its time plus its
    /// lifetime); 0 for never.
    #[serde(skip)]
    pub expires_at: i64,
    /// A poll's votes, option by option (in the poll's order).
    pub votes: Vec<PollTally>,
    /// Sent from here and still on its way to WhatsApp (shows the clock icon).
    #[serde(default)]
    pub pending: bool,
    /// `pending`, and it couldn't be sent: only when somebody says so again.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub failed: bool,
    /// A voice message we listened to, here or on another of our devices:
    /// WhatsApp marks it blue. A view once message opened: theirs on one of
    /// our devices, ours by who it went to ("Opened"). Sent to the
    /// interface only when set.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub heard: bool,
    /// How many messages answer this one, as the archive has them; for the
    /// message a thread starts from, every reply in its thread (the engine
    /// counts them), and none for one in the middle of a thread. Sent only
    /// when there are some.
    #[serde(default, skip_serializing_if = "is_zero")]
    pub replies: u32,
    /// Who wrote in a thread, the newest first and a few at most, on the
    /// message it starts from: their faces are beside the number.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub repliers: Vec<Replier>,
}

fn is_zero(count: &u32) -> bool {
    *count == 0
}

/// A chat's polls' votes, by poll: (voter, the options they picked).
pub type PollVotes = std::collections::HashMap<String, Vec<(String, Vec<String>)>>;

/// One option of a poll: who picked it, as shown, and whether we did.
#[derive(Debug, Clone, Default, Serialize)]
pub struct PollTally {
    pub option: String,
    pub voters: Vec<String>,
    pub mine: bool,
}

/// A message a search found: chat, id, time, ours, sender, the text matched.
/// chat, id, ts, from me, sender, text, tick status.
pub type Found = (String, String, i64, bool, String, String, u8);

/// Someone a message mentions, as `@name` in its text.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct Mentioned {
    pub id: String,
    pub name: String,
}

/// Someone who wrote in a thread, as the interface shows them.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct Replier {
    /// For their picture; empty for us.
    pub id: String,
    pub name: String,
    pub mine: bool,
}

/// The replies under a message, and replies to those.
#[derive(Debug, Default, PartialEq)]
pub struct ThreadSummary {
    pub count: u32,
    /// Who wrote them (their id, or ours), each once, the newest first.
    pub people: Vec<(String, bool)>,
}

/// One person's reaction, as the interface shows it.
#[derive(Debug, Clone, Default, Serialize, PartialEq)]
pub struct Reaction {
    pub emoji: String,
    pub name: String,
    /// Who gave it, for their picture; empty for ours.
    pub sender: String,
    /// Ours: clicking it takes it back.
    pub mine: bool,
}

/// A message of ours that waits to be sent, as the archive keeps it.
pub struct Outgoing {
    pub id: String,
    pub chat: String,
    pub ts: i64,
    pub proto: Vec<u8>,
    pub failed: bool,
}

/// What replying to or forwarding a message needs from the archive.
#[derive(Debug, Default, PartialEq)]
pub struct Original {
    pub proto: Vec<u8>,
    pub kind: String,
    pub text: String,
    pub media: Vec<u8>,
    pub from_me: bool,
    pub sender: String,
}

/// A message's place, its encoded media message, its file and its preview.
/// chat, id, the media message, its file, its preview, and whether we sent it.
pub type MediaRow = (String, String, Vec<u8>, String, Vec<u8>, bool, i64);

/// The "chat" of stickers known by their file alone, not from a message
/// here: the phone's recent stickers and its favourites. Their id is the
/// file's SHA-256 in hex, so the panel downloads and sends them as it does
/// a chat's, and they get a file name of their own.
pub const STICKER_FILES: &str = "stickers";

/// A sticker in [`STICKER_FILES`]: its file's SHA-256 in base64 (how
/// WhatsApp names it), an encoded StickerMessage that downloads and sends
/// it, its file once downloaded, and when the phone last sent it (seconds;
/// 0 when it is not among the phone's recent ones).
pub type StickerFile = (String, Vec<u8>, String, i64);

/// A sticker made a favourite here, or no longer one (`on`), by its file's
/// hash, and when (milliseconds).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FavoriteChange {
    pub hash: String,
    pub on: bool,
    pub at: i64,
}

/// A sticker's id in [`STICKER_FILES`] for its base64 hash, and back.
pub fn sticker_file_id(hash: &str) -> Option<String> {
    use base64::Engine as _;
    let bytes = base64::engine::general_purpose::STANDARD
        .decode(hash.trim())
        .ok()?;
    (bytes.len() == 32).then(|| bytes.iter().map(|byte| format!("{byte:02x}")).collect())
}

pub fn sticker_file_hash(id: &str) -> Option<String> {
    use base64::Engine as _;
    if id.len() != 64 {
        return None;
    }
    let bytes = (0..32)
        .map(|at| u8::from_str_radix(id.get(at * 2..at * 2 + 2)?, 16).ok())
        .collect::<Option<Vec<u8>>>()?;
    Some(base64::engine::general_purpose::STANDARD.encode(bytes))
}

pub const SENT: u8 = 1;
pub const DELIVERED: u8 = 2;
pub const READ: u8 = 3;

/// What a reply shows of the message it answers, as the archive has that.
#[derive(Debug, Default, PartialEq)]
pub struct QuotePreview {
    pub kind: String,
    pub thumb: Vec<u8>,
    /// A photo's or sticker's file.
    pub media_path: String,
    /// A voice message's length, in seconds.
    pub duration: u32,
    /// A view once message, opened.
    pub opened: bool,
}

/// A photo of an album, small in the quote of an answer to it.
#[derive(Debug, Clone, Default, Serialize)]
pub struct QuotePhoto {
    pub id: String,
    /// Its small preview (JPEG), and its file once downloaded.
    #[serde(serialize_with = "base64_bytes")]
    pub thumb: Vec<u8>,
    pub media_path: String,
    /// A video: only its preview is a picture.
    pub video: bool,
}

/// A small preview, as the interface reads it; nothing for one that would be
/// huge once decoded.
fn base64_bytes<S: serde::Serializer>(bytes: &[u8], serializer: S) -> Result<S::Ok, S::Error> {
    use base64::Engine as _;
    if bytes.is_empty()
        || !crate::shape::known_and_bearable(bytes, crate::shape::MOST_PREVIEW_PIXELS)
    {
        return serializer.serialize_str("");
    }
    serializer.serialize_str(&base64::engine::general_purpose::STANDARD.encode(bytes))
}

/// Cached knowledge of whether auxiliary tables have rows that `add_message`
/// must reconcile for each inserted message.
#[derive(Debug, Clone, Copy)]
pub struct AddMessageHints {
    pub has_gone: bool,
    pub has_waiting: bool,
    pub has_stars: bool,
}

pub struct Store {
    db: Connection,
    /// The last row the search index has, while it is behind (see
    /// [`Store::let_index_wait`]); none when it has them all.
    index_upto: std::cell::Cell<Option<i64>>,
}

/// A part of the phone's history kept until it is stored.
pub struct HistoryPart {
    pub part: i64,
    pub chat: String,
    pub sender: String,
    pub id: String,
    /// When it was announced, in seconds.
    pub noted: i64,
    /// How often it was taken up again, as it is now.
    pub tries: u32,
    pub note: Vec<u8>,
    /// Itself, once it was fetched.
    pub payload: Option<Vec<u8>>,
}

/// Whether an error is the disk's, full or not letting itself be written,
/// and not of what was to be saved.
pub fn no_room(error: &anyhow::Error) -> bool {
    use rusqlite::ErrorCode as Code;
    let code = error
        .downcast_ref::<rusqlite::Error>()
        .and_then(rusqlite::Error::sqlite_error_code);
    matches!(
        code,
        Some(
            Code::DiskFull
                | Code::SystemIoFailure
                | Code::ReadOnly
                | Code::CannotOpen
                | Code::DatabaseBusy
        )
    )
}

/// The search index: every three letters of what the messages say, in lower
/// case and without accents (see [`searchable`]).
const MAKE_INDEX: &str = "CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts USING fts5(
                              text, caption, file_name,
                              content='messages',
                              content_rowid='rowid',
                              tokenize='trigram remove_diacritics 1'
                          );";

/// Where [`Store::index_upto`] is kept, for the next start.
const INDEX_UPTO: &str = "fts_upto";

/// What keeps the search index as the messages are: all of them, or only
/// those up to a row. The ones after it aren't in the index, and taking out
/// what isn't in it is an error that undoes the whole change.
fn index_triggers(upto: Option<i64>) -> String {
    let only = |row: &str| match upto {
        Some(upto) => format!("WHEN {row}.rowid <= {upto} "),
        None => String::new(),
    };
    let (new, old) = (only("new"), only("old"));
    let put = "INSERT INTO messages_fts(rowid, text, caption, file_name)
               VALUES (new.rowid, new.text, new.caption, new.file_name);";
    let take = "INSERT INTO messages_fts(messages_fts, rowid, text, caption, file_name)
                VALUES ('delete', old.rowid, old.text, old.caption, old.file_name);";
    format!(
        "DROP TRIGGER IF EXISTS messages_fts_ai;
         DROP TRIGGER IF EXISTS messages_fts_ad;
         DROP TRIGGER IF EXISTS messages_fts_au;
         CREATE TRIGGER messages_fts_ai AFTER INSERT ON messages {new}BEGIN {put} END;
         CREATE TRIGGER messages_fts_ad AFTER DELETE ON messages {old}BEGIN {take} END;
         CREATE TRIGGER messages_fts_au AFTER UPDATE OF text, caption, file_name ON messages {old}
         BEGIN {take} {put} END;"
    )
}

/// An index with the accents in it, as they were kept until 0.16, is made
/// anew without them: from the first message, a few at a time, as after a
/// history. Without room for that the old one stays, for the next start.
fn leave_accents_behind(db: &Connection) {
    let kept: rusqlite::Result<bool> = db.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master
                       WHERE name = 'messages_fts' AND sql NOT LIKE '%remove_diacritics%')",
        [],
        |row| row.get(0),
    );
    if !matches!(kept, Ok(true)) {
        return;
    }
    if let Err(error) = db.execute_batch(&format!(
        "BEGIN IMMEDIATE;
         DROP TABLE messages_fts;
         {MAKE_INDEX}
         {}
         DELETE FROM meta WHERE key = 'fts_dirty';
         INSERT OR REPLACE INTO meta (key, value) VALUES ('{INDEX_UPTO}', '0'), ('fts5_v1', '1');
         COMMIT;",
        index_triggers(Some(0))
    )) {
        let _ = db.execute_batch("ROLLBACK");
        log::warn!("the search index keeps its accents for now: {error}");
    }
}

/// The index made anew of the messages there are, and following them all.
fn index_anew() -> String {
    format!(
        "INSERT INTO messages_fts(messages_fts) VALUES('rebuild');
         DELETE FROM meta WHERE key IN ('{INDEX_UPTO}', 'fts_dirty');
         {}",
        index_triggers(None)
    )
}

/// What the photos on this PC say, read by the app when there is time: `text`
/// is NULL until then, and empty for one that says nothing. A photo is in here
/// once its file is, and goes with its message, or as that becomes another
/// kind (deleted for everyone, say). `run` has the numbers written in groups
/// without what is between them, and each IBAN by that name ([`run_of`]).
///
/// The triggers don't say OR IGNORE or OR REPLACE: a trigger does as the
/// statement that set it off says, and one that replaces would leave the
/// index with what is no longer there.
const PICTURE_TEXTS: &str = "
    CREATE TABLE picture_texts (
        row  INTEGER PRIMARY KEY,
        chat TEXT NOT NULL,
        id   TEXT NOT NULL,
        ts   INTEGER NOT NULL,
        text TEXT,
        run  TEXT NOT NULL DEFAULT '',
        UNIQUE (chat, id)
    );
    CREATE INDEX picture_texts_waiting ON picture_texts (ts) WHERE text IS NULL;
    CREATE VIRTUAL TABLE picture_texts_fts USING fts5(
        text, run,
        content='picture_texts',
        content_rowid='row',
        tokenize='trigram remove_diacritics 1'
    );
    CREATE TRIGGER picture_texts_ai AFTER INSERT ON picture_texts BEGIN
        INSERT INTO picture_texts_fts(rowid, text, run) VALUES (new.row, new.text, new.run);
    END;
    CREATE TRIGGER picture_texts_ad AFTER DELETE ON picture_texts BEGIN
        INSERT INTO picture_texts_fts(picture_texts_fts, rowid, text, run)
        VALUES ('delete', old.row, old.text, old.run);
    END;
    CREATE TRIGGER picture_texts_au AFTER UPDATE OF text, run ON picture_texts BEGIN
        INSERT INTO picture_texts_fts(picture_texts_fts, rowid, text, run)
        VALUES ('delete', old.row, old.text, old.run);
        INSERT INTO picture_texts_fts(rowid, text, run) VALUES (new.row, new.text, new.run);
    END;
    CREATE TRIGGER messages_picture_ai AFTER INSERT ON messages
    WHEN new.kind = 'image' AND new.media_path <> '' BEGIN
        INSERT INTO picture_texts (chat, id, ts) SELECT new.chat, new.id, new.ts
        WHERE NOT EXISTS (SELECT 1 FROM picture_texts WHERE chat = new.chat AND id = new.id);
    END;
    CREATE TRIGGER messages_picture_path AFTER UPDATE OF media_path ON messages
    WHEN new.kind = 'image' BEGIN
        INSERT INTO picture_texts (chat, id, ts) SELECT new.chat, new.id, new.ts
        WHERE new.media_path <> ''
          AND NOT EXISTS (SELECT 1 FROM picture_texts WHERE chat = new.chat AND id = new.id);
        DELETE FROM picture_texts
        WHERE new.media_path = '' AND chat = new.chat AND id = new.id AND text IS NULL;
    END;
    CREATE TRIGGER messages_picture_kind AFTER UPDATE OF kind ON messages
    WHEN old.kind = 'image' AND new.kind <> 'image' BEGIN
        DELETE FROM picture_texts WHERE chat = new.chat AND id = new.id;
    END;
    CREATE TRIGGER messages_picture_moved AFTER UPDATE OF chat, id ON messages
    WHEN old.kind = 'image' AND (old.chat <> new.chat OR old.id <> new.id) BEGIN
        UPDATE picture_texts SET chat = new.chat, id = new.id
        WHERE chat = old.chat AND id = old.id
          AND NOT EXISTS (SELECT 1 FROM picture_texts WHERE chat = new.chat AND id = new.id);
        DELETE FROM picture_texts WHERE chat = old.chat AND id = old.id;
    END;
    CREATE TRIGGER messages_picture_ad AFTER DELETE ON messages WHEN old.kind = 'image' BEGIN
        DELETE FROM picture_texts WHERE chat = old.chat AND id = old.id;
    END;
    INSERT INTO picture_texts (chat, id, ts)
    SELECT chat, id, ts FROM messages WHERE media_path <> '' AND kind = 'image';";

/// The most of a photo's text that is kept, in letters: a page of a book is
/// half of it.
const PICTURE_TEXT: usize = 6_000;

/// What of a photo's text is worth finding: a line with next to no letters is
/// what a pattern was taken for.
fn picture_words(read: &str) -> String {
    let lines = read.lines().map(str::trim);
    let says = |line: &&str| line.chars().filter(|one| one.is_alphanumeric()).count() >= 3;
    let words = lines.filter(says).collect::<Vec<_>>().join("\n");
    words.chars().take(PICTURE_TEXT).collect()
}

/// What an IBAN may be in, for a search index: few texts have three letters
/// any of them begins with.
fn may_have_an_iban(columns: &str) -> String {
    let begins: Vec<String> = crate::iban::beginnings()
        .map(|three| format!("\"{three}\""))
        .collect();
    format!("{{{columns}}} : ({})", begins.join(" OR "))
}

/// The line of a message its first IBAN is in, with that word before it where
/// it isn't there; the number alone, when it goes over lines.
fn iban_line(text: &str) -> Option<String> {
    let first = crate::iban::ibans_in(text).into_iter().next()?;
    let has = |line: &&str| crate::iban::ibans_in(line).contains(&first);
    let line = text.lines().find(has).map_or(&*first, str::trim);
    Some(if searchable(line).contains("iban") {
        line.to_owned()
    } else {
        format!("IBAN {line}")
    })
}

/// What of a photo's text is found in another way than it is written: its
/// IBANs, by that word too, and its other long numbers.
fn run_of(text: &str) -> String {
    let ibans = crate::iban::ibans_in(text);
    let numbers = grouped_numbers(text);
    let others = numbers.lines().filter(|run| {
        let run = run.to_ascii_uppercase();
        !ibans.iter().any(|iban| iban.contains(&run))
    });
    let ibans = ibans.iter().map(|iban| format!("IBAN {iban}"));
    ibans
        .chain(others.map(str::to_owned))
        .collect::<Vec<_>>()
        .join("\n")
}

/// The long numbers in a text that are written in groups, as one is on a
/// receipt, each in one piece and on a line of its own.
fn grouped_numbers(text: &str) -> String {
    const DIGITS: usize = 8;
    let digits = |part: &str| part.chars().filter(char::is_ascii_digit).count();
    let mut runs: Vec<String> = Vec::new();
    for line in text.lines() {
        let mut run: Vec<&str> = Vec::new();
        // One more, of nothing, for the last to end at.
        for part in line.split_whitespace().chain([""]) {
            if digits(part) > 0 && part.chars().all(|one| one.is_ascii_alphanumeric()) {
                run.push(part);
                continue;
            }
            let whole = run.concat();
            if run.len() > 1 && digits(&whole) >= DIGITS {
                runs.push(whole);
            }
            run.clear();
        }
    }
    runs.join("\n")
}

/// A message as a chat shows it, read by `shown_message`: the columns of
/// the page (`m`, from `SHOWN_INNER`), with its sender's saved name (`k`)
/// and what it quotes (`q`, from `SHOWN_JOINS`).
const SHOWN_COLUMNS: &str = "m.id, m.chat, m.sender,
    COALESCE(k.name, m.sender_name), m.from_me, m.ts, m.text,
    m.kind, m.caption, m.width, m.height, COALESCE(m.thumb, x''), m.media_path,
    m.status, m.mentions, m.quote_id, m.quote_sender, m.quote_text,
    m.duration, m.file_name, m.file_size, m.starred, m.sender_label, m.edited,
    m.forwarded, m.kept, m.gif, m.buttons, m.heard,
    CASE
        WHEN m.quote_kind <> '' THEN m.quote_kind
        WHEN q.kind = 'video' AND q.gif = 1 THEN 'gif'
        WHEN q.kind = 'text' AND length(COALESCE(q.thumb, x'')) > 0 THEN 'link'
        ELSE COALESCE(q.kind, '')
    END,
    CASE
        WHEN q.kind = 'view_once' THEN x''
        WHEN q.kind IN ('image', 'video', 'ptv', 'sticker', 'document', 'location', 'text')
             AND length(COALESCE(q.thumb, x'')) > 0 THEN q.thumb
        ELSE COALESCE(m.quote_thumb, x'')
    END,
    CASE
        WHEN q.kind IN ('image', 'sticker') THEN COALESCE(q.media_path, '')
        ELSE ''
    END,
    (SELECT COUNT(*) FROM messages r
     WHERE r.chat = m.chat AND r.quote_id = m.id AND r.quote_id <> ''),
    m.album, m.quote_album,
    CASE WHEN q.kind = 'audio' THEN COALESCE(q.duration, 0) ELSE 0 END,
    COALESCE(q.kind = 'view_once' AND q.heard = 1, 0)";

/// The columns read from `messages` for `SHOWN_COLUMNS`.
/// Only what is shown: not the encoded message or its media
/// key, which are read from disk only when needed.
const SHOWN_INNER: &str = "rowid AS r, id, chat, sender, sender_name, from_me, ts, text,
    kind, caption, width, height, thumb, media_path, status,
    mentions, quote_id, quote_sender, quote_text, quote_kind, quote_thumb,
    duration, file_name, file_size, starred, sender_label, edited, forwarded,
    kept, gif, buttons, heard, album, quote_album";

const SHOWN_JOINS: &str = "LEFT JOIN contacts k ON k.id = m.sender AND m.sender <> ''
    LEFT JOIN messages q ON q.chat = m.chat AND q.id = m.quote_id AND m.quote_id <> ''";

/// A call's columns, as `call_row` reads them.
const CALL_COLUMNS: &str = "id, peer, from_me, ts, duration, video, result, voice_chat, people";

fn call_row(row: &rusqlite::Row) -> rusqlite::Result<Call> {
    Ok(Call {
        id: row.get(0)?,
        peer: row.get(1)?,
        name: String::new(),
        from_me: row.get(2)?,
        ts: row.get(3)?,
        duration: row.get(4)?,
        video: row.get(5)?,
        result: row.get(6)?,
        voice_chat: row.get(7)?,
        people: row
            .get::<_, String>(8)?
            .split_whitespace()
            .map(|id| CallWith {
                id: id.to_owned(),
                name: String::new(),
            })
            .collect(),
    })
}

fn shown_message(row: &rusqlite::Row) -> rusqlite::Result<Message> {
    Ok(Message {
        id: row.get(0)?,
        chat: row.get(1)?,
        sender: row.get(2)?,
        receipt_sender: String::new(),
        sender_name: row.get(3)?,
        from_me: row.get(4)?,
        ts: row.get(5)?,
        text: row.get(6)?,
        kind: row.get(7)?,
        caption: row.get(8)?,
        width: row.get(9)?,
        height: row.get(10)?,
        thumb: row.get(11)?,
        media_path: row.get(12)?,
        media: Vec::new(),
        status: row.get(13)?,
        mentions: split_ids(&row.get::<_, String>(14)?),
        quote_id: row.get(15)?,
        quote_sender: row.get(16)?,
        quote_text: row.get(17)?,
        quote_name: String::new(),
        quote_kind: row.get(29)?,
        quote_thumb: row.get(30)?,
        quote_media_path: row.get(31)?,
        quote_duration: row.get(35)?,
        quote_opened: row.get(36)?,
        proto: Vec::new(),
        reactions: Vec::new(),
        sender_saved: false,
        sender_number: String::new(),
        mentioned: Vec::new(),
        duration: row.get(18)?,
        file_name: row.get(19)?,
        file_size: row.get::<_, i64>(20)? as u64,
        starred: row.get(21)?,
        sender_label: row.get(22)?,
        edited: row.get(23)?,
        forwarded: row.get(24)?,
        kept: row.get(25)?,
        gif: row.get(26)?,
        buttons: row.get(27)?,
        expiration: 0,
        expires_at: 0,
        votes: Vec::new(),
        pending: false,
        failed: false,
        heard: row.get(28)?,
        replies: row.get(32)?,
        album: row.get(33)?,
        quote_album: row.get(34)?,
        quote_photos: Vec::new(),
        quote_photo_count: 0,
        repliers: Vec::new(),
    })
}

impl Store {
    /// The archive as WinZap keeps it: encrypted with the database key
    /// (see `vault`).
    pub fn open_encrypted(path: &Path, key: &crate::vault::DbKey) -> Result<Self> {
        Self::set_up(crate::vault::connect(path, key)?)
    }

    /// A plain archive (the tests' in memory).
    #[cfg(test)]
    pub fn open(path: &Path) -> Result<Self> {
        Self::set_up(Connection::open(path)?)
    }

    fn set_up(db: Connection) -> Result<Self> {
        db.busy_timeout(std::time::Duration::from_secs(5))?;
        db.execute_batch(
            "PRAGMA journal_mode = WAL;
             PRAGMA synchronous = NORMAL;
             PRAGMA temp_store = MEMORY;
             PRAGMA cache_size = -16000;
             PRAGMA wal_autocheckpoint = 1000;
             CREATE TABLE IF NOT EXISTS chats (
                 id      TEXT PRIMARY KEY,
                 name    TEXT NOT NULL DEFAULT '',
                 last_ts INTEGER NOT NULL DEFAULT 0,
                 unread  INTEGER NOT NULL DEFAULT 0
             );
             CREATE TABLE IF NOT EXISTS messages (
                 chat        TEXT NOT NULL,
                 id          TEXT NOT NULL,
                 sender      TEXT NOT NULL DEFAULT '',
                 sender_name TEXT NOT NULL DEFAULT '',
                 from_me     INTEGER NOT NULL,
                 ts          INTEGER NOT NULL,
                 text        TEXT NOT NULL,
                 PRIMARY KEY (chat, id)
             );
             CREATE INDEX IF NOT EXISTS messages_by_time ON messages (chat, ts);
             -- A person's name as they set it themselves (push name).
             CREATE TABLE IF NOT EXISTS names (
                 id   TEXT PRIMARY KEY,
                 name TEXT NOT NULL
             );
             -- WhatsApp knows a person under two ids: one built from the phone
             -- number and a private one (LID). Both lead to the same chat.
             CREATE TABLE IF NOT EXISTS aliases (
                 lid TEXT PRIMARY KEY,
                 pn  TEXT NOT NULL
             );
             -- A person's name as saved in the phone's address book.
             CREATE TABLE IF NOT EXISTS contacts (
                 id   TEXT PRIMARY KEY,
                 name TEXT NOT NULL
             );
             -- The parts of the phone's history that aren't stored yet, as
             -- they were announced and, once fetched, as they came
             -- (engine/history_parts.rs).
             CREATE TABLE IF NOT EXISTS history_parts (
                 part    INTEGER PRIMARY KEY,
                 chat    TEXT NOT NULL,
                 sender  TEXT NOT NULL,
                 id      TEXT NOT NULL,
                 noted   INTEGER NOT NULL,
                 tries   INTEGER NOT NULL DEFAULT 0,
                 note    BLOB NOT NULL,
                 payload BLOB,
                 UNIQUE (chat, sender, id)
             );
             -- Small facts about the archive itself.
             CREATE TABLE IF NOT EXISTS meta (
                 key   TEXT PRIMARY KEY,
                 value TEXT NOT NULL
             );
             -- Profile pictures as saved, with when they were last looked up.
             CREATE TABLE IF NOT EXISTS avatars (
                 id      TEXT PRIMARY KEY,
                 path    TEXT NOT NULL,
                 fetched INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS calls (
                 id       TEXT PRIMARY KEY,
                 peer     TEXT NOT NULL,
                 from_me  INTEGER NOT NULL,
                 ts       INTEGER NOT NULL,
                 duration INTEGER NOT NULL,
                 video    INTEGER NOT NULL,
                 result   TEXT NOT NULL
             );
             CREATE TABLE IF NOT EXISTS groups (
                 id           TEXT PRIMARY KEY,
                 name         TEXT NOT NULL,
                 community    TEXT NOT NULL,
                 is_community INTEGER NOT NULL,
                 announcement INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS labels (
                 id        TEXT PRIMARY KEY,
                 name      TEXT NOT NULL,
                 list_type INTEGER NOT NULL,
                 ord       INTEGER NOT NULL,
                 deleted   INTEGER NOT NULL,
                 active    INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS label_chats (
                 label TEXT NOT NULL,
                 chat  TEXT NOT NULL,
                 PRIMARY KEY (label, chat)
             );
             -- How far each member of a group got with one of our messages.
             CREATE TABLE IF NOT EXISTS group_receipts (
                 chat        TEXT NOT NULL,
                 id          TEXT NOT NULL,
                 participant TEXT NOT NULL,
                 status      INTEGER NOT NULL,
                 PRIMARY KEY (chat, id, participant)
             );
             -- Who reacted to a message with what; `sender` is empty for us.
             -- Our edits' own ids, each to the message it changed: a reader's
             -- receipt names the edit, and counts for the message.
             -- Messages deleted (for everyone, with the line shown in their
             -- place; or for us, `text` NULL), so one that comes after its
             -- deletion (from the offline queue, the history, older
             -- messages fetched) comes deleted, or not at all.
             CREATE TABLE IF NOT EXISTS gone_messages (
                 chat TEXT NOT NULL,
                 id   TEXT NOT NULL,
                 text TEXT,
                 PRIMARY KEY (chat, id)
             );
             -- Edits of messages that aren't here yet, or can't be read yet:
             -- by whom (empty for us), and the new words.
             CREATE TABLE IF NOT EXISTS early_edits (
                 chat   TEXT NOT NULL,
                 id     TEXT NOT NULL,
                 editor TEXT NOT NULL,
                 proto  BLOB NOT NULL,
                 PRIMARY KEY (chat, id)
             );
             -- Our messages WhatsApp hasn't said it has yet, as they are sent
             -- (engine/outbox.rs).
             CREATE TABLE IF NOT EXISTS outbox (
                 id     TEXT PRIMARY KEY,
                 chat   TEXT NOT NULL,
                 ts     INTEGER NOT NULL,
                 proto  BLOB NOT NULL,
                 failed INTEGER NOT NULL DEFAULT 0
             );
             -- Stars (and unstars) the phone synced, kept for a message not
             -- here yet (the history comes after them; older messages are
             -- fetched later): it comes starred, or not.
             CREATE TABLE IF NOT EXISTS star_marks (
                 chat    TEXT NOT NULL,
                 id      TEXT NOT NULL,
                 starred INTEGER NOT NULL,
                 PRIMARY KEY (chat, id)
             );
             -- Read receipts waiting to be sent over the wire so reconnects
             -- or transient hiccups never drop phone-notification dismissal.
             CREATE TABLE IF NOT EXISTS pending_read_receipts (
                 chat   TEXT NOT NULL,
                 id     TEXT NOT NULL,
                 sender TEXT NOT NULL DEFAULT '',
                 PRIMARY KEY (chat, id)
             );
             -- Stickers made favourites here, or no longer, that the phone is
             -- still to be told of; `at` in milliseconds.
             CREATE TABLE IF NOT EXISTS favorite_changes (
                 hash     TEXT PRIMARY KEY,
                 favorite INTEGER NOT NULL,
                 at       INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS edit_ids (
                 chat TEXT NOT NULL,
                 edit TEXT NOT NULL,
                 id   TEXT NOT NULL,
                 PRIMARY KEY (chat, edit)
             );
             CREATE TABLE IF NOT EXISTS poll_votes (
                 chat    TEXT NOT NULL,
                 poll    TEXT NOT NULL,
                 voter   TEXT NOT NULL,
                 options TEXT NOT NULL,
                 ts      INTEGER NOT NULL,
                 PRIMARY KEY (chat, poll, voter)
             );
             CREATE TABLE IF NOT EXISTS reactions (
                 chat   TEXT NOT NULL,
                 id     TEXT NOT NULL,
                 sender TEXT NOT NULL,
                 emoji  TEXT NOT NULL,
                 ts     INTEGER NOT NULL,
                 PRIMARY KEY (chat, id, sender)
             );
             CREATE TABLE IF NOT EXISTS member_labels (
                 chat   TEXT NOT NULL,
                 member TEXT NOT NULL,
                 label  TEXT NOT NULL,
                 PRIMARY KEY (chat, member)
             );
             CREATE TABLE IF NOT EXISTS favorite_stickers (
                 hash TEXT PRIMARY KEY
             );
             -- Stickers known by their file alone (see STICKER_FILES): the
             -- phone's recent ones, from the history it sent at linking, and
             -- its favourites, from their sync.
             -- What people say about themselves, as last fetched, by the
             -- number (or LID) part of their id: an info pane shows it at
             -- once, before the server is asked again.
             CREATE TABLE IF NOT EXISTS abouts (
                 person TEXT PRIMARY KEY,
                 about  TEXT NOT NULL
             );
             CREATE TABLE IF NOT EXISTS chat_parents (
                 chat   TEXT PRIMARY KEY,
                 parent TEXT NOT NULL
             );
             CREATE TABLE IF NOT EXISTS sticker_files (
                 hash   TEXT PRIMARY KEY,
                 media  BLOB NOT NULL,
                 path   TEXT NOT NULL DEFAULT '',
                 recent INTEGER NOT NULL DEFAULT 0
             );
             -- Sticker hashes whose CDN reference was permanently rejected
             -- (403/410/validation): skipped on restart until cooled down or
             -- received again with a fresh reference.
             CREATE TABLE IF NOT EXISTS dead_stickers (
                 hash      TEXT PRIMARY KEY,
                 failed_at INTEGER NOT NULL
             );
             -- A chat's info as the server last gave it (members, description,
             -- about), JSON: shown at once the next time it is opened.
             CREATE TABLE IF NOT EXISTS chat_details (
                 chat    TEXT PRIMARY KEY,
                 details TEXT NOT NULL
             );",
        )?;
        // Columns added after the first release. A column that is already
        // there fails to add, which is fine.
        for column in [
            "marked_unread INTEGER NOT NULL DEFAULT 0",
            // The newest message time read here that the phone has not been
            // told about yet; 0 when there is nothing to tell.
            "read_sync INTEGER NOT NULL DEFAULT 0",
            "archived INTEGER NOT NULL DEFAULT 0",
            // Seconds since 1970 until when it is muted; -1 for ever, 0 not.
            "muted_until INTEGER NOT NULL DEFAULT 0",
            "kind TEXT NOT NULL DEFAULT ''",
            // When it was pinned (seconds since 1970); 0 when it is not.
            "pinned INTEGER NOT NULL DEFAULT 0",
            "favorite INTEGER NOT NULL DEFAULT 0",
            // The message pinned at the top of the chat, until when.
            "pinned_message TEXT NOT NULL DEFAULT ''",
            "pinned_message_until INTEGER NOT NULL DEFAULT 0",
            // Disappearing messages: how long they last, in seconds; 0 off.
            "ephemeral INTEGER NOT NULL DEFAULT 0",
            // When they were turned on, as far as known (seconds since
            // 1970); 0 not known.
            "ephemeral_since INTEGER NOT NULL DEFAULT 0",
            // Locked on the phone: kept out of the list, under Locked chats.
            "locked INTEGER NOT NULL DEFAULT 0",
            // Official / Meta Verified business account (verified_level="high").
            "verified INTEGER NOT NULL DEFAULT 0",
            // The phone said it has nothing older than what it sent: the
            // chat's start is here.
            "history_whole INTEGER NOT NULL DEFAULT 0",
        ] {
            let _ = db.execute_batch(&format!("ALTER TABLE chats ADD COLUMN {column}"));
        }
        for column in [
            "delivered_at INTEGER NOT NULL DEFAULT 0",
            "read_at INTEGER NOT NULL DEFAULT 0",
            // A voice message played, as WhatsApp's "Played".
            "played_at INTEGER NOT NULL DEFAULT 0",
        ] {
            let _ = db.execute_batch(&format!("ALTER TABLE group_receipts ADD COLUMN {column}"));
        }
        for column in [
            "kind TEXT NOT NULL DEFAULT 'text'",
            "caption TEXT NOT NULL DEFAULT ''",
            "starred INTEGER NOT NULL DEFAULT 0",
            // Kept in a chat with disappearing messages (Keep in chat).
            "kept INTEGER NOT NULL DEFAULT 0",
            // When a disappearing message goes (seconds since 1970); 0 never.
            "expires_at INTEGER NOT NULL DEFAULT 0",
            // A video that is a GIF (plays looped and silent in its bubble).
            "gif INTEGER NOT NULL DEFAULT 0",
            // A business's buttons under its message (JSON), "" for none.
            "buttons TEXT NOT NULL DEFAULT ''",
            // The sender's tag in the group, as they set it ("captain").
            "sender_label TEXT NOT NULL DEFAULT ''",
            "width INTEGER NOT NULL DEFAULT 0",
            "height INTEGER NOT NULL DEFAULT 0",
            "thumb BLOB",
            "media_path TEXT NOT NULL DEFAULT ''",
            "media BLOB",
            "status INTEGER NOT NULL DEFAULT 0",
            "mentions TEXT NOT NULL DEFAULT ''",
            "quote_id TEXT NOT NULL DEFAULT ''",
            "quote_sender TEXT NOT NULL DEFAULT ''",
            "quote_text TEXT NOT NULL DEFAULT ''",
            "quote_kind TEXT NOT NULL DEFAULT ''",
            "quote_thumb BLOB",
            "proto BLOB",
            "duration INTEGER NOT NULL DEFAULT 0",
            "file_name TEXT NOT NULL DEFAULT ''",
            "file_size INTEGER NOT NULL DEFAULT 0",
            "edited INTEGER NOT NULL DEFAULT 0",
            "forwarded INTEGER NOT NULL DEFAULT 0",
            "receipt_sender TEXT NOT NULL DEFAULT ''",
            // A voice message we listened to (Message::heard).
            "heard INTEGER NOT NULL DEFAULT 0",
            // The album a photo or video came in (Message::album).
            "album TEXT NOT NULL DEFAULT ''",
            // The album a message answers (Message::quote_album).
            "quote_album TEXT NOT NULL DEFAULT ''",
        ] {
            let _ = db.execute_batch(&format!("ALTER TABLE messages ADD COLUMN {column}"));
        }
        for column in [
            "voice_chat INTEGER NOT NULL DEFAULT 0",
            // The others in a few people's call, by id, spaces between.
            "people TEXT NOT NULL DEFAULT ''",
        ] {
            let _ = db.execute_batch(&format!("ALTER TABLE calls ADD COLUMN {column}"));
        }
        // Who said it is deleted, where only its own sender can: the message
        // comes later, and is another's after all. Empty where that is known.
        let _ = db
            .execute_batch("ALTER TABLE gone_messages ADD COLUMN sender TEXT NOT NULL DEFAULT ''");
        // A kind's messages, newest first, without reading the whole archive:
        // the sticker and GIF panels ask for theirs each time they open.
        let _ =
            db.execute_batch("CREATE INDEX IF NOT EXISTS messages_by_kind ON messages (kind, ts);");
        // A chat's info counts its media, documents and links each time it
        // opens: from an index alone, not by reading every message of a
        // large group (the links by their text, at that). The links' index
        // holds only messages with one, under the very filter the counts
        // and the Links tab use, so SQLite takes it for them.
        let _ = db.execute_batch(&format!(
            "CREATE INDEX IF NOT EXISTS messages_by_chat_kind ON messages (chat, kind, ts);
             CREATE INDEX IF NOT EXISTS messages_with_links ON messages (chat, ts) WHERE {};",
            attachment_filter("links")
        ));
        // Only the messages that carry a tag, by sender: a member's newest
        // tag is found at once instead of by reading the whole chat.
        leave_accents_behind(&db);
        db.execute_batch(MAKE_INDEX)?;
        db.execute_batch(
            "CREATE INDEX IF NOT EXISTS messages_tagged ON messages (chat, sender, ts)
             WHERE sender_label <> '';
             -- For searches: all chats' messages by time, and who is mentioned
             -- where, neither found by reading the messages themselves.
             CREATE INDEX IF NOT EXISTS messages_by_ts ON messages (ts);
             CREATE INDEX IF NOT EXISTS messages_mentions ON messages (mentions)
             WHERE mentions <> '';
             DROP INDEX IF EXISTS messages_with_mentions;
             CREATE INDEX IF NOT EXISTS messages_media_path ON messages (media_path)
             WHERE media_path <> '';
             CREATE INDEX IF NOT EXISTS messages_expiring ON messages (expires_at)
             WHERE expires_at > 0;
             CREATE INDEX IF NOT EXISTS messages_starred ON messages (ts)
             WHERE starred = 1;
             CREATE INDEX IF NOT EXISTS messages_replies ON messages (chat, quote_id)
             WHERE quote_id <> '';
             CREATE INDEX IF NOT EXISTS messages_albums ON messages (chat, album)
             WHERE album <> '';
             CREATE INDEX IF NOT EXISTS messages_album_answers ON messages (chat, quote_album)
             WHERE quote_album <> '';
             CREATE INDEX IF NOT EXISTS calls_by_peer ON calls (peer);
             CREATE INDEX IF NOT EXISTS group_receipts_by_participant ON group_receipts (participant);
             CREATE TRIGGER IF NOT EXISTS messages_fts_ai AFTER INSERT ON messages BEGIN
                 INSERT INTO messages_fts(rowid, text, caption, file_name)
                 VALUES (new.rowid, new.text, new.caption, new.file_name);
             END;
             CREATE TRIGGER IF NOT EXISTS messages_fts_ad AFTER DELETE ON messages BEGIN
                 INSERT INTO messages_fts(messages_fts, rowid, text, caption, file_name)
                 VALUES ('delete', old.rowid, old.text, old.caption, old.file_name);
             END;
             CREATE TRIGGER IF NOT EXISTS messages_fts_au AFTER UPDATE OF text, caption, file_name ON messages BEGIN
                 INSERT INTO messages_fts(messages_fts, rowid, text, caption, file_name)
                 VALUES ('delete', old.rowid, old.text, old.caption, old.file_name);
                 INSERT INTO messages_fts(rowid, text, caption, file_name)
                 VALUES (new.rowid, new.text, new.caption, new.file_name);
             END;",
        )?;
        // With the photos there are already, which then wait to be read.
        let reads_pictures: bool = db.query_row(
            "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE name = 'picture_texts')",
            [],
            |row| row.get(0),
        )?;
        if !reads_pictures {
            db.execute_batch(&format!("BEGIN IMMEDIATE; {PICTURE_TEXTS} COMMIT;"))
                .inspect_err(|_| {
                    let _ = db.execute_batch("ROLLBACK");
                })?;
        }
        let fts_ready: Option<String> = db
            .query_row("SELECT value FROM meta WHERE key = 'fts5_v1'", [], |row| {
                row.get(0)
            })
            .optional()?;
        // Left by a build that made the whole index anew after a history.
        let fts_dirty: Option<String> = db
            .query_row(
                "SELECT value FROM meta WHERE key = 'fts_dirty'",
                [],
                |row| row.get(0),
            )
            .optional()?;
        if fts_ready.as_deref() != Some("1") || fts_dirty.as_deref() == Some("1") {
            db.execute_batch(&format!(
                "BEGIN IMMEDIATE;
                 {}
                 INSERT OR REPLACE INTO meta (key, value) VALUES ('fts5_v1', '1');
                 COMMIT;",
                index_anew()
            ))?;
        }
        let store = Self {
            db,
            index_upto: std::cell::Cell::new(None),
        };
        if let Some(upto) = store.meta(INDEX_UPTO).and_then(|row| row.parse().ok()) {
            // WinZap was closed while a history came in: on from there.
            store.index_upto.set(Some(upto));
            store.pace_for_history(true);
        }
        Ok(store)
    }

    // --- the search index, behind while a history comes in ------------------
    //
    // Putting each message of a long history in the index as it comes takes
    // most of the time it takes to store it. So the index waits: it follows
    // the messages it has (their edits and deletions too), and the new ones,
    // which all come after them, are put in a few at a time when there is
    // nothing else to do. It is right at any moment, whatever stops it.

    /// Some messages aren't in the search index yet.
    pub fn index_behind(&self) -> bool {
        self.index_upto.get().is_some()
    }

    /// From here on new messages are left out of the index, until
    /// [`Store::index_more`] has put them all in.
    pub fn let_index_wait(&self) -> Result<()> {
        if self.index_behind() {
            return Ok(());
        }
        let upto: i64 =
            self.db
                .query_row("SELECT COALESCE(MAX(rowid), 0) FROM messages", [], |row| {
                    row.get(0)
                })?;
        self.all_or_nothing(|| {
            self.db.execute_batch(&index_triggers(Some(upto)))?;
            self.set_meta(INDEX_UPTO, &upto.to_string())
        })?;
        self.index_upto.set(Some(upto));
        self.pace_for_history(true);
        Ok(())
    }

    /// Puts the next `rows` messages in the index. Returns whether there are
    /// more; when not, the index follows every message again.
    pub fn index_more(&self, rows: u32) -> Result<bool> {
        let Some(upto) = self.index_upto.get() else {
            return Ok(false);
        };
        let reached = self.all_or_nothing(|| {
            let next: Option<i64> = self.db.query_row(
                "SELECT MAX(rowid) FROM
                     (SELECT rowid FROM messages WHERE rowid > ?1 ORDER BY rowid LIMIT ?2)",
                params![upto, rows],
                |row| row.get(0),
            )?;
            if let Some(next) = next {
                self.db.execute(
                    "INSERT INTO messages_fts(rowid, text, caption, file_name)
                     SELECT rowid, text, caption, file_name FROM messages
                     WHERE rowid > ?1 AND rowid <= ?2",
                    params![upto, next],
                )?;
                let more: bool = self.db.query_row(
                    "SELECT EXISTS(SELECT 1 FROM messages WHERE rowid > ?1)",
                    [next],
                    |row| row.get(0),
                )?;
                if more {
                    self.db.execute_batch(&index_triggers(Some(next)))?;
                    self.set_meta(INDEX_UPTO, &next.to_string())?;
                    return Ok(Some(next));
                }
            }
            self.db.execute_batch(&index_triggers(None))?;
            self.db
                .execute("DELETE FROM meta WHERE key = ?1", [INDEX_UPTO])?;
            Ok(None)
        })?;
        self.index_upto.set(reached);
        if reached.is_none() {
            self.pace_for_history(false);
        }
        Ok(reached.is_some())
    }

    // --- the parts of the phone's history still to be stored ---------------

    /// Keeps the note of a part, known by who sent it and its id. One noted
    /// before stays as it is: it may have its payload by now.
    pub fn note_history_part(
        &self,
        chat: &str,
        sender: &str,
        id: &str,
        note: &[u8],
        now: i64,
    ) -> Result<i64> {
        self.db.execute(
            "INSERT INTO history_parts (chat, sender, id, noted, note) VALUES (?1, ?2, ?3, ?4, ?5)
             ON CONFLICT (chat, sender, id) DO NOTHING",
            params![chat, sender, id, now, note],
        )?;
        Ok(self.db.query_row(
            "SELECT part FROM history_parts WHERE chat = ?1 AND sender = ?2 AND id = ?3",
            [chat, sender, id],
            |row| row.get(0),
        )?)
    }

    /// Keeps the part itself beside its note; none when it isn't noted.
    pub fn fill_history_part(
        &self,
        chat: &str,
        sender: &str,
        id: &str,
        payload: &[u8],
    ) -> Result<Option<i64>> {
        let part: Option<i64> = self
            .db
            .query_row(
                "SELECT part FROM history_parts WHERE chat = ?1 AND sender = ?2 AND id = ?3",
                [chat, sender, id],
                |row| row.get(0),
            )
            .optional()?;
        if let Some(part) = part {
            // Its tries were at fetching it.
            self.db.execute(
                "UPDATE history_parts SET payload = ?2, tries = 0
                 WHERE part = ?1 AND payload IS NULL",
                params![part, payload],
            )?;
        }
        Ok(part)
    }

    pub fn history_parts(&self) -> Result<u32> {
        Ok(self
            .db
            .query_row("SELECT COUNT(*) FROM history_parts", [], |row| row.get(0))?)
    }

    /// The first part noted that isn't among `but`.
    pub fn next_history_part(&self, but: &HashSet<i64>) -> Result<Option<HistoryPart>> {
        let mut parts = self
            .db
            .prepare("SELECT part FROM history_parts ORDER BY part")?;
        let mut next = None;
        for part in parts.query_map([], |row| row.get::<_, i64>(0))? {
            let part = part?;
            if !but.contains(&part) {
                next = Some(part);
                break;
            }
        }
        let Some(part) = next else {
            return Ok(None);
        };
        Ok(Some(self.db.query_row(
            "SELECT chat, sender, id, noted, tries, note, payload FROM history_parts
             WHERE part = ?1",
            [part],
            |row| {
                Ok(HistoryPart {
                    part,
                    chat: row.get(0)?,
                    sender: row.get(1)?,
                    id: row.get(2)?,
                    noted: row.get(3)?,
                    tries: row.get(4)?,
                    note: row.get(5)?,
                    payload: row.get(6)?,
                })
            },
        )?))
    }

    pub fn set_history_part_tries(&self, part: i64, tries: u32) -> Result<()> {
        self.db.execute(
            "UPDATE history_parts SET tries = ?2 WHERE part = ?1",
            params![part, tries],
        )?;
        Ok(())
    }

    pub fn drop_history_part(&self, part: i64) -> Result<()> {
        self.db
            .execute("DELETE FROM history_parts WHERE part = ?1", [part])?;
        Ok(())
    }

    /// The archive may not grow, as on a full disk.
    #[cfg(test)]
    pub fn let_disk_be_full(&self, full: bool) {
        let pages: i64 = if full {
            self.db
                .query_row("PRAGMA page_count", [], |row| row.get(0))
                .unwrap()
        } else {
            1_000_000
        };
        self.db
            .query_row(&format!("PRAGMA max_page_count = {pages}"), [], |_| Ok(()))
            .unwrap();
    }

    /// More memory and fewer checkpoints while a history is stored; given
    /// back after it.
    fn pace_for_history(&self, on: bool) {
        let _ = self.db.execute_batch(if on {
            "PRAGMA cache_size = -64000; PRAGMA wal_autocheckpoint = 10000;"
        } else {
            "PRAGMA wal_autocheckpoint = 1000;
             PRAGMA cache_size = -16000;
             PRAGMA wal_checkpoint(PASSIVE);
             PRAGMA shrink_memory;"
        });
    }

    /// Several changes as one: all of them made, or, on an error, none.
    fn all_or_nothing<T>(&self, change: impl FnOnce() -> Result<T>) -> Result<T> {
        self.db.execute_batch("BEGIN IMMEDIATE")?;
        let made = change().and_then(|made| {
            self.db.execute_batch("COMMIT")?;
            Ok(made)
        });
        if made.is_err() {
            let _ = self.db.execute_batch("ROLLBACK");
        }
        made
    }

    /// "You created group" in a group we joined later: the phone's history
    /// marks a group's creation as ours in groups we only joined (a
    /// community's, say), which WhatsApp doesn't show. Removed; how many.
    pub fn drop_false_creations(&self) -> Result<usize> {
        Ok(self.db.execute(
            "DELETE FROM messages WHERE kind = 'system' AND text LIKE 'You created group %'
             AND EXISTS (SELECT 1 FROM messages later
                 WHERE later.chat = messages.chat AND later.kind = 'system' AND later.ts >= messages.ts
                 AND (later.text LIKE 'You joined%'
                      OR (later.text LIKE '% added %'
                          AND (later.text LIKE '%You' OR later.text LIKE '%You,%' OR later.text LIKE '%You and %'))))",
            [],
        )?)
    }

    /// Everything goes: the account was unlinked.
    /// Gives back the memory SQLite keeps for pages it has read.
    pub fn shrink_memory(&self) {
        let _ = self.db.execute_batch("PRAGMA shrink_memory;");
    }

    /// Everything goes, or, on an error, nothing: half of an account's
    /// messages must not be left for the next one linked here.
    pub fn clear(&self) -> Result<()> {
        self.all_or_nothing(|| {
            // The index follows none of it: it is made anew after.
            self.db.execute_batch(&index_triggers(Some(-1)))?;
            self.db.execute_batch(
                "DELETE FROM picture_texts;
                 DELETE FROM chats; DELETE FROM messages; DELETE FROM names; DELETE FROM aliases;
                 DELETE FROM contacts; DELETE FROM meta WHERE key NOT IN ('history_days', 'fts5_v1'); DELETE FROM group_receipts;
                 DELETE FROM avatars; DELETE FROM calls; DELETE FROM groups;
                 DELETE FROM labels; DELETE FROM label_chats; DELETE FROM reactions;
                 DELETE FROM member_labels; DELETE FROM chat_details;
                 DELETE FROM favorite_stickers; DELETE FROM favorite_changes; DELETE FROM sticker_files; DELETE FROM dead_stickers; DELETE FROM abouts;
                 DELETE FROM chat_parents; DELETE FROM poll_votes; DELETE FROM edit_ids;
                 DELETE FROM pending_read_receipts; DELETE FROM star_marks; DELETE FROM gone_messages;
                 DELETE FROM outbox; DELETE FROM early_edits;
                 DELETE FROM history_parts;",
            )?;
            self.db.execute_batch(&index_anew())?;
            Ok(())
        })?;
        if self.index_upto.replace(None).is_some() {
            self.pace_for_history(false);
        }
        Ok(())
    }

    /// A chat's info as the server last gave it, JSON.
    pub fn chat_details(&self, chat: &str) -> Option<String> {
        self.db
            .query_row(
                "SELECT details FROM chat_details WHERE chat = ?1",
                [chat],
                |row| row.get(0),
            )
            .ok()
    }

    /// Whether the archive has the chat (in the list, or hidden in it).
    pub fn has_chat(&self, id: &str) -> bool {
        self.db
            .query_row("SELECT 1 FROM chats WHERE id = ?1", [id], |_| Ok(()))
            .is_ok()
    }

    pub fn set_chat_details(&self, chat: &str, details: &str) -> Result<()> {
        self.db.execute(
            "INSERT INTO chat_details (chat, details) VALUES (?1, ?2)
             ON CONFLICT (chat) DO UPDATE SET details = excluded.details",
            params![chat, details],
        )?;
        Ok(())
    }

    pub fn begin(&self) -> Result<()> {
        self.db.execute_batch("BEGIN")?;
        Ok(())
    }

    pub fn commit(&self) -> Result<()> {
        if let Err(error) = self.db.execute_batch("COMMIT") {
            let _ = self.db.execute_batch("ROLLBACK");
            return Err(error.into());
        }
        Ok(())
    }

    pub fn set_alias(&self, lid: &str, pn: &str) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO aliases (lid, pn) VALUES (?1, ?2)
                 ON CONFLICT (lid) DO UPDATE SET pn = excluded.pn
                 WHERE pn <> excluded.pn",
            )?
            .execute(params![lid, pn])?;
        Ok(())
    }

    pub fn alias(&self, lid: &str) -> Option<String> {
        self.db
            .prepare_cached("SELECT pn FROM aliases WHERE lid = ?1")
            .and_then(|mut stmt| stmt.query_row([lid], |row| row.get(0)).optional())
            .ok()
            .flatten()
    }

    /// Chats and messages filed under the private id move to the phone-number
    /// id once the two are known to be one person.
    pub fn merge_chat(&self, from: &str, into: &str) -> Result<()> {
        if from == into {
            return Ok(());
        }
        // During initial history sync most PN/LID mappings arrive before any
        // row exists under `from`; skip the 18+ merge statements when nothing
        // references `from`.
        let has_rows: i64 = self
            .db
            .prepare_cached(
                "SELECT EXISTS(SELECT 1 FROM chats WHERE id = ?1)
                     OR EXISTS(SELECT 1 FROM messages WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM pending_read_receipts WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM reactions WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM star_marks WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM gone_messages WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM outbox WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM edit_ids WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM early_edits WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM poll_votes WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM calls WHERE peer = ?1)
                     OR EXISTS(SELECT 1 FROM chat_details WHERE chat = ?1)
                     OR EXISTS(SELECT 1 FROM avatars WHERE id = ?1)
                     OR EXISTS(SELECT 1 FROM group_receipts WHERE chat = ?1)",
            )?
            .query_row([from], |row| row.get(0))?;
        if has_rows == 0 {
            return Ok(());
        }
        self.db.execute(
            "UPDATE OR IGNORE messages SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM messages WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE OR IGNORE pending_read_receipts SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM pending_read_receipts WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE OR IGNORE reactions SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM reactions WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE OR IGNORE star_marks SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM star_marks WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE outbox SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db.execute(
            "UPDATE OR IGNORE gone_messages SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM gone_messages WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE OR IGNORE edit_ids SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM edit_ids WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE OR IGNORE early_edits SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM early_edits WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE OR IGNORE poll_votes SET chat = ?2 WHERE chat = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM poll_votes WHERE chat = ?1", [from])?;
        self.db.execute(
            "UPDATE calls SET peer = ?2 WHERE peer = ?1",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM chat_details WHERE chat = ?1", [from])?;
        self.db
            .execute("DELETE FROM avatars WHERE id = ?1", [from])?;
        // A 1:1 chat's receipts are filed under the chat's id too: move them
        // with its messages, or Message info finds nothing once merged.
        self.db.execute(
            "INSERT INTO group_receipts (chat, id, participant, status, delivered_at, read_at, played_at)
             SELECT ?2, id, participant, status, delivered_at, read_at, played_at FROM group_receipts
             WHERE chat = ?1
             ON CONFLICT (chat, id, participant) DO UPDATE SET
                 status = MAX(status, excluded.status),
                 delivered_at = CASE WHEN delivered_at = 0 THEN excluded.delivered_at ELSE delivered_at END,
                 read_at = CASE WHEN read_at = 0 THEN excluded.read_at ELSE read_at END,
                 played_at = CASE WHEN played_at = 0 THEN excluded.played_at ELSE played_at END",
            params![from, into],
        )?;
        self.db
            .execute("DELETE FROM group_receipts WHERE chat = ?1", [from])?;
        let old: Option<(String, i64, u32)> = self
            .db
            .query_row(
                "SELECT name, last_ts, unread FROM chats WHERE id = ?1",
                [from],
                |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)),
            )
            .optional()?;
        if let Some((name, last_ts, unread)) = old {
            self.touch_chat(into, Some(&name), last_ts, unread)?;
            // What the phone set on the chat under its other id: archived,
            // muted, locked, pinned or a favorite there is so here too, and
            // its messages disappear; its start is here if it came there.
            self.db.execute(
                "UPDATE chats SET
                     archived = MAX(archived, (SELECT archived FROM chats WHERE id = ?1)),
                     muted_until = CASE
                         WHEN muted_until = -1 OR (SELECT muted_until FROM chats WHERE id = ?1) = -1 THEN -1
                         ELSE MAX(muted_until, (SELECT muted_until FROM chats WHERE id = ?1)) END,
                     pinned = MAX(pinned, (SELECT pinned FROM chats WHERE id = ?1)),
                     favorite = MAX(favorite, (SELECT favorite FROM chats WHERE id = ?1)),
                     verified = MAX(verified, (SELECT verified FROM chats WHERE id = ?1)),
                     locked = MAX(locked, (SELECT locked FROM chats WHERE id = ?1)),
                     ephemeral_since = CASE WHEN ephemeral > 0 THEN ephemeral_since
                         ELSE (SELECT ephemeral_since FROM chats WHERE id = ?1) END,
                     ephemeral = CASE WHEN ephemeral > 0 THEN ephemeral
                         ELSE (SELECT ephemeral FROM chats WHERE id = ?1) END,
                     history_whole = MAX(history_whole, (SELECT history_whole FROM chats WHERE id = ?1)),
                     marked_unread = MAX(marked_unread, (SELECT marked_unread FROM chats WHERE id = ?1)),
                     read_sync = MAX(read_sync, (SELECT read_sync FROM chats WHERE id = ?1)),
                     pinned_message_until = CASE WHEN pinned_message <> '' THEN pinned_message_until
                         ELSE (SELECT pinned_message_until FROM chats WHERE id = ?1) END,
                     pinned_message = CASE WHEN pinned_message <> '' THEN pinned_message
                         ELSE (SELECT pinned_message FROM chats WHERE id = ?1) END
                 WHERE id = ?2",
                params![from, into],
            )?;
            self.db.execute(
                "UPDATE OR IGNORE label_chats SET chat = ?2 WHERE chat = ?1",
                params![from, into],
            )?;
            self.db
                .execute("DELETE FROM label_chats WHERE chat = ?1", [from])?;
            self.db.execute("DELETE FROM chats WHERE id = ?1", [from])?;
        }
        Ok(())
    }

    pub fn set_name(&self, id: &str, name: &str) -> Result<()> {
        if name.is_empty() {
            return Ok(());
        }
        self.db
            .prepare_cached(
                "INSERT INTO names (id, name) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET name = excluded.name
                 WHERE name <> excluded.name",
            )?
            .execute(params![id, name])?;
        Ok(())
    }

    pub fn meta(&self, key: &str) -> Option<String> {
        self.db
            .query_row("SELECT value FROM meta WHERE key = ?1", [key], |row| {
                row.get(0)
            })
            .optional()
            .ok()
            .flatten()
    }

    pub fn set_meta(&self, key: &str, value: &str) -> Result<()> {
        self.db.execute(
            "INSERT INTO meta (key, value) VALUES (?1, ?2)
             ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            params![key, value],
        )?;
        Ok(())
    }

    /// Saves the address-book name, or forgets it when `name` is `None`:
    /// under their private id as well, and where the history gave it to the
    /// chat itself. Returns whether anything changed.
    pub fn set_contact(&self, id: &str, name: Option<&str>) -> Result<bool> {
        let changed = match name.filter(|name| !name.is_empty()) {
            Some(name) => self.db.execute(
                "INSERT INTO contacts (id, name) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET name = excluded.name
                 WHERE name <> excluded.name",
                params![id, name],
            )?,
            None => {
                let gone = self.db.execute(
                    "DELETE FROM contacts
                     WHERE id = ?1 OR id IN (SELECT lid FROM aliases WHERE pn = ?1)",
                    [id],
                )?;
                if gone > 0 {
                    self.db
                        .execute("UPDATE chats SET name = '' WHERE id = ?1", [id])?;
                }
                gone
            }
        };
        Ok(changed > 0)
    }

    /// The address book: (id, name), by name. Only phone numbers, not the
    /// private ids some contacts also have.
    pub fn contacts(&self) -> Result<Vec<(String, String)>> {
        let mut statement = self.db.prepare(
            "SELECT id, name FROM contacts WHERE id LIKE '%@s.whatsapp.net'
             ORDER BY name COLLATE NOCASE",
        )?;
        let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// Starred messages, newest first, as a chat shows them: one chat's,
    /// or (with `chat` empty) every chat's (excluding locked chats unless `locked`).
    pub fn starred(&self, chat: &str, limit: u32, locked: bool) -> Result<Vec<Message>> {
        let mut statement = self.db.prepare(&format!(
            "SELECT {SHOWN_COLUMNS}
             FROM (
                 SELECT {SHOWN_INNER} FROM messages
                 WHERE starred = 1 AND (?1 = '' OR chat = ?1)
                   AND (?1 <> '' OR ?3 OR chat NOT IN (SELECT id FROM chats WHERE locked = 1))
                 ORDER BY ts DESC, rowid DESC LIMIT ?2
             ) m
             {SHOWN_JOINS}
             ORDER BY m.ts DESC, m.r DESC"
        ))?;
        let rows = statement.query_map(params![chat, limit, locked], shown_message)?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// How many of a chat's messages are starred.
    pub fn starred_count(&self, chat: &str) -> u32 {
        self.db
            .query_row(
                "SELECT COUNT(*) FROM messages WHERE starred = 1 AND chat = ?1",
                [chat],
                |row| row.get(0),
            )
            .unwrap_or(0)
    }

    /// A message's thread: the message it answers, and the one that one
    /// answers, up to the first the archive has; then every reply to those,
    /// and replies to them, at most `limit` in all, oldest first. Also
    /// whether the first one answers a message the archive hasn't (the
    /// thread's start is missing).
    pub fn thread(&self, chat: &str, id: &str, limit: usize) -> Result<(Vec<Message>, bool)> {
        let quoted = |id: &str| -> Option<String> {
            self.db
                .query_row(
                    "SELECT quote_id FROM messages WHERE chat = ?1 AND id = ?2",
                    params![chat, id],
                    |row| row.get::<_, String>(0),
                )
                .optional()
                .ok()
                .flatten()
        };
        if quoted(id).is_none() {
            return Ok((Vec::new(), false));
        }
        // Up: what each answers, while the archive has it.
        let mut root = id.to_owned();
        let mut seen: HashSet<String> = HashSet::from([root.clone()]);
        let mut partial = false;
        while let Some(parent) = quoted(&root).filter(|parent| !parent.is_empty()) {
            if seen.contains(&parent) {
                break;
            }
            if quoted(&parent).is_none() {
                partial = true;
                break;
            }
            seen.insert(parent.clone());
            root = parent;
        }
        // Down: the replies to each, branch by branch.
        let mut ids = vec![root.clone()];
        let mut taken: HashSet<String> = HashSet::from([root.clone()]);
        let mut frontier = vec![root];
        let mut children = self.db.prepare(
            // Not the whole chat, for each of them (see album_photo).
            "SELECT id FROM messages INDEXED BY messages_replies
             WHERE chat = ?1 AND quote_id = ?2 AND quote_id <> ''
             ORDER BY ts, rowid",
        )?;
        while !frontier.is_empty() && ids.len() < limit {
            let mut next = Vec::new();
            for parent in &frontier {
                let found = children
                    .query_map(params![chat, parent], |row| row.get::<_, String>(0))?
                    .collect::<rusqlite::Result<Vec<_>>>()?;
                for child in found {
                    if ids.len() >= limit {
                        break;
                    }
                    if taken.insert(child.clone()) {
                        ids.push(child.clone());
                        next.push(child);
                    }
                }
            }
            frontier = next;
        }
        let mut one = self.db.prepare(&format!(
            "SELECT {SHOWN_COLUMNS}
             FROM (SELECT {SHOWN_INNER} FROM messages WHERE chat = ?1 AND id = ?2) m
             {SHOWN_JOINS}"
        ))?;
        let mut messages = Vec::with_capacity(ids.len());
        for id in &ids {
            if let Some(message) = one.query_row(params![chat, id], shown_message).optional()? {
                messages.push(message);
            }
        }
        messages.sort_by_key(|message| message.ts);
        Ok((messages, partial))
    }

    /// Whether the archive has this message.
    pub fn has_message(&self, chat: &str, id: &str) -> bool {
        self.db
            .query_row(
                "SELECT 1 FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |_| Ok(()),
            )
            .optional()
            .ok()
            .flatten()
            .is_some()
    }

    /// The replies under a message, and replies to those (at most `limit`):
    /// how many, and who sent them.
    pub fn thread_summary(&self, chat: &str, id: &str, limit: usize) -> Result<ThreadSummary> {
        let mut children = self.db.prepare_cached(
            "SELECT id, ts, sender, from_me FROM messages
             WHERE chat = ?1 AND quote_id = ?2 AND quote_id <> ''",
        )?;
        let mut taken: HashSet<String> = HashSet::from([id.to_owned()]);
        let mut frontier = vec![id.to_owned()];
        let mut count = 0u32;
        let mut wrote: Vec<(i64, String, bool)> = Vec::new();
        while !frontier.is_empty() && (count as usize) < limit {
            let mut next = Vec::new();
            for parent in &frontier {
                let found = children
                    .query_map(params![chat, parent], |row| {
                        Ok((
                            row.get::<_, String>(0)?,
                            row.get::<_, i64>(1)?,
                            row.get::<_, String>(2)?,
                            row.get::<_, bool>(3)?,
                        ))
                    })?
                    .collect::<rusqlite::Result<Vec<_>>>()?;
                for (child, ts, sender, from_me) in found {
                    if taken.insert(child.clone()) {
                        count += 1;
                        wrote.push((ts, sender, from_me));
                        next.push(child);
                    }
                }
            }
            frontier = next;
        }
        // Of the same second, the one found last is the newest.
        wrote.reverse();
        wrote.sort_by_key(|(ts, ..)| std::cmp::Reverse(*ts));
        let mut people: Vec<(String, bool)> = Vec::new();
        for (_, sender, ours) in wrote {
            // Ours are filed with no sender or with our own id.
            let known = people
                .iter()
                .any(|(id, mine)| *mine == ours && (ours || *id == sender));
            if !known {
                people.push((sender, ours));
            }
        }
        Ok(ThreadSummary { count, people })
    }

    /// A group member's tag in that group ("captain"); empty removes it.
    /// A sticker made a favourite (or not), by its file's SHA-256 in base64,
    /// as WhatsApp names them.
    pub fn set_favorite_sticker(&self, hash: &str, favorite: bool) -> Result<()> {
        if favorite {
            self.db.execute(
                "INSERT OR IGNORE INTO favorite_stickers (hash) VALUES (?1)",
                [hash],
            )?;
        } else {
            self.db
                .execute("DELETE FROM favorite_stickers WHERE hash = ?1", [hash])?;
        }
        Ok(())
    }

    /// Keeps a change of the favourites until the phone was told of it; of
    /// one sticker's, the last.
    pub fn queue_favorite(&self, change: &FavoriteChange) -> Result<()> {
        self.db.execute(
            "INSERT OR REPLACE INTO favorite_changes (hash, favorite, at) VALUES (?1, ?2, ?3)",
            params![change.hash, change.on, change.at],
        )?;
        Ok(())
    }

    /// The oldest change the phone is still to be told of.
    pub fn next_favorite(&self) -> Option<FavoriteChange> {
        self.favorite_change("ORDER BY at LIMIT 1", [])
    }

    /// The change of this sticker that the phone is still to be told of.
    pub fn waiting_favorite(&self, hash: &str) -> Option<FavoriteChange> {
        self.favorite_change("WHERE hash = ?1", [hash])
    }

    fn favorite_change(&self, which: &str, of: impl rusqlite::Params) -> Option<FavoriteChange> {
        self.db
            .query_row(
                &format!("SELECT hash, favorite, at FROM favorite_changes {which}"),
                of,
                |row| {
                    Ok(FavoriteChange {
                        hash: row.get(0)?,
                        on: row.get(1)?,
                        at: row.get(2)?,
                    })
                },
            )
            .optional()
            .ok()
            .flatten()
    }

    /// The phone was told of this change: not of one made since.
    pub fn favorite_told(&self, change: &FavoriteChange) -> Result<()> {
        self.db.execute(
            "DELETE FROM favorite_changes WHERE hash = ?1 AND at = ?2",
            params![change.hash, change.at],
        )?;
        Ok(())
    }

    /// A sticker known by its file: from the phone's recent ones (`recent`,
    /// when it last sent it) or a favourite (`recent` 0). What downloads it
    /// is replaced by the newest; the newest use is kept.
    pub fn set_sticker_file(&self, hash: &str, media: &[u8], recent: i64) -> Result<()> {
        self.db.execute(
            "INSERT INTO sticker_files (hash, media, recent) VALUES (?1, ?2, ?3)
             ON CONFLICT(hash) DO UPDATE SET
                 media = excluded.media,
                 recent = MAX(sticker_files.recent, excluded.recent)",
            params![hash, media, recent],
        )?;
        Ok(())
    }

    /// Abouts as fetched, by the number (or LID) part of each id; an empty
    /// one is kept too (they have none).
    pub fn set_abouts(&self, abouts: &std::collections::HashMap<String, String>) -> Result<()> {
        let mut statement = self.db.prepare(
            "INSERT INTO abouts (person, about) VALUES (?1, ?2)
             ON CONFLICT(person) DO UPDATE SET about = excluded.about",
        )?;
        for (person, about) in abouts {
            statement.execute(params![person, about])?;
        }
        Ok(())
    }

    /// The kept abouts of these people (number or LID parts).
    pub fn abouts(&self, people: &[String]) -> std::collections::HashMap<String, String> {
        let mut found = std::collections::HashMap::new();
        let Ok(mut statement) = self
            .db
            .prepare("SELECT about FROM abouts WHERE person = ?1")
        else {
            return found;
        };
        for person in people {
            if let Ok(about) = statement.query_row([person], |row| row.get::<_, String>(0)) {
                found.insert(person.clone(), about);
            }
        }
        found
    }

    /// The stickers known by their file, the phone's latest used first.
    pub fn sticker_files(&self) -> Vec<StickerFile> {
        self.db
            .prepare("SELECT hash, media, path, recent FROM sticker_files ORDER BY recent DESC")
            .and_then(|mut statement| {
                statement
                    .query_map([], |row| {
                        Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?))
                    })?
                    .collect::<rusqlite::Result<Vec<_>>>()
            })
            .unwrap_or_default()
    }

    pub fn favorite_stickers(&self) -> HashSet<String> {
        self.db
            .prepare("SELECT hash FROM favorite_stickers")
            .and_then(|mut statement| {
                statement
                    .query_map([], |row| row.get::<_, String>(0))?
                    .collect::<rusqlite::Result<HashSet<_>>>()
            })
            .unwrap_or_default()
    }

    /// Sticker hashes that failed permanently since `since` (seconds since 1970).
    pub fn dead_stickers(&self, since: i64) -> HashSet<String> {
        self.db
            .prepare("SELECT hash FROM dead_stickers WHERE failed_at >= ?1")
            .and_then(|mut statement| {
                statement
                    .query_map([since], |row| row.get::<_, String>(0))?
                    .collect::<rusqlite::Result<HashSet<_>>>()
            })
            .unwrap_or_default()
    }

    pub fn mark_sticker_dead(&self, hash: &str, failed_at: i64) -> Result<()> {
        if hash.is_empty() {
            return Ok(());
        }
        self.db.execute(
            "INSERT INTO dead_stickers (hash, failed_at) VALUES (?1, ?2)
             ON CONFLICT(hash) DO UPDATE SET failed_at = excluded.failed_at",
            params![hash, failed_at],
        )?;
        Ok(())
    }

    pub fn clear_sticker_dead(&self, hash: &str) -> Result<()> {
        if hash.is_empty() {
            return Ok(());
        }
        self.db
            .execute("DELETE FROM dead_stickers WHERE hash = ?1", [hash])?;
        Ok(())
    }

    /// Updates a `sticker_files` entry's local file path once downloaded by hash.
    pub fn set_sticker_path_by_hash(&self, hash: &str, path: &str) -> Result<()> {
        if hash.is_empty() || path.is_empty() {
            return Ok(());
        }
        self.db.execute(
            "UPDATE sticker_files SET path = ?2 WHERE hash = ?1",
            params![hash, path],
        )?;
        Ok(())
    }

    pub fn set_member_label(&self, chat: &str, member: &str, label: &str) -> Result<()> {
        if label.is_empty() {
            self.db.execute(
                "DELETE FROM member_labels WHERE chat = ?1 AND member = ?2",
                [chat, member],
            )?;
        } else {
            self.db.execute(
                "INSERT INTO member_labels (chat, member, label) VALUES (?1, ?2, ?3)
                 ON CONFLICT (chat, member) DO UPDATE SET label = excluded.label",
                [chat, member, label],
            )?;
        }
        Ok(())
    }

    /// A member's tag: as last learned, else the one on their newest
    /// message that carried one (each message brings its sender's tag).
    /// Both through an index; for many members at once, `member_labels`.
    pub fn member_label(&self, chat: &str, member: &str) -> Option<String> {
        let learned = self
            .db
            .query_row(
                "SELECT label FROM member_labels WHERE chat = ?1 AND member = ?2",
                [chat, member],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten();
        learned.or_else(|| {
            self.db
                .query_row(
                    "SELECT sender_label FROM messages INDEXED BY messages_tagged
                     WHERE chat = ?1 AND sender = ?2 AND sender_label <> ''
                     ORDER BY ts DESC LIMIT 1",
                    [chat, member],
                    |row| row.get(0),
                )
                .optional()
                .ok()
                .flatten()
        })
    }

    /// Every member's tag in a group, by member.
    pub fn member_labels(&self, chat: &str) -> std::collections::HashMap<String, String> {
        // Each sender's newest tag from their messages (through the index of
        // tagged ones, oldest first so the newest stays), then the learned
        // ones over them.
        let mut labels = std::collections::HashMap::new();
        for sql in [
            "SELECT sender, sender_label FROM messages INDEXED BY messages_tagged
             WHERE chat = ?1 AND sender_label <> '' AND sender <> '' ORDER BY sender, ts",
            "SELECT member, label FROM member_labels WHERE chat = ?1",
        ] {
            let Ok(mut statement) = self.db.prepare(sql) else {
                continue;
            };
            if let Ok(rows) = statement.query_map([chat], |row| {
                Ok((row.get::<_, String>(0)?, row.get::<_, String>(1)?))
            }) {
                labels.extend(rows.filter_map(|row| row.ok()));
            }
        }
        labels
    }

    /// The first message of a chat at or after a time, else the last one
    /// before it: where the calendar in a chat's search goes.
    pub fn message_at(&self, chat: &str, ts: i64) -> Option<String> {
        let first = |sql: &str| {
            self.db
                .query_row(sql, rusqlite::params![chat, ts], |row| {
                    row.get::<_, String>(0)
                })
                .optional()
                .ok()
                .flatten()
        };
        first(
            "SELECT id FROM messages WHERE chat = ?1 AND ts >= ?2 AND kind <> 'system'
             ORDER BY ts ASC, rowid ASC LIMIT 1",
        )
        .or_else(|| {
            first(
                "SELECT id FROM messages WHERE chat = ?1 AND ts < ?2 AND kind <> 'system'
                 ORDER BY ts DESC, rowid DESC LIMIT 1",
            )
        })
    }

    /// How many messages a chat has between each two of these times (in
    /// order): a month's days, for the calendar in its search.
    pub fn counts_between(&self, chat: &str, times: &[i64]) -> Result<Vec<u32>> {
        let mut counts = vec![0; times.len().saturating_sub(1)];
        let (Some(first), Some(last)) = (times.first(), times.last()) else {
            return Ok(counts);
        };
        let mut statement = self.db.prepare(
            "SELECT ts FROM messages
             WHERE chat = ?1 AND ts >= ?2 AND ts < ?3 AND kind <> 'system'",
        )?;
        let mut rows = statement.query(params![chat, first, last])?;
        while let Some(row) = rows.next()? {
            let ts: i64 = row.get(0)?;
            // The last of them not after it: where it is in.
            let after = times.partition_point(|time| *time <= ts);
            if let Some(count) = after.checked_sub(1).and_then(|at| counts.get_mut(at)) {
                *count += 1;
            }
        }
        Ok(counts)
    }

    /// When the first message of a chat that is here was sent.
    pub fn first_message_at(&self, chat: &str) -> Option<i64> {
        self.db
            .query_row(
                "SELECT ts FROM messages WHERE chat = ?1 AND kind <> 'system'
                 ORDER BY ts ASC, rowid ASC LIMIT 1",
                [chat],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten()
    }

    pub fn contact(&self, id: &str) -> Option<String> {
        self.db
            .prepare_cached("SELECT name FROM contacts WHERE id = ?1")
            .and_then(|mut stmt| stmt.query_row([id], |row| row.get(0)).optional())
            .ok()
            .flatten()
    }

    /// What a person is called here: the address-book name, else the name
    /// they chose, else their number.
    pub fn person_name(&self, id: &str) -> String {
        match self.contact(id) {
            Some(name) => name,
            None => display_name(id, "", &self.name(id).unwrap_or_default()),
        }
    }

    pub fn name(&self, id: &str) -> Option<String> {
        self.db
            .prepare_cached("SELECT name FROM names WHERE id = ?1")
            .and_then(|mut stmt| stmt.query_row([id], |row| row.get(0)).optional())
            .ok()
            .flatten()
    }

    /// Creates the chat or moves it forward: a newer time wins, a name is kept
    /// unless a new one comes, and `unread` is added.
    pub fn touch_chat(&self, id: &str, name: Option<&str>, ts: i64, unread: u32) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, name, last_ts, unread) VALUES (?1, ?2, ?3, ?4)
                 ON CONFLICT (id) DO UPDATE SET
                     name    = CASE WHEN excluded.name <> '' THEN excluded.name ELSE name END,
                     last_ts = MAX(last_ts, excluded.last_ts),
                     unread  = unread + excluded.unread",
            )?
            .execute(params![id, name.unwrap_or(""), ts, unread])?;
        Ok(())
    }

    pub fn set_unread(&self, id: &str, unread: u32) -> Result<()> {
        self.db
            .prepare_cached("UPDATE chats SET unread = ?2 WHERE id = ?1 AND unread <> ?2")?
            .execute(params![id, unread])?;
        Ok(())
    }

    /// How many unread messages the chat has, and whether it was marked
    /// unread by hand. `None` for a chat that is not in the archive.
    pub fn unread_state(&self, id: &str) -> Result<Option<(u32, bool)>> {
        Ok(self
            .db
            .query_row(
                "SELECT unread, marked_unread FROM chats WHERE id = ?1",
                [id],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .optional()?)
    }

    /// The newest `limit` messages others wrote in the chat, as (id, wire_sender):
    /// the ones a read receipt names.
    pub fn unread_incoming(&self, id: &str, limit: u32) -> Result<Vec<(String, String)>> {
        if limit == 0 {
            return Ok(Vec::new());
        }
        let mut statement = self.db.prepare(
            "SELECT id, COALESCE(NULLIF(receipt_sender, ''), sender) FROM messages
             WHERE chat = ?1 AND from_me = 0
               AND kind NOT IN ('system', 'waiting', 'missing')
             ORDER BY ts DESC, rowid DESC LIMIT ?2",
        )?;
        let rows = statement.query_map(params![id, limit], |row| Ok((row.get(0)?, row.get(1)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// Original wire author JID for a stored message (falling back to canonical sender).
    pub fn receipt_sender(&self, chat: &str, id: &str) -> Option<String> {
        self.db
            .query_row(
                "SELECT COALESCE(NULLIF(receipt_sender, ''), sender) FROM messages
                 WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| row.get::<_, String>(0),
            )
            .optional()
            .ok()
            .flatten()
            .filter(|s| !s.is_empty())
    }

    /// The time of the chat's newest message, 0 without one.
    pub fn newest(&self, id: &str) -> Result<i64> {
        Ok(self.db.query_row(
            "SELECT COALESCE(MAX(ts), 0) FROM messages WHERE chat = ?1",
            [id],
            |row| row.get(0),
        )?)
    }

    pub fn mark_read(&self, id: &str) -> Result<()> {
        self.db.execute(
            "UPDATE chats SET unread = 0, marked_unread = 0 WHERE id = ?1",
            [id],
        )?;
        Ok(())
    }

    /// Read elsewhere up to a time: only messages others wrote after it stay
    /// unread.
    pub fn mark_read_through(&self, id: &str, through: i64) -> Result<()> {
        self.db.execute(
            "UPDATE chats SET marked_unread = 0,
                 unread = MIN(unread, (SELECT COUNT(*) FROM messages
                     WHERE chat = ?1 AND from_me = 0 AND ts > ?2))
             WHERE id = ?1",
            params![id, through],
        )?;
        Ok(())
    }

    /// Read elsewhere up to a message: the message's time, or None (and
    /// nothing changed) for a message this archive does not have yet.
    pub fn mark_read_to(&self, id: &str, message: &str) -> Result<Option<i64>> {
        let ts: Option<i64> = self
            .db
            .query_row(
                "SELECT ts FROM messages WHERE chat = ?1 AND id = ?2",
                params![id, message],
                |row| row.get(0),
            )
            .optional()?;
        if let Some(ts) = ts {
            self.mark_read_through(id, ts)?;
        }
        Ok(ts)
    }

    pub fn set_marked_unread(&self, id: &str, marked: bool) -> Result<()> {
        self.db.execute(
            "UPDATE chats SET marked_unread = ?2 WHERE id = ?1",
            params![id, marked],
        )?;
        Ok(())
    }

    /// Remembers that the phone should hear the chat was read through `through`.
    pub fn queue_read_sync(&self, id: &str, through: i64) -> Result<()> {
        self.db.execute(
            "UPDATE chats SET read_sync = MAX(read_sync, ?2) WHERE id = ?1",
            params![id, through.max(1)],
        )?;
        Ok(())
    }

    /// Reads the phone has not heard about yet, as (chat, read through).
    pub fn pending_read_syncs(&self) -> Result<Vec<(String, i64)>> {
        let mut statement = self
            .db
            .prepare("SELECT id, read_sync FROM chats WHERE read_sync > 0 ORDER BY read_sync")?;
        let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// The phone heard about the read through `through`. A newer read made
    /// meanwhile stays queued.
    pub fn finish_read_sync(&self, id: &str, through: i64) -> Result<()> {
        self.db.execute(
            "UPDATE chats SET read_sync = 0 WHERE id = ?1 AND read_sync <= ?2",
            params![id, through],
        )?;
        Ok(())
    }

    /// Persists incoming message ids whose live `<receipt type="read"|"read-self">`
    /// still needs to go out so reconnects or transient errors never drop it.
    pub fn queue_read_receipts(&self, chat: &str, ids: &[(String, String)]) -> Result<()> {
        if ids.is_empty() {
            return Ok(());
        }
        let mut stmt = self.db.prepare_cached(
            "INSERT OR REPLACE INTO pending_read_receipts (chat, id, sender) VALUES (?1, ?2, ?3)",
        )?;
        for (id, sender) in ids {
            stmt.execute(params![chat, id, sender])?;
        }
        Ok(())
    }

    /// The oldest chat with queued read receipts and all of its pending `(id, sender)` pairs.
    pub fn next_pending_read_receipts(&self) -> Result<Option<PendingReadReceipts>> {
        let Some(chat): Option<String> = self
            .db
            .query_row(
                "SELECT chat FROM pending_read_receipts ORDER BY rowid ASC LIMIT 1",
                [],
                |row| row.get(0),
            )
            .optional()?
        else {
            return Ok(None);
        };
        let mut stmt = self.db.prepare_cached(
            "SELECT id, sender FROM pending_read_receipts WHERE chat = ?1 ORDER BY rowid ASC",
        )?;
        let rows = stmt.query_map([&chat], |row| Ok((row.get(0)?, row.get(1)?)))?;
        let items = rows.collect::<rusqlite::Result<Vec<_>>>()?;
        Ok(Some((chat, items)))
    }

    /// Marks specific queued read receipts as sent.
    pub fn finish_read_receipts(&self, chat: &str, ids: &[String]) -> Result<()> {
        if ids.is_empty() {
            return Ok(());
        }
        let mut stmt = self
            .db
            .prepare_cached("DELETE FROM pending_read_receipts WHERE chat = ?1 AND id = ?2")?;
        for id in ids {
            stmt.execute(params![chat, id])?;
        }
        Ok(())
    }

    /// Drops queued read receipts for a chat (e.g. when already read on the phone).
    pub fn clear_read_receipts(&self, chat: &str) -> Result<()> {
        self.db
            .execute("DELETE FROM pending_read_receipts WHERE chat = ?1", [chat])?;
        Ok(())
    }

    /// Snapshot of whether auxiliary tables hold rows that `add_message` must
    /// reconcile per message. Checking once per history slice skips hundreds
    /// of thousands of redundant probes on empty tables during initial sync.
    pub fn add_message_hints(&self) -> AddMessageHints {
        let has = |sql: &str| -> bool {
            self.db
                .prepare_cached(sql)
                .and_then(|mut stmt| stmt.query_row([], |row| row.get::<_, i64>(0)))
                .unwrap_or(1)
                != 0
        };
        AddMessageHints {
            has_gone: has("SELECT EXISTS(SELECT 1 FROM gone_messages)"),
            has_waiting: has("SELECT EXISTS(SELECT 1 FROM messages WHERE kind = 'waiting')"),
            has_stars: has("SELECT EXISTS(SELECT 1 FROM star_marks)"),
        }
    }

    /// Returns whether the message was new.
    pub fn add_message(&self, message: &Message) -> Result<bool> {
        self.add_message_with_hints(
            message,
            AddMessageHints {
                has_gone: true,
                has_waiting: true,
                has_stars: true,
            },
        )
    }

    /// Inserts a message while skipping empty-table lookups known from `hints`.
    pub fn add_message_with_hints(
        &self,
        message: &Message,
        hints: AddMessageHints,
    ) -> Result<bool> {
        // Deleted before it came: for us, not kept; for everyone, kept as
        // the line in its place.
        if hints.has_gone {
            // Not when somebody else than its sender said so.
            let gone: Option<Option<String>> = self
                .db
                .prepare_cached(
                    "SELECT text FROM gone_messages WHERE chat = ?1 AND id = ?2
                     AND (sender = '' OR (sender = ?3 AND NOT ?4))",
                )?
                .query_row(
                    params![message.chat, message.id, message.sender, message.from_me],
                    |row| row.get(0),
                )
                .optional()?;
            if let Some(None) = gone {
                return Ok(false);
            }
            if let Some(Some(text)) = gone
                && message.kind != "revoked"
            {
                return self.add_message_with_hints(
                    &Message {
                        id: message.id.clone(),
                        chat: message.chat.clone(),
                        sender: message.sender.clone(),
                        sender_name: message.sender_name.clone(),
                        from_me: message.from_me,
                        ts: message.ts,
                        kind: "revoked".to_owned(),
                        text,
                        ..Message::default()
                    },
                    hints,
                );
            }
        }
        // The message itself, after a "waiting for this message" placeholder:
        // it takes the placeholder's place.
        if hints.has_waiting && message.kind != "waiting" {
            self.db
                .prepare_cached(
                    "DELETE FROM messages WHERE chat = ?1 AND id = ?2 AND kind = 'waiting'",
                )?
                .execute(params![message.chat, message.id])?;
        }
        let expires_at = expiry(message);
        // Gone already (it disappeared while we weren't here), as WhatsApp
        // would have it: not kept.
        if expires_at > 0 && expires_at <= now() && !message.kept {
            return Ok(false);
        }
        let insert_sql = if hints.has_stars {
            "INSERT OR IGNORE INTO messages
                 (chat, id, sender, receipt_sender, sender_name, from_me, ts, text,
                  kind, caption, width, height, thumb, media_path, media, status, mentions,
                  quote_id, quote_sender, quote_text, quote_kind, quote_thumb, proto, duration,
                  file_name, file_size, sender_label, forwarded, kept, expires_at, gif, buttons,
                  edited, heard, starred, album, quote_album)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16,
                     ?17, ?18, ?19, ?20, ?21, ?22, ?23, ?24, ?25, ?26, ?27, ?28, ?29, ?30, ?31,
                     ?32, ?33, ?34,
                     -- A star the phone synced before the message came wins
                     -- over the one the message came with.
                     COALESCE((SELECT starred FROM star_marks WHERE chat = ?1 AND id = ?2), ?35),
                     ?36, ?37)"
        } else {
            "INSERT OR IGNORE INTO messages
                 (chat, id, sender, receipt_sender, sender_name, from_me, ts, text,
                  kind, caption, width, height, thumb, media_path, media, status, mentions,
                  quote_id, quote_sender, quote_text, quote_kind, quote_thumb, proto, duration,
                  file_name, file_size, sender_label, forwarded, kept, expires_at, gif, buttons,
                  edited, heard, starred, album, quote_album)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16,
                     ?17, ?18, ?19, ?20, ?21, ?22, ?23, ?24, ?25, ?26, ?27, ?28, ?29, ?30, ?31,
                     ?32, ?33, ?34, ?35, ?36, ?37)"
        };
        let added = self.db.prepare_cached(insert_sql)?.execute(params![
            message.chat,
            message.id,
            message.sender,
            message.receipt_sender,
            message.sender_name,
            message.from_me,
            message.ts,
            message.text,
            if message.kind.is_empty() {
                "text"
            } else {
                &message.kind
            },
            message.caption,
            message.width,
            message.height,
            message.thumb,
            message.media_path,
            // Only a picture has one.
            (!message.media.is_empty()).then_some(&message.media),
            message.status,
            message.mentions.join(" "),
            message.quote_id,
            message.quote_sender,
            message.quote_text,
            message.quote_kind,
            (!message.quote_thumb.is_empty()).then_some(&message.quote_thumb),
            (!message.proto.is_empty()).then_some(&message.proto),
            message.duration,
            message.file_name,
            message.file_size as i64,
            message.sender_label,
            message.forwarded,
            message.kept,
            expires_at,
            message.gif,
            message.buttons,
            message.edited,
            message.heard,
            message.starred,
            message.album,
            message.quote_album
        ])?;
        // What answers its album came first, as in a history, newest first:
        // it answers the first photo here now, which may be this one.
        if added > 0
            && !message.album.is_empty()
            && let Some(first) = self.album_photo(&message.chat, &message.album)
        {
            self.db
                .prepare_cached(
                    "UPDATE messages SET quote_id = ?3, quote_album = ?2
                     WHERE chat = ?1 AND quote_id = ?2 AND quote_id <> ''",
                )?
                .execute(params![message.chat, message.album, first])?;
            self.db
                .prepare_cached(
                    "UPDATE messages SET quote_id = ?3
                     WHERE chat = ?1 AND quote_album = ?2 AND quote_album <> ''
                       AND quote_id <> ?3",
                )?
                .execute(params![message.chat, message.album, first])?;
        }
        Ok(added > 0)
    }

    /// The first photo or video of an album, by WhatsApp's id for the album.
    pub fn album_photo(&self, chat: &str, album: &str) -> Option<String> {
        self.db
            .prepare_cached(
                // By its own index, said out loud: asked for in order of time,
                // SQLite would rather go through the whole chat, and this is
                // asked for each answer of a history.
                "SELECT id FROM messages INDEXED BY messages_albums
                 WHERE chat = ?1 AND album = ?2 AND album <> ''
                 ORDER BY ts, rowid LIMIT 1",
            )
            .and_then(|mut statement| {
                statement
                    .query_row(params![chat, album], |row| row.get(0))
                    .optional()
            })
            .ok()
            .flatten()
    }

    /// An album's first `limit` photos (and videos), and how many are here.
    pub fn album_photos(&self, chat: &str, album: &str, limit: u32) -> (Vec<QuotePhoto>, u32) {
        let photos = || -> Result<(Vec<QuotePhoto>, u32)> {
            let mut statement = self.db.prepare_cached(
                "SELECT id, COALESCE(thumb, x''),
                        CASE WHEN kind = 'image' THEN COALESCE(media_path, '') ELSE '' END,
                        kind = 'video', COUNT(*) OVER ()
                 FROM messages INDEXED BY messages_albums
                 WHERE chat = ?1 AND album = ?2 AND album <> '' AND kind IN ('image', 'video')
                 ORDER BY ts, rowid LIMIT ?3",
            )?;
            let mut count = 0;
            let photos = statement
                .query_map(params![chat, album, limit], |row| {
                    count = row.get(4)?;
                    Ok(QuotePhoto {
                        id: row.get(0)?,
                        thumb: row.get(1)?,
                        media_path: row.get(2)?,
                        video: row.get(3)?,
                    })
                })?
                .collect::<rusqlite::Result<_>>()?;
            Ok((photos, count))
        };
        photos().unwrap_or_default()
    }

    /// Chats with at least one message, newest first.
    /// Whether one of a chat's `unread` newest messages from others mentions
    /// someone `is_us` says is us (by number or by private id).
    pub fn unread_mentions(&self, chat: &str, unread: u32, is_us: impl Fn(&str) -> bool) -> bool {
        // The newest few hundred at most: an old mention far down a long
        // unread stretch isn't worth reading the chat for.
        let unread = unread.min(500);
        let Ok(mut statement) = self.db.prepare_cached(
            "SELECT mentions FROM messages WHERE chat = ?1 AND from_me = 0
             ORDER BY ts DESC, rowid DESC LIMIT ?2",
        ) else {
            return false;
        };
        let Ok(rows) = statement.query_map(params![chat, unread], |row| row.get::<_, String>(0))
        else {
            return false;
        };
        rows.flatten()
            .any(|mentions| mentions.split_whitespace().any(&is_us))
    }

    pub fn chats(&self) -> Result<Vec<Chat>> {
        let mut statement = self.db.prepare(
            "SELECT c.id, c.name, c.last_ts, c.unread, c.marked_unread,
                    c.kind, c.archived, c.muted_until,
                    COALESCE((SELECT path FROM avatars a WHERE a.id = c.id), ''),
                    COALESCE(m.text, ''),
                    COALESCE((SELECT name FROM names n WHERE n.id = c.id), ''),
                    COALESCE((SELECT name FROM contacts k WHERE k.id = c.id), ''),
                    COALESCE(m.mentions, ''),
                    COALESCE(m.sender, ''),
                    COALESCE(m.from_me, 0),
                    c.pinned, c.favorite,
                    COALESCE((SELECT group_concat(label, ' ') FROM label_chats l WHERE l.chat = c.id), ''),
                    -- A GIF (a video played as one) as itself, not as a video.
                    COALESCE(CASE WHEN m.kind = 'video' AND m.gif = 1 THEN 'gif' ELSE m.kind END
                             || char(31) || m.status || char(31) || m.duration || char(31) || m.caption, ''),
                    c.locked, c.ephemeral, c.verified,
                    COALESCE(u.community, ''), COALESCE(u.announcement, 0),
                    COALESCE((SELECT path FROM avatars a WHERE a.id = u.community), ''),
                    COALESCE(NULLIF((SELECT name FROM chats k WHERE k.id = u.community), ''),
                             (SELECT name FROM groups g WHERE g.id = u.community), '')
             FROM chats c
             -- The community a group is in: as its info said, else as the
             -- phone's history did.
             LEFT JOIN (SELECT k.id AS chat,
                               COALESCE(NULLIF(g.community, ''), p.parent) AS community,
                               COALESCE(g.announcement, 0) AS announcement
                        FROM chats k
                        LEFT JOIN groups g ON g.id = k.id
                        LEFT JOIN chat_parents p ON p.chat = k.id) u ON u.chat = c.id
             -- The chat's newest message, found once (not once per column).
             LEFT JOIN messages m ON m.rowid = (
                 SELECT rowid FROM messages WHERE chat = c.id ORDER BY ts DESC, rowid DESC LIMIT 1)
             WHERE (m.rowid IS NOT NULL
                -- A group, or a chat archived or pinned on the phone, even
                -- when nothing in it could be shown.
                OR (c.last_ts > 0 AND (c.id LIKE '%@g.us' OR c.archived = 1 OR c.pinned > 0)))
               -- A community itself isn't a chat: its announcements and
               -- groups are (WhatsApp lists it under Communities only).
               AND c.id NOT IN (SELECT id FROM groups WHERE is_community = 1)
               AND c.id NOT IN (SELECT parent FROM chat_parents)
             -- Pinned first, the most recently pinned on top, as on the phone.
             ORDER BY c.pinned > 0 DESC, c.pinned DESC, c.last_ts DESC",
        )?;
        let now = now();
        let rows = statement.query_map([], |row| {
            let id: String = row.get(0)?;
            let name: String = row.get(1)?;
            let kind: String = row.get(5)?;
            let muted_until: i64 = row.get(7)?;
            let push_name: String = row.get(10)?;
            let contact: String = row.get(11)?;
            let mentions: String = row.get(12)?;
            let is_group = id.ends_with("@g.us");
            // The newest message's kind, status, duration and caption, in one column.
            let last: String = row.get(18)?;
            let mut parts = last.splitn(4, '\u{1f}');
            let last_kind = parts.next().unwrap_or("").to_owned();
            let last_status: u8 = parts.next().and_then(|s| s.parse().ok()).unwrap_or(0);
            let last_duration: u32 = parts.next().and_then(|s| s.parse().ok()).unwrap_or(0);
            let last_caption = parts.next().unwrap_or("").to_owned();
            // A person's chat goes by the address book first; a group by its
            // subject; a community's announcements by the community's.
            let announcement = row.get::<_, i64>(23)? != 0;
            let community_name: String = row.get(25)?;
            let name = if announcement && !community_name.is_empty() {
                community_name.clone()
            } else if contact.is_empty() {
                name
            } else {
                contact
            };
            Ok(Chat {
                name: display_name(&id, &name, &push_name),
                is_group,
                last_ts: row.get(2)?,
                unread: row.get(3)?,
                marked_unread: row.get(4)?,
                last_text: row.get(9)?,
                last_mentions: split_ids(&mentions),
                last_sender: row.get(13)?,
                last_from_me: row.get(14)?,
                pinned: row.get::<_, i64>(15)? > 0,
                favorite: row.get(16)?,
                lists: split_ids(&row.get::<_, String>(17)?),
                last_kind,
                last_writer: String::new(),
                blocked: false,
                last_status,
                last_duration,
                last_caption,
                kind: if !kind.is_empty() {
                    kind
                } else if is_group {
                    "group".to_owned()
                } else {
                    "person".to_owned()
                },
                archived: row.get(6)?,
                locked: row.get(19)?,
                ephemeral: row.get(20)?,
                verified: row.get::<_, i64>(21)? != 0,
                mentioned: false,
                community: row.get(22)?,
                community_avatar: row.get(24)?,
                announcement,
                community_name,
                muted: muted_until == -1 || muted_until > now,
                avatar: row.get(8)?,
                id,
            })
        })?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// The newest `limit` messages of a chat, oldest first.
    pub fn messages(&self, chat: &str, limit: u32) -> Result<Vec<Message>> {
        self.messages_before(chat, None, limit)
    }

    /// The `limit` messages just before message `before` (the newest when
    /// `None`), oldest first.
    pub fn messages_before(
        &self,
        chat: &str,
        before: Option<&str>,
        limit: u32,
    ) -> Result<Vec<Message>> {
        let anchor = match before {
            Some(id) => self.position(chat, id)?.unwrap_or((i64::MIN, i64::MIN)),
            None => (i64::MAX, i64::MAX),
        };
        self.message_page(chat, anchor, Page::Before, limit)
    }

    /// The `limit` messages just after message `after`, oldest first; with
    /// `inclusive`, starting with that message itself.
    pub fn messages_after(
        &self,
        chat: &str,
        after: &str,
        limit: u32,
        inclusive: bool,
    ) -> Result<Vec<Message>> {
        let Some(anchor) = self.position(chat, after)? else {
            return Ok(Vec::new());
        };
        let page = if inclusive { Page::From } else { Page::After };
        self.message_page(chat, anchor, page, limit)
    }

    /// The messages around one, oldest first: up to `before` older ones, the
    /// message, and up to `after` newer ones, with whether there are more on
    /// each side. Empty when the message is not here.
    pub fn messages_around(
        &self,
        chat: &str,
        id: &str,
        before: u32,
        after: u32,
    ) -> Result<(Vec<Message>, bool, bool)> {
        if self.position(chat, id)?.is_none() {
            return Ok((Vec::new(), false, false));
        }
        let mut messages = self.messages_before(chat, Some(id), before)?;
        let older = messages.len() as u32 == before;
        let rest = self.messages_after(chat, id, after + 1, true)?;
        let newer = rest.len() as u32 == after + 1;
        messages.extend(rest);
        Ok((messages, older, newer))
    }

    /// Where a message is in its chat's order: its time and row.
    fn position(&self, chat: &str, id: &str) -> Result<Option<(i64, i64)>> {
        Ok(self
            .db
            .query_row(
                "SELECT ts, rowid FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| Ok((row.get::<_, i64>(0)?, row.get::<_, i64>(1)?)),
            )
            .optional()?)
    }

    /// A page of a chat's messages next to `anchor` (a time and row), oldest
    /// first.
    fn message_page(
        &self,
        chat: &str,
        anchor: (i64, i64),
        page: Page,
        limit: u32,
    ) -> Result<Vec<Message>> {
        let (condition, order) = match page {
            Page::Before => ("ts < ?3 OR (ts = ?3 AND rowid < ?4)", "DESC"),
            Page::After => ("ts > ?3 OR (ts = ?3 AND rowid > ?4)", "ASC"),
            Page::From => ("ts > ?3 OR (ts = ?3 AND rowid >= ?4)", "ASC"),
        };
        let mut statement = self.db.prepare(&format!(
            "SELECT {SHOWN_COLUMNS}
             FROM (
                 SELECT {SHOWN_INNER} FROM messages
                 WHERE chat = ?1 AND ({condition})
                 ORDER BY ts {order}, rowid {order} LIMIT ?2
             ) m
             {SHOWN_JOINS}
             ORDER BY m.ts ASC, m.r ASC"
        ))?;
        let rows = statement.query_map(params![chat, limit, anchor.0, anchor.1], shown_message)?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// Voice messages we listened to (Message::heard), here or on another
    /// of our devices; the ones not marked before, in order.
    pub fn set_heard(&self, chat: &str, ids: &[String]) -> Result<Vec<String>> {
        let mut marked = Vec::new();
        for id in ids {
            if self.db.execute(
                "UPDATE messages SET heard = 1 WHERE chat = ?1 AND id = ?2 AND heard = 0",
                params![chat, id],
            )? > 0
            {
                marked.push(id.clone());
            }
        }
        Ok(marked)
    }

    /// What a reply shows of an archived message (never leaking audio
    /// waveforms or view-once).
    pub fn quote_preview(&self, chat: &str, id: &str) -> Option<QuotePreview> {
        self.db
            .prepare_cached(
                "SELECT
                    CASE
                        WHEN kind = 'video' AND gif = 1 THEN 'gif'
                        WHEN kind = 'text' AND length(COALESCE(thumb, x'')) > 0 THEN 'link'
                        ELSE kind
                    END,
                    CASE
                        WHEN kind IN ('image', 'video', 'ptv', 'sticker', 'document', 'location', 'text')
                             AND length(COALESCE(thumb, x'')) > 0 THEN thumb
                        ELSE x''
                    END,
                    CASE
                        WHEN kind IN ('image', 'sticker') THEN COALESCE(media_path, '')
                        ELSE ''
                    END,
                    CASE WHEN kind = 'audio' THEN duration ELSE 0 END,
                    kind = 'view_once' AND heard = 1
                 FROM messages
                 WHERE chat = ?1 AND id = ?2 AND kind NOT IN ('revoked', 'waiting')",
            )
            .and_then(|mut stmt| {
                stmt.query_row(params![chat, id], |row| {
                    Ok(QuotePreview {
                        kind: row.get(0)?,
                        thumb: row.get(1)?,
                        media_path: row.get(2)?,
                        duration: row.get(3)?,
                        opened: row.get(4)?,
                    })
                })
                .optional()
            })
            .ok()
            .flatten()
    }

    /// Messages of one kind (`sticker`, `gif`, `video`), newest first: where
    /// each is, its encoded media message, its file once downloaded, and (when
    /// `with_thumb` is set) its preview.
    pub fn media_of_kind(
        &self,
        kind: &str,
        limit: u32,
        with_thumb: bool,
        include_locked: bool,
    ) -> Result<Vec<MediaRow>> {
        let (db_kind, extra) = if kind == "gif" {
            ("video", " AND gif = 1")
        } else {
            (kind, "")
        };
        let thumb_col = if with_thumb {
            "COALESCE(thumb, x'')"
        } else {
            "x''"
        };
        let sql = format!(
            "SELECT chat, id, media, media_path, {thumb_col}, from_me, ts FROM messages
             WHERE kind = ?1{extra} AND media IS NOT NULL
               AND (?3 OR chat NOT IN (SELECT id FROM chats WHERE locked = 1))
             ORDER BY ts DESC LIMIT ?2"
        );
        let mut statement = self.db.prepare(&sql)?;
        let rows = statement.query_map(params![db_kind, limit, include_locked], |row| {
            Ok((
                row.get(0)?,
                row.get(1)?,
                row.get(2)?,
                row.get(3)?,
                row.get(4)?,
                row.get(5)?,
                row.get(6)?,
            ))
        })?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// What a download of the message's picture needs: its kind, the encoded
    /// media message, and where it was saved before (empty if never).
    pub fn media(&self, chat: &str, id: &str) -> Result<Option<(String, Vec<u8>, String)>> {
        if chat == STICKER_FILES {
            let Some(hash) = sticker_file_hash(id) else {
                return Ok(None);
            };
            return Ok(self
                .db
                .query_row(
                    "SELECT media, path FROM sticker_files WHERE hash = ?1",
                    [hash],
                    |row| Ok(("sticker".to_owned(), row.get(0)?, row.get(1)?)),
                )
                .optional()?);
        }
        Ok(self
            .db
            .query_row(
                "SELECT kind, media, media_path FROM messages
                 WHERE chat = ?1 AND id = ?2 AND media IS NOT NULL",
                params![chat, id],
                |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)),
            )
            .optional()?)
    }

    /// Moves one of our messages forward to `status`, and in a direct chat
    /// every earlier one of ours too: a read or a delivery of a later message
    /// covers the earlier ones. Returns the ids that moved. A status never
    /// goes back.
    pub fn advance_status(&self, chat: &str, id: &str, status: u8) -> Result<Vec<String>> {
        let ts: Option<i64> = self
            .db
            .query_row(
                "SELECT ts FROM messages WHERE chat = ?1 AND id = ?2 AND from_me = 1",
                params![chat, id],
                |row| row.get(0),
            )
            .optional()?;
        let Some(ts) = ts else {
            return Ok(Vec::new());
        };
        let mut statement = self.db.prepare(
            "UPDATE messages SET status = ?3
             WHERE chat = ?1 AND from_me = 1 AND status < ?3
               AND (id = ?4 OR (ts <= ?2 AND status >= 1))
             RETURNING id",
        )?;
        let rows = statement.query_map(params![chat, ts, status, id], |row| row.get(0))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    pub fn original(&self, chat: &str, id: &str) -> Result<Option<Original>> {
        Ok(self
            .db
            .query_row(
                "SELECT COALESCE(proto, x''), kind, text, COALESCE(media, x''), from_me, sender
                 FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| {
                    Ok(Original {
                        proto: row.get(0)?,
                        kind: row.get(1)?,
                        text: row.get(2)?,
                        media: row.get(3)?,
                        from_me: row.get(4)?,
                        sender: row.get(5)?,
                    })
                },
            )
            .optional()?)
    }

    /// Sets one of our messages' status; returns whether it moved forward.
    pub fn set_status(&self, chat: &str, id: &str, status: u8) -> Result<bool> {
        Ok(self
            .db
            .prepare_cached(
                "UPDATE messages SET status = ?3
                 WHERE chat = ?1 AND id = ?2 AND from_me = 1 AND status < ?3",
            )?
            .execute(params![chat, id, status])?
            > 0)
    }

    pub fn is_mine(&self, chat: &str, id: &str) -> bool {
        self.db
            .query_row(
                "SELECT from_me FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| row.get(0),
            )
            .unwrap_or(false)
    }

    /// Whether `id` is already archived as an incoming message (not sent by us).
    /// Returns `false` when the message is not archived yet so receipts that
    /// arrive before our own message (optimistic send or phone self-fanout) are
    /// kept and reconciled as soon as the message is filed.
    pub fn is_from_other(&self, chat: &str, id: &str) -> bool {
        self.db
            .query_row(
                "SELECT from_me FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| row.get::<_, bool>(0),
            )
            .ok()
            .is_some_and(|from_me| !from_me)
    }

    /// One person got (2) or read (3) one of our messages at `at`. In a
    /// direct chat the person is the chat. The first time of each counts;
    /// a read also counts as delivered.
    pub fn add_group_receipt(
        &self,
        chat: &str,
        id: &str,
        member: &str,
        status: u8,
        at: i64,
    ) -> Result<()> {
        let read_at = if status >= 3 { at } else { 0 };
        self.db
            .prepare_cached(
                "INSERT INTO group_receipts (chat, id, participant, status, delivered_at, read_at)
                 VALUES (?1, ?2, ?3, ?4, ?5, ?6)
                 ON CONFLICT (chat, id, participant) DO UPDATE SET
                     status = MAX(status, excluded.status),
                     delivered_at = CASE WHEN delivered_at = 0 THEN excluded.delivered_at ELSE delivered_at END,
                     read_at = CASE WHEN read_at = 0 THEN excluded.read_at ELSE read_at END",
            )?
            .execute(params![chat, id, member, status, at, read_at])?;
        Ok(())
    }

    /// Someone played one of our voice messages (it counts as read too).
    pub fn mark_played(&self, chat: &str, id: &str, member: &str, at: i64) -> Result<()> {
        self.add_group_receipt(chat, id, member, 3, at)?;
        self.db
            .prepare_cached(
                "UPDATE group_receipts SET played_at = ?4
                 WHERE chat = ?1 AND id = ?2 AND participant = ?3 AND played_at = 0",
            )?
            .execute(params![chat, id, member, at])?;
        Ok(())
    }

    /// Receipts filed under someone's private id move to their number.
    pub fn merge_receipts(&self, from: &str, into: &str) -> Result<()> {
        if from == into {
            return Ok(());
        }
        let has_rows: i64 = self
            .db
            .prepare_cached("SELECT EXISTS(SELECT 1 FROM group_receipts WHERE participant = ?1)")?
            .query_row([from], |row| row.get(0))?;
        if has_rows == 0 {
            return Ok(());
        }
        self.db
            .prepare_cached(
                "INSERT INTO group_receipts (chat, id, participant, status, delivered_at, read_at, played_at)
                 SELECT chat, id, ?2, status, delivered_at, read_at, played_at FROM group_receipts
                 WHERE participant = ?1
                 ON CONFLICT (chat, id, participant) DO UPDATE SET
                     status = MAX(status, excluded.status),
                     delivered_at = CASE WHEN delivered_at = 0 THEN excluded.delivered_at ELSE delivered_at END,
                     read_at = CASE WHEN read_at = 0 THEN excluded.read_at ELSE read_at END,
                     played_at = CASE WHEN played_at = 0 THEN excluded.played_at ELSE played_at END",
            )?
            .execute(params![from, into])?;
        self.db
            .prepare_cached("DELETE FROM group_receipts WHERE participant = ?1")?
            .execute([from])?;
        Ok(())
    }

    /// Everyone who got or read one of our messages.
    pub fn receipts(&self, chat: &str, id: &str) -> Result<Vec<Receipt>> {
        let mut statement = self.db.prepare(
            "SELECT participant, status, delivered_at, read_at, played_at FROM group_receipts
             WHERE chat = ?1 AND id = ?2",
        )?;
        let rows = statement.query_map(params![chat, id], |row| {
            Ok(Receipt {
                id: row.get(0)?,
                name: String::new(),
                status: row.get(1)?,
                delivered_at: row.get(2)?,
                read_at: row.get(3)?,
                played_at: row.get(4)?,
            })
        })?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// How many members got, and how many read, one of our group messages.
    pub fn group_receipt_counts(&self, chat: &str, id: &str) -> Result<(usize, usize)> {
        let (got, read): (i64, i64) = self
            .db
            .prepare_cached(
                "SELECT COUNT(*), COALESCE(SUM(status >= 3), 0) FROM group_receipts
                 WHERE chat = ?1 AND id = ?2 AND status >= 2",
            )?
            .query_row(params![chat, id], |row| Ok((row.get(0)?, row.get(1)?)))?;
        Ok((got as usize, read as usize))
    }

    /// Our messages in a group that have member receipts.
    pub fn group_receipt_ids(&self, chat: &str) -> Result<Vec<String>> {
        let mut statement = self
            .db
            .prepare("SELECT DISTINCT id FROM group_receipts WHERE chat = ?1")?;
        let rows = statement.query_map([chat], |row| row.get(0))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    pub fn set_archived(&self, id: &str, archived: bool) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, archived) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET archived = excluded.archived
                 WHERE archived <> excluded.archived",
            )?
            .execute(params![id, archived])?;
        Ok(())
    }

    pub fn set_locked(&self, id: &str, locked: bool) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, locked) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET locked = excluded.locked
                 WHERE locked <> excluded.locked",
            )?
            .execute(params![id, locked])?;
        Ok(())
    }

    /// Disappearing messages in a chat: seconds each lasts, 0 for off.
    pub fn set_ephemeral(&self, id: &str, seconds: u32) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, ephemeral) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET ephemeral = excluded.ephemeral
                 WHERE ephemeral <> excluded.ephemeral",
            )?
            .execute(params![id, seconds])?;
        Ok(())
    }

    /// When a chat's disappearing messages were set as they are (from the
    /// change itself, or the phone's history); the latest wins.
    pub fn set_ephemeral_since(&self, id: &str, at: i64) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, ephemeral_since) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET
                     ephemeral_since = MAX(ephemeral_since, excluded.ephemeral_since)
                 WHERE excluded.ephemeral_since > ephemeral_since",
            )?
            .execute(params![id, at])?;
        Ok(())
    }

    /// A chat's disappearing messages: seconds each lasts (0 off) and since
    /// when (0 not known).
    pub fn disappearing(&self, id: &str) -> (u32, i64) {
        self.db
            .query_row(
                "SELECT ephemeral, ephemeral_since FROM chats WHERE id = ?1",
                [id],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .optional()
            .ok()
            .flatten()
            .unwrap_or((0, 0))
    }

    /// Chats whose messages disappear: id, seconds, since when (0 not known).
    pub fn timed_chats(&self) -> Result<Vec<(String, u32, i64)>> {
        let mut statement = self
            .db
            .prepare("SELECT id, ephemeral, ephemeral_since FROM chats WHERE ephemeral > 0")?;
        let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// A chat's calls since its disappearing messages were turned on go as
    /// its messages do, `seconds` after each (the phone's own call lines do,
    /// and ours are made from its call list). Those kept stay. How many.
    pub fn time_calls(&self, chat: &str, seconds: u32, since: i64) -> Result<usize> {
        Ok(self.db.execute(
            "UPDATE messages SET expires_at = ts + ?2
             WHERE chat = ?1 AND kind = 'call' AND expires_at = 0 AND kept = 0 AND ts >= ?3",
            params![chat, seconds, since],
        )?)
    }

    pub fn ephemeral(&self, id: &str) -> u32 {
        self.db
            .query_row("SELECT ephemeral FROM chats WHERE id = ?1", [id], |row| {
                row.get(0)
            })
            .optional()
            .ok()
            .flatten()
            .unwrap_or(0)
    }

    /// Whether the phone has nothing older than what is here in a chat.
    pub fn history_whole(&self, id: &str) -> bool {
        self.db
            .query_row(
                "SELECT history_whole FROM chats WHERE id = ?1",
                [id],
                |row| row.get(0),
            )
            .unwrap_or(false)
    }

    pub fn set_history_whole(&self, id: &str) -> Result<()> {
        self.db
            .prepare_cached(
                "UPDATE chats SET history_whole = 1 WHERE id = ?1 AND history_whole = 0",
            )?
            .execute([id])?;
        Ok(())
    }

    /// `until` in seconds since 1970; -1 for ever, 0 to unmute.
    pub fn set_muted_until(&self, id: &str, until: i64) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, muted_until) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET muted_until = excluded.muted_until
                 WHERE muted_until <> excluded.muted_until",
            )?
            .execute(params![id, until])?;
        Ok(())
    }

    pub fn is_muted(&self, id: &str) -> bool {
        let until: i64 = self
            .db
            .query_row("SELECT muted_until FROM chats WHERE id = ?1", [id], |row| {
                row.get(0)
            })
            .unwrap_or(0);
        until == -1 || until > now()
    }

    /// Whether this person is known to us: saved in the phone's address book,
    /// or someone we have already messaged. Used for "Silence unknown callers".
    pub fn is_known_caller(&self, id: &str) -> bool {
        let saved: bool = self
            .db
            .query_row(
                "SELECT EXISTS(SELECT 1 FROM contacts WHERE id = ?1)",
                [id],
                |row| row.get(0),
            )
            .unwrap_or(false);
        if saved {
            return true;
        }
        self.db
            .query_row(
                "SELECT EXISTS(SELECT 1 FROM messages WHERE chat = ?1 AND from_me = 1)",
                [id],
                |row| row.get(0),
            )
            .unwrap_or(false)
    }

    /// `at`: when it was pinned (seconds since 1970); 0 unpins it.
    pub fn set_pinned(&self, id: &str, at: i64) -> Result<()> {
        self.db
            .prepare_cached(
                "INSERT INTO chats (id, pinned) VALUES (?1, ?2)
                 ON CONFLICT (id) DO UPDATE SET pinned = excluded.pinned
                 WHERE pinned <> excluded.pinned",
            )?
            .execute(params![id, at.max(0)])?;
        Ok(())
    }

    /// The phone's favorites, all of them: any chat not named is not one.
    pub fn set_favorites(&self, ids: &[String]) -> Result<()> {
        self.db
            .execute("UPDATE chats SET favorite = 0 WHERE favorite <> 0", [])?;
        for id in ids {
            self.db.execute(
                "INSERT INTO chats (id, favorite) VALUES (?1, 1)
                 ON CONFLICT (id) DO UPDATE SET favorite = 1",
                [id],
            )?;
        }
        Ok(())
    }

    pub fn set_label(&self, label: &Label) -> Result<()> {
        self.db.execute(
            "INSERT INTO labels (id, name, list_type, ord, deleted, active)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6)
             ON CONFLICT (id) DO UPDATE SET
                 name = CASE WHEN excluded.name <> '' THEN excluded.name ELSE name END,
                 list_type = excluded.list_type, ord = excluded.ord,
                 deleted = excluded.deleted, active = excluded.active",
            params![
                label.id,
                label.name,
                label.list_type,
                label.order,
                label.deleted,
                label.active
            ],
        )?;
        if label.deleted {
            self.db
                .execute("DELETE FROM label_chats WHERE label = ?1", [&label.id])?;
        }
        Ok(())
    }

    pub fn rename_label(&self, id: &str, name: &str) -> Result<()> {
        self.db.execute(
            "UPDATE labels SET name = ?2 WHERE id = ?1",
            params![id, name],
        )?;
        Ok(())
    }

    /// Gone, with who was in it. Its row stays, so that its id is never
    /// given to another list.
    pub fn delete_label(&self, id: &str) -> Result<()> {
        self.db
            .execute("UPDATE labels SET deleted = 1 WHERE id = ?1", [id])?;
        self.db
            .execute("DELETE FROM label_chats WHERE label = ?1", [id])?;
        Ok(())
    }

    /// Its place among the lists.
    pub fn label_order(&self, id: &str) -> Option<i32> {
        self.db
            .query_row("SELECT ord FROM labels WHERE id = ?1", [id], |row| {
                row.get(0)
            })
            .ok()
    }

    pub fn set_label_chat(&self, label: &str, chat: &str, on: bool) -> Result<()> {
        if on {
            self.db.execute(
                "INSERT OR IGNORE INTO label_chats (label, chat) VALUES (?1, ?2)",
                params![label, chat],
            )?;
        } else {
            self.db.execute(
                "DELETE FROM label_chats WHERE label = ?1 AND chat = ?2",
                params![label, chat],
            )?;
        }
        Ok(())
    }

    /// The lists the user made, in the phone's order. Labels for the
    /// built-in filters (unread, groups, favorites) and business labels
    /// are left out.
    pub fn lists(&self) -> Result<Vec<List>> {
        let mut statement = self.db.prepare(
            "SELECT id, name FROM labels
             WHERE deleted = 0 AND active = 1 AND name <> '' AND list_type IN (0, 5)
             ORDER BY ord, CAST(id AS INTEGER), id",
        )?;
        let rows = statement.query_map([], |row| {
            Ok(List {
                id: row.get(0)?,
                name: row.get(1)?,
            })
        })?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// A label id no label uses yet: one more than the largest number.
    pub fn next_label_id(&self) -> String {
        let largest: i64 = self
            .db
            .query_row(
                "SELECT COALESCE(MAX(CAST(id AS INTEGER)), 0) FROM labels",
                [],
                |row| row.get(0),
            )
            .unwrap_or(0);
        (largest + 1).to_string()
    }

    pub fn set_kind(&self, id: &str, kind: &str) -> Result<()> {
        self.db.execute(
            "INSERT INTO chats (id, kind) VALUES (?1, ?2)
             ON CONFLICT (id) DO UPDATE SET kind = excluded.kind",
            params![id, kind],
        )?;
        Ok(())
    }

    /// What a chat is called: the address book, its subject, the name the
    /// person chose, or the number.
    pub fn chat_name(&self, id: &str) -> String {
        let subject: String = self
            .db
            .query_row("SELECT name FROM chats WHERE id = ?1", [id], |row| {
                row.get(0)
            })
            .unwrap_or_default();
        match self.contact(id) {
            Some(contact) => contact,
            None => display_name(id, &subject, &self.name(id).unwrap_or_default()),
        }
    }

    /// The chat's newest message: its id, author, whether it is ours, and
    /// when it was sent.
    /// The oldest message of a chat: (id, ours, time), to ask the phone for
    /// the ones before it.
    pub fn oldest_message(&self, chat: &str) -> Option<(String, bool, i64)> {
        self.db
            .query_row(
                "SELECT id, from_me, ts FROM messages WHERE chat = ?1 AND kind <> 'system'
                 ORDER BY ts ASC, rowid ASC LIMIT 1",
                [chat],
                |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)),
            )
            .optional()
            .ok()
            .flatten()
    }

    /// Nothing archived yet (a fresh link, or just logged out).
    pub fn is_empty(&self) -> bool {
        !self
            .db
            .query_row("SELECT EXISTS (SELECT 1 FROM messages)", [], |row| {
                row.get(0)
            })
            .unwrap_or(false)
    }

    /// For catching up after time away: the oldest message of a chat from
    /// `since` on (id, ours, time), and how many it has from `since` up to
    /// (not including) `before`.
    #[cfg(test)]
    pub fn since(&self, chat: &str, since: i64, before: i64) -> (Option<(String, bool, i64)>, u32) {
        let oldest = self
            .db
            .query_row(
                "SELECT id, from_me, ts FROM messages
                 WHERE chat = ?1 AND ts >= ?2 AND ts < ?3 AND kind NOT IN ('system', 'waiting')
                 ORDER BY ts ASC, rowid ASC LIMIT 1",
                params![chat, since, before],
                |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)),
            )
            .optional()
            .ok()
            .flatten();
        let count = self
            .db
            .query_row(
                "SELECT COUNT(*) FROM messages WHERE chat = ?1 AND ts >= ?2 AND ts < ?3",
                params![chat, since, before],
                |row| row.get(0),
            )
            .unwrap_or(0);
        (oldest, count)
    }

    pub fn newest_message(&self, id: &str) -> Result<Option<(String, String, bool, i64)>> {
        Ok(self
            .db
            .query_row(
                "SELECT id, COALESCE(NULLIF(receipt_sender, ''), sender), from_me, ts
                 FROM messages WHERE chat = ?1
                 ORDER BY ts DESC, rowid DESC LIMIT 1",
                [id],
                |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?)),
            )
            .optional()?)
    }

    /// The newest message someone else wrote in a chat: its id and time.
    pub fn newest_from_others(&self, chat: &str) -> Result<Option<(String, i64)>> {
        Ok(self
            .db
            .query_row(
                "SELECT id, ts FROM messages WHERE chat = ?1 AND from_me = 0
                   AND kind NOT IN ('system', 'revoked', 'waiting', 'missing')
                 ORDER BY ts DESC, rowid DESC LIMIT 1",
                [chat],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .optional()?)
    }

    /// The saved picture and when it was looked up.
    pub fn avatar(&self, id: &str) -> Option<(String, i64)> {
        self.db
            .query_row(
                "SELECT path, fetched FROM avatars WHERE id = ?1",
                [id],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .optional()
            .ok()
            .flatten()
    }

    /// `path` empty: the person has no picture (or does not show it to us).
    pub fn set_avatar(&self, id: &str, path: &str) -> Result<()> {
        self.db.execute(
            "INSERT INTO avatars (id, path, fetched) VALUES (?1, ?2, ?3)
             ON CONFLICT (id) DO UPDATE SET path = excluded.path, fetched = excluded.fetched",
            params![id, path, now()],
        )?;
        Ok(())
    }

    pub fn forget_avatar(&self, id: &str) -> Result<()> {
        self.db.execute("DELETE FROM avatars WHERE id = ?1", [id])?;
        Ok(())
    }

    /// A call, or more of one kept already. One we answered stays so, and
    /// one we declined doesn't become missed for having ended.
    pub fn add_call(&self, call: &Call) -> Result<()> {
        let people: Vec<&str> = call.people.iter().map(|one| one.id.as_str()).collect();
        self.db.execute(
            "INSERT INTO calls (id, peer, from_me, ts, duration, video, result, voice_chat, people)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)
             ON CONFLICT (id) DO UPDATE SET
                 peer = excluded.peer, from_me = excluded.from_me,
                 ts = CASE WHEN excluded.ts > 0 THEN excluded.ts ELSE ts END,
                 duration = MAX(duration, excluded.duration), video = excluded.video,
                 result = CASE
                     WHEN result = 'answered' AND excluded.result <> 'answered' THEN result
                     WHEN result = 'rejected' AND excluded.result = 'missed' THEN result
                     WHEN excluded.result <> 'other' THEN excluded.result
                     ELSE result
                 END,
                 voice_chat = MAX(voice_chat, excluded.voice_chat),
                 people = CASE WHEN excluded.people <> '' THEN excluded.people ELSE people END",
            params![
                call.id,
                call.peer,
                call.from_me,
                call.ts,
                call.duration,
                call.video,
                call.result,
                call.voice_chat,
                people.join(" ")
            ],
        )?;
        Ok(())
    }

    /// A call kept as answered but without a length may be told otherwise
    /// (see `add_call`, where an answered one stays so).
    pub fn doubt_answer(&self, id: &str) -> Result<()> {
        self.db.execute(
            "UPDATE calls SET result = 'other'
             WHERE id = ?1 AND result = 'answered' AND duration = 0",
            [id],
        )?;
        Ok(())
    }

    /// Marks the calls whose bubble in the group says they were a voice
    /// chat: often only its message tells, not what ended the call here.
    /// Kept with the call, for the bubble may go (disappearing messages).
    pub fn mark_voice_chats(&self) -> Result<usize> {
        Ok(self.db.execute(
            "UPDATE calls SET voice_chat = 1
             WHERE voice_chat = 0 AND result <> 'answered' AND peer LIKE '%@g.us'
               AND EXISTS (
                 SELECT 1 FROM messages m
                 WHERE m.chat = calls.peer AND m.kind = 'call' AND m.file_name = 'voice_chat'
                   AND m.id IN ('call-' || calls.id,
                                (SELECT e.id FROM edit_ids e
                                 WHERE e.chat = calls.peer AND e.edit = 'call-' || calls.id)))",
            [],
        )?)
    }

    /// What a call's bubble says of it, told again (see `merged_call`).
    pub fn set_call_message(&self, message: &Message) -> Result<bool> {
        let changed = self.db.execute(
            "UPDATE messages
             SET text = ?3, caption = ?4, file_name = ?5, duration = ?6, width = ?7
             WHERE chat = ?1 AND id = ?2 AND kind = 'call'",
            params![
                message.chat,
                message.id,
                message.text,
                message.caption,
                message.file_name,
                message.duration,
                message.width,
            ],
        )?;
        Ok(changed > 0)
    }

    /// The message whoever called sent of the call that `line` ("call-…",
    /// written here) tells of: that call's bubble. Found once, it stays.
    pub fn message_of_call(&self, line: &Message) -> Option<String> {
        if let Some(known) = self.edited_id(&line.chat, &line.id) {
            return Some(known);
        }
        let message = self.call_near(line, "m.id NOT LIKE 'call-%'")?;
        let _ = self.set_edit_id(&line.chat, &line.id, &message);
        Some(message)
    }

    /// The other way around: the line written here for the call `message`
    /// tells of, from now on known as that message.
    pub fn line_of_call(&self, message: &Message) -> Option<String> {
        let taken = self.db.query_row(
            "SELECT EXISTS (SELECT 1 FROM edit_ids WHERE chat = ?1 AND id = ?2 AND edit LIKE 'call-%')",
            params![message.chat, message.id],
            |row| row.get::<_, bool>(0),
        );
        if taken.unwrap_or(true) {
            return None;
        }
        let line = self.call_near(message, "m.id LIKE 'call-%'")?;
        let _ = self.set_edit_id(&message.chat, &line, &message.id);
        Some(line)
    }

    /// The nearest call bubble in time, among those `which` picks, by the
    /// same person as `call`'s: the phone's history and the caller's message
    /// can be over a minute apart. Not one that is another call's already.
    fn call_near(&self, call: &Message, which: &str) -> Option<String> {
        const NEAR: i64 = 120;
        self.db
            .query_row(
                &format!(
                    "SELECT m.id FROM messages m
                     WHERE m.chat = ?1 AND m.kind = 'call' AND m.file_name <> ''
                       AND m.ts BETWEEN ?2 - ?3 AND ?2 + ?3 AND m.from_me = ?4
                       AND (m.sender = ?5 OR m.sender = m.chat OR ?5 = m.chat)
                       AND {which}
                       AND NOT EXISTS (SELECT 1 FROM edit_ids e
                                       WHERE e.chat = m.chat AND e.id = m.id
                                         AND e.edit LIKE 'call-%')
                     ORDER BY ABS(m.ts - ?2) LIMIT 1"
                ),
                params![call.chat, call.ts, NEAR, call.from_me, call.sender],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten()
    }

    /// Calls once filed under the call's own address ("…@call", which a
    /// group's has while it lasts) rather than the group's or the caller's:
    /// their rows in Calls and the chats made for them go. Returns how many.
    pub fn forget_call_addresses(&self) -> Result<usize> {
        let chats: Vec<String> = self
            .db
            .prepare(
                "SELECT id FROM chats WHERE id LIKE '%@call'
                 UNION SELECT DISTINCT chat FROM messages WHERE kind = 'call' AND chat LIKE '%@call'",
            )?
            .query_map([], |row| row.get(0))?
            .collect::<rusqlite::Result<_>>()?;
        for chat in &chats {
            self.delete_chat(chat)?;
        }
        Ok(self
            .db
            .execute("DELETE FROM calls WHERE peer LIKE '%@call'", [])?)
    }

    /// A call as the Calls list has it.
    pub fn call(&self, id: &str) -> Option<Call> {
        self.db
            .query_row(
                &format!("SELECT {CALL_COLUMNS} FROM calls WHERE id = ?1"),
                [id],
                call_row,
            )
            .optional()
            .ok()
            .flatten()
    }

    /// The newest calls first, without the voice chats we weren't in.
    pub fn calls(&self, limit: u32) -> Result<Vec<Call>> {
        let mut statement = self.db.prepare(&format!(
            "SELECT {CALL_COLUMNS} FROM calls
             WHERE voice_chat = 0 OR result = 'answered'
             ORDER BY ts DESC LIMIT ?1"
        ))?;
        let rows = statement.query_map([limit], call_row)?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// When we last wrote in a chat, if that was after `ts`.
    pub fn wrote_after(&self, chat: &str, ts: i64) -> Option<i64> {
        self.db
            .query_row(
                "SELECT MAX(ts) FROM messages
                 WHERE chat = ?1 AND ts > ?2 AND from_me = 1
                   AND kind NOT IN ('system', 'waiting', 'missing')",
                params![chat, ts],
                |row| row.get(0),
            )
            .ok()
            .flatten()
    }

    /// Replaces the list of groups we are in.
    pub fn set_groups(&self, groups: &[Group]) -> Result<()> {
        self.db.execute("DELETE FROM groups", [])?;
        for group in groups {
            self.db.execute(
                "INSERT OR REPLACE INTO groups (id, name, community, is_community, announcement)
                 VALUES (?1, ?2, ?3, ?4, ?5)",
                params![
                    group.id,
                    group.name,
                    group.community,
                    group.is_community,
                    group.announcement
                ],
            )?;
        }
        Ok(())
    }

    pub fn groups(&self) -> Result<Vec<Group>> {
        let mut statement = self.db.prepare(
            "SELECT id, name, community, is_community, announcement FROM groups ORDER BY name",
        )?;
        let rows = statement.query_map([], |row| {
            Ok(Group {
                id: row.get(0)?,
                name: row.get(1)?,
                community: row.get(2)?,
                is_community: row.get(3)?,
                announcement: row.get(4)?,
            })
        })?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// The community a group belongs to, as the phone's history said (it
    /// stays known after leaving the group).
    pub fn set_chat_parent(&self, chat: &str, parent: &str) -> Result<()> {
        self.db.execute(
            "INSERT INTO chat_parents (chat, parent) VALUES (?1, ?2)
             ON CONFLICT (chat) DO UPDATE SET parent = excluded.parent",
            params![chat, parent],
        )?;
        Ok(())
    }

    /// Every (group, community) the history told of.
    pub fn chat_parents(&self) -> Result<Vec<(String, String)>> {
        let mut statement = self.db.prepare("SELECT chat, parent FROM chat_parents")?;
        let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// A chat's downloaded photos, newest first, and how many photos it has
    /// in all (downloaded or not).
    pub fn chat_media(&self, chat: &str, limit: u32) -> Result<(Vec<GalleryItem>, u32)> {
        let mut statement = self.db.prepare(
            "SELECT chat, id, media_path, ts FROM messages
             WHERE chat = ?1 AND kind = 'image' AND media_path <> ''
             ORDER BY ts DESC LIMIT ?2",
        )?;
        let rows = statement.query_map(params![chat, limit], |row| {
            Ok(GalleryItem {
                chat: row.get(0)?,
                id: row.get(1)?,
                path: row.get(2)?,
                ts: row.get(3)?,
            })
        })?;
        let items = rows.collect::<rusqlite::Result<Vec<_>>>()?;
        let count: u32 = self.db.query_row(
            "SELECT COUNT(*) FROM messages WHERE chat = ?1 AND kind = 'image'",
            [chat],
            |row| row.get(0),
        )?;
        Ok((items, count))
    }

    /// One tab of a chat's "Media, links and docs": `media` (photos, videos,
    /// video notes), `docs` or `links`, newest first, those before `before` (a
    /// message's time and id) when paging back. Media come with their preview.
    pub fn attachments(
        &self,
        chat: &str,
        tab: &str,
        before: Option<(i64, &str)>,
        limit: u32,
    ) -> Result<Vec<Message>> {
        let filter = attachment_filter(tab);
        let (ts, id) = before.unwrap_or((i64::MAX, ""));
        let mut statement = self.db.prepare(&format!(
            "SELECT id, chat, sender, from_me, ts, text, kind, caption, width, height,
                    COALESCE(thumb, x''), media_path, duration, file_name, file_size, status,
                    starred
             FROM messages
             WHERE chat = ?1 AND ts <= ?2 AND {filter}
               AND (ts < ?2 OR rowid < (SELECT rowid FROM messages WHERE chat = ?1 AND id = ?4))
             ORDER BY ts DESC, rowid DESC LIMIT ?3"
        ))?;
        let rows = statement.query_map(params![chat, ts, limit, id], |row| {
            Ok(Message {
                id: row.get(0)?,
                chat: row.get(1)?,
                sender: row.get(2)?,
                from_me: row.get(3)?,
                ts: row.get(4)?,
                text: row.get(5)?,
                kind: row.get(6)?,
                caption: row.get(7)?,
                width: row.get(8)?,
                height: row.get(9)?,
                thumb: row.get(10)?,
                media_path: row.get(11)?,
                duration: row.get(12)?,
                file_name: row.get(13)?,
                file_size: row.get::<_, i64>(14)? as u64,
                status: row.get(15)?,
                starred: row.get(16)?,
                ..Message::default()
            })
        })?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// These messages of a chat as [`Store::attachments`] gives them, for
    /// the pictures beside those a search found. Those gone are left out.
    pub fn attachments_of(&self, chat: &str, ids: &[String]) -> Result<Vec<Message>> {
        let mut statement = self.db.prepare(
            "SELECT id, chat, kind, width, height, COALESCE(thumb, x''), media_path, duration,
                    file_name, file_size
             FROM messages WHERE chat = ?1 AND id = ?2",
        )?;
        let mut found = Vec::with_capacity(ids.len());
        for id in ids {
            let message = statement
                .query_row(params![chat, id], |row| {
                    Ok(Message {
                        id: row.get(0)?,
                        chat: row.get(1)?,
                        kind: row.get(2)?,
                        width: row.get(3)?,
                        height: row.get(4)?,
                        thumb: row.get(5)?,
                        media_path: row.get(6)?,
                        duration: row.get(7)?,
                        file_name: row.get(8)?,
                        file_size: row.get::<_, i64>(9)? as u64,
                        ..Message::default()
                    })
                })
                .optional()?;
            found.extend(message);
        }
        Ok(found)
    }

    /// What a message found is, besides its words: its kind, how long it
    /// is, and a file's name and size.
    pub fn found_facts(&self, found: &[(&str, &str)]) -> Result<Vec<(String, u32, String, u64)>> {
        let mut statement = self.db.prepare(
            "SELECT kind, duration, file_name, file_size FROM messages WHERE chat = ?1 AND id = ?2",
        )?;
        found
            .iter()
            .map(|(chat, id)| {
                let facts = statement
                    .query_row(params![chat, id], |row| {
                        Ok((
                            row.get(0)?,
                            row.get(1)?,
                            row.get(2)?,
                            row.get::<_, i64>(3)? as u64,
                        ))
                    })
                    .optional()?;
                Ok(facts.unwrap_or_default())
            })
            .collect()
    }

    /// The Media window's: one tab's media, documents or links from every
    /// chat, only those of `kind` when it says one (see
    /// [`attachment_kind`]), in `order` ("oldest", "largest" (by file size),
    /// else newest first), the locked chats' among them only when `locked`,
    /// each handed to `each` until it says to stop.
    pub fn each_attachment(
        &self,
        tab: &str,
        kind: &str,
        order: &str,
        locked: bool,
        mut each: impl FnMut(Message) -> bool,
    ) -> Result<()> {
        let order = match order {
            "oldest" => "ts ASC, rowid ASC",
            "largest" => "file_size DESC, ts DESC, rowid DESC",
            _ => "ts DESC, rowid DESC",
        };
        let mut statement = self.db.prepare(&format!(
            "SELECT id, chat, sender, from_me, ts, text, kind, caption, width, height,
                    COALESCE(thumb, x''), media_path, duration, file_name, file_size, status,
                    starred
             FROM messages
             WHERE chat <> 'status@broadcast' AND kind NOT IN ('system', 'revoked')
               AND {} AND {}
               AND (?1 OR chat NOT IN (SELECT id FROM chats WHERE locked = 1))
             ORDER BY {order}",
            attachment_filter(tab),
            attachment_kind(kind)
        ))?;
        let mut rows = statement.query([locked])?;
        while let Some(row) = rows.next()? {
            let message = Message {
                id: row.get(0)?,
                chat: row.get(1)?,
                sender: row.get(2)?,
                from_me: row.get(3)?,
                ts: row.get(4)?,
                text: row.get(5)?,
                kind: row.get(6)?,
                caption: row.get(7)?,
                width: row.get(8)?,
                height: row.get(9)?,
                thumb: row.get(10)?,
                media_path: row.get(11)?,
                duration: row.get(12)?,
                file_name: row.get(13)?,
                file_size: row.get::<_, i64>(14)? as u64,
                status: row.get(15)?,
                starred: row.get(16)?,
                ..Message::default()
            };
            if !each(message) {
                break;
            }
        }
        Ok(())
    }

    /// How many media, documents and links a chat has.
    pub fn attachment_counts(&self, chat: &str) -> (u32, u32, u32) {
        let count = |tab: &str| -> u32 {
            self.db
                .query_row(
                    &format!(
                        "SELECT COUNT(*) FROM messages WHERE chat = ?1 AND {}",
                        attachment_filter(tab)
                    ),
                    [chat],
                    |row| row.get(0),
                )
                .unwrap_or(0)
        };
        (count("media"), count("docs"), count("links"))
    }

    /// Whether the chat is archived, and muted.
    pub fn chat_flags(&self, id: &str) -> (bool, bool) {
        let archived = self
            .db
            .query_row("SELECT archived FROM chats WHERE id = ?1", [id], |row| {
                row.get(0)
            })
            .unwrap_or(false);
        (archived, self.is_muted(id))
    }

    /// Whether the chat belongs to a WhatsApp-verified business account.
    pub fn is_verified(&self, id: &str) -> bool {
        self.db
            .query_row("SELECT verified FROM chats WHERE id = ?1", [id], |row| {
                Ok(row.get::<_, i64>(0)? != 0)
            })
            .unwrap_or(false)
    }

    /// Updates a chat's verified business status. Returns `true` when the
    /// stored value changed.
    pub fn set_verified(&self, id: &str, verified: bool) -> Result<bool> {
        let flag = i64::from(verified);
        let changed = self.db.execute(
            "UPDATE chats SET verified = ?2 WHERE id = ?1 AND verified <> ?2",
            params![id, flag],
        )?;
        Ok(changed > 0)
    }

    /// After the phone re-uploaded a picture: where it can be downloaded now.
    pub fn set_media(&self, chat: &str, id: &str, media: &[u8]) -> Result<()> {
        self.db.execute(
            "UPDATE messages SET media = ?3 WHERE chat = ?1 AND id = ?2",
            params![chat, id, media],
        )?;
        Ok(())
    }

    /// Replaces a photo or video's media descriptor with its HD dual-upload
    /// companion when the standard copy hasn't been downloaded to disk yet.
    /// Only its own sender's (`sender`, none for ours): anyone in a group can
    /// say of a picture that it is another's in HD.
    #[allow(clippy::too_many_arguments)]
    pub fn upgrade_hd_media(
        &self,
        chat: &str,
        id: &str,
        kind: &str,
        media: &[u8],
        width: u32,
        height: u32,
        file_size: u64,
        sender: Option<&str>,
    ) -> Result<bool> {
        Ok(self.db.execute(
            "UPDATE messages
             SET media = ?4,
                 width = CASE WHEN ?5 > 0 THEN ?5 ELSE width END,
                 height = CASE WHEN ?6 > 0 THEN ?6 ELSE height END,
                 file_size = CASE WHEN ?7 > 0 THEN ?7 ELSE file_size END
             WHERE chat = ?1 AND id = ?2 AND kind = ?3 AND media_path = ''
               AND CASE WHEN ?8 IS NULL THEN from_me
                        ELSE NOT from_me AND (sender = ?8 OR sender = '') END",
            params![
                chat,
                id,
                kind,
                media,
                width,
                height,
                file_size as i64,
                sender
            ],
        )? > 0)
    }

    /// Someone's reaction to a message; an empty emoji takes it back. An
    /// older reaction than the one kept (history after live) changes nothing.
    /// Returns whether anything changed.
    pub fn set_reaction(
        &self,
        chat: &str,
        id: &str,
        sender: &str,
        emoji: &str,
        ts: i64,
    ) -> Result<bool> {
        let kept: Option<(String, i64)> = self
            .db
            .prepare_cached(
                "SELECT emoji, ts FROM reactions WHERE chat = ?1 AND id = ?2 AND sender = ?3",
            )?
            .query_row(params![chat, id, sender], |row| {
                Ok((row.get(0)?, row.get(1)?))
            })
            .optional()?;
        if let Some((old, old_ts)) = &kept
            && (*old_ts > ts || (old == emoji && *old_ts == ts))
        {
            return Ok(false);
        }
        if emoji.is_empty() {
            let gone = self
                .db
                .prepare_cached(
                    "DELETE FROM reactions WHERE chat = ?1 AND id = ?2 AND sender = ?3",
                )?
                .execute(params![chat, id, sender])?;
            return Ok(gone > 0);
        }
        self.db
            .prepare_cached(
                "INSERT OR REPLACE INTO reactions (chat, id, sender, emoji, ts)
                 VALUES (?1, ?2, ?3, ?4, ?5)",
            )?
            .execute(params![chat, id, sender, emoji, ts])?;
        Ok(true)
    }

    /// Disappearing messages whose time is up and that nobody kept: chat,
    /// id and the file downloaded for each (empty when none).
    pub fn expired(&self, now: i64) -> Result<Vec<(String, String, String)>> {
        let mut statement = self.db.prepare(
            "SELECT chat, id, media_path FROM messages
             WHERE expires_at > 0 AND expires_at <= ?1 AND kept = 0",
        )?;
        let rows = statement.query_map([now], |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// Messages gone from a chat, with their reactions and votes.
    pub fn remove_messages(&self, chat: &str, ids: &[String]) -> Result<()> {
        let transaction = self.db.unchecked_transaction()?;
        for id in ids {
            for table in [
                "DELETE FROM messages WHERE chat = ?1 AND id = ?2",
                "DELETE FROM reactions WHERE chat = ?1 AND id = ?2",
                "DELETE FROM poll_votes WHERE chat = ?1 AND poll = ?2",
                "DELETE FROM star_marks WHERE chat = ?1 AND id = ?2",
            ] {
                transaction.execute(table, params![chat, id])?;
            }
        }
        transaction.commit()?;
        Ok(())
    }

    /// Messages archived as mere text that `read`, given each as it came,
    /// now makes more of: a photo over their words, buttons, cards. Returns
    /// how many were.
    pub fn read_texts_again(&self, read: impl Fn(&[u8]) -> Option<Message>) -> Result<usize> {
        let mut found: Vec<(i64, Message)> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT rowid, proto, text, buttons FROM messages
                 WHERE kind = 'text' AND proto IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let proto: Vec<u8> = row.get(1)?;
                if let Some(message) = read(&proto)
                    && (message.kind != "text"
                        || message.buttons != row.get::<_, String>(3)?
                        || message.text != row.get::<_, String>(2)?)
                {
                    found.push((row.get(0)?, message));
                }
            }
        }
        let transaction = self.db.unchecked_transaction()?;
        for (rowid, message) in &found {
            transaction.execute(
                "UPDATE messages SET text = ?2, kind = ?3, caption = ?4, width = ?5, height = ?6,
                    thumb = ?7, duration = ?8, file_name = ?9, file_size = ?10, gif = ?11,
                    buttons = ?12, media = ?13
                 WHERE rowid = ?1",
                params![
                    rowid,
                    message.text,
                    message.kind,
                    message.caption,
                    message.width,
                    message.height,
                    message.thumb,
                    message.duration,
                    message.file_name,
                    message.file_size as i64,
                    message.gif,
                    message.buttons,
                    (!message.media.is_empty()).then_some(&message.media),
                ],
            )?;
        }
        transaction.commit()?;
        Ok(found.len())
    }

    /// Videos archived before GIFs were told from them: marked when `is_gif`
    /// says so of the video message kept with each. Returns how many.
    pub fn mark_gifs(&self, is_gif: impl Fn(&[u8]) -> bool) -> Result<usize> {
        let mut found: Vec<i64> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT rowid, media FROM messages WHERE kind = 'video' AND gif = 0 AND media IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let media: Vec<u8> = row.get(1)?;
                if is_gif(&media) {
                    found.push(row.get(0)?);
                }
            }
        }
        let transaction = self.db.unchecked_transaction()?;
        for rowid in &found {
            transaction.execute("UPDATE messages SET gif = 1 WHERE rowid = ?1", [rowid])?;
        }
        transaction.commit()?;
        Ok(found.len())
    }

    /// Stickers archived before their sound was looked for: given its length
    /// (`seconds` reads it from the sticker as it came, 0 for none). Returns
    /// how many have one.
    pub fn mark_sticker_sounds(&self, seconds: impl Fn(&[u8]) -> u32) -> Result<usize> {
        let mut found: Vec<(i64, u32)> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT rowid, media FROM messages WHERE kind = 'sticker' AND duration = 0 AND media IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let media: Vec<u8> = row.get(1)?;
                let length = seconds(&media);
                if length > 0 {
                    found.push((row.get(0)?, length));
                }
            }
        }
        let transaction = self.db.unchecked_transaction()?;
        for (rowid, length) in &found {
            transaction.execute(
                "UPDATE messages SET duration = ?2 WHERE rowid = ?1",
                params![rowid, length],
            )?;
        }
        transaction.commit()?;
        Ok(found.len())
    }

    /// Messages archived before their disappearing time was kept: given it
    /// from the message as it came (`lifetime` reads it), counted from when
    /// each was sent. Returns how many.
    pub fn fill_expiry(&self, lifetime: impl Fn(&[u8]) -> Option<u32>) -> Result<usize> {
        let mut found: Vec<(i64, i64)> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT rowid, ts, proto FROM messages WHERE expires_at = 0 AND proto IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let proto: Vec<u8> = row.get(2)?;
                if let Some(seconds) = lifetime(&proto).filter(|seconds| *seconds > 0) {
                    let ts: i64 = row.get(1)?;
                    found.push((row.get(0)?, ts + i64::from(seconds)));
                }
            }
        }
        let transaction = self.db.unchecked_transaction()?;
        for (rowid, at) in &found {
            transaction.execute(
                "UPDATE messages SET expires_at = ?2 WHERE rowid = ?1",
                params![rowid, at],
            )?;
        }
        transaction.commit()?;
        Ok(found.len())
    }

    /// Photos and videos archived before their album was kept: given it from
    /// the message as it came (`album` reads it). Then what answers one gets
    /// its words and kind (`said` reads them), and answers its first photo.
    /// Returns how many of each.
    pub fn fill_albums(
        &self,
        album: impl Fn(&[u8]) -> Option<String>,
        said: impl Fn(&[u8]) -> Option<(String, String)>,
    ) -> Result<(usize, usize)> {
        let mut photos: Vec<(i64, String)> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT rowid, proto FROM messages
                 WHERE kind IN ('image', 'video') AND album = '' AND proto IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let proto: Vec<u8> = row.get(1)?;
                if let Some(album) = album(&proto) {
                    photos.push((row.get(0)?, album));
                }
            }
        }
        let mut answers: Vec<(i64, String, String, (String, String))> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT rowid, chat, quote_id, proto FROM messages
                 WHERE quote_id <> '' AND quote_text = '' AND quote_kind = ''
                   AND proto IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let proto: Vec<u8> = row.get(3)?;
                if let Some(said) = said(&proto) {
                    answers.push((row.get(0)?, row.get(1)?, row.get(2)?, said));
                }
            }
        }
        let transaction = self.db.unchecked_transaction()?;
        for (rowid, album) in &photos {
            transaction.execute(
                "UPDATE messages SET album = ?2 WHERE rowid = ?1",
                params![rowid, album],
            )?;
        }
        for (rowid, chat, album, (text, kind)) in &answers {
            let answered = self.album_photo(chat, album);
            transaction.execute(
                "UPDATE messages SET quote_id = ?2, quote_text = ?3, quote_kind = ?4,
                     quote_album = ?5
                 WHERE rowid = ?1",
                params![rowid, answered.as_ref().unwrap_or(album), text, kind, album],
            )?;
        }
        transaction.commit()?;
        Ok((photos.len(), answers.len()))
    }

    /// Answers to an album archived as answers to its first photo alone:
    /// told apart from answers to that photo by the message as it came
    /// (`answers_album` reads it). Returns how many.
    pub fn fill_album_answers(&self, answers_album: impl Fn(&[u8]) -> bool) -> Result<usize> {
        let mut answers: Vec<(i64, String)> = Vec::new();
        {
            let mut statement = self.db.prepare(
                "SELECT r.rowid, q.album, r.proto FROM messages q
                 JOIN messages r ON r.chat = q.chat AND r.quote_id = q.id AND r.quote_id <> ''
                 WHERE q.album <> '' AND r.quote_album = '' AND r.proto IS NOT NULL",
            )?;
            let mut rows = statement.query([])?;
            while let Some(row) = rows.next()? {
                let proto: Vec<u8> = row.get(2)?;
                if answers_album(&proto) {
                    answers.push((row.get(0)?, row.get(1)?));
                }
            }
        }
        let transaction = self.db.unchecked_transaction()?;
        for (rowid, album) in &answers {
            transaction.execute(
                "UPDATE messages SET quote_album = ?2 WHERE rowid = ?1",
                params![rowid, album],
            )?;
        }
        transaction.commit()?;
        Ok(answers.len())
    }

    /// An edit of ours went out with its own id: receipts naming it count
    /// for the message it changed.
    pub fn set_edit_id(&self, chat: &str, edit: &str, id: &str) -> Result<()> {
        self.db.execute(
            "INSERT OR REPLACE INTO edit_ids (chat, edit, id) VALUES (?1, ?2, ?3)",
            params![chat, edit, id],
        )?;
        Ok(())
    }

    /// The message an edit of ours changed, when `id` is such an edit's.
    pub fn edited_id(&self, chat: &str, id: &str) -> Option<String> {
        self.db
            .query_row(
                "SELECT id FROM edit_ids WHERE chat = ?1 AND edit = ?2",
                params![chat, id],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten()
    }

    pub fn set_kept(&self, chat: &str, id: &str, kept: bool) -> Result<()> {
        self.db.execute(
            "UPDATE messages SET kept = ?3 WHERE chat = ?1 AND id = ?2",
            params![chat, id, kept],
        )?;
        Ok(())
    }

    /// Whether the message was here to star.
    pub fn set_starred(&self, chat: &str, id: &str, starred: bool) -> Result<bool> {
        Ok(self.db.execute(
            "UPDATE messages SET starred = ?3 WHERE chat = ?1 AND id = ?2",
            params![chat, id, starred],
        )? > 0)
    }

    /// A star the history has for a message here already, unless the
    /// phone has unstarred it since (a synced unstar is newer).
    pub fn star_from_history(&self, chat: &str, id: &str) -> Result<()> {
        self.db.execute(
            "UPDATE messages SET starred = 1 WHERE chat = ?1 AND id = ?2
             AND NOT EXISTS (SELECT 1 FROM star_marks WHERE chat = ?1 AND id = ?2 AND starred = 0)",
            params![chat, id],
        )?;
        Ok(())
    }

    /// A star the phone synced: kept for the message if it isn't here
    /// yet, and set on it if it is (whether it was, returned).
    pub fn mark_star(&self, chat: &str, id: &str, starred: bool) -> Result<bool> {
        self.db.execute(
            "INSERT INTO star_marks (chat, id, starred) VALUES (?1, ?2, ?3)
             ON CONFLICT (chat, id) DO UPDATE SET starred = excluded.starred",
            params![chat, id, starred],
        )?;
        self.set_starred(chat, id, starred)
    }

    /// A message deleted for everyone: its content goes, `text` says so.
    /// Returns whether there was such a message.
    /// Text messages with a link archived without its preview: each one
    /// `preview` finds one for (from the message as it came) gets its title,
    /// description, picture, picture size and video mark. Returns how many.
    #[allow(clippy::type_complexity)]
    pub fn fill_link_previews(
        &self,
        preview: impl Fn(&[u8]) -> Option<(String, String, Vec<u8>, u32, u32, u32)>,
    ) -> Result<usize> {
        let candidates: Vec<(i64, Vec<u8>)> = {
            let mut statement = self.db.prepare(
                "SELECT rowid, proto FROM messages
                 WHERE kind = 'text' AND file_name = '' AND proto IS NOT NULL
                   AND (text LIKE '%http%' OR text LIKE '%www.%')",
            )?;
            let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?;
            rows.collect::<rusqlite::Result<Vec<_>>>()?
        };
        let mut changed = 0;
        for (rowid, proto) in candidates {
            if let Some((title, description, thumb, width, height, video)) = preview(&proto) {
                changed += self.db.execute(
                    "UPDATE messages SET file_name = ?2, caption = ?3, thumb = ?4, width = ?5,
                            height = ?6, duration = ?7
                     WHERE rowid = ?1",
                    params![rowid, title, description, thumb, width, height, video],
                )?;
            }
        }
        Ok(changed)
    }

    /// Someone's vote in a poll: the options they picked now (none takes
    /// their vote back). An older vote than the one kept changes nothing.
    pub fn set_poll_vote(
        &self,
        chat: &str,
        poll: &str,
        voter: &str,
        options: &[String],
        ts: i64,
    ) -> Result<()> {
        if options.is_empty() {
            self.db.execute(
                "DELETE FROM poll_votes WHERE chat = ?1 AND poll = ?2 AND voter = ?3 AND ts <= ?4",
                params![chat, poll, voter, ts],
            )?;
            return Ok(());
        }
        self.db.execute(
            "INSERT INTO poll_votes (chat, poll, voter, options, ts) VALUES (?1, ?2, ?3, ?4, ?5)
             ON CONFLICT (chat, poll, voter) DO UPDATE SET options = excluded.options, ts = excluded.ts
             WHERE excluded.ts >= poll_votes.ts",
            params![chat, poll, voter, options.join("\n"), ts],
        )?;
        Ok(())
    }

    /// Every poll's votes in a chat, by poll: (voter, options picked).
    pub fn chat_poll_votes(&self, chat: &str) -> Result<PollVotes> {
        let mut statement = self
            .db
            .prepare("SELECT poll, voter, options FROM poll_votes WHERE chat = ?1 ORDER BY ts")?;
        let rows = statement.query_map([chat], |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, String>(2)?,
            ))
        })?;
        let mut votes = PollVotes::new();
        for row in rows {
            let (poll, voter, options) = row?;
            votes
                .entry(poll)
                .or_default()
                .push((voter, options.split('\n').map(str::to_owned).collect()));
        }
        Ok(votes)
    }

    /// Texts whose message, as WhatsApp sent it, `card_of` says is something
    /// else (a location, a poll…), and cards kept before their details
    /// were: given that kind and its card's details. Returns how many.
    pub fn reclassify_texts(&self, card_of: impl Fn(&[u8]) -> Option<Message>) -> Result<usize> {
        let candidates: Vec<(i64, Vec<u8>)> = {
            let mut statement = self.db.prepare(
                "SELECT rowid, proto FROM messages
                 WHERE kind IN ('text', 'location', 'contact', 'poll', 'event', 'call')
                   AND proto IS NOT NULL",
            )?;
            let rows = statement.query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?;
            rows.collect::<rusqlite::Result<Vec<_>>>()?
        };
        let mut changed = 0;
        for (rowid, proto) in candidates {
            if let Some(card) = card_of(&proto) {
                changed += self.db.execute(
                    "UPDATE messages SET kind = ?2, caption = ?3, file_name = ?4,
                            thumb = COALESCE(?5, thumb), duration = ?6
                     WHERE rowid = ?1",
                    params![
                        rowid,
                        card.kind,
                        card.caption,
                        card.file_name,
                        (!card.thumb.is_empty()).then_some(&card.thumb),
                        card.duration
                    ],
                )?;
            }
        }
        Ok(changed)
    }

    /// Photos, videos and audio archived before view once messages were
    /// recognised: each one `is_view_once` says (from its whole message, or
    /// its media when the whole wasn't kept) becomes a view once message
    /// with `label`, as those are archived now. Returns how many.
    pub fn reclassify_view_once(
        &self,
        label: &str,
        is_view_once: impl Fn(&str, &[u8], &[u8]) -> bool,
    ) -> Result<usize> {
        let candidates: Vec<(i64, String, Vec<u8>, Vec<u8>)> = {
            let mut statement = self.db.prepare(
                "SELECT rowid, kind, COALESCE(proto, x''), COALESCE(media, x'') FROM messages
                 WHERE kind IN ('image', 'video', 'audio')",
            )?;
            let rows = statement.query_map([], |row| {
                Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?))
            })?;
            rows.collect::<rusqlite::Result<Vec<_>>>()?
        };
        let mut changed = 0;
        for (rowid, kind, proto, media) in candidates {
            if is_view_once(&kind, &proto, &media) {
                changed += self.db.execute(
                    "UPDATE messages SET kind = 'view_once', text = ?2, caption = '', thumb = NULL,
                            media_path = '', width = 0, height = 0
                     WHERE rowid = ?1",
                    params![rowid, label],
                )?;
            }
        }
        Ok(changed)
    }

    /// An edit of a message: its new text (and a link's preview with it),
    /// or a photo's, video's or document's new caption, the mentions and the
    /// message as sent now, marked edited. Not a deleted message. Returns
    /// whether there was one to edit.
    pub fn edit(&self, chat: &str, id: &str, edited: &Message) -> Result<bool> {
        let mentions = edited.mentions.join(" ");
        let proto = (!edited.proto.is_empty()).then_some(&edited.proto);
        let text = self.db.execute(
            "UPDATE messages SET text = ?3, mentions = ?4, file_name = ?5, caption = ?6,
                    thumb = ?7, width = ?8, height = ?9, duration = ?10,
                    proto = COALESCE(?11, proto), edited = 1
             WHERE chat = ?1 AND id = ?2 AND kind = 'text'",
            params![
                chat,
                id,
                edited.text,
                mentions,
                edited.file_name,
                edited.caption,
                (!edited.thumb.is_empty()).then_some(&edited.thumb),
                edited.width,
                edited.height,
                edited.duration,
                proto,
            ],
        )?;
        let caption = self.db.execute(
            "UPDATE messages SET caption = ?3, mentions = ?4, proto = COALESCE(?5, proto), edited = 1
             WHERE chat = ?1 AND id = ?2 AND kind IN ('image', 'video', 'document')",
            params![chat, id, edited.caption, mentions, proto],
        )?;
        Ok(text + caption > 0)
    }

    pub fn revoke(&self, chat: &str, id: &str, text: &str) -> Result<bool> {
        let changed = self.db.execute(
            "UPDATE messages SET kind = 'revoked', text = ?3, caption = '', thumb = NULL,
                    media = NULL, proto = NULL, mentions = '', quote_id = '', quote_album = '',
                    quote_text = '', quote_kind = '', quote_thumb = NULL, file_name = '',
                    media_path = '', starred = 0
             WHERE chat = ?1 AND id = ?2 AND kind <> 'revoked'",
            params![chat, id, text],
        )?;
        self.db.execute(
            "DELETE FROM reactions WHERE chat = ?1 AND id = ?2",
            params![chat, id],
        )?;
        Ok(changed > 0)
    }

    /// Delete chat: its messages and the chat itself go.
    /// Channels (WhatsApp's newsletters) aren't in WinZap: those kept from
    /// before go, with their posts. How many went.
    pub fn forget_channels(&self) -> Result<usize> {
        let channels: Vec<String> = self
            .db
            .prepare("SELECT id FROM chats WHERE id LIKE '%@newsletter'")?
            .query_map([], |row| row.get(0))?
            .collect::<rusqlite::Result<_>>()?;
        for channel in &channels {
            self.delete_chat(channel)?;
        }
        Ok(channels.len())
    }

    /// Hosted business ids (`@hosted` / `@hosted.lid`) from older archives
    /// belong under their normal account id (`@s.whatsapp.net` / `@lid`, or
    /// the phone number when an alias is already known). Returns how many
    /// chats were moved.
    pub fn normalize_hosted_chats(&self) -> Result<usize> {
        let hosted: Vec<String> = self
            .db
            .prepare("SELECT id FROM chats WHERE id LIKE '%@hosted' OR id LIKE '%@hosted.lid'")?
            .query_map([], |row| row.get(0))?
            .collect::<rusqlite::Result<_>>()?;
        let mut moved = 0usize;
        for from in &hosted {
            let target = if let Some(user) = from.strip_suffix("@hosted.lid") {
                let lid = format!("{user}@lid");
                self.alias(&lid).unwrap_or(lid)
            } else if let Some(user) = from.strip_suffix("@hosted") {
                format!("{user}@s.whatsapp.net")
            } else {
                continue;
            };
            if let Some(name) = self.name(from)
                && self.name(&target).is_none()
            {
                let _ = self.set_name(&target, &name);
            }
            if let Some(contact) = self.contact(from)
                && self.contact(&target).is_none()
            {
                let _ = self.set_contact(&target, Some(&contact));
            }
            self.merge_chat(from, &target)?;
            self.merge_receipts(from, &target)?;
            moved += 1;
        }
        let aliased: Vec<(String, String)> = self
            .db
            .prepare("SELECT c.id, a.pn FROM chats c JOIN aliases a ON a.lid = c.id")?
            .query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?
            .collect::<rusqlite::Result<_>>()?;
        for (lid, pn) in &aliased {
            if let Some(name) = self.name(lid)
                && self.name(pn).is_none()
            {
                let _ = self.set_name(pn, &name);
            }
            if let Some(contact) = self.contact(lid)
                && self.contact(pn).is_none()
            {
                let _ = self.set_contact(pn, Some(&contact));
            }
            self.merge_chat(lid, pn)?;
            self.merge_receipts(lid, pn)?;
            moved += 1;
        }
        Ok(moved)
    }

    pub fn delete_chat(&self, chat: &str) -> Result<()> {
        self.db
            .execute("DELETE FROM messages WHERE chat = ?1", [chat])?;
        self.db
            .execute("DELETE FROM reactions WHERE chat = ?1", [chat])?;
        self.db
            .execute("DELETE FROM star_marks WHERE chat = ?1", [chat])?;
        self.db
            .execute("DELETE FROM label_chats WHERE chat = ?1", [chat])?;
        self.db
            .execute("DELETE FROM outbox WHERE chat = ?1", [chat])?;
        self.db.execute("DELETE FROM chats WHERE id = ?1", [chat])?;
        Ok(())
    }

    /// An edit that came before its message; the newest counts. Only so many
    /// are kept, and none that is very long: most of them are of messages that
    /// never come.
    pub fn keep_early_edit(&self, chat: &str, id: &str, editor: &str, proto: &[u8]) -> Result<()> {
        const MOST: i64 = 500;
        const LONGEST: usize = 256 * 1024;
        if proto.len() > LONGEST {
            return Ok(());
        }
        self.db.execute(
            "INSERT OR REPLACE INTO early_edits (chat, id, editor, proto) VALUES (?1, ?2, ?3, ?4)",
            params![chat, id, editor, proto],
        )?;
        self.db.execute(
            "DELETE FROM early_edits WHERE rowid <= (SELECT MAX(rowid) FROM early_edits) - ?1",
            [MOST],
        )?;
        Ok(())
    }

    /// The edit that waited for this message, if one did.
    pub fn take_early_edit(&self, chat: &str, id: &str) -> Option<(String, Vec<u8>)> {
        self.db
            .prepare_cached(
                "DELETE FROM early_edits WHERE chat = ?1 AND id = ?2 RETURNING editor, proto",
            )
            .ok()?
            .query_row(params![chat, id], |row| Ok((row.get(0)?, row.get(1)?)))
            .optional()
            .ok()?
    }

    /// Where a message's file is; empty for none.
    pub fn file_of(&self, chat: &str, id: &str) -> String {
        self.db
            .query_row(
                "SELECT media_path FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| row.get(0),
            )
            .unwrap_or_default()
    }

    /// Whether a message still has this file.
    pub fn has_file(&self, path: &str) -> bool {
        self.db
            .query_row(
                "SELECT EXISTS(SELECT 1 FROM messages WHERE media_path = ?1)",
                [path],
                |row| row.get(0),
            )
            .unwrap_or(true)
    }

    /// A chat's messages, each with its chat, id and file (empty for none).
    pub fn files_in(&self, chat: &str) -> Vec<(String, String, String)> {
        let read = || -> Result<Vec<(String, String, String)>> {
            self.db
                .prepare("SELECT chat, id, media_path FROM messages WHERE chat = ?1 AND kind NOT IN ('text', 'system', 'revoked')")?
                .query_map([chat], |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)))?
                .collect::<rusqlite::Result<_>>()
                .map_err(Into::into)
        };
        read().unwrap_or_default()
    }

    /// The voice messages and round videos there are in a chat.
    pub fn spoken(&self, chat: &str) -> Result<Vec<String>> {
        self.db
            .prepare_cached("SELECT id FROM messages WHERE chat = ?1 AND kind IN ('audio', 'ptv')")?
            .query_map([chat], |row| row.get(0))?
            .collect::<rusqlite::Result<_>>()
            .map_err(Into::into)
    }

    /// A chat deleted on the phone: its messages up to `through` (seconds;
    /// all when unknown) go, and the chat with them when none is left
    /// (newer ones keep it, as WhatsApp's).
    pub fn delete_chat_through(&self, chat: &str, through: Option<i64>) -> Result<()> {
        let Some(through) = through.filter(|through| *through > 0) else {
            return self.delete_chat(chat);
        };
        self.db.execute(
            "DELETE FROM messages WHERE chat = ?1 AND ts <= ?2",
            params![chat, through],
        )?;
        let left: i64 = self.db.query_row(
            "SELECT COUNT(*) FROM messages WHERE chat = ?1",
            [chat],
            |row| row.get(0),
        )?;
        if left == 0 {
            self.delete_chat(chat)?;
        } else {
            self.db.execute(
                "DELETE FROM reactions WHERE chat = ?1 AND id NOT IN (SELECT id FROM messages WHERE chat = ?1)",
                [chat],
            )?;
        }
        Ok(())
    }

    /// A chat cleared on the phone: its messages up to `through` (all when
    /// unknown), the starred ones kept when asked.
    pub fn clear_messages_through(
        &self,
        chat: &str,
        through: Option<i64>,
        keep_starred: bool,
    ) -> Result<()> {
        let through = through.filter(|through| *through > 0).unwrap_or(i64::MAX);
        self.db.execute(
            "DELETE FROM messages WHERE chat = ?1 AND ts <= ?2 AND (?3 = 0 OR starred = 0)",
            params![chat, through, keep_starred],
        )?;
        self.db.execute(
            "DELETE FROM reactions WHERE chat = ?1 AND id NOT IN (SELECT id FROM messages WHERE chat = ?1)",
            [chat],
        )?;
        Ok(())
    }

    /// Clear chat: every message goes, but starred ones when kept.
    pub fn clear_messages(&self, chat: &str, keep_starred: bool) -> Result<()> {
        self.db.execute(
            "DELETE FROM messages WHERE chat = ?1 AND (?2 = 0 OR starred = 0)",
            params![chat, keep_starred],
        )?;
        self.db.execute(
            "DELETE FROM reactions WHERE chat = ?1 AND id NOT IN (SELECT id FROM messages WHERE chat = ?1)",
            [chat],
        )?;
        Ok(())
    }

    /// A message deleted here only.
    /// Deletes a message for us; whether it was here.
    pub fn delete_message(&self, chat: &str, id: &str) -> Result<bool> {
        let removed = self.db.execute(
            "DELETE FROM messages WHERE chat = ?1 AND id = ?2",
            params![chat, id],
        )?;
        self.db.execute(
            "DELETE FROM reactions WHERE chat = ?1 AND id = ?2",
            params![chat, id],
        )?;
        self.db.execute(
            "DELETE FROM star_marks WHERE chat = ?1 AND id = ?2",
            params![chat, id],
        )?;
        Ok(removed > 0)
    }

    /// A message of ours to send, kept till WhatsApp has it. Kept already,
    /// it takes the new time and content.
    pub fn outbox_add(&self, id: &str, chat: &str, ts: i64, proto: &[u8]) -> Result<()> {
        self.db.execute(
            "INSERT INTO outbox (id, chat, ts, proto) VALUES (?1, ?2, ?3, ?4)
             ON CONFLICT (id) DO UPDATE SET ts = excluded.ts, proto = excluded.proto, failed = 0",
            params![id, chat, ts, proto],
        )?;
        Ok(())
    }

    pub fn outbox_failed(&self, id: &str, failed: bool) -> Result<()> {
        self.db.execute(
            "UPDATE outbox SET failed = ?2 WHERE id = ?1",
            params![id, failed],
        )?;
        Ok(())
    }

    /// One that failed is to be sent again, as if written at `ts`.
    pub fn outbox_again(&self, id: &str, ts: i64) -> Result<()> {
        self.db.execute(
            "UPDATE outbox SET failed = 0, ts = ?2 WHERE id = ?1",
            params![id, ts],
        )?;
        Ok(())
    }

    pub fn outbox_remove(&self, id: &str) -> Result<()> {
        self.db.execute("DELETE FROM outbox WHERE id = ?1", [id])?;
        Ok(())
    }

    /// Those that wait, first to last.
    pub fn outbox(&self) -> Result<Vec<Outgoing>> {
        self.db
            .prepare("SELECT id, chat, ts, proto, failed FROM outbox ORDER BY rowid")?
            .query_map([], |row| {
                Ok(Outgoing {
                    id: row.get(0)?,
                    chat: row.get(1)?,
                    ts: row.get(2)?,
                    proto: row.get(3)?,
                    failed: row.get(4)?,
                })
            })?
            .collect::<rusqlite::Result<_>>()
            .map_err(Into::into)
    }

    /// A message deleted: for everyone (`text`, the line in its place) or
    /// for us (`None`). Kept, so that it can't come back (see `add_message`).
    /// `sender`: who it has to be from for that, empty for anyone.
    pub fn mark_gone(&self, chat: &str, id: &str, text: Option<&str>, sender: &str) -> Result<()> {
        self.db.execute(
            "INSERT INTO gone_messages (chat, id, text, sender) VALUES (?1, ?2, ?3, ?4)
             ON CONFLICT (chat, id) DO UPDATE SET text = excluded.text, sender = excluded.sender
             WHERE excluded.sender = ''
               AND (gone_messages.text IS NOT NULL OR excluded.text IS NULL)",
            params![chat, id, text, sender],
        )?;
        Ok(())
    }

    /// The message pinned in a chat until `until` (seconds); an empty id
    /// unpins.
    pub fn set_pinned_message(&self, chat: &str, id: &str, until: i64) -> Result<()> {
        self.db.execute(
            "UPDATE chats SET pinned_message = ?2, pinned_message_until = ?3 WHERE id = ?1",
            params![chat, id, until],
        )?;
        Ok(())
    }

    /// The message pinned in a chat, while its pin lasts.
    pub fn pinned_message(&self, chat: &str) -> Option<String> {
        self.db
            .query_row(
                "SELECT pinned_message FROM chats
                 WHERE id = ?1 AND pinned_message <> '' AND pinned_message_until > ?2",
                params![chat, now()],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten()
    }

    /// One message, for showing alone (the pinned bar).
    pub fn message(&self, chat: &str, id: &str) -> Option<Message> {
        let ts: i64 = self
            .db
            .query_row(
                "SELECT ts FROM messages WHERE chat = ?1 AND id = ?2",
                params![chat, id],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten()?;
        // The page that ends with it holds it last.
        let after: Option<String> = self
            .db
            .query_row(
                "SELECT id FROM messages WHERE chat = ?1 AND (ts > ?2 OR (ts = ?2 AND rowid >
                     (SELECT rowid FROM messages WHERE chat = ?1 AND id = ?3)))
                 ORDER BY ts ASC, rowid ASC LIMIT 1",
                params![chat, ts, id],
                |row| row.get(0),
            )
            .optional()
            .ok()
            .flatten();
        let page = match after {
            Some(after) => self.messages_before(chat, Some(&after), 1).ok()?,
            None => self.messages(chat, 1).ok()?,
        };
        page.into_iter().find(|message| message.id == id)
    }

    /// Messages whose text, caption or file name has `query` in it, newest
    /// first. Only what people wrote, as WhatsApp searches: not the notices
    /// between messages ("You pinned a message") nor the words in place of a
    /// deleted, unread or view once one. `named` gives a text with its
    /// mentions as they show (`@` and the name).
    #[allow(dead_code)]
    pub fn search(
        &self,
        query: &str,
        chat: Option<&str>,
        limit: usize,
        named: impl Fn(&str, &[String]) -> String,
    ) -> Result<Vec<Found>> {
        self.search_filtered(query, chat, SearchFilter::default(), limit, named)
    }

    /// [`Store::search`], with only what `filter` lets through (a kind of
    /// media, a sender, some days).
    ///
    /// The archive is walked from its newest message back, by an index, and
    /// no further than the last message listed: a word written often is
    /// found as soon as a rare one. For 3+ letters only the messages the
    /// FTS5 trigram index gives are read (and those mentioning someone whose
    /// name may have it, see [`Store::mentioning`]); 1-2 letters are looked
    /// for in each, of all chats in the newest ones ([`SHORT_LOOKS_AT`]), or
    /// in the newest of the kind that is asked for.
    pub fn search_filtered(
        &self,
        query: &str,
        chat: Option<&str>,
        filter: SearchFilter<'_>,
        limit: usize,
        named: impl Fn(&str, &[String]) -> String,
    ) -> Result<Vec<Found>> {
        let wanted = Wanted::new(query.trim());
        let needle = &wanted.plain;
        if needle.is_empty() && !filter.is_active() {
            return Ok(Vec::new());
        }
        let short = needle.chars().filter(|c| *c != '\0').count() < 3;
        // While the index is behind, each message is looked at.
        let use_fts = !self.index_behind() && !short;
        let mut asked = String::new();
        let mut mentioning = "[]".to_owned();
        let found_by_words = if use_fts {
            asked = fts_query(needle);
            mentioning = serde_json::to_string(&self.mentioning(needle, &named)?)?;
            "m.rowid IN (SELECT rowid FROM messages_fts WHERE messages_fts MATCH ?4
                         UNION ALL SELECT value FROM json_each(?5))"
        } else {
            "?4 = '' AND ?5 <> ''"
        };
        let everywhere = short && chat.is_none();
        let from = if chat.is_some() {
            "messages m INDEXED BY messages_by_time WHERE m.chat = ?1"
        } else {
            "messages m INDEXED BY messages_by_ts WHERE ?1 IS NULL"
        };
        // What comes after a row's pictures is only read where it says
        // something: a file's name (a photo has none), and who is mentioned
        // (an `@` in the text). Reading it takes going through them.
        let columns =
            "SELECT m.rowid, m.chat, m.id, m.ts, m.from_me, m.sender, m.kind, m.text, m.caption,
                    CASE WHEN m.kind IN ('image', 'video', 'ptv', 'sticker')
                         THEN '' ELSE m.file_name END,
                    CASE WHEN instr(m.text, '@') OR instr(m.caption, '@')
                         THEN m.mentions ELSE '' END";
        let readable = "m.chat <> 'status@broadcast'
               AND m.kind NOT IN ('system', 'revoked', 'waiting', 'view_once', 'missing')";
        let (since, until) = (
            filter.from_ts.unwrap_or(i64::MIN),
            filter.to_ts.unwrap_or(i64::MAX),
        );
        let mut status = self
            .db
            .prepare("SELECT status FROM messages WHERE rowid = ?1")?;
        // A row, if it is what was asked for.
        let mut look = |row: &rusqlite::Row<'_>| -> Result<Option<Found>> {
            let from_me: bool = row.get(4)?;
            let sender: String = row.get(5)?;
            let kind: String = row.get(6)?;
            if let Some(want_sender) = filter.sender {
                if want_sender == "me" {
                    if !from_me {
                        return Ok(None);
                    }
                } else if from_me || !sender_matches(&sender, want_sender) {
                    return Ok(None);
                }
            }
            let mut text: String = row.get(7)?;
            let mut caption: String = row.get(8)?;
            let mut file_name: String = row.get(9)?;
            if let Some(want_kind) = filter.kind {
                let kind_ok = match kinds_of(want_kind) {
                    Some(kinds) => kinds.contains(&kind.as_str()),
                    None => want_kind != "link" || has_url(&text) || has_url(&caption),
                };
                if !kind_ok {
                    return Ok(None);
                }
            }
            // A card's details are its own (a contact's vCard, a poll's
            // options again, a place's coordinates): only its words are found,
            // and a place's name.
            match kind.as_str() {
                "contact" | "poll" => {
                    caption.clear();
                    file_name.clear();
                }
                "location" => file_name.clear(),
                _ => {}
            }
            let mentions = split_ids(&row.get::<_, String>(10)?);
            if !mentions.is_empty() {
                text = named(&text, &mentions);
                caption = named(&caption, &mentions);
            }
            let shown = if needle.is_empty() {
                [caption, file_name, text]
                    .into_iter()
                    .find(|field| !field.is_empty())
                    .unwrap_or_else(|| kind.clone())
            } else {
                let Some(matched) = [text, caption, file_name]
                    .into_iter()
                    .find(|field| wanted.is_in(field))
                else {
                    return Ok(None);
                };
                matched
            };
            Ok(Some((
                row.get(1)?,
                row.get(2)?,
                row.get(3)?,
                from_me,
                sender,
                shown,
                status.query_row([row.get::<_, i64>(0)?], |row| row.get(0))?,
            )))
        };
        let mut found = Vec::new();
        if everywhere
            && filter.among.is_none()
            && let Some(kinds) = filter.kind.and_then(kinds_of)
        {
            // Few letters among one kind in all chats: the index has the
            // newest of it, and only those are read, one by one from the
            // newest. An archive has few documents among all it has.
            let mut of_kind = self.db.prepare(
                "SELECT ts, rowid FROM messages INDEXED BY messages_by_kind
                 WHERE kind = ?1 AND ts BETWEEN ?2 AND ?3
                   AND (?5 OR chat NOT IN (SELECT id FROM chats WHERE locked = 1))
                 ORDER BY ts DESC, rowid DESC LIMIT ?4",
            )?;
            let mut newest: Vec<(i64, i64)> = Vec::new();
            for kind in kinds {
                let rows = of_kind.query_map(
                    params![kind, since, until, SHORT_LOOKS_AT as i64, filter.locked],
                    |row| Ok((row.get(0)?, row.get(1)?)),
                )?;
                newest.extend(rows.collect::<rusqlite::Result<Vec<_>>>()?);
            }
            newest.sort_unstable_by(|a, b| b.cmp(a));
            newest.truncate(SHORT_LOOKS_AT);
            let mut one = self.db.prepare(&format!(
                "{columns} FROM messages m WHERE m.rowid = ?1 AND {readable}"
            ))?;
            for (_, rowid) in newest {
                if found.len() >= limit {
                    break;
                }
                let mut rows = one.query([rowid])?;
                if let Some(row) = rows.next()? {
                    found.extend(look(row)?);
                }
            }
            return Ok(found);
        }
        let mut statement = self.db.prepare(&format!(
            "{columns} FROM {from}
               AND m.ts BETWEEN ?2 AND ?3
               AND {found_by_words}
               AND (?7 IS NULL OR m.rowid IN (SELECT value FROM json_each(?7)))
               AND {readable}
               AND (?6 OR ?1 IS NOT NULL OR m.chat NOT IN (SELECT id FROM chats WHERE locked = 1))
             ORDER BY m.ts DESC, m.rowid DESC"
        ))?;
        let mut rows = statement.query(params![
            chat,
            since,
            until,
            asked,
            mentioning,
            filter.locked,
            filter.among
        ])?;
        let looks_at = if everywhere {
            SHORT_LOOKS_AT
        } else {
            usize::MAX
        };
        let mut looked_at = 0;
        while found.len() < limit && looked_at < looks_at {
            let Some(row) = rows.next()? else { break };
            looked_at += 1;
            found.extend(look(row)?);
        }
        Ok(found)
    }

    /// The messages (their rows) mentioning someone whose name, as it shows
    /// in the text, may have `needle` (made [`searchable`]) in it or run into
    /// it: the text itself has a number there, so the index doesn't find them.
    fn mentioning(
        &self,
        needle: &str,
        named: &impl Fn(&str, &[String]) -> String,
    ) -> Result<Vec<i64>> {
        // From the index alone, the same people's messages side by side.
        let mut statement = self.db.prepare(
            "SELECT mentions, rowid FROM messages INDEXED BY messages_mentions
             WHERE mentions <> '' ORDER BY mentions",
        )?;
        let mut rows = statement.query([])?;
        let mut people: HashMap<String, bool> = HashMap::new();
        let mut last = (String::new(), false);
        let mut found = Vec::new();
        while let Some(row) = rows.next()? {
            let mentions = row.get_ref(0)?.as_str()?;
            if mentions != last.0 {
                let mut named_so = false;
                for person in mentions.split_whitespace() {
                    named_so |= match people.get(person) {
                        Some(known) => *known,
                        None => {
                            let user = person.split(['@', ':']).next().unwrap_or_default();
                            let shown = named(&format!("@{user}"), &[person.to_owned()]);
                            let may = may_run_into(&searchable(&shown), needle);
                            people.insert(person.to_owned(), may);
                            may
                        }
                    };
                }
                last = (mentions.to_owned(), named_so);
            }
            if last.1 {
                found.push(row.get(1)?);
            }
        }
        Ok(found)
    }

    /// The messages with an IBAN in them, newest first, each with the line it
    /// is in, for a search for that word: most are sent without it. While the
    /// index is behind there are none, but those with the word are found.
    pub fn messages_with_ibans(
        &self,
        chat: Option<&str>,
        filter: SearchFilter<'_>,
        limit: usize,
    ) -> Result<Vec<Found>> {
        if self.index_behind() {
            return Ok(Vec::new());
        }
        let mut statement = self.db.prepare(
            "SELECT m.chat, m.id, m.ts, m.from_me, m.sender, m.kind, m.text, m.caption, m.rowid
             FROM messages m
             WHERE m.rowid IN (SELECT rowid FROM messages_fts WHERE messages_fts MATCH ?1)
               AND m.kind NOT IN ('system', 'revoked', 'waiting', 'view_once', 'missing',
                                  'contact', 'poll', 'location')
               AND m.chat <> 'status@broadcast'
               AND (?2 IS NULL OR m.chat = ?2)
               AND m.ts BETWEEN ?3 AND ?4
               AND (?5 OR ?2 IS NOT NULL OR m.chat NOT IN (SELECT id FROM chats WHERE locked = 1))
               AND (?6 IS NULL OR m.rowid IN (SELECT value FROM json_each(?6)))
             ORDER BY m.ts DESC, m.rowid DESC",
        )?;
        let mut status = self
            .db
            .prepare("SELECT status FROM messages WHERE rowid = ?1")?;
        let mut rows = statement.query(params![
            may_have_an_iban("text caption"),
            chat,
            filter.from_ts.unwrap_or(i64::MIN),
            filter.to_ts.unwrap_or(i64::MAX),
            filter.locked,
            filter.among,
        ])?;
        let mut found = Vec::new();
        while found.len() < limit
            && let Some(row) = rows.next()?
        {
            let (from_me, sender): (bool, String) = (row.get(3)?, row.get(4)?);
            let theirs = match filter.sender {
                None => true,
                Some("me") => from_me,
                Some(who) => !from_me && sender_matches(&sender, who),
            };
            let kind: String = row.get(5)?;
            let of_kind = filter
                .kind
                .is_none_or(|asked| kinds_of(asked).is_some_and(|kinds| kinds.contains(&&*kind)));
            if !theirs || !of_kind {
                continue;
            }
            let (text, caption): (String, String) = (row.get(6)?, row.get(7)?);
            if let Some(line) = [text, caption].iter().find_map(|text| iban_line(text)) {
                found.push((
                    row.get(0)?,
                    row.get(1)?,
                    row.get(2)?,
                    from_me,
                    sender,
                    line,
                    status.query_row([row.get::<_, i64>(8)?], |row| row.get(0))?,
                ));
            }
        }
        Ok(found)
    }

    /// The messages (their rows) with `only` in them, in a chat or in all of
    /// them: those that can't be listed may be among them.
    pub fn rows_with(
        &self,
        only: Only,
        chat: Option<&str>,
        is_us: impl Fn(&str) -> bool,
    ) -> Result<Vec<i64>> {
        // A card's text isn't what somebody wrote: a contact's, a poll's.
        const WRITTEN: &str = "kind NOT IN ('contact', 'poll', 'location')
               AND (?1 IS NULL OR chat = ?1)";
        let rows = |sql: &str, asked: &[&dyn rusqlite::ToSql]| -> Result<Vec<i64>> {
            let mut statement = self.db.prepare(sql)?;
            let rows = statement.query_map(asked, |row| row.get(0))?;
            Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
        };
        // Those of some messages, and of some photos' texts, that have one.
        let checked = |sql: &str, asked: &[&dyn rusqlite::ToSql]| -> Result<Vec<i64>> {
            let mut statement = self.db.prepare(sql)?;
            let mut each = statement.query(asked)?;
            let mut found = Vec::new();
            while let Some(row) = each.next()? {
                let (text, caption) = (row.get_ref(1)?.as_str()?, row.get_ref(2)?.as_str()?);
                if [text, caption]
                    .iter()
                    .any(|text| !crate::things::things_in(text, only).is_empty())
                {
                    found.push(row.get(0)?);
                }
            }
            Ok(found)
        };
        match only {
            Only::Starred => rows(
                "SELECT rowid FROM messages INDEXED BY messages_starred
                 WHERE starred = 1 AND (?1 IS NULL OR chat = ?1)",
                &[&chat],
            ),
            Only::Mentions => {
                // From the index alone, whatever the chat.
                let mut statement = self.db.prepare(
                    "SELECT mentions, rowid FROM messages INDEXED BY messages_mentions
                     WHERE mentions <> ''",
                )?;
                let mut each = statement.query([])?;
                let mut found = Vec::new();
                while let Some(row) = each.next()? {
                    if row.get_ref(0)?.as_str()?.split_whitespace().any(&is_us) {
                        found.push(row.get(1)?);
                    }
                }
                Ok(found)
            }
            Only::Location => {
                let mut found = rows(
                    "SELECT rowid FROM messages INDEXED BY messages_by_kind
                     WHERE kind = 'location' AND (?1 IS NULL OR chat = ?1)",
                    &[&chat],
                )?;
                if !self.index_behind() {
                    let links = MAP_LINKS.map(|link| format!("\"{link}\"")).join(" OR ");
                    found.extend(rows(
                        &format!(
                            "SELECT rowid FROM messages WHERE {WRITTEN} AND rowid IN
                                 (SELECT rowid FROM messages_fts WHERE messages_fts MATCH ?2)"
                        ),
                        &[&chat, &format!("{{text caption}} : ({links})")],
                    )?);
                }
                Ok(found)
            }
            Only::Iban => {
                let mut found = if self.index_behind() {
                    checked(
                        &format!("SELECT rowid, text, caption FROM messages WHERE {WRITTEN}"),
                        &[&chat],
                    )?
                } else {
                    checked(
                        &format!(
                            "SELECT rowid, text, caption FROM messages WHERE {WRITTEN} AND rowid IN
                                 (SELECT rowid FROM messages_fts WHERE messages_fts MATCH ?2)"
                        ),
                        &[&chat, &may_have_an_iban("text caption")],
                    )?
                };
                found.extend(checked(
                    "SELECT m.rowid, p.text, ''
                     FROM picture_texts p JOIN messages m ON m.chat = p.chat AND m.id = p.id
                     WHERE (?1 IS NULL OR p.chat = ?1) AND p.row IN
                         (SELECT rowid FROM picture_texts_fts WHERE picture_texts_fts MATCH ?2)",
                    &[&chat, &may_have_an_iban("text run")],
                )?);
                Ok(found)
            }
            Only::Email => {
                let mut found = checked(
                    &format!(
                        "SELECT rowid, text, caption FROM messages
                         WHERE {WRITTEN} AND (instr(text, '@') OR instr(caption, '@'))"
                    ),
                    &[&chat],
                )?;
                found.extend(checked(
                    "SELECT m.rowid, p.text, ''
                     FROM picture_texts p JOIN messages m ON m.chat = p.chat AND m.id = p.id
                     WHERE (?1 IS NULL OR p.chat = ?1) AND instr(p.text, '@')",
                    &[&chat],
                )?);
                Ok(found)
            }
        }
    }

    /// The IBANs or addresses in each of these messages, and what else it
    /// says; whether they are in its photo, and not in its words.
    pub fn things_of(
        &self,
        found: &[(&str, &str)],
        only: Only,
    ) -> Result<Vec<(crate::things::Things, bool)>> {
        let mut written = self
            .db
            .prepare("SELECT text, caption FROM messages WHERE chat = ?1 AND id = ?2")?;
        let mut in_photo = self.db.prepare(
            "SELECT text FROM picture_texts
             WHERE chat = ?1 AND id = ?2 AND text IS NOT NULL",
        )?;
        let mut all = Vec::with_capacity(found.len());
        for (chat, id) in found {
            let (text, caption): (String, String) = written
                .query_row([chat, id], |row| Ok((row.get(0)?, row.get(1)?)))
                .optional()?
                .unwrap_or_default();
            let mut things = crate::things::Things::of(&text, only);
            if things.list.is_empty() {
                things = crate::things::Things::of(&caption, only);
            }
            let photo: Option<String> = if things.list.is_empty() {
                in_photo
                    .query_row([chat, id], |row| row.get(0))
                    .optional()?
            } else {
                None
            };
            let Some(photo) = photo else {
                all.push((things, false));
                continue;
            };
            let mut things = crate::things::Things::of(&photo, only);
            if !caption.trim().is_empty() {
                things.rest = crate::things::Things::of(&caption, only).rest;
            }
            let there = !things.list.is_empty();
            all.push((things, there));
        }
        Ok(all)
    }

    /// The newest photos that weren't read yet: chat, id and file.
    pub fn pictures_to_read(&self, most: u32) -> Result<Vec<(String, String, String)>> {
        let mut statement = self.db.prepare(
            "SELECT p.chat, p.id, m.media_path
             FROM (SELECT chat, id, ts FROM picture_texts INDEXED BY picture_texts_waiting
                   WHERE text IS NULL ORDER BY ts DESC LIMIT ?1) p
             JOIN messages m ON m.chat = p.chat AND m.id = p.id
             ORDER BY p.ts DESC",
        )?;
        let rows =
            statement.query_map([most], |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// What a photo says, as it was read; nothing, for one without words or
    /// that couldn't be: it isn't read again either way.
    pub fn set_picture_text(&self, chat: &str, id: &str, read: &str) -> Result<()> {
        let text = picture_words(read);
        self.db.execute(
            "INSERT INTO picture_texts (chat, id, ts, text, run)
             SELECT chat, id, ts, ?3, ?4 FROM messages
             WHERE chat = ?1 AND id = ?2 AND kind = 'image'
             ON CONFLICT (chat, id) DO UPDATE SET text = excluded.text, run = excluded.run",
            params![chat, id, text, run_of(&text)],
        )?;
        Ok(())
    }

    /// The photos with `query` in them that the filter lets through, newest
    /// first, each with the line it is in. Two letters are in any of them.
    pub fn pictures_saying(
        &self,
        query: &str,
        chat: Option<&str>,
        filter: SearchFilter<'_>,
        limit: usize,
    ) -> Result<Vec<Found>> {
        let photos = |kind| kinds_of(kind).is_some_and(|kinds| kinds.contains(&"image"));
        if !filter.kind.is_none_or(photos) {
            return Ok(Vec::new());
        }
        // A number asked for in groups is found in one piece, too.
        let query = query.trim();
        let ibans = crate::iban::is_asked_for(query);
        let wanted: Vec<Wanted> = [query, &grouped_numbers(query)]
            .into_iter()
            .map(Wanted::new)
            .filter(|wanted| wanted.plain.chars().filter(|one| *one != '\0').count() >= 3)
            .collect();
        if wanted.is_empty() {
            return Ok(Vec::new());
        }
        let asked: Vec<String> = wanted
            .iter()
            .map(|wanted| format!("({})", fts_query(&wanted.plain)))
            .collect();
        let mut statement = self.db.prepare(
            "SELECT m.chat, m.id, m.ts, m.from_me, m.sender, m.status, p.text, p.run
             FROM picture_texts p JOIN messages m ON m.chat = p.chat AND m.id = p.id
             WHERE p.row IN (SELECT rowid FROM picture_texts_fts WHERE picture_texts_fts MATCH ?1)
               AND m.kind = 'image' AND m.chat <> 'status@broadcast'
               AND (?2 IS NULL OR p.chat = ?2)
               AND p.ts BETWEEN ?3 AND ?4
               AND (?5 OR ?2 IS NOT NULL OR p.chat NOT IN (SELECT id FROM chats WHERE locked = 1))
               AND (?6 IS NULL OR m.rowid IN (SELECT value FROM json_each(?6)))
             ORDER BY p.ts DESC, p.row DESC",
        )?;
        let mut rows = statement.query(params![
            asked.join(" OR "),
            chat,
            filter.from_ts.unwrap_or(i64::MIN),
            filter.to_ts.unwrap_or(i64::MAX),
            filter.locked,
            filter.among,
        ])?;
        let mut found = Vec::new();
        while found.len() < limit
            && let Some(row) = rows.next()?
        {
            let (from_me, sender): (bool, String) = (row.get(3)?, row.get(4)?);
            let theirs = match filter.sender {
                None => true,
                Some("me") => from_me,
                Some(who) => !from_me && sender_matches(&sender, who),
            };
            if !theirs {
                continue;
            }
            let (text, run): (String, String) = (row.get(6)?, row.get(7)?);
            let has = |line: &&str| wanted.iter().any(|wanted| wanted.is_in(line));
            // The number itself, rather than the word somewhere before it.
            let line = if ibans {
                run.lines().chain(text.lines()).find(has)
            } else {
                text.lines().chain(run.lines()).find(has)
            };
            if let Some(line) = line {
                found.push((
                    row.get(0)?,
                    row.get(1)?,
                    row.get(2)?,
                    from_me,
                    sender,
                    line.to_owned(),
                    row.get(5)?,
                ));
            }
        }
        Ok(found)
    }

    /// Those of these voice messages and round videos (chat, id) still here
    /// that the filter lets through, for a search that found them by their
    /// transcripts. The app has the text: in its place is the kind.
    pub fn voice_messages(
        &self,
        voices: &[(String, String)],
        chat: Option<&str>,
        filter: SearchFilter<'_>,
    ) -> Result<Vec<Found>> {
        // A round video is one of the videos.
        let only = match filter.kind {
            None => None,
            Some("audio") => Some("audio"),
            Some("video" | "media") => Some("ptv"),
            Some(_) => return Ok(Vec::new()),
        };
        if matches!(filter.only, Some(Only::Iban | Only::Email | Only::Location)) {
            return Ok(Vec::new());
        }
        let mut statement = self.db.prepare(
            "SELECT ts, from_me, sender, status, kind FROM messages
             WHERE chat = ?1 AND id = ?2 AND kind IN ('audio', 'ptv')
               AND (?5 IS NULL OR kind = ?5) AND chat <> 'status@broadcast'
               AND (?3 IS NULL OR ts >= ?3) AND (?4 IS NULL OR ts <= ?4)
               AND (?6 OR ?7 IS NOT NULL OR chat NOT IN (SELECT id FROM chats WHERE locked = 1))
               AND (?8 IS NULL OR rowid IN (SELECT value FROM json_each(?8)))",
        )?;
        let mut found = Vec::new();
        for (voice_chat, id) in voices {
            if chat.is_some_and(|chat| chat != voice_chat) {
                continue;
            }
            let row: Option<(i64, bool, String, u8, String)> = statement
                .query_row(
                    params![
                        voice_chat,
                        id,
                        filter.from_ts,
                        filter.to_ts,
                        only,
                        filter.locked,
                        chat,
                        filter.among
                    ],
                    |row| {
                        Ok((
                            row.get(0)?,
                            row.get(1)?,
                            row.get(2)?,
                            row.get(3)?,
                            row.get(4)?,
                        ))
                    },
                )
                .optional()?;
            let Some((ts, from_me, sender, status, kind)) = row else {
                continue;
            };
            let wanted = match filter.sender {
                None => true,
                Some("me") => from_me,
                Some(who) => !from_me && sender_matches(&sender, who),
            };
            if wanted {
                found.push((
                    voice_chat.clone(),
                    id.clone(),
                    ts,
                    from_me,
                    sender,
                    kind,
                    status,
                ));
            }
        }
        Ok(found)
    }

    /// The reactions to one message: (sender, emoji), oldest first.
    pub fn reactions(&self, chat: &str, id: &str) -> Result<Vec<(String, String)>> {
        let mut statement = self.db.prepare(
            "SELECT sender, emoji FROM reactions WHERE chat = ?1 AND id = ?2 ORDER BY ts",
        )?;
        let rows = statement.query_map(params![chat, id], |row| Ok((row.get(0)?, row.get(1)?)))?;
        Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
    }

    /// Every reaction in a chat, by message id: (sender, emoji), oldest first.
    pub fn chat_reactions(
        &self,
        chat: &str,
    ) -> Result<std::collections::HashMap<String, Vec<(String, String)>>> {
        let mut statement = self
            .db
            .prepare("SELECT id, sender, emoji FROM reactions WHERE chat = ?1 ORDER BY ts")?;
        let rows = statement.query_map([chat], |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, String>(2)?,
            ))
        })?;
        let mut all = std::collections::HashMap::<String, Vec<(String, String)>>::new();
        for row in rows {
            let (id, sender, emoji) = row?;
            all.entry(id).or_default().push((sender, emoji));
        }
        Ok(all)
    }

    /// The small picture shown until a photo or video is downloaded.
    pub fn set_thumb(&self, chat: &str, id: &str, thumb: &[u8]) -> Result<()> {
        self.db.execute(
            "UPDATE messages SET thumb = ?3 WHERE chat = ?1 AND id = ?2",
            params![chat, id, thumb],
        )?;
        Ok(())
    }

    pub fn set_media_path(&self, chat: &str, id: &str, path: &str) -> Result<()> {
        if chat == STICKER_FILES {
            if let Some(hash) = sticker_file_hash(id) {
                self.db.execute(
                    "UPDATE sticker_files SET path = ?2 WHERE hash = ?1",
                    params![hash, path],
                )?;
            }
            return Ok(());
        }
        self.db.execute(
            "UPDATE messages SET media_path = ?3 WHERE chat = ?1 AND id = ?2",
            params![chat, id, path],
        )?;
        Ok(())
    }

    /// Lists all messages that have a downloaded local media file path.
    pub fn downloaded_media_entries(&self) -> Result<Vec<StoredMediaEntry>> {
        let mut stmt = self.db.prepare(
            "SELECT chat, id, kind, file_name, media_path, ts,
                    chat IN (SELECT id FROM chats WHERE locked = 1)
             FROM messages
             WHERE media_path <> ''",
        )?;
        let rows = stmt.query_map([], |row| {
            Ok(StoredMediaEntry {
                chat: row.get(0)?,
                id: row.get(1)?,
                kind: row.get(2)?,
                file_name: row.get(3)?,
                media_path: row.get(4)?,
                ts: row.get(5)?,
                locked: row.get(6)?,
            })
        })?;
        Ok(rows.filter_map(|r| r.ok()).collect())
    }

    /// Clears `media_path` for downloaded messages matching optional `chat`, `before_ts`,
    /// and `should_clear` predicate (keeping message records intact so media can be
    /// re-downloaded, while leaving paths outside WinZap's data folder untouched) and
    /// returns the paths that are no longer referenced by any remaining message.
    pub fn clear_media_paths<F>(
        &self,
        chat: Option<&str>,
        before_ts: Option<i64>,
        mut should_clear: F,
    ) -> Result<Vec<String>>
    where
        F: FnMut(&str) -> bool,
    {
        let mut conds = vec!["media_path <> ''".to_owned()];
        let mut values: Vec<rusqlite::types::Value> = Vec::new();
        if let Some(c) = chat {
            conds.push(format!("chat = ?{}", values.len() + 1));
            values.push(rusqlite::types::Value::Text(c.to_owned()));
        }
        if let Some(ts) = before_ts {
            conds.push(format!("ts < ?{}", values.len() + 1));
            values.push(rusqlite::types::Value::Integer(ts));
        }
        let where_sql = conds.join(" AND ");
        let select_sql = format!("SELECT DISTINCT media_path FROM messages WHERE {where_sql}");
        let mut paths = Vec::new();
        {
            let mut stmt = self.db.prepare(&select_sql)?;
            let rows = stmt.query_map(rusqlite::params_from_iter(values.iter()), |row| {
                row.get::<_, String>(0)
            })?;
            for path in rows.flatten() {
                if should_clear(&path) {
                    paths.push(path);
                }
            }
        }
        if paths.is_empty() {
            return Ok(paths);
        }
        let path_param = values.len() + 1;
        let update_sql = format!(
            "UPDATE messages SET media_path = '' WHERE {where_sql} AND media_path = ?{path_param}"
        );
        {
            let mut update_stmt = self.db.prepare(&update_sql)?;
            for path in &paths {
                let mut params = values.clone();
                params.push(rusqlite::types::Value::Text(path.clone()));
                update_stmt.execute(rusqlite::params_from_iter(params.iter()))?;
            }
        }

        // Keep any path that is still referenced by another message (e.g. forwarded copy).
        let mut unreferenced = Vec::with_capacity(paths.len());
        let mut check = self
            .db
            .prepare("SELECT 1 FROM messages WHERE media_path = ?1 AND media_path <> '' LIMIT 1")?;
        for path in paths {
            let still_used: bool = check.query_row([&path], |_| Ok(())).is_ok();
            if !still_used {
                unreferenced.push(path);
            }
        }
        Ok(unreferenced)
    }

    /// Checkpoints WAL and compacts the SQLite archive database on disk.
    pub fn vacuum(&self) -> Result<()> {
        let _ = self.db.execute_batch("PRAGMA wal_checkpoint(TRUNCATE);");
        self.db.execute_batch("VACUUM;")?;
        Ok(())
    }

    /// Merges a plaintext SQLite archive snapshot from memory into the live
    /// archive without writing any plaintext temp file to disk, rebuilds the
    /// FTS5 index, and returns `(messages_added, chats_added)`.
    ///
    /// `ours` says whether a file's path in it is one of this archive's own
    /// media: any other is left out, as the archive opens, copies and deletes
    /// what is at those paths.
    pub fn import_snapshot(
        &mut self,
        plain: &[u8],
        ours: &dyn Fn(&str) -> bool,
    ) -> Result<(u64, u64)> {
        // Deserialize onto a separate unkeyed in-memory connection so SQLCipher
        // never attempts to apply the live archive's key to the plaintext snapshot.
        let mut incoming = Connection::open_in_memory()?;
        incoming.deserialize_read_exact(
            rusqlite::MAIN_DB,
            std::io::Cursor::new(plain),
            plain.len(),
            true,
        )?;
        // Only its tables are read, whatever else was put in it.
        use rusqlite::config::DbConfig;
        incoming.set_db_config(DbConfig::SQLITE_DBCONFIG_DEFENSIVE, true)?;
        incoming.set_db_config(DbConfig::SQLITE_DBCONFIG_TRUSTED_SCHEMA, false)?;
        incoming.set_db_config(DbConfig::SQLITE_DBCONFIG_ENABLE_TRIGGER, false)?;
        incoming.set_db_config(DbConfig::SQLITE_DBCONFIG_ENABLE_VIEW, false)?;

        let result = (|| -> Result<(u64, u64)> {
            self.db.execute_batch("BEGIN IMMEDIATE;")?;
            let tables = [
                "chats",
                "messages",
                "names",
                "aliases",
                "contacts",
                "calls",
                "groups",
                "labels",
                "label_chats",
                "group_receipts",
                "gone_messages",
                "edit_ids",
                "poll_votes",
                "reactions",
                "member_labels",
                "favorite_stickers",
                "abouts",
                "chat_parents",
                "sticker_files",
                "chat_details",
            ];
            let mut added_messages: u64 = 0;
            let mut added_chats: u64 = 0;
            for table in tables {
                let main_cols = table_columns(&self.db, "main", table)?;
                let incoming_cols = table_columns(&incoming, "main", table)?;
                if main_cols.is_empty() || incoming_cols.is_empty() {
                    continue;
                }
                let common: Vec<&str> = main_cols
                    .iter()
                    .filter(|col| incoming_cols.iter().any(|inc| inc == *col))
                    .map(String::as_str)
                    .collect();
                if common.is_empty() {
                    continue;
                }
                let cols_sql = common
                    .iter()
                    .map(|c| format!("\"{c}\""))
                    .collect::<Vec<_>>()
                    .join(", ");
                let placeholders = (1..=common.len())
                    .map(|i| format!("?{i}"))
                    .collect::<Vec<_>>()
                    .join(", ");
                let select_sql = format!("SELECT {cols_sql} FROM \"{table}\"");
                let insert_sql = format!(
                    "INSERT OR IGNORE INTO \"{table}\" ({cols_sql}) VALUES ({placeholders})"
                );
                let mut select_stmt = incoming.prepare(&select_sql)?;
                let mut insert_stmt = self.db.prepare(&insert_sql)?;
                let mut rows = select_stmt.query([])?;
                let mut changed: u64 = 0;
                while let Some(row) = rows.next()? {
                    let mut values = Vec::with_capacity(common.len());
                    for (col, name) in common.iter().enumerate() {
                        let mut value = row.get::<_, rusqlite::types::Value>(col)?;
                        if matches!(
                            (table, *name),
                            ("messages", "media_path") | ("sticker_files", "path")
                        ) && let rusqlite::types::Value::Text(path) = &mut value
                            && !path.is_empty()
                            && !ours(path)
                        {
                            path.clear();
                        }
                        values.push(value);
                    }
                    changed +=
                        insert_stmt.execute(rusqlite::params_from_iter(values.iter()))? as u64;
                }
                if table == "messages" {
                    added_messages = changed;
                } else if table == "chats" {
                    added_chats = changed;
                }
            }
            // What their photos say, which needs no file to be found. A backup
            // from before 0.16.5 has none of it.
            if !table_columns(&incoming, "main", "picture_texts")?.is_empty() {
                let mut read = incoming.prepare(
                    "SELECT chat, id, text, run FROM picture_texts WHERE text IS NOT NULL",
                )?;
                let mut keep = self.db.prepare(
                    "INSERT INTO picture_texts (chat, id, ts, text, run)
                     SELECT chat, id, ts, ?3, ?4 FROM messages
                     WHERE chat = ?1 AND id = ?2 AND kind = 'image'
                     ON CONFLICT (chat, id) DO UPDATE SET text = excluded.text, run = excluded.run
                     WHERE text IS NULL",
                )?;
                let mut rows = read.query([])?;
                while let Some(row) = rows.next()? {
                    keep.execute(params![
                        row.get::<_, String>(0)?,
                        row.get::<_, String>(1)?,
                        row.get::<_, String>(2)?,
                        row.get::<_, String>(3)?,
                    ])?;
                }
            }
            // Deleted for everyone since the backup was made: as the line in
            // its place, not with its words again.
            self.db.execute(
                "UPDATE main.messages SET kind = 'revoked', caption = '', thumb = NULL,
                     media = NULL, proto = NULL, mentions = '', quote_id = '', quote_album = '',
                     quote_text = '', quote_kind = '', quote_thumb = NULL, file_name = '',
                     media_path = '', starred = 0, text = gone.text
                 FROM main.gone_messages AS gone
                 WHERE gone.chat = messages.chat AND gone.id = messages.id
                   AND gone.text IS NOT NULL AND messages.kind <> 'revoked'
                   AND (gone.sender = '' OR (gone.sender = messages.sender AND NOT messages.from_me))",
                [],
            )?;
            // Deleted for us since the backup was made (or in the backup): gone
            // again, not brought back from the snapshot.
            let removed_gone = self.db.execute(
                "DELETE FROM main.messages
                 WHERE EXISTS (
                     SELECT 1 FROM main.gone_messages AS gone
                     WHERE gone.chat = messages.chat AND gone.id = messages.id
                       AND gone.text IS NULL
                 )",
                [],
            )? as u64;
            added_messages = added_messages.saturating_sub(removed_gone);
            // Keep the newest timestamp per chat when a backup contains newer items.
            let _ = self.db.execute(
                "UPDATE main.chats
                 SET last_ts = MAX(
                     last_ts,
                     COALESCE((SELECT MAX(ts) FROM main.messages WHERE messages.chat = chats.id), 0)
                 )",
                [],
            );
            // Rebuild FTS5 index so all restored messages are immediately searchable.
            self.db.execute_batch(&index_anew())?;
            self.db.execute_batch("COMMIT;")?;
            if self.index_upto.replace(None).is_some() {
                self.pace_for_history(false);
            }
            Ok((added_messages, added_chats))
        })();

        if result.is_err() {
            let _ = self.db.execute_batch("ROLLBACK;");
        }
        result
    }
}

fn table_columns(db: &Connection, schema: &str, table: &str) -> Result<Vec<String>> {
    let mut stmt = db.prepare(&format!("PRAGMA \"{schema}\".table_info(\"{table}\")"))?;
    let rows = stmt.query_map([], |row| row.get::<_, String>(1))?;
    Ok(rows.filter_map(|r| r.ok()).collect())
}

#[derive(Debug, Clone)]
pub struct StoredMediaEntry {
    pub chat: String,
    pub id: String,
    pub kind: String,
    pub file_name: String,
    pub media_path: String,
    pub ts: i64,
    /// Of a locked chat.
    pub locked: bool,
}

/// When a message disappears: when WhatsApp said, else its time plus its
/// lifetime; 0 for a message that doesn't.
fn expiry(message: &Message) -> i64 {
    if message.expires_at > 0 {
        message.expires_at
    } else if message.expiration > 0 && message.ts > 0 {
        message.ts + i64::from(message.expiration)
    } else {
        0
    }
}

fn now() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|elapsed| elapsed.as_secs() as i64)
        .unwrap_or(0)
}

fn split_ids(ids: &str) -> Vec<String> {
    ids.split_whitespace().map(str::to_owned).collect()
}

/// The saved or group name, else the name the person chose, else the phone
/// number, else the bare id.
/// Which messages a tab of "Media, links and docs" holds.
fn attachment_filter(tab: &str) -> &'static str {
    match tab {
        "docs" => "kind = 'document'",
        "audio" => "kind = 'audio'",
        "export" => "kind IN ('image', 'video', 'ptv', 'document', 'audio')",
        "links" => {
            "(text LIKE '%http://%' OR text LIKE '%https://%' OR text LIKE '%www.%'
              OR caption LIKE '%http://%' OR caption LIKE '%https://%')"
        }
        // Video notes and GIFs stay in the chat, as on WhatsApp.
        _ => "kind IN ('image', 'video') AND gif = 0",
    }
}

/// One kind of a tab's: the photos or the videos of its media, or its
/// documents of one type, told by the end of their names, as their icons
/// are. Any other word is all of them.
fn attachment_kind(kind: &str) -> &'static str {
    match kind {
        "photo" => "kind = 'image'",
        "video" => "kind = 'video'",
        "pdf" => "file_name LIKE '%.pdf'",
        "word" => {
            "(file_name LIKE '%.doc' OR file_name LIKE '%.docx'
              OR file_name LIKE '%.rtf' OR file_name LIKE '%.odt')"
        }
        "excel" => {
            "(file_name LIKE '%.xls' OR file_name LIKE '%.xlsx' OR file_name LIKE '%.xlsm'
              OR file_name LIKE '%.csv' OR file_name LIKE '%.ods')"
        }
        _ => "1",
    }
}

pub fn display_name(id: &str, name: &str, push_name: &str) -> String {
    // A name that is only the id's own digits says nothing: a private id's
    // (@lid) kept as a chat's name read as a phone number.
    let user = id.split('@').next().unwrap_or_default();
    let says = |candidate: &str| !candidate.is_empty() && candidate.trim_start_matches('+') != user;
    if says(name) {
        return name.to_owned();
    }
    if says(push_name) {
        return push_name.to_owned();
    }
    match id.split_once('@') {
        Some((user, "s.whatsapp.net")) => format!("+{user}"),
        Some((user, _)) => user.to_owned(),
        None => id.to_owned(),
    }
}

/// Which side of a message a page of messages is from.
#[derive(Clone, Copy)]
enum Page {
    Before,
    After,
    /// The message itself and those after it.
    From,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn who_wrote_in_a_thread_is_told_newest_first() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        let say = |id: &str, ts: i64, sender: &str, from_me: bool, quote: &str| Message {
            id: id.into(),
            chat: chat.into(),
            sender: sender.into(),
            from_me,
            ts,
            kind: "text".into(),
            text: id.into(),
            quote_id: quote.into(),
            ..Message::default()
        };
        let (ali, bora) = ("2@s.whatsapp.net", "3@s.whatsapp.net");
        for message in [
            say("a", 1, ali, false, ""),
            say("b", 2, bora, false, "a"),
            say("c", 3, "", true, "a"),
            // An answer to an answer, and one more of somebody's.
            say("d", 4, ali, false, "b"),
            say("e", 5, "9@s.whatsapp.net", true, "a"),
            say("f", 6, bora, false, "d"),
        ] {
            store.add_message(&message).unwrap();
        }
        let summary = store.thread_summary(chat, "a", 100).unwrap();
        assert_eq!(summary.count, 5);
        assert_eq!(
            summary.people,
            [
                (bora.to_owned(), false),
                ("9@s.whatsapp.net".to_owned(), true),
                (ali.to_owned(), false),
            ]
        );
        assert_eq!(
            store.thread_summary(chat, "f", 100).unwrap(),
            ThreadSummary::default()
        );
    }

    #[test]
    fn a_thread_is_found_from_any_of_its_messages() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        let say = |id: &str, ts: i64, quote: &str| Message {
            id: id.into(),
            chat: chat.into(),
            sender: "2@s.whatsapp.net".into(),
            ts,
            kind: "text".into(),
            text: id.into(),
            quote_id: quote.into(),
            ..Message::default()
        };
        // a <- b <- d, a <- c; e stands alone; f answers one not kept.
        for message in [
            say("a", 1, ""),
            say("b", 2, "a"),
            say("c", 3, "a"),
            say("d", 4, "b"),
            say("e", 5, ""),
            say("f", 6, "gone"),
        ] {
            store.add_message(&message).unwrap();
        }
        let ids = |found: &[Message]| found.iter().map(|m| m.id.clone()).collect::<Vec<_>>();
        let (thread, partial) = store.thread(chat, "d", 100).unwrap();
        assert_eq!(ids(&thread), ["a", "b", "c", "d"]);
        assert!(!partial);
        assert_eq!(thread[0].replies, 2);
        assert_eq!(thread[1].replies, 1);
        // The whole thread under its first message: three, d the newest.
        let summary = store.thread_summary(chat, "a", 100).unwrap();
        assert_eq!(summary.count, 3);
        assert_eq!(summary.people, [("2@s.whatsapp.net".to_owned(), false)]);
        assert!(store.has_message(chat, "a"));
        assert!(!store.has_message(chat, "gone"));
        let (alone, _) = store.thread(chat, "e", 100).unwrap();
        assert_eq!(ids(&alone), ["e"]);
        let (orphan, partial) = store.thread(chat, "f", 100).unwrap();
        assert_eq!(ids(&orphan), ["f"]);
        assert!(partial);
        assert!(store.thread(chat, "nope", 100).unwrap().0.is_empty());
    }

    /// A photo whose file is here (`path`), or not.
    fn photo(chat: &str, id: &str, ts: i64, path: &str) -> Message {
        Message {
            kind: "image".into(),
            media_path: path.into(),
            ..message(chat, id, ts, "")
        }
    }

    #[test]
    fn photos_wait_to_be_read_and_what_they_say_goes_with_them() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "905551112233@s.whatsapp.net";
        let waiting = |store: &Store| -> Vec<String> {
            let all = store.pictures_to_read(10).unwrap();
            all.into_iter().map(|(_, id, _)| id).collect()
        };
        let texts = |store: &Store| -> i64 {
            let count = "SELECT count(*) FROM picture_texts";
            store.db.query_row(count, [], |row| row.get(0)).unwrap()
        };
        for (id, ts) in [("a", 10), ("b", 20), ("c", 30), ("d", 40), ("e", 50)] {
            store.add_message(&photo(chat, id, ts, "/m/x.jpg")).unwrap();
        }
        store.add_message(&photo(chat, "far", 60, "")).unwrap();
        for kind in ["view_once", "video"] {
            let other = Message {
                kind: kind.into(),
                ..photo(chat, kind, 70, "/m/y")
            };
            store.add_message(&other).unwrap();
        }
        assert_eq!(waiting(&store), ["e", "d", "c", "b", "a"]);
        assert_eq!(
            store.pictures_to_read(1).unwrap(),
            [(chat.to_owned(), "e".to_owned(), "/m/x.jpg".to_owned())]
        );

        // Read, with words or without: not again.
        store.set_picture_text(chat, "e", "Toplam 150,00").unwrap();
        store.set_picture_text(chat, "d", ".. |\n").unwrap();
        assert_eq!(waiting(&store), ["c", "b", "a"]);
        // Its file comes later, or goes before it was read.
        let set = |id: &str, path: &str| {
            let sql = "UPDATE messages SET media_path = ?2 WHERE id = ?1";
            store.db.execute(sql, params![id, path]).unwrap();
        };
        set("far", "/m/z.jpg");
        set("c", "");
        assert_eq!(waiting(&store), ["far", "b", "a"]);
        // One that was read is known still, though its file went.
        set("e", "");
        set("e", "/m/x.jpg");
        assert_eq!(waiting(&store), ["far", "b", "a"]);

        // Deleted here; for everyone; and of another chat now.
        store.set_picture_text(chat, "a", "Fatura no 77").unwrap();
        store.set_picture_text(chat, "b", "Kargo 1234").unwrap();
        store.delete_message(chat, "a").unwrap();
        let revoke = "UPDATE messages SET kind = 'revoked', media_path = '' WHERE id = 'b'";
        store.db.execute_batch(revoke).unwrap();
        let says = |store: &Store, words: &str| {
            let filter = SearchFilter::default();
            store
                .pictures_saying(words, None, filter, 10)
                .unwrap()
                .len()
        };
        assert_eq!((says(&store, "fatura"), says(&store, "kargo")), (0, 0));
        store
            .merge_chat(chat, "905551112244@s.whatsapp.net")
            .unwrap();
        assert_eq!(says(&store, "toplam"), 1);
        assert_eq!(texts(&store), 3);
        store
            .db
            .execute_batch(
                "INSERT INTO picture_texts_fts(picture_texts_fts, rank)
                 VALUES ('integrity-check', 1);",
            )
            .unwrap();
        store.clear().unwrap();
        assert_eq!(texts(&store), 0);
    }

    #[test]
    fn a_photo_is_found_by_what_it_says() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (one, other) = ("905551112233@s.whatsapp.net", "1@g.us");
        store.touch_chat(one, Some("One"), 10, 0).unwrap();
        store.touch_chat(other, Some("Group"), 20, 0).unwrap();
        store.add_message(&photo(one, "a", 10, "/m/a.jpg")).unwrap();
        store
            .add_message(&photo(other, "b", 20, "/m/b.jpg"))
            .unwrap();
        let receipt = "İŞLEM DEKONTU\nIBAN TR12 0006 4000 0011 2345 6789 01\nTutar: 1.250,00 TL";
        store.set_picture_text(one, "a", receipt).unwrap();
        store.set_picture_text(other, "b", "Görüşürüz").unwrap();
        let found = |words: &str, chat: Option<&str>, filter: SearchFilter<'_>| {
            let all = store.pictures_saying(words, chat, filter, 10).unwrap();
            let each = all.into_iter().map(|hit| (hit.1, hit.5));
            each.collect::<Vec<_>>()
        };
        let all = SearchFilter::default();
        let is = |id: &str, line: &str| vec![(id.to_owned(), line.to_owned())];
        assert_eq!(found("dekont", None, all), is("a", "İŞLEM DEKONTU"));
        assert_eq!(found("gorusuruz", None, all), is("b", "Görüşürüz"));
        assert_eq!(found("1.250", None, all), is("a", "Tutar: 1.250,00 TL"));
        // However the number is written, there or in the search.
        let number = "TR120006400000112345678901";
        assert_eq!(found("tr1200064", None, all), is("a", number));
        assert_eq!(found("TR12 0006 4000", None, all).len(), 1);
        assert_eq!(found("TR 12 00 06 40 00", None, all).len(), 1);
        // Two letters, another chat, other kinds, other days.
        assert!(found("tr", None, all).is_empty());
        assert!(found("dekont", Some(other), all).is_empty());
        for (kind, here) in [("photo", 1), ("media", 1), ("video", 0), ("link", 0)] {
            let kind = SearchFilter {
                kind: Some(kind),
                ..all
            };
            assert_eq!(found("dekont", None, kind).len(), here);
        }
        let later = SearchFilter {
            from_ts: Some(11),
            ..all
        };
        assert!(found("dekont", None, later).is_empty());
        // A locked chat's only when Locked chats is open, or in the chat itself.
        let lock = "UPDATE chats SET locked = 1 WHERE id = ?1";
        store.db.execute(lock, [one]).unwrap();
        assert!(found("dekont", None, all).is_empty());
        assert_eq!(found("dekont", Some(one), all).len(), 1);
        let open = SearchFilter {
            locked: true,
            ..all
        };
        assert_eq!(found("dekont", None, open).len(), 1);
    }

    #[test]
    fn iban_finds_the_numbers_themselves() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (one, other) = ("905551112233@s.whatsapp.net", "1@g.us");
        for chat in [one, other] {
            store.touch_chat(chat, Some("Chat"), 10, 0).unwrap();
        }
        let long = "Ada Deniz\nTR33 0006 1005 1978 6457 8413 26 Ziraat\nsağ ol";
        for (chat, id, ts, text) in [
            (one, "word", 10, "iban atar mısın"),
            (one, "number", 20, long),
            (other, "german", 30, "DE89370400440532013000"),
            (one, "wrong", 40, "TR33 0006 1005 1978 6457 8413 27"),
            (one, "talk", 50, "de no tr 5 at 10"),
        ] {
            store.add_message(&message(chat, id, ts, text)).unwrap();
        }
        let caption = Message {
            caption: "tr330006100519786457841326".into(),
            ..photo(other, "under", 60, "")
        };
        store.add_message(&caption).unwrap();
        store
            .add_message(&photo(one, "slip", 70, "/m/a.jpg"))
            .unwrap();
        let slip = "ALICI IBAN\nTR33 OOO6 1005 1978\n6457 8413 26\nRef 1234 5678 90";
        store.set_picture_text(one, "slip", slip).unwrap();

        let found = |chat: Option<&str>, filter: SearchFilter<'_>| {
            let all = store.messages_with_ibans(chat, filter, 10).unwrap();
            let each = all.into_iter().map(|hit| (hit.1, hit.5));
            each.collect::<Vec<_>>()
        };
        let is = |id: &str, line: &str| (id.to_owned(), line.to_owned());
        let all = SearchFilter::default();
        assert_eq!(
            found(None, all),
            [
                is("under", "IBAN tr330006100519786457841326"),
                is("german", "IBAN DE89370400440532013000"),
                is("number", "IBAN TR33 0006 1005 1978 6457 8413 26 Ziraat"),
            ]
        );
        assert_eq!(found(Some(one), all).len(), 1);
        let photos = SearchFilter {
            kind: Some("photo"),
            ..all
        };
        assert_eq!(found(None, photos).len(), 1);
        let lock = "UPDATE chats SET locked = 1 WHERE id = ?1";
        store.db.execute(lock, [other]).unwrap();
        assert_eq!(found(None, all).len(), 1);

        // In a photo, by its own digits, though some were taken for letters.
        let slips = |words: &str| {
            let all = store.pictures_saying(words, None, all, 10).unwrap();
            all.into_iter().map(|hit| hit.5).collect::<Vec<_>>()
        };
        assert_eq!(slips("iban"), ["IBAN TR330006100519786457841326"]);
        assert_eq!(slips("TR330006").len(), 1);
        assert_eq!(slips("1234567890"), ["1234567890"]);
    }

    #[test]
    fn a_search_is_for_one_thing_alone() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (one, other) = ("1@g.us", "2@g.us");
        let number = "TR33 0006 1005 1978 6457 8413 26";
        for (chat, id, ts, text) in [
            (one, "number", 10, format!("Kira için\n{number}")),
            (
                one,
                "mail",
                20,
                "Dekontu ali@ornek.example adresine at".into(),
            ),
            (one, "at", 30, "@905551112233 hesap ne oldu".into()),
            (
                one,
                "map",
                40,
                "https://maps.app.goo.gl/AbC123 kapısı".into(),
            ),
            (one, "plain", 50, "harita bende".into()),
            (
                other,
                "far",
                60,
                format!("harita {number} veli@ornek.example"),
            ),
        ] {
            store.add_message(&message(chat, id, ts, &text)).unwrap();
        }
        let us = Message {
            mentions: vec!["777@lid".into()],
            ..message(one, "us", 70, "@777 haritayı getir")
        };
        store.add_message(&us).unwrap();
        let place = Message {
            kind: "location".into(),
            caption: "Kuzey durağı\nGöl Caddesi 12".into(),
            file_name: "41.01,28.97".into(),
            ..message(one, "place", 80, "")
        };
        store.add_message(&place).unwrap();
        let card = Message {
            kind: "contact".into(),
            caption: format!("BEGIN:VCARD\nEMAIL:ali@ornek.example\nNOTE:{number}"),
            ..message(one, "card", 90, "Ali")
        };
        store.add_message(&card).unwrap();
        for (id, ts, caption, read) in [
            ("slip", 100, "", "ALICI\nTR33 OOO6 1005 1978\n6457 8413 26"),
            ("flyer", 110, "afiş", "Bilgi: kulup@ornek.example"),
        ] {
            let photo = Message {
                caption: caption.into(),
                ..photo(one, id, ts, "/m/a.jpg")
            };
            store.add_message(&photo).unwrap();
            store.set_picture_text(one, id, read).unwrap();
        }
        store.set_starred(one, "plain", true).unwrap();
        store.set_starred(other, "far", true).unwrap();

        let found = |only, query: &str, chat: Option<&str>, kind: Option<&str>| {
            let rows = store.rows_with(only, chat, |id| id == "777@lid").unwrap();
            let among = serde_json::to_string(&rows).unwrap();
            let filter = SearchFilter {
                only: Some(only),
                among: Some(&among),
                kind,
                ..SearchFilter::default()
            };
            let named = |text: &str, _: &[String]| text.to_owned();
            let words = store.search_filtered(query, chat, filter, 20, named);
            let photos = store.pictures_saying(query, chat, filter, 20);
            let all = words.unwrap().into_iter().chain(photos.unwrap());
            all.map(|hit| hit.1).collect::<Vec<_>>()
        };
        let here = Some(one);
        for behind in [false, true] {
            if behind {
                store.let_index_wait().unwrap();
            }
            assert_eq!(found(Only::Starred, "", here, None), ["plain"]);
            assert_eq!(found(Only::Starred, "", None, None), ["far", "plain"]);
            assert_eq!(found(Only::Iban, "", here, None), ["slip", "number"]);
            assert_eq!(found(Only::Iban, "kira", here, None), ["number"]);
            assert_eq!(found(Only::Iban, "alıcı", here, None), ["slip"]);
            assert_eq!(found(Only::Iban, "", here, Some("media")), ["slip"]);
            assert_eq!(found(Only::Email, "", here, None), ["flyer", "mail"]);
            assert_eq!(found(Only::Email, "afis", here, None), ["flyer"]);
            assert_eq!(found(Only::Email, "harita", here, None), [""; 0]);
            assert_eq!(found(Only::Mentions, "", here, None), ["us"]);
            assert_eq!(found(Only::Mentions, "", Some(other), None), [""; 0]);
            // The index has the links.
            let links: &[&str] = if behind {
                &["place"]
            } else {
                &["place", "map"]
            };
            assert_eq!(found(Only::Location, "", here, None), links);
            assert_eq!(found(Only::Location, "kuzey", here, None), ["place"]);
        }

        let places = [(one, "slip"), (one, "number"), (one, "plain")];
        let things = store.things_of(&places, Only::Iban).unwrap();
        let says = |at: usize| (things[at].0.rest.as_str(), things[at].1);
        assert_eq!(things[0].0.list, ["TR330006100519786457841326"]);
        assert_eq!(things[0].0.list, things[1].0.list);
        assert_eq!((says(0), says(1)), (("ALICI", true), ("Kira için", false)));
        assert!(things[2].0.list.is_empty());
        let things = store.things_of(&[(one, "flyer")], Only::Email).unwrap();
        assert_eq!(things[0].0.list, ["kulup@ornek.example"]);
        assert_eq!((things[0].0.rest.as_str(), things[0].1), ("afiş", true));

        // A voice message has a star, and none of the others.
        let voice = Message {
            kind: "audio".into(),
            starred: true,
            ..message(one, "voice", 120, "")
        };
        store.add_message(&voice).unwrap();
        let spoken = [(one.to_owned(), "voice".to_owned())];
        for (only, much) in [(Only::Starred, 1), (Only::Mentions, 0), (Only::Iban, 0)] {
            let rows = store.rows_with(only, here, |_| true).unwrap();
            let among = serde_json::to_string(&rows).unwrap();
            let filter = SearchFilter {
                only: Some(only),
                among: Some(&among),
                ..SearchFilter::default()
            };
            let found = store.voice_messages(&spoken, here, filter).unwrap();
            assert_eq!(found.len(), much, "{only:?}");
        }
    }

    #[test]
    fn a_backup_has_what_the_photos_say() {
        let chat = "905551112233@s.whatsapp.net";
        let plain = backed_up("photo_texts", |source| {
            for id in ["a", "b"] {
                source
                    .add_message(&photo(chat, id, 10, "/m/a.jpg"))
                    .unwrap();
            }
            source.set_picture_text(chat, "a", "Fatura no 77").unwrap();
        });
        let mut here = Store::open(Path::new(":memory:")).unwrap();
        here.import_snapshot(&plain, &|_| true).unwrap();
        let filter = SearchFilter::default();
        assert_eq!(
            here.pictures_saying("fatura", None, filter, 9)
                .unwrap()
                .len(),
            1
        );
        // The one that wasn't read there is, here.
        let waiting = here.pictures_to_read(9).unwrap();
        assert_eq!(waiting.len(), 1);
        assert_eq!(waiting[0].1, "b");
    }

    #[test]
    fn a_deleted_contacts_name_is_shown_nowhere() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (person, lid) = ("905551112233@s.whatsapp.net", "100000000000123@lid");
        store.set_alias(lid, person).unwrap();
        store
            .touch_chat(person, Some("From the history"), 10, 0)
            .unwrap();
        for id in [person, lid] {
            store.set_contact(id, Some("Saved")).unwrap();
        }
        assert_eq!(store.chat_name(person), "Saved");

        assert!(store.set_contact(person, None).unwrap());
        assert_eq!(store.contact(lid), None);
        assert_eq!(store.chat_name(person), "+905551112233");
        // What they call themselves is theirs.
        store.set_name(person, "Theirs").unwrap();
        assert_eq!(store.chat_name(person), "Theirs");
        assert!(!store.set_contact(person, None).unwrap());
    }

    #[test]
    fn display_name_skips_a_name_that_is_only_the_id() {
        let lid = "100000000000123@lid";
        assert_eq!(display_name(lid, "100000000000123", "@someone"), "@someone");
        assert_eq!(display_name(lid, "", "Ayşe"), "Ayşe");
        assert_eq!(
            display_name("905551112233@s.whatsapp.net", "", ""),
            "+905551112233"
        );
        assert_eq!(
            display_name("905551112233@s.whatsapp.net", "Ali", ""),
            "Ali"
        );
    }

    fn message(chat: &str, id: &str, ts: i64, text: &str) -> Message {
        Message {
            kind: "text".into(),
            id: id.into(),
            chat: chat.into(),
            sender: String::new(),
            sender_name: String::new(),
            from_me: false,
            ts,
            text: text.into(),
            ..Message::default()
        }
    }

    #[test]
    fn a_chat_deleted_on_the_phone_keeps_only_what_came_after() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("gone@g.us", Some("Gone"), 10, 0).unwrap();
        store
            .add_message(&message("gone@g.us", "a", 5, "old"))
            .unwrap();
        store
            .add_message(&message("gone@g.us", "b", 10, "older still"))
            .unwrap();
        store.touch_chat("kept@g.us", Some("Kept"), 30, 0).unwrap();
        store
            .add_message(&message("kept@g.us", "a", 5, "old"))
            .unwrap();
        store
            .add_message(&message("kept@g.us", "b", 30, "new"))
            .unwrap();
        store.delete_chat_through("gone@g.us", Some(10)).unwrap();
        store.delete_chat_through("kept@g.us", Some(10)).unwrap();
        assert!(store.messages("gone@g.us", 10).unwrap().is_empty());
        let kept = store.messages("kept@g.us", 10).unwrap();
        assert_eq!(kept.len(), 1);
        assert_eq!(kept[0].text, "new");
    }

    #[test]
    fn a_creation_before_our_joining_is_not_ours() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let system = |chat: &str, id: &str, ts: i64, text: &str| {
            let mut notice = message(chat, id, ts, text);
            notice.kind = "system".into();
            notice
        };
        // Joined later: the creation wasn't ours.
        store
            .add_message(&system(
                "joined@g.us",
                "c",
                1,
                "You created group \"Maths\"",
            ))
            .unwrap();
        store
            .add_message(&system(
                "joined@g.us",
                "j",
                5,
                "You joined from the community",
            ))
            .unwrap();
        // Added later, among others: not ours either.
        store
            .add_message(&system(
                "added@g.us",
                "c",
                1,
                "You created group \"Physics\"",
            ))
            .unwrap();
        store
            .add_message(&system(
                "added@g.us",
                "a",
                5,
                "Ayşe added Ali, You and Veli",
            ))
            .unwrap();
        // Ours, with others joining after: it stays.
        store
            .add_message(&system(
                "ours@g.us",
                "c",
                1,
                "You created group \"Friends\"",
            ))
            .unwrap();
        store
            .add_message(&system("ours@g.us", "j", 5, "Ali joined"))
            .unwrap();
        assert_eq!(store.drop_false_creations().unwrap(), 2);
        assert_eq!(store.messages("joined@g.us", 10).unwrap().len(), 1);
        assert_eq!(store.messages("added@g.us", 10).unwrap().len(), 1);
        assert_eq!(store.messages("ours@g.us", 10).unwrap().len(), 2);
    }

    #[test]
    fn a_message_replaces_its_waiting_placeholder() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut waiting = message("c@g.us", "a", 1, "Waiting for this message.");
        waiting.kind = "waiting".into();
        assert!(store.add_message(&waiting).unwrap());
        // The placeholder again changes nothing; the message replaces it.
        assert!(!store.add_message(&waiting).unwrap());
        assert!(
            store
                .add_message(&message("c@g.us", "a", 1, "hello"))
                .unwrap()
        );
        let kept = store.messages("c@g.us", 10).unwrap();
        assert_eq!(kept.len(), 1);
        assert_eq!(
            (kept[0].kind.as_str(), kept[0].text.as_str()),
            ("text", "hello")
        );
    }

    #[test]
    fn old_view_once_rows_become_view_once_messages() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut photo = message("c@s.whatsapp.net", "a", 1, "");
        photo.kind = "image".into();
        photo.media = vec![1];
        let mut video = message("c@s.whatsapp.net", "b", 2, "");
        video.kind = "video".into();
        video.media = vec![2];
        store.add_message(&photo).unwrap();
        store.add_message(&video).unwrap();
        let changed = store
            .reclassify_view_once("View once message", |_, _, media| media == [2])
            .unwrap();
        assert_eq!(changed, 1);
        let kinds: Vec<String> = store
            .messages("c@s.whatsapp.net", 10)
            .unwrap()
            .into_iter()
            .map(|message| message.kind)
            .collect();
        assert_eq!(kinds, ["image", "view_once"]);
    }

    #[test]
    fn revoked_messages_lose_their_content_and_pins_expire() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "2@g.us";
        store.touch_chat(chat, None, 3, 0).unwrap();
        for (id, ts) in [("a", 1), ("b", 2), ("c", 3)] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: "image".to_owned(),
                caption: "hi".to_owned(),
                media: vec![1],
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        assert!(store.revoke(chat, "b", "deleted").unwrap());
        assert!(!store.revoke(chat, "b", "deleted").unwrap());
        let b = store.message(chat, "b").unwrap();
        assert_eq!(
            (b.kind.as_str(), b.text.as_str(), b.caption.as_str()),
            ("revoked", "deleted", "")
        );
        assert!(store.media(chat, "b").unwrap().is_none());
        assert_eq!(store.message(chat, "c").unwrap().id, "c");

        store.set_pinned_message(chat, "a", now() + 60).unwrap();
        assert_eq!(store.pinned_message(chat).as_deref(), Some("a"));
        store.set_pinned_message(chat, "a", now() - 1).unwrap();
        assert_eq!(store.pinned_message(chat), None);

        store.delete_message(chat, "a").unwrap();
        assert!(store.message(chat, "a").is_none());
    }

    #[test]
    fn a_message_deleted_before_it_comes_stays_deleted() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        let message = |id: &str| Message {
            id: id.into(),
            chat: chat.into(),
            sender: "5@s.whatsapp.net".into(),
            ts: 10,
            text: "free money".into(),
            caption: "look".into(),
            ..Message::default()
        };
        // Deleted for us (on the phone) before it came: not kept.
        store.mark_gone(chat, "a", None, "").unwrap();
        assert!(!store.add_message(&message("a")).unwrap());
        assert!(store.message(chat, "a").is_none());
        // Deleted for everyone before it came: kept as the line in its place.
        store
            .mark_gone(
                chat,
                "b",
                Some("This message was deleted"),
                "5@s.whatsapp.net",
            )
            .unwrap();
        assert!(store.add_message(&message("b")).unwrap());
        let b = store.message(chat, "b").unwrap();
        assert_eq!(
            (
                b.kind.as_str(),
                b.text.as_str(),
                b.caption.as_str(),
                b.sender.as_str()
            ),
            (
                "revoked",
                "This message was deleted",
                "",
                "5@s.whatsapp.net"
            )
        );
        // Others come as they are, and so does one somebody else said to be
        // deleted.
        store
            .mark_gone(
                chat,
                "c",
                Some("This message was deleted"),
                "6@s.whatsapp.net",
            )
            .unwrap();
        assert!(store.add_message(&message("c")).unwrap());
        assert_eq!(store.message(chat, "c").unwrap().text, "free money");
        // Deleting reports whether it was here.
        assert!(store.delete_message(chat, "c").unwrap());
        assert!(!store.delete_message(chat, "c").unwrap());
    }

    #[test]
    fn receipts_under_a_private_id_move_to_the_number() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        store.add_group_receipt(chat, "m", "9@lid", 3, 50).unwrap();
        store
            .add_group_receipt(chat, "m", "5@s.whatsapp.net", 2, 40)
            .unwrap();
        store.merge_receipts("9@lid", "5@s.whatsapp.net").unwrap();
        let receipts = store.receipts(chat, "m").unwrap();
        assert_eq!(receipts.len(), 1);
        assert_eq!(receipts[0].id, "5@s.whatsapp.net");
        assert_eq!(
            (
                receipts[0].status,
                receipts[0].delivered_at,
                receipts[0].read_at
            ),
            (3, 40, 50)
        );
    }

    #[test]
    fn direct_chat_receipts_follow_the_chat_to_the_number() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (lid, pn) = ("9@lid", "5@s.whatsapp.net");
        // A 1:1 receipt filed before the number was known: chat and
        // participant are both the private id.
        store.add_group_receipt(lid, "m", lid, 3, 50).unwrap();
        store.mark_played(lid, "v", lid, 80).unwrap();
        // The same order as learning the alias: chat first, then receipts.
        store.merge_chat(lid, pn).unwrap();
        store.merge_receipts(lid, pn).unwrap();
        assert!(store.receipts(lid, "m").unwrap().is_empty());
        let receipts = store.receipts(pn, "m").unwrap();
        assert_eq!(receipts.len(), 1);
        assert_eq!(receipts[0].id, pn);
        assert_eq!((receipts[0].status, receipts[0].read_at), (3, 50));
        let played = store.receipts(pn, "v").unwrap();
        assert_eq!(played.len(), 1);
        assert_eq!(played[0].played_at, 80);
    }

    #[test]
    fn a_voice_message_listened_to_stays_heard() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "5@s.whatsapp.net";
        let voice = |id: &str, heard: bool| Message {
            id: id.into(),
            chat: chat.into(),
            sender: chat.into(),
            ts: 10,
            kind: "audio".into(),
            heard,
            ..Message::default()
        };
        store.add_message(&voice("a", false)).unwrap();
        // Played on the phone before the history came.
        store.add_message(&voice("b", true)).unwrap();
        let ids = vec!["a".to_owned(), "b".to_owned(), "gone".to_owned()];
        // Only the one not marked before is said again.
        assert_eq!(store.set_heard(chat, &ids).unwrap(), vec!["a".to_owned()]);
        assert!(store.set_heard(chat, &ids).unwrap().is_empty());
        let shown = store.messages(chat, 10).unwrap();
        assert!(shown.iter().all(|message| message.heard));
        let json = serde_json::to_value(&shown[0]).unwrap();
        assert_eq!(json["heard"], true);
        // Not sent at all while unheard.
        let json = serde_json::to_value(voice("c", false)).unwrap();
        assert!(json.get("heard").is_none());
    }

    #[test]
    fn the_minute_check_for_disappearing_messages_reads_only_those() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        // Each minute's check used to read the whole archive: after a sleep,
        // dozens of them in a row held up the messages that had come.
        let plan: Vec<String> = store
            .db
            .prepare(
                "EXPLAIN QUERY PLAN SELECT chat, id, media_path FROM messages
                 WHERE expires_at > 0 AND expires_at <= ?1 AND kept = 0",
            )
            .unwrap()
            .query_map([100], |row| row.get::<_, String>(3))
            .unwrap()
            .collect::<rusqlite::Result<_>>()
            .unwrap();
        assert!(
            plan.iter().any(|step| step.contains("messages_expiring")),
            "{plan:?}"
        );
    }

    #[test]
    fn the_time_away_is_counted_for_catching_up() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        assert!(store.is_empty());
        let chat = "5@s.whatsapp.net";
        let message = |id: &str, ts: i64, kind: &str| Message {
            id: id.into(),
            chat: chat.into(),
            sender: chat.into(),
            ts,
            kind: kind.into(),
            from_me: id == "c",
            ..Message::default()
        };
        store.add_message(&message("a", 50, "text")).unwrap();
        store.add_message(&message("note", 100, "system")).unwrap();
        store.add_message(&message("b", 110, "text")).unwrap();
        store.add_message(&message("c", 120, "text")).unwrap();
        store.add_message(&message("new", 200, "text")).unwrap();
        assert!(!store.is_empty());
        // Away from 100 on: the oldest real message since, and how many
        // came before the one that started the catching up.
        assert_eq!(
            store.since(chat, 100, 200),
            (Some(("b".to_owned(), false, 110)), 3)
        );
        assert_eq!(
            store.since(chat, 115, 200),
            (Some(("c".to_owned(), true, 120)), 1)
        );
        assert_eq!(store.since(chat, 300, 400), (None, 0));
        // A message at `before` is not returned as `oldest`.
        assert_eq!(store.since(chat, 200, 200), (None, 0));
    }

    #[test]
    fn clear_wipes_star_marks_and_gone_messages() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        store.mark_star(chat, "m1", true).unwrap();
        store.mark_gone(chat, "m2", None, "").unwrap();
        store.clear().unwrap();
        // After logout/clear, a newly added message is neither pre-starred nor blocked as gone.
        let m1 = Message {
            id: "m1".into(),
            chat: chat.into(),
            sender: chat.into(),
            ts: 10,
            kind: "text".into(),
            text: "hi".into(),
            ..Message::default()
        };
        let m2 = Message {
            id: "m2".into(),
            ..m1.clone()
        };
        assert!(store.add_message(&m1).unwrap());
        assert!(store.add_message(&m2).unwrap());
        let saved = store.messages(chat, 10).unwrap();
        assert_eq!(saved.len(), 2);
        assert!(!saved.iter().find(|m| m.id == "m1").unwrap().starred);
    }

    #[test]
    fn merge_receipts_preserves_played_at() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        store.mark_played(chat, "v", "9@lid", 80).unwrap();
        store
            .add_group_receipt(chat, "v", "5@s.whatsapp.net", 2, 40)
            .unwrap();
        store.merge_receipts("9@lid", "5@s.whatsapp.net").unwrap();
        let receipts = store.receipts(chat, "v").unwrap();
        assert_eq!(receipts.len(), 1);
        assert_eq!(
            (
                receipts[0].status,
                receipts[0].delivered_at,
                receipts[0].read_at,
                receipts[0].played_at,
            ),
            (3, 40, 80, 80)
        );
    }

    #[test]
    fn is_from_other_allows_prearrived_receipts_but_rejects_incoming() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        // Unknown message (not archived yet): not known to be from another person.
        assert!(!store.is_from_other(chat, "m_mine"));
        assert!(!store.is_mine(chat, "m_mine"));
        // Pre-arrived receipts can be recorded before the message itself arrives.
        store
            .add_group_receipt(chat, "m_mine", "a@s.whatsapp.net", 3, 100)
            .unwrap();
        store
            .add_group_receipt(chat, "m_mine", "b@s.whatsapp.net", 3, 105)
            .unwrap();
        // Once our own message arrives, is_mine is true and is_from_other stays false.
        store
            .add_message(&Message {
                id: "m_mine".into(),
                chat: chat.into(),
                from_me: true,
                ts: 90,
                status: 1,
                ..Message::default()
            })
            .unwrap();
        assert!(store.is_mine(chat, "m_mine"));
        assert!(!store.is_from_other(chat, "m_mine"));
        assert_eq!(store.group_receipt_counts(chat, "m_mine").unwrap(), (2, 2));

        // An incoming message from someone else IS rejected by is_from_other.
        store
            .add_message(&Message {
                id: "m_other".into(),
                chat: chat.into(),
                from_me: false,
                sender: "a@s.whatsapp.net".into(),
                ts: 110,
                ..Message::default()
            })
            .unwrap();
        assert!(!store.is_mine(chat, "m_other"));
        assert!(store.is_from_other(chat, "m_other"));
    }

    #[test]
    fn groups_and_archived_chats_are_listed_without_messages() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("1@g.us", Some("Run club"), 50, 0).unwrap();
        store.set_archived("1@g.us", true).unwrap();
        store.touch_chat("2@s.whatsapp.net", None, 60, 0).unwrap();
        // Known only from an archive change, with no time: not a chat yet.
        store.set_archived("3@s.whatsapp.net", true).unwrap();
        let ids: Vec<String> = store
            .chats()
            .unwrap()
            .into_iter()
            .map(|chat| chat.id)
            .collect();
        assert_eq!(ids, ["1@g.us"]);
    }

    #[test]
    fn merging_a_chat_keeps_its_archive_mute_and_pin() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (lid, pn) = ("5@lid", "1@s.whatsapp.net");
        store.touch_chat(pn, None, 10, 0).unwrap();
        store.touch_chat(lid, None, 5, 0).unwrap();
        store.set_archived(lid, true).unwrap();
        store.set_muted_until(lid, -1).unwrap();
        store.set_pinned(lid, 7).unwrap();
        store.merge_chat(lid, pn).unwrap();
        assert_eq!(store.chat_flags(pn), (true, true));
        let pinned: i64 = store
            .db
            .query_row("SELECT pinned FROM chats WHERE id = ?1", [pn], |row| {
                row.get(0)
            })
            .unwrap();
        assert_eq!(pinned, 7);
    }

    #[test]
    fn attachments_by_tab_newest_first_and_paged() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        for (id, kind, text, ts, gif) in [
            ("a", "image", "", 1, false),
            ("b", "video", "", 2, false),
            ("g", "video", "", 2, true),
            ("n", "ptv", "", 2, false),
            ("c", "document", "", 3, false),
            ("d", "text", "see https://example.com", 4, false),
            ("e", "text", "hello", 5, false),
            ("f", "image", "", 6, false),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: kind.to_owned(),
                text: text.to_owned(),
                gif,
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let ids = |items: Vec<Message>| items.into_iter().map(|m| m.id).collect::<Vec<_>>();
        assert_eq!(
            ids(store.attachments(chat, "media", None, 10).unwrap()),
            ["f", "b", "a"]
        );
        assert_eq!(
            ids(store.attachments(chat, "viewer", None, 10).unwrap()),
            ["f", "b", "a"]
        );
        assert_eq!(
            ids(store.attachments(chat, "media", Some((6, "")), 1).unwrap()),
            ["b"]
        );
        assert_eq!(
            ids(store.attachments(chat, "docs", None, 10).unwrap()),
            ["c"]
        );
        assert_eq!(
            ids(store.attachments(chat, "links", None, 10).unwrap()),
            ["d"]
        );
        assert_eq!(store.attachment_counts(chat), (3, 1, 1));
    }

    #[test]
    fn a_chats_attachments_are_counted_from_indexes() {
        // A large group's info opens without reading all its messages.
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (tab, index) in [
            ("media", "messages_by_chat_kind"),
            ("docs", "messages_by_chat_kind"),
            ("links", "messages_with_links"),
        ] {
            let plan: Vec<String> = store
                .db
                .prepare(&format!(
                    "EXPLAIN QUERY PLAN SELECT COUNT(*) FROM messages WHERE chat = ?1 AND {}",
                    attachment_filter(tab)
                ))
                .unwrap()
                .query_map(["1@g.us"], |row| row.get(3))
                .unwrap()
                .collect::<rusqlite::Result<_>>()
                .unwrap();
            assert!(
                plan.iter().any(|step| step.contains(index)),
                "{tab}: {plan:?}"
            );
        }
    }

    #[test]
    fn contacts_by_name_and_starred_newest_first() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.set_contact("2@s.whatsapp.net", Some("bora")).unwrap();
        store.set_contact("1@s.whatsapp.net", Some("Ali")).unwrap();
        store.set_contact("9@lid", Some("Ali")).unwrap();
        let names: Vec<String> = store.contacts().unwrap().into_iter().map(|c| c.1).collect();
        assert_eq!(names, ["Ali", "bora"]);
        for (id, ts) in [("a", 1), ("b", 2)] {
            let message = Message {
                id: id.to_owned(),
                chat: "1@s.whatsapp.net".to_owned(),
                ts,
                kind: "text".to_owned(),
                text: format!("t{id}"),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
            store.set_starred("1@s.whatsapp.net", id, true).unwrap();
        }
        let starred: Vec<String> = store
            .starred("", 10, false)
            .unwrap()
            .into_iter()
            .map(|message| message.text)
            .collect();
        assert_eq!(starred, ["tb", "ta"]);
    }

    #[test]
    fn stars_one_chat_or_every_chat() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (chat, id, ts) in [
            ("1@s.whatsapp.net", "a", 1),
            ("2@g.us", "b", 2),
            ("2@g.us", "c", 3),
        ] {
            store
                .add_message(&Message {
                    id: id.to_owned(),
                    chat: chat.to_owned(),
                    ts,
                    kind: "text".to_owned(),
                    text: id.to_owned(),
                    starred: id != "c",
                    ..Message::default()
                })
                .unwrap();
        }
        let ids = |chat: &str| -> Vec<String> {
            store
                .starred(chat, 10, false)
                .unwrap()
                .into_iter()
                .map(|message| message.id)
                .collect()
        };
        assert_eq!(ids(""), ["b", "a"]);
        assert_eq!(ids("2@g.us"), ["b"]);
        assert!(ids("3@g.us").is_empty());
        assert_eq!(store.starred_count("2@g.us"), 1);
        assert_eq!(store.starred_count("3@g.us"), 0);
    }

    #[test]
    fn a_synced_star_waits_for_its_message() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        let message = |id: &str, starred: bool| Message {
            id: id.to_owned(),
            chat: chat.to_owned(),
            ts: 1,
            kind: "text".to_owned(),
            text: id.to_owned(),
            starred,
            ..Message::default()
        };
        // Starred on the phone before the history brings the message.
        assert!(!store.mark_star(chat, "early", true).unwrap());
        // Unstarred on the phone since the history (still saying starred) was made.
        assert!(!store.mark_star(chat, "stale", false).unwrap());
        store.add_message(&message("early", false)).unwrap();
        store.add_message(&message("stale", true)).unwrap();
        store.add_message(&message("plain", true)).unwrap();
        let starred: Vec<String> = store
            .starred(chat, 10, false)
            .unwrap()
            .into_iter()
            .map(|message| message.id)
            .collect();
        assert_eq!(starred.len(), 2);
        assert!(starred.contains(&"early".to_owned()));
        assert!(starred.contains(&"plain".to_owned()));
        // Here already: starred at once, and said so.
        assert!(store.mark_star(chat, "plain", false).unwrap());
        assert_eq!(store.starred(chat, 10, false).unwrap().len(), 1);
        // The history again, older than that unstar: it stays unstarred.
        store.star_from_history(chat, "plain").unwrap();
        store.star_from_history(chat, "stale").unwrap();
        assert_eq!(store.starred(chat, 10, false).unwrap().len(), 1);
    }

    #[test]
    fn member_tags_are_kept_and_cleared() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store
            .set_member_label("1@g.us", "9@s.whatsapp.net", "captain")
            .unwrap();
        store
            .set_member_label("1@g.us", "9@s.whatsapp.net", "ankara")
            .unwrap();
        assert_eq!(
            store.member_label("1@g.us", "9@s.whatsapp.net").as_deref(),
            Some("ankara")
        );
        store
            .set_member_label("1@g.us", "9@s.whatsapp.net", "")
            .unwrap();
        assert!(store.member_labels("1@g.us").is_empty());
        // Without a learned one, the tag on their newest message.
        let message = Message {
            id: "m".to_owned(),
            chat: "1@g.us".to_owned(),
            sender: "9@s.whatsapp.net".to_owned(),
            ts: 5,
            kind: "text".to_owned(),
            text: "hi".to_owned(),
            sender_label: "izmir".to_owned(),
            ..Message::default()
        };
        store.add_message(&message).unwrap();
        assert_eq!(
            store.member_label("1@g.us", "9@s.whatsapp.net").as_deref(),
            Some("izmir")
        );
        assert_eq!(
            store
                .member_labels("1@g.us")
                .get("9@s.whatsapp.net")
                .map(String::as_str),
            Some("izmir")
        );
    }

    #[test]
    fn disappearing_messages_are_kept_per_chat() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        assert_eq!(store.ephemeral("1@s.whatsapp.net"), 0);
        store.set_ephemeral("1@s.whatsapp.net", 86_400).unwrap();
        assert_eq!(store.ephemeral("1@s.whatsapp.net"), 86_400);
        store.set_ephemeral("1@s.whatsapp.net", 0).unwrap();
        assert_eq!(store.ephemeral("1@s.whatsapp.net"), 0);
    }

    #[test]
    fn a_day_goes_to_its_first_message_or_the_last_before() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, ts) in [("a", 100), ("b", 200), ("c", 300)] {
            let message = Message {
                id: id.to_owned(),
                chat: "1@g.us".to_owned(),
                ts,
                kind: "text".to_owned(),
                text: "hi".to_owned(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        assert_eq!(store.message_at("1@g.us", 150).as_deref(), Some("b"));
        assert_eq!(store.message_at("1@g.us", 400).as_deref(), Some("c"));
        assert_eq!(store.message_at("2@g.us", 0), None);
    }

    #[test]
    fn filtered_search_by_kind_sender_and_date() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let raw = |text: &str, _: &[String]| text.to_owned();
        let ids = |hits: Vec<Found>| hits.into_iter().map(|hit| hit.1).collect::<Vec<_>>();
        let items = [
            Message {
                id: "m1".to_owned(),
                chat: "1@g.us".to_owned(),
                sender: "alice@s.whatsapp.net".to_owned(),
                from_me: false,
                ts: 1000,
                kind: "image".to_owned(),
                caption: "sunset photo".to_owned(),
                ..Message::default()
            },
            Message {
                id: "m2".to_owned(),
                chat: "1@g.us".to_owned(),
                from_me: true,
                ts: 2000,
                kind: "text".to_owned(),
                text: "check https://example.com/docs".to_owned(),
                ..Message::default()
            },
            Message {
                id: "m3".to_owned(),
                chat: "1@g.us".to_owned(),
                sender: "bob@s.whatsapp.net".to_owned(),
                from_me: false,
                ts: 3000,
                kind: "document".to_owned(),
                file_name: "invoice.pdf".to_owned(),
                ..Message::default()
            },
        ];
        for m in &items {
            store.add_message(m).unwrap();
        }
        assert_eq!(
            ids(store
                .search_filtered(
                    "",
                    Some("1@g.us"),
                    SearchFilter {
                        kind: Some("link"),
                        ..Default::default()
                    },
                    10,
                    raw,
                )
                .unwrap()),
            ["m2"]
        );
        assert_eq!(
            ids(store
                .search_filtered(
                    "",
                    Some("1@g.us"),
                    SearchFilter {
                        sender: Some("alice@s.whatsapp.net"),
                        ..Default::default()
                    },
                    10,
                    raw,
                )
                .unwrap()),
            ["m1"]
        );
        assert_eq!(
            ids(store
                .search_filtered(
                    "",
                    Some("1@g.us"),
                    SearchFilter {
                        from_ts: Some(1500),
                        to_ts: Some(2500),
                        ..Default::default()
                    },
                    10,
                    raw,
                )
                .unwrap()),
            ["m2"]
        );
        assert_eq!(
            ids(store
                .search_filtered(
                    "invoice",
                    Some("1@g.us"),
                    SearchFilter {
                        kind: Some("document"),
                        ..Default::default()
                    },
                    10,
                    raw,
                )
                .unwrap()),
            ["m3"]
        );
    }

    #[test]
    fn voice_messages_found_by_transcript_are_checked_against_the_archive() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (chat, id, kind, from_me, ts) in [
            ("1@g.us", "mine", "audio", true, 10),
            ("1@g.us", "theirs", "audio", false, 20),
            ("1@g.us", "deleted", "revoked", false, 30),
            ("2@g.us", "elsewhere", "audio", false, 40),
            ("2@g.us", "round", "ptv", false, 50),
            ("2@g.us", "film", "video", false, 60),
        ] {
            store
                .add_message(&Message {
                    id: id.to_owned(),
                    chat: chat.to_owned(),
                    sender: "5@s.whatsapp.net".to_owned(),
                    ts,
                    from_me,
                    kind: kind.to_owned(),
                    ..Message::default()
                })
                .unwrap();
        }
        let voices: Vec<_> = [
            ("1@g.us", "mine"),
            ("1@g.us", "theirs"),
            ("1@g.us", "deleted"),
            ("1@g.us", "never-here"),
            ("2@g.us", "elsewhere"),
            ("2@g.us", "round"),
            ("2@g.us", "film"),
        ]
        .map(|(chat, id)| (chat.to_owned(), id.to_owned()))
        .into();
        let ids = |chat: Option<&str>, filter: SearchFilter<'_>| {
            store
                .voice_messages(&voices, chat, filter)
                .unwrap()
                .into_iter()
                .map(|hit| hit.1)
                .collect::<Vec<_>>()
        };
        let any = SearchFilter::default();
        assert_eq!(ids(None, any), ["mine", "theirs", "elsewhere", "round"]);
        let kinds = store.voice_messages(&voices, Some("2@g.us"), any).unwrap();
        assert_eq!(
            kinds.iter().map(|hit| &hit.5).collect::<Vec<_>>(),
            ["audio", "ptv"]
        );
        assert_eq!(ids(Some("1@g.us"), any), ["mine", "theirs"]);
        let sender = |sender| SearchFilter {
            sender: Some(sender),
            ..any
        };
        assert_eq!(ids(Some("1@g.us"), sender("me")), ["mine"]);
        assert_eq!(ids(Some("1@g.us"), sender("5@s.whatsapp.net")), ["theirs"]);
        let kind = |kind| SearchFilter {
            kind: Some(kind),
            ..any
        };
        assert_eq!(ids(Some("1@g.us"), kind("audio")), ["mine", "theirs"]);
        assert_eq!(ids(None, kind("video")), ["round"]);
        assert!(ids(None, kind("photo")).is_empty());
        let since = SearchFilter {
            from_ts: Some(20),
            ..any
        };
        assert_eq!(ids(None, since), ["theirs", "elsewhere", "round"]);
    }

    #[test]
    fn search_finds_text_in_any_letter_case() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (chat, id, text, ts) in [
            ("1@s.whatsapp.net", "a", "Çay içelim mi", 1),
            ("2@g.us", "b", "ÇAY hazır", 2),
            ("2@g.us", "c", "kahve", 3),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: "text".to_owned(),
                text: text.to_owned(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let ids = |hits: Vec<Found>| hits.into_iter().map(|hit| hit.1).collect::<Vec<_>>();
        let raw = |text: &str, _: &[String]| text.to_owned();
        assert_eq!(ids(store.search("çay", None, 10, raw).unwrap()), ["b", "a"]);
        assert_eq!(
            ids(store.search("çay", Some("2@g.us"), 10, raw).unwrap()),
            ["b"]
        );
        assert!(store.search("  ", None, 10, raw).unwrap().is_empty());
    }

    #[test]
    fn search_takes_the_turkish_i_s_as_one() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, text, ts) in [
            ("a", "İstanbul'a gidiyorum", 1),
            ("b", "ISTANBUL", 2),
            ("c", "Isı arttı", 3),
            ("d", "IŞIK \"açık\" mı", 4),
            ("e", "İyi geceler", 5),
            ("f", "kahve", 6),
        ] {
            store
                .add_message(&Message {
                    id: id.to_owned(),
                    chat: "1@s.whatsapp.net".to_owned(),
                    ts,
                    kind: "text".to_owned(),
                    text: text.to_owned(),
                    ..Message::default()
                })
                .unwrap();
        }
        for (query, wanted) in [
            ("istanbul", &["b", "a"][..]),
            ("İSTANBUL'A", &["a"]),
            ("ıstanbul", &["b", "a"]),
            ("ısı", &["d", "c"]),
            ("ışık", &["d"]),
            ("ışık \"AÇ", &["d"]),
            ("iyi", &["e"]),
            ("i̇yi", &["e"]),
            // Too short for the index.
            ("iy", &["e", "a"]),
            // Its letters in threes are there, but not in this order.
            ("istanbul istanbul", &[]),
        ] {
            let hits = store.search(query, None, 10, |text, _| text.to_owned());
            let ids: Vec<_> = hits.unwrap().into_iter().map(|hit| hit.1).collect();
            assert_eq!(ids, wanted, "{query}");
        }
        let long = "i".repeat(3000);
        assert!(
            store
                .search(&long, None, 10, |text, _| text.to_owned())
                .unwrap()
                .is_empty()
        );
    }

    #[test]
    fn few_letters_are_looked_for_in_the_newest_of_a_kind() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let kind = |id: String, ts: i64, kind: &str| Message {
            kind: kind.to_owned(),
            file_name: if kind == "document" { "ab.pdf" } else { "" }.to_owned(),
            ..message("1@s.whatsapp.net", &id, ts, "ab")
        };
        let many = SHORT_LOOKS_AT as i64;
        // Older than all that is looked at of every kind, yet the newest of its own.
        store
            .add_message(&kind("file".to_owned(), 1, "document"))
            .unwrap();
        for ts in 2..many + 2 {
            // Photos and videos in turn: one list of them, by their time.
            let of = if ts % 2 == 0 { "image" } else { "video" };
            store
                .add_message(&kind(format!("photo{ts}"), ts, of))
                .unwrap();
        }
        for ts in many + 2..many * 2 + 2 {
            store
                .add_message(&kind(format!("text{ts}"), ts, "text"))
                .unwrap();
        }
        let found = |kind: Option<&str>, limit: usize| {
            let filter = SearchFilter {
                kind,
                ..SearchFilter::default()
            };
            store
                .search_filtered("ab", None, filter, limit, |text, _| text.to_owned())
                .unwrap()
                .into_iter()
                .map(|hit| hit.1)
                .collect::<Vec<_>>()
        };
        assert_eq!(found(Some("document"), 9), ["file"]);
        assert_eq!(found(Some("media"), 1), [format!("photo{}", many + 1)]);
        assert_eq!(
            found(Some("media"), usize::MAX),
            (2..many + 2)
                .rev()
                .map(|ts| format!("photo{ts}"))
                .collect::<Vec<_>>()
        );
        // Every kind: only the newest, whichever they are.
        assert!(
            found(None, usize::MAX)
                .iter()
                .all(|id| id.starts_with("text"))
        );
        // One that goes by the words has an end too.
        assert!(found(Some("link"), 9).is_empty());
    }

    #[test]
    fn fts5_search_tracks_edits_deletes_and_turkish_substrings() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let raw = |text: &str, _: &[String]| text.to_owned();
        let ids = |hits: Vec<Found>| hits.into_iter().map(|hit| hit.1).collect::<Vec<_>>();
        for (id, text, caption, file_name, ts) in [
            ("a", "Görüşürüz yarın", "", "", 1),
            ("b", "", "ŞEKERLİ kahve", "", 2),
            ("c", "", "", "Fatura_2026_Rapor.pdf", 3),
            ("d", "ok", "", "", 4),
        ] {
            store
                .add_message(&Message {
                    id: id.to_owned(),
                    chat: "1@s.whatsapp.net".to_owned(),
                    ts,
                    kind: "text".to_owned(),
                    text: text.to_owned(),
                    caption: caption.to_owned(),
                    file_name: file_name.to_owned(),
                    ..Message::default()
                })
                .unwrap();
        }
        // 3+ char Turkish substring & case-folding via FTS5 trigram
        assert_eq!(ids(store.search("görüş", None, 10, raw).unwrap()), ["a"]);
        assert_eq!(ids(store.search("şeker", None, 10, raw).unwrap()), ["b"]);
        assert_eq!(ids(store.search("rapor", None, 10, raw).unwrap()), ["c"]);
        // 2-char fallback scan
        assert_eq!(ids(store.search("ok", None, 10, raw).unwrap()), ["d"]);
        // Edit trigger updates FTS5
        store
            .edit(
                "1@s.whatsapp.net",
                "a",
                &Message {
                    text: "Toplantı ertelendi".to_owned(),
                    ..Message::default()
                },
            )
            .unwrap();
        assert!(store.search("görüş", None, 10, raw).unwrap().is_empty());
        assert_eq!(ids(store.search("ertele", None, 10, raw).unwrap()), ["a"]);
        // Delete trigger removes from FTS5
        store.delete_message("1@s.whatsapp.net", "c").unwrap();
        assert!(store.search("rapor", None, 10, raw).unwrap().is_empty());
    }

    /// A text with someone mentioned has their number in it; a search is for
    /// what shows, wherever in it the name is.
    #[test]
    fn search_finds_words_running_into_a_mentioned_name() {
        assert!(may_run_into("@alev can", "lev c"));
        assert!(may_run_into("@alev can", "selam @alev can nasıl"));
        assert!(may_run_into("@alev can", "can nasıl"));
        assert!(may_run_into("@alev can", "selam @al"));
        assert!(!may_run_into("@alev can", "kahve"));

        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, text, mentions, ts) in [
            ("a", "selam @123 nasılsın", "123@lid", 3),
            ("b", "@456 nasılsın @123", "456@lid 123@lid", 2),
            ("c", "nasılsın alev", "", 1),
        ] {
            store
                .add_message(&Message {
                    id: id.to_owned(),
                    chat: "2@g.us".to_owned(),
                    ts,
                    kind: "text".to_owned(),
                    text: text.to_owned(),
                    mentions: mentions.split_whitespace().map(str::to_owned).collect(),
                    ..Message::default()
                })
                .unwrap();
        }
        let named =
            |text: &str, _: &[String]| text.replace("@123", "@Alev Can").replace("@456", "@Defne");
        for (query, chat, expected) in [
            ("alev", None, vec!["a", "b", "c"]),
            ("can nas", None, vec!["a"]),
            ("selam @a", None, vec!["a"]),
            ("defne nasılsın @alev", None, vec!["b"]),
            ("defne nasılsın @alev", Some("2@g.us"), vec!["b"]),
            ("nasılsın", None, vec!["a", "b", "c"]),
            ("defne", Some("3@g.us"), vec![]),
            ("ca", None, vec!["a", "b"]),
            ("123", None, vec![]),
        ] {
            let found: Vec<_> = store
                .search(query, chat, 10, named)
                .unwrap()
                .into_iter()
                .map(|hit| hit.1)
                .collect();
            assert_eq!(found, expected, "{query}");
        }
    }

    #[test]
    fn search_finds_mentions_by_name_and_skips_notices() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "2@g.us";
        for (id, kind, text, mentions) in [
            (
                "a",
                "text",
                "@123456789 come",
                vec!["123456789@lid".to_owned()],
            ),
            ("b", "system", "You pinned a message", vec![]),
            ("c", "text", "pin it", vec![]),
            ("d", "revoked", "This message was deleted", vec![]),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts: 1,
                kind: kind.to_owned(),
                text: text.to_owned(),
                mentions,
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let named = |text: &str, mentions: &[String]| {
            assert_eq!(mentions, ["123456789@lid"]);
            text.replace("@123456789", "@Alev Kırlı")
        };
        let hits = store.search("alev", None, 10, named).unwrap();
        assert_eq!(
            hits.iter()
                .map(|hit| (hit.1.as_str(), hit.5.as_str()))
                .collect::<Vec<_>>(),
            [("a", "@Alev Kırlı come")]
        );
        let ids = |hits: Vec<Found>| hits.into_iter().map(|hit| hit.1).collect::<Vec<_>>();
        assert_eq!(ids(store.search("pin", None, 10, named).unwrap()), ["c"]);
        assert!(store.search("deleted", None, 10, named).unwrap().is_empty());
    }

    #[test]
    fn older_messages_page_back_from_one_shown() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        for (id, ts) in [("a", 1), ("b", 2), ("c", 2), ("d", 3), ("e", 4)] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: "text".to_owned(),
                text: id.to_owned(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let ids = |messages: Vec<Message>| messages.into_iter().map(|m| m.id).collect::<Vec<_>>();
        assert_eq!(ids(store.messages(chat, 2).unwrap()), ["d", "e"]);
        assert_eq!(
            ids(store.messages_before(chat, Some("d"), 2).unwrap()),
            ["b", "c"]
        );
        assert_eq!(
            ids(store.messages_before(chat, Some("c"), 5).unwrap()),
            ["a", "b"]
        );
        assert!(
            store
                .messages_before(chat, Some("a"), 5)
                .unwrap()
                .is_empty()
        );
    }

    #[test]
    fn a_window_around_a_message_and_newer_pages() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        for (id, ts) in [("a", 1), ("b", 2), ("c", 2), ("d", 3), ("e", 4), ("f", 5)] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: "text".to_owned(),
                text: id.to_owned(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let ids = |messages: &[Message]| messages.iter().map(|m| m.id.clone()).collect::<Vec<_>>();
        let (window, older, newer) = store.messages_around(chat, "c", 1, 2).unwrap();
        assert_eq!(ids(&window), ["b", "c", "d", "e"]);
        assert!(older && newer);
        let (window, older, newer) = store.messages_around(chat, "b", 5, 5).unwrap();
        assert_eq!(ids(&window), ["a", "b", "c", "d", "e", "f"]);
        assert!(!older && !newer);
        assert!(store.messages_around(chat, "x", 5, 5).unwrap().0.is_empty());
        assert_eq!(
            ids(&store.messages_after(chat, "c", 2, false).unwrap()),
            ["d", "e"]
        );
        assert_eq!(
            ids(&store.messages_after(chat, "e", 5, false).unwrap()),
            ["f"]
        );
        assert!(
            store
                .messages_after(chat, "f", 5, false)
                .unwrap()
                .is_empty()
        );
    }

    #[test]
    fn a_chats_days_are_counted_and_what_was_found_is_told_of() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        for (id, ts, kind) in [
            ("joined", 5, "system"),
            ("a", 10, "text"),
            ("b", 19, "image"),
            ("c", 20, "ptv"),
            ("d", 45, "document"),
            ("later", 50, "text"),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: kind.to_owned(),
                file_name: if kind == "document" { "map.pdf" } else { "" }.to_owned(),
                file_size: 9,
                duration: if kind == "ptv" { 24 } else { 0 },
                thumb: if kind == "image" { vec![1, 2] } else { vec![] },
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        // Three days, one of them quiet; what starts the next isn't in the last.
        assert_eq!(
            store.counts_between(chat, &[0, 20, 40, 50]).unwrap(),
            [2, 1, 1]
        );
        assert!(store.counts_between(chat, &[7]).unwrap().is_empty());
        assert!(store.counts_between(chat, &[]).unwrap().is_empty());
        assert_eq!(store.first_message_at(chat), Some(10));
        assert_eq!(store.first_message_at("2@g.us"), None);

        let facts = store
            .found_facts(&[(chat, "c"), (chat, "gone"), (chat, "d"), ("2@g.us", "c")])
            .unwrap();
        assert_eq!(facts[0], ("ptv".into(), 24, String::new(), 9));
        assert_eq!(facts[1], Default::default());
        assert_eq!(facts[2].2, "map.pdf");
        // The same id in another chat is another message.
        assert_eq!(facts[3], Default::default());
        let media = store
            .attachments_of(chat, &["b".into(), "gone".into()])
            .unwrap();
        assert_eq!(media.len(), 1);
        assert_eq!(
            (media[0].id.as_str(), &media[0].thumb[..]),
            ("b", &[1, 2][..])
        );

        // Photos, videos and round ones are one kind of what is searched for.
        let filter = SearchFilter {
            kind: Some("media"),
            ..SearchFilter::default()
        };
        let found = store
            .search_filtered("", Some(chat), filter, 9, |text, _| text.to_owned())
            .unwrap();
        let ids: Vec<_> = found.iter().map(|hit| hit.1.as_str()).collect();
        assert_eq!(ids, ["c", "b"]);
        let said = [(chat.to_owned(), "c".to_owned())];
        assert_eq!(
            store
                .voice_messages(&said, Some(chat), filter)
                .unwrap()
                .len(),
            1
        );
    }

    #[test]
    fn reactions_replace_older_ones_and_can_be_taken_back() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        assert!(store.set_reaction(chat, "m", "a", "👍", 10).unwrap());
        assert!(store.set_reaction(chat, "m", "", "❤️", 11).unwrap());
        // An older one, from history after the live one, changes nothing.
        assert!(!store.set_reaction(chat, "m", "a", "😂", 5).unwrap());
        assert_eq!(
            store.reactions(chat, "m").unwrap(),
            vec![
                ("a".to_owned(), "👍".to_owned()),
                (String::new(), "❤️".to_owned())
            ]
        );
        assert!(store.set_reaction(chat, "m", "a", "", 12).unwrap());
        assert_eq!(store.chat_reactions(chat).unwrap()["m"].len(), 1);
    }

    #[test]
    fn a_gif_last_in_a_chat_is_listed_as_a_gif_not_a_video() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("1@s.whatsapp.net", None, 20, 0).unwrap();
        store.touch_chat("2@s.whatsapp.net", None, 10, 0).unwrap();
        let gif = Message {
            kind: "video".into(),
            gif: true,
            ..message("1@s.whatsapp.net", "a", 20, "")
        };
        let video = Message {
            kind: "video".into(),
            ..message("2@s.whatsapp.net", "b", 10, "")
        };
        store.add_message(&gif).unwrap();
        store.add_message(&video).unwrap();
        let chats = store.chats().unwrap();
        assert_eq!(chats[0].last_kind, "gif");
        assert_eq!(chats[1].last_kind, "video");
    }

    #[test]
    fn an_album_is_its_first_photo_to_what_answers_it() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        // The answer first, as a phone's history may have it.
        store
            .add_message(&Message {
                quote_id: "album".into(),
                ..message("c", "answer", 3, "on the left")
            })
            .unwrap();
        assert_eq!(store.album_photo("c", "album"), None);
        for (id, ts) in [("p1", 1), ("p2", 2)] {
            store
                .add_message(&Message {
                    kind: "image".into(),
                    album: "album".into(),
                    ..message("c", id, ts, "📷 Photo")
                })
                .unwrap();
        }
        assert_eq!(store.album_photo("c", "album").as_deref(), Some("p1"));
        assert_eq!(store.album_photo("other", "album"), None);
        assert_eq!(store.album_photo("c", ""), None);
        assert_eq!(store.message("c", "answer").unwrap().quote_id, "p1");
        assert_eq!(store.message("c", "p1").unwrap().replies, 1);
        assert_eq!(store.message("c", "p2").unwrap().album, "album");
    }

    #[test]
    fn an_album_is_its_first_photo_whatever_order_history_has_it_in() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        // Newest first, as a phone's history comes.
        store
            .add_message(&Message {
                quote_id: "album".into(),
                ..message("c", "answer", 5, "on the left")
            })
            .unwrap();
        // The third photo itself answered, not the album.
        store
            .add_message(&Message {
                quote_id: "p3".into(),
                ..message("c", "to-p3", 4, "this one")
            })
            .unwrap();
        // Read with only the third here (Engine::settle_quote).
        store
            .add_message(&Message {
                quote_id: "p3".into(),
                quote_album: "album".into(),
                ..message("c", "settled", 6, "and the right")
            })
            .unwrap();
        for (id, ts) in [("p3", 3), ("p2", 2), ("p1", 1)] {
            store
                .add_message(&Message {
                    kind: "image".into(),
                    album: "album".into(),
                    ..message("c", id, ts, "📷 Photo")
                })
                .unwrap();
        }
        assert_eq!(store.message("c", "answer").unwrap().quote_id, "p1");
        assert_eq!(store.message("c", "settled").unwrap().quote_id, "p1");
        assert_eq!(store.message("c", "p1").unwrap().replies, 2);
        assert_eq!(store.message("c", "to-p3").unwrap().quote_id, "p3");
        assert_eq!(store.message("c", "p3").unwrap().replies, 1);
        assert_eq!(store.message("c", "answer").unwrap().quote_album, "album");
        assert_eq!(store.message("c", "to-p3").unwrap().quote_album, "");
        // Its first two, of three.
        let (photos, count) = store.album_photos("c", "album", 2);
        let ids: Vec<&str> = photos.iter().map(|photo| photo.id.as_str()).collect();
        assert_eq!((ids, count), (vec!["p1", "p2"], 3));
        assert_eq!(store.album_photos("c", "", 2).1, 0);
    }

    #[test]
    fn chats_list_newest_first_with_their_last_message() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("1@s.whatsapp.net", None, 10, 0).unwrap();
        store.touch_chat("2@g.us", Some("Family"), 20, 1).unwrap();
        store
            .touch_chat("3@s.whatsapp.net", Some("Empty"), 30, 0)
            .unwrap();
        assert!(
            store
                .add_message(&message("1@s.whatsapp.net", "a", 10, "hi"))
                .unwrap()
        );
        assert!(
            !store
                .add_message(&message("1@s.whatsapp.net", "a", 10, "hi"))
                .unwrap()
        );
        store
            .add_message(&message("2@g.us", "b", 19, "old"))
            .unwrap();
        store
            .add_message(&message("2@g.us", "c", 20, "new"))
            .unwrap();
        let chats = store.chats().unwrap();
        // A chat without messages is not listed.
        assert_eq!(chats.len(), 2);
        assert_eq!(chats[0].name, "Family");
        assert_eq!(chats[0].last_text, "new");
        assert_eq!(chats[0].unread, 1);
        assert!(chats[0].is_group);
        assert_eq!(chats[1].name, "+1");
        let messages = store.messages("2@g.us", 50).unwrap();
        assert_eq!(
            messages.iter().map(|m| m.text.as_str()).collect::<Vec<_>>(),
            ["old", "new"]
        );
    }

    #[test]
    fn reads_from_elsewhere_keep_newer_messages_unread() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        store.touch_chat(chat, None, 30, 3).unwrap();
        for (id, ts) in [("a", 10), ("b", 20), ("c", 30)] {
            store.add_message(&message(chat, id, ts, id)).unwrap();
        }
        assert_eq!(
            store.unread_incoming(chat, 2).unwrap(),
            [
                ("c".to_owned(), String::new()),
                ("b".to_owned(), String::new())
            ]
        );
        store.mark_read_to(chat, "b").unwrap();
        assert_eq!(store.unread_state(chat).unwrap(), Some((1, false)));
        store.mark_read_to(chat, "unknown").unwrap();
        assert_eq!(store.unread_state(chat).unwrap(), Some((1, false)));
        store.set_marked_unread(chat, true).unwrap();
        assert!(store.chats().unwrap()[0].marked_unread);
        store.mark_read(chat).unwrap();
        assert_eq!(store.unread_state(chat).unwrap(), Some((0, false)));
        assert_eq!(store.newest(chat).unwrap(), 30);
    }

    #[test]
    fn a_read_stays_queued_until_the_phone_heard_the_newest_one() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("1@g.us", None, 0, 0).unwrap();
        store.queue_read_sync("1@g.us", 10).unwrap();
        store.queue_read_sync("1@g.us", 20).unwrap();
        assert_eq!(
            store.pending_read_syncs().unwrap(),
            [("1@g.us".to_owned(), 20)]
        );
        // The answer to the older request leaves the newer read queued.
        store.finish_read_sync("1@g.us", 10).unwrap();
        assert_eq!(store.pending_read_syncs().unwrap().len(), 1);
        store.finish_read_sync("1@g.us", 20).unwrap();
        assert!(store.pending_read_syncs().unwrap().is_empty());
    }

    #[test]
    fn address_book_names_come_first_for_people_but_not_groups() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let person = "1@s.whatsapp.net";
        store.touch_chat(person, None, 10, 0).unwrap();
        store.touch_chat("2@g.us", Some("Family"), 20, 0).unwrap();
        store.add_message(&message(person, "a", 10, "hi")).unwrap();
        let mut in_group = message("2@g.us", "b", 20, "yo");
        in_group.sender = person.into();
        in_group.sender_name = "Ana chose this".into();
        store.add_message(&in_group).unwrap();
        store.set_name(person, "Ana chose this").unwrap();
        assert_eq!(store.chats().unwrap()[1].name, "Ana chose this");
        assert_eq!(store.person_name(person), "Ana chose this");

        assert!(store.set_contact(person, Some("Ana Saved")).unwrap());
        assert!(!store.set_contact(person, Some("Ana Saved")).unwrap());
        let chats = store.chats().unwrap();
        assert_eq!(chats[0].name, "Family");
        assert_eq!(chats[1].name, "Ana Saved");
        assert_eq!(
            store.messages("2@g.us", 10).unwrap()[0].sender_name,
            "Ana Saved"
        );
        assert_eq!(store.person_name(person), "Ana Saved");

        assert!(store.set_contact(person, None).unwrap());
        assert_eq!(store.chats().unwrap()[1].name, "Ana chose this");
        assert_eq!(store.person_name("9@s.whatsapp.net"), "+9");
    }

    #[test]
    fn a_picture_keeps_what_its_download_needs() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut photo = message("1@g.us", "p", 5, "📷 Photo look");
        photo.kind = "image".into();
        photo.caption = "look".into();
        photo.width = 800;
        photo.height = 600;
        let thumb = b"GIF89a\x01\0\x01\0".to_vec();
        photo.thumb = thumb.clone();
        photo.media = vec![9, 9];
        store.add_message(&photo).unwrap();
        store.add_message(&message("1@g.us", "t", 6, "hi")).unwrap();
        assert_eq!(
            store.media("1@g.us", "p").unwrap(),
            Some(("image".to_owned(), vec![9, 9], String::new()))
        );
        assert_eq!(store.media("1@g.us", "t").unwrap(), None);
        store.set_media_path("1@g.us", "p", "C:/x.jpg").unwrap();
        let shown = store.messages("1@g.us", 10).unwrap();
        assert_eq!(shown[0].media_path, "C:/x.jpg");
        assert_eq!((shown[0].width, shown[0].caption.as_str()), (800, "look"));
        assert!(
            shown[0].media.is_empty(),
            "the download data stays in the archive"
        );
        let json = serde_json::to_value(&shown[0]).unwrap();
        assert_eq!(json["thumb"], "R0lGODlhAQABAA==");
        assert!(json.get("media").is_none());
        assert_eq!(shown[1].kind, "text");

        // Unknown-format thumbnail bytes are withheld from JSON serialization.
        let mut odd = shown[0].clone();
        odd.thumb = vec![1, 2, 3];
        assert_eq!(serde_json::to_value(&odd).unwrap()["thumb"], "");
    }

    #[test]
    fn a_later_read_in_a_direct_chat_covers_earlier_messages() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        for (id, ts, mine) in [
            ("a", 1, true),
            ("b", 2, false),
            ("c", 3, true),
            ("d", 4, true),
        ] {
            let mut m = message(chat, id, ts, id);
            m.from_me = mine;
            m.status = if mine { SENT } else { 0 };
            store.add_message(&m).unwrap();
        }
        let mut moved = store.advance_status(chat, "c", READ).unwrap();
        moved.sort();
        assert_eq!(moved, ["a", "c"]);
        // Never back, and not for someone else's message.
        assert!(
            store
                .advance_status(chat, "c", DELIVERED)
                .unwrap()
                .is_empty()
        );
        assert!(store.advance_status(chat, "b", READ).unwrap().is_empty());
        let statuses: Vec<u8> = store
            .messages(chat, 10)
            .unwrap()
            .iter()
            .map(|m| m.status)
            .collect();
        assert_eq!(statuses, [READ, 0, READ, SENT]);
    }

    #[test]
    fn group_receipts_count_each_member_once_at_their_furthest() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store
            .add_group_receipt("g@g.us", "m", "1", DELIVERED, 0)
            .unwrap();
        store
            .add_group_receipt("g@g.us", "m", "1", READ, 0)
            .unwrap();
        store
            .add_group_receipt("g@g.us", "m", "1", DELIVERED, 0)
            .unwrap();
        store
            .add_group_receipt("g@g.us", "m", "2", DELIVERED, 0)
            .unwrap();
        assert_eq!(store.group_receipt_counts("g@g.us", "m").unwrap(), (2, 1));
        assert_eq!(store.group_receipt_ids("g@g.us").unwrap(), ["m"]);
    }

    #[test]
    fn abouts_are_kept_and_replaced() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut abouts = std::collections::HashMap::new();
        abouts.insert("905551112233".to_owned(), "Busy".to_owned());
        store.set_abouts(&abouts).unwrap();
        abouts.insert("905551112233".to_owned(), "At the gym".to_owned());
        store.set_abouts(&abouts).unwrap();
        let found = store.abouts(&["905551112233".to_owned(), "1".to_owned()]);
        assert_eq!(found.len(), 1);
        assert_eq!(found["905551112233"], "At the gym");
        store.clear().unwrap();
        assert!(store.abouts(&["905551112233".to_owned()]).is_empty());
    }

    #[test]
    fn receipts_keep_the_first_time_of_each() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store
            .add_group_receipt("g@g.us", "m", "1", DELIVERED, 10)
            .unwrap();
        store
            .add_group_receipt("g@g.us", "m", "1", DELIVERED, 11)
            .unwrap();
        store
            .add_group_receipt("g@g.us", "m", "1", READ, 20)
            .unwrap();
        store
            .add_group_receipt("g@g.us", "m", "2", READ, 30)
            .unwrap();
        let mut receipts = store.receipts("g@g.us", "m").unwrap();
        receipts.sort_by(|a, b| a.id.cmp(&b.id));
        assert_eq!(
            (
                receipts[0].status,
                receipts[0].delivered_at,
                receipts[0].read_at
            ),
            (READ, 10, 20)
        );
        // A read without a delivery before it: delivered then too.
        assert_eq!((receipts[1].delivered_at, receipts[1].read_at), (30, 30));
    }

    #[test]
    fn mentions_are_kept_with_the_message_and_the_chat_list() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("g@g.us", Some("G"), 1, 0).unwrap();
        let mut m = message("g@g.us", "a", 1, "@123 hi");
        m.mentions = vec!["123@lid".into(), "9@s.whatsapp.net".into()];
        store.add_message(&m).unwrap();
        assert_eq!(store.messages("g@g.us", 5).unwrap()[0].mentions, m.mentions);
        assert_eq!(store.chats().unwrap()[0].last_mentions, m.mentions);
    }

    #[test]
    fn a_reply_keeps_what_it_answers_and_the_original_stays_quotable() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut original = message("1@g.us", "o", 1, "hello");
        original.sender = "5@s.whatsapp.net".into();
        original.proto = vec![7, 7];
        store.add_message(&original).unwrap();
        let mut reply = message("1@g.us", "r", 2, "hi back");
        reply.quote_id = "o".into();
        reply.quote_sender = "5@s.whatsapp.net".into();
        reply.quote_text = "hello".into();
        store.add_message(&reply).unwrap();
        let shown = store.messages("1@g.us", 10).unwrap();
        assert_eq!(shown[1].quote_id, "o");
        assert_eq!(shown[1].quote_text, "hello");
        assert!(
            shown[0].proto.is_empty(),
            "the original is not sent to the interface"
        );
        let kept = store.original("1@g.us", "o").unwrap().unwrap();
        assert_eq!(
            (kept.proto, kept.text.as_str(), kept.from_me),
            (vec![7, 7], "hello", false)
        );
        assert_eq!(kept.sender, "5@s.whatsapp.net");
        assert!(
            store
                .original("1@g.us", "r")
                .unwrap()
                .unwrap()
                .proto
                .is_empty()
        );
        assert_eq!(store.original("1@g.us", "missing").unwrap(), None);
    }

    /// How long the chat list takes with many chats (run by hand:
    /// `cargo test --release chat_list_speed -- --ignored --nocapture`).
    #[test]
    fn unread_mentions_only_counts_unread_messages_from_others() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let group = "1@g.us";
        let me = "9@s.whatsapp.net";
        let me_lid = "99@lid";
        let add = |id: &str, ts: i64, from_me: bool, mentions: &[&str]| {
            let message = Message {
                id: id.to_owned(),
                chat: group.to_owned(),
                sender: if from_me {
                    String::new()
                } else {
                    "2@s.whatsapp.net".to_owned()
                },
                ts,
                kind: "text".to_owned(),
                text: "hi".to_owned(),
                from_me,
                mentions: mentions.iter().map(|m| (*m).to_owned()).collect(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        };
        let is_us = |id: &str| id == me || id == me_lid;
        // An old mention of us, already read; then two unread without one.
        add("a", 1, false, &[me]);
        add("b", 2, false, &["3@s.whatsapp.net"]);
        add("c", 3, false, &[]);
        assert!(!store.unread_mentions(group, 2, is_us));
        // A new unread one mentions us by private id; our own reply doesn't count.
        add("d", 4, false, &[me_lid]);
        add("e", 5, true, &[]);
        assert!(store.unread_mentions(group, 1, is_us));
        assert!(!store.unread_mentions(group, 0, is_us));
    }

    #[test]
    #[ignore]
    fn chat_list_speed() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.begin().unwrap();
        for chat in 0..2000 {
            let id = format!("{chat}@s.whatsapp.net");
            store.touch_chat(&id, Some("someone"), 1, 0).unwrap();
            for n in 0..40 {
                store
                    .add_message(&message(&id, &format!("m{n}"), n, "hello there"))
                    .unwrap();
            }
        }
        store.commit().unwrap();
        let start = std::time::Instant::now();
        let rounds = 20;
        for _ in 0..rounds {
            assert_eq!(store.chats().unwrap().len(), 2000);
        }
        eprintln!(
            "chat list of 2000 chats: {:?} each",
            start.elapsed() / rounds
        );
    }

    #[test]
    fn channels_kept_from_before_are_forgotten() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.set_kind("9@newsletter", "channel").unwrap();
        store
            .add_message(&message("9@newsletter", "post", 1, "news"))
            .unwrap();
        store.touch_chat("1@s.whatsapp.net", None, 1, 0).unwrap();
        store
            .add_message(&message("1@s.whatsapp.net", "a", 1, "hi"))
            .unwrap();
        assert_eq!(store.forget_channels().unwrap(), 1);
        let chats = store.chats().unwrap();
        assert!(chats.iter().all(|chat| chat.id != "9@newsletter"));
        assert!(chats.iter().any(|chat| chat.id == "1@s.whatsapp.net"));
        assert_eq!(store.newest_message("9@newsletter").unwrap(), None);
        assert_eq!(
            store.forget_channels().unwrap(),
            0,
            "nothing left to forget"
        );
    }

    #[test]
    fn chats_carry_kind_archive_mute_and_picture() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("1@s.whatsapp.net", None, 1, 0).unwrap();
        store
            .add_message(&message("1@s.whatsapp.net", "a", 1, "hi"))
            .unwrap();
        store.set_kind("1@g.us", "group").unwrap();
        store
            .add_message(&message("1@g.us", "g", 1, "hey"))
            .unwrap();
        store.set_archived("1@s.whatsapp.net", true).unwrap();
        store.set_muted_until("1@s.whatsapp.net", -1).unwrap();
        store.set_avatar("1@s.whatsapp.net", "C:/a.jpg").unwrap();
        let chats = store.chats().unwrap();
        assert_eq!(chats.len(), 2);
        let person = chats
            .iter()
            .find(|chat| chat.id == "1@s.whatsapp.net")
            .unwrap();
        assert_eq!(person.kind, "person");
        assert!(person.archived && person.muted);
        assert_eq!(person.avatar, "C:/a.jpg");
        assert!(store.is_muted("1@s.whatsapp.net"));
        store.set_muted_until("1@s.whatsapp.net", 1).unwrap();
        assert!(!store.is_muted("1@s.whatsapp.net"), "a mute that ended");
        assert_eq!(
            chats.iter().find(|chat| chat.id == "1@g.us").unwrap().kind,
            "group"
        );
        assert_eq!(
            store.newest_message("1@s.whatsapp.net").unwrap().unwrap().0,
            "a"
        );
    }

    #[test]
    fn calls_merge_by_id_and_list_newest_first() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut call = Call {
            id: "c1".into(),
            peer: "1@s.whatsapp.net".into(),
            ts: 10,
            result: "missed".into(),
            ..Call::default()
        };
        store.add_call(&call).unwrap();
        // The same call again from the history, with less known.
        call.ts = 0;
        call.result = "other".into();
        store.add_call(&call).unwrap();
        store
            .add_call(&Call {
                id: "c2".into(),
                ts: 20,
                result: "answered".into(),
                duration: 61,
                ..Call::default()
            })
            .unwrap();
        let calls = store.calls(10).unwrap();
        assert_eq!(calls.len(), 2);
        assert_eq!(calls[0].id, "c2");
        assert_eq!((calls[1].ts, calls[1].result.as_str()), (10, "missed"));
        // Declined, it isn't missed for having ended; answered after all, it is.
        for (told, kept) in [
            ("rejected", "rejected"),
            ("missed", "rejected"),
            ("answered", "answered"),
            ("rejected", "answered"),
        ] {
            call.result = told.into();
            store.add_call(&call).unwrap();
            assert_eq!(store.call("c1").unwrap().result, kept);
        }
    }

    #[test]
    fn a_few_peoples_call_keeps_who_they_are() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let with = |id: &str| CallWith {
            id: id.into(),
            ..CallWith::default()
        };
        let mut call = Call {
            id: "c1".into(),
            peer: "1@s.whatsapp.net".into(),
            ts: 10,
            result: "answered".into(),
            people: ["1@s.whatsapp.net", "2@lid"].map(with).into(),
            ..Call::default()
        };
        store.add_call(&call).unwrap();
        assert_eq!(store.call("c1"), Some(call.clone()));
        // Told of again by something that doesn't list them.
        let people = std::mem::take(&mut call.people);
        store.add_call(&call).unwrap();
        assert_eq!(store.call("c1").unwrap().people, people);
    }

    #[test]
    fn a_voice_chat_we_werent_in_is_no_call_of_ours() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let group = "1@g.us";
        let call = |id: &str, result: &str| Call {
            id: id.into(),
            peer: group.into(),
            ts: 10,
            result: result.into(),
            ..Call::default()
        };
        let bubble = |id: &str, what: &str| Message {
            id: id.into(),
            chat: group.into(),
            ts: 10,
            kind: "call".into(),
            file_name: what.into(),
            ..Message::default()
        };
        for id in ["line", "message", "voice"] {
            store.add_call(&call(id, "missed")).unwrap();
        }
        store.add_call(&call("joined", "answered")).unwrap();
        // One has its line here, one the message of whoever started it.
        store
            .add_message(&bubble("call-line", "voice_chat"))
            .unwrap();
        store.add_message(&bubble("3EB0", "voice_chat")).unwrap();
        store.set_edit_id(group, "call-message", "3EB0").unwrap();
        store.add_message(&bubble("call-voice", "voice")).unwrap();
        store
            .add_message(&bubble("call-joined", "voice_chat"))
            .unwrap();
        assert_eq!(store.mark_voice_chats().unwrap(), 2);
        let shown = || -> Vec<String> {
            let calls = store.calls(10).unwrap();
            let mut ids: Vec<_> = calls.into_iter().map(|call| call.id).collect();
            ids.sort();
            ids
        };
        assert_eq!(shown(), ["joined", "voice"]);
        // The bubble gone, it stays out; joined after all, it is one.
        store.remove_messages(group, &["3EB0".to_owned()]).unwrap();
        store.add_call(&call("message", "missed")).unwrap();
        assert_eq!(shown(), ["joined", "voice"]);
        store.add_call(&call("line", "answered")).unwrap();
        assert_eq!(shown(), ["joined", "line", "voice"]);
    }

    #[test]
    fn a_calls_other_bubble_is_the_same_persons_about_then() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let group = "1@g.us";
        let call = |id: &str, sender: &str, ts: i64| Message {
            id: id.into(),
            chat: group.into(),
            sender: sender.into(),
            ts,
            kind: "call".into(),
            text: "Missed".into(),
            caption: "missed".into(),
            file_name: "video".into(),
            ..Message::default()
        };
        for (id, at) in [("3EB0A", 1_000), ("3EB0B", 1_070), ("call-X", 5_000)] {
            store.add_message(&call(id, "a", at)).unwrap();
        }
        // The caller's own message, for a line written here…
        let message = |line: &str, sender: &str, ts: i64| {
            store
                .message_of_call(&call(line, sender, ts))
                .unwrap_or_default()
        };
        assert_eq!(message("call-1", "b", 1_003), "", "somebody else's call");
        assert_eq!(message("call-1", "a", 1_200), "", "another call");
        assert_eq!(message("call-1", "a", 5_000), "", "a line, not a message");
        assert_eq!(message("call-1", "a", 1_003), "3EB0A");
        // … called again within the minute: the other message, and each
        // keeps its own whatever time the phone's history gives.
        assert_eq!(message("call-2", "a", 1_010), "3EB0B");
        assert_eq!(message("call-1", "a", 1_066), "3EB0A");
        assert_eq!(message("call-3", "a", 1_066), "");
        // The line, for the message.
        let line = |message: &str, ts: i64| {
            store
                .line_of_call(&call(message, "a", ts))
                .unwrap_or_default()
        };
        assert_eq!(line("3EB0A", 4_950), "", "has its call");
        assert_eq!(line("3EB0C", 4_940), "call-X");
        assert_eq!(message("call-X", "a", 4_940), "3EB0C");
        // What it says now.
        let told = Message {
            caption: String::new(),
            duration: 540,
            width: 6,
            ..call("3EB0A", "a", 1_000)
        };
        assert!(store.set_call_message(&told).unwrap());
        let kept = store.message(group, "3EB0A").unwrap();
        assert_eq!(
            (kept.caption.as_str(), kept.duration, kept.width),
            ("", 540, 6)
        );
    }

    #[test]
    fn calls_filed_under_the_calls_own_address_go() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let call = |id: &str, peer: &str| Call {
            id: id.into(),
            peer: peer.into(),
            ts: 10,
            video: true,
            result: "answered".into(),
            ..Call::default()
        };
        store.add_call(&call("AB", "AB@call")).unwrap();
        store.add_call(&call("CD", "1@g.us")).unwrap();
        for chat in ["AB@call", "1@g.us"] {
            store.touch_chat(chat, None, 10, 0).unwrap();
            store
                .add_message(&Message {
                    id: "call-1".into(),
                    chat: chat.into(),
                    ts: 10,
                    kind: "call".into(),
                    ..Message::default()
                })
                .unwrap();
        }
        assert_eq!(store.forget_call_addresses().unwrap(), 1);
        assert_eq!(store.call("AB"), None);
        assert_eq!(store.call("CD"), Some(call("CD", "1@g.us")));
        assert!(store.message("AB@call", "call-1").is_none());
        assert!(store.message("1@g.us", "call-1").is_some());
        assert_eq!(store.forget_call_addresses().unwrap(), 0);
    }

    #[test]
    fn an_edit_changes_a_text_or_a_caption_and_marks_it() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        for (id, kind, text, caption) in [
            ("a", "text", "helo", ""),
            ("b", "image", "", "old caption"),
            ("c", "text", "gone", ""),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts: 1,
                kind: kind.to_owned(),
                text: text.to_owned(),
                caption: caption.to_owned(),
                from_me: true,
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        store.revoke(chat, "c", "deleted").unwrap();
        let text = Message {
            text: "hello".into(),
            mentions: vec!["5@s.whatsapp.net".into()],
            ..Message::default()
        };
        assert!(store.edit(chat, "a", &text).unwrap());
        let caption = Message {
            caption: "new caption".into(),
            ..Message::default()
        };
        assert!(store.edit(chat, "b", &caption).unwrap());
        // A deleted message stays deleted.
        assert!(!store.edit(chat, "c", &text).unwrap());
        let shown = store.messages(chat, 10).unwrap();
        let by_id = |id: &str| shown.iter().find(|message| message.id == id).unwrap();
        assert_eq!(
            (by_id("a").text.as_str(), by_id("a").edited),
            ("hello", true)
        );
        assert_eq!(by_id("a").mentions, ["5@s.whatsapp.net"]);
        assert_eq!(
            (by_id("b").caption.as_str(), by_id("b").edited),
            ("new caption", true)
        );
        assert_eq!(
            (by_id("c").kind.as_str(), by_id("c").edited),
            ("revoked", false)
        );
        // Forwarded is kept with it.
        let passed_on = Message {
            id: "d".into(),
            chat: chat.to_owned(),
            ts: 2,
            kind: "text".into(),
            text: "passed on".into(),
            forwarded: true,
            ..Message::default()
        };
        store.add_message(&passed_on).unwrap();
        assert!(
            store
                .messages(chat, 10)
                .unwrap()
                .iter()
                .any(|message| message.id == "d" && message.forwarded)
        );
    }

    #[test]
    fn an_edits_own_id_leads_to_the_message_it_changed() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.set_edit_id("g@g.us", "EDIT1", "MSG1").unwrap();
        assert_eq!(store.edited_id("g@g.us", "EDIT1").as_deref(), Some("MSG1"));
        assert_eq!(store.edited_id("g@g.us", "MSG1"), None);
        assert_eq!(store.edited_id("other@g.us", "EDIT1"), None);
    }

    #[test]
    fn calls_in_a_timed_chat_go_as_its_messages_do() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        let now = now();
        let call = |id: &str, ts: i64| Message {
            id: id.to_owned(),
            chat: chat.to_owned(),
            ts,
            kind: "call".to_owned(),
            ..Message::default()
        };
        store
            .add_message(&call("before", now - 3 * 86_400))
            .unwrap();
        store.add_message(&call("after", now - 3_600)).unwrap();
        store.set_ephemeral(chat, 86_400).unwrap();
        // When it was turned on only moves forward.
        store.set_ephemeral_since(chat, now - 2 * 86_400).unwrap();
        store.set_ephemeral_since(chat, now - 5 * 86_400).unwrap();
        assert_eq!(store.disappearing(chat), (86_400, now - 2 * 86_400));
        assert_eq!(
            store.timed_chats().unwrap(),
            [(chat.to_owned(), 86_400, now - 2 * 86_400)]
        );
        // Calls since then go a day after they rang; the one before stays.
        assert_eq!(store.time_calls(chat, 86_400, now - 2 * 86_400).unwrap(), 1);
        assert!(store.expired(now).unwrap().is_empty());
        assert_eq!(store.expired(now + 86_400).unwrap().len(), 1);
        // Not known when: every call goes.
        assert_eq!(store.disappearing("2@s.whatsapp.net"), (0, 0));
        assert_eq!(store.time_calls(chat, 86_400, 0).unwrap(), 1);
    }

    #[test]
    fn disappearing_messages_go_when_their_time_is_up_unless_kept() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@s.whatsapp.net";
        let now = now();
        let message = |id: &str, ts: i64, expiration: u32, kept: bool| Message {
            id: id.to_owned(),
            chat: chat.to_owned(),
            ts,
            text: id.to_owned(),
            kind: "text".to_owned(),
            expiration,
            kept,
            ..Message::default()
        };
        // A day's lifetime: one sent two days ago is up, one an hour ago isn't.
        assert!(
            store
                .add_message(&message("old", now - 3_600, 86_400, false))
                .unwrap()
        );
        assert!(
            store
                .add_message(&message("plain", now - 10 * 86_400, 0, false))
                .unwrap()
        );
        // Already gone before it arrived: not archived, unless kept.
        assert!(
            !store
                .add_message(&message("late", now - 2 * 86_400, 86_400, false))
                .unwrap()
        );
        assert!(
            store
                .add_message(&message("kept", now - 2 * 86_400, 86_400, true))
                .unwrap()
        );
        store
            .db
            .execute(
                "UPDATE messages SET expires_at = ?1 WHERE id = 'old'",
                [now - 1],
            )
            .unwrap();
        let expired: Vec<String> = store
            .expired(now)
            .unwrap()
            .into_iter()
            .map(|(_, id, _)| id)
            .collect();
        assert_eq!(expired, ["old"]);
        // Let go of, a kept one is up too.
        store.set_kept(chat, "kept", false).unwrap();
        assert_eq!(store.expired(now).unwrap().len(), 2);
        store
            .remove_messages(chat, &["old".to_owned(), "kept".to_owned()])
            .unwrap();
        let left: Vec<String> = store
            .messages(chat, 10)
            .unwrap()
            .into_iter()
            .map(|message| message.id)
            .collect();
        assert_eq!(left, ["plain"]);
    }

    #[test]
    fn a_polls_votes_count_each_voters_newest() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "g@g.us";
        let picked = |options: &[&str]| {
            options
                .iter()
                .map(|option| option.to_string())
                .collect::<Vec<_>>()
        };
        store
            .set_poll_vote(chat, "p", "a", &picked(&["Yes"]), 10)
            .unwrap();
        store
            .set_poll_vote(chat, "p", "b", &picked(&["No", "Maybe"]), 11)
            .unwrap();
        // A's newer vote replaces theirs; an older one changes nothing.
        store
            .set_poll_vote(chat, "p", "a", &picked(&["No"]), 12)
            .unwrap();
        store
            .set_poll_vote(chat, "p", "a", &picked(&["Yes"]), 5)
            .unwrap();
        // B takes theirs back.
        store.set_poll_vote(chat, "p", "b", &[], 13).unwrap();
        let votes = store.chat_poll_votes(chat).unwrap();
        assert_eq!(votes["p"], vec![("a".to_owned(), vec!["No".to_owned()])]);
    }

    #[test]
    fn a_page_that_ends_within_an_album_goes_on_there() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "1@g.us";
        for number in 0..23 {
            let message = Message {
                id: format!("p{number:02}"),
                chat: chat.into(),
                // Seven in each second, as an album's.
                ts: 100 + number / 7,
                kind: "image".into(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let mut seen = Vec::new();
        let mut before: Option<(i64, String)> = None;
        loop {
            let after = before.as_ref().map(|(ts, id)| (*ts, id.as_str()));
            let page = store.attachments(chat, "media", after, 5).unwrap();
            let Some(last) = page.last() else { break };
            before = Some((last.ts, last.id.clone()));
            seen.extend(page.into_iter().map(|message| message.id));
        }
        let every: Vec<String> = (0..23)
            .rev()
            .map(|number| format!("p{number:02}"))
            .collect();
        assert_eq!(seen, every);
    }

    #[test]
    fn attachments_from_every_chat_in_any_order() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (chat, id, kind, ts, size, text) in [
            ("1@s.whatsapp.net", "a", "image", 1, 0, ""),
            ("2@g.us", "b", "document", 2, 50, ""),
            ("2@g.us", "c", "document", 3, 900, ""),
            ("3@g.us", "d", "text", 4, 0, "see https://example.com"),
            ("status@broadcast", "e", "image", 5, 0, ""),
            ("2@g.us", "f", "system", 6, 0, "https://not.a.link"),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                ts,
                kind: kind.to_owned(),
                text: text.to_owned(),
                file_size: size,
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let ids = |tab: &str, order: &str| {
            let mut ids = Vec::new();
            store
                .each_attachment(tab, "", order, false, |message| {
                    ids.push(message.id);
                    true
                })
                .unwrap();
            ids
        };
        assert_eq!(ids("media", ""), ["a"]);
        assert_eq!(ids("docs", ""), ["c", "b"]);
        assert_eq!(ids("docs", "oldest"), ["b", "c"]);
        assert_eq!(ids("docs", "largest"), ["c", "b"]);
        assert_eq!(ids("links", ""), ["d"]);
        // It stops when told to.
        let mut first = Vec::new();
        store
            .each_attachment("docs", "", "", false, |message| {
                first.push(message.id);
                false
            })
            .unwrap();
        assert_eq!(first, ["c"]);
        // A locked chat's only when locked chats are open.
        store.set_locked("2@g.us", true).unwrap();
        assert!(ids("docs", "").is_empty());
        let mut open = 0;
        store
            .each_attachment("docs", "", "", true, |_| {
                open += 1;
                true
            })
            .unwrap();
        assert_eq!(open, 2);
    }

    #[test]
    fn attachments_of_one_kind() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, kind, name, ts) in [
            ("a", "image", "", 1),
            ("b", "video", "", 2),
            ("c", "document", "Rent.PDF", 3),
            ("d", "document", "plan.docx", 4),
            ("e", "document", "budget.xlsx", 5),
            ("f", "document", "pdf", 6),
            ("g", "document", "old.doc", 7),
        ] {
            let message = Message {
                id: id.to_owned(),
                chat: "1@g.us".to_owned(),
                ts,
                kind: kind.to_owned(),
                file_name: name.to_owned(),
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        let ids = |tab: &str, kind: &str| {
            let mut ids = Vec::new();
            store
                .each_attachment(tab, kind, "", false, |message| {
                    ids.push(message.id);
                    true
                })
                .unwrap();
            ids
        };
        assert_eq!(ids("media", "photo"), ["a"]);
        assert_eq!(ids("media", "video"), ["b"]);
        assert_eq!(ids("docs", "pdf"), ["c"]);
        assert_eq!(ids("docs", "word"), ["g", "d"]);
        assert_eq!(ids("docs", "excel"), ["e"]);
        assert_eq!(ids("docs", ""), ["g", "f", "e", "d", "c"]);
        // One that isn't the tab's: nothing.
        assert!(ids("media", "pdf").is_empty());
    }

    #[test]
    fn groups_are_kept_once() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let groups = vec![
            Group {
                id: "c@g.us".into(),
                name: "Club".into(),
                is_community: true,
                ..Group::default()
            },
            Group {
                id: "a@g.us".into(),
                name: "Announcements".into(),
                community: "c@g.us".into(),
                announcement: true,
                ..Group::default()
            },
        ];
        store.set_groups(&groups).unwrap();
        store.set_groups(&groups).unwrap();
        assert_eq!(store.groups().unwrap().len(), 2);
        assert_eq!(store.chat_name("1@g.us"), "1");
    }

    #[test]
    fn a_community_shows_as_its_announcements_and_groups() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store
            .set_groups(&[
                Group {
                    id: "c@g.us".into(),
                    name: "Club".into(),
                    is_community: true,
                    ..Group::default()
                },
                Group {
                    id: "a@g.us".into(),
                    name: "Announcements".into(),
                    community: "c@g.us".into(),
                    announcement: true,
                    ..Group::default()
                },
                Group {
                    id: "g@g.us".into(),
                    name: "Chess".into(),
                    community: "c@g.us".into(),
                    ..Group::default()
                },
            ])
            .unwrap();
        // A group the history alone tied to the community.
        store.set_chat_parent("h@g.us", "c@g.us").unwrap();
        for (id, ts) in [
            ("c@g.us", 5),
            ("a@g.us", 10),
            ("g@g.us", 20),
            ("h@g.us", 30),
        ] {
            store.touch_chat(id, None, ts, 0).unwrap();
            store
                .add_message(&message(id, &format!("m{ts}"), ts, "hi"))
                .unwrap();
        }
        let chats = store.chats().unwrap();
        let ids: Vec<&str> = chats.iter().map(|chat| chat.id.as_str()).collect();
        assert_eq!(
            ids,
            ["h@g.us", "g@g.us", "a@g.us"],
            "the community itself isn't listed"
        );
        let announcements = &chats[2];
        assert!(announcements.announcement);
        assert_eq!(
            announcements.name, "Club",
            "named as the community, as WhatsApp does"
        );
        assert_eq!(chats[1].community, "c@g.us");
        assert_eq!(chats[1].community_name, "Club");
        assert!(!chats[1].announcement);
        assert_eq!(chats[0].community, "c@g.us");
    }

    #[test]
    fn pinned_chats_come_first_and_lists_hold_chats() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, ts) in [
            ("1@s.whatsapp.net", 10),
            ("2@s.whatsapp.net", 20),
            ("3@s.whatsapp.net", 30),
        ] {
            store.touch_chat(id, None, ts, 0).unwrap();
            store.add_message(&message(id, "m", ts, "hi")).unwrap();
        }
        store.set_pinned("1@s.whatsapp.net", 100).unwrap();
        let order: Vec<String> = store
            .chats()
            .unwrap()
            .into_iter()
            .map(|chat| chat.id)
            .collect();
        assert_eq!(
            order,
            ["1@s.whatsapp.net", "3@s.whatsapp.net", "2@s.whatsapp.net"]
        );
        store.set_pinned("1@s.whatsapp.net", 0).unwrap();
        assert!(!store.chats().unwrap().iter().any(|chat| chat.pinned));

        store.set_favorites(&["2@s.whatsapp.net".into()]).unwrap();
        store.set_favorites(&["3@s.whatsapp.net".into()]).unwrap();
        let favorites: Vec<String> = store
            .chats()
            .unwrap()
            .into_iter()
            .filter(|c| c.favorite)
            .map(|c| c.id)
            .collect();
        assert_eq!(favorites, ["3@s.whatsapp.net"]);

        let label = |id: &str, name: &str, list_type| Label {
            id: id.into(),
            name: name.into(),
            list_type,
            active: true,
            ..Label::default()
        };
        store.set_label(&label("1", "Work", 5)).unwrap();
        store.set_label(&label("2", "", 1)).unwrap();
        store.set_label(&label("3", "Family", 0)).unwrap();
        assert_eq!(
            store
                .lists()
                .unwrap()
                .iter()
                .map(|l| l.name.as_str())
                .collect::<Vec<_>>(),
            ["Work", "Family"]
        );
        assert_eq!(store.next_label_id(), "4");
        store.set_label_chat("1", "2@s.whatsapp.net", true).unwrap();
        let chats = store.chats().unwrap();
        assert_eq!(
            chats
                .iter()
                .find(|c| c.id == "2@s.whatsapp.net")
                .unwrap()
                .lists,
            ["1"]
        );
        store
            .set_label(&Label {
                deleted: true,
                ..label("1", "Work", 5)
            })
            .unwrap();
        assert!(store.chats().unwrap().iter().all(|c| c.lists.is_empty()));
        assert_eq!(store.lists().unwrap().len(), 1);
    }

    #[test]
    fn a_list_is_renamed_where_it_is_and_deleted_with_who_was_in_it() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("1@s.whatsapp.net", None, 10, 0).unwrap();
        store
            .add_message(&message("1@s.whatsapp.net", "m", 10, "hi"))
            .unwrap();
        for (id, name, order) in [("6", "Work", 1), ("7", "Family", 2)] {
            store
                .set_label(&Label {
                    id: id.into(),
                    name: name.into(),
                    list_type: 5,
                    order,
                    active: true,
                    ..Label::default()
                })
                .unwrap();
            store.set_label_chat(id, "1@s.whatsapp.net", true).unwrap();
        }
        let names = || -> Vec<String> {
            let lists = store.lists().unwrap();
            lists.into_iter().map(|list| list.name).collect()
        };

        store.rename_label("6", "Office").unwrap();
        assert_eq!(names(), ["Office", "Family"]);
        assert_eq!(store.label_order("6"), Some(1));
        assert_eq!(store.label_order("9"), None);

        store.delete_label("7").unwrap();
        assert_eq!(names(), ["Office"]);
        assert_eq!(store.chats().unwrap()[0].lists, ["6"]);
        assert_eq!(store.next_label_id(), "8");
    }

    #[test]
    fn a_private_id_chat_merges_into_the_phone_number_chat() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.touch_chat("9@lid", Some("Ana"), 5, 2).unwrap();
        store.add_message(&message("9@lid", "a", 5, "one")).unwrap();
        store.touch_chat("1@s.whatsapp.net", None, 7, 0).unwrap();
        store
            .add_message(&message("1@s.whatsapp.net", "b", 7, "two"))
            .unwrap();
        store.set_locked("9@lid", true).unwrap();
        store.set_ephemeral("9@lid", 86400).unwrap();
        store.set_history_whole("9@lid").unwrap();
        store.merge_chat("9@lid", "1@s.whatsapp.net").unwrap();
        assert!(store.history_whole("1@s.whatsapp.net"));
        assert_eq!(store.ephemeral("1@s.whatsapp.net"), 86400);
        let chats = store.chats().unwrap();
        assert_eq!(chats.len(), 1);
        assert_eq!(chats[0].name, "Ana");
        assert_eq!(chats[0].unread, 2);
        assert!(chats[0].locked);
        assert_eq!(store.messages("1@s.whatsapp.net", 50).unwrap().len(), 2);
    }

    #[test]
    fn storage_clear_media_and_vacuum() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut m1 = Message {
            id: "a1".into(),
            chat: "chatA@s.whatsapp.net".into(),
            ts: 1000,
            kind: "image".into(),
            media_path: "/tmp/a1.jpg".into(),
            ..Message::default()
        };
        let m2 = Message {
            id: "a2".into(),
            chat: "chatA@s.whatsapp.net".into(),
            ts: 5000,
            kind: "video".into(),
            media_path: "/tmp/a2.mp4".into(),
            ..Message::default()
        };
        let m3 = Message {
            id: "b1".into(),
            chat: "chatB@s.whatsapp.net".into(),
            ts: 1500,
            kind: "image".into(),
            media_path: "/tmp/a1.jpg".into(), // shared forwarded file
            ..Message::default()
        };
        let m4 = Message {
            id: "ext1".into(),
            chat: "chatA@s.whatsapp.net".into(),
            ts: 500,
            kind: "document".into(),
            media_path: "/external/report.pdf".into(),
            ..Message::default()
        };
        store.add_message(&m1).unwrap();
        store.add_message(&m2).unwrap();
        store.add_message(&m3).unwrap();
        store.add_message(&m4).unwrap();

        let entries = store.downloaded_media_entries().unwrap();
        assert_eq!(entries.len(), 4);

        let managed = |path: &str| path.starts_with("/tmp/");

        // Clear chatA older than ts 2000: a1 cleared in DB, /tmp/a1.jpg still referenced by chatB,
        // and /external/report.pdf is untouched because it is outside the managed cache folder.
        let removed_old = store
            .clear_media_paths(Some("chatA@s.whatsapp.net"), Some(2000), managed)
            .unwrap();
        assert!(removed_old.is_empty());

        // Clear chatA all: a2 is unreferenced so /tmp/a2.mp4 is returned for deletion.
        let removed_a = store
            .clear_media_paths(Some("chatA@s.whatsapp.net"), None, managed)
            .unwrap();
        assert_eq!(removed_a, vec!["/tmp/a2.mp4".to_owned()]);

        // Clear chatB: now /tmp/a1.jpg is unreferenced and returned!
        let removed_b = store
            .clear_media_paths(Some("chatB@s.whatsapp.net"), None, managed)
            .unwrap();
        assert_eq!(removed_b, vec!["/tmp/a1.jpg".to_owned()]);

        // The external file's saved media_path was never forgotten.
        let remaining = store.downloaded_media_entries().unwrap();
        assert_eq!(remaining.len(), 1);
        assert_eq!(remaining[0].id, "ext1");
        assert_eq!(remaining[0].media_path, "/external/report.pdf");

        m1.id = "a1".into();
        let msgs = store.messages("chatA@s.whatsapp.net", 10).unwrap();
        assert_eq!(msgs.len(), 3); // messages themselves remain intact!
        store.vacuum().unwrap();
    }

    #[test]
    fn a_letter_with_a_stroke_is_found_without_it() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, text) in [
            ("a", "Wczoraj byłem w Łodzi"),
            ("b", "đường"),
            ("c", "Smørrebrød"),
            ("d", "bylem zapisany"),
        ] {
            store
                .add_message(&Message {
                    id: id.into(),
                    chat: "905551112233@s.whatsapp.net".into(),
                    ts: 10,
                    kind: "text".into(),
                    text: text.into(),
                    ..Message::default()
                })
                .unwrap();
        }
        let found = |words: &str| {
            let needle = searchable(words);
            let mut ids: Vec<String> = store
                .db
                .prepare(
                    "SELECT id FROM messages WHERE rowid IN
                     (SELECT rowid FROM messages_fts WHERE messages_fts MATCH ?1)",
                )
                .unwrap()
                .query_map([fts_query(&needle)], |row| row.get(0))
                .unwrap()
                .collect::<rusqlite::Result<_>>()
                .unwrap();
            ids.sort();
            ids
        };
        assert_eq!(found("bylem"), ["a", "d"]);
        assert_eq!(found("lodzi"), ["a"]);
        assert_eq!(found("duong"), ["b"]);
        assert_eq!(found("smorrebrod"), ["c"]);
        assert_eq!(searchable("Łódź"), "lodz");
    }

    #[test]
    fn a_moved_chat_keeps_its_pin_and_what_is_unread() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (lid, pn) = ("100000000000099@lid", "905551112233@s.whatsapp.net");
        store.touch_chat(lid, Some("Ada"), 100, 0).unwrap();
        store.touch_chat(pn, Some("Ada"), 90, 0).unwrap();
        store.set_pinned_message(lid, "m1", i64::MAX).unwrap();
        store.queue_read_sync(lid, 95).unwrap();
        store
            .db
            .execute("UPDATE chats SET marked_unread = 1 WHERE id = ?1", [lid])
            .unwrap();
        store.outbox_add("m2", lid, 100, b"x").unwrap();
        store.merge_chat(lid, pn).unwrap();
        assert_eq!(store.pinned_message(pn).as_deref(), Some("m1"));
        let (unread, sync): (bool, i64) = store
            .db
            .query_row(
                "SELECT marked_unread, read_sync FROM chats WHERE id = ?1",
                [pn],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!((unread, sync), (true, 95));
        assert_eq!(store.outbox().unwrap()[0].chat, pn);
    }

    /// What a backup of an archive filled so holds.
    pub(super) fn backed_up(name: &str, fill: impl FnOnce(&Store)) -> Vec<u8> {
        let dir = std::env::temp_dir().join(format!("winzap_{name}_{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let (archive, file) = (dir.join("archive.db"), dir.join("one.wzbak"));
        let key = crate::vault::DbKey::for_tests(11);
        let store = Store::open_encrypted(&archive, &key).unwrap();
        fill(&store);
        crate::backup::write_with_rounds(
            &archive,
            &key,
            &file,
            "correct-horse-battery",
            crate::backup::MIN_ROUNDS,
        )
        .unwrap();
        let sealed = std::fs::read(&file).unwrap();
        drop(store);
        let _ = std::fs::remove_dir_all(&dir);
        crate::backup::open(&sealed, "correct-horse-battery").unwrap()
    }

    #[test]
    fn a_backup_does_not_bring_back_what_was_deleted_for_everyone() {
        let chat = "905551112233@s.whatsapp.net";
        let message = |id: &str| Message {
            id: id.into(),
            chat: chat.into(),
            sender: chat.into(),
            ts: 10,
            kind: "text".into(),
            text: "hello".into(),
            ..Message::default()
        };
        let plain = backed_up("deleted_for_everyone", |source| {
            for id in ["a", "b", "c"] {
                source.add_message(&message(id)).unwrap();
            }
        });
        let mut here = Store::open(Path::new(":memory:")).unwrap();
        let line = Some("This message was deleted");
        here.mark_gone(chat, "a", line, chat).unwrap();
        here.mark_gone(chat, "b", line, "905551112244@s.whatsapp.net")
            .unwrap();
        here.import_snapshot(&plain, &|_| false).unwrap();
        let text = |id: &str| here.message(chat, id).unwrap().text;
        assert_eq!(text("a"), "This message was deleted");
        // Said by somebody whose message it isn't.
        assert_eq!(text("b"), "hello");
        assert_eq!(text("c"), "hello");
    }

    #[test]
    fn archive_backup_export_and_merge_restore() {
        let dir = std::env::temp_dir().join(format!("winzap_backup_test_{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();

        let src_db = dir.join("source.db");
        let dst_db = dir.join("dest.db");

        // Use SQLCipher-encrypted archives on both ends, matching production.
        let src_key = crate::vault::DbKey::for_tests(11);
        let dst_key = crate::vault::DbKey::for_tests(22);

        let source = Store::open_encrypted(&src_db, &src_key).unwrap();
        source
            .touch_chat("alice@s.whatsapp.net", Some("Alice"), 1000, 0)
            .unwrap();
        source
            .add_message(&Message {
                id: "old1".into(),
                chat: "alice@s.whatsapp.net".into(),
                ts: 1000,
                kind: "text".into(),
                text: "Historical archive message from old PC".into(),
                media_path: "winzap/database.key".into(),
                ..Message::default()
            })
            .unwrap();
        // Written while the archive is open, as it is in WinZap.
        let file = dir.join("one.wzbak");
        let counted =
            crate::backup::write(&src_db, &src_key, &file, "correct-horse-battery").unwrap();
        assert_eq!(counted, (1, 1));
        let sealed = std::fs::read(&file).unwrap();

        // Decrypt with password in memory and merge into a fresh encrypted store
        // that already has a newer message.
        let mut opened = crate::backup::open(&sealed, "correct-horse-battery").unwrap();

        let mut dest = Store::open_encrypted(&dst_db, &dst_key).unwrap();
        dest.touch_chat("alice@s.whatsapp.net", Some("Alice"), 2000, 0)
            .unwrap();
        dest.add_message(&Message {
            id: "new1".into(),
            chat: "alice@s.whatsapp.net".into(),
            ts: 2000,
            kind: "text".into(),
            text: "Newer message synced from phone".into(),
            ..Message::default()
        })
        .unwrap();

        let (added_msgs, added_chats) = dest
            .import_snapshot(&opened, &|path| path.contains("/media/"))
            .unwrap();
        crate::backup::zeroize_vec(&mut opened);
        assert_eq!(added_msgs, 1);
        assert_eq!(added_chats, 0); // chat already existed

        let all = dest.messages("alice@s.whatsapp.net", 10).unwrap();
        assert_eq!(all.len(), 2);
        assert_eq!(all[0].id, "old1");
        assert_eq!(all[1].id, "new1");

        // Restored message must be immediately searchable via rebuilt FTS5.
        let hits = dest
            .search("Historical", None, 10, |text, _| text.to_owned())
            .unwrap();
        assert_eq!(hits.len(), 1);
        assert_eq!(hits[0].1, "old1");

        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn dead_stickers_respect_cooldown_and_clear_on_recovery() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.mark_sticker_dead("old_dead", 1_000).unwrap();
        store.mark_sticker_dead("recent_dead", 5_000).unwrap();

        let active = store.dead_stickers(2_000);
        assert!(!active.contains("old_dead"));
        assert!(active.contains("recent_dead"));

        store.clear_sticker_dead("recent_dead").unwrap();
        assert!(!store.dead_stickers(0).contains("recent_dead"));

        store.set_sticker_file("h1", b"proto", 10).unwrap();
        store
            .set_sticker_path_by_hash("h1", "/tmp/stickers/h1.webp")
            .unwrap();
        let files = store.sticker_files();
        assert_eq!(files.len(), 1);
        assert_eq!(files[0].2, "/tmp/stickers/h1.webp");
    }

    #[test]
    fn reply_media_preview_resolves_from_archive_and_embedded_quote() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        // Archived photo with thumb and downloaded path.
        store
            .add_message(&Message {
                id: "img1".into(),
                chat: "1@g.us".into(),
                ts: 1,
                kind: "image".into(),
                text: "📷 Photo".into(),
                thumb: vec![10, 20, 30],
                media_path: "C:/media/img1.jpg".into(),
                ..Message::default()
            })
            .unwrap();
        // Archived voice note whose `thumb` holds waveform bytes, not an image.
        store
            .add_message(&Message {
                id: "aud1".into(),
                chat: "1@g.us".into(),
                ts: 2,
                kind: "audio".into(),
                text: "🎤 Voice message".into(),
                thumb: vec![1, 2, 3, 4],
                duration: 12,
                ..Message::default()
            })
            .unwrap();
        // Archived view-once message must never expose a quote thumbnail.
        store
            .add_message(&Message {
                id: "vo1".into(),
                chat: "1@g.us".into(),
                ts: 3,
                kind: "view_once".into(),
                text: "View once message".into(),
                ..Message::default()
            })
            .unwrap();

        // Reply to archived photo without stored quote_kind/quote_thumb (legacy row).
        store
            .add_message(&Message {
                id: "r1".into(),
                chat: "1@g.us".into(),
                ts: 4,
                kind: "text".into(),
                text: "nice!".into(),
                quote_id: "img1".into(),
                quote_text: "📷 Photo".into(),
                ..Message::default()
            })
            .unwrap();
        // Reply to voice note must not pull waveform bytes into quote_thumb.
        store
            .add_message(&Message {
                id: "r2".into(),
                chat: "1@g.us".into(),
                ts: 5,
                kind: "text".into(),
                text: "heard it".into(),
                quote_id: "aud1".into(),
                quote_text: "🎤 Voice message".into(),
                ..Message::default()
            })
            .unwrap();
        // Reply to view-once must clear any embedded thumb.
        store
            .add_message(&Message {
                id: "r3".into(),
                chat: "1@g.us".into(),
                ts: 6,
                kind: "text".into(),
                text: "whoa".into(),
                quote_id: "vo1".into(),
                quote_thumb: vec![9, 9],
                ..Message::default()
            })
            .unwrap();
        // Reply to a message not in the archive uses its own embedded quote_thumb.
        store
            .add_message(&Message {
                id: "r4".into(),
                chat: "1@g.us".into(),
                ts: 7,
                kind: "text".into(),
                text: "from before".into(),
                quote_id: "missing".into(),
                quote_kind: "video".into(),
                quote_thumb: vec![7, 8, 9],
                ..Message::default()
            })
            .unwrap();

        let messages = store.messages("1@g.us", 20).unwrap();
        let by_id = |id: &str| messages.iter().find(|m| m.id == id).unwrap();

        let r1 = by_id("r1");
        assert_eq!(r1.quote_kind, "image");
        assert_eq!(r1.quote_thumb, [10, 20, 30]);
        assert_eq!(r1.quote_media_path, "C:/media/img1.jpg");

        let r2 = by_id("r2");
        assert_eq!(r2.quote_kind, "audio");
        assert!(r2.quote_thumb.is_empty());
        assert!(r2.quote_media_path.is_empty());

        let r3 = by_id("r3");
        assert_eq!(r3.quote_kind, "view_once");
        assert!(r3.quote_thumb.is_empty());

        let r4 = by_id("r4");
        assert_eq!(r4.quote_kind, "video");
        assert_eq!(r4.quote_thumb, [7, 8, 9]);
        assert!(r4.quote_media_path.is_empty());

        assert_eq!(
            store.quote_preview("1@g.us", "img1"),
            Some(QuotePreview {
                kind: "image".to_owned(),
                thumb: vec![10, 20, 30],
                media_path: "C:/media/img1.jpg".to_owned(),
                ..QuotePreview::default()
            })
        );
        assert_eq!(
            store.quote_preview("1@g.us", "aud1"),
            Some(QuotePreview {
                kind: "audio".to_owned(),
                duration: 12,
                ..QuotePreview::default()
            })
        );

        // The voice message's length is with its quote; the view once one's
        // says it was opened only once it was.
        assert_eq!((r1.quote_duration, r2.quote_duration), (0, 12));
        assert!(!r3.quote_opened);
        store
            .set_heard("1@g.us", &["vo1".to_owned(), "aud1".to_owned()])
            .unwrap();
        let messages = store.messages("1@g.us", 20).unwrap();
        let opened: Vec<&str> = messages
            .iter()
            .filter(|message| message.quote_opened)
            .map(|message| message.id.as_str())
            .collect();
        assert_eq!(opened, ["r3"]);
        assert!(store.quote_preview("1@g.us", "vo1").unwrap().opened);
        assert!(!store.quote_preview("1@g.us", "aud1").unwrap().opened);
    }

    #[test]
    fn verified_status_persists_and_merges() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let pn = "905551110000@s.whatsapp.net";
        let lid = "10000001@lid";

        store.touch_chat(pn, Some("Amazon"), 100, 0).unwrap();
        store
            .add_message(&Message {
                id: "m1".to_owned(),
                chat: pn.to_owned(),
                ts: 100,
                text: "Order shipped".to_owned(),
                ..Message::default()
            })
            .unwrap();
        assert!(!store.is_verified(pn));
        assert!(store.set_verified(pn, true).unwrap());
        // Setting the same value again reports no change.
        assert!(!store.set_verified(pn, true).unwrap());
        assert!(store.is_verified(pn));
        assert!(store.chats().unwrap()[0].verified);

        // Clearing verification works and reports change.
        assert!(store.set_verified(pn, false).unwrap());
        assert!(!store.is_verified(pn));

        // Merging a verified LID chat into an unverified PN chat preserves verified = true.
        store.touch_chat(lid, Some("Amazon"), 200, 0).unwrap();
        assert!(store.set_verified(lid, true).unwrap());
        store.merge_chat(lid, pn).unwrap();
        assert!(store.is_verified(pn));
        assert!(store.chats().unwrap()[0].verified);
    }

    #[test]
    fn read_receipt_queue_and_wire_sender_preserved() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let group = "120363000000000@g.us";
        store.touch_chat(group, Some("Team"), 100, 2).unwrap();
        store
            .add_message(&Message {
                id: "m1".to_owned(),
                chat: group.to_owned(),
                sender: "905551112233@s.whatsapp.net".to_owned(),
                receipt_sender: "100000000000001@lid".to_owned(),
                ts: 100,
                kind: "text".to_owned(),
                text: "hello".to_owned(),
                ..Message::default()
            })
            .unwrap();
        // Synthetic system row should not consume an unread_incoming slot.
        store
            .add_message(&Message {
                id: "sys1".to_owned(),
                chat: group.to_owned(),
                sender: String::new(),
                ts: 101,
                kind: "system".to_owned(),
                text: "Disappearing messages updated".to_owned(),
                ..Message::default()
            })
            .unwrap();
        store
            .add_message(&Message {
                id: "m2".to_owned(),
                chat: group.to_owned(),
                sender: "905554445566@s.whatsapp.net".to_owned(),
                receipt_sender: String::new(),
                ts: 102,
                kind: "text".to_owned(),
                text: "world".to_owned(),
                ..Message::default()
            })
            .unwrap();

        // unread_incoming skips system rows and returns wire @lid sender when present.
        let unread = store.unread_incoming(group, 2).unwrap();
        assert_eq!(
            unread,
            vec![
                ("m2".to_owned(), "905554445566@s.whatsapp.net".to_owned()),
                ("m1".to_owned(), "100000000000001@lid".to_owned()),
            ]
        );
        assert_eq!(
            store.receipt_sender(group, "m1").as_deref(),
            Some("100000000000001@lid")
        );
        assert_eq!(
            store.receipt_sender(group, "m2").as_deref(),
            Some("905554445566@s.whatsapp.net")
        );

        // Queue -> partial finish -> remaining -> clear.
        store.queue_read_receipts(group, &unread).unwrap();
        let (chat, pending) = store.next_pending_read_receipts().unwrap().unwrap();
        assert_eq!(chat, group);
        assert_eq!(pending.len(), 2);

        store
            .finish_read_receipts(group, &["m2".to_owned()])
            .unwrap();
        let (_, remaining) = store.next_pending_read_receipts().unwrap().unwrap();
        assert_eq!(
            remaining,
            vec![("m1".to_owned(), "100000000000001@lid".to_owned())]
        );

        store.clear_read_receipts(group).unwrap();
        assert!(store.next_pending_read_receipts().unwrap().is_none());

        // Merging a LID DM into its PN chat migrates queued read receipts too.
        let dm_lid = "200000000000002@lid";
        let dm_pn = "905557778899@s.whatsapp.net";
        store.touch_chat(dm_lid, Some("Ali"), 200, 1).unwrap();
        store
            .queue_read_receipts(dm_lid, &[("dm1".to_owned(), String::new())])
            .unwrap();
        store.merge_chat(dm_lid, dm_pn).unwrap();
        let (merged_chat, merged_ids) = store.next_pending_read_receipts().unwrap().unwrap();
        assert_eq!(merged_chat, dm_pn);
        assert_eq!(merged_ids, vec![("dm1".to_owned(), String::new())]);
    }

    #[test]
    fn export_attachments_tab_includes_all_media_kinds() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let chat = "123@s.whatsapp.net";
        let kinds = [
            ("m1", "image"),
            ("m2", "video"),
            ("m3", "ptv"),
            ("m4", "document"),
            ("m5", "audio"),
            ("m6", "text"),
            ("m7", "sticker"),
        ];
        for (idx, (id, kind)) in kinds.iter().enumerate() {
            store
                .add_message(&Message {
                    id: (*id).to_owned(),
                    chat: chat.to_owned(),
                    ts: 1000 + idx as i64,
                    kind: (*kind).to_owned(),
                    ..Message::default()
                })
                .unwrap();
        }
        let exported = store.attachments(chat, "export", None, 50).unwrap();
        let ids: Vec<&str> = exported.iter().map(|m| m.id.as_str()).collect();
        assert_eq!(ids, vec!["m5", "m4", "m3", "m2", "m1"]);
        let audio = store.attachments(chat, "audio", None, 50).unwrap();
        assert_eq!(audio.len(), 1);
        assert_eq!(audio[0].id, "m5");
    }

    #[test]
    fn normalize_hosted_chats_migrates_hosted_and_aliased_rows() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let hosted_lid = "100000000000001@hosted.lid";
        let lid = "100000000000001@lid";
        let pn = "905551112233@s.whatsapp.net";
        let hosted_pn = "905551112244@hosted";
        let target_pn = "905551112244@s.whatsapp.net";
        let unaliased_hosted_lid = "100000000000002@hosted.lid";
        let unaliased_lid = "100000000000002@lid";

        store.set_alias(lid, pn).unwrap();
        store
            .touch_chat(hosted_lid, Some("Sample Cafe"), 100, 1)
            .unwrap();
        store.set_name(hosted_lid, "Sample Cafe").unwrap();
        store.set_chat_details(hosted_lid, "{}").unwrap();
        store.set_avatar(hosted_lid, "").unwrap();
        store
            .add_message(&Message {
                id: "m1".to_owned(),
                chat: hosted_lid.to_owned(),
                ts: 100,
                kind: "text".to_owned(),
                text: "hello".to_owned(),
                ..Message::default()
            })
            .unwrap();
        store
            .touch_chat(hosted_pn, Some("Sample Shop"), 200, 0)
            .unwrap();
        store
            .touch_chat(unaliased_hosted_lid, Some("Sample Studio"), 300, 0)
            .unwrap();

        let moved = store.normalize_hosted_chats().unwrap();
        assert_eq!(moved, 3);
        assert!(!store.has_chat(hosted_lid));
        assert!(store.has_chat(pn));
        assert_eq!(store.name(pn).as_deref(), Some("Sample Cafe"));
        assert!(store.chat_details(hosted_lid).is_none());
        assert_eq!(store.messages(pn, 10).unwrap().len(), 1);
        assert!(!store.has_chat(hosted_pn));
        assert!(store.has_chat(target_pn));
        assert!(!store.has_chat(unaliased_hosted_lid));
        assert!(store.has_chat(unaliased_lid));

        // Self-merge must be a no-op and never delete the chat's messages.
        store.merge_chat(pn, pn).unwrap();
        assert_eq!(store.messages(pn, 10).unwrap().len(), 1);
    }

    #[test]
    fn merge_chat_and_receipts_short_circuit_and_migrate() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let lid = "100000000000099@lid";
        let pn = "905551112233@s.whatsapp.net";
        let group = "120363000000099@g.us";

        // Empty `from` takes the indexed short-circuit path cleanly.
        store.merge_chat(lid, pn).unwrap();
        store.merge_receipts(lid, pn).unwrap();
        assert!(!store.has_chat(pn));

        // Populate every hot table referencing `lid`, then merge into `pn`.
        store.touch_chat(lid, Some("Ada"), 100, 1).unwrap();
        store
            .add_message(&Message {
                id: "m1".to_owned(),
                chat: lid.to_owned(),
                ts: 100,
                kind: "text".to_owned(),
                text: "hi".to_owned(),
                ..Message::default()
            })
            .unwrap();
        store.add_group_receipt(group, "g1", lid, 2, 120).unwrap();
        store
            .add_call(&Call {
                id: "c1".to_owned(),
                peer: lid.to_owned(),
                ts: 130,
                video: false,
                from_me: false,
                result: "missed".to_owned(),
                duration: 0,
                ..Call::default()
            })
            .unwrap();

        store.merge_chat(lid, pn).unwrap();
        store.merge_receipts(lid, pn).unwrap();

        assert!(!store.has_chat(lid));
        assert!(store.has_chat(pn));
        assert_eq!(store.messages(pn, 10).unwrap().len(), 1);
        let receipts = store.receipts(group, "g1").unwrap();
        assert_eq!(receipts.len(), 1);
        assert_eq!(receipts[0].id, pn);
        let calls = store.calls(10).unwrap();
        assert_eq!(calls.len(), 1);
        assert_eq!(calls[0].peer, pn);
    }

    /// A place for an archive of a test's own, on disk.
    fn archive_dir(name: &str) -> std::path::PathBuf {
        let dir = std::env::temp_dir().join(format!("winzap-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn written(id: &str, text: &str) -> Message {
        Message {
            id: id.to_owned(),
            chat: "905551112233@s.whatsapp.net".to_owned(),
            ts: 100,
            kind: "text".to_owned(),
            text: text.to_owned(),
            ..Message::default()
        }
    }

    /// Which messages a search for some words finds.
    fn found(store: &Store, words: &str) -> Vec<String> {
        let mut ids: Vec<String> = store
            .search(words, None, 100, |text, _| text.to_owned())
            .unwrap()
            .into_iter()
            .map(|found| found.1)
            .collect();
        ids.sort();
        ids
    }

    /// The index holds the messages up to where it says it does, word for
    /// word, and nothing else.
    fn assert_index_right(store: &Store) {
        let upto = store.index_upto.get().unwrap_or(i64::MAX);
        let count =
            |sql: &str| -> i64 { store.db.query_row(sql, [upto], |row| row.get(0)).unwrap() };
        assert_eq!(
            count("SELECT COUNT(*) FROM messages_fts_docsize WHERE id <= ?1"),
            count("SELECT COUNT(*) FROM messages WHERE rowid <= ?1"),
        );
        assert_eq!(
            count("SELECT COUNT(*) FROM messages_fts_docsize WHERE id > ?1"),
            0
        );
        if store.index_upto.get().is_none() {
            store
                .db
                .execute_batch(
                    "INSERT INTO messages_fts(messages_fts, rank) VALUES('integrity-check', 1);",
                )
                .unwrap();
        }
    }

    #[test]
    fn a_search_finds_words_with_and_without_their_accents() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for (id, text) in [
            ("a", "Yarın GÖRÜŞÜRÜZ, iyi akşamlar"),
            ("b", "yarin gorusuruz"),
            ("c", "Isparta'da kar yağıyor"),
            ("d", "À bientôt, garçon"),
            // Each accent after its letter.
            ("e", "go\u{0308}ru\u{0308}s\u{0327}u\u{0308}ru\u{0308}z"),
            ("f", "ne oldu"),
            ("g", "telefonum öldü"),
        ] {
            store.add_message(&written(id, text)).unwrap();
        }
        assert_eq!(found(&store, "gorusuruz"), ["a", "b", "e"]);
        assert_eq!(found(&store, "GORUSURUZ"), ["a", "b", "e"]);
        // An accent that is asked for has to be there.
        for query in ["görüşürüz", "GORÜŞURUZ", "go\u{0308}rus"] {
            assert_eq!(found(&store, query), ["a", "e"], "{query}");
        }
        assert_eq!(found(&store, "oldu"), ["f", "g"]);
        assert_eq!(found(&store, "öldü"), ["g"]);
        assert_eq!(found(&store, "ÖL"), ["g"]);
        assert!(found(&store, "òldu").is_empty());
        assert_eq!(found(&store, "YARIN"), ["a", "b"]);
        assert_eq!(found(&store, "ısparta"), ["c"]);
        assert_eq!(found(&store, "yagiyor"), ["c"]);
        assert_eq!(found(&store, "bientot"), ["d"]);
        assert_eq!(found(&store, "garcon"), ["d"]);
        // Two letters, looked for in each message.
        assert_eq!(found(&store, "ak"), ["a"]);
        assert_eq!(found(&store, "ya"), ["a", "b", "c"]);
        assert!(found(&store, "yâ").is_empty());
        assert!(found(&store, "gorusmeyiz").is_empty());
    }

    /// The index lets go of the same accents as `searchable`: a letter it kept
    /// would leave the messages that have it unfound.
    #[test]
    fn the_index_knows_every_accent_a_search_leaves_out() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let mut wanted = Vec::new();
        for letter in ('\u{80}'..'\u{2000}').filter(|letter| letter.is_alphabetic()) {
            let plain = searchable(&letter.to_string());
            if plain.len() == 1 {
                let id = format!("{:04X}", u32::from(letter));
                store
                    .add_message(&written(&id, &format!("q{letter}{letter}x")))
                    .unwrap();
                wanted.push((id, format!("q{plain}{plain}x")));
            }
        }
        assert!(wanted.len() > 400, "{}", wanted.len());
        let missed: Vec<_> = wanted
            .iter()
            .filter(|(id, query)| !found(&store, query).contains(id))
            .collect();
        assert!(missed.is_empty(), "{missed:?}");
    }

    #[test]
    fn an_index_with_accents_is_made_anew_without_them() {
        let dir = std::env::temp_dir().join(format!("winzap-accents-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("archive.db");
        {
            let store = Store::open(&path).unwrap();
            store
                .db
                .execute_batch(
                    "DROP TABLE messages_fts;
                     CREATE VIRTUAL TABLE messages_fts USING fts5(
                         text, caption, file_name,
                         content='messages', content_rowid='rowid', tokenize='trigram'
                     );",
                )
                .unwrap();
            for n in 0..5 {
                store
                    .add_message(&written(&format!("old{n}"), "Görüşürüz"))
                    .unwrap();
            }
            assert!(found(&store, "gorusuruz").is_empty());
        }
        {
            // Found before the new index has them, and after a stop halfway.
            let store = Store::open(&path).unwrap();
            assert!(store.index_behind());
            assert_eq!(found(&store, "gorusuruz").len(), 5);
            assert!(store.index_more(2).unwrap());
            store
                .edit(&written("", "").chat, "old0", &written("", "Şeker"))
                .unwrap();
            assert_eq!(found(&store, "gorusuruz").len(), 4);
        }
        let store = Store::open(&path).unwrap();
        assert!(store.index_behind());
        store.add_message(&written("new", "gorüşuruz")).unwrap();
        while store.index_more(2).unwrap() {}
        assert_index_right(&store);
        assert_eq!(found(&store, "gorusuruz").len(), 5);
        assert_eq!(found(&store, "seker"), ["old0"]);
        drop(store);
        // It is done once.
        assert!(!Store::open(&path).unwrap().index_behind());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn the_index_catches_up_after_a_history() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.add_message(&written("old", "budget of May")).unwrap();
        store
            .add_message(&written("gone", "budget of June"))
            .unwrap();
        store.let_index_wait().unwrap();
        for n in 0..5 {
            store
                .add_message(&written(&format!("new{n}"), "budget from the phone"))
                .unwrap();
        }
        // All are found while it is behind, and it follows what it has.
        assert_eq!(found(&store, "budget").len(), 7);
        assert_index_right(&store);
        for (id, text) in [("old", "budget of July"), ("new3", "nothing at all")] {
            store
                .db
                .execute("UPDATE messages SET text = ?2 WHERE id = ?1", [id, text])
                .unwrap();
        }
        store
            .db
            .execute("DELETE FROM messages WHERE id IN ('gone', 'new1')", [])
            .unwrap();
        assert_index_right(&store);

        // A turn that fails changes nothing: messages can still go and change.
        store.db.execute_batch("PRAGMA query_only = 1").unwrap();
        assert!(store.index_more(2).is_err());
        store.db.execute_batch("PRAGMA query_only = 0").unwrap();
        assert!(store.index_behind());
        store
            .add_message(&written("short", "not for long"))
            .unwrap();
        store
            .db
            .execute("DELETE FROM messages WHERE id = 'short'", [])
            .unwrap();
        assert_index_right(&store);

        // A few at a time, with messages coming in between.
        assert!(store.index_more(2).unwrap());
        assert_index_right(&store);
        store.add_message(&written("live", "budget, live")).unwrap();
        assert_eq!(
            found(&store, "budget"),
            ["live", "new0", "new2", "new4", "old"]
        );
        while store.index_more(2).unwrap() {
            assert_index_right(&store);
        }
        assert!(!store.index_behind());
        assert_eq!(store.meta(INDEX_UPTO), None);
        assert_index_right(&store);
        assert_eq!(
            found(&store, "budget"),
            ["live", "new0", "new2", "new4", "old"]
        );

        // And from then on every message, as before.
        store
            .add_message(&written("after", "budget after"))
            .unwrap();
        assert!(found(&store, "budget after") == ["after"]);
        assert_index_right(&store);
    }

    #[test]
    fn the_index_goes_on_after_a_crash() {
        let dir = archive_dir("index-crash-test");
        let path = dir.join("archive.db");
        {
            let store = Store::open(&path).unwrap();
            store.add_message(&written("old", "budget of May")).unwrap();
            store.let_index_wait().unwrap();
            for n in 0..6 {
                store
                    .add_message(&written(&format!("new{n}"), "budget from the phone"))
                    .unwrap();
            }
            assert!(store.index_more(2).unwrap());
            // Closed here without a word.
        }
        let store = Store::open(&path).unwrap();
        assert!(store.index_behind());
        assert_index_right(&store);
        assert_eq!(found(&store, "budget").len(), 7);
        while store.index_more(2).unwrap() {}
        assert_index_right(&store);
        assert_eq!(found(&store, "budget").len(), 7);
        drop(store);

        // An archive a build left with the whole index to be made anew.
        {
            let store = Store::open(&path).unwrap();
            store
                .db
                .set_db_config(
                    rusqlite::config::DbConfig::SQLITE_DBCONFIG_ENABLE_TRIGGER,
                    false,
                )
                .unwrap();
            store
                .add_message(&written("unseen", "budget unseen"))
                .unwrap();
            store.set_meta("fts_dirty", "1").unwrap();
        }
        let store = Store::open(&path).unwrap();
        assert_eq!(store.meta("fts_dirty"), None);
        assert_index_right(&store);
        assert!(found(&store, "unseen") == ["unseen"]);
        drop(store);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn logging_out_during_a_history_leaves_nothing() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.add_message(&written("old", "budget of May")).unwrap();
        store.let_index_wait().unwrap();
        for n in 0..300 {
            store
                .add_message(&written(
                    &format!("new{n}"),
                    "a longer message of the phone's",
                ))
                .unwrap();
        }
        store.index_more(100).unwrap();
        store.clear().unwrap();
        assert!(store.is_empty());
        let left: i64 = store
            .db
            .query_row("SELECT COUNT(*) FROM messages", [], |row| row.get(0))
            .unwrap();
        assert_eq!(left, 0);
        assert!(!store.index_behind());
        // The next account's are found.
        store
            .add_message(&written("next", "budget of another"))
            .unwrap();
        assert!(found(&store, "budget") == ["next"]);
        assert_index_right(&store);
    }
}

#[cfg(test)]
mod timing {
    use super::*;

    #[test]
    #[ignore]
    fn tags_in_a_big_group() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        store.begin().unwrap();
        for i in 0..50_000 {
            let message = Message {
                id: format!("m{i}"),
                chat: "1@g.us".to_owned(),
                sender: format!("{}@s.whatsapp.net", i % 40),
                ts: i,
                kind: "text".to_owned(),
                text: "hi".to_owned(),
                sender_label: if i % 1000 == 0 {
                    "tag".to_owned()
                } else {
                    String::new()
                },
                ..Message::default()
            };
            store.add_message(&message).unwrap();
        }
        store.db.execute_batch("COMMIT").unwrap();
        let start = std::time::Instant::now();
        for i in 0..300 {
            let _ = store.member_label("1@g.us", &format!("{}@s.whatsapp.net", 100 + i % 40));
        }
        let _ = store.member_labels("1@g.us");
        println!("300 lookups and the whole list: {:?}", start.elapsed());
    }

    #[test]
    #[ignore]
    fn bulk_history_sqlcipher_benchmark() {
        let dir = std::env::temp_dir().join(format!("winzap-bench-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let key = crate::vault::DbKey::for_tests(42);
        let total = 20_000i64;
        let make_msg = |i: i64| Message {
            id: format!("m{i}"),
            chat: format!("90555000{:04}@s.whatsapp.net", i % 100),
            sender: format!("90555000{:04}@s.whatsapp.net", i % 100),
            ts: 1_700_000_000 + i,
            kind: "text".to_owned(),
            text: format!(
                "Sample conversation message number {i} discussing schedule updates and project notes"
            ),
            ..Message::default()
        };

        // Baseline: 400-row slices with live FTS5 triggers.
        let base_path = dir.join("baseline.db");
        let base_start = std::time::Instant::now();
        {
            let store = Store::open_encrypted(&base_path, &key).unwrap();
            for chunk in (0..total).step_by(400) {
                store.begin().unwrap();
                for i in chunk..(chunk + 400).min(total) {
                    let msg = make_msg(i);
                    let _ = store.touch_chat(&msg.chat, None, msg.ts, 0);
                    store.add_message(&msg).unwrap();
                }
                store.commit().unwrap();
            }
        }
        let base_elapsed = base_start.elapsed();

        // Optimized: 1000-row slices with hints, and the search index after them.
        let opt_path = dir.join("optimized.db");
        let opt_start = std::time::Instant::now();
        {
            let store = Store::open_encrypted(&opt_path, &key).unwrap();
            store.let_index_wait().unwrap();
            let hints = store.add_message_hints();
            for chunk in (0..total).step_by(1000) {
                store.begin().unwrap();
                for i in chunk..(chunk + 1000).min(total) {
                    let msg = make_msg(i);
                    let _ = store.touch_chat(&msg.chat, None, msg.ts, 0);
                    store.add_message_with_hints(&msg, hints).unwrap();
                }
                store.commit().unwrap();
            }
            let index_start = std::time::Instant::now();
            let mut longest = std::time::Duration::ZERO;
            loop {
                let turn = std::time::Instant::now();
                let more = store.index_more(1000).unwrap();
                longest = longest.max(turn.elapsed());
                if !more {
                    break;
                }
            }
            println!(
                "search index for {total} msgs: {:?}, the longest turn {longest:?}",
                index_start.elapsed()
            );
        }
        let opt_elapsed = opt_start.elapsed();
        println!(
            "{total} encrypted msgs: baseline={base_elapsed:?}, stored+indexed={opt_elapsed:?} ({:.2}x faster)",
            base_elapsed.as_secs_f64() / opt_elapsed.as_secs_f64()
        );
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn backup_respects_delete_for_me_and_forged_early_revokes_cannot_overwrite_genuine_sender() {
        let chat = "905551112233@s.whatsapp.net";
        let alice = "905551112233@s.whatsapp.net";
        let bob = "905551112244@s.whatsapp.net";
        let msg = |id: &str, sender: &str, ts: i64| Message {
            id: id.into(),
            chat: chat.into(),
            sender: sender.into(),
            ts,
            kind: "text".into(),
            text: format!("body-{id}"),
            ..Message::default()
        };

        // Backup contains m1 and m2.
        let plain = super::tests::backed_up("deleted_for_me", |source| {
            source.add_message(&msg("m1", alice, 10)).unwrap();
            source.add_message(&msg("m2", alice, 20)).unwrap();
        });

        // Live archive deleted m2 for me, and received Alice's genuine early revoke for m3
        // followed by Bob's forged early revoke for m3.
        let mut here = Store::open(Path::new(":memory:")).unwrap();
        here.mark_gone(chat, "m2", None, "").unwrap();
        // A later revoke must not overwrite Delete-for-Me either.
        here.mark_gone(chat, "m2", Some("This message was deleted"), "")
            .unwrap();
        here.mark_gone(chat, "m3", Some("This message was deleted"), alice)
            .unwrap();
        here.mark_gone(chat, "m3", Some("This message was deleted"), bob)
            .unwrap();

        let (added_msgs, _) = here.import_snapshot(&plain, &|_| false).unwrap();
        assert_eq!(added_msgs, 1);
        assert!(here.message(chat, "m1").is_some());
        assert!(here.message(chat, "m2").is_none());

        // When Alice's m3 finally arrives, her early revoke still applies despite Bob's forgery.
        here.add_message(&msg("m3", alice, 30)).unwrap();
        assert_eq!(here.message(chat, "m3").unwrap().kind, "revoked");
    }

    #[test]
    fn merge_chat_migrates_early_edits_and_nul_search_does_not_fail() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let lid = "123456@lid";
        let pn = "905551112233@s.whatsapp.net";
        store.keep_early_edit(lid, "e1", pn, &[1, 2, 3]).unwrap();
        store.merge_chat(lid, pn).unwrap();
        assert!(store.take_early_edit(lid, "e1").is_none());
        assert_eq!(
            store.take_early_edit(pn, "e1"),
            Some((pn.to_owned(), vec![1, 2, 3]))
        );

        // NUL-only 3+ char search must fall back cleanly rather than feeding empty MATCH to FTS5.
        let hits = store
            .search("\0\0\0", None, 10, |text, _| text.to_owned())
            .unwrap();
        assert!(hits.is_empty());
    }

    #[test]
    fn locked_chats_are_excluded_from_global_search_starred_and_picker_unless_unlocked() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let open_chat = "905551112233@s.whatsapp.net";
        let locked_chat = "905551112244@s.whatsapp.net";
        store.touch_chat(open_chat, Some("Open"), 10, 0).unwrap();
        store
            .touch_chat(locked_chat, Some("Secret"), 20, 0)
            .unwrap();
        store.set_locked(locked_chat, true).unwrap();

        let add = |chat: &str, id: &str, kind: &str, text: &str, path: &str, media: Vec<u8>| {
            store
                .add_message(&Message {
                    id: id.into(),
                    chat: chat.into(),
                    ts: 100,
                    kind: kind.into(),
                    text: text.into(),
                    media_path: path.into(),
                    media,
                    starred: kind == "text",
                    ..Message::default()
                })
                .unwrap();
        };
        add(
            open_chat,
            "o-txt",
            "text",
            "secret keyword",
            "/tmp/o.txt",
            Vec::new(),
        );
        add(
            locked_chat,
            "l-txt",
            "text",
            "secret keyword",
            "/tmp/l.txt",
            Vec::new(),
        );
        add(
            open_chat,
            "o-doc",
            "document",
            "plan",
            "/tmp/o.pdf",
            Vec::new(),
        );
        add(
            locked_chat,
            "l-doc",
            "document",
            "plan",
            "/tmp/l.pdf",
            Vec::new(),
        );
        add(open_chat, "o-aud", "audio", "", "/tmp/o.ogg", Vec::new());
        add(locked_chat, "l-aud", "audio", "", "/tmp/l.ogg", Vec::new());
        add(open_chat, "o-stk", "sticker", "", "", vec![1]);
        add(locked_chat, "l-stk", "sticker", "", "", vec![2]);

        let raw = |text: &str, _: &[String]| text.to_owned();
        // Cross-chat FTS search excludes locked chat when locked=false, includes when locked=true.
        let closed_hits = store
            .search_filtered("secret", None, SearchFilter::default(), 10, raw)
            .unwrap();
        assert_eq!(closed_hits.len(), 1);
        assert_eq!(closed_hits[0].1, "o-txt");
        let open_hits = store
            .search_filtered(
                "secret",
                None,
                SearchFilter {
                    locked: true,
                    ..Default::default()
                },
                10,
                raw,
            )
            .unwrap();
        assert_eq!(open_hits.len(), 2);

        // Short/kind-filtered cross-chat fast path excludes locked chat when locked=false.
        let doc_hits = store
            .search_filtered(
                "",
                None,
                SearchFilter {
                    kind: Some("document"),
                    ..Default::default()
                },
                10,
                raw,
            )
            .unwrap();
        assert_eq!(doc_hits.len(), 1);
        assert_eq!(doc_hits[0].1, "o-doc");

        // Voice transcript search excludes locked chat when locked=false.
        let voices = vec![
            (open_chat.to_owned(), "o-aud".to_owned()),
            (locked_chat.to_owned(), "l-aud".to_owned()),
        ];
        let voice_hits = store
            .voice_messages(&voices, None, SearchFilter::default())
            .unwrap();
        assert_eq!(voice_hits.len(), 1);
        assert_eq!(voice_hits[0].1, "o-aud");

        // Global starred excludes locked chat when locked=false, includes when locked=true.
        assert_eq!(store.starred("", 10, false).unwrap().len(), 1);
        assert_eq!(store.starred("", 10, true).unwrap().len(), 2);

        // Sticker/GIF picker excludes locked chat when include_locked=false.
        assert_eq!(
            store
                .media_of_kind("sticker", 10, false, false)
                .unwrap()
                .len(),
            1
        );
        assert_eq!(
            store
                .media_of_kind("sticker", 10, false, true)
                .unwrap()
                .len(),
            2
        );

        // What takes room is all of it, the locked chat's told apart, and
        // deleting all of it leaves nothing of that either.
        let entries = store.downloaded_media_entries().unwrap();
        assert_eq!(entries.len(), 6);
        assert!(entries.iter().all(|e| e.locked == (e.chat == locked_chat)));
        let cleared = store
            .clear_media_paths(None, None, |p| p.starts_with("/tmp/"))
            .unwrap();
        assert_eq!(cleared.len(), 6);
        assert!(store.downloaded_media_entries().unwrap().is_empty());
    }
}
