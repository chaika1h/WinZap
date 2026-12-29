//! What a WhatsApp message is, as the archive keeps and shows it: its
//! kind, text or label, picture details, quote and mentions.

use super::*;

/// A message as the archive keeps it, minus who sent it and when: its text
/// or label, and for a photo or sticker, its picture's details. `None` for
/// messages that are not content.
pub(super) fn content(message: &wa::Message) -> Option<Message> {
    // Companion messages (HD image/video dual-uploads, HEVC variants, motion
    // photos, event cover images, etc.) belong to a parent message and must
    // not be rendered as a second standalone bubble.
    if is_non_album_association(message) {
        return None;
    }
    // A photo or video sent in an album, an animated sticker, words behind
    // a spoiler, a newer poll: each comes wrapped, and shows as what is
    // inside (the album's photos were dropped before).
    if let Some(inner) = wrapped(message) {
        let mut shown = content(inner)?;
        if shown.album.is_empty() {
            shown.album = album_of(message);
        }
        return Some(shown);
    }
    // A view once photo, video or voice message: only the phone opens it,
    // as WhatsApp's linked devices show.
    if is_view_once(message) {
        return Some(Message {
            kind: "view_once".to_owned(),
            text: VIEW_ONCE_LABEL.to_owned(),
            ..Message::default()
        });
    }
    // A message this device couldn't read (yet): WhatsApp's "Waiting for
    // this message", until the phone sends it again.
    if message.placeholder_message.is_set() {
        return Some(Message {
            kind: "waiting".to_owned(),
            text: WAITING_LABEL.to_owned(),
            ..Message::default()
        });
    }
    let mut shown = picture_or_text(message)?;
    // A business's buttons, under its message.
    shown.buttons = super::business::buttons_json(message.get_base_message());
    shown.album = album_of(message);
    if let Some(context) = message.context_info() {
        // Sent where messages disappear: how long it lasts.
        shown.expiration = context.expiration.unwrap_or(0);
        shown.mentions = context.mentioned_jid.clone();
        shown.forwarded =
            context.is_forwarded == Some(true) || context.forwarding_score.unwrap_or(0) > 0;
        // The sender's tag in the group, sent with each message.
        shown.sender_label = context
            .member_label
            .as_option()
            .and_then(|label| label.label.clone())
            .unwrap_or_default();
        if let Some(id) = context.stanza_id.as_deref().filter(|id| !id.is_empty()) {
            shown.quote_id = id.to_owned();
            shown.quote_sender = context.participant.clone().unwrap_or_default();
            if let Some(quoted) = context.quoted_message.as_option() {
                shown.quote_text = describe(quoted)
                    .or_else(|| album_label(quoted))
                    .unwrap_or_default();
                let (kind, thumb) = quoted_media(quoted);
                shown.quote_kind = kind;
                shown.quote_thumb = thumb;
                shown.quote_duration = quoted_length(quoted);
                // One card of several answered: that one, not all of them.
                if let Some((text, thumb)) =
                    super::shop::answered_card(message.get_base_message(), quoted)
                {
                    shown.quote_text = text;
                    shown.quote_kind = if thumb.is_empty() { "" } else { "image" }.to_owned();
                    shown.quote_thumb = thumb;
                }
            }
        }
    }
    shown.proto = message.encode_to_vec();
    Some(shown)
}

/// Kind and small preview picture of a quoted message, so reply bubbles can
/// show the media being answered (photo, video, GIF, sticker, document,
/// location, or link preview) without leaking view-once content.
pub(super) fn quoted_media(message: &wa::Message) -> (String, Vec<u8>) {
    if let Some(inner) = wrapped(message) {
        return quoted_media(inner);
    }
    if is_view_once(message) {
        return ("view_once".to_owned(), Vec::new());
    }
    let base = message.get_base_message();
    if let Some(image) = base.image_message.as_option() {
        return (
            "image".to_owned(),
            image.jpeg_thumbnail.clone().unwrap_or_default(),
        );
    }
    if let Some(ptv) = base.ptv_message.as_option() {
        return (
            "ptv".to_owned(),
            ptv.jpeg_thumbnail.clone().unwrap_or_default(),
        );
    }
    if let Some(video) = base.video_message.as_option() {
        let kind = if video.gif_playback == Some(true) {
            "gif"
        } else {
            "video"
        };
        return (
            kind.to_owned(),
            video.jpeg_thumbnail.clone().unwrap_or_default(),
        );
    }
    if let Some(sticker) = base.sticker_message.as_option() {
        return (
            "sticker".to_owned(),
            sticker.png_thumbnail.clone().unwrap_or_default(),
        );
    }
    if base.audio_message.is_set() {
        return ("audio".to_owned(), Vec::new());
    }
    if let Some(document) = base.document_message.as_option() {
        return (
            "document".to_owned(),
            document.jpeg_thumbnail.clone().unwrap_or_default(),
        );
    }
    if let Some(location) = base.location_message.as_option() {
        return (
            "location".to_owned(),
            location.jpeg_thumbnail.clone().unwrap_or_default(),
        );
    }
    if let Some(live) = base.live_location_message.as_option() {
        return (
            "location".to_owned(),
            live.jpeg_thumbnail.clone().unwrap_or_default(),
        );
    }
    if base.contact_message.is_set() || base.contacts_array_message.is_set() {
        return ("contact".to_owned(), Vec::new());
    }
    if let Some(album) = base.album_message.as_option() {
        // Its preview is its first photo's, if the archive has that.
        let only_videos =
            album.expected_image_count.unwrap_or(0) == 0 && album.expected_video_count > Some(0);
        let kind = if only_videos { "video" } else { "image" };
        return (kind.to_owned(), Vec::new());
    }
    if let Some(extended) = base.extended_text_message.as_option()
        && let Some(thumb) = extended
            .jpeg_thumbnail
            .as_ref()
            .filter(|bytes| !bytes.is_empty())
    {
        return ("link".to_owned(), thumb.clone());
    }
    // A business's photo, video or document over its words.
    if let Some(attached) = super::shop::attached(base) {
        use super::shop::Attached;
        let (kind, thumb) = match attached {
            Attached::Image(image) => ("image", &image.jpeg_thumbnail),
            Attached::Video(video) => ("video", &video.jpeg_thumbnail),
            Attached::Document(document) => ("document", &document.jpeg_thumbnail),
        };
        return (kind.to_owned(), thumb.clone().unwrap_or_default());
    }
    let kind = card_kind(base);
    if kind != "text" {
        return (kind.to_owned(), card_picture(base));
    }
    (String::new(), Vec::new())
}

/// A quoted voice message's length in seconds; 0 for anything else, one to
/// be heard once included.
fn quoted_length(message: &wa::Message) -> u32 {
    if let Some(inner) = wrapped(message) {
        return quoted_length(inner);
    }
    if is_view_once(message) {
        return 0;
    }
    message
        .get_base_message()
        .audio_message
        .as_option()
        .and_then(|audio| audio.seconds)
        .unwrap_or(0)
}

/// The small picture of a product or an order.
fn card_picture(base: &wa::Message) -> Vec<u8> {
    super::shop::Shown::picture(base)
        .and_then(|image| image.jpeg_thumbnail.clone())
        .or_else(|| {
            base.order_message
                .as_option()
                .and_then(|order| order.thumbnail.clone())
        })
        .unwrap_or_default()
}

/// Extracts `(quote_kind, quote_thumb)` from a reply's encoded `proto`, used as
/// a fallback for archived replies whose original message isn't in the store.
pub(super) fn quoted_media_from_proto(proto: &[u8]) -> Option<(String, Vec<u8>)> {
    let message = wa::Message::decode_from_slice(proto).ok()?;
    let inner = wrapped(&message).unwrap_or(&message);
    let quoted = inner.context_info()?.quoted_message.as_option()?;
    let (kind, thumb) = quoted_media(quoted);
    (!kind.is_empty() || !thumb.is_empty()).then_some((kind, thumb))
}

/// `quoted_length` from a reply's encoded `proto`.
pub(super) fn quoted_length_from_proto(proto: &[u8]) -> u32 {
    let Ok(message) = wa::Message::decode_from_slice(proto) else {
        return 0;
    };
    let inner = wrapped(&message).unwrap_or(&message);
    inner
        .context_info()
        .and_then(|context| context.quoted_message.as_option())
        .map_or(0, quoted_length)
}

/// The page on a map that came with a place, or with an event's: what its
/// sender's phone wrote there, and empty for most.
pub(super) fn place_page(original: &Original) -> String {
    const LONGEST: usize = 2_000;
    let Some(message) = original_message(original) else {
        return String::new();
    };
    let base = message.get_base_message();
    let place = base.location_message.as_option().or_else(|| {
        let event = base.event_message.as_option()?;
        event.location.as_option()
    });
    place
        .and_then(|place| place.url.clone())
        .filter(|url| url.len() <= LONGEST)
        .unwrap_or_default()
}

/// The message to quote or forward: as WhatsApp sent it when the archive
/// has that, else rebuilt from a text or a picture archived before it was
/// kept. `None` for anything else.
pub(super) fn original_message(original: &Original) -> Option<wa::Message> {
    if !original.proto.is_empty() {
        return wa::Message::decode_from_slice(&original.proto).ok();
    }
    let mut message = wa::Message::default();
    match original.kind.as_str() {
        "text" if !original.text.is_empty() => Some(wa::Message::text(original.text.clone())),
        "image" => {
            let image = wa::message::ImageMessage::decode_from_slice(&original.media).ok()?;
            message.image_message = whatsapp_rust::waproto::protobuf::MessageField::some(image);
            Some(message)
        }
        "sticker" => {
            let sticker = wa::message::StickerMessage::decode_from_slice(&original.media).ok()?;
            message.sticker_message = whatsapp_rust::waproto::protobuf::MessageField::some(sticker);
            Some(message)
        }
        _ => None,
    }
}

