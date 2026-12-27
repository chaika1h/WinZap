//! Reactions: who reacted with what, and our own.

use super::*;

impl Engine {
    /// Reactions as the interface shows them: names, and which is ours.
    pub(super) fn shown_reactions(
        &self,
        given: Vec<(String, String)>,
    ) -> Vec<crate::store::Reaction> {
        given
            .into_iter()
            .map(|(sender, emoji)| {
                let mine = sender.is_empty() || self.is_me(&sender);
                crate::store::Reaction {
                    emoji,
                    name: if mine {
                        "You".to_owned()
                    } else {
                        self.name_of(&sender)
                    },
                    sender: if mine { String::new() } else { sender },
                    mine,
                }
            })
            .collect()
    }

    fn emit_reactions(&self, chat: &str, id: &str) {
        let given = self.store.reactions(chat, id).unwrap_or_default();
        self.emit.emit(&Event::Reactions {
            chat,
            id,
            reactions: self.shown_reactions(given),
        });
    }

    /// A reaction arrived: `reactor` is empty for ours from another device.
    pub(super) fn reacted(
        &self,
        chat: &str,
        reaction: &wa::message::ReactionMessage,
        reactor: &str,
        ts: i64,
    ) {
        let Some(id) = reaction.key.as_option().and_then(|key| key.id.as_deref()) else {
            return;
        };
        let emoji = reaction.text.as_deref().unwrap_or("");
        if let Ok(true) = self.store.set_reaction(chat, id, reactor, emoji, ts) {
            self.emit_reactions(chat, id);
            self.maybe_notify_reaction(chat, id, reactor, emoji, ts);
        }
    }

    /// Our reaction from here: shown at once, then sent.
    pub(super) fn react(&mut self, chat: String, id: String, emoji: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(Some(original)) = self.store.original(&chat, &id) else {
            return;
        };
        let Ok(chat_jid) = chat.parse::<Jid>() else {
            return;
        };
        let sender = (!original.from_me && (chat_jid.is_group() || chat == STATUS_CHAT))
            .then(|| original.sender.parse::<Jid>().ok())
            .flatten();
        let from_me = original.from_me;
        if let Ok(true) = self
            .store
            .set_reaction(&chat, &id, "", &emoji, now() * 1000)
        {
            self.emit_reactions(&chat, &id);
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let Ok(message_id) = whatsapp_rust::MessageId::new(id.clone()) else {
                return;
            };
            let target = match whatsapp_rust::MessageRef::new(
                &chat_jid,
                message_id,
                sender.as_ref(),
                from_me,
            ) {
                Ok(target) => target,
                Err(error) => {
                    let _ = inputs.send(Input::Error(format!("Couldn't send the reaction: {error}")));
                    return;
                }
            };
            if let Err(error) = client.send_reaction(&target, &emoji).await {
                let _ = inputs.send(Input::Error(format!("Couldn't send the reaction: {error}")));
            }
        });
    }
}
