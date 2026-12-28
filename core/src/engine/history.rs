//! The history the phone sends: at linking, and when asked for older
//! messages. Messages, group notices, reactions, receipts and pins in it.

use super::*;

impl Engine {
    /// The line WhatsApp shows for a group notice in the history; `None`
    /// for notices it does not show, or this app does not know.
    pub(super) fn describe_notice(
        &self,
        web: &wa::WebMessageInfo,
        is_group: bool,
    ) -> Option<String> {
        use wa::web_message_info::StubType;
        // Disappearing messages turned on or off: a line in any chat; the
        // rest of these are groups' own.
        let timer = web.message_stub_type == Some(StubType::CHANGE_EPHEMERAL_SETTING);
        if !is_group && !timer {
            return None;
        }
        let person = |id: &str| -> String {
            // Parameters are ids, or small JSON objects with one in "jid".
            let id = if id.starts_with('{') {
                serde_json::from_str::<serde_json::Value>(id)
                    .ok()
                    .and_then(|value| {
                        value
                            .get("jid")
                            .and_then(|jid| jid.as_str())
                            .map(str::to_owned)
                    })
                    .unwrap_or_default()
            } else {
                id.to_owned()
            };
            match id.parse::<Jid>() {
                Ok(jid) => self.name_of(&self.chat_id(&jid)),
                Err(_) => id,
            }
        };
        // Who did it: the one the notice names (us among them, "You"), and
        // only when it names nobody, us if it is filed as ours. A notice
        // can come filed as ours though another did it ("Ada added
        // Ali" read as "You added Ali").
        let actor = web
            .participant
            .as_deref()
            .filter(|participant| !participant.is_empty())
            .map(person)
            .or_else(|| {
                web.key
                    .as_option()
                    .filter(|key| key.from_me.unwrap_or(false))
                    .map(|_| "You".to_owned())
            })
            .unwrap_or_default();
        let params = &web.message_stub_parameters;
        let people = || {
            let mut names: Vec<String> = params.iter().map(|id| person(id)).collect();
            // Us last, as it is said ("Ali and You").
            names.sort_by_key(|name| name == "You");
            match names.len() {
                0 => String::new(),
                1 => names[0].clone(),
                n => format!("{} and {}", names[..n - 1].join(", "), names[n - 1]),
            }
        };
        let first = params.first().cloned().unwrap_or_default();
        let by = |text: &str| {
            if actor.is_empty() {
                text.to_owned()
            } else {
                format!("{actor} {text}")
            }
        };
        Some(match web.message_stub_type? {
            StubType::CHANGE_EPHEMERAL_SETTING => {
                let seconds = params
                    .iter()
                    .find_map(|value| value.parse::<u32>().ok())
                    .unwrap_or(0);
                // In a person's chat, they are the one who did it.
                let who = if !actor.is_empty() {
                    actor.clone()
                } else if !is_group {
                    web.key
                        .as_option()
                        .and_then(|key| key.remote_jid.as_deref())
                        .map(person)
                        .unwrap_or_default()
                } else {
                    "An admin".to_owned()
                };
                if who.is_empty() {
                    return None;
                }
                sections::disappearing_words(&who, seconds)
            }
            StubType::GROUP_CREATE => by(&format!("created group \"{first}\"")),
            StubType::GROUP_CHANGE_SUBJECT => by(&format!("changed the group name to \"{first}\"")),
            StubType::GROUP_CHANGE_ICON => by("changed this group's icon"),
            StubType::GROUP_CHANGE_DESCRIPTION => by("changed the group description"),
            StubType::GROUP_PARTICIPANT_ADD if !actor.is_empty() => {
                format!("{actor} added {}", people())
            }
            StubType::GROUP_PARTICIPANT_ADD | StubType::GROUP_PARTICIPANT_ADD_REQUEST_JOIN => {
                format!("{} joined", people())
            }
            // In from its community, as WhatsApp says it.
            StubType::GROUP_PARTICIPANT_LINKED_GROUP_JOIN => {
                format!("{} joined from the community", people())
            }
            StubType::GROUP_PARTICIPANT_INVITE => {
                format!("{} joined using this group's invite link", people())
            }
            StubType::GROUP_PARTICIPANT_REMOVE => by(&format!("removed {}", people())),
            StubType::GROUP_PARTICIPANT_LEAVE => format!("{} left", people()),
            StubType::GROUP_PARTICIPANT_PROMOTE if people() == "You" => {
                "You're now an admin".to_owned()
            }
            StubType::GROUP_PARTICIPANT_PROMOTE => format!("{} is now an admin", people()),
            StubType::GROUP_PARTICIPANT_DEMOTE if people() == "You" => {
                "You're no longer an admin".to_owned()
            }
            StubType::GROUP_PARTICIPANT_DEMOTE => format!("{} is no longer an admin", people()),
            StubType::PINNED_MESSAGE_IN_CHAT => by("pinned a message"),
            StubType::GROUP_PARTICIPANT_CHANGE_NUMBER => {
                format!("{} changed their phone number", person(&first))
            }
            _ => return None,
        })
    }

    /// A message the history has as deleted for everyone: one here becomes
    /// the deleted line; one not here comes as it, in its place.
    fn revoked_in_history(
        &mut self,
        chat: &str,
        id: &str,
        web: &wa::WebMessageInfo,
        is_group: bool,
        hints: &mut crate::store::AddMessageHints,
    ) {
        let from_me = web
            .key
            .as_option()
            .and_then(|key| key.from_me)
            .unwrap_or(false);
        let text = if from_me {
            "You deleted this message"
        } else {
            "This message was deleted"
        };
        let _ = self.store.mark_gone(chat, id, Some(text), "");
        hints.has_gone = true;
        if self.store.revoke(chat, id, text).unwrap_or(false) {
            return;
        }
        let sender = if from_me {
            String::new()
        } else if is_group {
            web.participant
                .as_deref()
                .or_else(|| {
                    web.key
                        .as_option()
                        .and_then(|key| key.participant.as_deref())
                })
                .and_then(|id| id.parse::<Jid>().ok())
                .map(|jid| self.chat_id(&jid))
                .unwrap_or_default()
        } else {
            chat.to_owned()
        };
        let ts = web.message_timestamp.unwrap_or(0) as i64;
        let _ = self.store.add_message_with_hints(
            &Message {
                id: id.to_owned(),
                chat: chat.to_owned(),
                sender,
                from_me,
                ts,
                kind: "revoked".to_owned(),
                text: text.to_owned(),
                ..Message::default()
            },
            *hints,
        );
    }