/// One of our messages, once it was written to the connection, as the archive
/// is to keep it.
pub(super) fn sent_input(chat: String, sent: &whatsapp_rust::SendResult) -> Input {
    match content(&sent.message) {
        Some(shown) => Input::Sent(
            Box::new(Message {
                id: sent.message_id.to_string(),
                chat,
                from_me: true,
                ts: now(),
                status: SENT,
                ..shown
            }),
            sent.message.clone(),
        ),
        None => Input::Error("Sent, but it can't be shown here".to_owned()),
    }
}

fn of_image(image: &wa::message::ImageMessage, text: String, caption: String) -> Message {
    Message {
        text,
        kind: "image".to_owned(),
        caption,
        width: image.width.unwrap_or(0),
        height: image.height.unwrap_or(0),
        thumb: image.jpeg_thumbnail.clone().unwrap_or_default(),
        media: image.encode_to_vec(),
        ..Message::default()
    }
}

fn of_video(video: &wa::message::VideoMessage, text: String, caption: String) -> Message {
    Message {
        text,
        kind: "video".to_owned(),
        caption,
        width: video.width.unwrap_or(0),
        height: video.height.unwrap_or(0),
        thumb: video.jpeg_thumbnail.clone().unwrap_or_default(),
        duration: video.seconds.unwrap_or(0),
        file_size: video.file_length.unwrap_or(0),
        media: video.encode_to_vec(),
        // A GIF: WhatsApp sends one as a short video to loop, silent.
        gif: video.gif_playback == Some(true),
        ..Message::default()
    }
}

fn of_document(document: &wa::message::DocumentMessage, text: String, caption: String) -> Message {
    Message {
        text,
        kind: "document".to_owned(),
        caption,
        thumb: document.jpeg_thumbnail.clone().unwrap_or_default(),
        file_name: document
            .file_name
            .clone()
            .or(document.title.clone())
            .filter(|name| !name.is_empty())
            .unwrap_or_else(|| "Document".to_owned()),
        file_size: document.file_length.unwrap_or(0),
        // A document has no length: its page count goes there ("5 pages").
        duration: document.page_count.unwrap_or(0),
        media: document.encode_to_vec(),
        ..Message::default()
    }
}

pub(super) fn picture_or_text(message: &wa::Message) -> Option<Message> {
    let text = describe(message)?;
    let base = message.get_base_message();
    if let Some(image) = base.image_message.as_option() {
        let caption = image.caption.clone().unwrap_or_default();
        return Some(of_image(image, text, caption));
    }
    if let Some(video) = base.video_message.as_option() {
        let caption = video.caption.clone().unwrap_or_default();
        return Some(of_video(video, text, caption));
    }
    // A business's words under its photo, video or document: as a caption.
    if let Some(attached) = super::shop::attached(base) {
        use super::shop::Attached;
        let words = business_text(base).unwrap_or_default();
        return Some(match attached {
            Attached::Image(image) => of_image(image, text, words),
            Attached::Video(video) => of_video(video, text, words),
            Attached::Document(document) => of_document(document, text, words),
        });
    }
    // A video note: round, recorded in the chat.
    if let Some(video) = base.ptv_message.as_option() {
        return Some(Message {
            text,
            kind: "ptv".to_owned(),
            width: video.width.unwrap_or(0),
            height: video.height.unwrap_or(0),
            thumb: video.jpeg_thumbnail.clone().unwrap_or_default(),
            duration: video.seconds.unwrap_or(0),
            file_size: video.file_length.unwrap_or(0),
            media: video.encode_to_vec(),
            ..Message::default()
        });
    }
    if let Some(audio) = base.audio_message.as_option() {
        return Some(Message {
            text,
            kind: "audio".to_owned(),
            duration: audio.seconds.unwrap_or(0),
            // A voice message's loudness over time (64 values, 0 to 100):
            // kept where pictures keep their preview, for drawing.
            thumb: audio.waveform.clone().unwrap_or_default(),
            file_size: audio.file_length.unwrap_or(0),
            // A voice message, recorded in the chat, or an audio file.
            file_name: if audio.ptt.unwrap_or(false) {
                "Voice message".to_owned()
            } else {
                "Audio".to_owned()
            },
            media: audio.encode_to_vec(),
            ..Message::default()
        });
    }
    if let Some(document) = base.document_message.as_option() {
        let caption = document.caption.clone().unwrap_or_default();
        return Some(of_document(document, text, caption));
    }
    // Animated (Lottie) stickers are not pictures; they keep their label.
    if let Some(sticker) = base.sticker_message.as_option()
        && !sticker.is_lottie.unwrap_or(false)
    {
        return Some(Message {
            text,
            kind: "sticker".to_owned(),
            width: sticker.width.unwrap_or(0),
            height: sticker.height.unwrap_or(0),
            thumb: sticker.png_thumbnail.clone().unwrap_or_default(),
            // A sticker has no length: its sound's goes there, so the app
            // knows it has one.
            duration: sticker_sound_seconds(sticker),
            media: sticker.encode_to_vec(),
            ..Message::default()
        });
    }
    if let Some(preview) = link_preview(message) {
        return Some(Message {
            text,
            kind: "text".to_owned(),
            ..preview
        });
    }
    let base = message.get_base_message();
    Some(Message {
        text,
        kind: card_kind(base).to_owned(),
        ..card_details(base)
    })
}

/// What a card shows besides its words, in fields its kind has no other use
/// for: a location's place (its name and address) in `caption`, where it is
/// ("lat,long") in `file_name` and its map in `thumb`, `duration` 1 when it
/// is live; a contact's vCards in `caption` (one per contact, apart by a
/// record separator); a poll's options in `caption` (one a line) and how
/// many can be picked in `duration` (0 any number).
fn card_details(base: &wa::Message) -> Message {
    if super::shop::shown(base).is_some() {
        // The rest of it is with its buttons (`Buttons`).
        let picture = super::shop::Shown::picture(base);
        return Message {
            thumb: card_picture(base),
            width: picture.and_then(|image| image.width).unwrap_or(0),
            height: picture.and_then(|image| image.height).unwrap_or(0),
            media: picture
                .map(|image| image.encode_to_vec())
                .unwrap_or_default(),
            ..Message::default()
        };
    }
    let coords = |lat: Option<f64>, long: Option<f64>| match (lat, long) {
        (Some(lat), Some(long)) => format!("{lat:.6},{long:.6}"),
        _ => String::new(),
    };
    if let Some(location) = base.location_message.as_option() {
        let place: Vec<&str> = [location.name.as_deref(), location.address.as_deref()]
            .into_iter()
            .flatten()
            .filter(|part| !part.trim().is_empty())
            .collect();
        return Message {
            caption: place.join("\n"),
            file_name: coords(location.degrees_latitude, location.degrees_longitude),
            thumb: location.jpeg_thumbnail.clone().unwrap_or_default(),
            duration: u32::from(location.is_live == Some(true)),
            ..Message::default()
        };
    }
    if let Some(live) = base.live_location_message.as_option() {
        return Message {
            caption: live.caption.clone().unwrap_or_default(),
            file_name: coords(live.degrees_latitude, live.degrees_longitude),
            thumb: live.jpeg_thumbnail.clone().unwrap_or_default(),
            duration: 1,
            ..Message::default()
        };
    }
    if let Some(contact) = base.contact_message.as_option() {
        return Message {
            caption: contact.vcard.clone().unwrap_or_default(),
            ..Message::default()
        };
    }
    if let Some(contacts) = base.contacts_array_message.as_option() {
        return Message {
            caption: contacts
                .contacts
                .iter()
                .filter_map(|contact| contact.vcard.as_deref())
                .collect::<Vec<_>>()
                .join("\u{1e}"),
            ..Message::default()
        };
    }
    if let Some(poll) = base
        .poll_creation_message
        .as_option()
        .or(base.poll_creation_message_v2.as_option())
        .or(base.poll_creation_message_v3.as_option())
        .or(base.poll_creation_message_v5.as_option())
        .or(base.poll_creation_message_v6.as_option())
    {
        return Message {
            caption: poll_options(poll).join("\n"),
            duration: poll.selectable_options_count.unwrap_or(0),
            ..Message::default()
        };
    }
    if let Some(event) = base.event_message.as_option() {
        // Its start and end (seconds), place, address, call link and what
        // it is about, apart (the card writes the times in the language in
        // use); its place's coordinates; canceled or not.
        let place = event.location.as_option();
        let fields = [
            event.start_time.unwrap_or(0).to_string(),
            event.end_time.unwrap_or(0).to_string(),
            place
                .and_then(|place| place.name.clone())
                .unwrap_or_default(),
            place
                .and_then(|place| place.address.clone())
                .unwrap_or_default(),
            event.join_link.clone().unwrap_or_default(),
            event.description.clone().unwrap_or_default(),
        ];
        return Message {
            caption: fields.join("\u{1f}"),
            file_name: place
                .map(|place| coords(place.degrees_latitude, place.degrees_longitude))
                .unwrap_or_default(),
            duration: u32::from(event.is_canceled == Some(true)),
            ..Message::default()
        };
    }
    if let Some(call) = base.call_log_messsage.as_option() {
        // Voice, video or a group's voice chat, missed or not, and how long
        // it was (seconds; a missed one's, the group's without us). How many
        // joined goes in `width` once its sender is known (`people_in_call`).
        let voice_chat = is_voice_chat(call);
        return Message {
            caption: if call_missed(call) { "missed" } else { "" }.to_owned(),
            file_name: call_what(voice_chat, call.is_video == Some(true)).to_owned(),
            duration: u32::try_from(call.duration_secs.unwrap_or(0).max(0)).unwrap_or(u32::MAX),
            ..Message::default()
        };
    }
    Message::default()
}

