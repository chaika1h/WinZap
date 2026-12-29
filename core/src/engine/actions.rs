//! What a message's menu does: star, pin, delete (for us or everyone),
//! and what others' deletions and pins do here.

use super::*;

/// Who deleted a message for everyone.
#[derive(Clone, Copy)]
pub(super) enum Deleter<'a> {
    Us,
    /// A group's admin, as WhatsApp itself says.
    Admin,
    /// Somebody who can delete what they wrote themselves.
    Sender(&'a str),
}

impl Engine {
    /// What WhatsApp needs to find a message again: its chat, its author
    /// in a group (or status), and whether it is ours.
    pub(super) fn target_of(&self, chat: &str, id: &str) -> Option<(Jid, Option<Jid>, bool)> {
        let original = self.store.original(chat, id).ok()??;
        let chat_jid = chat.parse::<Jid>().ok()?;
        // By the id it came with, a private one in many groups: that is how
        // the others have it too, as with receipts.
        let sender = (!original.from_me && (chat_jid.is_group() || chat == STATUS_CHAT))
            .then(|| {
                self.store
                    .receipt_sender(chat, id)
                    .unwrap_or(original.sender)
                    .parse::<Jid>()
                    .ok()
            })
            .flatten();
        Some((chat_jid, sender, original.from_me))
    }

