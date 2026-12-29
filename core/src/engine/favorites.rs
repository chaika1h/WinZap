//! Favourite stickers, the same here and on the phone.
//!
//! WhatsApp keeps them among an account's settings: a change made here is
//! written there, and the phone and the other linked devices follow; a change
//! of theirs comes as an event. One that couldn't be written yet (no
//! connection) waits in the archive.

use std::path::Path;

use crate::store::{self, FavoriteChange};

use super::*;
use wa::message::StickerMessage;
use wa::sync_action_value::StickerAction;
use whatsapp_rust::types::events::FavoriteStickerUpdate;
use whatsapp_rust::waproto::protobuf::MessageField;

impl Engine {
    /// A sticker made a favourite here, or no longer one.
    pub(super) fn change_favorite(&mut self, hash: &str, on: bool) {
        let _ = self.store.set_favorite_sticker(hash, on);
        // One whose file has no hash is known by its message, and only here.
        if store::sticker_file_id(hash).is_none() {
            return;
        }
        if on
            && let Some((sticker, _)) = self.sticker_named(hash)
            && let Some((hash, media)) = compose::sticker_sent_again(&sticker)
            && !self
                .store
                .sticker_files()
                .iter()
                .any(|(it, ..)| *it == hash)
        {
            // It stays when the message it was found in is deleted.
            let _ = self.store.set_sticker_file(&hash, &media, 0);
        }
        let _ = self.store.queue_favorite(&FavoriteChange {
            hash: hash.to_owned(),
            on,
            at: whatsapp_rust::time::now_millis(),
        });
        self.pump_favorites();
    }

    /// A change made on the phone, or on another device.
    pub(super) fn favorite_elsewhere(&mut self, update: &FavoriteStickerUpdate) {
        let hash = &update.filehash;
        if let Some(ours) = self.store.waiting_favorite(hash) {
            let theirs = update.action_timestamp.map(|at| at.as_millis());
            // Ours is on its way and is the later one.
            if theirs.is_none_or(|theirs| theirs <= ours.at) {
                return;
            }
            let _ = self.store.favorite_told(&ours);
        }
        let on = update.action.is_favorite.unwrap_or(false);
        let _ = self.store.set_favorite_sticker(hash, on);
        // With what downloads it: a favourite never sent in a chat here shows
        // in the panel all the same.
        if on && let Some(media) = compose::favorite_sticker(hash, &update.action) {
            let _ = self.store.set_sticker_file(hash, &media, 0);
        }
        self.invalidate_stickers();
    }

    /// Writes the oldest change that waits. One at a time, as they all go
    /// into one collection; the answer comes back as [`Input::FavoriteTold`].
    pub(super) fn pump_favorites(&mut self) {
        if !self.connected || self.favorite_sync.in_flight || self.favorite_sync.retry_pending {
            return;
        }
        let Some(client) = self.client.clone() else {
            return;
        };
        while let Some(change) = self.store.next_favorite() {
            let known = self.sticker_named(&change.hash);
            if change.on && known.is_none() {
                log::warn!("a favourite sticker isn't known here any more: the phone isn't told");
                let _ = self.store.favorite_told(&change);
                continue;
            }
            self.favorite_sync.in_flight = true;
            let inputs = self.inputs.clone();
            tokio::spawn(async move {
                let result = tell(&client, &change, known).await;
                let _ = inputs.send(Input::FavoriteTold { change, result });
            });
            return;
        }
    }

    /// The change was written (with where its file is now, when it was
    /// uploaded for that), or not yet.
    pub(super) fn favorite_told(
        &mut self,
        change: &FavoriteChange,
        result: Result<Option<Vec<u8>>, String>,
    ) {
        self.favorite_sync.in_flight = false;
        if self.me.is_none() {
            return;
        }
        match result {
            Ok(media) => {
                self.favorite_sync.failures = 0;
                log::info!(
                    "the phone told of a sticker {} the favourites",
                    if change.on { "added to" } else { "taken off" }
                );
                if let Some(media) = media {
                    let _ = self.store.set_sticker_file(&change.hash, &media, 0);
                }
                let _ = self.store.favorite_told(change);
                self.pump_favorites();
            }
            Err(error) => {
                self.favorite_sync.failures = self.favorite_sync.failures.saturating_add(1);
                let wait = ReadSync::backoff(self.favorite_sync.failures);
                log::warn!(
                    "the phone not told of a favourite sticker yet: {error}; again in {}s",
                    wait.as_secs()
                );
                self.favorite_sync.retry_pending = true;
                let generation = self.favorite_sync.generation;
                let inputs = self.inputs.clone();
                tokio::spawn(async move {
                    tokio::time::sleep(wait).await;
                    let _ = inputs.send(Input::RetryFavorites(generation));
                });
            }
        }
    }

