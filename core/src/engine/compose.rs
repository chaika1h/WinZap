//! What the attach menu and the emoji panel send, beyond photos and files:
//! stickers (made here from a picture, or sent again from the chats), GIFs
//! sent again, contact cards, polls and events; and the emoji list.

use std::path::Path;

use crate::store;

use super::*;

/// A sticker's side, as WhatsApp makes them.
const STICKER_SIDE: u32 = 512;
/// WhatsApp keeps a still sticker under this; quality drops until it fits.
const STICKER_MAX: usize = 100 * 1024;
/// And an animated one under this.
const ANIMATED_STICKER_MAX: usize = 500 * 1024;

/// One of WhatsApp's own stickers, as its sticker store describes it.
#[derive(Debug)]
pub(super) struct StoreSticker {
    pub url: String,
    pub direct_path: String,
    /// In base64, as the store gives it.
    pub media_key: String,
    pub file_sha256: String,
    pub file_enc_sha256: String,
    pub file_length: u64,
    pub width: u32,
    pub height: u32,
    pub animated: bool,
}

/// A sticker or GIF in the chats, for the panel: where it came from and,
/// once downloaded, its file; a GIF's small preview too.
#[derive(Debug, Clone, Serialize)]
pub(super) struct Kept {
    pub chat: String,
    pub id: String,
    pub path: String,
    /// Small static WebP thumbnail for fast sticker-panel rendering (empty when none yet).
    #[serde(skip_serializing_if = "String::is_empty")]
    pub thumb_path: String,
    #[serde(serialize_with = "super::base64_field")]
    pub thumb: Vec<u8>,
    /// The file's SHA-256 in base64: how WhatsApp names a favourite.
    pub hash: String,
    pub favorite: bool,
    /// A sticker's emoji and description, for its categories and search.
    pub emojis: String,
    pub label: String,
    /// We sent it (the panel's Recent), and someone sent it to us (Received).
    pub sent: bool,
    pub received: bool,
    /// When we (or the phone) last sent it, and when it last came to us:
    /// seconds since 1970, 0 never. Each shelf is in its own order.
    pub used: i64,
    pub got: i64,
    /// A sound sticker: the panel marks it.
    #[serde(skip_serializing_if = "std::ops::Not::not")]
    pub sound: bool,
}

/// A shelf of the sticker panel holds at most this many (all favourites stay).
const SHELF: usize = 200;
/// Sticker files fetched before the panel opens: the first of each shelf,
/// as many as fill its first screens.
const AHEAD_RECENT: usize = 60;
const AHEAD_RECEIVED: usize = 30;
const AHEAD_FAVORITES: usize = 120;
/// How many tiles fill the first visible screen of a shelf (prioritized first).
const FIRST_SCREEN: usize = 25;
/// Permanently rejected sticker hashes (403/410/validation) stay hidden for
/// this long unless the sticker is sent or received again with a fresh URL.
const DEAD_STICKER_TTL_SECS: i64 = 7 * 86_400;

/// A sticker the phone names by its file, as the message that downloads
/// and sends it; none for an animated (Lottie) one, which isn't a picture
/// here, or one without where it is on WhatsApp's servers.
#[allow(clippy::too_many_arguments)]
fn sticker_message(
    file_sha256: Vec<u8>,
    file_enc_sha256: Option<Vec<u8>>,
    media_key: Option<Vec<u8>>,
    direct_path: Option<String>,
    url: Option<String>,
    mimetype: Option<String>,
    size: (Option<u32>, Option<u32>),
    file_length: Option<u64>,
    lottie: bool,
    avatar: bool,
) -> Option<Vec<u8>> {
    use whatsapp_rust::waproto::protobuf::Message as _;
    let direct_path = direct_path.filter(|path| !path.is_empty())?;
    if lottie || media_key.as_ref().is_none_or(|key| key.is_empty()) {
        return None;
    }
    let mut sticker = wa::message::StickerMessage::default();
    sticker.file_sha256 = Some(file_sha256);
    sticker.file_enc_sha256 = file_enc_sha256;
    sticker.media_key = media_key;
    sticker.direct_path = Some(direct_path);
    sticker.url = url.filter(|url| !url.is_empty());
    sticker.mimetype = Some(mimetype.unwrap_or_else(|| "image/webp".to_owned()));
    sticker.width = size.0;
    sticker.height = size.1;
    sticker.file_length = file_length;
    sticker.is_avatar = avatar.then_some(true);
    Some(sticker.encode_to_vec())
}

/// One of the phone's recently used stickers (from the history it sends at
/// linking): its hash in base64 and the message for it.
pub(super) fn recent_sticker(sticker: &wa::StickerMetadata) -> Option<(String, Vec<u8>)> {
    use base64::Engine as _;
    let file_sha256 = sticker
        .file_sha256
        .clone()
        .filter(|hash| hash.len() == 32)?;
    let hash = base64::engine::general_purpose::STANDARD.encode(&file_sha256);
    let media = sticker_message(
        file_sha256,
        sticker.file_enc_sha256.clone(),
        sticker.media_key.clone(),
        sticker.direct_path.clone(),
        sticker.url.clone(),
        sticker.mimetype.clone(),
        (sticker.width, sticker.height),
        sticker.file_length,
        sticker.is_lottie.unwrap_or(false),
        sticker.is_avatar_sticker.unwrap_or(false),
    )?;
    Some((hash, media))
}

/// A favourite from the phone's sync (named by its hash in base64) as the
/// message for it.
pub(super) fn favorite_sticker(
    filehash: &str,
    action: &wa::sync_action_value::StickerAction,
) -> Option<Vec<u8>> {
    use base64::Engine as _;
    let file_sha256 = base64::engine::general_purpose::STANDARD
        .decode(filehash.trim())
        .ok()
        .filter(|hash| hash.len() == 32)?;
    sticker_message(
        file_sha256,
        action.file_enc_sha256.clone(),
        action.media_key.clone(),
        action.direct_path.clone(),
        action.url.clone(),
        action.mimetype.clone(),
        (action.width, action.height),
        action.file_length,
        action.is_lottie.unwrap_or(false),
        action.is_avatar_sticker.unwrap_or(false),
    )
}

