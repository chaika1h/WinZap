//! Stickers whose file is gone from WhatsApp's servers, asked of the phone.
//!
//! The phone tells its favourites (and the stickers it sent last) by where
//! their files are on WhatsApp's servers, as they were when each was made a
//! favourite. The servers keep a file for some weeks, so most of an older
//! collection can't be downloaded from there, and left at that the panel
//! showed a handful of somebody's favourites. The phone still has the files:
//! asked by their hashes, it uploads them again and says where they are now.

use std::path::Path;

use crate::store;

use super::*;
use wa::message::peer_data_operation_request_message::RequestStickerReupload;
use wa::message::{
    PeerDataOperationRequestMessage, PeerDataOperationRequestResponseMessage,
    PeerDataOperationRequestType, ProtocolMessage, StickerMessage,
};
use whatsapp_rust::waproto::protobuf::MessageField;

/// Those found gone within this long are asked for together.
const TOGETHER: Duration = Duration::from_secs(2);
/// In one request, at most; and how far apart the requests are. The phone
/// uploads each file.
const IN_ONE: usize = 20;
const APART: Duration = Duration::from_secs(1);
/// One not sent again isn't asked for again sooner than this.
const PATIENCE: Duration = Duration::from_secs(12 * 3600);
/// Of the phone's recent stickers, only the latest are asked for; favourites
/// all are.
const RECENT: usize = 60;
/// One the phone sent again, but not there yet, is fetched once more then.
const NOT_YET: Duration = Duration::from_secs(20);
/// After the last of a batch is here, before the panel's list is made again.
const SETTLED: Duration = Duration::from_millis(800);

#[derive(Default)]
pub(super) struct Again {
    /// Asked of the phone, by hash, and when.
    asked: HashMap<String, Instant>,
    /// Sent again by the phone, their files being downloaded.
    coming: HashSet<String>,
    /// Those here since the panel's list was made.
    came: HashSet<String>,
    /// Fetched once more already, or about to be.
    once_more: HashSet<String>,
    asking_soon: bool,
    showing_soon: bool,
}

impl Engine {
    /// Some of the panel's stickers may be gone from WhatsApp's servers.
    pub(super) fn ask_for_stickers_soon(&mut self) {
        if !std::mem::replace(&mut self.sticker_again.asking_soon, true) {
            self.later(TOGETHER, Input::AskForStickers);
        }
    }

