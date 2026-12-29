//! Starting things: the address book, numbers, new groups and contacts,
//! and the starred messages.

use super::*;

/// Someone in the address book.
#[derive(Debug, Serialize)]
pub(super) struct ContactEntry {
    pub id: String,
    pub name: String,
}

impl Engine {
    pub(super) fn send_contacts(&self) {
        let contacts = self
            .store
            .contacts()
            .unwrap_or_default()
            .into_iter()
            .filter(|(id, _)| !self.is_me(id))
            .map(|(id, name)| ContactEntry { id, name })
            .collect();
        self.emit.emit(&Event::Contacts { contacts });
    }

    pub(super) fn check_number(&self, number: String) {
        let digits: String = number.chars().filter(char::is_ascii_digit).collect();
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(jid) = format!("{digits}@s.whatsapp.net").parse::<Jid>() else {
            return self.error("That isn't a phone number");
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let found = client
                .contacts()
                .is_on_whatsapp(std::slice::from_ref(&jid))
                .await
                .ok()
                .and_then(|results| results.into_iter().find(|result| result.is_registered))
                .map(|_| jid.to_non_ad_string());
            let _ = inputs.send(Input::NumberChecked { number, id: found });
        });
    }

    pub(super) fn number_checked(&self, number: &str, id: Option<String>) {
        self.emit.emit(&Event::NumberChecked { number, id });
    }

    /// Who a username belongs to, as WhatsApp's search finds people by
    /// theirs; with the account's username key when it asks for one.
    pub(super) fn find_username(&self, username: String, key: Option<String>) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let username = username.trim().trim_start_matches('@').to_owned();
        let key = key.filter(|key| !key.trim().is_empty());
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            use whatsapp_rust::UsernameLookup;
            let input = match client
                .contacts()
                .find_by_username(&username, key.as_deref())
                .await
            {
                Ok(UsernameLookup::Found(user)) => Input::UsernameFound {
                    username,
                    found: Some((user.jid, user.pn_jid)),
                    key_required: false,
                },
                Ok(UsernameLookup::KeyRequired { .. }) => Input::UsernameFound {
                    username,
                    found: None,
                    key_required: true,
                },
                Ok(_) => Input::UsernameFound {
                    username,
                    found: None,
                    key_required: false,
                },
                Err(error) => Input::Error(format!("Couldn't look up the username: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A username found: the chat it opens is under the phone number when
    /// it came with one, and named by the username until a name is known.
    pub(super) fn username_found(
        &mut self,
        username: &str,
        found: Option<(Jid, Option<Jid>)>,
        key_required: bool,
    ) {
        let id = found.map(|(jid, pn)| {
            if let Some(pn) = &pn {
                self.learn_alias(&jid.to_non_ad(), pn);
            }
            let id = self.chat_id(&jid);
            // Not for ourselves: our chat goes by our profile name.
            if !self.is_me(&id) && self.store.name(&id).is_none() {
                let _ = self.store.set_name(&id, &format!("@{username}"));
            }
            id
        });
        self.emit.emit(&Event::UsernameFound {
            username,
            id,
            key_required,
        });
    }

    pub(super) fn create_group(&mut self, name: String, members: Vec<String>) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let name = name.trim().to_owned();
        if name.is_empty() {
            return self.error("A group needs a name");
        }
        use whatsapp_rust::wacore::iq::groups::{GroupCreateOptions, GroupParticipantOptions};
        let participants: Vec<GroupParticipantOptions> = members
            .iter()
            .filter_map(|id| id.parse::<Jid>().ok())
            .map(GroupParticipantOptions::new)
            .collect();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let options = GroupCreateOptions::builder()
                .subject(name.clone())
                .participants(participants)
                .build();
            let input = match client.groups().create_group(options).await {
                Ok(created) => Input::GroupCreated {
                    id: created.metadata.id.to_non_ad_string(),
                    name,
                },
                Err(error) => Input::Error(format!("Couldn't create the group: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn group_created(&mut self, id: String, name: String) {
        let _ = self.store.touch_chat(&id, Some(&name), now(), 0);
        let _ = self.store.set_kind(&id, "group");
        self.emit_chats();
        self.emit.emit(&Event::GroupCreated { id: &id });
    }

    pub(super) fn save_contact(&mut self, number: String, first_name: String, last_name: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let digits: String = number.chars().filter(char::is_ascii_digit).collect();
        let Ok(jid) = format!("{digits}@s.whatsapp.net").parse::<Jid>() else {
            return self.error("That isn't a phone number");
        };
        let first = first_name.trim().to_owned();
        let full = format!("{first} {}", last_name.trim()).trim().to_owned();
        if full.is_empty() {
            return self.error("A contact needs a name");
        }
        let id = jid.to_non_ad_string();
        let _ = self.store.set_contact(&id, Some(&full));
        self.emit_chats();
        self.send_contacts();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let first = (!first.is_empty()).then_some(first);
            if let Err(error) = client
                .chat_actions()
                .save_contact(&jid, Some(full), first, true)
                .await
            {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't save the contact on your phone: {error}"
                )));
            }
        });
    }

    /// Theirs goes here once it is gone on the phone: what fails there would
    /// come back from it.
    pub(super) fn delete_contact(&mut self, id: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(jid) = id.parse::<Jid>() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.chat_actions().remove_contact(&jid).await {
                Ok(()) => Input::ContactDeleted(id),
                Err(error) => Input::Error(format!("Couldn't delete the contact: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    pub(super) fn contact_deleted(&mut self, id: &str) {
        let _ = self.store.set_contact(id, None);
        self.emit_chats();
        self.send_contacts();
    }

    /// Starred messages, as the chat shows them, each with its sender's
    /// name as the list shows it (empty for ours).
    pub(super) fn send_starred(&self, chat: &str, locked: bool) {
        let mut messages = self.store.starred(chat, 2000, locked).unwrap_or_default();
        let mut chat_names: HashMap<String, String> = HashMap::new();
        for message in &mut messages {
            chat_names.entry(message.chat.clone()).or_insert_with(|| {
                let stored = self.store.chat_name(&message.chat);
                if self.is_me(&message.chat) {
                    let own = self.own_name();
                    let name = if own == "You" { &stored } else { &own };
                    format!("{name} (You)")
                } else {
                    stored
                }
            });
            message.sender_name = if message.from_me {
                String::new()
            } else if message.sender.is_empty() {
                chat_names[&message.chat].clone()
            } else {
                self.name_of(&message.sender)
            };
        }
        // Names in mentions and quotes, as in the chat: chat by chat, then
        // newest first again.
        messages.sort_by(|a, b| a.chat.cmp(&b.chat));
        let mut start = 0;
        while start < messages.len() {
            let chat = messages[start].chat.clone();
            let end = start
                + messages[start..]
                    .iter()
                    .take_while(|message| message.chat == chat)
                    .count();
            self.decorate(&chat, &mut messages[start..end]);
            start = end;
        }
        messages.sort_by_key(|message| std::cmp::Reverse(message.ts));
        self.emit.emit(&Event::StarredMessages {
            chat,
            messages,
            chat_names,
        });
    }
}