/// An event's secret (which its answers are sealed with), from the
/// message as it came.
pub(super) fn event_secret(proto: &[u8]) -> Option<Vec<u8>> {
    let message = wa::Message::decode_from_slice(proto).ok()?;
    let secret = message
        .message_context_info
        .as_option()
        .and_then(|info| info.message_secret.clone())?;
    message
        .get_base_message()
        .event_message
        .is_set()
        .then_some(secret)
}

/// A poll's options, as named.
pub(super) fn poll_options(poll: &wa::message::PollCreationMessage) -> Vec<String> {
    poll.options
        .iter()
        .filter_map(|option| option.option_name.clone())
        .filter(|name| !name.is_empty())
        .collect()
}

/// A poll message's options and its secret (which its votes are sealed
/// with), from the message as it came.
pub(super) fn poll_of(proto: &[u8]) -> Option<(Vec<String>, Vec<u8>)> {
    let message = wa::Message::decode_from_slice(proto).ok()?;
    let secret = message
        .message_context_info
        .as_option()
        .and_then(|info| info.message_secret.clone())?;
    let base = message.get_base_message();
    let poll = base
        .poll_creation_message
        .as_option()
        .or(base.poll_creation_message_v2.as_option())
        .or(base.poll_creation_message_v3.as_option())
        .or(base.poll_creation_message_v5.as_option())
        .or(base.poll_creation_message_v6.as_option())?;
    Some((poll_options(poll), secret))
}

/// The options a vote's hashes name (SHA-256 of each option's name).
pub(super) fn voted_options(options: &[String], hashes: &[Vec<u8>]) -> Vec<String> {
    options
        .iter()
        .filter(|option| {
            let hash = whatsapp_rust::wacore::poll::compute_option_hash(option);
            hashes
                .iter()
                .any(|picked| picked.as_slice() == hash.as_slice())
        })
        .cloned()
        .collect()
}

/// Association metadata carried by an `associated_child_message` (on the outer
/// message, its unwrapped base, or the inner child).
fn association_of(message: &wa::Message) -> Option<&wa::MessageAssociation> {
    let base = message.get_base_message();
    let inner = base
        .associated_child_message
        .as_option()
        .and_then(|wrapper| wrapper.message.as_option());
    [Some(message), Some(base), inner]
        .into_iter()
        .flatten()
        .find_map(|msg| {
            msg.message_context_info
                .as_option()
                .and_then(|ctx| ctx.message_association.as_option())
        })
}

/// The album a photo or video came in: the id of WhatsApp's message for it,
/// which says only how many there are (each comes as a message of its own),
/// but is what an answer to all of them answers. Empty for none.
fn album_of(message: &wa::Message) -> String {
    association_of(message)
        .filter(|assoc| {
            assoc.association_type == Some(wa::message_association::AssociationType::MEDIA_ALBUM)
        })
        .and_then(|assoc| assoc.parent_message_key.as_option())
        .and_then(|key| key.id.clone())
        .unwrap_or_default()
}

/// What an answered album is called: how many photos and videos it has.
fn album_label(message: &wa::Message) -> Option<String> {
    let album = message.get_base_message().album_message.as_option()?;
    let many = |count: u32, one: &str| match count {
        1 => format!("1 {one}"),
        _ => format!("{count} {one}s"),
    };
    Some(
        match (
            album.expected_image_count.unwrap_or(0),
            album.expected_video_count.unwrap_or(0),
        ) {
            (0, 0) | (1, 0) => "📷 Photo".to_owned(),
            (0, 1) => "🎥 Video".to_owned(),
            (photos, 0) => format!("📷 {}", many(photos, "photo")),
            (0, videos) => format!("🎥 {}", many(videos, "video")),
            (photos, videos) => {
                format!("📷 {}, {}", many(photos, "photo"), many(videos, "video"))
            }
        },
    )
}

/// Whether `message` is an associated companion (HD/HEVC dual-upload, motion
/// photo, event cover image, etc.) rather than a real album child.
fn is_non_album_association(message: &wa::Message) -> bool {
    association_of(message)
        .and_then(|assoc| assoc.association_type)
        .is_some_and(|kind| kind != wa::message_association::AssociationType::MEDIA_ALBUM)
}

/// HD dual-upload media descriptor targeting an existing parent message.
pub(super) struct HdUpgrade {
    pub parent_id: String,
    pub kind: &'static str,
    pub media: Vec<u8>,
    pub width: u32,
    pub height: u32,
    pub file_size: u64,
}

/// If `message` is an HD dual-upload companion (`HD_IMAGE_DUAL_UPLOAD` or
/// `HD_VIDEO_DUAL_UPLOAD`), returns its [`HdUpgrade`] so the parent message
/// can download the HD copy in place without duplicating.
pub(super) fn hd_dual_upload(message: &wa::Message) -> Option<HdUpgrade> {
    use wa::message_association::AssociationType;
    let assoc = association_of(message)?;
    let kind = assoc.association_type?;
    if !matches!(
        kind,
        AssociationType::HD_IMAGE_DUAL_UPLOAD | AssociationType::HD_VIDEO_DUAL_UPLOAD
    ) {
        return None;
    }
    let parent_id = assoc
        .parent_message_key
        .as_option()
        .and_then(|key| key.id.as_deref())
        .filter(|id| !id.is_empty())?
        .to_owned();
    let base = message.get_base_message();
    let target = base
        .associated_child_message
        .as_option()
        .and_then(|wrapper| wrapper.message.as_option())
        .map(|inner| inner.get_base_message())
        .unwrap_or(base);
    if kind == AssociationType::HD_IMAGE_DUAL_UPLOAD
        && let Some(image) = target.image_message.as_option()
    {
        return Some(HdUpgrade {
            parent_id,
            kind: "image",
            media: image.encode_to_vec(),
            width: image.width.unwrap_or(0),
            height: image.height.unwrap_or(0),
            file_size: image.file_length.unwrap_or(0),
        });
    }
    if kind == AssociationType::HD_VIDEO_DUAL_UPLOAD
        && let Some(video) = target.video_message.as_option()
    {
        return Some(HdUpgrade {
            parent_id,
            kind: "video",
            media: video.encode_to_vec(),
            width: video.width.unwrap_or(0),
            height: video.height.unwrap_or(0),
            file_size: video.file_length.unwrap_or(0),
        });
    }
    None
}

/// The message inside a wrapper WhatsApp sends some content in: an album's
/// photo or video, an animated sticker, a spoiler, a newer poll.
fn wrapped(message: &wa::Message) -> Option<&wa::Message> {
    let base = message.get_base_message();
    if !is_non_album_association(message)
        && let Some(inner) = base
            .associated_child_message
            .as_option()
            .and_then(|wrapper| wrapper.message.as_option())
    {
        return Some(inner);
    }
    [
        &base.lottie_sticker_message,
        &base.spoiler_message,
        &base.poll_creation_message_v4,
    ]
    .into_iter()
    .find_map(|wrapper| {
        wrapper
            .as_option()
            .and_then(|inner| inner.message.as_option())
    })
}

/// What a message the engine writes the words of is (the app shows them
/// as a card): a location, a contact, a poll, an event, a group's invite, a
/// call; a product, an order, or what only the phone opens (shop.rs); "card"
/// for the rest of them; "text" for anything else.
pub(super) fn card_kind(base: &wa::Message) -> &'static str {
    if base.location_message.is_set() || base.live_location_message.is_set() {
        "location"
    } else if base.contact_message.is_set() || base.contacts_array_message.is_set() {
        "contact"
    } else if base.poll_creation_message.is_set()
        || base.poll_creation_message_v2.is_set()
        || base.poll_creation_message_v3.is_set()
        || base.poll_creation_message_v5.is_set()
        || base.poll_creation_message_v6.is_set()
    {
        "poll"
    } else if base.event_message.is_set() {
        "event"
    } else if base.group_invite_message.is_set() {
        "invite"
    } else if base.call_log_messsage.is_set() || base.scheduled_call_creation_message.is_set() {
        "call"
    } else if base.status_mention_message.is_set()
        || base.group_status_mention_message.is_set()
        || base.request_phone_number_message.is_set()
    {
        "card"
    } else {
        super::shop::shown(base).map_or("text", |shown| shown.kind())
    }
}