    fn later(&self, wait: Duration, input: Input) {
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            tokio::time::sleep(wait).await;
            let _ = inputs.send(input);
        });
    }

    pub(super) fn ask_for_stickers(&mut self) {
        self.sticker_again.asking_soon = false;
        // Offline, the next opening of the panel asks.
        let Some(client) = self.client.clone().filter(|_| self.connected) else {
            return;
        };
        let gone = self.gone_stickers();
        if gone.is_empty() {
            return;
        }
        let at = Instant::now();
        self.sticker_again
            .asked
            .extend(gone.iter().map(|hash| (hash.clone(), at)));
        log::info!(
            "{} sticker(s) gone from WhatsApp's servers: asking the phone ({} favourites in all)",
            gone.len(),
            self.store.favorite_stickers().len()
        );
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            for (turn, part) in gone.chunks(IN_ONE).enumerate() {
                if turn > 0 {
                    tokio::time::sleep(APART).await;
                }
                if let Err(error) = ask_phone(&client, part).await {
                    log::warn!("stickers not asked of the phone: {error}");
                    let _ = inputs.send(Input::StickersNotAsked(part.to_vec()));
                }
            }
        });
    }

    /// The favourites, and the phone's latest stickers, whose file is neither
    /// here nor on WhatsApp's servers; not those asked for a while ago.
    fn gone_stickers(&self) -> Vec<String> {
        let dead = self.store.dead_stickers(compose::dead_since());
        if dead.is_empty() {
            return Vec::new();
        }
        let files = self.store.sticker_files();
        let paths: HashMap<&str, &str> = files
            .iter()
            .map(|(hash, _, path, _)| (hash.as_str(), path.as_str()))
            .collect();
        let here = |hash: &str| {
            paths
                .get(hash)
                .is_some_and(|path| Path::new(path).is_file())
                || media::sticker_hash_base64_to_hex(hash)
                    .is_some_and(|hex| media::sticker_cache_path(&self.dir, &hex).is_file())
        };
        let mut favorites: Vec<String> = self.store.favorite_stickers().into_iter().collect();
        favorites.sort();
        let recent = files
            .iter()
            .filter(|(.., recent)| *recent > 0)
            .take(RECENT)
            .map(|(hash, ..)| hash.clone());
        let mut seen = HashSet::new();
        favorites
            .into_iter()
            .chain(recent)
            .filter(|hash| {
                dead.contains(hash)
                    && !here(hash)
                    && self
                        .sticker_again
                        .asked
                        .get(hash)
                        .is_none_or(|at| at.elapsed() >= PATIENCE)
                    && seen.insert(hash.clone())
            })
            .collect()
    }

    /// The request didn't go out: they are asked for the next time.
    pub(super) fn stickers_not_asked(&mut self, hashes: &[String]) {
        for hash in hashes {
            self.sticker_again.asked.remove(hash);
        }
    }

    /// The phone's answer: where the files it uploaded again are.
    pub(super) fn stickers_answered(&mut self, answer: &PeerDataOperationRequestResponseMessage) {
        let results = &answer.peer_data_operation_result;
        let (mut again, mut moved) = (0, 0);
        let mut said: std::collections::BTreeMap<String, u32> = Default::default();
        for result in results {
            let how = result
                .media_upload_result
                .map_or("nothing".to_owned(), |how| format!("{how:?}"));
            *said.entry(how).or_default() += 1;
        }
        for (hash, media) in results.iter().filter_map(|result| {
            let sticker = result.sticker_message.as_option()?;
            compose::sticker_sent_again(sticker)
        }) {
            // Only what was asked for: nothing else is put among them.
            if !self.sticker_again.asked.contains_key(&hash) {
                continue;
            }
            again += 1;
            let old = store::sticker_file_id(&hash)
                .and_then(|id| self.store.media(store::STICKER_FILES, &id).ok()?);
            if old.is_none_or(|(_, old, _)| moved_to(&old, &media).is_some()) {
                moved += 1;
            }
            let _ = self.store.set_sticker_file(&hash, &media, 0);
            self.fetch_sticker_again(&hash);
        }
        log::info!(
            "the phone answered for {} sticker(s): {again} sent again, {moved} of them in a new \
             place (it said {said:?})",
            results.len()
        );
    }

    /// Fetches one from where the phone said last that it is.
    pub(super) fn fetch_sticker_again(&mut self, hash: &str) {
        let Some(id) = store::sticker_file_id(hash) else {
            return;
        };
        let _ = self.store.clear_sticker_dead(hash);
        let key = (store::STICKER_FILES.to_owned(), id);
        self.media_failed.remove(&key);
        self.sticker_again.coming.insert(hash.to_owned());
        self.get_media(key.0.clone(), key.1.clone(), true);
        // Here already, or nothing to fetch it with.
        if !self.media_in_flight.contains(&key) {
            let here = media::sticker_cache_path(&self.dir, &key.1).is_file();
            self.sticker_settled(hash, here);
        }
    }

    /// The download of a sticker is over; one the phone sent again goes into
    /// the panel, with the others that come with it.
    pub(super) fn sticker_settled(&mut self, hash: &str, here: bool) {
        if !self.sticker_again.coming.remove(hash) {
            return;
        }
        if here {
            self.sticker_again.came.insert(hash.to_owned());
        } else if self.sticker_again.once_more.insert(hash.to_owned()) {
            // Uploaded a moment ago: the server asked may not have it yet.
            self.later(NOT_YET, Input::StickerOnceMore(hash.to_owned()));
        }
        if self.sticker_again.coming.is_empty()
            && !self.sticker_again.came.is_empty()
            && !std::mem::replace(&mut self.sticker_again.showing_soon, true)
        {
            self.later(SETTLED, Input::ShowStickersAgain);
        }
    }

    pub(super) fn show_stickers_again(&mut self) {
        self.sticker_again.showing_soon = false;
        // More on their way: with those.
        if !self.sticker_again.coming.is_empty() {
            return;
        }
        let came = std::mem::take(&mut self.sticker_again.came);
        self.invalidate_stickers();
        self.emit_kept("sticker");
        // One shown from a message is sent from it too: by where its file is
        // now, or who gets it couldn't download it.
        let shown: Vec<(String, String, String)> = self
            .cached_stickers
            .iter()
            .flatten()
            .filter(|item| item.chat != store::STICKER_FILES && came.contains(&item.hash))
            .map(|item| (item.chat.clone(), item.id.clone(), item.hash.clone()))
            .collect();
        for (chat, id, hash) in shown {
            if let Ok(Some((_, old, _))) = self.store.media(&chat, &id)
                && let Some(new) = self.other_address(&hash, &old)
            {
                let _ = self.store.set_media(&chat, &id, &new);
            }
        }
    }

    /// A message's sticker with where the phone's own list says its file is,
    /// when that is another place: a favourite can have been uploaded again
    /// since the message.
    pub(super) fn other_address(&self, hash: &str, media: &[u8]) -> Option<Vec<u8>> {
        let id = store::sticker_file_id(hash)?;
        let (_, other, _) = self.store.media(store::STICKER_FILES, &id).ok()??;
        moved_to(media, &other)
    }

    /// A sticker sent from where our phone uploaded it says the hash of what
    /// is there (its file here, `path`), not the one it is a favourite by:
    /// whoever gets it holds the file to it.
    pub(super) fn named_as_it_is(&self, sticker: &mut StickerMessage, path: &str) {
        let phones = media::sticker_hash_from_media(&sticker.encode_to_vec())
            .and_then(|hash| store::sticker_file_id(&hash))
            .and_then(|id| self.store.media(store::STICKER_FILES, &id).ok()?)
            .and_then(|(_, media, _)| StickerMessage::decode_from_slice(&media).ok());
        if phones.is_some_and(|phones| phones.direct_path == sticker.direct_path)
            && let Ok(hash) = phone_copies::hash_of(Path::new(path))
        {
            sticker.file_sha256 = Some(hash);
        }
    }
}

