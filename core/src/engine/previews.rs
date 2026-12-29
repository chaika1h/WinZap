//! Previews: the small picture WhatsApp keeps beside a photo or video,
//! for messages that came without one; and a link's full preview picture,
//! which a message carries only the place of (its own is a small one).

use super::*;

/// The small picture WhatsApp keeps beside a photo or video, under the same
/// media key as the file. Messages from newer phones often carry no preview
/// of their own, only this.
struct ServerThumb {
    direct_path: Option<String>,
    media_key: Option<Vec<u8>>,
    enc_sha256: Option<Vec<u8>>,
    sha256: Option<Vec<u8>>,
    media_type: whatsapp_rust::download::MediaType,
}

impl whatsapp_rust::download::Downloadable for ServerThumb {
    fn direct_path(&self) -> Option<&str> {
        self.direct_path.as_deref()
    }
    fn media_key(&self) -> Option<&[u8]> {
        self.media_key.as_deref()
    }
    fn file_enc_sha256(&self) -> Option<&[u8]> {
        self.enc_sha256.as_deref()
    }
    fn file_sha256(&self) -> Option<&[u8]> {
        self.sha256.as_deref()
    }
    fn file_length(&self) -> Option<u64> {
        None
    }
    fn app_info(&self) -> whatsapp_rust::download::MediaType {
        self.media_type
    }
}

/// Where a photo's or video's server preview is, if it has one.
fn server_thumb(kind: &str, media: &[u8]) -> Option<ServerThumb> {
    use whatsapp_rust::download::MediaType;
    use whatsapp_rust::waproto::protobuf::Message as _;
    let thumb = match kind {
        "image" => {
            let image = wa::message::ImageMessage::decode_from_slice(media).ok()?;
            ServerThumb {
                direct_path: image.thumbnail_direct_path,
                media_key: image.media_key,
                enc_sha256: image.thumbnail_enc_sha256,
                sha256: image.thumbnail_sha256,
                media_type: MediaType::Image,
            }
        }
        "video" | "ptv" => {
            let video = wa::message::VideoMessage::decode_from_slice(media).ok()?;
            ServerThumb {
                direct_path: video.thumbnail_direct_path,
                media_key: video.media_key,
                enc_sha256: video.thumbnail_enc_sha256,
                sha256: video.thumbnail_sha256,
                media_type: MediaType::Video,
            }
        }
        _ => return None,
    };
    (thumb.direct_path.is_some() && thumb.media_key.is_some()).then_some(thumb)
}

/// Where a link's full preview picture is, from the message as it came:
/// WhatsApp sends a small one with it and keeps the full one on its
/// servers, as WhatsApp's apps show it.
fn link_thumb(proto: &[u8]) -> Option<ServerThumb> {
    use whatsapp_rust::waproto::protobuf::Message as _;
    let message = wa::Message::decode_from_slice(proto).ok()?;
    let extended = message
        .get_base_message()
        .extended_text_message
        .as_option()?;
    let thumb = ServerThumb {
        direct_path: extended.thumbnail_direct_path.clone(),
        media_key: extended.media_key.clone(),
        enc_sha256: extended.thumbnail_enc_sha256.clone(),
        sha256: extended.thumbnail_sha256.clone(),
        media_type: whatsapp_rust::download::MediaType::LinkThumbnail,
    };
    (thumb.direct_path.is_some() && thumb.media_key.is_some()).then_some(thumb)
}

/// Previews are normally a few kilobytes; high-res link preview images can
/// reach several hundred kilobytes, so cap generously at 2 MiB.
const THUMB_MAX_BYTES: u64 = 2 * 1024 * 1024;

