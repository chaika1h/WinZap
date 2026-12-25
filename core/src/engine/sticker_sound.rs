//! Sound stickers: WhatsApp's stickers that carry a short sound, played
//! when the sticker is tapped. The sound is downloaded once, kept beside
//! the stickers by its hash, and given to the app to play.

use super::*;

impl Engine {
    pub(super) fn get_sticker_sound(&mut self, chat: String, id: String) {
        let audio = match self.store.media(&chat, &id) {
            Ok(Some((kind, media, _))) if kind == "sticker" => {
                wa::message::StickerMessage::decode_from_slice(&media)
                    .ok()
                    .and_then(|sticker| sticker_sound(&sticker).cloned())
            }
            _ => None,
        };
        let key = (chat.clone(), format!("sound:{id}"));
        // No sound kept, or gone from the server (not asked for again this
        // session): said, so the app doesn't wait.
        let Some(audio) = audio.filter(|_| !self.media_failed.contains_key(&key)) else {
            return self.emit.emit(&Event::StickerSoundFailed {
                chat: &chat,
                id: &id,
            });
        };
        let target = sticker_sound_path(&self.dir, &audio, &chat, &id);
        if target.is_file() {
            return self.emit.emit(&Event::StickerSound {
                chat: &chat,
                id: &id,
                path: &target.to_string_lossy(),
            });
        }
        let Some(client) = self.client.clone() else {
            return self.emit.emit(&Event::StickerSoundFailed {
                chat: &chat,
                id: &id,
            });
        };
        if !self.media_in_flight.insert(key) {
            return;
        }
        let slots = self.sticker_slots.clone();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            // A dropped connection or a busy server is tried again a few
            // times; a slot is held only while downloading.
            let mut result = Err(String::new());
            for attempt in 0..3u64 {
                if attempt > 0 {
                    tokio::time::sleep(Duration::from_secs(attempt * 2)).await;
                }
                result = {
                    let _slot = slots.acquire().await;
                    download_sticker_sound(&client, &audio, &target).await
                };
                match &result {
                    Ok(()) => break,
                    Err(error) => {
                        log::info!(
                            "sticker sound {id} not downloaded (try {}): {error}",
                            attempt + 1
                        );
                        if gone_for_good(error) {
                            break;
                        }
                    }
                }
            }
            let result = result.map(|()| target.to_string_lossy().into_owned());
            let _ = inputs.send(Input::StickerSoundDone { chat, id, result });
        });
    }

    pub(super) fn sticker_sound_done(
        &mut self,
        chat: String,
        id: String,
        result: Result<String, String>,
    ) {
        let key = (chat.clone(), format!("sound:{id}"));
        self.media_in_flight.remove(&key);
        match result {
            Ok(path) => self.emit.emit(&Event::StickerSound {
                chat: &chat,
                id: &id,
                path: &path,
            }),
            Err(error) => {
                if gone_for_good(&error) {
                    self.media_failed.insert(key, "gone");
                }
                self.emit.emit(&Event::StickerSoundFailed {
                    chat: &chat,
                    id: &id,
                });
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use whatsapp_rust::waproto::protobuf::MessageField;

    fn sound_sticker() -> wa::message::StickerMessage {
        let mut audio = wa::message::AudioMessage::default();
        audio.seconds = Some(4);
        audio.mimetype = Some("audio/ogg; codecs=opus".into());
        audio.file_sha256 = Some(vec![0xab; 32]);
        let mut sticker = wa::message::StickerMessage::default();
        sticker.file_sha256 = Some(vec![1; 32]);
        sticker.audio = Some(wa::message::sticker_message::Audio::AudioMessage(Box::new(
            audio,
        )));
        sticker
    }

    fn sticker(sticker: wa::message::StickerMessage) -> wa::Message {
        let mut message = wa::Message::default();
        message.sticker_message = MessageField::some(sticker);
        message
    }

    #[test]
    fn a_sound_sticker_says_how_long_its_sound_is() {
        assert_eq!(sticker_sound_seconds(&sound_sticker()), 4);
        // A sound of under a second still counts as one.
        let mut short = sound_sticker();
        if let Some(wa::message::sticker_message::Audio::AudioMessage(audio)) = &mut short.audio {
            audio.seconds = None;
        }
        assert_eq!(sticker_sound_seconds(&short), 1);
        assert_eq!(
            sticker_sound_seconds(&wa::message::StickerMessage::default()),
            0
        );
    }

    #[test]
    fn a_sound_sticker_is_kept_with_its_length() {
        let mut message = wa::Message::default();
        message.sticker_message = MessageField::some(sound_sticker());
        let shown = content(&message).unwrap();
        assert_eq!(shown.kind, "sticker");
        assert_eq!(shown.duration, 4);
        // As it comes from WhatsApp: inside its wrapper.
        let wrapped = wrap_sound_sticker(sticker(sound_sticker()));
        assert!(wrapped.sticker_message.as_option().is_none());
        let shown = content(&wrapped).unwrap();
        assert_eq!(shown.kind, "sticker");
        assert_eq!(shown.duration, 4);
        // A silent one keeps none.
        let mut silent = wa::Message::default();
        silent.sticker_message = MessageField::some(wa::message::StickerMessage::default());
        assert_eq!(content(&silent).unwrap().duration, 0);
    }

    #[test]
    fn only_a_sound_sticker_is_sent_wrapped() {
        let plain = wrap_sound_sticker(sticker(wa::message::StickerMessage::default()));
        assert!(plain.sticker_message.as_option().is_some());
        assert!(plain.audio_sticker_message.as_option().is_none());
        let wrapped = wrap_sound_sticker(sticker(sound_sticker()));
        let inner = wrapped
            .audio_sticker_message
            .as_option()
            .and_then(|wrapper| wrapper.message.as_option())
            .and_then(|inner| inner.sticker_message.as_option())
            .unwrap();
        assert!(sticker_sound(inner).is_some());
        // Its timer, and a forward's mark, are on the sticker it holds.
        let mut timed = sticker(sound_sticker());
        timed.set_ephemeral_expiration(86_400);
        let timed = wrap_sound_sticker(timed);
        let held = timed
            .get_base_message()
            .sticker_message
            .as_option()
            .unwrap();
        assert_eq!(
            held.context_info.as_option().unwrap().expiration,
            Some(86_400)
        );
        let forwarded = wrap_sound_sticker(wrapped.get_base_message().prepare_for_forward());
        assert!(forwarded.audio_sticker_message.as_option().is_some());
        let held = forwarded
            .get_base_message()
            .sticker_message
            .as_option()
            .unwrap();
        assert_eq!(
            held.context_info.as_option().unwrap().is_forwarded,
            Some(true)
        );
        // The library sends it as a sticker, which the server takes.
        assert_eq!(
            whatsapp_rust::wacore::send::media_type_from_message(&wrapped),
            Some("sticker")
        );
    }

    #[test]
    fn a_sound_is_kept_once_for_every_chat() {
        let dir = std::path::Path::new("data");
        let sticker = sound_sticker();
        let audio = sticker_sound(&sticker).unwrap();
        let one = sticker_sound_path(dir, audio, "1@s.whatsapp.net", "A");
        let two = sticker_sound_path(dir, audio, "2@g.us", "B");
        assert_eq!(one, two);
        assert!(one.ends_with(format!("stickers/sounds/{}.ogg", "ab".repeat(32))));
        // Without a hash: by the message instead.
        let mut bare = audio.clone();
        bare.file_sha256 = None;
        let by_message = sticker_sound_path(dir, &bare, "1@s.whatsapp.net", "A");
        assert!(by_message.starts_with(dir.join("media")));
        assert_ne!(by_message, one);
    }

    #[test]
    fn older_sound_stickers_are_marked() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let mut message = crate::store::Message {
            chat: "1@s.whatsapp.net".into(),
            id: "A".into(),
            kind: "sticker".into(),
            media: sound_sticker().encode_to_vec(),
            ..Default::default()
        };
        store.add_message(&message).unwrap();
        message.id = "B".into();
        message.media = wa::message::StickerMessage::default().encode_to_vec();
        store.add_message(&message).unwrap();
        fill_old_sticker_sounds(&store);
        let shown = store.messages("1@s.whatsapp.net", 10).unwrap();
        let length = |id: &str| shown.iter().find(|m| m.id == id).unwrap().duration;
        assert_eq!(length("A"), 4);
        assert_eq!(length("B"), 0);
        assert_eq!(store.meta("sticker_sounds_marked").as_deref(), Some("1"));
    }

    #[test]
    fn a_sticker_sound_is_said_to_the_app() {
        let event = serde_json::to_value(Event::StickerSound {
            chat: "1@s.whatsapp.net",
            id: "ID",
            path: "C:\\sound.ogg",
        })
        .unwrap();
        assert_eq!(
            event,
            serde_json::json!({"type": "sticker_sound", "chat": "1@s.whatsapp.net", "id": "ID", "path": "C:\\sound.ogg"})
        );
        let command: Command = serde_json::from_str(
            r#"{"cmd":"get_sticker_sound","chat":"1@s.whatsapp.net","id":"ID"}"#,
        )
        .unwrap();
        assert!(matches!(command, Command::GetStickerSound { .. }));
    }
}