    /// A sticker by its file's hash, and its file when it is here: from the
    /// newest message with it, or the phone's own list.
    fn sticker_named(&self, hash: &str) -> Option<(StickerMessage, Option<PathBuf>)> {
        let id = store::sticker_file_id(hash)?;
        let cached = media::sticker_cache_path(&self.dir, &id);
        let with_file = |sticker: StickerMessage, path: String| {
            let file = [cached.clone(), PathBuf::from(path)]
                .into_iter()
                .find(|path| !path.as_os_str().is_empty() && path.is_file());
            (sticker, file)
        };
        let bytes = media::hash_bytes(hash)?;
        self.store
            .media_of_kind("sticker", 3000, false, true)
            .unwrap_or_default()
            .into_iter()
            .find_map(|(_, _, media, path, ..)| {
                let sticker = StickerMessage::decode_from_slice(&media).ok()?;
                if sticker.file_sha256.as_deref() != Some(&bytes[..]) {
                    return None;
                }
                Some(with_file(sticker, path))
            })
            .or_else(|| {
                let (_, media, path) = self.store.media(store::STICKER_FILES, &id).ok()??;
                let sticker = StickerMessage::decode_from_slice(&media).ok()?;
                Some(with_file(sticker, path))
            })
    }
}

/// Writes one change among the account's settings. A new favourite's file is
/// uploaded anew when it is here: the phone downloads it from where it is
/// told, and WhatsApp's servers keep a message's file for some weeks only.
async fn tell(
    client: &Client,
    change: &FavoriteChange,
    known: Option<(StickerMessage, Option<PathBuf>)>,
) -> Result<Option<Vec<u8>>, String> {
    let (mut sticker, file) = known.unzip();
    let mut moved = None;
    if change.on
        && let Some(sticker) = &mut sticker
        && let Some(file) = file.flatten()
        && let Some(bytes) = file_named(&change.hash, &file).await
    {
        use whatsapp_rust::download::MediaType;
        use whatsapp_rust::upload::UploadOptions;
        match client
            .upload(bytes, MediaType::Sticker, UploadOptions::new())
            .await
        {
            Ok(upload) => {
                sticker.url = Some(upload.url);
                sticker.direct_path = Some(upload.direct_path);
                sticker.media_key = Some(upload.media_key.to_vec());
                sticker.file_enc_sha256 = Some(upload.file_enc_sha256.to_vec());
                sticker.file_length = Some(upload.file_length);
                moved = compose::sticker_sent_again(sticker).map(|(_, media)| media);
            }
            // Where it was may do.
            Err(error) => log::info!("a favourite sticker's file not uploaded: {error}"),
        }
    }
    client
        .send_app_state_action(
            &whatsapp_rust::schemas::FAVORITE_STICKER,
            &[&change.hash],
            &written(change, sticker.as_ref()),
        )
        .await
        .map_err(|error| error.to_string())?;
    Ok(moved)
}

/// The file's bytes, if it is the very one the favourite is named by.
async fn file_named(hash: &str, file: &Path) -> Option<Vec<u8>> {
    use sha2::Digest as _;
    let file = file.to_owned();
    let bytes = tokio::task::spawn_blocking(move || std::fs::read(file))
        .await
        .ok()?
        .ok()?;
    (media::hash_bytes(hash)? == sha2::Sha256::digest(&bytes)[..]).then_some(bytes)
}

fn written(change: &FavoriteChange, sticker: Option<&StickerMessage>) -> wa::SyncActionValue {
    let mut action = StickerAction::default();
    if let Some(sticker) = sticker {
        action.url = sticker.url.clone();
        action.direct_path = sticker.direct_path.clone();
        action.media_key = sticker.media_key.clone();
        action.file_enc_sha256 = sticker.file_enc_sha256.clone();
        action.file_length = sticker.file_length;
        action.mimetype = sticker.mimetype.clone();
        action.width = sticker.width;
        action.height = sticker.height;
        action.is_lottie = sticker.is_lottie;
        action.is_avatar_sticker = sticker.is_avatar;
    }
    action.is_favorite = Some(change.on);
    let mut value = wa::SyncActionValue::default();
    value.sticker_action = MessageField::some(action);
    value.timestamp = Some(change.at);
    value
}

#[cfg(test)]
mod tests {
    use super::*;
    use base64::Engine as _;

    fn hash_of(bytes: &[u8]) -> String {
        base64::engine::general_purpose::STANDARD.encode(bytes)
    }