impl Engine {
    pub(super) fn get_thumb(&mut self, chat: String, id: String) {
        let thumb = match self.store.media(&chat, &id) {
            Ok(Some((kind, media, _))) => server_thumb(&kind, &media),
            // A text: a link's full preview picture, if it has one.
            _ => self
                .store
                .original(&chat, &id)
                .ok()
                .flatten()
                .filter(|original| original.kind == "text" && !original.proto.is_empty())
                .and_then(|original| link_thumb(&original.proto)),
        };
        let key = (chat.clone(), format!("thumb:{id}"));
        // None kept, or not on the server any more (not asked for again
        // this session): said, so the asker can show something else.
        let Some(mut thumb) = thumb.filter(|_| !self.media_failed.contains_key(&key)) else {
            self.emit.emit(&Event::ThumbFailed {
                chat: &chat,
                id: &id,
            });
            return;
        };
        let Some(client) = self.client.clone() else {
            self.emit.emit(&Event::ThumbFailed {
                chat: &chat,
                id: &id,
            });
            return;
        };
        if !self.media_in_flight.insert(key) {
            return;
        }
        let slots = self.thumb_slots.clone();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let _slot = slots.acquire_owned().await;
            // A host that fails midway, and another from the start.
            let limits = whatsapp_rust::download::DownloadLimits::new(
                THUMB_MAX_BYTES * 2 + 4096,
                THUMB_MAX_BYTES * 2,
            );
            let mut bytes = client.download(&thumb, limits).await;
            if bytes.is_err()
                && thumb.media_type != whatsapp_rust::download::MediaType::LinkThumbnail
            {
                // Some clients encrypt it as a link preview instead.
                thumb.media_type = whatsapp_rust::download::MediaType::LinkThumbnail;
                bytes = client.download(&thumb, limits).await;
            }
            let (thumb, gone) = match bytes {
                Ok(bytes)
                    if !bytes.is_empty()
                        && (bytes.len() as u64) < THUMB_MAX_BYTES
                        && crate::shape::known_and_bearable(
                            &bytes,
                            crate::shape::MOST_PREVIEW_PIXELS,
                        ) =>
                {
                    (Some(bytes), false)
                }
                Ok(_) => (None, true),
                Err(error) => {
                    let text = error.to_string();
                    log::info!("preview not downloaded: {text}");
                    (None, gone_for_good(&text))
                }
            };
            let _ = inputs.send(Input::ThumbDone {
                chat,
                id,
                thumb,
                gone,
            });
        });
    }

    pub(super) fn thumb_done(
        &mut self,
        chat: String,
        id: String,
        thumb: Option<Vec<u8>>,
        gone: bool,
    ) {
        let key = (chat.clone(), format!("thumb:{id}"));
        self.media_in_flight.remove(&key);
        let Some(thumb) = thumb else {
            if gone {
                self.media_failed.insert(key, "gone");
            }
            self.emit.emit(&Event::ThumbFailed {
                chat: &chat,
                id: &id,
            });
            return;
        };
        let _ = self.store.set_thumb(&chat, &id, &thumb);
        use base64::Engine as _;
        self.emit.emit(&Event::Thumb {
            chat: &chat,
            id: &id,
            thumb: base64::engine::general_purpose::STANDARD.encode(&thumb),
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use whatsapp_rust::waproto::protobuf::Message as _;

    #[test]
    fn a_link_with_a_full_preview_says_where_it_is() {
        let mut extended = wa::message::ExtendedTextMessage::default();
        extended.text = Some("https://example.com".into());
        extended.jpeg_thumbnail = Some(vec![1, 2, 3]);
        let mut message = wa::Message::default();
        message.extended_text_message =
            whatsapp_rust::waproto::protobuf::MessageField::some(extended.clone());
        // Only the small one: nothing to fetch.
        assert!(link_thumb(&message.encode_to_vec()).is_none());
        extended.thumbnail_direct_path = Some("/v/t62/link".into());
        extended.media_key = Some(vec![7; 32]);
        message.extended_text_message =
            whatsapp_rust::waproto::protobuf::MessageField::some(extended);
        let thumb = link_thumb(&message.encode_to_vec()).unwrap();
        assert_eq!(thumb.direct_path.as_deref(), Some("/v/t62/link"));
        assert_eq!(
            thumb.media_type,
            whatsapp_rust::download::MediaType::LinkThumbnail
        );
        assert!(link_thumb(b"not a message").is_none());
    }

    #[test]
    fn no_preview_is_said_for_the_gallery() {
        let event = serde_json::to_value(Event::ThumbFailed {
            chat: "1@s.whatsapp.net",
            id: "ID",
        })
        .unwrap();
        assert_eq!(
            event,
            serde_json::json!({"type": "thumb_failed", "chat": "1@s.whatsapp.net", "id": "ID"})
        );
        // A photo with no preview kept on the server: nothing to fetch.
        let mut image = wa::message::ImageMessage::default();
        image.media_key = Some(vec![7; 32]);
        assert!(server_thumb("image", &image.encode_to_vec()).is_none());
        image.thumbnail_direct_path = Some("/v/t62/thumb".into());
        assert!(server_thumb("image", &image.encode_to_vec()).is_some());
    }
}