    /// One slice of a chunk of the history WhatsApp sends after linking
    /// (see [`split_history`]): `last` for the chunk's last slice, which
    /// settles the pins seen across all of them. Returns `(chats_filled, saw_group_create)`.
    pub(super) fn history(&mut self, history: &wa::HistorySync, last: bool) -> (Vec<String>, bool) {
        let mut filled: Vec<String> = Vec::new();
        let mut saw_group_create = false;
        let mut settled_groups: Vec<(String, String)> = Vec::new();
        let mut seen_push_names: HashMap<String, String> = HashMap::new();
        let mut person_names: HashMap<String, String> = HashMap::new();
        // Why a message, or all of them, could not be stored.
        let mut unsaved: Option<anyhow::Error> = None;
        let _ = self.store.begin();
        let mut hints = self.store.add_message_hints();
        // The newest pin or unpin seen in each chat: (when, what and until),
        // kept from slice to slice of the chunk.
        let mut pins = std::mem::take(&mut self.history_pins);
        for mapping in &history.phone_number_to_lid_mappings {
            if let (Some(pn), Some(lid)) = (&mapping.pn_jid, &mapping.lid_jid)
                && let (Ok(pn), Ok(lid)) = (pn.parse::<Jid>(), lid.parse::<Jid>())
            {
                self.learn_alias(&lid, &pn);
            }
        }
        // The phone's recently used stickers, sent once, at linking: the
        // sticker panel's Recent starts with them, as on the phone.
        if !history.recent_stickers.is_empty() {
            for sticker in &history.recent_stickers {
                if let Some((hash, media)) = super::compose::recent_sticker(sticker) {
                    let used = sticker.last_sticker_sent_ts.unwrap_or(0) / 1000;
                    let _ = self.store.set_sticker_file(&hash, &media, used.max(1));
                }
            }
            self.invalidate_stickers();
        }
        for name in &history.pushnames {
            if let (Some(id), Some(name)) = (&name.id, &name.pushname)
                && let Ok(jid) = id.parse::<Jid>()
            {
                let _ = self.store.set_name(&self.chat_id(&jid), name);
            }
        }
        for conversation in &history.conversations {
            let Ok(jid) = conversation.id.parse::<Jid>() else {
                continue;
            };
            // A conversation can carry its own LID/PN pair besides the top-level
            // mapping list (including hosted business accounts).
            let lid_hint = conversation
                .lid_jid
                .as_deref()
                .or(conversation.account_lid.as_deref())
                .and_then(|s| s.parse::<Jid>().ok());
            let pn_hint = conversation
                .pn_jid
                .as_deref()
                .and_then(|s| s.parse::<Jid>().ok());
            if let (Some(lid), Some(pn)) = (&lid_hint, &pn_hint) {
                self.learn_alias(lid, pn);
            }
            if let Some(pn) = &pn_hint {
                self.learn_alias(&jid, pn);
            }
            if let Some(lid) = &lid_hint {
                self.learn_alias(lid, &jid);
            }
            let chat = self.chat_id(&jid);
            if chat.ends_with("@broadcast") || chat.ends_with("@newsletter") {
                continue;
            }
            let is_group = chat.ends_with("@g.us");
            // Its community, known even after the group is left.
            if is_group
                && let Some(parent) = conversation.parent_group_id.as_deref()
                && let Ok(parent) = parent.parse::<Jid>()
            {
                let _ = self.store.set_chat_parent(&chat, &self.chat_id(&parent));
            }
            // The members' tags in the group, as the phone knows them.
            if is_group {
                for member in &conversation.participant {
                    if let (Ok(user), Some(label)) = (
                        member.user_jid.parse::<Jid>(),
                        member
                            .member_label
                            .as_option()
                            .and_then(|label| label.label.as_deref()),
                    ) {
                        let _ =
                            self.store
                                .set_member_label(&chat, &self.chat_id(&user), label.trim());
                    }
                }
            }
            // A part an earlier connection left says how a chat was when the
            // phone made it: a chat that is here has gone on since.
            let news = !(self.history_again && self.store.has_chat(&chat));
            let conv_ts = conversation
                .conversation_timestamp
                .or(conversation.last_msg_timestamp)
                .unwrap_or(0) as i64;
            let mut max_ts = conv_ts;
            let _ = self
                .store
                .touch_chat(&chat, conversation.name.as_deref(), conv_ts, 0);
            if let Some(unread) = conversation.unread_count.filter(|_| news) {
                let _ = self.store.set_unread(&chat, unread);
            }
            // A chat whose start came isn't asked about again. Only ever
            // noted, not taken back: asked for what was missed lately, the
            // phone answers that it has older ones, which are here.
            if conversation
                .end_of_history_transfer_type
                .is_some_and(nothing_left)
            {
                let _ = self.store.set_history_whole(&chat);
            }
            if let Some(pinned) = conversation.pinned.filter(|pinned| news && *pinned > 0) {
                let _ = self.store.set_pinned(&chat, pinned as i64);
            }
            let mut time_calls_seconds = 0u32;
            if let Some(seconds) = conversation.ephemeral_expiration.filter(|_| news) {
                let _ = self.store.set_ephemeral(&chat, seconds);
                if let Some(since) = conversation
                    .ephemeral_setting_timestamp
                    .filter(|at| *at > 0)
                {
                    let _ = self.store.set_ephemeral_since(&chat, since);
                }
                time_calls_seconds = seconds;
            }
            if let Some(archived) = conversation.archived.filter(|_| news) {
                let _ = self.store.set_archived(&chat, archived);
            }
            if let Some(locked) = conversation.locked.filter(|_| news) {
                let _ = self.store.set_locked(&chat, locked);
            }
            if let Some(end) = conversation.mute_end_time.filter(|end| news && *end > 0) {
                let _ = self
                    .store
                    .set_muted_until(&chat, sections::mute_until(true, Some(end as i64)));
            }
            for entry in &conversation.messages {
                let Some(web) = entry.message.as_option() else {
                    continue;
                };
                let Some(key) = web.key.as_option() else {
                    continue;
                };
                let Some(id) = &key.id else {
                    continue;
                };
                // A pin (or unpin) made before this device was linked.
                let pin = web.pin_in_chat.as_option().map(|pin| {
                    let seconds = pin
                        .message_add_on_context_info
                        .as_option()
                        .and_then(|info| info.message_add_on_duration_in_secs);
                    // On a message with content, the pin is about that
                    // message (its key names the pin itself); on a bare
                    // pin notice, the key names the message pinned.
                    let target = if web.message.is_set() {
                        Some(id.clone())
                    } else {
                        pin.key.as_option().and_then(|key| key.id.clone())
                    };
                    (
                        target,
                        pin.r#type == Some(wa::pin_in_chat::Type::PIN_FOR_ALL),
                        pin.sender_timestamp_ms.map(|ms| ms / 1000),
                        seconds,
                    )
                });
                let pin = pin.or_else(|| {
                    let body = web.message.as_option()?;
                    let action = body.pin_in_chat_message.as_option()?;
                    let seconds = body
                        .message_context_info
                        .as_option()
                        .and_then(|info| info.message_add_on_duration_in_secs);
                    Some((
                        action.key.as_option().and_then(|key| key.id.clone()),
                        action.r#type == Some(wa::message::pin_in_chat_message::Type::PIN_FOR_ALL),
                        action.sender_timestamp_ms.map(|ms| ms / 1000),
                        seconds,
                    ))
                });
                if let Some((Some(target), pinned, at, seconds)) = pin {
                    let at = at.unwrap_or(web.message_timestamp.unwrap_or(0) as i64);
                    let latest = pins.get(&chat).is_none_or(|(when, _)| at >= *when);
                    if latest {
                        // 0 is WhatsApp's "Always": no end.
                        let until = match seconds.unwrap_or(7 * 86_400) {
                            0 => i64::MAX,
                            seconds => at + i64::from(seconds),
                        };
                        pins.insert(chat.clone(), (at, pinned.then_some((target, until))));
                    }
                }
                // Reactions to this message, kept beside it.
                for reaction in &web.reactions {
                    let Some(by) = reaction.key.as_option() else {
                        continue;
                    };
                    let reactor = if by.from_me.unwrap_or(false) {
                        String::new()
                    } else if is_group {
                        by.participant
                            .as_deref()
                            .and_then(|id| id.parse::<Jid>().ok())
                            .map(|jid| self.chat_id(&jid))
                            .unwrap_or_default()
                    } else {
                        chat.clone()
                    };
                    if reactor.is_empty() && !by.from_me.unwrap_or(false) {
                        continue;
                    }
                    let _ = self.store.set_reaction(
                        &chat,
                        id,
                        &reactor,
                        reaction.text.as_deref().unwrap_or(""),
                        reaction.sender_timestamp_ms.unwrap_or(0),
                    );
                }
                // Deleted for everyone before (or after) it came here: the
                // phone keeps the line in its place.
                if web.message_stub_type == Some(wa::web_message_info::StubType::REVOKE) {
                    self.revoked_in_history(&chat, id, web, is_group, &mut hints);
                    continue;
                }
                let Some(body) = web.message.as_option() else {
                    // A group notice ("X added Y"): kept as a line of its own.
                    if let Some(text) = self.describe_notice(web, is_group) {
                        let ts = web.message_timestamp.unwrap_or(0) as i64;
                        if web.message_stub_type
                            == Some(wa::web_message_info::StubType::GROUP_CREATE)
                        {
                            saw_group_create = true;
                        }
                        let notice = Message {
                            id: id.clone(),
                            chat: chat.clone(),
                            ts,
                            kind: "system".to_owned(),
                            text,
                            ..Message::default()
                        };
                        let _ = self.store.add_message_with_hints(&notice, hints);
                        max_ts = max_ts.max(ts);
                        if web.message_stub_type
                            == Some(wa::web_message_info::StubType::CHANGE_EPHEMERAL_SETTING)
                        {
                            let _ = self.store.set_ephemeral_since(&chat, ts);
                        }
                    }
                    continue;
                };
                // An edited message: the phone keeps it as its edit (the new
                // words inside), under the message's own key or the edit's.
                // Disappearing messages turned on or off: the line WhatsApp
                // keeps for it, naming who did it.
                if let Some(seconds) = body
                    .get_base_message()
                    .protocol_message
                    .as_option()
                    .filter(|protocol| {
                        protocol.r#type
                            == Some(wa::message::protocol_message::Type::EphemeralSetting)
                    })
                    .map(|protocol| protocol.ephemeral_expiration.unwrap_or(0))
                {
                    let ts = web.message_timestamp.unwrap_or(0) as i64;
                    let who = if key.from_me.unwrap_or(false) {
                        "You".to_owned()
                    } else {
                        key.participant
                            .as_deref()
                            .or(web.participant.as_deref())
                            .and_then(|id| id.parse::<Jid>().ok())
                            .map(|jid| self.name_of(&self.chat_id(&jid)))
                            .unwrap_or_else(|| self.name_of(&chat))
                    };
                    let notice = Message {
                        id: id.clone(),
                        chat: chat.clone(),
                        ts,
                        kind: "system".to_owned(),
                        text: sections::disappearing_words(&who, seconds),
                        ..Message::default()
                    };
                    let _ = self.store.add_message_with_hints(&notice, hints);
                    max_ts = max_ts.max(ts);
                    let _ = self.store.set_ephemeral_since(&chat, ts);
                    continue;
                }
                let edit = body
                    .get_base_message()
                    .protocol_message
                    .as_option()
                    .filter(|protocol| {
                        protocol.r#type == Some(wa::message::protocol_message::Type::MESSAGE_EDIT)
                    })
                    .and_then(|protocol| {
                        Some((
                            protocol
                                .key
                                .as_option()
                                .and_then(|key| key.id.clone())
                                .filter(|target| !target.is_empty()),
                            protocol.edited_message.as_option()?,
                        ))
                    });
                let (body, edited_id) = match edit {
                    Some((target, words)) => {
                        let original = target.unwrap_or_else(|| id.clone());
                        // The edit's own id, which readers' receipts name.
                        if original != *id {
                            let _ = self.store.set_edit_id(&chat, id, &original);
                        }
                        // Here already, with its first words: they become the new ones.
                        if let Some(kept) = self.store.message(&chat, &original) {
                            if let Some(shown) = content(words) {
                                let _ = self.store.edit(&chat, &original, &shown);
                                let mut told = Message {
                                    id: kept.id,
                                    chat: kept.chat,
                                    sender: kept.sender,
                                    from_me: kept.from_me,
                                    ..shown
                                };
                                self.people_in_call(&mut told, words);
                                self.call_told(&told);
                            }
                            continue;
                        }
                        (words, Some(original))
                    }
                    None => (body, None),
                };
                let id = edited_id.as_ref().unwrap_or(id);
                let wire_sender = key
                    .participant
                    .as_deref()
                    .or(web.participant.as_deref())
                    .and_then(|id| id.parse::<Jid>().ok());
                if let Some(hd) = content::hd_dual_upload(body) {
                    let writer = if key.from_me.unwrap_or(false) {
                        None
                    } else if is_group {
                        Some(
                            wire_sender
                                .as_ref()
                                .map_or_else(String::new, |jid| self.chat_id(jid)),
                        )
                    } else {
                        Some(chat.clone())
                    };
                    let _ = self.store.upgrade_hd_media(
                        &chat,
                        &hd.parent_id,
                        hd.kind,
                        &hd.media,
                        hd.width,
                        hd.height,
                        hd.file_size,
                        writer.as_deref(),
                    );
                    continue;
                }
                let Some(content) = content(body) else {
                    continue;
                };
                let from_me = key.from_me.unwrap_or(false);
                let sender = if from_me {
                    String::new()
                } else if is_group {
                    wire_sender
                        .as_ref()
                        .map(|jid| self.chat_id(jid))
                        .unwrap_or_default()
                } else {
                    chat.clone()
                };
                let push_name = web.push_name.as_deref().unwrap_or("");
                if !sender.is_empty() && !push_name.is_empty() {
                    if seen_push_names.get(&sender).map(String::as_str) != Some(push_name) {
                        let _ = self.store.set_name(&sender, push_name);
                        seen_push_names.insert(sender.clone(), push_name.to_owned());
                        person_names.remove(&sender);
                    }
                }
                // A business's message carries its verified name.
                if let Some(verified) = web
                    .verified_biz_name
                    .as_deref()
                    .map(str::trim)
                    .filter(|name| !name.is_empty())
                    && !sender.is_empty()
                    && !from_me
                {
                    if seen_push_names.get(&sender).map(String::as_str) != Some(verified) {
                        let _ = self.store.set_name(&sender, verified);
                        seen_push_names.insert(sender.clone(), verified.to_owned());
                        person_names.remove(&sender);
                    }
                }
                let sender_name = if sender.is_empty() {
                    String::new()
                } else {
                    person_names
                        .entry(sender.clone())
                        .or_insert_with(|| self.store.person_name(&sender))
                        .clone()
                };
                let ts = web.message_timestamp.unwrap_or(0) as i64;
                let mut message = Message {
                    id: id.clone(),
                    chat: chat.clone(),
                    receipt_sender: match &wire_sender {
                        Some(jid) if is_group && !from_me => jid.to_non_ad_string(),
                        _ => String::new(),
                    },
                    sender,
                    sender_name,
                    from_me,
                    ts,
                    status: if from_me {
                        history_status(web.status)
                    } else {
                        0
                    },
                    edited: edited_id.is_some(),
                    // Someone's voice message (or our own in Note to Self) we listened to on the phone.
                    heard: (!from_me || self.is_me(&chat))
                        && (web.status == Some(wa::web_message_info::Status::PLAYED)
                            || web.user_receipt.iter().any(|r| {
                                r.played_timestamp.is_some_and(|t| t > 0)
                                    && r.user_jid
                                        .parse::<Jid>()
                                        .ok()
                                        .is_some_and(|j| self.is_me(&self.chat_id(&j)))
                            })),
                    // Starred on the phone (a star synced since wins: Store::add_message).
                    starred: web.starred.unwrap_or(false),
                    ..content
                };
                self.settle_quote(&mut message);
                self.people_in_call(&mut message, body);
                self.call_message_came(&mut message);
                // A poll's votes come with it, opened already.
                if message.kind == "poll" {
                    let options: Vec<String> = message.caption.lines().map(str::to_owned).collect();
                    for update in &web.poll_updates {
                        let Some(vote) = update.vote.as_option() else {
                            continue;
                        };
                        let voted_key = update.poll_update_message_key.as_option();
                        let voter = if voted_key.and_then(|key| key.from_me) == Some(true) {
                            self.me.clone().unwrap_or_default()
                        } else {
                            voted_key
                                .and_then(|key| {
                                    key.participant.as_deref().or(key.remote_jid.as_deref())
                                })
                                .and_then(|id| id.parse::<Jid>().ok())
                                .map(|jid| self.chat_id(&jid))
                                .unwrap_or_default()
                        };
                        if voter.is_empty() {
                            continue;
                        }
                        let picked = content::voted_options(&options, &vote.selected_options);
                        let at = update.sender_timestamp_ms.map(|ms| ms / 1000).unwrap_or(ts);
                        let _ = self.store.set_poll_vote(&chat, id, &voter, &picked, at);
                    }
                }
                if message.kind == "event" {
                    self.keep_event_answers(&chat, id, web, ts);
                }
                let kept = web
                    .keep_in_chat
                    .as_option()
                    .is_some_and(|keep| keep.keep_type == Some(wa::KeepType::KEEP_FOR_ALL));
                if kept {
                    message.kept = true;
                    // Kept since it was archived: it stays.
                    let _ = self.store.set_kept(&chat, id, true);
                }
                // A disappearing message: when it goes, as the phone says.
                if message.expiration == 0 {
                    message.expiration = web.ephemeral_duration.unwrap_or(0);
                }
                if let Some(at) = web
                    .ephemeral_expiration_timestamp
                    .and_then(|at| i64::try_from(at).ok())
                    .filter(|at| *at > 0)
                {
                    message.expires_at = at;
                } else if let Some(start) = web
                    .ephemeral_start_timestamp
                    .and_then(|start| i64::try_from(start).ok())
                    .filter(|start| *start > 0 && message.expiration > 0)
                {
                    message.expires_at = start + i64::from(message.expiration);
                }
                let added = self
                    .store
                    .add_message_with_hints(&message, hints)
                    .unwrap_or_else(|error| {
                        unsaved = Some(error);
                        false
                    });
                if added && message.kind == "waiting" {
                    hints.has_waiting = true;
                }
                self.catch_up_saw(&chat, id, from_me, ts, &message.kind);
                if added && !filled.contains(&chat) {
                    filled.push(chat.clone());
                }
                if !added && from_me && message.status > SENT {
                    let _ = self.store.set_status(&chat, id, message.status);
                }
                if !added && message.kind == "call" {
                    self.call_told(&message);
                }
                if !added && message.heard {
                    self.heard(&chat, std::slice::from_ref(id));
                }
                // Here already (seen live, or fetched), starred on the phone.
                if !added && message.starred {
                    let _ = self.store.star_from_history(&chat, id);
                }
                max_ts = max_ts.max(ts);
                // Who got and read one of ours, for Message info.
                if from_me {
                    let mut got_receipt = false;
                    for receipt in &web.user_receipt {
                        let Ok(jid) = receipt.user_jid.parse::<Jid>() else {
                            continue;
                        };
                        let member = self.chat_id(&jid);
                        if self.is_me(&member) {
                            continue;
                        }
                        if let Some(at) = receipt.receipt_timestamp.filter(|at| *at > 0) {
                            let _ = self
                                .store
                                .add_group_receipt(&chat, id, &member, DELIVERED, at);
                            got_receipt = true;
                        }
                        if let Some(at) = receipt.read_timestamp.filter(|at| *at > 0) {
                            let _ = self.store.add_group_receipt(&chat, id, &member, READ, at);
                            got_receipt = true;
                        }
                        if let Some(at) = receipt.played_timestamp.filter(|at| *at > 0) {
                            let _ = self.store.mark_played(&chat, id, &member, at);
                            got_receipt = true;
                        }
                    }
                    if got_receipt && is_group {
                        settled_groups.push((chat.clone(), id.to_owned()));
                    }
                }
            }
            if max_ts > conv_ts {
                let _ = self.store.touch_chat(&chat, None, max_ts, 0);
            }
            // Calls filed before the timer was known go as its messages do,
            // after any CHANGE_EPHEMERAL_SETTING messages above set `since`.
            if time_calls_seconds > 0 {
                let (_, since) = self.store.disappearing(&chat);
                let _ = self.store.time_calls(&chat, time_calls_seconds, since);
            }
        }
        if !last {
            self.history_pins = pins;
        } else {
            for (chat, (_, pin)) in pins {
                match pin {
                    Some((id, until)) if until > now() => {
                        let _ = self.store.set_pinned_message(&chat, &id, until);
                    }
                    // Unpinned, or the pin ran out; a newer one seen live stays.
                    _ => {}
                }
            }
        }
        // Settle outgoing group statuses inside the slice's transaction so each
        // group message doesn't flush its own autocommit WAL transaction.
        let mut ticks: Vec<(String, String, u8)> = Vec::new();
        let mut need_group_sizes: Vec<String> = Vec::new();
        for (chat, id) in settled_groups {
            match self.group_sizes.get(&chat) {
                Some(Some(size)) => {
                    if let Ok((got, read)) = self.store.group_receipt_counts(&chat, &id) {
                        let status = if read >= *size {
                            READ
                        } else if got >= *size {
                            DELIVERED
                        } else {
                            continue;
                        };
                        if self.store.set_status(&chat, &id, status).unwrap_or(false) {
                            ticks.push((chat, id, status));
                        }
                    }
                }
                Some(None) => {}
                None => {
                    if !need_group_sizes.contains(&chat) {
                        need_group_sizes.push(chat);
                    }
                }
            }
        }
        if let Some(error) = self.store.commit().err().or(unsaved) {
            // Its part stays, for the next connection (history_parts.rs).
            log::warn!("some of the history could not be stored: {error}");
            self.history_end = super::history_parts::PartEnd::of(&error);
        }
        for (chat, id, status) in ticks {
            self.emit.emit(&Event::Tick {
                chat: &chat,
                id: &id,
                status,
            });
        }
        for chat in need_group_sizes {
            self.fetch_group_size(&chat);
        }
        (filled, saw_group_create)
    }
}