/// `media` pointing at the file `other` points at, the same picture; `None`
/// when that is the same place.
fn moved_to(media: &[u8], other: &[u8]) -> Option<Vec<u8>> {
    let mut sticker = StickerMessage::decode_from_slice(media).ok()?;
    let other = StickerMessage::decode_from_slice(other).ok()?;
    if other.direct_path.is_none()
        || other.direct_path == sticker.direct_path
        || other.file_sha256 != sticker.file_sha256
    {
        return None;
    }
    // Another upload has another key.
    sticker.direct_path = other.direct_path;
    sticker.url = other.url;
    sticker.media_key = other.media_key;
    sticker.file_enc_sha256 = other.file_enc_sha256;
    sticker.file_length = other.file_length.or(sticker.file_length);
    sticker.media_key_timestamp = other.media_key_timestamp;
    Some(sticker.encode_to_vec())
}

/// The phone's answer about stickers, if a message is one: from our own
/// phone, nobody else's.
pub(super) fn answer<'a>(
    message: &'a wa::Message,
    info: &MessageInfo,
) -> Option<&'a PeerDataOperationRequestResponseMessage> {
    if !info.source.is_from_me || info.source.sender.device != 0 {
        return None;
    }
    message
        .protocol_message
        .as_option()?
        .peer_data_operation_request_response_message
        .as_option()
        .filter(|answer| {
            answer.peer_data_operation_request_type
                == Some(PeerDataOperationRequestType::UPLOAD_STICKER)
        })
}