/// A business's message (a template, buttons, a list, an interactive
/// one) or the answer picked from one: its words, its buttons under them.
fn business_text(base: &wa::Message) -> Option<String> {
    fn lines(parts: &[Option<&str>]) -> Option<String> {
        let kept: Vec<&str> = parts
            .iter()
            .flatten()
            .map(|part| part.trim())
            .filter(|part| !part.is_empty())
            .collect();
        (!kept.is_empty()).then(|| kept.join("\n"))
    }
    if let Some(hydrated) = super::shop::hydrated(base) {
        use wa::message::template_message::hydrated_four_row_template::Title;
        let title = match &hydrated.title {
            Some(Title::HydratedTitleText(title)) => Some(title.as_str()),
            Some(Title::LocationMessage(place)) => place.name.as_deref(),
            _ => None,
        };
        return lines(&[
            title,
            hydrated.hydrated_content_text.as_deref(),
            hydrated.hydrated_footer_text.as_deref(),
        ]);
    }
    // The buttons themselves go under the message (business.rs).
    if let Some(buttons) = base.buttons_message.as_option() {
        use wa::message::buttons_message::Header;
        let title = match &buttons.header {
            Some(Header::Text(title)) => Some(title.as_str()),
            Some(Header::LocationMessage(place)) => place.name.as_deref(),
            _ => None,
        };
        return lines(&[
            title,
            buttons.content_text.as_deref(),
            buttons.footer_text.as_deref(),
        ]);
    }
    if let Some(list) = base.list_message.as_option() {
        return lines(&[
            list.title.as_deref(),
            list.description.as_deref(),
            list.footer_text.as_deref(),
        ]);
    }
    if let Some(interactive) = super::shop::interactive(base) {
        // Cards with nothing said over them: what the first one says.
        return lines(&super::shop::words(interactive)).or_else(|| {
            let first = super::shop::deck(base).into_iter().next()?;
            lines(&[Some(&first.title), Some(&first.text)])
        });
    }
    if let Some(reply) = base.buttons_response_message.as_option() {
        use wa::message::buttons_response_message::Response;
        return match &reply.response {
            Some(Response::SelectedDisplayText(text)) => lines(&[Some(text.as_str())]),
            _ => None,
        };
    }
    if let Some(reply) = base.template_button_reply_message.as_option() {
        return lines(&[reply.selected_display_text.as_deref()]);
    }
    if let Some(reply) = base.list_response_message.as_option() {
        return lines(&[reply.title.as_deref(), reply.description.as_deref()]);
    }
    if let Some(reply) = base.interactive_response_message.as_option() {
        return lines(&[reply.body.as_option().and_then(|body| body.text.as_deref())]);
    }
    None
}

/// A group's voice chat: it rings nobody, people come and go.
fn is_voice_chat(call: &wa::message::CallLogMessage) -> bool {
    call.call_type == Some(wa::message::call_log_message::CallType::VOICE_CHAT)
}

/// What a call was, as its message keeps it (`file_name`).
pub(super) fn call_what(voice_chat: bool, video: bool) -> &'static str {
    match (voice_chat, video) {
        (true, _) => "voice_chat",
        (false, true) => "video",
        (false, false) => "voice",
    }
}

/// How many were in a call: whom the phone lists as in it, and those known
/// to have been (who started it, we when we answered), listed or not. 0
/// when it lists nobody (not told), or there is only one while it still
/// goes on.
pub(super) fn joined(
    listed: impl Iterator<Item = (String, bool)>,
    known: &[&str],
    ongoing: bool,
) -> u32 {
    let mut told = false;
    let mut people = std::collections::HashSet::new();
    for (person, was_in) in listed {
        told = true;
        if was_in {
            people.insert(person);
        }
    }
    if !told {
        return 0;
    }
    for person in known.iter().filter(|person| !person.is_empty()) {
        people.insert((*person).to_owned());
    }
    match people.len() {
        1 if ongoing => 0,
        count => u32::try_from(count).unwrap_or(u32::MAX),
    }
}

/// A call's bubble with what is `told` of the call since it was `kept`, or
/// None when that says nothing new. It only learns: an answered one never
/// goes back to missed, a voice chat stays one, a video call told of as a
/// voice one (some of what tells of it doesn't say) stays video.
pub(super) fn merged_call(kept: &Message, told: &Message) -> Option<Message> {
    if kept.kind != "call" || told.kind != "call" {
        return None;
    }
    let either = |what: &str| kept.file_name == what || told.file_name == what;
    let what = call_what(either("voice_chat"), either("video"));
    let (was_missed, still_missed) = (kept.caption == "missed", told.caption == "missed");
    let missed = was_missed && still_missed && what != "voice_chat";
    let duration = match (was_missed, still_missed) {
        // Joined after all: our own length, not the group's without us.
        (true, false) if told.duration > 0 => told.duration,
        (false, true) if kept.duration > 0 => kept.duration,
        _ => kept.duration.max(told.duration),
    };
    let merged = Message {
        text: call_label(missed, what, i64::from(duration)),
        caption: if missed { "missed" } else { "" }.to_owned(),
        file_name: what.to_owned(),
        duration,
        width: kept.width.max(told.width),
        ..kept.clone()
    };
    (call_says(&merged) != call_says(kept)).then_some(merged)
}

/// What a call's bubble says of it.
fn call_says(call: &Message) -> (&str, &str, &str, u32, u32) {
    (
        &call.text,
        &call.caption,
        &call.file_name,
        call.duration,
        call.width,
    )
}