/// What the phone says with a chat's messages: it has no older ones, or
/// none it can still read.
fn nothing_left(end: wa::conversation::EndOfHistoryTransferType) -> bool {
    use wa::conversation::EndOfHistoryTransferType as End;
    matches!(
        end,
        End::COMPLETE_AND_NO_MORE_MESSAGE_REMAIN_ON_PRIMARY
            | End::COMPLETE_ON_DEMAND_SYNC_WITH_MORE_MSG_ON_PRIMARY_BUT_NO_ACCESS
    )
}

/// A chunk of history cut into slices of about `size` messages, so other
/// work can go between them: the engine answers one thing at a time, and a
/// whole chunk of full history is thousands of messages. The first slice
/// carries the chunk's names and number-to-LID mappings; a long chat is
/// cut across slices.
pub(super) fn split_history(mut history: wa::HistorySync, size: usize) -> Vec<wa::HistorySync> {
    let conversations = std::mem::take(&mut history.conversations);
    let mut slices = Vec::new();
    let mut current = history;
    let mut count = 0;
    for mut conversation in conversations {
        let messages = std::mem::take(&mut conversation.messages);
        let mut messages = messages.into_iter().peekable();
        loop {
            let room = size.saturating_sub(count).max(1);
            let mut part = conversation.clone();
            // Participant lists only need to be processed on the conversation's first slice.
            conversation.participant.clear();
            part.messages = messages.by_ref().take(room).collect();
            count += part.messages.len();
            current.conversations.push(part);
            if count >= size {
                let mut next = wa::HistorySync::default();
                next.sync_type = current.sync_type;
                next.chunk_order = current.chunk_order;
                next.progress = current.progress;
                slices.push(std::mem::replace(&mut current, next));
                count = 0;
            }
            if messages.peek().is_none() {
                break;
            }
        }
    }
    if !current.conversations.is_empty() || slices.is_empty() {
        slices.push(current);
    }
    slices
}