    pub(super) fn star(&mut self, chat: String, id: String, starred: bool) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Some((chat_jid, sender, from_me)) = self.target_of(&chat, &id) else {
            return;
        };
        let _ = self.store.mark_star(&chat, &id, starred);
        self.emit.emit(&Event::Starred {
            chat: &chat,
            id: &id,
            starred,
        });
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let Ok(message_id) = whatsapp_rust::MessageId::new(id.clone()) else {
                return;
            };
            let Ok(target) =
                whatsapp_rust::MessageRef::new(&chat_jid, message_id, sender.as_ref(), from_me)
            else {
                return;
            };
            let actions = client.chat_actions();
            let result = if starred {
                actions.star_message(&target).await
            } else {
                actions.unstar_message(&target).await
            };
            if let Err(error) = result {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't star or unstar the message: {error}"
                )));
            }
        });
    }

    /// Keep in chat, as WhatsApp's: the message stays for everyone though
    /// the chat's messages disappear (or goes with them again).
    pub(super) fn keep_message(&mut self, chat: String, id: String, kept: bool) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Some((chat_jid, sender, from_me)) = self.target_of(&chat, &id) else {
            return;
        };
        self.kept_elsewhere(&chat, &id, kept);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let Ok(message_id) = whatsapp_rust::MessageId::new(id.clone()) else {
                return;
            };
            let Ok(target) =
                whatsapp_rust::MessageRef::new(&chat_jid, message_id, sender.as_ref(), from_me)
            else {
                return;
            };
            if let Err(error) = client.keep_message(&target, kept).await {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't keep or unkeep the message: {error}"
                )));
            }
        });
    }

    /// Disappearing messages whose time is up and nobody kept: gone from
    /// the archive with their downloaded files, as from the phone.
    pub(super) fn sweep_expired(&mut self) {
        let Ok(expired) = self.store.expired(now()) else {
            return;
        };
        if expired.is_empty() {
            return;
        }
        let mut by_chat: HashMap<String, Vec<(String, String)>> = HashMap::new();
        for (chat, id, path) in expired {
            by_chat.entry(chat).or_default().push((id, path));
        }
        let mut removed_files = Vec::new();
        for (chat, items) in by_chat {
            let ids: Vec<String> = items.iter().map(|(id, _)| id.clone()).collect();
            if let Err(error) = self.store.remove_messages(&chat, &ids) {
                log::warn!("disappearing messages not removed: {error}");
                continue;
            }
            for (id, path) in items {
                removed_files.push((chat.clone(), id, path));
            }
            self.emit.emit(&Event::Expired {
                chat: &chat,
                ids: &ids,
            });
            if self
                .store
                .pinned_message(&chat)
                .is_some_and(|pinned| ids.contains(&pinned))
            {
                let _ = self.store.set_pinned_message(&chat, "", 0);
                self.emit_pinned_message(&chat);
            }
        }
        if !removed_files.is_empty() {
            self.files_gone(removed_files);
            self.chats_changed();
        }
    }

    /// The files of messages that are deleted now (each with its chat, id and
    /// file) go too, off the loop. One another message has as well stays.
    pub(super) fn files_gone(&self, mut messages: Vec<(String, String, String)>) {
        messages.retain(|(_, _, path)| path.is_empty() || !self.store.has_file(path));
        if messages.is_empty() {
            return;
        }
        let media = self.dir.join("media");
        match tokio::runtime::Handle::try_current() {
            Ok(runtime) => {
                runtime.spawn_blocking(move || remove_files(&media, &messages));
            }
            Err(_) => remove_files(&media, &messages),
        }
    }

    /// A message kept or let go (by us, someone, or our phone).
    pub(super) fn kept_elsewhere(&mut self, chat: &str, id: &str, kept: bool) {
        let _ = self.store.set_kept(chat, id, kept);
        self.emit.emit(&Event::KeptInChat { chat, id, kept });
    }

    pub(super) fn pin_message(&mut self, chat: String, id: String, days: u32) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Some((chat_jid, sender, from_me)) = self.target_of(&chat, &id) else {
            return;
        };
        use whatsapp_rust::send::PinDuration;
        let duration = match days {
            0 => None,
            PIN_ALWAYS => Some(PinDuration::Always),
            1 => Some(PinDuration::Hours24),
            30 => Some(PinDuration::Days30),
            _ => Some(PinDuration::Days7),
        };
        let until = match days {
            0 => 0,
            PIN_ALWAYS => i64::MAX,
            1 => now() + 86_400,
            30 => now() + 30 * 86_400,
            _ => now() + 7 * 86_400,
        };
        let _ = self
            .store
            .set_pinned_message(&chat, if days == 0 { "" } else { &id }, until);
        self.emit_pinned_message(&chat);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let Ok(message_id) = whatsapp_rust::MessageId::new(id.clone()) else {
                return;
            };
            let Ok(target) =
                whatsapp_rust::MessageRef::new(&chat_jid, message_id, sender.as_ref(), from_me)
            else {
                return;
            };
            let result = match duration {
                Some(duration) => client.pin_message(&target, duration).await,
                None => client.unpin_message(&target).await,
            };
            if let Err(error) = result {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't pin or unpin the message: {error}"
                )));
            }
        });
    }

    pub(super) fn emit_pinned_message(&self, chat: &str) {
        let message = self.store.pinned_message(chat).map(|id| {
            match self.store.message(chat, &id) {
                Some(mut message) => {
                    self.name_mentions(&mut message);
                    Box::new(message)
                }
                // Pinned, but the message is not here (yet): the bar still
                // shows, and going to it asks for it.
                None => Box::new(Message {
                    id,
                    chat: chat.to_owned(),
                    kind: "missing".to_owned(),
                    ..Message::default()
                }),
            }
        });
        self.emit.emit(&Event::PinnedMessage { chat, message });
    }

    /// Someone (or our phone) pinned or unpinned a message.
    pub(super) fn pinned_elsewhere(
        &mut self,
        chat: &str,
        pin: &wa::message::PinInChatMessage,
        seconds: u32,
        at: i64,
    ) {
        use wa::message::pin_in_chat_message::Type;
        let Some(id) = pin.key.as_option().and_then(|key| key.id.as_deref()) else {
            return;
        };
        match pin.r#type {
            Some(Type::PIN_FOR_ALL) => {
                // 0 is WhatsApp's "Always": no end.
                // Else from when it was pinned, however late that is heard.
                let until = if seconds == 0 {
                    i64::MAX
                } else {
                    at + i64::from(seconds)
                };
                if until <= now() {
                    return;
                }
                let _ = self.store.set_pinned_message(chat, id, until);
            }
            Some(Type::UNPIN_FOR_ALL) => {
                // The pin kept here may name a message that isn't here (pins
                // from the history were once filed by the wrong id): an
                // unpin clears that one too.
                let kept = self.store.pinned_message(chat);
                let stale = kept
                    .as_deref()
                    .is_some_and(|kept| self.store.message(chat, kept).is_none());
                if kept.as_deref() == Some(id) || stale {
                    let _ = self.store.set_pinned_message(chat, "", 0);
                }
            }
            _ => return,
        }
        self.emit_pinned_message(chat);
    }

    /// A message deleted for everyone, by us (`ours`) or by its author.
    /// An edit of a message's text or caption, ours (sent here, or from
    /// the phone; `editor` None) or someone else's: only its own sender's is
    /// taken, as WhatsApp's.
    pub(super) fn edited(
        &mut self,
        chat: &str,
        id: &str,
        edited: &wa::Message,
        editor: Option<&str>,
    ) {
        let original = match self.store.original(chat, id) {
            Ok(Some(original)) if original.kind != "waiting" => original,
            Err(_) => return,
            // Not here yet, or not to be read yet: it is made when it is.
            _ => {
                let _ = self.store.keep_early_edit(
                    chat,
                    id,
                    editor.unwrap_or_default(),
                    &edited.encode_to_vec(),
                );
                return;
            }
        };
        let theirs = match editor {
            None => original.from_me,
            Some(editor) => {
                !original.from_me && (original.sender == editor || original.sender.is_empty())
            }
        };
        if !theirs {
            return;
        }
        let Some(shown) = content(edited) else {
            return;
        };
        // A call's message, told again with how the call went.
        if shown.kind == "call" {
            let mut told = Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                sender: original.sender,
                from_me: original.from_me,
                ..shown
            };
            self.people_in_call(&mut told, edited);
            self.log_call_message(&told, edited, "changed");
            self.call_told(&told);
            return;
        }
        if !self.store.edit(chat, id, &shown).unwrap_or(false) {
            return;
        }
        let Some(mut message) = self.store.message(chat, id) else {
            return;
        };
        self.decorate(chat, std::slice::from_mut(&mut message));
        self.emit.emit(&Event::Edited {
            chat,
            id,
            message: Box::new(message),
        });
        self.emit_chats();
    }

    /// Our message's new text, or its photo's, video's or document's new
    /// caption, sent as WhatsApp sends an edit; shown once WhatsApp has it.
    pub(super) fn edit_message(
        &mut self,
        chat: String,
        id: String,
        text: String,
        mentions: Vec<String>,
    ) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return self.error("This chat has no usable WhatsApp ID");
        };
        let Ok(Some(original)) = self.store.original(&chat, &id) else {
            return;
        };
        if !original.from_me {
            return;
        }
        let Some(content) = edited_content(&original, text.trim(), mentions) else {
            return self.error("This message can't be edited");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client
                .edit_message_raw(
                    to,
                    id.clone(),
                    content.clone(),
                    whatsapp_rust::EditOptions::default(),
                )
                .await
            {
                Ok(sent) => Input::Edited {
                    chat,
                    id,
                    message: Box::new(content),
                    edit: sent.message_id.to_string(),
                },
                Err(error) => Input::Error(format!("Couldn't edit the message: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A message deleted for everyone. One not here yet is kept from coming as
    /// it was. Somebody deleting what another wrote, which WhatsApp's own apps
    /// don't, deletes nothing.
    pub(super) fn revoked(&mut self, chat: &str, id: &str, by: Deleter) {
        let (text, sender) = match by {
            Deleter::Us => ("You deleted this message", ""),
            Deleter::Admin => ("This message was deleted by an admin", ""),
            Deleter::Sender(sender) => ("This message was deleted", sender),
        };
        if !sender.is_empty()
            && let Ok(Some(original)) = self.store.original(chat, id)
            && (original.from_me || (original.sender != sender && !original.sender.is_empty()))
        {
            return;
        }
        let _ = self.store.mark_gone(chat, id, Some(text), sender);
        let file = self.store.file_of(chat, id);
        if let Ok(true) = self.store.revoke(chat, id, text) {
            self.files_gone(vec![(chat.to_owned(), id.to_owned(), file)]);
            self.emit.emit(&Event::Revoked { chat, id, text });
            if self.store.pinned_message(chat).as_deref() == Some(id) {
                let _ = self.store.set_pinned_message(chat, "", 0);
                self.emit_pinned_message(chat);
            }
            self.emit_chats();
        }
    }

    /// A message deleted for us (here, or on the phone: its Delete for
    /// me): it goes, and can't come back later from the history.
    pub(super) fn deleted_for_me(&mut self, chat: &str, id: &str) {
        let _ = self.store.mark_gone(chat, id, None, "");
        let file = self.store.file_of(chat, id);
        if let Ok(true) = self.store.delete_message(chat, id) {
            self.files_gone(vec![(chat.to_owned(), id.to_owned(), file)]);
            self.emit.emit(&Event::Deleted { chat, id });
            if self.store.pinned_message(chat).as_deref() == Some(id) {
                let _ = self.store.set_pinned_message(chat, "", 0);
                self.emit_pinned_message(chat);
            }
            self.emit_chats();
        }
    }

    pub(super) fn delete_message(&mut self, chat: String, id: String, everyone: bool) {
        // One that wasn't sent is only here.
        if self.drop_going(&id) {
            return;
        }
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Some((chat_jid, sender, from_me)) = self.target_of(&chat, &id) else {
            return;
        };
        // For everyone, it goes here once WhatsApp has the deletion: emptied
        // before, one that didn't get there could not be asked for again.
        if !everyone {
            self.deleted_for_me(&chat, &id);
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let Ok(message_id) = whatsapp_rust::MessageId::new(id.clone()) else {
                return;
            };
            let Ok(target) =
                whatsapp_rust::MessageRef::new(&chat_jid, message_id, sender.as_ref(), from_me)
            else {
                return;
            };
            let error = if everyone {
                match client.revoke_message(&target).await {
                    Ok(sent) => {
                        let _ = inputs.send(Input::Deleting {
                            chat,
                            id,
                            ours: from_me,
                            sent: sent.message_id.to_string(),
                        });
                        None
                    }
                    Err(error) => Some(error.to_string()),
                }
            } else {
                client
                    .chat_actions()
                    .delete_message_for_me(&target, true, None)
                    .await
                    .err()
                    .map(|e| e.to_string())
            };
            if let Some(error) = error {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't delete the message: {error}"
                )));
            }
        });
    }
}