/// Once per archive: calls filed under a call's own address go.
pub(super) fn forget_call_addresses(store: &Store) {
    const DONE: &str = "call_addresses_forgotten";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    match store.forget_call_addresses() {
        Ok(count) => {
            if count > 0 {
                log::info!("{count} calls filed under the call's own address removed");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("calls filed under the call's own address not removed: {error}"),
    }
}

/// A call nobody answered: missed, turned down, failed or silenced. A voice
/// chat never is one: it rang nobody.
fn call_missed(call: &wa::message::CallLogMessage) -> bool {
    use wa::message::call_log_message::CallOutcome;
    !is_voice_chat(call)
        && matches!(
            call.call_outcome,
            Some(
                CallOutcome::MISSED
                    | CallOutcome::REJECTED
                    | CallOutcome::FAILED
                    | CallOutcome::SILENCED_BY_DND
                    | CallOutcome::SILENCED_UNKNOWN_CALLER
            )
        )
}

fn call_text(call: &wa::message::CallLogMessage) -> String {
    call_label(
        call_missed(call),
        call_what(is_voice_chat(call), call.is_video == Some(true)),
        call.duration_secs.unwrap_or(0),
    )
}

/// A call's line, as its bubble and the chat list say it: "📞 Voice call
/// (1:05)", "📹 Missed video call", "📞 Voice chat". `what` as `call_what`.
pub(super) fn call_label(missed: bool, what: &str, seconds: i64) -> String {
    let label = match (missed, what) {
        (_, "voice_chat") => "📞 Voice chat",
        (true, "video") => "📹 Missed video call",
        (true, _) => "📞 Missed voice call",
        (false, "video") => "📹 Video call",
        (false, _) => "📞 Voice call",
    };
    if seconds > 0 && !missed {
        format!("{label} ({}:{:02})", seconds / 60, seconds % 60)
    } else {
        label.to_owned()
    }
}

/// A link's preview as the sender's phone made it, kept in fields a text
/// message has no other use for: its title in `file_name`, its description
/// in `caption`, its picture in `thumb` (and its size in `width` and
/// `height`), and `duration` 1 for a video's link. `None` without one.
pub(super) fn link_preview(message: &wa::Message) -> Option<Message> {
    use wa::message::extended_text_message::PreviewType;
    let extended = message
        .get_base_message()
        .extended_text_message
        .as_option()?;
    let title = extended.title.clone().unwrap_or_default();
    let thumb = extended.jpeg_thumbnail.clone().unwrap_or_default();
    if title.trim().is_empty() && thumb.is_empty() {
        return None;
    }
    Some(Message {
        file_name: title,
        caption: extended.description.clone().unwrap_or_default(),
        thumb,
        width: extended.thumbnail_width.unwrap_or(0),
        height: extended.thumbnail_height.unwrap_or(0),
        duration: u32::from(extended.preview_type == Some(PreviewType::VIDEO)),
        ..Message::default()
    })
}

/// Once per archive: links archived before their previews were kept get
/// them from the message as it came.
pub(super) fn fill_old_link_previews(store: &Store) {
    const DONE: &str = "link_previews_filled";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.fill_link_previews(|proto| {
        let message = wa::Message::decode_from_slice(proto).ok()?;
        let preview = link_preview(&message)?;
        Some((
            preview.file_name,
            preview.caption,
            preview.thumb,
            preview.width,
            preview.height,
            preview.duration,
        ))
    });
    match result {
        Ok(count) => {
            log::info!("{count} older link previews filled in");
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older link previews not filled in: {error}"),
    }
}

/// Once per archive: businesses' messages archived before all that is in
/// them was kept (their buttons, the photo over their words, their cards)
/// are read again from the message as it came.
pub(super) fn fill_old_business(store: &Store) {
    const DONE: &str = "business_kept";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.read_texts_again(|proto| {
        let message = wa::Message::decode_from_slice(proto).ok()?;
        let base = wrapped(&message).unwrap_or(&message).get_base_message();
        let business = base.template_message.is_set()
            || base.buttons_message.is_set()
            || base.list_message.is_set()
            || base.interactive_message.is_set()
            || base.interactive_response_message.is_set();
        business.then(|| content(&message)).flatten()
    });
    match result {
        Ok(count) => {
            if count > 0 {
                log::info!("{count} older business messages read again");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older business messages not read again: {error}"),
    }
}

/// Once per archive: GIFs archived before they were told from videos are
/// marked, from the video message kept with each.
pub(super) fn fill_old_gifs(store: &Store) {
    const DONE: &str = "gifs_marked";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.mark_gifs(|media| {
        wa::message::VideoMessage::decode_from_slice(media)
            .is_ok_and(|video| video.gif_playback == Some(true))
    });
    match result {
        Ok(count) => {
            if count > 0 {
                log::info!("{count} older GIFs marked");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older GIFs not marked: {error}"),
    }
}

/// Once per archive: sound stickers archived before their sound was looked
/// for are given its length, so the app shows they have one.
pub(super) fn fill_old_sticker_sounds(store: &Store) {
    const DONE: &str = "sticker_sounds_marked";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.mark_sticker_sounds(|media| {
        wa::message::StickerMessage::decode_from_slice(media)
            .map_or(0, |sticker| sticker_sound_seconds(&sticker))
    });
    match result {
        Ok(count) => {
            if count > 0 {
                log::info!("{count} older sound stickers marked");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older sound stickers not marked: {error}"),
    }
}

/// Once per archive: disappearing messages archived before their time was
/// kept get it from the message as it came, so they go when it is up.
pub(super) fn fill_old_expiry(store: &Store) {
    const DONE: &str = "expiry_filled";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.fill_expiry(|proto| {
        let message = wa::Message::decode_from_slice(proto).ok()?;
        message.context_info()?.expiration
    });
    match result {
        Ok(count) => {
            if count > 0 {
                log::info!("{count} older disappearing messages given their time");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older disappearing messages not given their time: {error}"),
    }
}

/// Once per archive: photos and videos archived before it was kept get the
/// album they came in, and what answers an album (it showed as an answer to
/// nothing) says so and answers its first photo.
pub(super) fn fill_old_albums(store: &Store) {
    const DONE: &str = "albums_filled";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.fill_albums(
        |proto| {
            let message = wa::Message::decode_from_slice(proto).ok()?;
            Some(album_of(&message)).filter(|album| !album.is_empty())
        },
        |proto| {
            let message = wa::Message::decode_from_slice(proto).ok()?;
            let inner = wrapped(&message).unwrap_or(&message);
            let quoted = inner.context_info()?.quoted_message.as_option()?;
            Some((album_label(quoted)?, quoted_media(quoted).0))
        },
    );
    match result {
        Ok((photos, answers)) => {
            if photos + answers > 0 {
                log::info!("{photos} older photos given their album, {answers} answers to one");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older photos not given their album: {error}"),
    }
}

/// Once per archive: which answers to an album's first photo are to the whole
/// album, archived before that was kept.
pub(super) fn fill_old_album_answers(store: &Store) {
    const DONE: &str = "album_answers_filled";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.fill_album_answers(|proto| {
        wa::Message::decode_from_slice(proto).is_ok_and(|message| {
            let inner = wrapped(&message).unwrap_or(&message);
            inner
                .context_info()
                .and_then(|context| context.quoted_message.as_option())
                .and_then(album_label)
                .is_some()
        })
    });
    match result {
        Ok(_) => {
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older answers not given their album: {error}"),
    }
}

/// Once per archive: the call lines in chats whose messages disappear go as
/// those messages do (they never did, and stayed when the phone's went).
/// Where it isn't known when the timer was turned on, all of them.
pub(super) fn time_old_calls(store: &Store) {
    const DONE: &str = "calls_timed";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    match store.timed_chats() {
        Ok(chats) => {
            let count: usize = chats
                .iter()
                .map(|(chat, seconds, since)| store.time_calls(chat, *seconds, *since).unwrap_or(0))
                .sum();
            if count > 0 {
                log::info!("{count} call lines in disappearing chats given their time");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("call lines in disappearing chats not given their time: {error}"),
    }
}

/// A name's first word ("Ada" for "Ada Deniz Kaya"); a number
/// stays whole.
pub(super) fn first_name(name: &str) -> String {
    if name.starts_with('+') {
        return name.to_owned();
    }
    name.split_whitespace().next().unwrap_or(name).to_owned()
}

/// What the chat list says for media without a caption; `None` for text
/// and anything not media.
pub(super) fn media_label(kind: &str) -> Option<&'static str> {
    Some(match kind {
        "image" => "Photo",
        "video" => "Video",
        "gif" => "GIF",
        "ptv" => "Video message",
        "audio" => "Audio",
        "sticker" => "Sticker",
        _ => return None,
    })
}

/// Replaces `@user` with `@name`, but not inside a longer number: `@12`
/// leaves `@123` alone.
pub(super) fn replace_mention(text: &str, user: &str, name: &str) -> String {
    let needle = format!("@{user}");
    let mut out = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(at) = rest.find(&needle) {
        let after = &rest[at + needle.len()..];
        out.push_str(&rest[..at]);
        if after.starts_with(|c: char| c.is_ascii_digit()) {
            out.push_str(&needle);
        } else {
            out.push('@');
            out.push_str(name);
        }
        rest = after;
    }
    out.push_str(rest);
    out
}

/// Each `@` and number in `text` (five digits or more, as WhatsApp writes
/// a mention: a number or private id) becomes `@` and the name `name_of`
/// gives it; one it doesn't know stays as it is.
pub(super) fn name_numbers(text: &str, name_of: impl Fn(&str) -> Option<String>) -> String {
    let mut out = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(at) = rest.find('@') {
        out.push_str(&rest[..=at]);
        let after = &rest[at + 1..];
        let digits = after.len() - after.trim_start_matches(|c: char| c.is_ascii_digit()).len();
        let user = &after[..digits];
        match (digits >= 5).then(|| name_of(user)).flatten() {
            Some(name) => out.push_str(&name),
            None => out.push_str(user),
        }
        rest = &after[digits..];
    }
    out.push_str(rest);
    out
}

/// What a notice that tells a group's name says before it: the name, in
/// quotes, is the rest of it (a person's name can have quotes too).
const BEFORE_GROUP_NAME: [&str; 2] = ["created group \"", "changed the group name to \""];

/// The people a notice has only as a number ("+905…", or a private id's
/// digits) by the name `name_of` gives their id; a group's name stays as
/// it is.
pub(super) fn name_bare_numbers(notice: &str, name_of: impl Fn(&str) -> Option<String>) -> String {
    let words = BEFORE_GROUP_NAME
        .iter()
        .filter_map(|before| Some(notice.find(before)? + before.len()))
        .min()
        .unwrap_or(notice.len());
    let mut out = String::with_capacity(notice.len());
    let mut rest = &notice[..words];
    while let Some(at) = rest.find(|c: char| c == '+' || c.is_ascii_digit()) {
        let joined = rest[..at].ends_with(|c: char| c.is_alphanumeric());
        out.push_str(&rest[..at]);
        rest = &rest[at..];
        let plus = usize::from(rest.starts_with('+'));
        let digits = rest[plus..]
            .find(|c: char| !c.is_ascii_digit())
            .unwrap_or(rest.len() - plus);
        let (number, after) = rest.split_at(plus + digits);
        let whole = !joined && !after.starts_with(|c: char| c.is_alphanumeric());
        // A phone number, or a private id: longer than what a notice counts.
        let id = match (plus, digits) {
            (1, 7..=15) => Some("s.whatsapp.net"),
            (0, 13..=20) => Some("lid"),
            _ => None,
        }
        .filter(|_| whole)
        .map(|server| format!("{}@{server}", &number[plus..]));
        match id.and_then(|id| name_of(&id)) {
            Some(name) => out.push_str(&name),
            None => out.push_str(number),
        }
        rest = after;
    }
    out.push_str(rest);
    out.push_str(&notice[words..]);
    out
}

/// Once per archive: locations, contacts, polls and events archived as
/// plain texts (their words written here) become what they are, so the
/// app can show them as such, in the language in use.
pub(super) fn fix_old_cards(store: &Store) {
    const DONE: &str = "card_details_kept";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.reclassify_texts(|proto| {
        let message = wa::Message::decode_from_slice(proto).ok()?;
        let base = wrapped(&message).unwrap_or(&message).get_base_message();
        let kind = card_kind(base);
        (kind != "text").then(|| Message {
            kind: kind.to_owned(),
            ..card_details(base)
        })
    });
    match result {
        Ok(count) => {
            if count > 0 {
                log::info!("{count} older locations, contacts, polls and events recognised");
            }
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older cards not recognised: {error}"),
    }
}

/// Once per archive: view once messages archived as photos, videos or
/// voice messages before they were recognised become what they are, so they
/// don't sit in the media gallery and viewer as blank pictures.
pub(super) fn fix_old_view_once(store: &Store) {
    const DONE: &str = "view_once_reclassified";
    if store.meta(DONE).as_deref() == Some("1") {
        return;
    }
    let result = store.reclassify_view_once(VIEW_ONCE_LABEL, |kind, proto, media| {
        if !proto.is_empty()
            && let Ok(message) = wa::Message::decode_from_slice(proto)
        {
            return is_view_once(&message);
        }
        match kind {
            "image" => wa::message::ImageMessage::decode_from_slice(media)
                .is_ok_and(|image| image.view_once == Some(true)),
            "video" => wa::message::VideoMessage::decode_from_slice(media)
                .is_ok_and(|video| video.view_once == Some(true)),
            "audio" => wa::message::AudioMessage::decode_from_slice(media)
                .is_ok_and(|audio| audio.view_once == Some(true)),
            _ => false,
        }
    });
    match result {
        Ok(count) => {
            log::info!("{count} older view once messages recognised");
            let _ = store.set_meta(DONE, "1");
        }
        Err(error) => log::warn!("older view once messages not checked: {error}"),
    }
}

/// What a message this device couldn't read says, until it can.
pub(super) const WAITING_LABEL: &str = "Waiting for this message. This may take a while.";

/// What the chat list and search say for a view once message.
pub(super) const VIEW_ONCE_LABEL: &str = "View once message";

/// A view once message, in any of its wrappers (also inside a disappearing
/// one), or one WhatsApp marked as view once.
pub(super) fn is_view_once(message: &wa::Message) -> bool {
    if message.view_once_message.is_set()
        || message.view_once_message_v2.is_set()
        || message.view_once_message_v2_extension.is_set()
    {
        return true;
    }
    if let Some(inner) = message
        .ephemeral_message
        .as_option()
        .and_then(|wrapper| wrapper.message.as_option())
        && is_view_once(inner)
    {
        return true;
    }
    let base = message.get_base_message();
    base.image_message
        .as_option()
        .is_some_and(|image| image.view_once == Some(true))
        || base
            .video_message
            .as_option()
            .is_some_and(|video| video.view_once == Some(true))
        || base
            .audio_message
            .as_option()
            .is_some_and(|audio| audio.view_once == Some(true))
}

/// The line a message shows as: its text, or a short label for content this
/// prototype cannot show yet. `None` for messages that are not content
/// (reactions, edits, deletions and other protocol traffic).
pub(super) fn describe(message: &wa::Message) -> Option<String> {
    if let Some(inner) = wrapped(message) {
        return describe(inner);
    }
    if let Some(text) = message.text_content()
        && !text.is_empty()
    {
        return Some(text.to_owned());
    }
    let base = message.get_base_message();
    let caption = |label: &str| match message.get_caption() {
        Some(caption) if !caption.is_empty() => format!("{label} {caption}"),
        _ => label.to_owned(),
    };
    if base.image_message.is_set() {
        Some(caption("📷 Photo"))
    } else if base.ptv_message.is_set() {
        Some("🎥 Video message".to_owned())
    } else if base.video_message.is_set() {
        Some(caption("🎥 Video"))
    } else if base.audio_message.is_set() {
        Some("🎤 Voice message".to_owned())
    } else if let Some(document) = base.document_message.as_option() {
        let name = document
            .file_name
            .as_deref()
            .or(document.title.as_deref())
            .filter(|name| !name.is_empty())
            .unwrap_or("Document");
        // Sent from some phones and computers, its caption is its name again.
        Some(match message.get_caption() {
            Some(words) if words.trim() == name.trim() => format!("📄 {name}"),
            _ => caption(&format!("📄 {name}")),
        })
    } else if base.sticker_message.is_set() {
        Some("Sticker".to_owned())
    } else if base.location_message.is_set() || base.live_location_message.is_set() {
        Some("📍 Location".to_owned())
    } else if let Some(contact) = base.contact_message.as_option() {
        Some(format!(
            "👤 {}",
            contact
                .display_name
                .as_deref()
                .filter(|name| !name.is_empty())
                .unwrap_or("Contact")
        ))
    } else if let Some(contacts) = base.contacts_array_message.as_option() {
        let names: Vec<&str> = contacts
            .contacts
            .iter()
            .filter_map(|contact| contact.display_name.as_deref())
            .collect();
        Some(if names.is_empty() {
            "👤 Contacts".to_owned()
        } else {
            format!("👤 {}", names.join(", "))
        })
    } else if let Some(poll) = base
        .poll_creation_message
        .as_option()
        .or(base.poll_creation_message_v2.as_option())
        .or(base.poll_creation_message_v3.as_option())
        .or(base.poll_creation_message_v5.as_option())
        .or(base.poll_creation_message_v6.as_option())
    {
        // The question, then each option on its line.
        let mut text = format!("📊 {}", poll.name.as_deref().unwrap_or("Poll"));
        for option in &poll.options {
            if let Some(name) = option.option_name.as_deref() {
                text.push_str("\n○ ");
                text.push_str(name);
            }
        }
        if poll.selectable_options_count == Some(0) && poll.options.len() > 1 {
            text.push_str("\nSelect one or more");
        }
        Some(text)
    } else if let Some(event) = base.event_message.as_option() {
        // The name, when, where, and what it is about.
        let mut text = format!("📅 {}", event.name.as_deref().unwrap_or("Event"));
        if let Some(start) = event.start_time.filter(|time| *time > 0) {
            text.push_str(&format!("\n🕒 {}", super::when_text(start)));
        }
        if let Some(place) = event
            .location
            .as_option()
            .and_then(|place| place.name.as_deref())
        {
            text.push_str(&format!("\n📍 {place}"));
        }
        if let Some(about) = event
            .description
            .as_deref()
            .filter(|about| !about.is_empty())
        {
            text.push_str(&format!("\n{about}"));
        }
        if event.is_canceled.unwrap_or(false) {
            text.push_str("\nCanceled");
        }
        Some(text)
    } else if let Some(invite) = base.group_invite_message.as_option() {
        // A group's invite: what it is, the group's name, the words with it.
        let mut text = "👥 WhatsApp group invite".to_owned();
        for part in [invite.group_name.as_deref(), invite.caption.as_deref()]
            .into_iter()
            .flatten()
            .filter(|part| !part.trim().is_empty())
        {
            text.push('\n');
            text.push_str(part.trim());
        }
        Some(text)
    } else if let Some(shown) = super::shop::shown(base) {
        Some(shown.label())
    } else if let Some(attached) = super::shop::attached(base) {
        use super::shop::Attached;
        let label = match attached {
            Attached::Image(_) => "📷 Photo".to_owned(),
            Attached::Video(_) => "🎥 Video".to_owned(),
            Attached::Document(document) => format!(
                "📄 {}",
                document
                    .file_name
                    .as_deref()
                    .or(document.title.as_deref())
                    .filter(|name| !name.is_empty())
                    .unwrap_or("Document")
            ),
        };
        Some(match business_text(base) {
            Some(words) => format!("{label} {words}"),
            None => label,
        })
    } else if let Some(text) = business_text(base) {
        Some(text)
    } else if let Some(call) = base.call_log_messsage.as_option() {
        Some(call_text(call))
    } else if let Some(call) = base.scheduled_call_creation_message.as_option() {
        let mut text = "📅 Scheduled call".to_owned();
        if let Some(title) = call.title.as_deref().filter(|title| !title.is_empty()) {
            text.push_str(&format!("\n{title}"));
        }
        if let Some(when) = call.scheduled_timestamp_ms.filter(|ms| *ms > 0) {
            text.push_str(&format!("\n🕒 {}", super::when_text(when / 1000)));
        }
        Some(text)
    } else if base.status_mention_message.is_set() || base.group_status_mention_message.is_set() {
        Some("@ Mentioned you in their status".to_owned())
    } else if base.request_phone_number_message.is_set() {
        Some("📞 Asked for your phone number".to_owned())
    } else {
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_whole_numbers_in_a_notice_become_names() {
        let named = |notice: &str| name_bare_numbers(notice, |id| Some(format!("<{id}>")));
        assert_eq!(
            named("+905556667788 left"),
            "<905556667788@s.whatsapp.net> left"
        );
        assert_eq!(
            named("Ada added 123456789012345, +905556667788 and You"),
            "Ada added <123456789012345@lid>, <905556667788@s.whatsapp.net> and You"
        );
        // Counts, a number in somebody's name, and a group's own name stay.
        for same in [
            "messages will disappear from this chat 90 days after they're sent",
            "C3PO123456789012345 left",
            "You created group \"+905556667788 satış\"",
            "Ada changed the group name to \"the \"new\" +905556667788\"",
        ] {
            assert_eq!(named(same), same);
        }
        // Somebody's name in quotes isn't a group's.
        assert_eq!(
            named("Deniz \"Usta\" added +905556667788"),
            "Deniz \"Usta\" added <905556667788@s.whatsapp.net>"
        );
    }

    #[test]
    fn numbers_in_a_quote_become_names() {
        let names = |user: &str| match user {
            "200000000000002" => Some("Ayşe".to_owned()),
            "905551112233" => Some("Veli".to_owned()),
            _ => None,
        };
        assert_eq!(
            name_numbers("@200000000000002 @905551112233 @20000000000003 hi", names),
            "@Ayşe @Veli @20000000000003 hi"
        );
        // Not a mention: an address, a short number, a lone "@".
        assert_eq!(name_numbers("a@b.com @123 @", names), "a@b.com @123 @");
        assert_eq!(name_numbers("@905551112233, ok", names), "@Veli, ok");
    }

    #[test]
    fn wrapped_and_unusual_messages_are_kept_not_dropped() {
        use whatsapp_rust::waproto::protobuf::MessageField;
        // An album's photo comes wrapped: it is a photo.
        let mut image = wa::message::ImageMessage::default();
        image.caption = Some("one of three".into());
        let mut photo = wa::Message::default();
        photo.image_message = MessageField::some(image);
        let mut wrapper = wa::message::FutureProofMessage::default();
        wrapper.message = MessageField::some(photo);
        let mut album_photo = wa::Message::default();
        album_photo.associated_child_message = MessageField::some(wrapper);
        let shown = content(&album_photo).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.caption.as_str()),
            ("image", "one of three")
        );

        // A group's invite.
        let mut invite = wa::message::GroupInviteMessage::default();
        invite.group_name = Some("Football".into());
        invite.caption = Some("join us".into());
        let mut message = wa::Message::default();
        message.group_invite_message = MessageField::some(invite);
        let shown = content(&message).unwrap();
        assert_eq!(shown.kind, "invite");
        assert_eq!(shown.text, "👥 WhatsApp group invite\nFootball\njoin us");

        // A business's buttons: the words, the buttons kept apart for under it.
        let mut buttons = wa::message::ButtonsMessage::default();
        buttons.content_text = Some("Your code is 1234".into());
        let mut button = wa::message::buttons_message::Button::default();
        let mut label = wa::message::buttons_message::button::ButtonText::default();
        label.display_text = Some("Copy".into());
        button.button_text = MessageField::some(label);
        buttons.buttons.push(button);
        let mut message = wa::Message::default();
        message.buttons_message = MessageField::some(buttons);
        let shown = content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("text", "Your code is 1234")
        );
        assert!(shown.buttons.contains(r#""text":"Copy""#));

        // A missed call in the chat.
        let mut call = wa::message::CallLogMessage::default();
        call.call_outcome = Some(wa::message::call_log_message::CallOutcome::MISSED);
        let mut message = wa::Message::default();
        message.call_log_messsage = MessageField::some(call);
        let shown = content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("call", "📞 Missed voice call")
        );
        assert_eq!(
            (shown.caption.as_str(), shown.file_name.as_str()),
            ("missed", "voice")
        );

        // A group's voice chat we weren't in: not missed, it rang nobody.
        let mut call = wa::message::CallLogMessage::default();
        call.call_outcome = Some(wa::message::call_log_message::CallOutcome::MISSED);
        call.call_type = Some(wa::message::call_log_message::CallType::VOICE_CHAT);
        call.duration_secs = Some(65);
        let mut message = wa::Message::default();
        message.call_log_messsage = MessageField::some(call);
        let shown = content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("call", "📞 Voice chat (1:05)")
        );
        assert_eq!(
            (shown.caption.as_str(), shown.file_name.as_str()),
            ("", "voice_chat")
        );
        assert_eq!(shown.duration, 65);

        // A location is one.
        let mut message = wa::Message::default();
        message.location_message = MessageField::some(wa::message::LocationMessage::default());
        assert_eq!(content(&message).unwrap().kind, "location");
    }

    #[test]
    fn who_was_in_a_call_counts_the_one_who_started_it_once() {
        let listed = |people: &[(&str, bool)]| {
            people
                .iter()
                .map(|(person, was_in)| ((*person).to_owned(), *was_in))
                .collect::<Vec<_>>()
                .into_iter()
        };
        // Listed or not, who started it was in it.
        let some = [("a", true), ("b", true), ("c", false)];
        assert_eq!(joined(listed(&some), &["a"], false), 2);
        assert_eq!(joined(listed(&some), &["d"], false), 3);
        // We answered, and the phone's list leaves us out.
        assert_eq!(joined(listed(&some), &["a", "me"], false), 3);
        // Nobody else came; while it goes on, somebody may.
        assert_eq!(joined(listed(&[("b", false)]), &["a"], false), 1);
        assert_eq!(joined(listed(&[("b", false)]), &["a", ""], true), 0);
        // Not told.
        assert_eq!(joined(listed(&[]), &["a"], false), 0);
    }

    #[test]
    fn a_calls_bubble_learns_more_of_it_but_never_less() {
        let call = |missed: bool, what: &str, duration: u32, width: u32| Message {
            id: "c".into(),
            kind: "call".into(),
            text: call_label(missed, what, i64::from(duration)),
            caption: if missed { "missed" } else { "" }.into(),
            file_name: what.into(),
            duration,
            width,
            ..Message::default()
        };
        // `kept` told `told` says `then`; the same again, nothing new.
        let learns = |kept: &Message, told: Message, then: Message| {
            let merged = merged_call(kept, &told).unwrap();
            assert_eq!(call_says(&merged), call_says(&then));
            assert!(merged_call(&merged, &told).is_none());
            merged
        };
        // Filed as missed; the phone answered it, then how it went.
        let missed = call(true, "video", 0, 0);
        let answered = learns(
            &missed,
            call(false, "voice", 0, 0),
            call(false, "video", 0, 0),
        );
        let over = learns(
            &answered,
            call(false, "video", 540, 6),
            call(false, "video", 540, 6),
        );
        assert_eq!(over.text, "📹 Video call (9:00)");
        assert!(merged_call(&over, &missed).is_none(), "less than is known");
        // Told as missed by whoever called, though the phone answered: how
        // long and how many are taken, not the missed.
        learns(
            &answered,
            call(true, "video", 540, 6),
            call(false, "video", 540, 6),
        );
        // Missed: the group's length without us, until we joined after all.
        let without = learns(
            &call(true, "voice", 0, 0),
            call(true, "voice", 240, 3),
            call(true, "voice", 240, 3),
        );
        learns(
            &without,
            call(false, "voice", 60, 4),
            call(false, "voice", 60, 4),
        );
        // A voice chat after all, and it stays one.
        let chat = learns(
            &without,
            call(false, "voice_chat", 0, 0),
            call(false, "voice_chat", 240, 3),
        );
        assert!(merged_call(&chat, &call(true, "voice", 0, 0)).is_none());
    }

    #[test]
    fn a_poll_keeps_its_options_and_a_vote_names_them() {
        use whatsapp_rust::waproto::protobuf::MessageField;
        let mut poll = wa::message::PollCreationMessage::default();
        poll.name = Some("Lunch?".into());
        poll.selectable_options_count = Some(1);
        for name in ["Pizza", "Kebab"] {
            let mut option = wa::message::poll_creation_message::Option::default();
            option.option_name = Some(name.into());
            poll.options.push(option);
        }
        let mut message = wa::Message::default();
        message.poll_creation_message_v3 = MessageField::some(poll);
        let mut info = wa::MessageContextInfo::default();
        info.message_secret = Some(vec![9; 32]);
        message.message_context_info = MessageField::some(info);
        let shown = content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.caption.as_str(), shown.duration),
            ("poll", "Pizza\nKebab", 1)
        );
        let (options, secret) = poll_of(&shown.proto).unwrap();
        assert_eq!(
            (options.clone(), secret),
            (vec!["Pizza".to_owned(), "Kebab".to_owned()], vec![9; 32])
        );
        let hash = whatsapp_rust::wacore::poll::compute_option_hash("Kebab").to_vec();
        assert_eq!(voted_options(&options, &[hash]), ["Kebab"]);
    }

    #[test]
    fn an_event_keeps_its_details_apart_and_its_secret() {
        use whatsapp_rust::waproto::protobuf::MessageField;
        let mut place = wa::message::LocationMessage::default();
        place.name = Some("Moda Park".into());
        place.degrees_latitude = Some(40.98);
        place.degrees_longitude = Some(29.03);
        let mut event = wa::message::EventMessage::default();
        event.name = Some("Picnic".into());
        event.start_time = Some(1_800_000_000);
        event.description = Some("Bring fruit\nand water".into());
        event.location = MessageField::some(place);
        event.is_canceled = Some(true);
        let mut message = wa::Message::default();
        message.event_message = MessageField::some(event);
        let mut info = wa::MessageContextInfo::default();
        info.message_secret = Some(vec![7; 32]);
        message.message_context_info = MessageField::some(info);
        let shown = content(&message).unwrap();
        let fields: Vec<&str> = shown.caption.split('\u{1f}').collect();
        assert_eq!(shown.kind, "event");
        assert_eq!(
            fields,
            [
                "1800000000",
                "0",
                "Moda Park",
                "",
                "",
                "Bring fruit\nand water"
            ]
        );
        assert_eq!(
            (shown.file_name.as_str(), shown.duration),
            ("40.980000,29.030000", 1)
        );
        assert_eq!(event_secret(&shown.proto), Some(vec![7; 32]));
    }

    #[test]
    fn a_forwarded_message_says_so() {
        let mut context = wa::ContextInfo::default();
        context.is_forwarded = Some(true);
        context.forwarding_score = Some(1);
        let forwarded = wa::Message::text_with_context("passed on", context);
        assert!(content(&forwarded).unwrap().forwarded);
        assert!(!content(&wa::Message::text("mine")).unwrap().forwarded);
    }

    #[test]
    fn a_link_keeps_its_preview() {
        let mut message = wa::Message::default();
        let mut extended = wa::message::ExtendedTextMessage::default();
        extended.text = Some("look https://example.com/a".into());
        extended.title = Some("Example".into());
        extended.description = Some("A page".into());
        extended.jpeg_thumbnail = Some(vec![1, 2, 3]);
        extended.thumbnail_width = Some(300);
        extended.thumbnail_height = Some(150);
        message.extended_text_message =
            whatsapp_rust::waproto::protobuf::MessageField::some(extended);
        let shown = picture_or_text(&message).unwrap();
        assert_eq!(shown.kind, "text");
        assert_eq!(shown.file_name, "Example");
        assert_eq!(shown.caption, "A page");
        assert_eq!(shown.thumb, [1, 2, 3]);
        assert_eq!((shown.width, shown.height, shown.duration), (300, 150, 0));
    }

    #[test]
    fn a_quoted_file_says_its_name_once() {
        use whatsapp_rust::waproto::protobuf::MessageField;

        let file = |caption: &str| {
            let mut document = wa::message::DocumentMessage::default();
            document.file_name = Some("Plan.pdf".into());
            document.caption = Some(caption.into());
            let mut message = wa::Message::default();
            message.document_message = MessageField::some(document);
            message
        };
        assert_eq!(describe(&file("Plan.pdf")).as_deref(), Some("📄 Plan.pdf"));
        assert_eq!(
            describe(&file("The last one")).as_deref(),
            Some("📄 Plan.pdf The last one")
        );
    }

    #[test]
    fn a_reply_keeps_its_quoted_media_kind_and_thumb() {
        use whatsapp_rust::waproto::protobuf::MessageField;

        // Reply to a photo carries quote_kind = "image" and its jpeg_thumbnail.
        let mut image = wa::message::ImageMessage::default();
        image.caption = Some("sunset".into());
        image.jpeg_thumbnail = Some(vec![4, 5, 6]);
        let mut quoted = wa::Message::default();
        quoted.image_message = MessageField::some(image);
        let mut context = wa::ContextInfo::default();
        context.stanza_id = Some("m1".into());
        context.quoted_message = MessageField::some(quoted);
        let reply = wa::Message::text_with_context("nice!", context);

        let shown = content(&reply).unwrap();
        assert_eq!(shown.quote_id, "m1");
        assert_eq!(shown.quote_kind, "image");
        assert_eq!(shown.quote_thumb, [4, 5, 6]);
        assert_eq!(
            quoted_media_from_proto(&shown.proto),
            Some(("image".to_owned(), vec![4, 5, 6]))
        );

        // Reply to a view-once photo never exposes its thumbnail.
        let mut vo_image = wa::message::ImageMessage::default();
        vo_image.view_once = Some(true);
        vo_image.jpeg_thumbnail = Some(vec![9, 9, 9]);
        let mut vo_quoted = wa::Message::default();
        vo_quoted.image_message = MessageField::some(vo_image);
        let mut vo_context = wa::ContextInfo::default();
        vo_context.stanza_id = Some("m2".into());
        vo_context.quoted_message = MessageField::some(vo_quoted);
        let vo_reply = wa::Message::text_with_context("secret", vo_context);
        let vo_shown = content(&vo_reply).unwrap();
        assert_eq!(vo_shown.quote_kind, "view_once");
        assert!(vo_shown.quote_thumb.is_empty());

        // A reply to a voice message says how long that is, one to be heard
        // once doesn't.
        for (once, length) in [(false, 12), (true, 0)] {
            let mut voice = wa::message::AudioMessage::default();
            voice.seconds = Some(12);
            voice.view_once = Some(once);
            let mut quoted = wa::Message::default();
            quoted.audio_message = MessageField::some(voice);
            let mut context = wa::ContextInfo::default();
            context.stanza_id = Some("m3".into());
            context.quoted_message = MessageField::some(quoted);
            let shown = content(&wa::Message::text_with_context("ok", context)).unwrap();
            assert_eq!(shown.quote_duration, length);
            assert_eq!(quoted_length_from_proto(&shown.proto), length);
        }
        assert_eq!(quoted_length_from_proto(&[1, 2, 3]), 0);
    }

    /// An album of so many photos and videos, answered with a text.
    fn answer_to_album(photos: u32, videos: u32) -> wa::Message {
        use whatsapp_rust::waproto::protobuf::MessageField;

        let mut album = wa::message::AlbumMessage::default();
        album.expected_image_count = Some(photos);
        album.expected_video_count = Some(videos);
        let mut quoted = wa::Message::default();
        quoted.album_message = MessageField::some(album);
        let mut context = wa::ContextInfo::default();
        context.stanza_id = Some("ALBUM1".into());
        context.quoted_message = MessageField::some(quoted);
        wa::Message::text_with_context("on the left", context)
    }

    #[test]
    fn an_answer_to_an_album_says_what_is_in_it() {
        for (photos, videos, text, kind) in [
            (2, 0, "📷 2 photos", "image"),
            (0, 3, "🎥 3 videos", "video"),
            (4, 1, "📷 4 photos, 1 video", "image"),
            (1, 0, "📷 Photo", "image"),
            (0, 0, "📷 Photo", "image"),
        ] {
            let shown = content(&answer_to_album(photos, videos)).unwrap();
            assert_eq!(
                (shown.quote_text.as_str(), shown.quote_kind.as_str()),
                (text, kind)
            );
            assert_eq!(shown.quote_id, "ALBUM1");
        }
        // The album's own message is nothing to show: its photos are.
        let mut album = wa::Message::default();
        album.album_message = whatsapp_rust::waproto::protobuf::MessageField::some(
            wa::message::AlbumMessage::default(),
        );
        assert!(content(&album).is_none());
    }

    #[test]
    fn older_photos_get_their_album_and_its_answers_their_words() {
        use whatsapp_rust::waproto::protobuf::MessageField;

        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let photo = |id: &str, ts: i64| {
            let mut key = wa::MessageKey::default();
            key.id = Some("ALBUM1".into());
            let mut assoc = wa::MessageAssociation::default();
            assoc.association_type = Some(wa::message_association::AssociationType::MEDIA_ALBUM);
            assoc.parent_message_key = MessageField::some(key);
            let mut context = wa::MessageContextInfo::default();
            context.message_association = MessageField::some(assoc);
            let mut message = wa::Message::default();
            message.image_message = MessageField::some(wa::message::ImageMessage::default());
            message.message_context_info = MessageField::some(context);
            // As it was archived: without its album.
            Message {
                id: id.into(),
                chat: "c".into(),
                ts,
                album: String::new(),
                ..content(&message).unwrap()
            }
        };
        store.add_message(&photo("p1", 1)).unwrap();
        store.add_message(&photo("p2", 2)).unwrap();
        store
            .add_message(&Message {
                id: "answer".into(),
                chat: "c".into(),
                ts: 3,
                quote_text: String::new(),
                quote_kind: String::new(),
                ..content(&answer_to_album(2, 0)).unwrap()
            })
            .unwrap();
        fill_old_albums(&store);
        assert_eq!(store.message("c", "p2").unwrap().album, "ALBUM1");
        let answer = store.message("c", "answer").unwrap();
        assert_eq!(
            (
                answer.quote_id.as_str(),
                answer.quote_text.as_str(),
                answer.quote_kind.as_str()
            ),
            ("p1", "📷 2 photos", "image")
        );
        assert_eq!(store.meta("albums_filled").as_deref(), Some("1"));
        assert_eq!(answer.quote_album, "ALBUM1");
    }

    #[test]
    fn older_answers_to_an_album_are_told_from_those_to_its_first_photo() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let mut photo = wa::Message::default();
        photo.conversation = Some("a photo".into());
        let mut one = answer_to_album(2, 0);
        one.extended_text_message
            .as_option_mut()
            .and_then(|text| text.context_info.as_option_mut())
            .unwrap()
            .quoted_message = whatsapp_rust::waproto::protobuf::MessageField::some(photo);
        for (id, proto) in [("all", answer_to_album(2, 0)), ("one", one)] {
            store
                .add_message(&Message {
                    id: id.into(),
                    chat: "c".into(),
                    ts: 3,
                    quote_id: "p1".into(),
                    ..content(&proto).unwrap()
                })
                .unwrap();
        }
        store
            .add_message(&Message {
                id: "p1".into(),
                chat: "c".into(),
                ts: 1,
                kind: "image".into(),
                album: "ALBUM1".into(),
                ..Message::default()
            })
            .unwrap();
        fill_old_album_answers(&store);
        assert_eq!(store.message("c", "all").unwrap().quote_album, "ALBUM1");
        assert_eq!(store.message("c", "one").unwrap().quote_album, "");
    }

    #[test]
    fn hd_dual_upload_and_companion_associations_do_not_duplicate() {
        use wa::message_association::AssociationType;
        use whatsapp_rust::waproto::protobuf::MessageField;

        let make_assoc = |kind: AssociationType, parent: &str, wrapped: bool| {
            let mut image = wa::message::ImageMessage::default();
            image.width = Some(2048);
            image.height = Some(1536);
            image.file_length = Some(450_000);
            image.caption = Some("the four of us".into());
            let mut inner = wa::Message::default();
            inner.image_message = MessageField::some(image);

            let mut key = wa::MessageKey::default();
            key.id = Some(parent.into());
            let mut assoc = wa::MessageAssociation::default();
            assoc.association_type = Some(kind);
            assoc.parent_message_key = MessageField::some(key);
            let mut ctx = wa::MessageContextInfo::default();
            ctx.message_association = MessageField::some(assoc);

            if wrapped {
                let mut wrapper = wa::message::FutureProofMessage::default();
                wrapper.message = MessageField::some(inner);
                let mut outer = wa::Message::default();
                outer.associated_child_message = MessageField::some(wrapper);
                outer.message_context_info = MessageField::some(ctx);
                outer
            } else {
                inner.message_context_info = MessageField::some(ctx);
                inner
            }
        };

        // Real album photo is still kept, and says which album it came in.
        for wrapped in [true, false] {
            let album = make_assoc(AssociationType::MEDIA_ALBUM, "ALBUM1", wrapped);
            assert_eq!(content(&album).unwrap().album, "ALBUM1");
            assert!(hd_dual_upload(&album).is_none());
        }

        // Wrapped HD image dual-upload is NOT emitted as a second message,
        // and yields its HD descriptor for the parent.
        let hd_wrapped = make_assoc(AssociationType::HD_IMAGE_DUAL_UPLOAD, "MSG1", true);
        assert!(content(&hd_wrapped).is_none());
        let hd = hd_dual_upload(&hd_wrapped).unwrap();
        assert_eq!(
            (
                hd.parent_id.as_str(),
                hd.kind,
                hd.width,
                hd.height,
                hd.file_size
            ),
            ("MSG1", "image", 2048, 1536, 450_000)
        );
        assert!(!hd.media.is_empty());

        // Unwrapped HD image dual-upload is handled the same way.
        let hd_plain = make_assoc(AssociationType::HD_IMAGE_DUAL_UPLOAD, "MSG2", false);
        assert!(content(&hd_plain).is_none());
        assert!(matches!(
            hd_dual_upload(&hd_plain),
            Some(HdUpgrade {
                ref parent_id,
                kind: "image",
                ..
            }) if parent_id == "MSG2"
        ));

        // Motion photo and HEVC dual-upload are skipped and not swapped.
        let motion = make_assoc(AssociationType::MOTION_PHOTO, "MSG3", true);
        assert!(content(&motion).is_none());
        assert!(hd_dual_upload(&motion).is_none());

        let hevc = make_assoc(AssociationType::HEVC_VIDEO_DUAL_UPLOAD, "MSG4", true);
        assert!(content(&hevc).is_none());
        assert!(hd_dual_upload(&hevc).is_none());
    }
}