    fn sticker(hash: &[u8]) -> StickerMessage {
        let mut sticker = StickerMessage::default();
        sticker.file_sha256 = Some(hash.to_vec());
        sticker.file_enc_sha256 = Some(vec![8; 32]);
        sticker.media_key = Some(vec![9; 32]);
        sticker.direct_path = Some("/v/t62/a.enc".into());
        sticker.mimetype = Some("image/webp".into());
        (sticker.width, sticker.height) = (Some(512), Some(512));
        sticker
    }

    fn engine() -> Engine {
        let store = Store::open(Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = Emitter::new(|_| {});
        Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent)
    }

    fn told(hash: &str, on: bool, at: Option<i64>) -> FavoriteStickerUpdate {
        let mut action = StickerAction::default();
        action.is_favorite = Some(on);
        let time = |at| whatsapp_rust::Timestamp::from_millis(at).unwrap();
        FavoriteStickerUpdate::builder()
            .filehash(hash.to_owned())
            .timestamp(time(at.unwrap_or(0)))
            .maybe_action_timestamp(at.map(time))
            .action(Box::new(action))
            .from_full_sync(true)
            .build()
    }

    #[test]
    fn a_change_made_here_waits_until_the_phone_is_told() {
        let mut engine = engine();
        let hash = hash_of(&[1; 32]);
        engine.favorite_sticker(&hash, true);
        let waiting = engine.store.waiting_favorite(&hash).unwrap();
        assert!(waiting.on);
        // What it was before, heard again meanwhile, doesn't undo it.
        engine.favorite_elsewhere(&told(&hash, false, Some(waiting.at - 1)));
        engine.favorite_elsewhere(&told(&hash, false, None));
        assert!(engine.store.favorite_stickers().contains(&hash));
        // Taken back before it was told: that is what is told, once.
        engine.favorite_sticker(&hash, false);
        let now = engine.store.next_favorite().unwrap();
        assert!(!now.on);
        // The first one's answer isn't this one's.
        engine
            .store
            .favorite_told(&FavoriteChange {
                at: now.at - 1,
                ..now.clone()
            })
            .unwrap();
        assert!(engine.store.waiting_favorite(&hash).is_some());
        // Changed on the phone later than here: that stands.
        engine.favorite_elsewhere(&told(&hash, true, Some(now.at + 1)));
        assert!(engine.store.favorite_stickers().contains(&hash));
        assert!(engine.store.next_favorite().is_none());
    }

    #[test]
    fn a_favourite_without_a_hash_stays_here() {
        let mut engine = engine();
        engine.favorite_sticker("3EB0AA", true);
        assert!(engine.store.favorite_stickers().contains("3EB0AA"));
        assert!(engine.store.next_favorite().is_none());
    }

    #[test]
    fn twins_are_taken_off_the_phone_as_well() {
        let mut engine = engine();
        let (one, other) = (hash_of(&[1; 32]), hash_of(&[2; 32]));
        for hash in [&one, &other] {
            let update = told(hash, true, Some(5));
            engine.favorite_elsewhere(&update);
            engine.sticker_twins.insert(hash.clone(), one.clone());
        }
        assert!(engine.store.next_favorite().is_none(), "the phone knows");
        engine.favorite_sticker(&one, false);
        for hash in [&one, &other] {
            assert!(!engine.store.waiting_favorite(hash).unwrap().on);
        }
    }

    #[test]
    fn the_phone_is_told_where_a_favourites_file_is() {
        let change = FavoriteChange {
            hash: hash_of(&[1; 32]),
            on: true,
            at: 1_700_000_000_123,
        };
        let value = written(&change, Some(&sticker(&[1; 32])));
        assert_eq!(value.timestamp, Some(1_700_000_000_123));
        // Read back as one from the phone is.
        let action = value.sticker_action.as_option().unwrap();
        assert_eq!(action.is_favorite, Some(true));
        let media = compose::favorite_sticker(&change.hash, action).unwrap();
        let read = StickerMessage::decode_from_slice(&media).unwrap();
        assert_eq!(read, sticker(&[1; 32]));
        // Taken off, even one not known here any more.
        let off = FavoriteChange {
            on: false,
            ..change
        };
        let value = written(&off, None);
        let action = value.sticker_action.as_option().unwrap();
        assert_eq!(action.is_favorite, Some(false));
    }

    #[tokio::test]
    async fn only_the_very_file_is_uploaded_for_it() {
        use sha2::Digest as _;
        let path = std::env::temp_dir().join(format!("winzap-favourite-{}", std::process::id()));
        std::fs::write(&path, b"webp").unwrap();
        let named = hash_of(&sha2::Sha256::digest(b"webp"));
        assert_eq!(
            file_named(&named, &path).await.as_deref(),
            Some(&b"webp"[..])
        );
        assert!(file_named(&hash_of(&[1; 32]), &path).await.is_none());
        let _ = std::fs::remove_file(path);
    }
}