/// The files in `media` of messages that go (each its chat, id and file): what
/// was downloaded, what was made of it to be played, and the files of their
/// cards, which the archive doesn't list. Only what is in there: a file sent
/// from elsewhere on this PC is its owner's.
fn remove_files(media: &std::path::Path, messages: &[(String, String, String)]) {
    let Ok(root) = std::fs::canonicalize(media) else {
        return;
    };
    let inside = |file: &std::path::Path| {
        std::fs::canonicalize(file).is_ok_and(|whole| whole.starts_with(&root))
    };
    let gone: HashSet<String> = messages
        .iter()
        .map(|(chat, id, _)| file_stem(chat, id))
        .collect();
    for file in std::fs::read_dir(media).into_iter().flatten().flatten() {
        let name = file.file_name();
        if shop::card_file_of(&name.to_string_lossy()).is_some_and(|of| gone.contains(of)) {
            let _ = std::fs::remove_file(file.path());
        }
    }
    for (_, _, path) in messages.iter().filter(|(_, _, path)| !path.is_empty()) {
        let file = std::path::Path::new(path);
        for file in [file.to_owned(), file.with_extension("play.wav")] {
            if inside(&file) {
                let _ = std::fs::remove_file(&file);
            }
        }
    }
}

/// "Always", as the app asks for it: a pin with no end.
pub(super) const PIN_ALWAYS: u32 = u32::MAX;