/// One group of the emoji panel: its name and its emoji, each with its name
/// (for searching), its shortcodes, space-separated ("smile smiley"), and its
/// skin-tone variants (empty when the emoji has none).
#[derive(Debug, Clone, Serialize)]
pub(super) struct EmojiGroup {
    pub name: &'static str,
    pub emoji: Vec<(&'static str, &'static str, String, Vec<&'static str>)>,
}

impl Engine {
    /// A sticker from the web (GIPHY's WebP), made WhatsApp's: 512 square,
    /// animated when it moves, and sent.
    pub(super) fn send_web_sticker(
        &mut self,
        chat: String,
        path: String,
        reply_to: Option<String>,
    ) {
        let Some(client) = self.client.clone() else {
            let _ = std::fs::remove_file(&path);
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            let _ = std::fs::remove_file(&path);
            return self.error("This chat has no usable WhatsApp ID");
        };
        self.upload_sticker(client, to, chat, reply_to, move || {
            let bytes = std::fs::read(&path).map_err(|error| error.to_string())?;
            let _ = std::fs::remove_file(&path);
            use crate::anim::WebSticker;
            match crate::anim::web_sticker(&bytes, STICKER_SIDE as usize, ANIMATED_STICKER_MAX) {
                Some(WebSticker::Animated(webp)) => Ok((webp, true)),
                Some(WebSticker::Still(rgba)) => Ok((encode_sticker(&rgba)?, false)),
                None => Err("it couldn't be made a WhatsApp sticker".to_owned()),
            }
        });
    }