/// Where one of our messages had got when the history was made; for a
/// group the phone already counted every member.
pub(super) fn history_status(status: Option<wa::web_message_info::Status>) -> u8 {
    use wa::web_message_info::Status;
    match status {
        Some(Status::READ | Status::PLAYED) => READ,
        Some(Status::DELIVERY_ACK) => DELIVERED,
        _ => SENT,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn engine() -> Engine {
        let store = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let emit = crate::engine::Emitter::new(|_| {});
        Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent)
    }

    const GROUP: &str = "120363000000000001@g.us";
    const WRITER: &str = "905551112233@s.whatsapp.net";
    const OTHER: &str = "905551112244@s.whatsapp.net";

    fn from(chat: &str, sender: &str, id: &str, at: i64) -> MessageInfo {
        let mut info = MessageInfo::default();
        info.id = id.into();
        info.source.chat = chat.parse().unwrap();
        info.source.sender = sender.parse().unwrap();
        info.source.is_group = chat.ends_with("@g.us");
        info.timestamp = whatsapp_rust::wacore::time::Timestamp::from_secs(at).unwrap();
        info
    }

    fn protocol(
        kind: wa::message::protocol_message::Type,
        id: &str,
    ) -> wa::message::ProtocolMessage {
        let mut key = wa::MessageKey::default();
        key.id = Some(id.to_owned());
        let mut protocol = wa::message::ProtocolMessage::default();
        protocol.r#type = Some(kind);
        protocol.key = Some(key).into();
        protocol
    }

    fn holding(protocol: wa::message::ProtocolMessage) -> wa::Message {
        let mut message = wa::Message::default();
        message.protocol_message = Some(protocol).into();
        message
    }

    fn placeholder() -> wa::Message {
        let mut message = wa::Message::default();
        message.placeholder_message =
            whatsapp_rust::waproto::protobuf::MessageField::some(Default::default());
        message
    }

    #[tokio::test]
    async fn a_message_waited_for_counts_once_and_takes_its_edit() {
        use wa::message::protocol_message::Type;
        let mut engine = engine();
        let info = from(GROUP, WRITER, "A", now());
        engine.ingest(&placeholder(), &info).unwrap();
        let unread = |engine: &Engine| engine.store.unread_state(GROUP).unwrap().unwrap().0;
        assert_eq!(unread(&engine), 1);
        // Its edit comes first, and somebody else's of it.
        for (editor, words) in [(WRITER, "new words"), (OTHER, "not theirs")] {
            let mut edit = protocol(Type::MESSAGE_EDIT, "B");
            edit.key.as_option_mut().unwrap().id =
                Some(if editor == WRITER { "A" } else { "B" }.into());
            edit.edited_message = Some(wa::Message::text(words.to_owned())).into();
            engine
                .ingest(&holding(edit), &from(GROUP, editor, "E", now()))
                .unwrap();
        }
        let text = wa::Message::text("old words".to_owned());
        engine.ingest(&text, &info).unwrap();
        assert_eq!(unread(&engine), 1);
        let message = engine.store.message(GROUP, "A").unwrap();
        assert_eq!((message.text.as_str(), message.edited), ("new words", true));
        engine
            .ingest(&text, &from(GROUP, WRITER, "B", now()))
            .unwrap();
        assert_eq!(engine.store.message(GROUP, "B").unwrap().text, "old words");
        assert_eq!(unread(&engine), 2);
    }

    #[tokio::test]
    async fn a_member_does_not_set_a_groups_timer() {
        use wa::message::protocol_message::Type;
        let mut engine = engine();
        for (chat, seconds) in [(GROUP, 0), (WRITER, 86_400)] {
            engine.store.touch_chat(chat, None, 10, 0).unwrap();
            let mut timer = protocol(Type::EphemeralSetting, "");
            timer.ephemeral_expiration = Some(86_400);
            engine
                .ingest(&holding(timer), &from(chat, WRITER, "T", 20))
                .unwrap();
            assert_eq!(engine.store.ephemeral(chat), seconds);
        }
    }

    #[tokio::test]
    async fn a_pin_ends_when_it_was_to_however_late_it_comes() {
        let mut engine = engine();
        let mut key = wa::MessageKey::default();
        key.id = Some("A".to_owned());
        let mut pin = wa::message::PinInChatMessage::default();
        pin.key = Some(key).into();
        pin.r#type = Some(wa::message::pin_in_chat_message::Type::PIN_FOR_ALL);
        engine.store.touch_chat(GROUP, None, 10, 0).unwrap();
        engine.pinned_elsewhere(GROUP, &pin, 86_400, now() - 3 * 86_400);
        assert_eq!(engine.store.pinned_message(GROUP), None);
        engine.pinned_elsewhere(GROUP, &pin, 86_400, now() - 3600);
        assert_eq!(engine.store.pinned_message(GROUP).as_deref(), Some("A"));
    }

    #[test]
    fn only_a_pictures_sender_makes_it_hd() {
        let engine = engine();
        for (id, sender, from_me) in [("A", WRITER, false), ("B", "", true)] {
            let message = Message {
                id: id.into(),
                chat: GROUP.into(),
                sender: sender.into(),
                from_me,
                ts: 10,
                kind: "image".into(),
                media: b"theirs".to_vec(),
                ..Message::default()
            };
            engine.store.add_message(&message).unwrap();
        }
        let hd = |id: &str, sender: Option<&str>| {
            engine
                .store
                .upgrade_hd_media(GROUP, id, "image", b"hd", 10, 10, 10, sender)
                .unwrap()
        };
        assert!(!hd("A", Some(OTHER)) && !hd("A", None) && !hd("B", Some(OTHER)));
        assert!(hd("A", Some(WRITER)) && hd("B", None));
    }

    /// WhatsApp's own apps don't delete what somebody else wrote; one made to
    /// can say in the deletion that it was theirs.
    #[test]
    fn only_its_sender_an_admin_or_we_delete_a_message_for_everyone() {
        use crate::engine::EditAttribute;
        let mut engine = engine();
        let group = "120363000000000001@g.us";
        let (writer, other) = ("905551112233@s.whatsapp.net", "905551112244@s.whatsapp.net");
        let mut came = |id: &str, from: &str, edit: EditAttribute, ours: bool| {
            let mut info = MessageInfo::default();
            info.source.chat = group.parse().unwrap();
            info.source.sender = from.parse().unwrap();
            info.source.is_group = true;
            info.source.is_from_me = ours;
            info.edit = edit;
            let mut key = wa::MessageKey::default();
            key.id = Some(id.to_owned());
            key.from_me = Some(true);
            let mut protocol = wa::message::ProtocolMessage::default();
            protocol.r#type = Some(wa::message::protocol_message::Type::REVOKE);
            protocol.key = Some(key).into();
            let mut message = wa::Message::default();
            message.protocol_message = Some(protocol).into();
            for (id, sender, from_me) in [("theirs", writer, false), ("ours", "", true)] {
                let _ = engine.store.add_message(&Message {
                    id: id.into(),
                    chat: group.into(),
                    sender: sender.into(),
                    from_me,
                    ts: 10,
                    text: "hello".into(),
                    ..Message::default()
                });
            }
            engine.ingest(&message, &info).unwrap();
            let kind = engine.store.message(group, id).unwrap().kind;
            engine.store.clear().unwrap();
            kind == "revoked"
        };
        assert!(!came("theirs", other, EditAttribute::SenderRevoke, false));
        assert!(!came("ours", other, EditAttribute::SenderRevoke, false));
        assert!(!came("ours", other, EditAttribute::Empty, false));
        assert!(came("theirs", writer, EditAttribute::SenderRevoke, false));
        assert!(came("theirs", other, EditAttribute::AdminRevoke, false));
        assert!(came("ours", other, EditAttribute::AdminRevoke, false));
        assert!(came("ours", other, EditAttribute::SenderRevoke, true));
    }

    #[test]
    fn a_chat_whose_start_came_is_not_asked_about_again() {
        use wa::conversation::EndOfHistoryTransferType as End;
        let mut engine = engine();
        let chat = "5@s.whatsapp.net";
        let mut came = |end: Option<End>| {
            let mut history = wa::HistorySync::default();
            let mut conversation = wa::Conversation::default();
            conversation.id = chat.to_owned();
            conversation.end_of_history_transfer_type = end;
            history.conversations.push(conversation);
            let (filled, _) = engine.history(&history, true);
            (
                engine.store.history_whole(chat),
                engine.nothing_older(chat, &filled),
            )
        };
        // More on the phone, but none of it can be shown: no use asking now.
        assert_eq!(
            came(Some(End::COMPLETE_BUT_MORE_MESSAGES_REMAIN_ON_PRIMARY)),
            (false, true)
        );
        assert_eq!(
            came(Some(End::COMPLETE_AND_NO_MORE_MESSAGE_REMAIN_ON_PRIMARY)),
            (true, true)
        );
        // One that doesn't say leaves it as it was; so does the answer for
        // the newest ones, after a night away.
        assert_eq!(came(None), (true, true));
        assert_eq!(
            came(Some(End::COMPLETE_BUT_MORE_MESSAGES_REMAIN_ON_PRIMARY)),
            (true, true)
        );
        // Messages came, and the phone said nothing of the rest: ask on.
        let other = "6@s.whatsapp.net";
        assert!(!engine.nothing_older(other, &[other.to_owned()]));
    }

    #[test]
    fn a_notice_calls_people_what_they_are_called_by_now() {
        let engine = engine();
        let notice = "+901112223344 added +905556667788 and 123456789012345";
        assert_eq!(engine.name_people(notice), notice);
        engine.goes_by("905556667788@s.whatsapp.net", " Deniz ");
        engine.goes_by("905556667788@s.whatsapp.net", "");
        let _ = engine
            .store
            .set_contact("901112223344@s.whatsapp.net", Some("Ada Saved"));
        let _ = engine
            .store
            .set_alias("123456789012345@lid", "907778889900@s.whatsapp.net");
        assert_eq!(
            engine.name_people(notice),
            "Ada Saved added Deniz and +907778889900"
        );
    }

    fn conversation(id: &str, messages: usize) -> wa::Conversation {
        let mut conversation = wa::Conversation::default();
        conversation.id = id.to_owned();
        conversation.messages = (0..messages)
            .map(|_| wa::HistorySyncMsg::default())
            .collect();
        conversation
    }

    #[test]
    fn a_chunk_is_stored_in_slices() {
        let mut history = wa::HistorySync::default();
        history.conversations = vec![
            conversation("a", 1000),
            conversation("b", 10),
            conversation("c", 0),
        ];
        history.pushnames = vec![wa::Pushname::default()];
        let slices = split_history(history, 400);
        let sizes: Vec<Vec<(String, usize)>> = slices
            .iter()
            .map(|slice| {
                slice
                    .conversations
                    .iter()
                    .map(|conversation| (conversation.id.clone(), conversation.messages.len()))
                    .collect()
            })
            .collect();
        assert_eq!(
            sizes,
            vec![
                vec![("a".to_owned(), 400)],
                vec![("a".to_owned(), 400)],
                vec![
                    ("a".to_owned(), 200),
                    ("b".to_owned(), 10),
                    ("c".to_owned(), 0)
                ],
            ]
        );
        // The names and mappings come with the first slice only.
        assert_eq!(slices[0].pushnames.len(), 1);
        assert!(slices[1].pushnames.is_empty());
    }

    #[test]
    fn history_conversation_learns_hosted_lid_to_pn_alias() {
        let store = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        let (inputs, _) = tokio::sync::mpsc::unbounded_channel();
        let (urgent, _) = tokio::sync::mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(11);
        let emit = crate::engine::Emitter::new(|_| {});
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);

        let mut conv = wa::Conversation::default();
        conv.id = "100000000000009@hosted.lid".to_owned();
        conv.pn_jid = Some("905551112299@s.whatsapp.net".to_owned());
        conv.name = Some("Sample Fitness".to_owned());
        conv.conversation_timestamp = Some(1_700_000_000);

        let mut history = wa::HistorySync::default();
        history.conversations.push(conv);
        engine.history(&history, true);

        assert!(!engine.store.has_chat("100000000000009@hosted.lid"));
        assert!(!engine.store.has_chat("100000000000009@lid"));
        assert!(engine.store.has_chat("905551112299@s.whatsapp.net"));
        assert_eq!(
            engine.store.alias("100000000000009@lid").as_deref(),
            Some("905551112299@s.whatsapp.net")
        );
    }

    #[test]
    fn history_slice_updates_max_ts_and_tracks_group_create() {
        let mut engine = engine();
        let chat = "905551112277@s.whatsapp.net";
        let make_text = |id: &str, ts: u64, body: &str| {
            let mut key = wa::MessageKey::default();
            key.remote_jid = Some(chat.to_owned());
            key.id = Some(id.to_owned());
            key.from_me = Some(false);
            let mut msg = wa::Message::default();
            msg.conversation = Some(body.to_owned());
            let mut info = wa::WebMessageInfo::default();
            info.key = whatsapp_rust::waproto::protobuf::MessageField::some(key);
            info.message = whatsapp_rust::waproto::protobuf::MessageField::some(msg);
            info.message_timestamp = Some(ts);
            info.push_name = Some("Deniz".to_owned());
            let mut wrap = wa::HistorySyncMsg::default();
            wrap.message = whatsapp_rust::waproto::protobuf::MessageField::some(info);
            wrap
        };

        let mut conv = wa::Conversation::default();
        conv.id = chat.to_owned();
        conv.conversation_timestamp = Some(100);
        conv.messages = vec![
            make_text("m1", 120, "first"),
            make_text("m2", 250, "latest"),
            make_text("m3", 180, "middle"),
        ];
        let mut history = wa::HistorySync::default();
        history.conversations.push(conv);

        let (filled, saw_group_create) = engine.history(&history, true);
        assert_eq!(filled, vec![chat.to_owned()]);
        assert!(!saw_group_create);
        let chats = engine.store.chats().unwrap();
        let stored = chats.iter().find(|c| c.id == chat).unwrap();
        assert_eq!(stored.last_ts, 250);
        assert_eq!(engine.store.name(chat).as_deref(), Some("Deniz"));

        // A slice containing a GROUP_CREATE stub reports saw_group_create = true.
        let group = "120363000000077@g.us";
        let mut key = wa::MessageKey::default();
        key.remote_jid = Some(group.to_owned());
        key.id = Some("g-create".to_owned());
        let mut info = wa::WebMessageInfo::default();
        info.key = whatsapp_rust::waproto::protobuf::MessageField::some(key);
        info.message_timestamp = Some(300);
        info.message_stub_type = Some(wa::web_message_info::StubType::GROUP_CREATE);
        let mut wrap = wa::HistorySyncMsg::default();
        wrap.message = whatsapp_rust::waproto::protobuf::MessageField::some(info);
        let mut gconv = wa::Conversation::default();
        gconv.id = group.to_owned();
        gconv.messages.push(wrap);
        let mut ghistory = wa::HistorySync::default();
        ghistory.conversations.push(gconv);

        let (_, saw_create) = engine.history(&ghistory, true);
        assert!(saw_create);
    }
}
