//! The chat's menu: adding members, leaving, clearing, muting for a while.

use super::sections::archive_range;
use super::*;

impl Engine {
    pub(super) fn add_members(&mut self, chat: String, members: Vec<String>) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let people: Vec<Jid> = members
            .iter()
            .filter_map(|id| id.parse::<Jid>().ok())
            .collect();
        if people.is_empty() {
            return;
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.groups().add_participants(&jid, &people).await {
                Ok(results) => {
                    // Some can't be added directly (privacy): WhatsApp says why.
                    let refused: Vec<String> = results
                        .iter()
                        .filter(|result| {
                            result.error.is_some()
                                || result.status.as_deref().is_some_and(|s| s != "200")
                        })
                        .map(|result| result.jid.user.to_string())
                        .collect();
                    if !refused.is_empty() {
                        let _ = inputs.send(Input::Error(format!(
                            "Couldn't add +{}: their privacy settings may only allow an invite",
                            refused.join(", +")
                        )));
                    }
                    let _ = inputs.send(Input::DetailsRefresh(chat));
                }
                Err(error) => {
                    let _ = inputs.send(Input::Error(format!("Couldn't add the members: {error}")));
                }
            }
        });
    }

    pub(super) fn leave_group(&mut self, chat: String) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            if let Err(error) = client.groups().leave(jid).await {
                let _ = inputs.send(Input::Error(format!("Couldn't leave the group: {error}")));
            }
        });
    }

    pub(super) fn clear_chat(&mut self, chat: String, keep_starred: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let newest = self.store.newest_message(&chat).ok().flatten();
        let _ = self.store.clear_messages(&chat, keep_starred);
        self.emptied(&chat);
        self.send_messages(&chat, 300);
        self.emit_chats();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let range = archive_range(&jid, newest);
            use whatsapp_rust::features::{ClearChatOptions, MediaDeletion, StarredMessages};
            let options = ClearChatOptions::default()
                .with_starred_messages(if keep_starred {
                    StarredMessages::Keep
                } else {
                    StarredMessages::Delete
                })
                .with_media(MediaDeletion::Delete);
            if let Err(error) = client
                .chat_actions()
                .clear_chat_with_options(&jid, options, Some(range))
                .await
            {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't clear the chat on your phone: {error}"
                )));
            }
        });
    }

    pub(super) fn mute_for(&mut self, chat: String, hours: Option<u32>) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let until = hours.map(|hours| now() + i64::from(hours) * 3600);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let actions = client.chat_actions();
            let result = match until {
                Some(until) => actions.mute_chat_until(&jid, until * 1000).await,
                None => actions.mute_chat(&jid).await,
            };
            let input = match result {
                Ok(()) => Input::Muted {
                    chat,
                    until: until.unwrap_or(-1),
                },
                Err(error) => Input::Error(format!("Couldn't mute or unmute the chat: {error}")),
            };
            let _ = inputs.send(input);
        });
    }
}

impl Engine {
    pub(super) fn mark_unread(&mut self, chat: String, unread: bool) {
        if !unread {
            self.mark_read(&chat);
            return;
        }
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let _ = self.store.set_marked_unread(&chat, true);
        self.emit_chats();
        let newest = self.store.newest_message(&chat).ok().flatten();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let range = archive_range(&jid, newest);
            if let Err(error) = client
                .chat_actions()
                .mark_chat_as_read(&jid, false, Some(range))
                .await
            {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't mark the chat on your phone: {error}"
                )));
            }
        });
    }

    pub(super) fn read_blocklist(&self) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            match client.blocking().get_blocklist().await {
                Ok(entries) => {
                    let entries = entries
                        .into_iter()
                        .map(|entry| {
                            (
                                entry.jid.to_non_ad_string(),
                                entry.username.map(|username| username.to_string()),
                            )
                        })
                        .collect();
                    let _ = inputs.send(Input::Blocklist(entries));
                }
                Err(error) => log::info!("blocklist not read: {error}"),
            }
        });
    }

    pub(super) fn block(&mut self, chat: String, blocked: bool) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = if blocked {
                client.blocking().block(&jid).await
            } else {
                client.blocking().unblock(&jid).await
            };
            let input = match result {
                Ok(()) => Input::Blocked { chat, blocked },
                Err(error) => Input::Error(format!(
                    "Couldn't {}: {error}",
                    if blocked { "block" } else { "unblock" }
                )),
            };
            let _ = inputs.send(input);
        });
    }

    /// Its messages went, or most of them.
    pub(super) fn emptied(&self, chat: &str) {
        let left = self.store.spoken(chat).unwrap_or_default();
        self.emit.emit(&Event::Emptied { chat, left });
    }

    pub(super) fn delete_chat(&mut self, chat: String) {
        let (Some(client), Ok(jid)) = (self.client.clone(), chat.parse::<Jid>()) else {
            return self.error("Not connected to WhatsApp");
        };
        let newest = self.store.newest_message(&chat).ok().flatten();
        let _ = self.store.delete_chat(&chat);
        self.emptied(&chat);
        self.outbox.forget_chat(&chat);
        self.emit_chats();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let range = archive_range(&jid, newest);
            if let Err(error) = client
                .chat_actions()
                .delete_chat(&jid, true, Some(range))
                .await
            {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't delete the chat on your phone: {error}"
                )));
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn a_cleared_chat_says_which_voice_messages_are_left() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let said = Arc::new(std::sync::Mutex::new(Vec::<serde_json::Value>::new()));
        let heard = said.clone();
        let emit = Emitter::new(move |event| {
            heard
                .lock()
                .unwrap()
                .push(serde_json::from_str(event).unwrap());
        });
        let engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        let chat = "905551112233@s.whatsapp.net";
        for (id, kind) in [("A", "audio"), ("B", "audio"), ("C", "text")] {
            let message = Message {
                id: id.into(),
                chat: chat.into(),
                ts: 10,
                kind: kind.into(),
                ..Message::default()
            };
            engine.store.add_message(&message).unwrap();
        }
        engine.store.set_starred(chat, "B", true).unwrap();
        engine.store.clear_messages(chat, true).unwrap();
        engine.emptied(chat);
        engine.store.delete_chat(chat).unwrap();
        engine.emptied(chat);
        let said = said.lock().unwrap();
        assert_eq!(said[0]["left"], serde_json::json!(["B"]));
        assert_eq!(said[1]["left"], serde_json::json!([]));
    }
}