fn request(hashes: &[String]) -> wa::Message {
    let mut request = PeerDataOperationRequestMessage::default();
    request.peer_data_operation_request_type = Some(PeerDataOperationRequestType::UPLOAD_STICKER);
    request.request_sticker_reupload = hashes
        .iter()
        .map(|hash| {
            let mut sticker = RequestStickerReupload::default();
            sticker.file_sha256 = Some(hash.clone());
            sticker
        })
        .collect();
    let mut protocol = ProtocolMessage::default();
    protocol.r#type =
        Some(wa::message::protocol_message::Type::PEER_DATA_OPERATION_REQUEST_MESSAGE);
    protocol.peer_data_operation_request_message = MessageField::some(request);
    let mut message = wa::Message::default();
    message.protocol_message = MessageField::some(protocol);
    message
}

/// Sends the request to our own phone, as WhatsApp's linked devices ask it
/// for things ("peer" messages): sealed for that one device, shown nowhere.
/// The library sends its own kinds of request this way, and not this one.
async fn ask_phone(client: &Client, hashes: &[String]) -> Result<(), String> {
    use whatsapp_rust::NodeBuilder;
    use whatsapp_rust::wacore::message_processing::EncType;
    use whatsapp_rust::wacore::messages::MessageUtils;
    let phone = client
        .lid()
        .or_else(|| client.pn())
        .ok_or("not linked")?
        .to_non_ad();
    client
        .signal()
        .assert_sessions(std::slice::from_ref(&phone))
        .await
        .map_err(|error| error.to_string())?;
    let plain = MessageUtils::encode_and_pad(&request(hashes));
    let (kind, sealed) = client
        .signal()
        .encrypt_message(&phone, &plain)
        .await
        .map_err(|error| error.to_string())?;
    let first = kind == EncType::PreKeyMessage;
    let mut parts = vec![
        NodeBuilder::new("meta").attr("appdata", "default").build(),
        NodeBuilder::new("enc")
            .attrs([("v", "2"), ("type", if first { "pkmsg" } else { "msg" })])
            .bytes(sealed)
            .build(),
    ];
    // The first message to a device says who we are.
    let device = client.persistence_manager().get_device_snapshot();
    let identity =
        whatsapp_rust::wacore::send::needs_device_identity(first, device.account.as_deref())
            .map_err(|error| error.to_string())?;
    if let Some(identity) = identity {
        parts.push(NodeBuilder::new("device-identity").bytes(identity).build());
    }
    let node = NodeBuilder::new("message")
        .attr("to", phone)
        .attr("id", client.generate_message_id().as_str())
        .attr("type", "text")
        .attr("category", "peer")
        .attr("push_priority", "high")
        .children(parts)
        .build();
    client
        .send_node(node)
        .await
        .map_err(|error| error.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;
    use base64::Engine as _;

    fn hash(of: u8) -> String {
        base64::engine::general_purpose::STANDARD.encode([of; 32])
    }

    fn sticker(of: u8, place: &str, key: u8) -> StickerMessage {
        let mut sticker = StickerMessage::default();
        sticker.file_sha256 = Some(vec![of; 32]);
        sticker.file_enc_sha256 = Some(vec![key; 32]);
        sticker.media_key = Some(vec![key; 32]);
        sticker.direct_path = Some(place.to_owned());
        sticker
    }

    fn engine(name: &str, store: Store) -> (Engine, mpsc::UnboundedReceiver<Input>, PathBuf) {
        let dir = std::env::temp_dir().join(format!("winzap-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(dir.join("stickers")).unwrap();
        let (inputs, heard) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = Emitter::new(|_| {});
        let engine = Engine::new(dir.clone(), key, store, emit, inputs, urgent);
        (engine, heard, dir)
    }

    #[test]
    fn the_favourites_gone_from_the_servers_are_asked_for() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for of in 1..=6u8 {
            let recent = if of >= 5 { i64::from(of) } else { 0 };
            store
                .set_sticker_file(&hash(of), &sticker(of, "/old", of).encode_to_vec(), recent)
                .unwrap();
        }
        // 1 to 3 are favourites, 4 was one; 5 and 6 the phone sent lately.
        for of in 1..=3 {
            store.set_favorite_sticker(&hash(of), true).unwrap();
        }
        for of in [1, 2, 4, 5] {
            store.mark_sticker_dead(&hash(of), now()).unwrap();
        }
        let (mut engine, _heard, dir) = engine("again-asked", store);
        // Gone from the servers, but its file is here.
        let hex = media::sticker_hash_base64_to_hex(&hash(2)).unwrap();
        std::fs::write(media::sticker_cache_path(&dir, &hex), b"webp").unwrap();
        assert_eq!(engine.gone_stickers(), [hash(1), hash(5)]);
        // Once, unless the request never went out.
        let at = Instant::now();
        engine.sticker_again.asked.insert(hash(1), at);
        engine.sticker_again.asked.insert(hash(5), at);
        assert!(engine.gone_stickers().is_empty());
        engine.stickers_not_asked(&[hash(5)]);
        assert_eq!(engine.gone_stickers(), [hash(5)]);
        let _ = std::fs::remove_dir_all(dir);
    }

    #[tokio::test]
    async fn what_the_phone_sends_again_goes_into_the_panel() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        for of in [1u8, 2] {
            let media = sticker(of, "/old", of).encode_to_vec();
            store.set_sticker_file(&hash(of), &media, 0).unwrap();
            store.set_favorite_sticker(&hash(of), true).unwrap();
            store.mark_sticker_dead(&hash(of), now()).unwrap();
        }
        let (mut engine, mut heard, dir) = engine("again-came", store);
        engine.emit_kept("sticker");
        assert!(engine.cached_stickers.as_ref().unwrap().is_empty());
        engine.sticker_again.asked.insert(hash(1), Instant::now());
        // Its file, as if downloaded.
        let hex = media::sticker_hash_base64_to_hex(&hash(1)).unwrap();
        std::fs::write(media::sticker_cache_path(&dir, &hex), b"webp").unwrap();
        let mut answer = PeerDataOperationRequestResponseMessage::default();
        // 2 wasn't asked for, and 3 comes with nowhere to download it from.
        let mut nowhere = sticker(3, "", 9);
        nowhere.direct_path = None;
        for sent in [sticker(1, "/new", 8), sticker(2, "/new", 8), nowhere] {
            let mut result = wa::message::peer_data_operation_request_response_message::PeerDataOperationResult::default();
            result.sticker_message = MessageField::some(sent);
            answer.peer_data_operation_result.push(result);
        }
        engine.stickers_answered(&answer);
        let of = |engine: &Engine, of: u8| {
            let id = store::sticker_file_id(&hash(of)).unwrap();
            let (_, media, _) = engine
                .store
                .media(store::STICKER_FILES, &id)
                .unwrap()
                .unwrap();
            StickerMessage::decode_from_slice(&media).unwrap()
        };
        assert_eq!(of(&engine, 1).direct_path.as_deref(), Some("/new"));
        assert_eq!(of(&engine, 2).direct_path.as_deref(), Some("/old"));
        // Told once all that came are here.
        loop {
            match heard.recv().await.unwrap() {
                Input::ShowStickersAgain => break engine.show_stickers_again(),
                _ => continue,
            }
        }
        let shown = engine.cached_stickers.as_ref().unwrap();
        assert_eq!(shown.len(), 1);
        assert_eq!(shown[0].hash, hash(1));
        assert!(shown[0].favorite && !shown[0].path.is_empty());
        let _ = std::fs::remove_dir_all(dir);
    }

    #[tokio::test]
    async fn one_not_there_yet_is_fetched_once_more() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (mut engine, _heard, dir) = engine("again-late", store);
        let waits = |engine: &Engine| engine.sticker_again.once_more.contains(&hash(1));
        engine.sticker_settled(&hash(1), false);
        assert!(!waits(&engine), "not one the phone sent");
        engine.sticker_again.coming.insert(hash(1));
        engine.sticker_settled(&hash(1), false);
        assert!(waits(&engine));
        assert!(!engine.sticker_again.showing_soon);
        // Not here the second time either: left at that.
        engine.sticker_again.coming.insert(hash(1));
        engine.sticker_settled(&hash(1), false);
        assert!(engine.sticker_again.coming.is_empty());
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn a_sticker_says_the_hash_of_the_file_it_sends() {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (engine, _heard, dir) = engine("again-named", store);
        let kept = sticker(1, "/phone", 3);
        engine
            .store
            .set_sticker_file(&hash(1), &kept.encode_to_vec(), 0)
            .unwrap();
        let path = dir.join("stickers").join("kept.webp");
        std::fs::write(&path, b"written anew").unwrap();
        let place = path.to_string_lossy().into_owned();
        let mut sent = kept.clone();
        engine.named_as_it_is(&mut sent, &place);
        assert_eq!(sent.file_sha256, phone_copies::hash_of(&path).ok());
        // Somebody's message points at its own file, not at ours.
        let theirs = sticker(1, "/message", 2);
        let mut sent = theirs.clone();
        engine.named_as_it_is(&mut sent, &place);
        assert_eq!(sent.file_sha256, theirs.file_sha256);
        // No file here: as it was.
        let mut sent = kept.clone();
        engine.named_as_it_is(&mut sent, "");
        assert_eq!(sent.file_sha256, kept.file_sha256);
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn a_messages_sticker_can_be_had_from_the_favourites_place() {
        let mut said = sticker(1, "/message", 2);
        said.emojis = Some("🙂".to_owned());
        let said = said.encode_to_vec();
        let kept = sticker(1, "/favourite", 3).encode_to_vec();
        let moved = StickerMessage::decode_from_slice(&moved_to(&said, &kept).unwrap()).unwrap();
        assert_eq!(moved.direct_path.as_deref(), Some("/favourite"));
        assert_eq!(moved.media_key, Some(vec![3; 32]));
        assert_eq!(moved.emojis.as_deref(), Some("🙂"));
        // The same place, or another picture: nothing to try.
        assert!(moved_to(&kept, &kept).is_none());
        assert!(moved_to(&said, &sticker(4, "/other", 3).encode_to_vec()).is_none());
    }

    #[test]
    fn only_our_own_phone_answers() {
        let asked = [hash(1), hash(2)];
        let message = request(&asked);
        let protocol = message.protocol_message.as_option().unwrap();
        let sent = protocol
            .peer_data_operation_request_message
            .as_option()
            .unwrap();
        let named: Vec<_> = sent
            .request_sticker_reupload
            .iter()
            .filter_map(|sticker| sticker.file_sha256.clone())
            .collect();
        assert_eq!(named, asked);

        let mut told = PeerDataOperationRequestResponseMessage::default();
        told.peer_data_operation_request_type = Some(PeerDataOperationRequestType::UPLOAD_STICKER);
        let mut protocol = ProtocolMessage::default();
        protocol.peer_data_operation_request_response_message = MessageField::some(told);
        let mut message = wa::Message::default();
        message.protocol_message = MessageField::some(protocol);
        let mut info = MessageInfo::default();
        info.source.is_from_me = true;
        info.source.sender = "905551112233@s.whatsapp.net".parse().unwrap();
        assert!(answer(&message, &info).is_some());
        info.source.sender = "905551112233:4@s.whatsapp.net".parse().unwrap();
        assert!(answer(&message, &info).is_none());
        info.source.sender = "905551112233@s.whatsapp.net".parse().unwrap();
        info.source.is_from_me = false;
        assert!(answer(&message, &info).is_none());
    }
}