/// What an edit sends: a text's new text (with whom it mentions), or a
/// photo's, video's or document's message again with its new caption.
/// `None` for anything else, or an empty text.
pub(super) fn edited_content(
    original: &crate::store::Original,
    text: &str,
    mentions: Vec<String>,
) -> Option<wa::Message> {
    use whatsapp_rust::waproto::protobuf::MessageField;
    match original.kind.as_str() {
        "text" => {
            if text.is_empty() {
                return None;
            }
            let mentions: Vec<String> = mentions
                .into_iter()
                .filter(|id| id.parse::<Jid>().is_ok())
                .collect();
            Some(if mentions.is_empty() {
                wa::Message::text(text.to_owned())
            } else {
                let mut context = wa::ContextInfo::default();
                context.mentioned_jid = mentions;
                wa::Message::text_with_context(text.to_owned(), context)
            })
        }
        "image" | "video" | "document" => {
            let sent = content::original_message(original)?;
            let base = sent.get_base_message();
            let caption = Some(text.to_owned()).filter(|text| !text.is_empty());
            let valid_mentions: Vec<String> = mentions
                .into_iter()
                .filter(|id| id.parse::<Jid>().is_ok())
                .collect();
            let apply_mentions =
                |ctx: &mut whatsapp_rust::waproto::protobuf::MessageField<wa::ContextInfo>| {
                    if !valid_mentions.is_empty() {
                        let mut info = ctx.as_option().cloned().unwrap_or_default();
                        info.mentioned_jid = valid_mentions.clone();
                        *ctx = MessageField::some(info);
                    } else if let Some(info) = ctx.as_option_mut() {
                        info.mentioned_jid.clear();
                    }
                };
            let mut message = wa::Message::default();
            if let Some(image) = base.image_message.as_option() {
                let mut image = image.clone();
                image.caption = caption;
                apply_mentions(&mut image.context_info);
                message.image_message = MessageField::some(image);
            } else if let Some(video) = base.video_message.as_option() {
                let mut video = video.clone();
                video.caption = caption;
                apply_mentions(&mut video.context_info);
                message.video_message = MessageField::some(video);
            } else {
                let mut document = base.document_message.as_option()?.clone();
                document.caption = caption;
                apply_mentions(&mut document.context_info);
                message.document_message = MessageField::some(document);
            }
            Some(message)
        }
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::Original;
    use whatsapp_rust::waproto::protobuf::Message as _;

    fn original(kind: &str, message: Option<wa::Message>) -> Original {
        Original {
            proto: message
                .map(|message| message.encode_to_vec())
                .unwrap_or_default(),
            kind: kind.to_owned(),
            text: String::new(),
            media: Vec::new(),
            from_me: true,
            sender: String::new(),
        }
    }

    #[test]
    fn an_edit_sends_the_new_text_or_caption() {
        let text = edited_content(
            &original("text", None),
            "hi @5",
            vec!["5@s.whatsapp.net".into(), "bad".into()],
        )
        .unwrap();
        assert_eq!(text.text_content(), Some("hi @5"));
        assert_eq!(
            text.get_base_message()
                .extended_text_message
                .as_option()
                .and_then(|extended| extended.context_info.as_option())
                .map(|context| context.mentioned_jid.clone()),
            Some(vec!["5@s.whatsapp.net".to_owned()])
        );
        assert!(edited_content(&original("text", None), "", Vec::new()).is_none());

        let mut image = wa::message::ImageMessage::default();
        image.caption = Some("old".into());
        image.url = Some("https://mmg.whatsapp.net/x".into());
        let mut sent = wa::Message::default();
        sent.image_message = whatsapp_rust::waproto::protobuf::MessageField::some(image);
        let photo = edited_content(
            &original("image", Some(sent)),
            "new @5",
            vec!["5@s.whatsapp.net".into(), "bad".into()],
        )
        .unwrap();
        let image = photo.image_message.as_option().unwrap();
        assert_eq!(image.caption.as_deref(), Some("new @5"));
        assert_eq!(
            image
                .context_info
                .as_option()
                .map(|ctx| ctx.mentioned_jid.clone()),
            Some(vec!["5@s.whatsapp.net".to_owned()])
        );
        // The photo itself is sent again unchanged.
        assert_eq!(image.url.as_deref(), Some("https://mmg.whatsapp.net/x"));
        assert!(edited_content(&original("sticker", None), "x", Vec::new()).is_none());
    }

    #[test]
    fn sweep_expired_keeps_shared_media_and_deletes_unreferenced_files() {
        let dir = std::env::temp_dir().join(format!("winzap-sweep-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        let media = dir.join("media");
        std::fs::create_dir_all(&media).unwrap();
        let shared = media.join("shared.jpg");
        let solo = media.join("solo.jpg");
        std::fs::write(&shared, b"shared").unwrap();
        std::fs::write(&solo, b"solo").unwrap();

        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(9);
        let mut engine = Engine::new(
            dir.clone(),
            key,
            store,
            Emitter::new(|_| {}),
            inputs,
            urgent,
        );
        let chat = "905551112233@s.whatsapp.net";
        let other = "905551112244@s.whatsapp.net";

        // Expired message sharing a media file with a non-expired forwarded copy.
        engine
            .store
            .add_message(&Message {
                id: "exp-shared".into(),
                chat: chat.into(),
                ts: 100,
                kind: "image".into(),
                media_path: shared.to_string_lossy().into_owned(),
                expires_at: 1,
                kept: true,
                ..Message::default()
            })
            .unwrap();
        engine
            .store
            .add_message(&Message {
                id: "kept-copy".into(),
                chat: other.into(),
                ts: 200,
                kind: "image".into(),
                media_path: shared.to_string_lossy().into_owned(),
                ..Message::default()
            })
            .unwrap();
        // Expired message with an unreferenced file.
        engine
            .store
            .add_message(&Message {
                id: "exp-solo".into(),
                chat: chat.into(),
                ts: 100,
                kind: "image".into(),
                media_path: solo.to_string_lossy().into_owned(),
                expires_at: 1,
                kept: true,
                ..Message::default()
            })
            .unwrap();
        engine.store.set_kept(chat, "exp-shared", false).unwrap();
        engine.store.set_kept(chat, "exp-solo", false).unwrap();
        assert!(engine.store.message(chat, "exp-shared").is_some());
        assert!(engine.store.message(chat, "exp-solo").is_some());

        engine.sweep_expired();

        assert!(engine.store.message(chat, "exp-shared").is_none());
        assert!(engine.store.message(chat, "exp-solo").is_none());
        assert!(engine.store.message(other, "kept-copy").is_some());
        assert!(shared.exists(), "shared media file must not be deleted");
        assert!(
            !solo.exists(),
            "unreferenced expired file should be deleted"
        );
        let _ = std::fs::remove_dir_all(&dir);
    }
}