    /// A custom sticker built in the Sticker Maker: either a still or animated
    /// WebP from a `WZSF` RGBA frame sequence, optionally paired with a short
    /// WAV clip encoded to OGG/Opus to create a WhatsApp sound sticker.
    pub(super) fn send_custom_sticker(
        &mut self,
        chat: String,
        frames_path: String,
        audio_path: Option<String>,
        reply_to: Option<String>,
    ) {
        let audio_path = audio_path.filter(|p| !p.is_empty());
        let Some(client) = self.client.clone() else {
            let _ = std::fs::remove_file(&frames_path);
            if let Some(ref audio) = audio_path {
                let _ = std::fs::remove_file(audio);
            }
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            let _ = std::fs::remove_file(&frames_path);
            if let Some(ref audio) = audio_path {
                let _ = std::fs::remove_file(audio);
            }
            return self.error("This chat has no usable WhatsApp ID");
        };
        let context = reply_to.as_deref().and_then(|id| self.quote(&chat, id));
        let expiration = self.store.ephemeral(&chat);
        let data_dir = self.dir.clone();
        let folder = self.dir.join("media");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = async {
                let (webp, animated, sound) = tokio::task::spawn_blocking(move || {
                    let bytes = std::fs::read(&frames_path).map_err(|error| error.to_string());
                    let _ = std::fs::remove_file(&frames_path);
                    let wav = audio_path.map(|path| {
                        let data = std::fs::read(&path).map_err(|error| error.to_string());
                        let _ = std::fs::remove_file(&path);
                        data
                    });
                    let bytes = bytes?;
                    use crate::anim::WebSticker;
                    let (webp, animated) = match crate::anim::encode_custom_sticker(
                        &bytes,
                        STICKER_SIDE as usize,
                        ANIMATED_STICKER_MAX,
                    ) {
                        Some(WebSticker::Animated(webp)) => {
                            let is_anim = crate::anim::is_animated(&webp);
                            (webp, is_anim)
                        }
                        Some(WebSticker::Still(rgba)) => (encode_sticker(&rgba)?, false),
                        None => return Err("it couldn't be made a WhatsApp sticker".to_owned()),
                    };
                    let sound = match wav {
                        Some(Ok(wav_bytes)) if !wav_bytes.is_empty() => {
                            let encoded = super::voice::encode(&wav_bytes)?;
                            Some((encoded.ogg, encoded.seconds.clamp(1, 10)))
                        }
                        Some(Err(err)) => return Err(err),
                        _ => None,
                    };
                    Ok::<_, String>((webp, animated, sound))
                })
                .await
                .map_err(|error| error.to_string())??;

                use whatsapp_rust::download::MediaType;
                use whatsapp_rust::upload::UploadOptions;
                let upload = client
                    .upload(webp.clone(), MediaType::Sticker, UploadOptions::new())
                    .await
                    .map_err(|error| error.to_string())?;
                let mut sticker = wa::message::StickerMessage::default();
                sticker.url = Some(upload.url);
                sticker.direct_path = Some(upload.direct_path);
                sticker.media_key = Some(upload.media_key.to_vec());
                sticker.file_sha256 = Some(upload.file_sha256.to_vec());
                sticker.file_enc_sha256 = Some(upload.file_enc_sha256.to_vec());
                sticker.file_length = Some(upload.file_length);
                sticker.media_key_timestamp = Some(upload.media_key_timestamp);
                sticker.mimetype = Some("image/webp".to_owned());
                sticker.width = Some(STICKER_SIDE);
                sticker.height = Some(STICKER_SIDE);
                sticker.is_animated = Some(animated);

                if let Some((ogg, seconds)) = sound {
                    let audio_upload = client
                        .upload(ogg.clone(), MediaType::Audio, UploadOptions::new())
                        .await
                        .map_err(|error| error.to_string())?;
                    let mut audio = wa::message::AudioMessage::default();
                    audio.url = Some(audio_upload.url);
                    audio.direct_path = Some(audio_upload.direct_path);
                    audio.media_key = Some(audio_upload.media_key.to_vec());
                    audio.file_sha256 = Some(audio_upload.file_sha256.to_vec());
                    audio.file_enc_sha256 = Some(audio_upload.file_enc_sha256.to_vec());
                    audio.file_length = Some(audio_upload.file_length);
                    audio.media_key_timestamp = Some(audio_upload.media_key_timestamp);
                    audio.mimetype = Some("audio/ogg; codecs=opus".to_owned());
                    audio.seconds = Some(seconds);
                    audio.ptt = Some(false);
                    // Cache the sound locally so tapping our own sound sticker plays right away.
                    let sound_file = sticker_sound_path(&data_dir, &audio, &chat, "");
                    if let Some(parent) = sound_file.parent() {
                        let _ = std::fs::create_dir_all(parent);
                    }
                    let _ = std::fs::write(&sound_file, &ogg);
                    sticker.audio = Some(wa::message::sticker_message::Audio::AudioMessage(
                        Box::new(audio),
                    ));
                }

                if let Some(context) = context {
                    sticker.context_info =
                        whatsapp_rust::waproto::protobuf::MessageField::some(context);
                }
                let mut message = wa::Message::default();
                message.sticker_message =
                    whatsapp_rust::waproto::protobuf::MessageField::some(sticker);
                send_kept(
                    &client,
                    to,
                    message,
                    expiration,
                    &chat,
                    &folder,
                    Some(&webp),
                    None,
                    None,
                )
                .await
            }
            .await;
            let _ =
                inputs
                    .send(result.unwrap_or_else(|error| {
                        Input::Error(format!("Couldn't send the sticker: {error}"))
                    }));
        });
    }

    /// A sticker made (by `make`, off this thread: its WebP and whether it
    /// moves), uploaded and sent.
    fn upload_sticker(
        &mut self,
        client: Arc<Client>,
        to: Jid,
        chat: String,
        reply_to: Option<String>,
        make: impl FnOnce() -> Result<(Vec<u8>, bool), String> + Send + 'static,
    ) {
        let context = reply_to.as_deref().and_then(|id| self.quote(&chat, id));
        let expiration = self.store.ephemeral(&chat);
        let folder = self.dir.join("media");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = async {
                let (webp, animated) = tokio::task::spawn_blocking(make)
                    .await
                    .map_err(|error| error.to_string())??;
                use whatsapp_rust::download::MediaType;
                use whatsapp_rust::upload::UploadOptions;
                let upload = client
                    .upload(webp.clone(), MediaType::Sticker, UploadOptions::new())
                    .await
                    .map_err(|error| error.to_string())?;
                let mut sticker = wa::message::StickerMessage::default();
                sticker.url = Some(upload.url);
                sticker.direct_path = Some(upload.direct_path);
                sticker.media_key = Some(upload.media_key.to_vec());
                sticker.file_sha256 = Some(upload.file_sha256.to_vec());
                sticker.file_enc_sha256 = Some(upload.file_enc_sha256.to_vec());
                sticker.file_length = Some(upload.file_length);
                sticker.media_key_timestamp = Some(upload.media_key_timestamp);
                sticker.mimetype = Some("image/webp".to_owned());
                sticker.width = Some(STICKER_SIDE);
                sticker.height = Some(STICKER_SIDE);
                sticker.is_animated = Some(animated);
                if let Some(context) = context {
                    sticker.context_info =
                        whatsapp_rust::waproto::protobuf::MessageField::some(context);
                }
                let mut message = wa::Message::default();
                message.sticker_message =
                    whatsapp_rust::waproto::protobuf::MessageField::some(sticker);
                send_kept(
                    &client,
                    to,
                    message,
                    expiration,
                    &chat,
                    &folder,
                    Some(&webp),
                    None,
                    None,
                )
                .await
            }
            .await;
            let _ =
                inputs
                    .send(result.unwrap_or_else(|error| {
                        Input::Error(format!("Couldn't send the sticker: {error}"))
                    }));
        });
    }

    /// One of WhatsApp's own stickers, from its sticker store: sent as it
    /// is, nothing uploaded.
    pub(super) fn send_store_sticker(
        &mut self,
        chat: String,
        store: StoreSticker,
        reply_to: Option<String>,
    ) {
        use base64::Engine as _;
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        let decode = |text: &str| {
            base64::engine::general_purpose::STANDARD
                .decode(text.trim())
                .ok()
        };
        let (Some(media_key), Some(file_sha256), Some(file_enc_sha256)) = (
            decode(&store.media_key).filter(|key| key.len() == 32),
            decode(&store.file_sha256).filter(|hash| hash.len() == 32),
            decode(&store.file_enc_sha256).filter(|hash| hash.len() == 32),
        ) else {
            return self.error("That sticker can't be sent");
        };
        if store.direct_path.is_empty() {
            return self.error("That sticker can't be sent");
        }
        let mut sticker = wa::message::StickerMessage::default();
        sticker.url = Some(store.url).filter(|url| !url.is_empty());
        sticker.direct_path = Some(store.direct_path);
        sticker.media_key = Some(media_key);
        sticker.file_sha256 = Some(file_sha256);
        sticker.file_enc_sha256 = Some(file_enc_sha256);
        sticker.file_length = (store.file_length > 0).then_some(store.file_length);
        sticker.mimetype = Some("image/webp".to_owned());
        sticker.width = Some(if store.width > 0 {
            store.width
        } else {
            STICKER_SIDE
        });
        sticker.height = Some(if store.height > 0 {
            store.height
        } else {
            STICKER_SIDE
        });
        sticker.is_animated = Some(store.animated);
        sticker.context_info = reply_to
            .as_deref()
            .and_then(|id| self.quote(&chat, id))
            .map(whatsapp_rust::waproto::protobuf::MessageField::some)
            .unwrap_or_default();
        let mut message = wa::Message::default();
        message.sticker_message = whatsapp_rust::waproto::protobuf::MessageField::some(sticker);
        self.send_as_is(client, to, chat, message, String::new());
    }

    /// A sticker or GIF from the chats, sent again as it is: the same file on
    /// WhatsApp's servers, nothing uploaded.
    pub(super) fn send_again(
        &mut self,
        chat: String,
        from_chat: String,
        from_id: String,
        reply_to: Option<String>,
    ) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        let Some((kind, media, path)) = self.store.media(&from_chat, &from_id).ok().flatten()
        else {
            return self.error("That sticker isn't on this computer anymore");
        };
        let context = reply_to
            .as_deref()
            .and_then(|id| self.quote(&chat, id))
            .map(whatsapp_rust::waproto::protobuf::MessageField::some)
            .unwrap_or_default();
        use whatsapp_rust::waproto::protobuf::Message as _;
        let mut message = wa::Message::default();
        match kind.as_str() {
            "sticker" => {
                let Ok(mut sticker) = wa::message::StickerMessage::decode_from_slice(&media) else {
                    return self.error("That sticker can't be sent again");
                };
                sticker.context_info = context;
                message.sticker_message =
                    whatsapp_rust::waproto::protobuf::MessageField::some(sticker);
            }
            "video" => {
                let Ok(mut video) = wa::message::VideoMessage::decode_from_slice(&media) else {
                    return self.error("That GIF can't be sent again");
                };
                video.context_info = context;
                video.caption = None;
                message.video_message = whatsapp_rust::waproto::protobuf::MessageField::some(video);
            }
            _ => return,
        }
        self.send_as_is(client, to, chat, message, path);
    }

    /// A sticker or GIF whose file is on WhatsApp's servers already, sent:
    /// shown at once (with its file here, `path`, when there is one).
    fn send_as_is(
        &mut self,
        client: Arc<Client>,
        to: Jid,
        chat: String,
        message: wa::Message,
        path: String,
    ) {
        let message_id = client.generate_message_id();
        let pending_id = message_id.to_string();
        if let Some(mut shown) = content(&message) {
            shown.id = pending_id.clone();
            shown.chat = chat.clone();
            shown.from_me = true;
            shown.ts = now();
            shown.status = 0;
            shown.pending = true;
            if !path.is_empty() {
                shown.media_path = path.clone();
            }
            self.begin_optimistic_send(shown);
        }
        let expiration = self.store.ephemeral(&chat);
        let folder = self.dir.join("media");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let source = Some(path).filter(|path| !path.is_empty());
            let result = send_kept(
                &client,
                to,
                message,
                expiration,
                &chat,
                &folder,
                None,
                source.as_deref(),
                Some(message_id),
            )
            .await;
            let _ = inputs.send(result.unwrap_or_else(|error| Input::SendFailed {
                chat,
                id: pending_id,
                error: format!("Couldn't send it: {error}"),
            }));
        });
    }

    /// The stickers (`kind` "sticker") or GIFs ("gif") in the chats, newest
    /// first, each once; for stickers, the phone's recent ones and its
    /// favourites as well, and the files of the first of each shelf fetched,
    /// so the panel opens on pictures, not empty tiles.
    pub(super) fn emit_kept(&mut self, kind: &str) {
        use whatsapp_rust::waproto::protobuf::Message as _;
        let stickers = kind != "gif";
        if stickers && let Some(cached) = self.cached_stickers.clone() {
            self.emit.emit(&Event::Kept {
                kind,
                items: &cached,
            });
            if !self.stickers_fetched_ahead {
                self.fetch_ahead(&cached);
            }
            return;
        }
        let rows = self
            .store
            .media_of_kind(if stickers { "sticker" } else { "gif" }, 3000, !stickers)
            .unwrap_or_default();
        let favorites = if stickers {
            self.store.favorite_stickers()
        } else {
            HashSet::new()
        };
        let mut seen: HashMap<String, usize> = HashMap::new();
        let mut items: Vec<Kept> = Vec::new();
        for (chat, id, media, path, thumb, from_me, ts) in rows {
            let (hash, emojis, label, sound) = if !stickers {
                match wa::message::VideoMessage::decode_from_slice(&media) {
                    Ok(video) if video.gif_playback.unwrap_or(false) => (
                        video.file_sha256.clone(),
                        String::new(),
                        String::new(),
                        false,
                    ),
                    _ => continue,
                }
            } else {
                match wa::message::StickerMessage::decode_from_slice(&media) {
                    // Animated (Lottie) ones aren't pictures here.
                    Ok(sticker) if !sticker.is_lottie.unwrap_or(false) => (
                        sticker.file_sha256.clone(),
                        sticker.emojis.clone().unwrap_or_default(),
                        sticker.accessibility_label.clone().unwrap_or_default(),
                        sticker_sound(&sticker).is_some(),
                    ),
                    _ => continue,
                }
            };
            let hash = {
                use base64::Engine as _;
                hash.map(|hash| base64::engine::general_purpose::STANDARD.encode(hash))
                    .unwrap_or_else(|| id.clone())
            };
            if let Some(&at) = seen.get(&hash) {
                // Seen already, newer: only who sent it (and when) is added.
                let known = &mut items[at];
                known.sent |= from_me;
                known.received |= !from_me;
                if from_me {
                    known.used = known.used.max(ts);
                } else {
                    known.got = known.got.max(ts);
                }
                if (known.path.is_empty() || !Path::new(&known.path).is_file())
                    && !path.is_empty()
                    && Path::new(&path).is_file()
                {
                    known.path = path;
                }
                if known.emojis.is_empty() {
                    known.emojis = emojis;
                }
                if known.label.is_empty() {
                    known.label = label;
                }
                // The same picture, once sent with its sound: that one is
                // what the panel sends, so the sound goes with it.
                if sound && !known.sound {
                    known.sound = true;
                    known.chat = chat;
                    known.id = id;
                }
                continue;
            }
            seen.insert(hash.clone(), items.len());
            items.push(Kept {
                chat,
                id,
                path,
                thumb_path: String::new(),
                thumb,
                favorite: favorites.contains(&hash),
                hash,
                emojis,
                label,
                sent: from_me,
                received: !from_me,
                used: if from_me { ts } else { 0 },
                got: if from_me { 0 } else { ts },
                sound,
            });
        }
        let mut thumb_jobs: Vec<(String, String, String, String)> = Vec::new();
        let mut sticker_files: Vec<sticker_twins::StickerFile> = Vec::new();
        if stickers {
            // The phone's recent stickers and its favourites, known by their
            // file alone: the same sticker from a chat here is the one shown.
            for (hash, media, path, recent) in self.store.sticker_files() {
                let favorite = favorites.contains(&hash);
                if let Some(&at) = seen.get(&hash) {
                    let known = &mut items[at];
                    if recent > 0 {
                        known.sent = true;
                        known.used = known.used.max(recent);
                    }
                    if (known.path.is_empty() || !Path::new(&known.path).is_file())
                        && !path.is_empty()
                        && Path::new(&path).is_file()
                    {
                        known.path = path;
                    }
                    continue;
                }
                // No longer a favourite, and never among the phone's recent.
                if recent == 0 && !favorite {
                    continue;
                }
                let Some(id) = store::sticker_file_id(&hash) else {
                    continue;
                };
                let Ok(sticker) = wa::message::StickerMessage::decode_from_slice(&media) else {
                    continue;
                };
                seen.insert(hash.clone(), items.len());
                items.push(Kept {
                    chat: store::STICKER_FILES.to_owned(),
                    id,
                    path,
                    thumb_path: String::new(),
                    thumb: Vec::new(),
                    favorite,
                    hash,
                    emojis: sticker.emojis.clone().unwrap_or_default(),
                    label: sticker.accessibility_label.clone().unwrap_or_default(),
                    sent: recent > 0,
                    received: false,
                    used: recent,
                    got: 0,
                    sound: sticker_sound(&sticker).is_some(),
                });
            }
            // Resolve hash-cached files + thumbnails on disk, drop stale paths,
            // and filter out permanently dead CDN references (403/410) that have
            // no local file so the panel never shows blank holes or retries them
            // on every launch.
            let dead = self
                .store
                .dead_stickers(now().saturating_sub(DEAD_STICKER_TTL_SECS));
            let mut files: Vec<sticker_twins::StickerFile> = Vec::new();
            for item in &mut items {
                let hex = media::sticker_hash_base64_to_hex(&item.hash);
                if let Some(ref hex) = hex {
                    let cached = media::sticker_cache_path(&self.dir, hex);
                    if cached.is_file() {
                        item.path = cached.to_string_lossy().into_owned();
                    }
                }
                if !item.path.is_empty() && !Path::new(&item.path).is_file() {
                    item.path.clear();
                }
                if !item.path.is_empty()
                    && let Some(hex) = hex
                {
                    let thumb = media::sticker_thumb_path(&self.dir, &hex);
                    if thumb.is_file() {
                        item.thumb_path = thumb.to_string_lossy().into_owned();
                    } else {
                        thumb_jobs.push((
                            item.chat.clone(),
                            item.id.clone(),
                            item.path.clone(),
                            hex.clone(),
                        ));
                    }
                    files.push(sticker_twins::StickerFile {
                        hash: item.hash.clone(),
                        hex,
                        path: item.path.clone(),
                    });
                }
            }
            items.retain(|item| !item.path.is_empty() || !dead.contains(&item.hash));
            // The same picture in several files, once; then every favourite,
            // and the newest of Recent and Received.
            items = sticker_twins::merge_twins(items, &self.sticker_twins);
            items = shelves(items, SHELF);
            let shown: HashSet<&str> = items.iter().map(|item| item.hash.as_str()).collect();
            files.retain(|file| {
                shown.contains(file.hash.as_str()) || self.sticker_twins.contains_key(&file.hash)
            });
            sticker_files = files;
            let kept_keys: HashSet<(&str, &str)> = items
                .iter()
                .map(|item| (item.chat.as_str(), item.id.as_str()))
                .collect();
            thumb_jobs.retain(|(chat, id, _, _)| kept_keys.contains(&(chat.as_str(), id.as_str())));
            self.cached_stickers = Some(items.clone());
        } else {
            items.truncate(SHELF);
        }
        self.emit.emit(&Event::Kept {
            kind,
            items: &items,
        });
        if stickers {
            self.warm_sticker_thumbs(thumb_jobs, sticker_files);
            self.fetch_ahead(&items);
        }
    }

    /// Generates small static WebP thumbnails in the background for stickers
    /// already cached on disk (e.g. from older versions in `media/`) so the
    /// picker never has to decode full 512×512 animated WebPs again; then
    /// looks for the same picture among `files` (see sticker_twins.rs).
    pub(super) fn warm_sticker_thumbs(
        &self,
        jobs: Vec<(String, String, String, String)>,
        files: Vec<sticker_twins::StickerFile>,
    ) {
        let data_dir = self.dir.clone();
        let inputs = self.inputs.clone();
        let looks = self.sticker_looks.clone();
        let known = self.sticker_twins.clone();
        tokio::task::spawn_blocking(move || {
            for (chat, id, path, hex) in jobs {
                if let Some(thumb_path) =
                    media::ensure_sticker_thumb_from_file(&data_dir, Path::new(&path), &hex)
                {
                    let _ = inputs.send(Input::StickerThumbDone {
                        chat,
                        id,
                        thumb_path,
                    });
                }
            }
            let twins = sticker_twins::find_twins(&data_dir, &files, &looks, &known);
            let _ = inputs.send(Input::StickersLookedAt(twins, looks));
        });
    }

    /// Downloads, in their own lane, the files of the stickers the panel
    /// shows first: the first visible screen of Recent, Favourites and
    /// Received first, then the remaining pre-fetch budget.
    fn fetch_ahead(&mut self, items: &[Kept]) {
        // Offline, each would only fail; the next opening fetches them.
        if !self.connected || self.client.is_none() {
            return;
        }
        self.stickers_fetched_ahead = true;
        let missing = |item: &&Kept| {
            (item.path.is_empty() || !Path::new(&item.path).is_file())
                && !self
                    .media_failed
                    .contains_key(&(item.chat.clone(), item.id.clone()))
        };
        let mut by_use: Vec<&Kept> = items.iter().filter(|item| item.sent).collect();
        by_use.sort_by_key(|item| std::cmp::Reverse(item.used));
        let mut by_arrival: Vec<&Kept> = items.iter().filter(|item| item.received).collect();
        by_arrival.sort_by_key(|item| std::cmp::Reverse(item.got));
        let favorites: Vec<&Kept> = items.iter().filter(|item| item.favorite).collect();

        let mut wanted: Vec<(String, String)> = Vec::new();
        let mut push_missing = |iter: &[&Kept]| {
            for item in iter.iter().copied().filter(missing) {
                let key = (item.chat.clone(), item.id.clone());
                if !wanted.contains(&key) {
                    wanted.push(key);
                }
            }
        };
        // First visible screen of each shelf goes in front of the queue.
        push_missing(&by_use[..by_use.len().min(FIRST_SCREEN)]);
        push_missing(&favorites[..favorites.len().min(FIRST_SCREEN)]);
        push_missing(&by_arrival[..by_arrival.len().min(FIRST_SCREEN)]);
        // Remaining prefetch budget behind them.
        if by_use.len() > FIRST_SCREEN {
            push_missing(&by_use[FIRST_SCREEN..by_use.len().min(AHEAD_RECENT)]);
        }
        if favorites.len() > FIRST_SCREEN {
            push_missing(&favorites[FIRST_SCREEN..favorites.len().min(AHEAD_FAVORITES)]);
        }
        if by_arrival.len() > FIRST_SCREEN {
            push_missing(&by_arrival[FIRST_SCREEN..by_arrival.len().min(AHEAD_RECEIVED)]);
        }
        for (chat, id) in wanted {
            self.get_media(chat, id, true);
        }
    }

    /// Contact cards: one, or several in one message, as WhatsApp sends them.
    pub(super) fn send_contact_cards(
        &mut self,
        chat: String,
        contacts: Vec<String>,
        reply_to: Option<String>,
    ) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        let cards: Vec<wa::message::ContactMessage> = contacts
            .iter()
            .filter_map(|id| {
                let user = id
                    .split('@')
                    .next()
                    .filter(|user| user.chars().all(|c| c.is_ascii_digit()))?;
                // Ours goes by the name we set: "You" is only what we are here.
                let name = if self.is_me(id) {
                    self.own_name()
                } else {
                    self.name_of(id)
                };
                let name = if name.is_empty() || name == "You" {
                    format!("+{user}")
                } else {
                    name
                };
                let mut card = wa::message::ContactMessage::default();
                card.display_name = Some(name.clone());
                card.vcard = Some(vcard(&name, user));
                Some(card)
            })
            .collect();
        if cards.is_empty() {
            return;
        }
        let context = reply_to
            .as_deref()
            .and_then(|id| self.quote(&chat, id))
            .map(whatsapp_rust::waproto::protobuf::MessageField::some)
            .unwrap_or_default();
        let mut message = wa::Message::default();
        if cards.len() == 1 {
            let mut card = cards.into_iter().next().unwrap_or_default();
            card.context_info = context;
            message.contact_message = whatsapp_rust::waproto::protobuf::MessageField::some(card);
        } else {
            let mut array = wa::message::ContactsArrayMessage::default();
            array.display_name = Some(format!("{} contacts", cards.len()));
            array.contacts = cards;
            array.context_info = context;
            message.contacts_array_message =
                whatsapp_rust::waproto::protobuf::MessageField::some(array);
        }
        let expiration = self.store.ephemeral(&chat);
        let folder = self.dir.join("media");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = send_kept(
                &client, to, message, expiration, &chat, &folder, None, None, None,
            )
            .await;
            let _ =
                inputs
                    .send(result.unwrap_or_else(|error| {
                        Input::Error(format!("Couldn't send the contact: {error}"))
                    }));
        });
    }

    /// A poll: its question, options, and whether more than one can be picked.
    pub(super) fn send_poll(
        &mut self,
        chat: String,
        question: String,
        options: Vec<String>,
        multiple: bool,
    ) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        let options: Vec<String> = options
            .into_iter()
            .map(|option| option.trim().to_owned())
            .filter(|option| !option.is_empty())
            .collect();
        if question.trim().is_empty() || options.len() < 2 {
            return self.error("A poll needs a question and at least two options");
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            // WhatsApp's count: 1 for one answer, 0 for any number.
            let count = if multiple { 0 } else { 1 };
            let input = match client
                .polls()
                .create(to, question.trim(), &options, count)
                .await
            {
                Ok(created) => super::sent_input(chat, created.send_result()),
                Err(error) => Input::Error(format!("Couldn't send the poll: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// An event: its name, what it is about, when (seconds), and where.
    pub(super) fn send_event(&mut self, request: EventRequest) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = request.chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        if request.name.trim().is_empty() {
            return self.error("An event needs a name");
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let location = Some(request.location.trim().to_owned())
                .filter(|place| !place.is_empty())
                .map(|place| {
                    let mut location = wa::message::LocationMessage::default();
                    location.name = Some(place);
                    location
                });
            let params = whatsapp_rust::EventCreationParams::builder()
                .name(request.name.trim().to_owned())
                .maybe_description(
                    Some(request.description.trim().to_owned()).filter(|text| !text.is_empty()),
                )
                .maybe_start_time(Some(request.start).filter(|time| *time > 0))
                .maybe_end_time(request.end.filter(|time| *time > 0))
                .maybe_location(location)
                .extra_guests_allowed(request.guests)
                .build();
            let input = match client.events().create(to, params).await {
                Ok(created) => super::sent_input(request.chat, created.send_result()),
                Err(error) => Input::Error(format!("Couldn't send the event: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A sticker's hash (how WhatsApp names favourites) and whether it is one.
    pub(super) fn sticker_info(&self, chat: &str, id: &str) {
        use whatsapp_rust::waproto::protobuf::Message as _;
        let hash = self
            .store
            .media(chat, id)
            .ok()
            .flatten()
            .filter(|(kind, _, _)| kind == "sticker")
            .and_then(|(_, media, _)| wa::message::StickerMessage::decode_from_slice(&media).ok())
            .and_then(|sticker| sticker.file_sha256)
            .map(|hash| {
                use base64::Engine as _;
                base64::engine::general_purpose::STANDARD.encode(hash)
            })
            .unwrap_or_default();
        let favorite = !hash.is_empty() && self.store.favorite_stickers().contains(&hash);
        self.emit.emit(&Event::StickerInfo {
            chat,
            id,
            hash: &hash,
            favorite,
        });
    }

    /// Every emoji, by WhatsApp's groups, with names for searching.
    pub(super) fn emit_emoji(&self) {
        use emojis::Group;
        let groups = [
            (Group::SmileysAndEmotion, "Smileys & emotion"),
            (Group::PeopleAndBody, "People & body"),
            (Group::AnimalsAndNature, "Animals & nature"),
            (Group::FoodAndDrink, "Food & drink"),
            (Group::Activities, "Activities"),
            (Group::TravelAndPlaces, "Travel & places"),
            (Group::Objects, "Objects"),
            (Group::Symbols, "Symbols"),
            (Group::Flags, "Flags"),
        ];
        let groups: Vec<EmojiGroup> = groups
            .into_iter()
            .map(|(group, name)| EmojiGroup {
                name,
                emoji: group
                    .emojis()
                    .map(|emoji| {
                        let tones: Vec<&'static str> = emoji
                            .skin_tones()
                            .map(|iter| iter.map(|variant| variant.as_str()).collect())
                            .unwrap_or_default();
                        (
                            emoji.as_str(),
                            emoji.name(),
                            emoji.shortcodes().collect::<Vec<_>>().join(" "),
                            tones,
                        )
                    })
                    .collect(),
            })
            .collect();
        self.emit.emit(&Event::Emoji { groups: &groups });
    }
    /// Sends a location pin (latitude, longitude, optional place name and address)
    /// with instant optimistic echo.
    pub(super) fn send_location(&mut self, request: LocationRequest) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = request.chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        if !request.latitude.is_finite()
            || !request.longitude.is_finite()
            || !(-90.0..=90.0).contains(&request.latitude)
            || !(-180.0..=180.0).contains(&request.longitude)
        {
            return self.error("Location coordinates are out of range");
        }
        let context = request
            .reply_to
            .as_deref()
            .and_then(|id| self.quote(&request.chat, id));
        let mut message = build_location_message(
            request.latitude,
            request.longitude,
            &request.name,
            &request.address,
            context,
        );
        let expiration = self.store.ephemeral(&request.chat);
        if expiration > 0 {
            message.set_ephemeral_expiration(expiration);
        }
        let message_id = client.generate_message_id();
        let pending_id = message_id.to_string();
        if let Some(mut shown) = content(&message) {
            shown.id = pending_id.clone();
            shown.chat = request.chat.clone();
            shown.from_me = true;
            shown.ts = now();
            shown.status = 0;
            shown.pending = true;
            self.begin_optimistic_send(shown);
        }
        let chat = request.chat;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let req = whatsapp_rust::SendRequest::new(&to, message)
                .with_options(whatsapp_rust::SendOptions::default().with_message_id(message_id));
            let input = match client.send(req).await {
                Ok(sent) => super::sent_input(chat, &sent),
                Err(error) => Input::SendFailed {
                    chat,
                    id: pending_id,
                    error: format!("Couldn't send the location: {error}"),
                },
            };
            let _ = inputs.send(input);
        });
    }
}

#[derive(Debug, Clone, Deserialize)]
pub struct LocationRequest {
    pub chat: String,
    pub latitude: f64,
    pub longitude: f64,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub address: String,
    #[serde(default)]
    pub reply_to: Option<String>,
}

pub(super) fn build_location_message(
    latitude: f64,
    longitude: f64,
    name: &str,
    address: &str,
    context: Option<wa::ContextInfo>,
) -> wa::Message {
    use whatsapp_rust::waproto::protobuf::MessageField;
    let mut loc = wa::message::LocationMessage::default();
    loc.degrees_latitude = Some(latitude);
    loc.degrees_longitude = Some(longitude);
    loc.name = Some(name.trim().to_owned()).filter(|s| !s.is_empty());
    loc.address = Some(address.trim().to_owned()).filter(|s| !s.is_empty());
    if let Some(ctx) = context {
        loc.context_info = MessageField::some(ctx);
    }
    let mut message = wa::Message::default();
    message.location_message = MessageField::some(loc);
    message
}

/// What the interface sends for an event.
#[derive(Debug, Clone, Deserialize)]
pub struct EventRequest {
    pub chat: String,
    pub name: String,
    #[serde(default)]
    pub description: String,
    /// Seconds since 1970.
    #[serde(default)]
    pub start: i64,
    #[serde(default)]
    pub end: Option<i64>,
    #[serde(default)]
    pub location: String,
    /// Guests may bring others.
    #[serde(default)]
    pub guests: bool,
}

/// Sends a message we built, and keeps it as ours: with the sticker's or
/// GIF's file beside it, so it shows without a download.
#[allow(clippy::too_many_arguments)]
async fn send_kept(
    client: &Arc<Client>,
    to: Jid,
    mut message: wa::Message,
    expiration: u32,
    chat: &str,
    folder: &Path,
    bytes: Option<&[u8]>,
    source: Option<&str>,
    message_id: Option<whatsapp_rust::MessageId>,
) -> Result<Input, String> {
    if expiration > 0 {
        message.set_ephemeral_expiration(expiration);
    }
    let message = wrap_sound_sticker(message);
    let sent = match message_id {
        Some(id) => client
            .send(
                whatsapp_rust::SendRequest::new(&to, message)
                    .with_options(whatsapp_rust::SendOptions::default().with_message_id(id)),
            )
            .await
            .map_err(|error| error.to_string())?,
        None => client
            .send_message(to, message)
            .await
            .map_err(|error| error.to_string())?,
    };
    let mut input = super::sent_input(chat.to_owned(), &sent);
    if let Input::Sent(message) = &mut input
        && (bytes.is_some() || source.is_some())
    {
        let _ = std::fs::create_dir_all(folder);
        let extension = source
            .and_then(|source| Path::new(source).extension())
            .map(|extension| extension.to_string_lossy().into_owned())
            .unwrap_or_else(|| "webp".to_owned());
        let copy = folder.join(format!(
            "{}.{extension}",
            file_stem(&message.chat, &message.id)
        ));
        let kept = match (bytes, source) {
            (Some(bytes), _) => std::fs::write(&copy, bytes),
            (None, Some(source)) => std::fs::copy(source, &copy).map(|_| ()),
            _ => Ok(()),
        };
        if kept.is_ok() {
            message.media_path = copy.to_string_lossy().into_owned();
        }
    }
    Ok(input)
}

/// A contact card as WhatsApp writes one: the name, and the number with its
/// WhatsApp id, so the card offers to message them.
fn vcard(name: &str, user: &str) -> String {
    let name = name.replace([';', '\n', '\r'], " ");
    format!(
        "BEGIN:VCARD\nVERSION:3.0\nN:;{name};;;\nFN:{name}\nTEL;type=CELL;type=VOICE;waid={user}:+{user}\nEND:VCARD"
    )
}

/// 512×512 straight RGBA to lossy WebP, at the best quality under WhatsApp's
/// size for a still sticker.
pub(super) fn encode_sticker(rgba: &[u8]) -> Result<Vec<u8>, String> {
    let side = STICKER_SIDE as usize;
    if rgba.len() != side * side * 4 {
        return Err("the picture wasn't prepared as a sticker".to_owned());
    }
    let mut best = Vec::new();
    for quality in [80.0f32, 65.0, 50.0, 35.0, 20.0] {
        let mut output: *mut u8 = std::ptr::null_mut();
        // SAFETY: `rgba` holds side×side pixels of 4 bytes, the stride given;
        // libwebp allocates `output`, freed below with WebPFree.
        let size = unsafe {
            libwebp_sys::WebPEncodeRGBA(
                rgba.as_ptr(),
                side as i32,
                side as i32,
                (side * 4) as i32,
                quality,
                &mut output,
            )
        };
        if size == 0 || output.is_null() {
            return Err("the sticker couldn't be made".to_owned());
        }
        // SAFETY: libwebp wrote `size` bytes at `output`.
        best = unsafe { std::slice::from_raw_parts(output, size) }.to_vec();
        // SAFETY: allocated by libwebp above, freed once.
        unsafe { libwebp_sys::WebPFree(output.cast()) };
        if best.len() <= STICKER_MAX {
            break;
        }
    }
    Ok(best)
}

/// The panel's stickers kept: every favourite, and the newest `limit` of
/// Recent (by when sent) and of Received (by when they came).
fn shelves(items: Vec<Kept>, limit: usize) -> Vec<Kept> {
    let rank = |key: fn(&Kept) -> (bool, i64)| {
        let mut order: Vec<(i64, usize)> = items
            .iter()
            .enumerate()
            .filter(|(_, item)| key(item).0)
            .map(|(at, item)| (key(item).1, at))
            .collect();
        order.sort_by_key(|(when, at)| (std::cmp::Reverse(*when), *at));
        order
            .into_iter()
            .take(limit)
            .map(|(_, at)| at)
            .collect::<HashSet<usize>>()
    };
    let recent = rank(|item| (item.sent, item.used));
    let received = rank(|item| (item.received, item.got));
    items
        .into_iter()
        .enumerate()
        .filter(|(at, item)| item.favorite || recent.contains(at) || received.contains(at))
        .map(|(_, item)| item)
        .collect()
}

#[cfg(test)]
pub(super) mod tests {
    use super::*;

    pub(in crate::engine) fn kept(
        id: &str,
        sent: Option<i64>,
        got: Option<i64>,
        favorite: bool,
    ) -> Kept {
        Kept {
            chat: "c".into(),
            id: id.into(),
            path: String::new(),
            thumb_path: String::new(),
            thumb: Vec::new(),
            hash: id.into(),
            favorite,
            emojis: String::new(),
            label: String::new(),
            sent: sent.is_some(),
            received: got.is_some(),
            used: sent.unwrap_or(0),
            got: got.unwrap_or(0),
            sound: false,
        }
    }

    #[test]
    fn only_a_sound_sticker_is_marked_for_the_panel() {
        let silent = serde_json::to_value(kept("a", Some(1), None, false)).unwrap();
        assert!(silent.get("sound").is_none());
        let sound = Kept {
            sound: true,
            ..kept("b", Some(1), None, false)
        };
        assert_eq!(serde_json::to_value(sound).unwrap()["sound"], true);
    }

    #[test]
    fn shelves_keep_every_favourite_and_the_newest_of_each() {
        let items = vec![
            kept("old-favourite", None, Some(1), true),
            kept("sent-new", Some(50), None, false),
            kept("sent-old", Some(5), None, false),
            kept("got-new", None, Some(40), false),
            kept("got-old", None, Some(4), false),
        ];
        let ids: Vec<String> = shelves(items, 1).into_iter().map(|item| item.id).collect();
        assert_eq!(ids, ["old-favourite", "sent-new", "got-new"]);
    }

    #[test]
    fn a_recent_sticker_from_the_phone_is_a_sticker_message() {
        use whatsapp_rust::waproto::protobuf::Message as _;
        let mut meta = wa::StickerMetadata::default();
        meta.file_sha256 = Some(vec![7; 32]);
        meta.file_enc_sha256 = Some(vec![8; 32]);
        meta.media_key = Some(vec![9; 32]);
        meta.direct_path = Some("/v/t62/x.enc".into());
        meta.width = Some(512);
        meta.height = Some(512);
        let (hash, media) = recent_sticker(&meta).unwrap();
        assert_eq!(
            store::sticker_file_hash(&store::sticker_file_id(&hash).unwrap()).unwrap(),
            hash
        );
        let sticker = wa::message::StickerMessage::decode_from_slice(&media).unwrap();
        assert_eq!(sticker.direct_path.as_deref(), Some("/v/t62/x.enc"));
        assert_eq!(sticker.mimetype.as_deref(), Some("image/webp"));
        // An animated (Lottie) one, or one without its place on the servers: none.
        meta.is_lottie = Some(true);
        assert!(recent_sticker(&meta).is_none());
        meta.is_lottie = None;
        meta.direct_path = None;
        assert!(recent_sticker(&meta).is_none());
    }

    #[test]
    fn a_sticker_is_webp_and_small() {
        let side = STICKER_SIDE as usize;
        let mut rgba = vec![0u8; side * side * 4];
        for (index, pixel) in rgba.chunks_mut(4).enumerate() {
            let (x, y) = (index % side, index / side);
            pixel.copy_from_slice(&[
                (x % 256) as u8,
                (y % 256) as u8,
                128,
                if x < side / 2 { 255 } else { 0 },
            ]);
        }
        let webp = encode_sticker(&rgba).unwrap();
        assert_eq!(&webp[..4], b"RIFF");
        assert_eq!(&webp[8..12], b"WEBP");
        assert!(webp.len() <= STICKER_MAX);
    }

    #[test]
    fn a_contact_card_carries_the_whatsapp_id() {
        let card = vcard("Ayşe; Yılmaz", "905551112233");
        assert!(card.contains("FN:Ayşe  Yılmaz"));
        assert!(card.contains("waid=905551112233:+905551112233"));
    }

    #[test]
    fn a_location_message_round_trips_through_content() {
        let msg = build_location_message(41.0082, 28.9784, "Istanbul", "Sultanahmet", None);
        let shown = content(&msg).unwrap();
        assert_eq!(shown.kind, "location");
        assert_eq!(shown.file_name, "41.008200,28.978400");
        assert_eq!(shown.caption, "Istanbul\nSultanahmet");
    }
}
